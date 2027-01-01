using System.Diagnostics;
using System.Globalization;
using Jint.Browser.Runtime;
using Jint.Browser.Workers;
using Jint.Diagnostics;
using Jint.Native;
using Jint.Native.Object;
using Jint.Native.Promise;
using Jint.Runtime;
using Jint.Runtime.Interop;
using Jint.WebApi;

namespace Jint.Browser;

/// <summary>
/// One document, one engine and one thread: a page loads content, runs its scripts, and answers questions
/// about the result.
/// </summary>
/// <remarks>
/// <para>
/// <b>Every member here is a request to the page's own thread.</b> Nothing a caller receives is a
/// <c>JsValue</c> or a native DOM node — those belong to the loop that made them — so a result is converted
/// before the returned task completes. That is what makes a <see cref="Page"/> usable from any thread while
/// its engine is used from exactly one.
/// </para>
/// <para>
/// <b>What runs today.</b> A document fetched over <c>http(s)</c>, from a <c>data:</c> URL,
/// <c>about:blank</c> or <see cref="SetContentAsync"/>, with its scripts run the way HTML says: classic
/// scripts inline and external in document order as the parse reaches them, <c>defer</c> and <c>async</c>
/// ones after it, then module scripts against the document's import map, then <c>DOMContentLoaded</c>,
/// <c>load</c> and <c>pageshow</c>. External style sheets load, so <c>getComputedStyle</c> answers from
/// them. Forms submit, history travels, cookies and storage persist, and workers run. What is deliberately
/// not fetched — an image, a frame's document — is in <see cref="Requests"/> with a
/// <see cref="PageRequest.NotFetchedReason"/>.
/// </para>
/// <para>
/// A page is closed with <see cref="CloseAsync"/> or by disposing it, and every call afterwards fails with
/// <see cref="ObjectDisposedException"/> rather than hanging.
/// </para>
/// </remarks>
public sealed partial class Page : IAsyncDisposable
{
    private readonly PageLoop _loop;

    /// <summary>The page's loop, which a parse waiting for a script lets serve the reads a caller is polling with.</summary>
    internal PageLoop Loop => _loop;
    private readonly PageRecorder _recorder;
    private readonly PageNetworkRecorder _requests;
    private readonly BrowserOptions _options;
    private readonly PageNetwork _network;
    private readonly ThreadPerWorkerProvider _workers;

    /// <summary>The page's session history. Touched on the loop thread only.</summary>
    private readonly SessionHistory _history = new();

    /// <summary>
    /// This page's <c>sessionStorage</c>, one store per origin. Touched on the loop thread only, and owned by
    /// the page rather than the context, which is exactly the lifetime the name promises.
    /// </summary>
    private readonly Dictionary<string, StorageProvider> _sessionStores = new(StringComparer.Ordinal);

    /// <summary>How long the network has to stay quiet before a load is called idle.</summary>
    /// <remarks>
    /// Chrome's own half-second, and the number every client's <c>waitUntil: "networkidle"</c> is written
    /// against. It is checked on a timer of the page's own rather than on the loop, because a page with
    /// nothing scheduled does not turn its loop at all and would never notice the quiet.
    /// </remarks>
    private static readonly TimeSpan NetworkQuietPeriod = TimeSpan.FromMilliseconds(500);

    /// <summary>How often the quiet period is looked at once a document has loaded.</summary>
    private static readonly TimeSpan NetworkQuietPoll = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// What every one of this page's loader identifiers starts with, so that two pages never mint the same
    /// one. A client holds a <c>loaderId</c> across a navigation and compares it with the next document's.
    /// </summary>
    private readonly string _loaderIdPrefix = Guid.NewGuid().ToString("N").ToUpperInvariant() + ".";

    /// <summary>The title the watcher was last told, so that only a move is reported. Loop thread only.</summary>
    private string _reportedTitle = "";

    private readonly System.Threading.Lock _idleGate = new();
    private Timer? _idleTimer;
    private string _idleLoaderId = "";

    private volatile IPageObserver? _observer;
    private volatile string _loaderId = "";
    private volatile string _pendingLoaderId = "";
    private volatile PageLoad? _load;
    private volatile string _url = "about:blank";
    private volatile string _referrer = "";
    private volatile PageResponse? _response;
    private volatile Frame _mainFrame;
    private volatile bool _closed;
    private readonly object _closeGate = new();
    private Task? _closeTask;

