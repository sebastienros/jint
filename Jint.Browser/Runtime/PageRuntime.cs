using System.Runtime.CompilerServices;
using Jint.HtmlParser;
using Jint.Browser.Dom;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.WebApi.Url.Parsing;

namespace Jint.Browser.Runtime;

/// <summary>
/// Everything one page keeps on its engine: the document it is showing, its viewport, its window objects and
/// its animation-frame lane.
/// </summary>
/// <remarks>
/// <para>
/// It is stored the way the binding's own per-engine state is — in a
/// <see cref="ConditionalWeakTable{TKey,TValue}"/> keyed on the engine, rather than in
/// <c>Engine.HostDefined</c>, because that slot belongs to the embedder. Every member the window installer
/// puts on a shape reaches it through <see cref="Of"/>, which is what lets those members be static lambdas
/// shared by every engine.
/// </para>
/// <para>
/// One instance exists per engine, and one engine exists per top-level navigation, so "per page runtime" and
/// "per document" coincide. Everything here is touched on the page loop thread only.
/// </para>
/// </remarks>
internal sealed class PageRuntime : Jint.WebApi.IEnvironmentSettingsProvider
{
    private Document? _document;
    private Observers.ObserverRealm? _observers;
    private Observers.ResizeObserverLane? _resizeObservers;
    private CustomElements.CustomElementRegistry? _customElements;
    private Dom.Views.ViewRealm? _views;
    private Jint.Browser.SystemState.SystemStateRealm? _systemState;
    private List<JsMediaQueryList>? _mediaQueryLists;
    private PerformanceNavigation? _navigation;
    internal Jint.WebApi.Performance.JsPerformanceNavigationTiming? NavigationTiming { get; set; }
    private Media.PageImages? _images;


    private PageRuntime(
        Engine engine,
        Page page,
        BrowserOptions options,
        PageRecorder recorder,
        PageNetwork network,
        PageNetworkRecorder requests,
        EmulationState emulation,
        string documentUrl,
        string referrer)
    {
        Engine = engine;
        Page = page;
        Options = options;
        Recorder = recorder;
        Network = network;
        Requests = requests;
        Emulation = emulation;
        Media = emulation.MediaEnvironment;
        Dom = DomRealm.Of(engine);
        Dom.CanUseNodeHostSlots = true;
        Budget = PageBudget.For(engine, options);
        AnimationFrames = new AnimationFrameLane(this);
        DocumentUrl = documentUrl;
        Referrer = referrer;
        MutationObservers = new Observers.MutationObserverLane(this);
        Layout = new Layout.PageLayout(this);

        // The engine was built with this page's user agent already on it; what this adds is the *later*
        // half. `navigator.userAgent` is the engine's own accessor now, so an override a client sets on a
        // document that is already loaded has to be carried across rather than read through - and it is
        // re-pointed here per navigation, because the engine it names is the one showing the document.
        emulation.UserAgentChanged = userAgent => engine.WebApi.UserAgent = userAgent;
    }

    /// <summary>The engine this page runs in.</summary>
    internal Engine Engine { get; }

    /// <summary>https://html.spec.whatwg.org/multipage/document-lifecycle.html#unload-counter</summary>
    internal bool IsUnloading { get; set; }

    /// <summary>The managed identifier of the thread that owns this engine and its document.</summary>
    internal int LoopThreadId { get; } = Environment.CurrentManagedThreadId;

    /// <summary>The page, for the seams that have to reach the host — dialogs and navigation.</summary>
    internal Page Page { get; }

    /// <summary>The browser options every page of this browser was built from.</summary>
    internal BrowserOptions Options { get; }

    /// <summary>Where errors and console output are recorded.</summary>
    internal PageRecorder Recorder { get; }

    /// <summary>The context's client, URL filter, cookie jar and storage partition.</summary>
    internal PageNetwork Network { get; }

    /// <summary>The page's network log, which every document, script and stylesheet load reports to.</summary>
    internal PageNetworkRecorder Requests { get; }

    internal int NavigationType { get; set; }

