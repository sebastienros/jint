using System.Net.Http;
using System.Runtime.ExceptionServices;
using Acornima;
using Jint.Browser.Dom;
using Jint.HtmlParser;
using Jint.HtmlParser.Html;
using Jint.Native;
using Jint.Native.Promise;
using Jint.Runtime;
using Jint.Runtime.Interop;
using Jint.WebApi.Events;
using Jint.WebApi.Fetch;
using Jint.Runtime.Modules;
using Jint.WebApi.Url.Parsing;

namespace Jint.Browser.Runtime.Parsing;

/// <summary>One native parse, its script handoffs, subresource loads and load lifecycle.</summary>
/// <remarks>
/// HTML §13.2: tokenizer and script run on the page loop. Cooperative parser quotas check
/// the page budget without pumping unrelated tasks. Parser-blocking resource waits use
/// <see cref="ParserPump"/>, which gives each task it runs its own budget.
/// </remarks>
internal sealed partial class ParserDriver : IDisposable
{
    private readonly PageRuntime _runtime;
    private readonly PageNetwork _network;
    private readonly PageNetworkRecorder _requests;
    private readonly HttpClient _client;
    private readonly ParserPump _pump;
    private readonly Engine.TaskOperations _resourceTasks;
    private readonly string _url;
    private readonly long _maxBytes;
    private readonly int _maxRedirects;
    private readonly bool _blockBadPorts;
    private readonly TimeSpan _timeout;
    private readonly CancellationToken _cancellationToken;

    private DomBrowsingContext? _context;
    private int _frameDocuments;
    private bool _tokenizing;
    private int _pendingResourceEvents;
    private TaskCompletionSource? _resourceEventsCompleted;
    private int _resourceDelayCycle;
    private ExceptionDispatchInfo? _loadFailure;
    private Queue<(Element Element, string Type, bool AfterParse, Func<bool>? IsCurrent, CancellationToken Load)>? _deferredResourceEvents;
    private readonly HashSet<ModuleWait> _pendingModuleWaits = new();

    // A supplied position can have an opaque (null) origin; omitted position uses the page default.
    private readonly record struct FetchSource(UrlRecord? Referrer, UrlRecord? Origin);

    private ParserDriver(PageRuntime runtime, string url, CancellationToken cancellationToken)
    {
        _runtime = runtime;
        _network = runtime.Network;
        _requests = runtime.Requests;
        _client = runtime.Network.ClientFor(runtime.Engine);
        _url = url;
        _maxBytes = runtime.Options.MaxSubresourceBytes;
        _maxRedirects = runtime.Options.MaxRedirects;
        _blockBadPorts = runtime.Engine.Options.WebApi.Fetch.BlockBadPorts;
        _timeout = runtime.Options.SubresourceTimeout;
        _cancellationToken = cancellationToken;
        _resourceTasks = runtime.Engine.Tasks;
        _pump = new ParserPump(runtime.Engine, runtime.Options.PumpIdle, LoadFramesDuringWait, OnPumpError, cancellationToken);
    }

    /// <summary>Parses <paramref name="markup"/> as <paramref name="url"/> and runs the document's scripts.</summary>
    /// <remarks>
    /// Called on the page loop, and returns to it with the whole load finished.
    /// <paramref name="contentType"/> is the response's, which is what decides between HTML's
    /// <a href="https://html.spec.whatwg.org/multipage/document-lifecycle.html#read-html">read HTML</a> and
    /// <a href="https://html.spec.whatwg.org/multipage/document-lifecycle.html#read-xml">read XML</a>;
    /// everything a page synthesizes for itself — <c>about:blank</c>, <c>setContent</c>, a text document's
    /// <c>&lt;pre&gt;</c> — is already the markup HTML asked for and states <c>text/html</c>.
    /// </remarks>
    internal static PageLoad Load(
        PageRuntime runtime,
        string markup,
        string url,
        string contentType,
        Action<NavigationPhase>? onPhase,
        DateTimeOffset? lastModified = null,
        string? defaultStyle = null,
        Action<ParserDriver>? beforeParse = null)
    {
        // Tree construction is a native writer geometry cannot track, so retained measurements are suspended until
        // the parser reaches the end; what runs after it — deferred and module scripts, DOMContentLoaded, load —
        // writes through tracked bindings and attaches resources in scopes of its own.
        var construction = runtime.Layout.BeginMutation();
        var constructing = true;
        var driver = new ParserDriver(runtime, url, runtime.Cancellation?.Token ?? CancellationToken.None);
        driver._endConstruction = EndConstruction;
        runtime.Parser = driver;
        runtime.Engine.Disposed += (_, _) => driver.Dispose();
        try { return driver.Run(markup, contentType, onPhase, lastModified, defaultStyle, beforeParse); }
        catch { driver.Dispose(); runtime.Parser = null; throw; }
        finally { EndConstruction(); }

        void EndConstruction()
        {
            if (constructing)
            {
                constructing = false;
                construction.Dispose();
            }
        }
    }

    // Ends the initial tree construction's mutation scope, once; see Load.
    private Action? _endConstruction;

    private bool _disposed;

    /// <summary>
    /// Whether the document is on its way from the first byte to its <c>load</c> event. A stop has something to do only then.
    /// </summary>
    internal bool IsLoading { get; private set; }

    private enum StopReason { None, LeftByThePage, OutOfTime }

    // The first reason stays: a load stops once.
    private StopReason _stopReason;

    private bool _loadStopped;

    private volatile bool _limitReached;

    /// <summary>Whether <see cref="PageRuntime.LoadLimit"/> has stopped the load, and not a navigation.</summary>
    internal bool LoadTimedOut => _loadStopped && _stopReason == StopReason.OutOfTime;

    // The "active parser was aborted" of the document: https://html.spec.whatwg.org/multipage/document-lifecycle.html#abort-a-document
    private bool _wasStopped;

    /// <summary>
    /// Stops the load of the document, in a task, because another document takes its place:
    /// https://html.spec.whatwg.org/multipage/browsing-the-web.html#navigate queues one to
    /// <a href="https://html.spec.whatwg.org/multipage/document-lifecycle.html#abort-a-document-and-its-descendants">abort
    /// the document</a>. Called on the loop, from the script that navigates. That script and those that are ready go on.
    /// </summary>
    internal void RequestStop()
    {
        if (!IsLoading || _stopReason != StopReason.None) return;
        _stopReason = StopReason.LeftByThePage;
        _resourceTasks.Post(StopLoad);
    }

    /// <summary>
    /// The task of <see cref="RequestStop"/> and of <see cref="ReachLimit"/>. It cancels what is on its way and says so with
    /// <see cref="PageRuntime.LoadToken"/>.
    /// Each parser on the stack, that of a frame too, then ends where it waits, without an exception and without an event.
    /// </summary>
    private void StopLoad()
    {
        if (_stopReason == StopReason.None && _limitReached) _stopReason = StopReason.OutOfTime;
        if (_stopReason == StopReason.None || _loadStopped || _disposed || !IsLoading) return;
        _loadStopped = true;
        // Only a document that still has a parser is one whose parser was aborted. After "stop parsing" it has none.
        if (_runtime.Document is { } document && _nativeParses.TryGetValue(document, out var parse) && !parse.ReachedEnd) _wasStopped = true;
        _runtime.CancelLoads();
        foreach (var wait in _pendingModuleWaits.ToArray()) wait.Finish!();
        // The frames that wait for their turn end as well.
        PostArrivedFrames();
    }

    /// <summary>
    /// Stops the load as a navigation does when it takes longer than <see cref="PageRuntime.LoadLimit"/>. Without a limit a page
    /// whose resource events queue the next one would load for ever.
    /// </summary>
    private Timer? StartLimit()
        => _runtime.LoadLimit is { } limit
            ? new Timer(static state => ((ParserDriver) state!).ReachLimit(), this, limit > TimeSpan.Zero ? limit : TimeSpan.Zero, Timeout.InfiniteTimeSpan)
            : null;

    /// <summary>On a thread of the pool.</summary>
    private void ReachLimit()
    {
        _limitReached = true;
        try
        {
            _resourceTasks.Post(StopLoad);
        }
        catch (ObjectDisposedException)
        {
            // The document is gone.
        }
    }

    /// <summary>Whether a load ended before its time and the document stays. A document that is being left ends with an exception.</summary>
    private bool IsStopped(CancellationToken load) => load.IsCancellationRequested && !_cancellationToken.IsCancellationRequested;