    private Page(BrowserContext context, BrowserOptions options, PageRecorder recorder, BrowsingContextHandle? windowHandle, bool lazyInitialAboutBlank)
    {
        Context = context;
        WindowHandle = windowHandle ?? new BrowsingContextHandle();
        _options = options;
        _recorder = recorder;
        Emulation = new EmulationState(context.Viewport, options.UserAgent) { TouchEnabled = context.HasTouch };

        // The browser's defaults, then the context's over them, before the loop builds the first engine — so
        // the blank document and the first one navigated to both parse in the emulated media.
        Emulation.ApplyMediaDefaults(options.MediaEmulation);
        Emulation.ApplyMediaDefaults(context.MediaEmulation);
        _requests = new PageNetworkRecorder(options.MaxRecordedEvents, options.MaxCapturedResponseBytes, () => _loaderId, () => _url)
        {
            Router = new PageRouter(_routes, context.Routes),
        };
        _network = context.Network;
        _workers = new ThreadPerWorkerProvider(this, _network, _requests, options);
        _mainFrame = Frame.Detached(this);
        _loop = new PageLoop(
            "Jint.Browser page loop",
            options.PumpIdle,
            () => BuildEngine("about:blank", ""),
            PumpFailed,
            ReportTitleAtEndOfTurn,
            lazyInitialEngine: lazyInitialAboutBlank,
            onInitialEngine: lazyInitialAboutBlank ? InitializeLazyAboutBlank : null);

        // The recorder is built before the page, so it is told here where to read the page's URL from — the
        // same volatile field the network log reads, so an error and a request name one document.
        recorder.DocumentUrl = () => _url;
    }

    private void InitializeLazyAboutBlank(Engine engine)
    {
        try
        {
            LoadInto(engine, "about:blank", "", response: null, referrer: "", onPhase: null, NextLoaderId(), creator: null, signalNavigation: false);
        }
        finally
        {
            // Also when a limit ended the load.
            RecordFirstHistoryEntry(engine);
        }
    }

    /// <summary>
    /// Looks at <c>document.title</c> at the end of one of the loop's turns, and reports a move.
    /// </summary>
    /// <remarks>
    /// <para>Runs on the loop thread, outside the turn's budget bracket. See <see cref="PageLoop"/>.</para>
    /// </remarks>
    private void ReportTitleAtEndOfTurn(Engine engine)
    {
        SignalTurnEnded();

        if (_observer is null)
        {
            return;
        }

        ReportTitle(PageRuntime.Find(engine) is { } runtime ? Dom.DomDocumentReads.Title(runtime.Dom, runtime.Document) : "");
    }

    /// <summary>Tells the watcher the title, if it has moved since the last time it was told.</summary>
    /// <remarks>
    /// The one place <see cref="IPageObserver.TitleChanged"/> is called from, so that the three navigation
    /// phases and every turn of the loop cannot between them report one title more than once. A client
    /// dedupes as well — <c>DevToolsTarget.UpdateInfo</c> raises nothing unless the value moved — but the
    /// watcher is a seam a host may implement, and it is owed one call per move rather than one per look.
    /// The last-reported title is the <i>page's</i>, not a watcher's, so one that registers mid-life reads
    /// the current title for itself — <c>PageTarget</c> does, as the target is created — rather than being
    /// told it here.
    /// </remarks>
    private void ReportTitle(string title)
    {
        if (_observer is not { } observer || string.Equals(_reportedTitle, title, StringComparison.Ordinal))
        {
            return;
        }

        _reportedTitle = title;
        observer.TitleChanged(title);
    }

    /// <summary>Records what erupted from the pump, and tells the watcher when it was a budget stopping a task.</summary>
    /// <remarks>
    /// Runs on the loop, after the stopped task's bracket has closed and before any other turn opens, which is
    /// what lets the watcher name the turn that stopped. A protocol command awaiting a promise of that very
    /// turn is answered from it; see <see cref="IPageObserver.TaskStopped"/>.
    /// </remarks>
    private void PumpFailed(Exception exception)
    {
        _recorder.Add(PumpErrorKind(exception), exception.Message, "PageLoop");

        if (PageBudget.IsBudgetFailure(exception))
        {
            _observer?.TaskStopped(exception);
        }
    }

    /// <summary>What a page calls something that erupts from its pump rather than from a callback.</summary>
    /// <remarks>
    /// A turn that ran out of its budget is not a callback that threw, and a host reading the log needs to
    /// tell "this page's script is in a loop" from "this page's script has a bug".
    /// </remarks>
    private static PageErrorKind PumpErrorKind(Exception exception)
        => PageBudget.IsBudgetFailure(exception) ? PageErrorKind.BudgetExceeded : PageErrorKind.UncaughtCallbackError;