    internal int NavigationRedirectCount { get; set; }

    internal PerformanceNavigation Navigation => _navigation ??= new PerformanceNavigation(this);

    /// <summary>
    /// The module loader this document's module scripts and <c>import()</c> calls resolve against, or
    /// <see langword="null"/> when a host replaced the engine's loader with one of its own.
    /// </summary>
    internal Parsing.PageModuleScriptLoader? Modules { get; set; }

    /// <summary>
    /// What <c>document.readyState</c> answers: <c>loading</c>, <c>interactive</c> or <c>complete</c>.
    /// </summary>
    internal string ReadyState { get; set; } = "loading";

    /// <summary>What a client asked this page to pretend it is, which outlives this document.</summary>
    internal EmulationState Emulation { get; }

    /// <summary>
    /// Everything a media query of this document is answered from — the viewport, the media type and the
    /// preferences a client emulated.
    /// </summary>
    /// <remarks>
    /// Settable through <see cref="SetMedia"/> only, because a change has to be announced: every
    /// <c>MediaQueryList</c> the page is holding recomputes and fires <c>change</c> if its answer moved.
    /// </remarks>
    internal PageMediaEnvironment Media { get; private set; }

    /// <summary>The viewport this page answers dimension queries from.</summary>
    internal Viewport Viewport => Media.Viewport;

    /// <summary>Whether this document's own scripts run at all.</summary>
    /// <remarks>
    /// <c>Emulation.setScriptExecutionDisabled</c> decides it, and it is fixed for the document: the parse
    /// is what refuses to run a script, so a client that turned scripting off half way through a load has
    /// turned it off for the load after this one. <c>Runtime.evaluate</c> is unaffected either way.
    /// </remarks>
    internal bool ScriptingEnabled => Media.ScriptingEnabled;

    /// <summary>
    /// What <c>document.visibilityState</c> answers, and the negation of what <c>document.hidden</c> does.
    /// </summary>
    /// <remarks>
    /// <b>Visibility and focus are one flag here, and they cannot be anything else.</b> HTML separates them
    /// — a window can be visible and unfocused — but a headless page has no window manager and no second
    /// tab, so the only thing that can move either is a client saying so through
    /// <c>Emulation.setFocusEmulationEnabled</c>. It sets <c>Events.BrowserEventRealm.DocumentHasFocus</c>,
    /// which <c>document.hasFocus()</c> already reads, and this reads the same flag rather than inventing a
    /// second one a client would have no way to move.
    /// </remarks>
    internal string VisibilityState
        => Events.BrowserEventRealm.Of(Engine).DocumentHasFocus ? "visible" : "hidden";

    /// <summary>The DOM binding state of this engine.</summary>
    internal DomRealm Dom { get; }

    /// <summary>
    /// The two constraints one turn of this engine's loop is bracketed with, held here because the engine is
    /// where they were registered and this is what one engine's page state is.
    /// </summary>
    internal PageBudget Budget { get; }

    /// <summary>The <c>requestAnimationFrame</c> lane, run as a batch on the engine's timer queue.</summary>
    internal AnimationFrameLane AnimationFrames { get; }

    private Animations.AnimationRegistry? _animations;
    internal Animations.AnimationRegistry Animations => _animations ??= new Animations.AnimationRegistry(this);
    internal Animations.AnimationRegistry? ExistingAnimations => _animations;

    /// <summary>Where mutation records wait for the microtask checkpoint that delivers them.</summary>
    internal Observers.MutationObserverLane MutationObservers { get; }

    /// <summary>
    /// HTML §4.8.4.3's image requests, one per <c>&lt;img&gt;</c> and per <c>&lt;input type=image&gt;</c>
    /// this document has loaded, built on first use.
    /// </summary>
    /// <remarks>
    /// A document with no images never builds the table, which is why this is lazy where the lanes above are
    /// not: an image is the one subresource kind a page can have none of and still be a page.
    /// </remarks>
    internal Media.PageImages Images => _images ??= new Media.PageImages();