    /// <summary>Ends the subscriptions and the module waits of this load.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DisposeCssImports();
        foreach (var weak in _resourceWatchReferences) if (weak.TryGetTarget(out var watch)) watch.Subscription.Dispose();
        foreach (var weak in _scriptSubscriptions) if (weak.TryGetTarget(out var subscription)) subscription.Dispose();
        _scriptSubscriptions.Clear();
        _changedScripts.Clear();
        foreach (var wait in _pendingModuleWaits) { wait.Cancellation.Cancel(); wait.Cancellation.Dispose(); }
        _pendingModuleWaits.Clear();
        _resourceWatches.Clear();
        _resourceWatchReferences.Clear();
        _pendingStyleCompletions.Clear();
        ClearNativeRecovery();
    }

    private PageLoad Run(string markup, string contentType, Action<NavigationPhase>? onPhase,
        DateTimeOffset? lastModified, string? defaultStyle, Action<ParserDriver>? beforeParse)
    {
        var document = new Document(DomContentType.IsXml(contentType) ? DocumentKind.Xml : DocumentKind.Html, contentType, new CustomElementRegistryIdentity(isScoped: false));
        DomDocumentMetadata.Initialize(document, _runtime.DocumentCreationOrigin ?? DomDocumentOrigin.FromUrl(_url), lastModified);
        DomDocumentState.Of(document).AboutBaseUrl = _runtime.DocumentCreationBaseUrl;
        ApplyDefaultStyle(document, defaultStyle);
        var context = new DomBrowsingContext(document);
        _context = context;
        _runtime.Dom.AssociateContext(context);
        _runtime.Document = document;
        var loading = _runtime.LoadToken;
        IsLoading = true;
        using var limit = StartLimit();
        try
        {
            // The document exists, is empty and is loading, which is where Chromium runs a client's
            // new-document scripts: after the window object is cleared and before the parser reads a byte.
            if (beforeParse is not null) RunBeforeParse(document, beforeParse);
            Parse(document, markup);
            // Parsed nodes default to the document's realm; adoption captures the brand lazily.
            _runtime.Dom.CreationRealmOf(document);
            _runtime.Dom.AssociateTemplateContents(document);
            if (_runtime.Options.MaxDomNodes is var maxNodes and > 0 && Exceeds(document, maxNodes))
            {
                throw new NavigationFailedException(_url, "The document has more than the "
                    + maxNodes.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + " nodes BrowserOptions.MaxDomNodes allows.");
            }
            onPhase?.Invoke(NavigationPhase.Committed);
            FinishLoad(document, onPhase, loading);
            return new PageLoad(document, context, ScriptsRun);
        }
        catch
        {
            _runtime.Document = null;
            context.Dispose();
            throw;
        }
        finally { IsLoading = false; }
    }

    /// <summary>Runs the init scripts into the empty document, which counts as being parsed while they run.</summary>
    /// <remarks>
    /// Registered as parsing so a <c>document.write</c> or <c>document.open</c> from one is refused and
    /// recorded, as it is during this document's own parse outside a script, rather than taking HTML's open
    /// steps on the document the parse below is about to fill.
    /// </remarks>
    private void RunBeforeParse(Document document, Action<ParserDriver> beforeParse)
    {
        ActiveParsers.AddOrUpdate(document, this);
        try
        {
            beforeParse(this);
        }
        finally
        {
            ActiveParsers.Remove(document);
        }
    }

    /// <summary>Runs one init script the way an inline classic script runs, before the document is parsed.</summary>
    /// <param name="run">What runs the script in the engine.</param>
    /// <param name="location">What a page error names the script by.</param>
    /// <remarks>
    /// A turn of its own, so each script is bounded and a script that exhausts its budget does not fail the
    /// parse that follows; a throw is reported as HTML reports one, the global <c>error</c> event first.
    /// Cancellation is not a script failure, and ends the load.
    /// </remarks>
    internal void RunInitScript(Action<Engine> run, string location)
    {
        try
        {
            using (_runtime.Budget.BeginTurn())
            {
                RecoverNativeMutationNotifications();
                using var deferred = _runtime.Engine.Tasks.DeferTaskDrain();
                run(_runtime.Engine);
            }
        }
        catch (JavaScriptException exception)
        {
            ReportException(exception, location);
        }
        catch (Exception exception) when (PageBudget.IsBudgetFailure(exception))
        {
            Report(PageErrorKind.BudgetExceeded, exception.Message, location);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Report(PageErrorKind.ScriptError, exception.Message, location);
        }
    }

    // https://html.spec.whatwg.org/multipage/document-lifecycle.html#initialise-the-document-object
    // Apply response metadata to this fresh document before it is published. No CSS is parsed.
    private void ApplyDefaultStyle(Document document, string? defaultStyle)
    {
        if (defaultStyle is not null)
            global::Jint.Browser.Styling.NativeCssStyleSheets.SetDefaultStyle(document, defaultStyle,
                new global::Jint.HtmlParser.Css.Values.CssValueWork(_cancellationToken, _runtime.Engine.Constraints.Check));
    }

    /// <summary>
    /// Whether the tree rooted at <paramref name="node"/> holds more than <paramref name="limit"/> nodes.
    /// </summary>
    /// <remarks>
    /// An explicit stack rather than recursion, because the depth is the document's and a document is
    /// something a stranger wrote; and it stops at the first node past the limit rather than counting a tree
    /// whose whole point is to be too large.
    /// </remarks>
    private bool Exceeds(Node node, int limit)
    {
        var pending = new Stack<Node>();
        pending.Push(node);
        var seen = 0;

        var work = new DomReadWork(_runtime.Dom.NativeReadCheckpoint, _cancellationToken);
        work.Check();
        while (pending.Count > 0)
        {
            work.Step();
            var current = pending.Pop();
            if (++seen > limit)
            {
                work.Check();
                return true;
            }

            for (var child = current.FirstChild; child is not null; child = child.NextSibling)
            {
                work.Step();
                pending.Push(child);
            }
        }

        work.Check();
        return false;
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/semantics.html#link-type-stylesheet — queue the resource
    /// event after processing the stylesheet, not when its bytes arrive.
    /// </summary>
    internal void StyleSheetProcessed(Element link, Exception? error = null)
    {
        Serve<object?>(() =>
        {
            if (error is null)
            {
                QueueResourceEvent(link, "load", afterParse: false);
            }
            else if (!_runtime.LoadToken.IsCancellationRequested)
            {
                FailSubresource(link, Attribute(link, "href") ?? _url, "The stylesheet could not be processed: " + error.Message);
            }

            return null;
        });
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/webappapis.html#queue-an-element-task — a resource event is
    /// queued at the element rather than fired where the bytes landed, and the document's <c>load</c> waits
    /// for every one of them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Two kinds of element come through here and both need the delay for the same reason.</b> A style
    /// sheet's listener has to see <c>link.sheet</c>, which the CSS processor assigns after the fetch
    /// returns; an image's has to see <c>complete</c>, <c>naturalWidth</c> and <c>currentSrc</c>, which the
    /// image lane assigns at the same point. Queuing at the fetch instead would let a parser-time network
    /// pump deliver before either exists.
    /// </para>
    /// <para>
    /// <b>The count is what delays the window's <c>load</c></b>, which is
    /// https://html.spec.whatwg.org/multipage/parsing.html#the-end step 6: spin until nothing delays the load
    /// event. An image request in flight is one of the things that does.
    /// </para>
    /// </remarks>
    /// <param name="element">The element the event is fired at.</param>
    /// <param name="type">Either <c>load</c> or <c>error</c>.</param>
    /// <param name="afterParse">
    /// Whether the event has to wait for the tokenizer to finish, which an image's does and a style sheet's
    /// does not. It is the one place this browser's synchronous subresource fetch is visible: a browser
    /// yields to its event loop only for a parser-blocking script, so a queued task reaches a page mid-parse
    /// only where a browser would also have yielded — and this browser yields while it fetches an image,
    /// where a browser would have carried on tokenizing. Delivering there would make an
    /// <c>&lt;img src&gt;</c> followed by a <c>&lt;script&gt;</c> that installs <c>onload</c> — the
    /// commonest image pattern there is — miss the event, which no browser does, because a real network is
    /// slower than the next fifty bytes of markup. A style sheet is deliberately not deferred: the parser
    /// really does wait for one, and <c>AStyleSheetLoadDuringAParserNetworkWaitSeesTheInstalledSheet</c>
    /// pins that its <c>load</c> arrives while it does.
    /// </param>
    /// <param name="isCurrent">Whether the request still owns this event when it is delivered.</param>
    private void QueueResourceEvent(Element element, string type, bool afterParse, Func<bool>? isCurrent = null)
    {
        var load = _runtime.LoadToken;
        if (load.IsCancellationRequested)
        {
            return;
        }

        BeginResourceDelay();

        // The processor assigns link.Sheet after the styling service returns, before the next hand-off.
        _runtime.Engine.Tasks.Post(() => DeliverResourceEvent(element, type, afterParse, isCurrent, load));
    }

    private void BeginResourceDelay()
    {
        if (_pendingResourceEvents++ != 0) return;
        _resourceEventsCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _resourceDelayCycle = _runtime.Engine.EventLoopGeneration;
    }

    private void EndResourceDelay()
    {
        if (--_pendingResourceEvents == 0) _resourceEventsCompleted!.TrySetResult();
    }

    private void DeliverResourceEvent(Element element, string type, bool afterParse, Func<bool>? isCurrent, CancellationToken load)
    {
        // Engine.Execute drains tasks even for a script inserted by another script. Resource events must
        // wait for the outermost script element to return and restore document.currentScript first — and an
        // image's for the tokenizer as well, for the reason QueueResourceEvent gives.
        if (_runtime.CurrentScript is not null || (afterParse && _tokenizing))
        {
            (_deferredResourceEvents ??= new()).Enqueue((element, type, afterParse, isCurrent, load));
            return;
        }

        try
        {
            if (!load.IsCancellationRequested && (isCurrent?.Invoke() ?? true))
            {
                if (type == "load" && DomFrameMembers.IsFrame(element))
                {
                    FinishFrame(element);
                    // A navigation that has ended without a document can be all that the document around the frame waited for.
                    if (DomBrowsingContext.Of(element.OwnerDocument)?.FrameElement is { } container) FinishFrame(container);
                }
                else
                {
                    FireAt(element, type);
                }
            }
        }
        finally
        {
            EndResourceDelay();
        }
    }

    /// <summary>
    /// Re-posts every resource event that was waiting for a script to return or for the parse to end.
    /// </summary>
    /// <remarks>
    /// <b>It has to run before <see cref="FinishLoad"/>'s drain and not only after a script</b>: the drain
    /// waits for the pending count to reach zero, and an entry parked in this queue with no task posted for
    /// it would never be counted down.
    /// </remarks>
    private void FlushDeferredResourceEvents()
    {
        if (_deferredResourceEvents is not { } deferred)
        {
            return;
        }

        // One pass over what is there, keeping in the queue what is still waiting for the tokenizer: posting
        // an image's event back only for it to park again would be one task per script per image.
        for (var pending = deferred.Count; pending > 0; pending--)
        {
            var entry = deferred.Dequeue();

            if (entry.AfterParse && _tokenizing)
            {
                deferred.Enqueue(entry);
                continue;
            }

            _runtime.Engine.Tasks.Post(() => DeliverResourceEvent(entry.Element, entry.Type, entry.AfterParse, entry.IsCurrent, entry.Load));
        }
    }

    /// <summary>Records a script a frame's document asked for and this browser will not run.</summary>
    private void RefuseFrameScript(string url)
        => _requests.RecordNotFetched(
            url,
            RequestInitiator.Subresource,
            PageRequestKind.Script,
            "child-frame scripting requires a same-origin, unsandboxed document");

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/images.html#update-the-image-data — the image an
    /// <c>&lt;img&gt;</c> or an <c>&lt;input type=image&gt;</c> named, fetched over the page's own network
    /// position and reduced to the two numbers a pixel-free browser can honestly hold.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Native resource watches record parsed sources and later source mutations; the driver drains those
    /// records at parse and completed-mutation boundaries. <see cref="Media.ImageSourceSet"/> selects a
    /// <c>srcset</c> or <c>&lt;picture&gt;</c> candidate against the page's viewport and media state.
    /// Browser owns the fetch and completion events, while <see cref="Media.PageImages"/> retains the
    /// current-request state and intrinsic header dimensions.
    /// </para>
    /// <para>
    /// <b>The three endings are the standard's three.</b> Bytes whose container
    /// <see cref="Media.ImageHeader"/> recognises are <i>completely available</i> and the element hears
    /// <c>load</c>; a fetch that failed and a container it does not recognise are both the <i>broken</i>
    /// state and both hear <c>error</c>, which is step 25's "not in a supported file format" arm. Neither
    /// event is fired here: both are queued as element tasks through
    /// <see cref="QueueResourceEvent"/>, so a listener added after <c>img.src = …</c> in the same script
    /// still hears them and every one of them delays the window's <c>load</c>.
    /// </para>
    /// <para>
    /// <b><c>loading=lazy</c> loads eagerly, and it has to.</b> HTML defers a lazy image until it is within
    /// the lazy load root's scrolling area, which is a question about a layout this browser does not have.
    /// Never loading one would leave every image of an infinite-scroll page <c>complete === false</c>
    /// forever, which is the state those libraries block on; so the attribute is parsed, reflected and
    /// otherwise ignored, exactly as <see cref="Observers"/>' <c>IntersectionObserver</c> reports every
    /// target as intersecting for the same reason.
    /// </para>
    /// <para>
    /// <b>The ceiling is <see cref="BrowserOptions.MaxImageRequests"/></b>, counted over the document rather
    /// than per element. Zero means images are not fetched at all, which is exactly what this browser did
    /// before there was a model: the reference is recorded in <see cref="Page.Requests"/> with a
    /// <see cref="PageRequest.NotFetchedReason"/>, no socket is opened, and no event is fired — because
    /// nothing was attempted and an <c>error</c> would say something was.
    /// </para>
    /// </remarks>
    private FetchedBody? FetchImage(Element image, string requested)
    {

        return Serve(() =>
        {
            var images = _runtime.Images;

            if (Media.ImageSourceSet.UsesSourceSet(_runtime, image))
            {
                images.RememberSourceSet(image);
            }

            // https://html.spec.whatwg.org/multipage/images.html#update-the-source-set
            // Select from the native element's attributes using the page's viewport and media state.
            // The recorded request URL alone does not account for srcset descriptors or picture sources.
            var url = Media.ImageSourceSet.Select(_runtime, image);

            if (url is null)
            {
                if (!Media.ImageSourceSet.HasCandidates(_runtime, image))
                {
                    return null;
                }

                // The selection produced nothing — an empty `srcset`, or a `<picture>` whose every
                // `<source>` was ruled out and whose `<img>` has no `src`. HTML fires `error` here and this
                // does not: this path records the declined request without queuing a completion event.
                _requests.RecordNotFetched(
                    requested,
                    RequestInitiator.Subresource,
                    PageRequestKind.Image,
                    "no image source was selected: every candidate was ruled out by its media, its type or "
                        + "its descriptor");
                return null;
            }

            // https://html.spec.whatwg.org/multipage/images.html#update-the-image-data step 7.3: an image
            // already in the list of available images under this key is taken from it, with no request and
            // — the previous URL being this one — no event.
            if (images.IsAlreadyAvailable(image, url))
            {
                return null;
            }

            var request = images.Begin(image, url);
            var ceiling = _runtime.Options.MaxImageRequests;

            if (!images.TryStart(ceiling))
            {
                _requests.RecordNotFetched(
                    url,
                    RequestInitiator.Subresource,
                    PageRequestKind.Image,
                    ceiling <= 0
                        ? "images are not fetched: BrowserOptions.MaxImageRequests is zero"
                        : "an image is not fetched: this document has already reached the "
                            + ceiling.ToString(System.Globalization.CultureInfo.InvariantCulture)
                            + " image requests BrowserOptions.MaxImageRequests allows");
                return null;
            }

            // From here the element has asked for this URL, so `currentSrc` names it whatever the fetch
            // does next: HTML sets the current request's current URL from the selected source in both the
            // success and the failure arm. A ceiling refusal above deliberately does not get here.
            request.Requested = true;

            // Reuse only a completed image in this native document, never a pending or broken request.
            // Keep the attempt ceiling above this path so repeated sources cannot evade page limits.
            // Each new element still owes its own queued load event, including detached images.
            if (images.TryReuse(image, url, out var width, out var height))
            {
                Media.PageImages.Complete(request, width, height);
                QueueResourceEvent(image, "load", afterParse: true);
                return null;
            }

            var fetched = FetchBytes(url, image, "image", PageRequestKind.Image, mayPump: false);

            if (fetched is null)
            {
                // FailSubresource has already recorded the failure and queued the element's `error`, unless
                // the document is being abandoned — in which case there is nobody left to tell.
                Media.PageImages.Break(request);
                return null;
            }

            if (!Media.ImageHeader.TryRead(fetched.Value.Bytes, out width, out height))
            {
                Media.PageImages.Break(request);
                FailSubresource(
                    image,
                    url,
                    "The image '" + url + "' is not in a container format this browser can read a size out of.");
                return null;
            }

            Media.PageImages.Complete(request, width, height);
            images.Remember(image, url, width, height);
            QueueResourceEvent(image, "load", afterParse: true);

            return fetched;
        });
    }

    /// <summary>
    /// Whether <paramref name="document"/> belongs to a child frame rather than to the page itself.
    /// </summary>
    /// <remarks>
    /// Browser associates each child document with the frame's <c>DomBrowsingContext</c>. Comparing that
    /// identity with the principal document's context distinguishes their script and resource ownership.
    /// </remarks>
    private bool IsFrameDocument(Document document)
        => !ReferenceEquals(DomBrowsingContext.Of(document), _context);

    private bool CanRunFrame(Document document) => FrameWindows.CanRunScripts(_runtime, document);

    // Every native parser call is already on the page loop.
    private static T Serve<T>(Func<T> work) => work();

    /// <summary>
    /// The bytes of one subresource, before anything has been made of them.
    /// </summary>
    /// <remarks>
    /// The native resource consumer receives these bytes; the image lane needs the bytes
    /// themselves, because <see cref="Media.ImageHeader"/> is what decides between the completely-available
    /// and the broken state and it has to decide before the element hears anything.
    /// </remarks>
    private FetchedBody? FetchBytes(
        string url,
        Element source,
        string what,
        PageRequestKind kind,
        bool mayPump,
        Action<string>? onFailure = null,
        FetchSource? fetchSource = null)
    {
        // This is where the parser would wait, so a stop that is on its way as a task comes first. Nothing is asked for then.
        StopLoad();
        var fetch = StartFetch(url, source, what, kind,
            renderBlocking: _tokenizing && mayPump && (what == "stylesheet" || source.LocalName == "script"), fetchSource);
        return EndFetch(fetch, onFailure ?? (message => FailSubresource(source, url, message)), mayPump);
    }

    /// <summary>A subresource that was asked for, until <see cref="EndFetch"/> takes what came.</summary>
    /// <param name="Url">The URL as the page gave it.</param>
    /// <param name="What">What an error calls the resource.</param>
    private sealed record ResourceFetch(string Url, string What) : IDisposable
    {
        /// <summary>The answer of the network, or <see langword="null"/> for a <c>data:</c> URL and for one that nobody loads.</summary>
        internal Task<FetchedSubresource>? Response { get; init; }
        internal UrlRecord? DataUrl { get; init; }
        internal CancellationTokenSource? Timeout { get; init; }
        internal Jint.WebApi.Fetch.FetchResourceTiming? Timing { get; init; }
        internal Realm? TimingRealm { get; init; }
        // The load it belongs to. Nobody hears of a request that ended with it.
        internal CancellationToken Load { get; init; }

        public void Dispose() => Timeout?.Dispose();
    }

    private ResourceFetch StartFetch(string url, Element source, string what, PageRequestKind kind, bool renderBlocking = false,
        FetchSource? fetchSource = null)
    {
        var target = UrlParser.Parse(url);
        if (target is null || !DataUrl.Is(target) && !PageUrl.IsNetworkScheme(target)) return new ResourceFetch(url, what);
        if (DataUrl.Is(target)) return new ResourceFetch(url, what) { DataUrl = target };
        var load = _runtime.LoadToken;
        if (load.IsCancellationRequested)
            return new ResourceFetch(url, what) { Load = load, Response = Task.FromCanceled<FetchedSubresource>(load) };

        // The same record twice, deliberately: as the referrer it is the URL a `Referer` header carries, and
        // as the origin it is kept for its origin alone — the transport compares `SerializeOrigin()` and
        // derives the `Origin` header from it, never the path. `DocumentFetch` and `fetch()` pass the same
        // shape for the same reason.
        var documentUrl = UrlParser.Parse(_runtime.DocumentUrl);
        var position = fetchSource ?? new FetchSource(documentUrl, documentUrl);
        var timingRealm = source.OwnerDocument is { } owner && !ReferenceEquals(owner, _runtime.Document)
            ? FrameWindows.DocumentRealm(_runtime, owner).OwningRealm : _runtime.Engine._mainRealm;
        var timing = Jint.WebApi.Performance.ResourceTiming.Start(_runtime.Engine, timingRealm,
            target.Serialize(excludeFragment: true),
            what == "imported stylesheet" ? "css" : source.LocalName,
            position.Origin?.SerializeOrigin(), JsRequest.CredentialsSameOrigin,
            renderBlocking,
            queue: false);
        var request = new SubresourceRequest(
            target,
            position.Referrer,
            position.Origin,
            _maxBytes,
            _maxRedirects,
            RequestInitiator.Subresource,
            _runtime.Emulation.EffectiveUserAgent,
            _blockBadPorts,
            kind,
            timing);
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(load);
        timeout.CancelAfter(_timeout);
        return new ResourceFetch(url, what)
        {
            Load = load,
            Response = SubresourceFetch.LoadAsync(_network, _client, request, _requests, timeout.Token),
            Timeout = timeout,
            Timing = timing,
            TimingRealm = timingRealm,
        };
    }

    /// <summary>
    /// Waits for the answer and takes it. <paramref name="failed"/> hears why nothing came, unless the load was stopped or the
    /// document is being left.
    /// </summary>
    private FetchedBody? EndFetch(ResourceFetch fetch, Action<string> failed, bool mayPump = false)
    {
        var (url, what) = fetch;
        if (fetch.DataUrl is { } data) return FetchDataUrl(data, url, what, failed);
        if (fetch.Response is not { } response)
        {
            failed("'" + url + "' is not a URL a page can load.");
            return null;
        }

        try
        {
            FetchedSubresource fetched;
            if (mayPump)
            {
                // The outer native parse owns a CPU turn, while the resource wait owns the
                // subresource timeout. Nested callback tasks retain their own actual turn bounds.
                _runtime.Engine.Constraints.Check();
                using (_runtime.Budget.BeginTurn()) fetched = _pump.PumpUntil(response, fetch.Load);
            }
            else fetched = response.GetAwaiter().GetResult();
            return new FetchedBody(
                fetched.Bytes,
                ResponseUrl(fetched.Url, fetched.Fragment),
                fetched.ContentType, fetched.LastModified, fetched.DefaultStyle, fetched.Status, fetched.IsDownload);
        }
        catch (OperationCanceledException) when (fetch.Load.IsCancellationRequested)
        {
            // The load was stopped, the document is being left or the page is closing; there is nobody left to tell.
            return null;
        }
        catch (OperationCanceledException)
        {
            failed("The " + what + " '" + url + "' did not answer within "
                + _timeout.TotalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture) + " seconds.");
            return null;
        }
        catch (Exception exception)
        {
            failed("The " + what + " '" + url + "' could not be loaded: " + exception.Message);
            return null;
        }
        finally
        {
            fetch.Dispose();
            if (fetch.Timing?.Result is { } info && !fetch.Load.IsCancellationRequested)
            {
                Jint.WebApi.Performance.ResourceTiming.Add(_runtime.Engine, fetch.TimingRealm!, info);
            }
        }
    }

    /// <summary>
    /// https://fetch.spec.whatwg.org/#scheme-fetch's <c>data</c> arm: a URL that carries its own bytes,
    /// answered without a socket.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>It is the one subresource scheme besides <c>http</c> and <c>https</c>, and it is not a network
    /// position at all.</b> There is nothing here for the context's <c>UrlFilter</c>, the cookie jar, a
    /// redirect budget or the request log to decide — the bytes were in the document that named them — which
    /// is the same reason <c>fetch</c>'s <c>blob</c> arm runs before every one of those checks. Nothing is
    /// recorded in <see cref="Page.Requests"/> for the same reason <c>about:blank</c> records nothing: a
    /// page that asked for nothing made no request.
    /// </para>
    /// <para>
    /// <b>The one bound that does apply is the size one.</b> A <c>data:</c> URL is as large as the markup
    /// that carried it, so <see cref="BrowserOptions.MaxSubresourceBytes"/> is checked here exactly as
    /// <see cref="SubresourceFetch"/> checks it over the wire; a page may not escape it by inlining.
    /// </para>
    /// </remarks>
    private FetchedBody? FetchDataUrl(UrlRecord target, string url, string what, Action<string> failed)
    {
        if (!DataUrl.TryProcess(target, out var content))
        {
            failed("The " + what + " '" + url + "' is not a valid data: URL.");
            return null;
        }

        if (content.Body.LongLength > _maxBytes)
        {
            failed(
                "The " + what + " '" + url + "' carries more than the "
                    + _maxBytes.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + " bytes a page may load.");
            return null;
        }

        // https://fetch.spec.whatwg.org/#concept-response-url: the response URL is the request's, so the
        // fragment a data: URL was written with survives into what an error report names.
        return new FetchedBody(content.Body, target.Serialize(), content.MimeType.Serialize());
    }

    /// <summary>One subresource's bytes, the URL they were answered under, and what the server called them.</summary>
    private readonly record struct FetchedBody(byte[] Bytes, string Url, string? ContentType,
        DateTimeOffset? LastModified = null, string? DefaultStyle = null, int Status = 200, bool IsDownload = false);

    /// <summary>The URL a fetched subresource is answered under.</summary>
    /// <remarks>
    /// <para>
    /// Fetch does not send a fragment to the server, and <see cref="SubresourceFetch"/> therefore serializes
    /// its public response URL without one. Its separate fragment preserves the final request URL's three
    /// states across redirects: absent, explicitly empty, or non-empty.
    /// </para>
    /// <para>
    /// <b>Every response carries it back, not only a nested document's.</b>
    /// https://fetch.spec.whatwg.org/#concept-response-url is the request's URL, fragment and all — the
    /// fragment is left out of the request-target and of nothing else — and
    /// https://html.spec.whatwg.org/multipage/webappapis.html#report-an-exception names the script's own
    /// URL, so <c>&lt;script src="a.js#"&gt;</c> has to report the <c>#</c> that
    /// https://url.spec.whatwg.org/#concept-url-serializer keeps for a non-null empty fragment. Answering
    /// the transport URL instead made <c>onerror</c> disagree with the <c>src</c> the same element
    /// reflects. Browser uses the document URL for <c>location</c> and the selector environment's
    /// <c>:target</c>; script and stylesheet base-URL resolution does not use the fragment.
    /// </para>
    /// </remarks>
    private static string ResponseUrl(string responseUrl, string? fragment)
    {
        if (fragment is null || UrlParser.Parse(responseUrl) is not { } documentUrl)
        {
            return responseUrl;
        }

        documentUrl.Fragment = fragment;
        return documentUrl.Serialize();
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/webappapis.html — a resource that failed to load fires
    /// <c>error</c> at the element that asked for it, and the page carries on loading.
    /// </summary>
    private void FailSubresource(Element source, string url, string message, Func<bool>? isCurrent = null)
    {
        Report(PageErrorKind.ReportedError, message, url);
        if (IsHtml(source, "link"))
        {
            QueueResourceEvent(source, "error", afterParse: false, isCurrent);
        }
        else if (IsHtml(source, "img") || IsHtml(source, "input"))
        {
            QueueResourceEvent(source, "error", afterParse: true);
        }
        else
        {
            FireAt(source, "error");
        }
    }

    /// <summary>Dispatches a simple event at an element through Jint's dispatcher.</summary>
    /// <remarks>
    /// Resource completion is dispatched through the native node's Jint wrapper. Neither <c>load</c> nor
    /// <c>error</c> bubbles, which is HTML's rule for a resource event.
    /// </remarks>
    private void FireAt(Node node, string type)
    {
        if (_runtime.Dom.WrapNode(node) is { } wrapper)
        {
            PageEvents.Fire(_runtime, wrapper, type);
        }
    }

    // ---------------------------------------------------------------------------------------------------
    // Script execution.
    // ---------------------------------------------------------------------------------------------------

    private void Execute(FetchedBody? response, Element element)
    {
        var external = response is not null;

        if (element.NamespaceUri == Namespaces.Html && Attribute(element, "nomodule") is not null)
        {
            return;
        }

        string text;
        string source;
        string location;
        string? baseUrl = null;
        var line = 1;

        if (external)
        {
            text = Read(response!.Value, element);
            source = response!.Value.Url;
            location = source;
        }
        else
        {
            // https://html.spec.whatwg.org/multipage/webappapis.html#report-an-exception: an inline script's
            // *filename* is the document's URL, so that is what the engine is given as the source name, and
            // the line the script starts on is a parsing offset rather than part of the name. The page's own
            // error recorder still gets the `url:line` string it always did, which is the one a host reads.
            text = ScriptTextOf(element);
            source = DomDocumentState.Of(element.OwnerDocument!).Url;
            // https://html.spec.whatwg.org/multipage/scripting.html#prepare-the-script-element: the *base URL* of an inline script
            // is the document's, which a <base> moves and an about:srcdoc or about:blank document has from its creator.
            baseUrl = BaseUrlOf(element.OwnerDocument!);
            line = LineOf(element, text);
            location = source + ":" + line;
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            if (external)
            {
                FireAt(element, "load");
            }

            return;
        }

        // https://html.spec.whatwg.org/multipage/webappapis.html#event-handler-content-attributes: a handler
        // content attribute becomes the handler when the attribute is *set*, which for `<body onerror>` is
        // when the body element is parsed — before this script and before any listener it could add. The
        // body's handlers are the window's, so nothing else would build that wrapper; doing it here is what
        // lets `<body onerror>` hear an exception from a script that follows it in the document. After the
        // first script it is one lookup in the wrapper cache.
        if (element.OwnerDocument is { } owner)
        {
            Events.EventHandlerContentAttributes.InstallBodyHandlers(_runtime.Dom, owner);
        }

        var previous = _runtime.CurrentScript;
        var scriptDom = _runtime.Dom.RealmOfDocument(element.OwnerDocument!);
        var previousInDocument = scriptDom.CurrentScript;
        scriptDom.CurrentScript = element;

        // https://html.spec.whatwg.org/multipage/dom.html#dom-document-currentscript: a classic script only,
        // which is exactly why it is set here and not around a module.
        _runtime.CurrentScript = element;
        ScriptsRun++;

        try
        {
            // A turn of its own, nested inside the mailbox request that is parsing the document: the deadline
            // is re-armed for this script and the enclosing turn gets a full budget back on the way out, so
            // each script is bounded and a document is not failed for containing many. See PageBudget.
            using (_runtime.Budget.BeginTurn())
            {
                RecoverNativeMutationNotifications();
                using var deferred = _runtime.Engine.Tasks.DeferTaskDrain();
                ExecuteClassic(text, source, line, baseUrl);
            }
        }
        catch (JavaScriptException exception)
        {
            // HTML's "report the exception" step, both halves: the `error` event at the global scope, which
            // is what `window.onerror` and `<body onerror>` hear, and then the page's own recorder. The
            // script ends and the parse goes on either way.
            ReportException(exception, location);
        }
        catch (Exception exception) when (PageBudget.IsBudgetFailure(exception))
        {
            // The same step for a budget rather than a throw: this script ends, the parse goes on with a
            // budget of its own, and the document still loads. A page whose first script is a loop is still
            // a page a host can read.
            Report(PageErrorKind.BudgetExceeded, exception.Message, location);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Everything else a script can end with, and the ones that matter are the bounds: a per-turn
            // deadline or a memory budget throws out of Execute, and it arrives here on the *loop* thread
            // while the native session is paused for script execution. Record the script failure through
            // Browser's error channel so the document can finish loading and the host can inspect it.
            // `Execute` and `RunModule` are the only two places a script runs, so they are the only two
            // that owe this.
            Report(PageErrorKind.ScriptError, exception.Message, location);
        }
        finally
        {
            _runtime.CurrentScript = previous;
            scriptDom.CurrentScript = previousInDocument;
            if (previous is null)
            {
                FlushDeferredResourceEvents();
            }
        }

        // https://html.spec.whatwg.org/multipage/scripting.html#execute-the-script-element: load fires at an
        // element that had a src to fetch, and at nothing else.
        if (external)
        {
            FireAt(element, "load");
        }
    }

    /// <summary>How many scripts this parse executed.</summary>
    internal int ScriptsRun { get; private set; }

    /// <summary>
    /// The script's source text, decoded with the response's charset, then the element's, then the
    /// document's.
    /// </summary>
    private static string Read(FetchedBody response, Element element)
    {
        var fallback = element.GetAttribute("charset") is { Length: > 0 } charset
            ? charset : DomDocumentState.Of(element.OwnerDocument!).CharacterSet;
        return new FetchedSubresource(response.Bytes, response.ContentType, response.Url,
            UrlParser.Parse(response.Url)?.Fragment, 200).Text(fallback);
    }

    // ---------------------------------------------------------------------------------------------------
    // After the parse: modules, then the lifecycle.
    // ---------------------------------------------------------------------------------------------------

    /// <param name="document">The document whose parse ended.</param>
    /// <param name="onPhase">Who hears <c>DOMContentLoaded</c> and <c>Loaded</c>.</param>
    /// <param name="loading">The token of the load, see <see cref="PageRuntime.LoadToken"/>.</param>
    /// <param name="recordTiming">Whether the navigation-timing entry records the moments.</param>
    /// <param name="isCurrent">
    /// <see langword="null"/> for a navigation's parse, which waits for its resource events by pumping. A
    /// <c>document.open()</c> parse ends in a task and never pumps: it finishes once its last resource event
    /// is delivered, if this still answers <see langword="true"/> by then.
    /// </param>
    private void FinishLoad(Document document, Action<NavigationPhase>? onPhase, CancellationToken loading, bool recordTiming = true,
        Func<bool>? isCurrent = null)
    {
        if (_runtime.Document is { } nativeDocument) DomDocumentState.SelectNavigationTarget(_runtime.Dom, nativeDocument);

        // The handler content attributes on <body> that HTML redirects to the window — onload above all —
        // belong to a target the body's own wrapper is what registers them on. Every other element's arrive
        // with its wrapper; see EventHandlerContentAttributes.InstallBodyHandlers for why this one cannot.
        // First, so a markup handler is ahead of any listener a deferred or module script adds. Not at all
        // when scripting is disabled, which is where every other handler content attribute stops too.
        if (_runtime.ScriptingEnabled)
        {
            Events.EventHandlerContentAttributes.InstallBodyHandlers(_runtime.Dom, document);
        }

        // The last parse boundary: everything the tokenizer wrote after the final inline script becomes
        // custom before DOMContentLoaded, which is where a page looks for it.
        _runtime.CustomElementsIfCreated?.UpgradeParsedElements();

        // https://html.spec.whatwg.org/multipage/parsing.html#the-end step 2. Browser owns readiness and
        // its events; native tree construction does not advance the page lifecycle.
        // A time limit in a listener ends that event, here and in CompleteLoad, and the load goes on (InTurn).
        InTurn(() => SetReadyState("interactive", recordTiming));
        _endConstruction?.Invoke();

        // Module execution is Browser work and must honor the same scripting policy as classic scripts.
        if (_runtime.ScriptingEnabled && !IsStopped(loading))
        {
            RunModules(document);
        }

        if (IsStopped(loading))
        {
            FinishStoppedLoad(onPhase, recordTiming);
            return;
        }

        var wrapper = _runtime.DocumentWrapper;

        if (wrapper is not null)
        {
            if (recordTiming && _runtime.NavigationTiming is { } start) start.DomContentLoadedEventStart = _runtime.Engine._webApi!.CurrentHighResolutionTime;
            InTurn(() => PageEvents.Fire(_runtime, wrapper, "DOMContentLoaded", bubbles: true));
            if (recordTiming && _runtime.NavigationTiming is { } end) end.DomContentLoadedEventEnd = _runtime.Engine._webApi!.CurrentHighResolutionTime;
        }

        onPhase?.Invoke(NavigationPhase.DomContentLoaded);

        // https://html.spec.whatwg.org/multipage/interaction.html#the-autofocus-attribute — the autofocus
        // candidate is flushed once the document has parsed, before `load`, and it fires the focus events.
        InTurn(() => Events.FocusController.FlushAutofocus(_runtime.Dom, document));

        // Step 6 of "the end": spin until nothing delays the load event. An <iframe> delays it
        // (https://html.spec.whatwg.org/multipage/iframe-embed-object.html#the-iframe-element), so its own
        // load lands here — after DOMContentLoaded, before readyState becomes "complete" and before the
        // window's load.
        FireFrameLoads(document);

        // The tokenizer has finished, so every image event that was waiting for it is posted now — after
        // DOMContentLoaded, which is where a browser's images land too, and before the window's load, which
        // an image request delays.
        FlushDeferredResourceEvents();

        // A style sheet's or an image's completion handler can insert further subresources. Keep their
        // load-event delay until the entire chain has delivered, each event on its own budgeted task.
        if (isCurrent is not null)
        {
            CompleteLoadAfterResourceEvents(onPhase, recordTiming, isCurrent);
            return;
        }

        // The memory limit ends the wait. It has dropped the queued tasks, and none can run in the rest of this turn.
        while (_pendingResourceEvents > 0 && !HasFailed() && !loading.IsCancellationRequested)
        {
            _pump.PumpUntil(() => _pendingResourceEvents == 0 || HasFailed(), TimeSpan.MaxValue, loading);
        }

        if (IsStopped(loading))
        {
            FinishStoppedLoad(onPhase, recordTiming);
            return;
        }

        _loadFailure?.Throw();
        if (_pendingResourceEvents > 0) _runtime.Budget.ThrowIfCycleEnded();

        CompleteLoad(onPhase, recordTiming);

        bool HasFailed() => _loadFailure is not null || _runtime.Budget.CycleEnded;
    }

    /// <summary>
    /// The end's steps 6 and 7 for a parse that may not pump: wait for the resource events as tasks, then
    /// complete the load in a task of its own.
    /// </summary>
    private void CompleteLoadAfterResourceEvents(Action<NavigationPhase>? onPhase, bool recordTiming, Func<bool> isCurrent)
    {
        if (_cancellationToken.IsCancellationRequested || !isCurrent())
        {
            return;
        }

        // An earlier call that exceeded the memory limit can have dropped an event, which then never comes.
        if (_pendingResourceEvents > 0 && !_runtime.Engine.HasCycleEnded(_resourceDelayCycle))
        {
            var tasks = _runtime.Engine.Tasks;
            _resourceEventsCompleted!.Task.ContinueWith(
                _ => tasks.Post(() => CompleteLoadAfterResourceEvents(onPhase, recordTiming, isCurrent)),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            return;
        }

        CompleteLoad(onPhase, recordTiming);
    }

    /// <summary>
    /// The end of a load that <see cref="StopLoad"/> stopped: steps 2 to 4 of
    /// https://html.spec.whatwg.org/multipage/parsing.html#abort-a-parser. No <c>DOMContentLoaded</c>, no <c>load</c>, and the
    /// document never counts as completely loaded.
    /// </summary>
    private void FinishStoppedLoad(Action<NavigationPhase>? onPhase, bool recordTiming)
    {
        // Only a listener of the load fails it with the memory limit: the exception takes the document away. After a script or a timer
        // over the limit nothing waits any more, and the page keeps its document.
        _loadFailure?.Throw();

        // The document stays until the next one comes, and that can fail: what its scripts ask for from here on loads.
        _runtime.RenewLoads();
        FlushDeferredResourceEvents();
        InTurn(() => SetReadyState("complete", recordTiming));
        onPhase?.Invoke(NavigationPhase.Stopped);
    }

    /// <summary>https://html.spec.whatwg.org/multipage/parsing.html#the-end steps 9 onward.</summary>
    private void CompleteLoad(Action<NavigationPhase>? onPhase, bool recordTiming)
    {
        var window = _runtime.Engine._webApi?.GlobalEventTarget;

        // Step 9: readiness becomes "complete" and only then does load fire, which is why a load listener
        // reads "complete" rather than "interactive".
        InTurn(() => SetReadyState("complete", recordTiming));

        if (window is not null)
        {
            if (recordTiming && _runtime.NavigationTiming is { } start) start.LoadEventStart = _runtime.Engine._webApi!.CurrentHighResolutionTime;
            InTurn(() => PageEvents.FireLoadOrUnload(_runtime, window, "load"));
            if (recordTiming && _runtime.NavigationTiming is { } end)
            {
                end.LoadEventEnd = _runtime.Engine._webApi!.CurrentHighResolutionTime;
                _runtime.Engine._webApi.PerformanceObservers.QueuePerformanceEntry(end);
            }

            // https://html.spec.whatwg.org/multipage/browsing-the-web.html#history-traversal: pageshow follows load.
            InTurn(() => PageEvents.FirePageTransition(_runtime, window, "pageshow"));
        }

        _runtime.CompletelyLoaded = true;
        onPhase?.Invoke(NavigationPhase.Loaded);
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/iframe-embed-object.html#iframe-load-event-steps — <c>load</c>
    /// at every frame element whose document arrived, innermost first. The frames of one document hear it in the order in which
    /// they were inserted, inside and outside of shadow trees.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Innermost first, because that is the order the documents finished in.</b> A frame's document is
    /// opened while its parent's parse is still running, so a frame nested two deep completed before the one
    /// that holds it; walking the tree the other way round would tell a page the outer frame loaded first.
    /// </para>
    /// <para>
    /// <b>Only a frame that has a document fires.</b> One whose fetch failed has the unreadable document
    /// <see cref="CommitFrame"/> gives it, and one with no <c>src</c>, or with one that no frame loads, has
    /// <c>about:blank</c>; one over <see cref="BrowserOptions.MaxFrameDocuments"/> has none and hears nothing,
    /// because nothing was attempted.
    /// </para>
    /// <para>
    /// <see cref="FireAt"/> dispatches completion through Jint's event system.
    /// </para>
    /// </remarks>
    private bool FireFrameLoads(Document document)
    {
        var completed = true;
        foreach (var element in DomBrowsingContext.Of(document)?.ChildFrames() ?? [])
        {
            if (DomBrowsingContext.OfFrame(element)?.Active is null) continue;
            FinishFrame(element);
            // A listener can have removed the frame, given it another document or asked for one.
            completed &= DomBrowsingContext.OfFrame(element)?.Active is not { } child
                || !IsNavigating(element) && !DomDocumentState.Of(child).IsInitialAboutBlank && FrameWindows.DocumentRealm(_runtime, child).LoadCompleted;
        }
        return completed;
    }

    // Each event has a turn of its own, as a script has. A time limit in a listener ends that event, and the load goes on (InTurn).
    private void FinishFrame(Element frame)
    {
        if (!ShadowTree.IsConnected(frame, _cancellationToken) || DomBrowsingContext.OfFrame(frame)?.Active is not { } document ||
            DomDocumentState.Of(document).IsInitialAboutBlank) return;
        var dom = FrameWindows.DocumentRealm(_runtime, document);
        // An inserted module can end while the parser waits. CommitFrame asks again after the parse.
        if (dom.LoadCompleted || ModulesFor(document)?.PendingScripts > 0 || _nativeParses.ContainsKey(document)) return;
        var container = DomBrowsingContext.Of(document)?.Parent?.FrameElement;
        if (CanRunFrame(document))
        {
            FrameWindows.ForDocument(_runtime, document);
            using var scope = new RealmScope(_runtime.Engine, dom.OwningRealm);
            if (!dom.DomContentLoaded)
            {
                dom.DomContentLoaded = true;
                if (_runtime.ScriptingEnabled) Events.EventHandlerContentAttributes.InstallBodyHandlers(dom, document);
                InTurn(() => SetFrameReadyState(dom, "interactive"));
                InTurn(() => PageEvents.Fire(_runtime, dom.WrapNode(document), "DOMContentLoaded", bubbles: true));
            }
            if (!FireFrameLoads(document) || dom.LoadCompleted) return;
            dom.LoadCompleted = true;
            // The events of a document that is not fully active any more reach nobody (Realm.IsFullyActive).
            InTurn(() => SetFrameReadyState(dom, "complete"));
            InTurn(() => PageEvents.FireLoadOrUnload(_runtime, dom.WindowTarget!, "load"));
            InTurn(() => PageEvents.FirePageTransition(_runtime, dom.WindowTarget!, "pageshow"));
        }
        else
        {
            if (!FireFrameLoads(document) || dom.LoadCompleted) return;
            dom.LoadCompleted = true;
        }
        // The element hears the end of a document that it still shows. The document around it waits for neither.
        if (ReferenceEquals(DomBrowsingContext.OfFrame(frame)?.Active, document)) InTurn(() => FireAt(frame, "load"));
        if (container is not null) FinishFrame(container);
    }

    private void SetFrameReadyState(DomRealm dom, string state)
    {
        if (dom.ReadyState == state)
        {
            return;
        }
        dom.ReadyState = state;
        PageEvents.Fire(_runtime, dom.WrapNode(dom.Document!), "readystatechange");
    }

    /// <summary>Moves the page's <c>document.readyState</c> and fires <c>readystatechange</c> at the document.</summary>
    /// <param name="state">The readiness to move to.</param>
    /// <param name="recordTiming">
    /// Whether the navigation-timing entry records the moment; <see langword="false"/> for the readiness a
    /// <c>document.open()</c> moves, which belongs to no navigation.
    /// </param>
    internal void SetReadyState(string state, bool recordTiming = true)
    {
        if (string.Equals(_runtime.ReadyState, state, StringComparison.Ordinal))
        {
            return;
        }

        _runtime.ReadyState = state;
        if (recordTiming && _runtime.NavigationTiming is { } navigation)
        {
            if (state == "interactive") navigation.DomInteractive = _runtime.Engine._webApi!.CurrentHighResolutionTime;
            else if (state == "complete") navigation.DomComplete = _runtime.Engine._webApi!.CurrentHighResolutionTime;
        }

        if (_runtime.DocumentWrapper is { } wrapper)
        {
            PageEvents.Fire(_runtime, wrapper, "readystatechange");
        }
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/webappapis.html#integration-with-the-javascript-module-system —
    /// the document's import map, then every module script in document order.
    /// </summary>
    private void RunModules(Document document)
    {
        var loader = ModulesFor(document);
        if (loader is null)
        {
            return;
        }

        var loading = _runtime.LoadToken;
        var modules = new List<Element>();
        var mapSeen = loader.ImportMapElement is not null;

        foreach (var element in NativeElements(document))
        {
            if (!IsHtml(element, "script"))
            {
                continue;
            }

            var script = element;
            var flags = script.GetHtmlState()!.Script!;
            if (!ReferenceEquals(flags.PreparationTimeDocument, document)) continue;
            var type = ScriptType(script);

            if (type == NativeScriptType.ImportMap)
            {
                if (mapSeen)
                {
                    if (!ReferenceEquals(script, loader.ImportMapElement))
                    {
                        Report(
                            PageErrorKind.ReportedError,
                            "A document may declare only one import map; this one was ignored.",
                            _url);
                    }

                    continue;
                }

                mapSeen = true;
                loader.ImportMapElement = script;
                loader.Map = ReadImportMap(script, loader.BaseUrl);
                continue;
            }

            // One that a script inserted runs in the order of the insertions.
            if (type == NativeScriptType.Module && !(_resourceSources.TryGetValue(script, out var source) && source.RunsInOrder))
            {
                modules.Add(script);
            }
        }

        if (!MayPumpForModules)
        {
            RunNext(0);
            return;
        }
        foreach (var script in modules)
        {
            if (IsStopped(loading)) return;
            RunModule(loader, script);
        }

        void RunNext(int index)
        {
            if (index < modules.Count && !IsStopped(loading)) RunModule(loader, modules[index], () => RunNext(index + 1));
        }
    }

    /// <summary>
    /// Reads the document's import map mid-parse, so that a bare specifier a classic script hands to
    /// <c>import()</c> resolves through it.
    /// </summary>
    /// <remarks>
    /// <b>The one place this diverges from HTML on import maps.</b> The standard requires a map to precede
    /// the first module script and makes a later one an error; here the first map found anywhere in the
    /// document applies to every module, because the modules all run after the parse and there is no moment
    /// at which one of them could have resolved without it.
    /// </remarks>
    private void ReadImportMapEarly(Document document)
    {
        if (ModulesFor(document) is not { } loader || loader.ImportMapElement is not null)
        {
            return;
        }

        var script = NativeElements(document).FirstOrDefault(element => IsHtml(element, "script") && ScriptType(element) == NativeScriptType.ImportMap && ReferenceEquals(element.GetHtmlState()!.Script!.PreparationTimeDocument, document));
        if (script is null)
        {
            return;
        }

        loader.ImportMapElement = script;
        loader.Map = ReadImportMap(script, loader.BaseUrl);
    }

    private PageModuleScriptLoader? ModulesFor(Document document)
        => IsFrameDocument(document)
            ? FrameWindows.DocumentRealm(_runtime, document).OwningRealm.ModuleLoader as PageModuleScriptLoader
            : _runtime.Modules;

    private ImportMap? ReadImportMap(Element script, string baseUrl)
    {
        if (!string.IsNullOrEmpty(Attribute(script, "src")))
        {
            // https://html.spec.whatwg.org/multipage/webappapis.html#import-map-processing-model: an import
            // map is inline text, and an external one is a parse error rather than a fetch.
            Report(PageErrorKind.ReportedError, "An import map cannot have a src attribute; this one was ignored.", _url);
            return null;
        }

        var problems = new List<string>();
        var map = ImportMap.Parse(ScriptTextOf(script), baseUrl, problems);

        foreach (var problem in problems)
        {
            Report(PageErrorKind.ReportedError, problem, _url);
        }

        return map;
    }

    /// <summary>
    /// Whether a wait for a module may run the tasks of the page. A frame navigation or an insertion can itself be a job, and
    /// the queued completions of a module run only after it. Under a running script the tasks would run in the middle of that
    /// script.
    /// </summary>
    private bool MayPumpForModules => !_runtime.Engine.Tasks.IsRunningJob && !_runtime.Engine.IsEvaluationInProgress;

    private void RunModule(PageModuleScriptLoader loader, Element script, Action? completed = null, Action? evaluationPending = null)
    {
        var document = script.OwnerDocument!;
        if (IsFrameDocument(document))
        {
            if (!CanRunFrame(document)) { completed?.Invoke(); return; }
            FrameWindows.ForDocument(_runtime, document);
        }
        using var realm = new RealmScope(_runtime.Engine, _runtime.Dom.RealmOfDocument(document).OwningRealm);
        var load = _runtime.LoadToken;
        var state = _resourceSources.GetValue(script, static _ => new ResourceSource());
        if (state.ModuleStarted || load.IsCancellationRequested) { completed?.Invoke(); return; }
        state.ModuleStarted = true;
        var prepared = state.Module ?? PrepareModule(loader, script);
        state.Module = null;
        string specifier;

        if (prepared.Source is { } source)
        {
            // An empty one is an error, and not the URL of the document.
            var resolved = source.Length == 0 ? null : PageUrl.Resolve(source, prepared.BaseUrl);

            if (resolved is null)
            {
                FailSubresource(script, source, "The module script '" + source + "' is not a URL a page can load.");
                completed?.Invoke();
                return;
            }

            specifier = resolved;
        }
        else
        {
            if (string.IsNullOrWhiteSpace(prepared.Text))
            {
                completed?.Invoke();
                return;
            }

            specifier = loader.AddInline(prepared.Text, prepared.BaseUrl);
        }

        ScriptsRun++;

        ModuleImportOperation operation;

        try
        {
            // Starting an import parses and links on this thread, so it is script running and takes a turn of
            // its own. The graph's *load* is not inside it: the pump below brackets each of its own drains,
            // which is where a module's evaluation actually happens.
            using (_runtime.Budget.BeginTurn())
            {
                RecoverNativeMutationNotifications();
                using var deferred = _runtime.Engine.Tasks.DeferTaskDrain();
                loader.StartingUrl = specifier;
                try
                {
                    operation = _runtime.Engine.Modules.StartImport(specifier, referencingModuleLocation: null, evaluationPending);
                }
                finally
                {
                    loader.StartingUrl = null;
                }
            }
        }
        catch (Exception exception) when (PageBudget.IsBudgetFailure(exception))
        {
            Report(PageErrorKind.BudgetExceeded, exception.Message, specifier);
            FireAt(script, "error");
            completed?.Invoke();
            return;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Report(PageErrorKind.ScriptError, "The module script '" + specifier + "' failed: " + exception.Message, specifier);
            FireAt(script, "error");
            completed?.Invoke();
            return;
        }

        if (!MayPumpForModules)
        {
            AwaitModule(loader, script, specifier, operation, completed, load);
            return;
        }

        // The graph loads over the network and settles into the engine's own job queue, so the loop has to
        // give it turns — the same pump a parser-blocking fetch runs, and the reason a page's timers keep
        // firing while its modules load.
        var finished = _pump.PumpUntil(() => operation.IsCompleted || !PageRuntime.IsFullyActive(_runtime.Engine, document), _timeout, load);
        if (load.IsCancellationRequested || !PageRuntime.IsFullyActive(_runtime.Engine, document))
        {
            completed?.Invoke();
            return;
        }

        if (!finished)
        {
            Report(
                PageErrorKind.ScriptError,
                "The module script '" + specifier + "' did not finish loading within "
                + _timeout.TotalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture) + " seconds.",
                specifier);
            FireAt(script, "error");
            completed?.Invoke();
            return;
        }

        CompleteModule(script, specifier, operation);
        completed?.Invoke();
    }

    private void CompleteModule(Element script, string specifier, ModuleImportOperation operation)
    {
        if (operation.IsFaulted)
        {
            var message = operation.Error is { } error ? SafeDescribe(error) : "the module failed to load";
            Report(PageErrorKind.ScriptError, "The module script '" + specifier + "' failed: " + message, specifier);
            FireAt(script, "error");
            return;
        }

        FireAt(script, "load");
    }

    private void AwaitModule(PageModuleScriptLoader loader, Element script, string specifier,
        ModuleImportOperation operation, Action? completed, CancellationToken load)
    {
        var engine = _runtime.Engine;
        var document = script.OwnerDocument!;
        var realm = engine.Realm;
        var settled = false;
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_cancellationToken);
        var wait = new ModuleWait(document, cancellation);
        wait.Finish = () => Finish(timedOut: false);
        _pendingModuleWaits.Add(wait);
        loader.PendingScripts++;
        BeginResourceDelay();
        var finish = ClrFunction.CreateBuiltIn(engine, realm, "", (_, _) =>
        {
            Finish(timedOut: false);
            return JsValue.Undefined;
        }, 0);
        PromiseOperations.PerformPromiseThen(engine, (JsPromise) operation.Promise, finish, finish, resultCapability: null!);
        _ = Task.Delay(_timeout, cancellation.Token).ContinueWith(task =>
        {
            if (!task.IsCompletedSuccessfully) return;
            try { engine.Tasks.Post(() => Finish(timedOut: true)); }
            catch (ObjectDisposedException) { }
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

        void Finish(bool timedOut)
        {
            if (settled || _disposed) return;
            settled = true;
            _pendingModuleWaits.Remove(wait);
            cancellation.Cancel();
            cancellation.Dispose();
            try
            {
                if (_disposed || _cancellationToken.IsCancellationRequested) return;
                using var scope = new RealmScope(engine, realm);
                try
                {
                    if (load.IsCancellationRequested || !PageRuntime.IsFullyActive(engine, document)) return;
                    if (timedOut)
                    {
                        Report(PageErrorKind.ScriptError, "The module script '" + specifier + "' did not finish loading within "
                            + _timeout.TotalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture) + " seconds.", specifier);
                        FireAt(script, "error");
                    }
                    else CompleteModule(script, specifier, operation);
                }
                finally
                {
                    // A limit can stop the handler of the script.
                    completed?.Invoke();
                }
            }
            finally
            {
                loader.PendingScripts--;
                EndResourceDelay();
            }
            if (!_disposed && !load.IsCancellationRequested && IsFrameDocument(document) && FrameWindows.ElementOf(document) is { } frame)
                FinishFrame(frame);
        }
    }

    /// <summary>A module of <see cref="Document"/> that delays the load until <see cref="Finish"/> runs.</summary>
    private sealed class ModuleWait(Document document, CancellationTokenSource cancellation)
    {
        internal Document Document { get; } = document;
        internal CancellationTokenSource Cancellation { get; } = cancellation;
        internal Action? Finish { get; set; }
    }

    /// <summary>
    /// Clears the timers of documents that are not fully active any more, as
    /// <a href="https://html.spec.whatwg.org/multipage/document-lifecycle.html#unloading-document-cleanup-steps">unloading</a> one
    /// does, and stops waiting for their modules, as
    /// <a href="https://html.spec.whatwg.org/multipage/document-lifecycle.html#abort-a-document">aborting</a> one does.
    /// </summary>
    private void EndWorkOfInactiveDocuments()
    {
        _runtime.Engine._webApi?.Timers?.CancelOfInactiveRealms();
        if (_pendingModuleWaits.Count == 0) return;
        var ended = _pendingModuleWaits.Where(wait => !PageRuntime.IsFullyActive(_runtime.Engine, wait.Document)).ToList();
        foreach (var wait in ended) wait.Finish!();
    }

    private static string SafeDescribe(JsValue error)
    {
        try
        {
            return PageRecorder.Diagnostics.Describe(error, null);
        }
        catch (JavaScriptException)
        {
            return "the module failed to load";
        }
    }

    private string BaseUrlOf(Document document)
        => DomDocumentState.BaseUri(document, _runtime.Engine.Constraints.Check, _cancellationToken);

    /// <summary>
    /// Runs a classic script's text, through the process's parse of it when <see cref="BrowserOptions.ShareParsedScripts"/>
    /// allows and the engine parses with the defaults.
    /// </summary>
    /// <remarks>
    /// A bundle every page of a test suite loads is the same program every time, and a prepared script is
    /// shareable between engines; React's two files were parsed again for every page. A script that does not
    /// parse is handed to the engine's own parse, which reports the <c>SyntaxError</c> the way it always has.
    /// </remarks>
    private void ExecuteClassic(string text, string? source, int line, string? baseUrl)
    {
        var engine = _runtime.Engine;
        if (text.Length >= Jint.DevTools.PreparedScriptCache.MinimumLength && _runtime.Options.ShareParsedScripts
            && Jint.DevTools.PreparedScriptCache.Suits(engine.Options))
        {
            Prepared<Acornima.Ast.Script> prepared = default;
            try
            {
                prepared = Jint.DevTools.PreparedScriptCache.GetOrPrepare(
                    text, source, line, engine.Options.Strict, engine.Options.RetainFunctionSourceText);
            }
            catch (ScriptPreparationException)
            {
            }

            if (prepared.IsValid)
            {
                engine.Execute(prepared, baseUrl);
                return;
            }
        }

        engine.Execute(text, source, ParsingFrom(line), baseUrl);
    }

    /// <summary>
    /// The parsing options an inline script gets: the engine's own, plus the position in the document its
    /// text begins at, so a syntax error and a stack frame both name a line of the <i>document</i>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>window-onerror-parse-error.html</c> is what asks for this by name — it asserts line 34, which is
    /// the line of the document its unparsable <c>&lt;script&gt;</c> sits on. The column is deliberately not
    /// offset: this adapter passes the native script source line to <c>ParsingFrom</c>, while columns
    /// remain relative to the script's own line.
    /// </para>
    /// <para>
    /// A script on line 1 takes the engine's cached default parser instead, because an offset of nothing is
    /// what <c>Execute(text, source)</c> already does and building a parser per script is not free.
    /// </para>
    /// </remarks>
    private ScriptParsingOptions? ParsingFrom(int line)
    {
        if (line <= 1)
        {
            return null;
        }

        var defaults = _runtime.Engine.Options.RetainFunctionSourceText
            ? ScriptParsingOptions.RetainingDefault
            : ScriptParsingOptions.Default;

        return defaults with { SourceOffset = Position.From(line, 0) };
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/webappapis.html#report-an-exception, for an exception that
    /// escaped a script this driver ran.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Step 5 before step 6.</b> The <c>error</c> event fires at the global scope first — that is what
    /// reaches <c>window.onerror</c>, a global <c>error</c> listener and <c>&lt;body onerror&gt;</c>, and it
    /// is a no-op on a page whose script registered none of them — and only then is the page's recorder told.
    /// The order is observable: a handler that reads <c>page.Errors</c> through a host binding sees the entry
    /// added after it ran, not before.
    /// </para>
    /// <para>
    /// It runs a listener, so it takes a turn of its own for the reason each script does: a page whose
    /// <c>onerror</c> loops is bounded by its own budget and not by what is left of the enclosing document's.
    /// A budget it exhausts becomes a page error rather than ending the load, which is the same promise
    /// <c>Execute</c> makes for the script that failed in the first place.
    /// </para>
    /// </remarks>
    private void ReportException(JavaScriptException exception, string location)
    {
        try
        {
            using (_runtime.Budget.BeginTurn())
            {
                _runtime.Engine._webApi?.FireGlobalErrorEvent(_runtime.Engine.Realm, exception);
            }
        }
        catch (Exception nested) when (nested is not OperationCanceledException)
        {
            Report(
                PageBudget.IsBudgetFailure(nested) ? PageErrorKind.BudgetExceeded : PageErrorKind.ScriptError,
                nested.Message,
                location);
        }

        Report(PageErrorKind.ScriptError, PageRecorder.Diagnostics.Describe(exception.Error, exception), location);
    }

    private void Report(PageErrorKind kind, string message, string source)
        => _runtime.Recorder.Add(kind, message, source);

    /// <summary>
    /// What erupted out of the pump — a job the diagnostics sink does not cover, or a constraint
    /// aborting one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It is the same debt <c>PageLoop.Pump</c> pays to its own <c>onPumpError</c>: the pump must not end
    /// the load, and what it swallows must not vanish. A constraint abort in particular is the whole reason
    /// this exists — a page bounded by a budget that fires into nothing is a page nobody can debug.
    /// </para>
    /// <para>
    /// A budget stop is also told to the page's watcher, as <c>Page</c>'s own pump tells it: a protocol command
    /// drained by this pump while the parse waits on the network is a task like any other, and one awaiting a
    /// promise of the turn that stopped would otherwise wait for ever (#4619).
    /// </para>
    /// </remarks>
    private void OnPumpError(Exception exception)
    {
        var budget = PageBudget.IsBudgetFailure(exception);
        if (!_runtime.Budget.RepeatsMemoryStop(exception))
        {
            Report(budget ? PageErrorKind.BudgetExceeded : PageErrorKind.UncaughtCallbackError, exception.Message, "ParserDriver");
        }

        if (budget)
        {
            _runtime.Page.Observer?.TaskStopped(exception);
        }
    }

    // Primary parser coordinates are exact. Inserted or mixed text is script-relative.
    private static int LineOf(Element element, string text)
        => element.GetHtmlState()?.Script?.ParserSourceLocation is { Kind: HtmlSourceKind.Primary, Line: > 0 and <= int.MaxValue } source
            ? (int) source.Line : 1;
}