    /// <summary>The context this page belongs to.</summary>
    public BrowserContext Context { get; }

    /// <summary>
    /// What a client asked this page to pretend it is — its viewport, its media, its time zone, its locale.
    /// </summary>
    /// <remarks>
    /// It outlives every document, because that is what an override means: the engine factory reads it when
    /// it builds the next one, and the window installer reads it on every access. The <c>Emulation</c>
    /// domain is what writes it, on the loop thread, and so do the public emulation members —
    /// <see cref="SetViewportAsync(Jint.Browser.Viewport)"/>, <see cref="SetTouchEmulationAsync"/> and
    /// <see cref="EmulateMediaAsync"/> — which are mailbox requests over the same state rather than a second
    /// copy of it.
    /// </remarks>
    internal EmulationState Emulation { get; }

    /// <summary>The page's main frame, whose child frames are listed under it.</summary>
    public Frame MainFrame => _mainFrame;

    /// <summary>The URL of the document currently loaded.</summary>
    /// <remarks>
    /// It follows <c>history.pushState</c> and a fragment navigation as well as a real one, which is what a
    /// page's own <c>location.href</c> does.
    /// </remarks>
    public string Url => _url;

    /// <summary>
    /// The response the current document came from, or <see langword="null"/> when it did not come from one.
    /// </summary>
    /// <remarks>
    /// <c>about:blank</c>, a <c>data:</c> URL and <see cref="SetContentAsync"/> reach no network, so they
    /// have no response. A <c>404</c> does: a status is not a failure, and the error page it carried is the
    /// document.
    /// </remarks>
    public PageResponse? Response => _response;

    /// <summary>Every request the page has made, oldest first — documents, <c>fetch</c>, <c>XMLHttpRequest</c>.</summary>
    /// <remarks>
    /// It spans the page rather than the document, so a navigation does not clear it, and it is ring-bounded
    /// by <see cref="BrowserOptions.MaxRecordedEvents"/>. An entry appears when the first hop goes out, so a
    /// request still in flight is in the list with a status of zero. The bound can drop such an entry as well, and
    /// <see cref="WaitForNetworkIdleAsync"/> waits for the end of its request all the same.
    /// </remarks>
    public IReadOnlyList<PageRequest> Requests => _requests.Requests;

    /// <summary>How many of this page's workers are running.</summary>
    public int Workers => _workers.LiveCount;

    /// <summary>Whether the page has been closed.</summary>
    public bool IsClosed => _closed;

    /// <summary>What the page's scripts got wrong, oldest first, rendered to text on the page's own thread.</summary>
    public IReadOnlyList<PageError> Errors => _recorder.Errors;

    /// <summary>What the page's scripts printed, oldest first, formatted the way a console would.</summary>
    public IReadOnlyList<string> ConsoleMessages => _recorder.ConsoleMessages;

    /// <summary>
    /// What the page's scripts printed, oldest first, each with the level of the <c>console</c> method that
    /// printed it — so a caller can ask for the errors without parsing text.
    /// </summary>
    /// <remarks>The same messages, and the same bound, as <see cref="ConsoleMessages"/>.</remarks>
    public IReadOnlyList<PageConsoleMessage> ConsoleEntries => _recorder.ConsoleEntries;

    /// <summary>Raised when the page calls <c>alert</c>, <c>confirm</c> or <c>prompt</c>.</summary>
    /// <remarks>
    /// The handler runs on the page's own thread, inside the script that opened the dialog, so it must return
    /// without calling back into the page. With no handler the dialog is dismissed.
    /// </remarks>
    public event EventHandler<DialogEventArgs>? DialogOpened;

    /// <summary>Replaces the document with <paramref name="html"/>, parsed as if fetched from a URL.</summary>
    /// <param name="html">The markup to parse.</param>
    /// <param name="baseUrl">The URL the document reports and resolves against; <c>about:blank</c> by default.</param>
    /// <returns>A task that completes when the document has loaded and its scripts have run.</returns>
    /// <remarks>
    /// The document's origin is the base URL's, so content given an <c>https://</c> base URL reaches that
    /// origin's <c>localStorage</c> and cookies exactly as a fetched document would. With no base URL the
    /// origin is opaque.
    /// </remarks>
    /// <exception cref="NavigationFailedException">
    /// The document did not finish loading within 30 seconds. The page shows what had come by then.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public async Task SetContentAsync(string html, string? baseUrl = null)
    {
        ArgumentNullException.ThrowIfNull(html);
        ObjectDisposedException.ThrowIf(_closed, this);

        var url = baseUrl ?? "about:blank";

        // Through the same gate a navigation takes, because it is one: it unloads a document, swaps the
        // engine and adds a history entry, and doing that beside a navigation in flight would race the swap.
        await SetContentCoreAsync(url, html).ConfigureAwait(false);
    }