    /// <summary>The image requests this document has made, or <see langword="null"/> if it has made none.</summary>
    /// <remarks>
    /// The read-only half, for the members that must not make a table by being asked: <c>img.complete</c> on
    /// a document with no image requests answers from the attributes alone.
    /// </remarks>
    internal Media.PageImages? ImagesIfLoaded => _images;

    /// <summary>The flat box model of this document, and the virtual scroll offset over it.</summary>
    /// <remarks>
    /// Per document rather than per page, because a navigation starts at the top of the new document and
    /// nothing of the previous one's scroll position survives it — there is no back/forward cache here to
    /// restore one from.
    /// </remarks>
    internal Layout.PageLayout Layout { get; }

    /// <summary>The observer interface objects of this engine, built on first use.</summary>
    internal Observers.ObserverRealm Observers => _observers ??= new Observers.ObserverRealm(this);

    internal Observers.ResizeObserverLane ResizeObservers => _resizeObservers ??= new Observers.ResizeObserverLane(this);

    private List<Cookies.JsCookieStore>? _cookieObservers;

    internal void ObserveCookies(Cookies.JsCookieStore store, bool observe)
    {
        if (observe)
        {
            (_cookieObservers ??= []).Add(store);
        }
        else if (_cookieObservers is { } observers)
        {
            observers.Remove(store);
            if (observers.Count == 0) _cookieObservers = null;
        }
    }

    internal void ProcessCookieChanges()
    {
        if (_cookieObservers is not { } observers) return;
        foreach (var store in observers) store.ProcessChanges();
    }

    internal void UpdateRendering()
    {
        ProcessCookieChanges();
        _resizeObservers?.CheckForChanges();
    }

    /// <summary>
    /// This document's <c>CustomElementRegistry</c> — <c>window.customElements</c> — built on first use.
    /// </summary>
    internal CustomElements.CustomElementRegistry CustomElements
        => _customElements ??= global::Jint.Browser.CustomElements.CustomElementInstaller.Create(this);

    /// <summary>The registry if a page has ever asked for one, and <see langword="null"/> otherwise.</summary>
    /// <remarks>
    /// Every path that merely <i>might</i> concern a custom element reads this rather than
    /// <see cref="CustomElements"/>: a document that never mentions <c>customElements</c> builds no
    /// registry, so it pays nothing for the attribute notifications and the tree walks that serve one.
    /// </remarks>
    internal CustomElements.CustomElementRegistry? CustomElementsIfCreated => _customElements;

    /// <summary>The DOM views of this engine — <c>DOMParser</c>, <c>XMLSerializer</c>, <c>Selection</c>.</summary>
    internal Dom.Views.ViewRealm Views => _views ??= new Dom.Views.ViewRealm(this);
    internal Dom.Views.ViewRealm? ViewsIfCreated => _views;

    /// <summary>The page's navigator objects, screen, notification and visual-viewport interfaces.</summary>
    internal Jint.Browser.SystemState.SystemStateRealm SystemState => _systemState ??= new Jint.Browser.SystemState.SystemStateRealm(this);
    // The same immutable record is assigned to the document before its parser runs.
    // It is available to new-document scripts before the document has been constructed.
    internal DomDocumentOrigin? DocumentCreationOrigin { get; set; }
    internal string? DocumentCreationBaseUrl { get; set; }

    /// <summary>The document this engine is showing, or <see langword="null"/> before the first parse.</summary>
    internal Document? Document
    {
        get => _document;
        set
        {
            Layout.Invalidate();
            if (!ReferenceEquals(_document, value)) _views?.DisconnectSelection();
            _document = value;

            if (value is null)
            {
                DocumentWrapper = null;
                return;
            }

            var metadata = DomDocumentState.Of(value);
            metadata.Url = DocumentUrl;
            metadata.Referrer = Referrer;
            Dom.AssociateDocument(value, associatedGlobal: true);
            var wrapper = Dom.WrapNode(value);
            DocumentWrapper = wrapper;
            WindowInstaller.AttachDocumentMembers(this, wrapper);
        }
    }

    private ObjectInstance? _location;
    internal ObjectInstance Location
    {
        get
        {
            if (_location is null)
            {
                _location = (ObjectInstance) Dom.Wrap(new DomLocation(this), DomInterfaces.Location);
                LocationInstaller.Attach(this, _location);
            }
            return _location;
        }
    }

    /// <summary>The wrapper for <see cref="Document"/>, which is what <c>document</c> answers.</summary>
    internal DomNodeObject? DocumentWrapper { get; private set; }

    /// <summary>The <c>&lt;script&gt;</c> whose text is running, for <c>document.currentScript</c>.</summary>
    internal Parsing.ParserDriver? Parser { get; set; }

    /// <summary>
    /// Tells the page's observer that the displayed document reached a lifecycle phase outside a navigation —
    /// the <c>DOMContentLoaded</c> and <c>load</c> a <c>document.open()</c>/<c>close()</c> pair ends in.
    /// </summary>
    /// <remarks>
    /// Set per committed document by the page, so it names that document's <c>loaderId</c>; never the
    /// navigation's own phase callback, whose waiters already completed for the parse that committed it.
    /// </remarks>
    internal Action<NavigationPhase>? DocumentPhase { get; set; }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/document-lifecycle.html#completely-loaded, for the displayed document: its
    /// <c>load</c> and <c>pageshow</c> have fired. A later <c>document.open()</c> does not take it back.
    /// </summary>
    internal bool CompletelyLoaded { get; set; }

    internal Node? CurrentScript { get; set; }

    /// <summary><c>Window.prototype</c>, which is the global object's <c>[[Prototype]]</c>.</summary>
    internal ObjectInstance? WindowPrototype { get; set; }

    /// <summary><c>MediaQueryList.prototype</c>, shared by everything <c>matchMedia</c> answers.</summary>
    internal ObjectInstance? MediaQueryListPrototype { get; set; }
    internal ObjectInstance? MediaQueryListInterface { get; set; }

    /// <summary><c>window.name</c>, mirrored on the handle for cross-page target selection.</summary>
    internal string WindowName { get => Page.WindowHandle.Name; set => Page.WindowHandle.Name = value; }

    private Dictionary<BrowsingContextHandle, RemoteWindowProxy>? _remoteWindows;

    internal JsValue WindowProxyFor(BrowsingContextHandle handle)
    {
        if (ReferenceEquals(handle, Page.WindowHandle)) return Engine._mainRealm.GlobalObject;
        var windows = _remoteWindows ??= [];
        if (!windows.TryGetValue(handle, out var proxy))
        {
            windows.Add(handle, proxy = new RemoteWindowProxy(this, handle));
        }
        return proxy;
    }

    /// <summary>
    /// The document's URL as the page knows it, which is what <c>location</c>, <c>document.URL</c>,
    /// relative resolution and HTML §4.10.18.6's empty-<c>action</c> default read.
    /// </summary>
    private string _documentUrl = "about:blank";
    internal string DocumentUrl
    {
        get => _documentUrl;
        set
        {
            _documentUrl = value;
            if (_document is { } document) DomDocumentState.Of(document).Url = value;
        }
    }

    /// <summary>What <c>document.referrer</c> answers: the document this one was reached from.</summary>
    private string _referrer = "";
    internal string Referrer
    {
        get => _referrer;
        set
        {
            _referrer = value;
            if (_document is { } document) DomDocumentState.Of(document).Referrer = value;
        }
    }

    /// <summary>
    /// https://dom.spec.whatwg.org/#concept-document-base-url — the document's base URL, which
    /// <c>&lt;base href&gt;</c> moves.
    /// </summary>
    internal string BaseUri => Document is { } document ? DomDocumentState.BaseUri(document) : DocumentUrl;