    /// <summary>Evaluates <paramref name="script"/> in the page and answers the result as a CLR value.</summary>
    /// <param name="script">The script to run; its completion value is what comes back.</param>
    /// <returns>The result converted on the page's thread — never a <c>JsValue</c>.</returns>
    /// <remarks>
    /// <para>
    /// The conversion is the engine's own <c>JsValue.ToObject</c>: a number is a <see cref="double"/>, an
    /// object is a property bag, an array is an <see cref="object"/> array. A JavaScript function converts to
    /// a delegate that would run script, so returning one from a page is not a way to leave its thread — call
    /// it only through another <see cref="EvaluateAsync(string)"/>.
    /// </para>
    /// <para>
    /// A value whose graph is cyclic cannot be converted, and <c>window</c> is the obvious one: it is its own
    /// <c>window</c>, <c>self</c>, <c>top</c> and <c>parent</c>, so converting it is the <c>TypeError</c> that
    /// <c>JSON.stringify(window)</c> is in a browser. So is <c>document</c> in a page with a named frame, because
    /// <c>document.frameName</c> is the window of that frame. Project what you need — <c>document.title</c>,
    /// <c>location.href</c> — rather than the object that holds it.
    /// </para>
    /// <para>
    /// The completion value is taken as it is: a script ending in a promise answers the promise, not what it
    /// settles to. Await it in the script and read the result on the next call, or use
    /// <see cref="WaitForIdleAsync"/> in between.
    /// </para>
    /// </remarks>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public Task<object?> EvaluateAsync(string script)
    {
        ArgumentNullException.ThrowIfNull(script);
        return _loop.PostAsync(engine => engine.Evaluate(script).ToObject());
    }

    /// <summary>Evaluates <paramref name="script"/> and converts its result to <typeparamref name="T"/>.</summary>
    /// <typeparam name="T">The type to convert the result to.</typeparam>
    /// <param name="script">The script to run.</param>
    /// <returns>The converted result, or the default when the script answered <c>null</c> or <c>undefined</c>.</returns>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public Task<T?> EvaluateAsync<T>(string script)
    {
        ArgumentNullException.ThrowIfNull(script);
        return _loop.PostAsync(engine => Convert<T>(engine.Evaluate(script)));
    }