    /// <summary>The document a window realm of this engine shows — the page's or a child frame's — or null.</summary>
    /// <remarks>
    /// The engine asks this page, as its <see cref="Jint.WebApi.IEnvironmentSettingsProvider"/>, about every
    /// request a script makes, so a <c>&lt;base href&gt;</c> parsed after the engine was built, a
    /// <c>pushState</c> and a child frame's own document all count.
    /// </remarks>
    private Document? DocumentOf(Realm realm)
        => ReferenceEquals(realm, Engine._mainRealm) ? Document : Dom.Find(realm)?.Document;

    /// <summary>https://html.spec.whatwg.org/multipage/webappapis.html#api-base-url of a window: its document's base URL.</summary>
    UrlRecord? Jint.WebApi.IEnvironmentSettingsProvider.ApiBaseUrl(Realm realm)
        => DocumentOf(realm) is { } document
            ? UrlParser.Parse(DomDocumentState.BaseUri(document, Engine.Constraints.Check, Dom.CancellationToken))
            : null;

    /// <summary>
    /// https://w3c.github.io/webappsec-referrer-policy/#determine-requests-referrer, "client", for a window: no
    /// referrer from a document with an opaque origin, its container's URL from a <c>srcdoc</c> document, and
    /// otherwise the document's own current URL — never <c>document.referrer</c>, which is where it came from.
    /// </summary>
    bool Jint.WebApi.IEnvironmentSettingsProvider.TryGetClientReferrer(Realm realm, out UrlRecord? referrer)
    {
        referrer = null;
        if (DocumentOf(realm) is not { } document)
        {
            return false;
        }

        var state = DomDocumentState.Of(document);
        if (state.Origin.IsOpaque)
        {
            return true;
        }

        while (DomDocumentOrigin.MatchesAboutSrcdoc(state.Url) && DomBrowsingContext.Of(document)?.Parent?.Active is { } container)
        {
            document = container;
            state = DomDocumentState.Of(document);
        }

        referrer = UrlParser.Parse(state.Url);
        return true;
    }

    /// <summary><c>history.scrollRestoration</c>, which nothing scrolls and nothing restores.</summary>
    /// <remarks>
    /// Stored and answered so that a router setting it — which many do, on their first line — is not
    /// silently writing to nothing. There is no scrolling here for either value to change.
    /// </remarks>
    internal string ScrollRestoration { get; set; } = "auto";

    /// <summary>
    /// The forms whose entry list is being constructed — HTML's own reentrancy guard, so that a
    /// <c>formdata</c> listener submitting the same form again does not recurse.
    /// </summary>
    internal HashSet<object> SubmittingForms { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Cancelled when this document is left or the page closes, so that everything the engine had in flight
    /// — a <c>fetch</c>, an <c>XMLHttpRequest</c>, a worker's load — is abandoned rather than left to
    /// complete into a realm nobody can reach.
    /// </summary>
    internal CancellationTokenSource? Cancellation { get; set; }

    /// <summary>How long the document may take to load, or <see langword="null"/> for no limit. Set before it loads.</summary>
    internal TimeSpan? LoadLimit { get; set; }

    private CancellationTokenSource? _loads;

    /// <summary>
    /// The token of what the document loads now. It ends when the load of the document is stopped, and with
    /// <see cref="Cancellation"/>. Work that starts takes this token and keeps it: after a stop, new work gets another one.
    /// Loop thread only.
    /// </summary>
    internal CancellationToken LoadToken
        => (_loads ??= CancellationTokenSource.CreateLinkedTokenSource(Cancellation?.Token ?? CancellationToken.None)).Token;

    /// <summary>
    /// Step 2 of https://html.spec.whatwg.org/multipage/document-lifecycle.html#abort-a-document: ends the requests of the
    /// document, also those of its <c>fetch()</c> and <c>XMLHttpRequest</c>, which hear nothing. Script goes on.
    /// </summary>
    internal void CancelLoads()
    {
        _ = LoadToken;
        try
        {
            _loads!.Cancel();
        }
        catch (AggregateException)
        {
            // A registration threw on its way out; the requests are over either way.
        }
        Engine._webApi?.DiscardRequests();
    }

    /// <summary>Lets the document load again after <see cref="CancelLoads"/>.</summary>
    internal void RenewLoads()
    {
        if (_loads is { IsCancellationRequested: true }) _loads = null;
    }

    /// <summary>
    /// Milliseconds since the document's time origin, on the same monotonic clock as
    /// <c>performance.now()</c>, event timestamps and animation frames.
    /// https://drafts.csswg.org/web-animations-1/#document-timelines
    /// </summary>
    internal double Now => Engine._webApi!.CurrentHighResolutionTime;

    /// <summary>
    /// Replaces the whole media environment and tells every <c>MediaQueryList</c> the page is holding.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is the seam the <c>Emulation</c> domain drives, and it takes the environment whole rather than a
    /// viewport or a feature at a time: a query's answer can depend on the viewport <i>and</i> the media type
    /// <i>and</i> a preference, so a change that moved two of them has to reach a <c>change</c> listener once,
    /// with both already in place.
    /// <a href="https://drafts.csswg.org/cssom-view/#dom-mediaquerylist-onchange">CSSOM View</a> fires at a
    /// list whose answer moved and at no other, which is what a page listens for rather than polling.
    /// </para>
    /// <para>
    /// It runs on the page loop, like everything else here, and it dispatches synchronously — a listener runs
    /// before this returns, exactly as it does for any other dispatch.
    /// </para>
    /// <para>
    /// <b>A width or height change runs the resize steps here, at the change.</b> HTML runs them from
    /// <a href="https://html.spec.whatwg.org/multipage/webappapis.html#update-the-rendering">update the
    /// rendering</a>, and this package has no rendering step to wait for; the change is the only moment
    /// there is. The order is that algorithm's: <c>resize</c> at the window
    /// (<a href="https://drafts.csswg.org/cssom-view/#run-the-resize-steps">CSSOM View's resize steps</a>),
    /// then the visual viewport's own <c>resize</c> and the screen orientation, then
    /// <a href="https://drafts.csswg.org/cssom-view/#evaluate-media-queries-and-report-changes">evaluate media
    /// queries and report changes</a>. A device-scale-factor change alone is not a resize. Last, every image
    /// whose source set now selects another candidate is told — HTML's
    /// <a href="https://html.spec.whatwg.org/multipage/images.html#img-environment-changes">reacting to
    /// environment changes</a>, which a user agent may run at any time and this runs on every change.
    /// </para>
    /// </remarks>
    internal void SetMedia(PageMediaEnvironment media)
    {
        if (Media == media)
        {
            return;
        }

        var previous = Media.Viewport;
        Media = media;

        if (previous != media.Viewport)
        {
            if ((previous.Width != media.Viewport.Width || previous.Height != media.Viewport.Height)
                && Engine._webApi?.GlobalEventTarget is { } window)
            {
                PageEvents.Fire(this, window, "resize");
            }

            _systemState?.ViewportChanged();
        }

        if (_mediaQueryLists is not null)
        {
            // A copy, because a listener may call matchMedia and append to the list being walked; a list
            // created during the notification cannot have a stale answer to report.
            foreach (var list in _mediaQueryLists.ToArray())
            {
                list.MediaChanged();
            }
        }

        Parser?.ReactToEnvironmentChange();
    }

    /// <summary>
    /// Remembers a <c>MediaQueryList</c> so that a viewport change can reach it.
    /// </summary>
    /// <remarks>
    /// A strong reference, held for the life of the engine — which is the life of the document. CSSOM View
    /// keeps a list alive while it has a listener and this keeps every one alive, so a page calling
    /// <c>matchMedia</c> in a loop accumulates them. That is bounded by the document rather than unbounded,
    /// and the alternative — a weak reference per list — would cost a resurrection check on every viewport
    /// change to save a few objects per page.
    /// </remarks>
    internal void Track(JsMediaQueryList list) => (_mediaQueryLists ??= []).Add(list);

    /// <summary>Attaches a runtime to a freshly built engine. Called once, on the page loop.</summary>
    internal static PageRuntime Attach(
        Engine engine,
        Page page,
        BrowserOptions options,
        PageRecorder recorder,
        PageNetwork network,
        PageNetworkRecorder requests,
        EmulationState emulation,
        string documentUrl,
        string referrer)
    {
        var runtime = new PageRuntime(engine, page, options, recorder, network, requests, emulation, documentUrl, referrer);
        engine._browserPageRuntime = runtime;
        engine.Tasks.ConfigureTaskStart(() => runtime.Parser?.RecoverNativeMutationNotifications());
        return runtime;
    }

    /// <summary>The runtime of the engine <paramref name="thisObject"/> belongs to.</summary>
    /// <remarks>
    /// Every window member starts here, and a receiver that is not an object of an engine carrying a page
    /// runtime is a <c>TypeError</c> — which is what a browser answers for
    /// <c>Window.prototype.matchMedia.call(null)</c>.
    /// </remarks>
    internal static PageRuntime Of(JsValue thisObject, string member)
    {
        if (thisObject is ObjectInstance instance && instance.Engine._browserPageRuntime is PageRuntime runtime)
        {
            return runtime;
        }

        if (thisObject is ObjectInstance other)
        {
            Throw.TypeError(other.Engine.Realm, "Failed to execute '" + member + "' on 'Window': Illegal invocation");
        }

        Throw.TypeErrorNoEngine("Failed to execute '" + member + "' on 'Window': Illegal invocation");
        return null!;
    }

    /// <summary>The runtime attached to <paramref name="engine"/>, or <see langword="null"/> when it has none.</summary>
    internal static PageRuntime? Find(Engine engine)
        => engine._browserPageRuntime as PageRuntime;

    /// <summary>
    /// The runtime attached to <paramref name="engine"/> when <paramref name="document"/> is the document
    /// that runtime is showing, or <see langword="null"/> for a secondary document in the same engine.
    /// </summary>
    /// <remarks>
    /// A DOM realm can wrap documents made by <c>DOMParser</c>, <c>new Document()</c> and
    /// <c>DOMImplementation</c>. Per-engine state is page state only for <see cref="Document"/> itself;
    /// selecting it for any other wrapped document leaks the page's URL, readiness and storage into a
    /// document with no browsing context.
    /// </remarks>
    internal static PageRuntime? Find(Engine engine, Document? document)
    {
        var runtime = Find(engine);
        return document is not null && ReferenceEquals(runtime?.Document, document) ? runtime : null;
    }

    /// <summary>
    /// The runtime attached to <paramref name="engine"/> when <paramref name="document"/> belongs to the
    /// displayed document's browsing-context tree, or <see langword="null"/> for a detached context.
    /// </summary>
    internal static PageRuntime? FindBrowsingContext(Engine engine, Document? document)
    {
        var runtime = Find(engine);
        var displayedContext = DomBrowsingContext.Of(runtime?.Document);
        if (displayedContext is null || document is null)
        {
            return null;
        }

        for (DomBrowsingContext? context = DomBrowsingContext.Of(document); context is not null; context = context.Parent)
        {
            if (ReferenceEquals(context, displayedContext))
            {
                return runtime;
            }

            // A frame counts only while the document that holds its element is the active one of the context above.
            if (context.Parent?.Active is not { } container || !ReferenceEquals(context.FrameElement?.OwnerDocument, container))
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether <paramref name="document"/> is
    /// <a href="https://html.spec.whatwg.org/multipage/document-sequences.html#fully-active">fully active</a>: it is the
    /// active document of the page's browsing context, or of a frame whose container document is fully active. A document of
    /// <c>DOMParser</c> or <c>createHTMLDocument</c> never is, and one that a navigation replaced, or whose frame was removed,
    /// is not any more.
    /// </summary>
    internal static bool IsFullyActive(Engine engine, Document? document)
        => FindBrowsingContext(engine, document) is not null;

    /// <summary>The page runtime of <paramref name="node"/>'s node document, when it is the displayed one.</summary>
    internal static PageRuntime? Find(Engine engine, Node node)
        => Find(engine, node as Document ?? node.OwnerDocument);
}