    /// <summary>Evaluates <paramref name="script"/> and awaits its completion value when it is a promise.</summary>
    /// <param name="script">The script to run.</param>
    /// <param name="cancellationToken">Cancellation to observe while a promise is pending.</param>
    /// <returns>The resolved result converted on the page's thread — never a <c>JsValue</c>.</returns>
    /// <remarks>
    /// The synchronous part runs as one page turn. A pending promise then leaves the page loop free to run
    /// its timers, microtasks and network completions; its settlement reaction converts the result on that
    /// same loop, so no engine-owned value crosses the page-thread boundary.
    /// A task that exceeds <see cref="BrowserOptions.MemoryLimit"/> ends everything the page has pending, so a
    /// call that waits then fails with the <see cref="Jint.Runtime.MemoryLimitExceededException"/> too.
    /// </remarks>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public Task<object?> EvaluateAndAwaitAsync(string script, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(script);
        return EvaluateAndAwaitCoreAsync(engine => engine.Evaluate(script), static (_, value) => value.ToObject(), cancellationToken);
    }

    /// <summary>Evaluates <paramref name="script"/>, awaits a promise result, and converts it to <typeparamref name="T"/>.</summary>
    /// <typeparam name="T">The type to convert the resolved result to.</typeparam>
    /// <param name="script">The script to run.</param>
    /// <param name="cancellationToken">Cancellation to observe while a promise is pending.</param>
    /// <returns>The converted resolved result, or the default when it is <c>null</c> or <c>undefined</c>.</returns>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public Task<T?> EvaluateAndAwaitAsync<T>(string script, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(script);
        return EvaluateAndAwaitCoreAsync(engine => engine.Evaluate(script), static (_, value) => Convert<T>(value), cancellationToken);
    }

    private async Task<T> EvaluateAndAwaitCoreAsync<T>(
        Func<Engine, JsValue> evaluate,
        Func<Engine, JsValue, T> convert,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        cancellationToken.ThrowIfCancellationRequested();

        var completion = new TaskCompletionSource<T>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var documentClosing = CancellationToken.None;

        await _loop.PostAsync(engine =>
        {
            documentClosing = _loop.DocumentClosing;
            var value = evaluate(engine);
            if (value is not JsPromise promise)
            {
                completion.TrySetResult(convert(engine, value));
                return;
            }

            var onFulfilled = ClrFunction.CreateBuiltIn(engine, "", (_, arguments) =>
            {
                try
                {
                    completion.TrySetResult(convert(engine, arguments[0]));
                }
                catch (Exception exception)
                {
                    completion.TrySetException(exception);
                }

                return JsValue.Undefined;
            });

            var onRejected = ClrFunction.CreateBuiltIn(engine, "", (_, arguments) =>
            {
                try
                {
                    completion.TrySetException(new InvalidOperationException(
                        "Promise was rejected with value " + Describe(arguments.At(0))));
                }
                catch (Exception exception)
                {
                    // A reaction that throws is a job nobody catches, and the awaiting task would never
                    // settle: whatever went wrong is the answer rather than a hang.
                    completion.TrySetException(exception);
                }

                return JsValue.Undefined;
            });

            PromiseOperations.PerformPromiseThen(
                engine,
                promise,
                onFulfilled,
                onRejected,
                resultCapability: null);

            // The reaction is dropped with its cycle, when another task of the page exceeds the memory limit or the
            // host restores a snapshot. The caller gets that as the failure instead of waiting for ever.
            engine.EventLoop.EndWithCycle(completion, static (wait, exception) => wait.TrySetException(exception));
        }).ConfigureAwait(false);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _loop.Closing,
            documentClosing);
        try
        {
            return await completion.Task.WaitAsync(linked.Token).ConfigureAwait(false);
        }
        finally
        {
            // Changes nothing about a wait that ended with an answer. After a cancelled one it is what takes the wait
            // off the event loop, where it would stay for as long as the page goes on.
            completion.TrySetCanceled(CancellationToken.None);
        }
    }

    /// <summary>The one line a rejected value renders as, read without running any of the page's script.</summary>
    /// <remarks>
    /// <para>
    /// The rejected value belongs to the page, and <c>toString</c>, <c>name</c> and <c>message</c> are all
    /// definable on it - so interpolating it into the message runs whatever a script left there. That is
    /// worse here than in a log statement: the render happens inside a promise reaction, where a throw is a
    /// job nobody catches, so a value whose <c>toString</c> throws left the awaiting task pending for ever.
    /// </para>
    /// <para>
    /// <see cref="ValueSlotReader.ErrorText"/> is the getter-free read the console already uses
    /// (https://github.com/sebastienros/jint/issues/3598): own data property first, the prototype chain for
    /// data properties only, an accessor treated as absent rather than called. A primitive answers from its
    /// own <c>ToString</c>, which runs nothing and - unlike
    /// <see cref="Jint.Runtime.TypeConverter.ToString(JsValue)"/> - does not throw for a symbol.
    /// </para>
    /// </remarks>
    private static string Describe(JsValue reason)
    {
        if (reason is not ObjectInstance error)
        {
            return reason.ToString();
        }

        ValueSlotReader.ErrorText(error, out var name, out var message);
        return ValueSlotReader.ErrorLine(name, message);
    }

    /// <summary>The document's serialized markup, including the doctype.</summary>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public Task<string> ContentAsync()
        => _loop.PostAsync(engine => PageRuntime.Find(engine) is { Document: { } document } runtime
            ? Dom.DomHtmlMarkupFormatter.OuterHtml(runtime.Dom, document) : "");

    /// <summary>The document's title.</summary>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public Task<string> TitleAsync()
        => _loop.PostAsync(engine => PageRuntime.Find(engine) is { } runtime ? Dom.DomDocumentReads.Title(runtime.Dom, runtime.Document) : "");

    /// <summary>Runs the page until it has nothing left to do, or until <paramref name="timeout"/> runs out.</summary>
    /// <param name="timeout">The ceiling on how long to keep pumping.</param>
    /// <returns><see langword="true"/> when the page went idle, <see langword="false"/> when the timeout won.</returns>
    /// <remarks>
    /// <para>
    /// Idle means the engine has no queued job and nothing scheduled — no due timer, no pending animation
    /// frame. A page with a <c>setInterval</c> is never idle, so a timeout is the answer there and not a failure.
    /// </para>
    /// <para>
    /// <b>A request on its way does not hold it</b>, neither a <c>fetch</c> nor the document of a frame: the work
    /// comes with the answer. <see cref="WaitForNetworkIdleAsync"/> waits for requests.
    /// </para>
    /// <para>
    /// <b>It is not a way to wait for a navigation.</b> The wait holds the page's thread for its whole
    /// duration, and a navigation commits by posting to that same thread — so a navigation a script started
    /// would be queued behind this call and never seen by it. <see cref="WaitForNavigationAsync"/> is the one
    /// that waits for that.
    /// </para>
    /// </remarks>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public Task<bool> WaitForIdleAsync(TimeSpan timeout)
    {
        // Not bracketed as one turn: the engine brackets each task and its microtasks. Bracketing the
        // whole wait would charge every drain and every park to one turn's budget and fail a wait longer than
        // BrowserOptions.MaxTaskDuration for no reason at all.
        return _loop.PostAsync(engine => PumpUntilIdle(engine, timeout), bracketed: false);
    }

    /// <summary>Closes the page, disposing its engine and its document on the page's own thread.</summary>
    /// <returns>A task that completes when the page's thread has ended.</returns>
    /// <remarks>
    /// Everything the page had in flight ends with it: the page's cancellation token is cancelled, so a
    /// running <c>fetch</c> or <c>XMLHttpRequest</c> is abandoned at the socket and a navigation a caller was
    /// awaiting fails with <see cref="OperationCanceledException"/>; every worker thread is asked to stop and
    /// disposes its own engine.
    /// </remarks>
    public Task CloseAsync()
    {
        // Before anything is marked as closed, so that the page can still be closed after the refusal.
        if (Layout.PageText.Measuring == this)
        {
            return Task.FromException(Layout.PageText.CalledBack());
        }

        lock (_closeGate) return _closeTask ??= CloseCoreAsync();
    }

    /// <summary>Whether <paramref name="loop"/> is this page's.</summary>
    internal bool RunsOn(PageLoop loop) => _loop == loop;

    private async Task CloseCoreAsync()
    {
        _closed = true;
        Context.Remove(this);

        // Before the loop stops, because a worker's own thread is what disposes its engine and it needs to
        // observe the end. End() touches only endpoints and interlocked bookkeeping, so it is safe from here.
        _workers.CloseAll();

        // The document and the browsing context are the loop thread's, like the engine, so they are released
        // there — in the loop's own teardown rather than as a mailbox request, because a request would queue
        // behind whatever is running and what is running may be the very wait this call is ending.
        await _loop.CloseAsync(engine =>
        {
            if (engine is not null)
            {
                PageRuntime.Find(engine)?.Cancellation?.Cancel();
            }

            Release(_load);
            _load = null;
        }).ConfigureAwait(false);

        FailPendingNavigationWaiters();
        CancelNetworkIdle();
        _loop.Dispose();

        _observer?.Closed();
    }

    /// <summary>
    /// Watches for the network to go quiet after a document has loaded, and says so once.
    /// </summary>
    /// <remarks>
    /// Armed at <see cref="NavigationPhase.Loaded"/> and cancelled by the next navigation or by closing. The
    /// timer is the page's own rather than a job on its loop, because a page with nothing scheduled never
    /// turns that loop and would never notice the quiet; nothing the callback touches belongs to an engine.
    /// </remarks>
    private void ArmNetworkIdle(string loaderId)
    {
        if (_observer is null)
        {
            return;
        }

        lock (_idleGate)
        {
            _idleLoaderId = loaderId;
            _idleTimer ??= new Timer(static state => ((Page) state!).CheckNetworkIdle(), this, Timeout.Infinite, Timeout.Infinite);
            _idleTimer.Change(NetworkQuietPoll, NetworkQuietPoll);
        }
    }

    private void CancelNetworkIdle()
    {
        lock (_idleGate)
        {
            _idleLoaderId = "";
            _idleTimer?.Dispose();
            _idleTimer = null;
        }
    }

    private void CheckNetworkIdle()
    {
        string loaderId;
        lock (_idleGate)
        {
            loaderId = _idleLoaderId;
        }

        if (loaderId.Length == 0 || _closed)
        {
            return;
        }

        var (inFlight, lastChange) = _requests.Activity;
        if (inFlight > 0 || System.Diagnostics.Stopwatch.GetElapsedTime(lastChange) < NetworkQuietPeriod)
        {
            return;
        }

        lock (_idleGate)
        {
            if (!string.Equals(_idleLoaderId, loaderId, StringComparison.Ordinal))
            {
                // A navigation re-armed it while this tick was running; that document's quiet is not this one's.
                return;
            }

            _idleLoaderId = "";
            _idleTimer?.Change(Timeout.Infinite, Timeout.Infinite);
        }

        _observer?.NetworkIdle(loaderId);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync() => await CloseAsync().ConfigureAwait(false);

    /// <summary>
    /// Runs <paramref name="work"/> on the page's own thread with its engine, for callers inside the
    /// assembly that need more than the public surface offers.
    /// </summary>
    /// <remarks>
    /// It is the one door onto the engine, and it is internal because what crosses back out is the caller's
    /// responsibility rather than the type's: a <c>JsValue</c> answered from here would be a value belonging
    /// to a thread the caller is not on. The protocol layer will hold it; today it is what lets the tests
    /// assert engine-level facts — that the global object still has its shared shape — without publishing a
    /// way for an embedder to reach around the page. The callback may write native objects, so geometry
    /// remains query-local throughout it; public script evaluation uses the instrumented bindings instead.
    /// </remarks>
    internal Task<T> RunOnLoopAsync<T>(Func<Engine, T> work) => _loop.PostAsync(engine =>
    {
        using var mutation = PageRuntime.Find(engine)?.Layout.BeginMutation(unknown: true) ?? default;
        return work(engine);
    });

    /// <summary>
    /// Runs instrumented resource publication on the page loop under its normal task budget.
    /// The callback must not write native tree links or attributes: resource revisions own its
    /// invalidation, so it deliberately does not open a layout mutation scope.
    /// </summary>
    internal Task<T> RunResourcePublicationOnLoopAsync<T>(Func<Engine, T> work) => _loop.PostAsync(work);

    /// <summary>
    /// Registers the one thing that hears what the page does, which is what a protocol target is.
    /// </summary>
    /// <param name="observer">The watcher, or <see langword="null"/> to stop watching.</param>
    /// <remarks>
    /// One at a time, because a page has one target. Set it from the page loop — the observer is called from
    /// there and the whole point is that a navigation cannot slip between the registration and the first
    /// call.
    /// </remarks>
    internal void Observe(IPageObserver? observer) => _observer = observer;

    /// <summary>The watcher, for the navigation half of this type.</summary>
    internal IPageObserver? Observer => _observer;

    /// <summary>How many turns this page's loop has taken since the page opened.</summary>
    /// <remarks>
    /// <para>
    /// The one thing on <see cref="Page"/> that is <b>not</b> a mailbox request: it is a volatile read of a
    /// number the loop publishes, safe from any thread and costing the loop nothing to be asked. A turn is a
    /// bracketed mailbox request or a single-task pump pass — <see cref="PageLoop.Turns"/> is the
    /// definition, including what a navigation and a pump each count as.
    /// </para>
    /// <para>
    /// It exists so that a scheduling test can say <i>which turn</i> something happened on rather than only
    /// that it eventually did. Read from the loop thread — from inside a request, or from a host function a
    /// script calls — it is the ordinal of the turn currently running, so two readings that agree happened in
    /// the same turn.
    /// </para>
    /// </remarks>
    internal int LoopTurns => _loop.Turns;

    /// <summary>The identifier of the document currently loaded, which every lifecycle signal carries.</summary>
    internal string LoaderId => _loaderId;

    /// <summary>The identifier the navigation now in flight will give the document it produces.</summary>
    /// <remarks>
    /// What a navigation that produced nothing is reported against: a client is told a navigation started
    /// under one identifier, and a failure has to name that one rather than the document still showing.
    /// </remarks>
    internal string PendingLoaderId => _pendingLoaderId;

    /// <summary>The context's network position, which owns the cookie jar every document read shares.</summary>
    internal PageNetwork Network => _network;

    /// <summary>The page's session history. Reachable from the loop thread only.</summary>
    internal SessionHistory History => _history;

    /// <summary>The page's network log, which is also the seam a protocol client watches requests through.</summary>
    /// <remarks>
    /// Reachable from any thread: everything on it is guarded by its own lock and none of it touches an
    /// engine. It is the page's for the page's whole life, so a navigation neither replaces nor clears it.
    /// </remarks>
    internal PageNetworkRecorder NetworkLog => _requests;

    internal static async Task<Page> CreateAsync(BrowserContext context, BrowserOptions options,
        BrowsingContextHandle? windowHandle = null, CrossPageNavigation? creator = null)
    {
        var lazyInitialAboutBlank = creator is null
            && options.EngineConfiguration.Count == 0
            && options.ConsoleSinkDecorator is null;
        var page = new Page(context, options, new PageRecorder(options.MaxRecordedEvents), windowHandle, lazyInitialAboutBlank);

        try
        {
            await page._loop.StartAsync().ConfigureAwait(false);

            if (!lazyInitialAboutBlank)
            {
                // The loop built an engine on the way up, and it is already the about:blank engine this load
                // wants, so the first document reuses it rather than replacing a realm nothing has run in.
                await page._loop.PostAsync(engine => page.LoadInto(engine, "about:blank", "", response: null,
                    referrer: creator?.Referrer ?? "", onPhase: null, page.NextLoaderId(),
                    creator: creator is null ? null : new DocumentCreationFacts(creator.Origin, creator.BaseUrl),
                    signalNavigation: false)).ConfigureAwait(false);
                await page._loop.PostAsync(page.RecordFirstHistoryEntry).ConfigureAwait(false);
            }
        }
        catch
        {
            // A page nobody received still started a thread and a cancellation source. Whichever of the two
            // exists is released here, because no caller has anything to close.
            page._closed = true;
            await page._loop.CloseAsync().ConfigureAwait(false);
            page._loop.Dispose();
            throw;
        }

        return page;
    }

    /// <summary>Raises <see cref="DialogOpened"/> from the page loop and answers what the handler decided.</summary>
    internal DialogEventArgs RaiseDialog(DialogKind kind, string message, string defaultPromptText)
    {
        var args = new DialogEventArgs(kind, message, defaultPromptText);

        // The watcher first, so that a protocol client's standing decision is the default the host's handler
        // starts from -- and the host second, because a host that attached a handler owns the answer. What
        // the watcher is then told about is what the page is actually about to be given.
        var observer = _observer;
        observer?.DialogOpening(args);
        DialogOpened?.Invoke(this, args);
        observer?.DialogClosed(args);

        return args;
    }

    /// <summary>Records what a worker's pump got wrong, from the worker's own thread.</summary>
    internal void RecordWorkerError(Exception exception, string name)
        => _recorder.Add(PageErrorKind.WorkerError, exception.Message, name.Length == 0 ? "Worker" : name);

    /// <summary>The engine one document runs in, built with that document's URL, origin and referrer.</summary>
    private Engine BuildEngine(string url, string referrer, string? origin = null)
        => BrowserEngineFactory.Create(new PageEngineRequest(
            this,
            _options,
            _recorder,
            _requests,
            _network,
            _workers,
            _sessionStores,
            Emulation,
            url,
            referrer,
            _loop.Closing,
            origin));

    private static void Release(PageLoad? load)
    {
        if (load is null)
        {
            return;
        }

        try
        {
            load.Context.Dispose();
        }
        catch (Exception)
        {
            // A document that could not be torn down is not a reason to fail the navigation that replaced it.
        }
    }

    /// <summary>
    /// Pumps inside one mailbox request until nothing is scheduled, the ceiling runs out, or the page closes.
    /// </summary>
    /// <remarks>
    /// The page's own token is what makes the last of those work: the wait holds the loop for its whole
    /// duration, so a close that could not end it would have to wait out the ceiling before the page's thread
    /// could stop.
    /// </remarks>
    private bool PumpUntilIdle(Engine engine, TimeSpan timeout)
    {
        var started = Stopwatch.GetTimestamp();
        var closing = _loop.Closing;

        while (!closing.IsCancellationRequested)
        {
            try
            {
                engine.Tasks.ProcessTask();
                PageRuntime.Find(engine)?.UpdateRendering();
            }
            catch (Exception exception)
            {
                // A task that fails ends; the wait does not, because the next one has limits of its own and the
                // caller's ceiling is what bounds this loop. Timing alone decides whether a task runs here or in
                // the page's own loop, so its failure is reported the same way in both.
                PumpFailed(exception);
            }

            if (engine.Tasks.TimeUntilNextScheduledWork is not { } next)
            {
                return true;
            }

            var remaining = timeout - Stopwatch.GetElapsedTime(started);
            if (remaining <= TimeSpan.Zero)
            {
                return false;
            }

            if (next > TimeSpan.Zero)
            {
                try
                {
                    engine.Tasks.WaitForScheduledWork(next < remaining ? next : remaining, closing);
                }
                catch (OperationCanceledException)
                {
                    return false;
                }
            }
        }

        return false;
    }

    private static T? Convert<T>(JsValue value)
        => ConvertResult<T>(value.ToObject());

    private static T? ConvertResult<T>(object? converted)
    {
        if (converted is null)
        {
            return default;
        }

        if (converted is T typed)
        {
            return typed;
        }

        // Nullable<T> has TypeCode.Object, so ChangeType would refuse every one of them — and a nullable is
        // exactly what a caller reaches for given that a script answering null or undefined gives a default.
        var target = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        return (T?) System.Convert.ChangeType(converted, target, CultureInfo.InvariantCulture);
    }
}
