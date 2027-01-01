using System.Net.Http;
using Acornima.Ast;
using Jint.Browser.Dom;
using Jint.Browser.Runtime;
using Jint.Browser.Runtime.Parsing;
using Jint.Constraints;
using Jint.Native;
using Jint.Runtime;
using Jint.WebApi;
using Jint.WebApi.DomException;
using Jint.WebApi.Workers;

namespace Jint.Browser.Workers;

/// <summary>
/// The page's answer to <c>new Worker(...)</c>: one thread per worker, running the documented pump loop.
/// </summary>
/// <remarks>
/// <para>
/// <b>The package is a host, so it may start a thread; the engine never does.</b> That is the whole reason
/// <c>WorkerProvider</c> exists — a worker needs a thread and a pump, and "Jint never starts a thread to run
/// script" is load-bearing across the web-API family. Everything specification-shaped (port entanglement,
/// the worker global, message and error plumbing, <c>terminate()</c>) is the engine's; the thread, the pump
/// and the worker engine's configuration are here.
/// </para>
/// <para>
/// <b>The worker's posture is the page's, and its grants are named one at a time.</b>
/// <c>WorkerRequest.CreateDefaultOptions</c> copies the parent's restrictive settings and withholds every
/// grant — network, storage, further workers — because a worker must never be a way around a hardened page.
/// What is added back here is exactly what a <c>DedicatedWorkerGlobalScope</c> is expected to have:
/// <c>fetch</c> over the same client, filter and jar the page uses, and a module loader against the page's
/// document URL. Storage is deliberately <b>not</b> given: <c>localStorage</c> is not available in a worker
/// in any browser either. Dedicated workers from a non-network document get no module loader, leaving
/// the engine's own <c>FailFastModuleLoader</c>. Shared workers use their already-resolved script URL,
/// including when their first owner is an origin-inheriting <c>about:blank</c> popup.
/// </para>
/// <para>
/// <b>Dedicated threads are counted and bounded by the engine, not here.</b>
/// <c>Options.WebApi.Workers.MaxWorkers</c> is the per-engine backstop; closing the page ends its dedicated
/// connections. Shared workers reuse this pump but are counted and owned by the context's registry, so
/// closing one page does not stop a worker still owned by another document.
/// </para>
/// <para>
/// <b>A worker's turns are bounded the way a page's are.</b> <c>CreateDefaultOptions</c> replays the
/// parent's constraint <i>factories</i>, so a worker has an <c>OperationDeadlineConstraint</c> and — where
/// the page has one — a <c>MemoryLimitConstraint</c> of its own. Each task and its microtasks take these
/// budgets, exactly as in <see cref="Runtime.PageLoop"/>, and start an inherited <c>LimitStatements</c> or
/// <c>LimitExecutionTime</c> again, which is otherwise one allowance for everything that is pumped after the
/// worker's script has started. The three web-API limits are not constraints and do not travel with the
/// posture, so they are named again below.
/// </para>
/// </remarks>
internal sealed class ThreadPerWorkerProvider : WorkerProvider, IClassicWorkerProvider
{
    private readonly Page _page;
    private readonly PageNetwork _network;
    private readonly PageNetworkRecorder _requests;
    private readonly BrowserOptions _options;
    private readonly TimeSpan _pumpIdle;
    private readonly System.Threading.Lock _gate = new();
    private readonly List<WorkerConnection> _live = [];

    private volatile bool _closed;

    internal ThreadPerWorkerProvider(Page page, PageNetwork network, PageNetworkRecorder requests, BrowserOptions options)
    {
        _page = page;
        _network = network;
        _requests = requests;
        _options = options;
        _pumpIdle = options.PumpIdle;
    }

    /// <summary>How many workers of this page are running.</summary>
    internal int LiveCount
    {
        get
        {
            lock (_gate)
            {
                return _live.Count;
            }
        }
    }

    /// <inheritdoc />
    public override Engine? CreateWorkerEngine(WorkerRequest request)
    {
        Uri? classicUrl = null;
        if (request.Type == WorkerType.Classic)
        {
            var runtime = PageRuntime.Find(request.Parent)!;
            var parsed = PageUrl.Parse(request.Specifier, runtime.BaseUri);
            if (parsed is null || PageUrl.ToUri(parsed) is not { } uri)
            {
                WorkerErrors.ThrowDomException(request.Parent, request.Parent.Realm, DomExceptionNames.Syntax,
                    "Failed to construct 'Worker': invalid script URL.");
                return null;
            }
            var origin = DomDocumentMetadata.CreatorOrigin(runtime.Dom).Serialized;
            if (!PageUrl.IsNetworkScheme(parsed) || origin == PageUrl.OpaqueOrigin
                || !string.Equals(PageUrl.OriginOf(uri.AbsoluteUri), origin, StringComparison.Ordinal))
            {
                WorkerErrors.ThrowDomException(request.Parent, request.Parent.Realm, DomExceptionNames.Security,
                    "Failed to construct 'Worker': classic worker scripts require a same-origin HTTP(S) URL.");
            }
            classicUrl = uri;
        }
        return CreateEngine(request, sharedUrl: null, credentials: "same-origin", classicUrl: classicUrl);
    }

    Prepared<Script> IClassicWorkerProvider.LoadClassicScript(Engine worker)
    {
        var loader = (PageModuleLoader) worker.Options.Modules.ModuleLoader;
        var url = worker.Options.WebApi.Fetch.BaseUrl!;
        var source = loader.LoadScript(worker, url, "same-origin", classic: true);
        return worker.ParseForExecution(source, worker.Options.WebApi.Fetch.BaseUrl!.AbsoluteUri, parsingOptions: null);
    }

    JsValue IClassicWorkerProvider.ImportScripts(Engine worker, JsValue[] arguments)
        => ((PageModuleLoader) worker.Options.Modules.ModuleLoader)
            .ImportScripts(worker, arguments, worker.Options.WebApi.Fetch.BaseUrl!.AbsoluteUri);

    internal Engine? CreateSharedWorkerEngine(WorkerRequest request, Uri url, string credentials)
        => CreateEngine(request, url, credentials);

    private Engine? CreateEngine(WorkerRequest request, Uri? sharedUrl, string credentials, Uri? classicUrl = null)
    {
        if (_closed)
        {
            // A page that is closing starts no more threads. Null is a policy refusal, which reaches the
            // script as a SecurityError — the honest answer for "this page is going away".
            return null;
        }

        var options = request.CreateDefaultOptions();
        if (sharedUrl is not null && PageRuntime.Find(request.Parent)?.Cancellation is { } ownerCancellation)
        {
            // One owner's navigation must not cancel an engine still owned by another document.
            // Other host cancellation registrations and every budget factory remain inherited.
            options.RemoveConstraints(constraint => constraint is CancellationConstraint cancellation
                && cancellation.Token == ownerCancellation.Token);
        }

        // The grants, one at a time and each with a reason. Fetch: a worker that cannot fetch is not much of
        // a worker, and it is bounded by the same filter as everything else the page does. Messaging and
        // GlobalEvents are already on — CreateDefaultOptions adds them, because the worker global is built
        // out of them.
        options.WebApi.Features |= WebApiFeatures.Fetch | WebApiFeatures.IndexedDb;
        if (PageStorage.ConfigureCaches(options, _network,
            request.Parent.Options.WebApi.Fetch.Origin ?? PageUrl.OriginOf(_page.Url)))
        {
            options.WebApi.Features |= WebApiFeatures.CacheApi;
        }

        // The three page-sized limits, again. CopySecurityPosture carries the engine's own bounds — the
        // constraint values, the parser bounds, the module-graph bounds, the result limits — but a web-API
        // setting is not one of them and a worker starts from a fresh Options, so a page held to five timers
        // and a small response ceiling would otherwise spawn a worker holding the engine defaults.
        options.WebApi.Timers.MaxActiveTimers = _options.MaxActiveTimers;
        options.WebApi.Fetch.MaxResponseBytes = _options.MaxResponseBytes;
        options.WebApi.Fetch.Timeout = _options.FetchTimeout;

        // A worker is the page making a request, so it says what the page says — the client's user agent
        // override included, which is why this is read from the page's emulation state rather than from
        // BrowserOptions. Read here, once per worker: a worker's engine options are frozen the moment it is
        // built, exactly as its parent document's are.
        options.WebApi.Fetch.UserAgent = _page.Emulation.EffectiveUserAgent;

        // Dedicated workers retain the page client contract; shared workers select a client
        // for their own engine during configuration, without retaining a page-owned client.
        var client = _network.ClientFor(sharedUrl is null ? request.Parent : null);
        options.WebApi.Fetch.HttpClient = client;
        options.WebApi.Fetch.UrlFilter = _network.UrlFilter;
        // A host turns it off in ConfigureEngine, which configures page engines: a worker takes its page's answer.
        options.WebApi.Fetch.BlockBadPorts = request.Parent.Options.WebApi.Fetch.BlockBadPorts;
        options.WebApi.Fetch.CookieJar = _network.CookieJar;
        options.WebApi.Fetch.HttpCache = _network.HttpCache;
        // A worker is the page making a request, and is held to the page's forbidden header lists.
        options.WebApi.Fetch.EnforceForbiddenHeaders = true;
        options.WebApi.Fetch.EnforceCors = true;

        // Shared workers own a bounded log with immutable worker metadata. A page recorder
        // contains page delegates and protocol listeners and must not outlive that page.
        var requests = sharedUrl is null ? _requests : new PageNetworkRecorder(
            _options.MaxRecordedEvents, _options.MaxCapturedResponseBytes,
            static () => "", () => sharedUrl.AbsoluteUri)
        {
            // A shared worker belongs to the context rather than to the page that started it.
            Router = new PageRouter(null, _page.Context.Routes),
        };
#pragma warning disable JINT0002 // FetchObserver is the engine's own network seam.
        options.WebApi.Fetch.Observer = requests;
#pragma warning restore JINT0002

        Uri.TryCreate(_page.Url, UriKind.Absolute, out var documentUrl);
        var entryUrl = sharedUrl ?? classicUrl;
        if (entryUrl is null && PageRuntime.Find(request.Parent) is { } parent
            && PageUrl.Parse(request.Specifier, parent.BaseUri) is { } entry)
        {
            entryUrl = PageUrl.ToUri(entry);
        }
        var baseUrl = sharedUrl ?? classicUrl ?? documentUrl;
        if (baseUrl is not null && (baseUrl.Scheme == Uri.UriSchemeHttp || baseUrl.Scheme == Uri.UriSchemeHttps))
        {
            options.WebApi.Fetch.BaseUrl = baseUrl;
            // Non-Window clients use their creation URL as referrer source.
            // https://w3c.github.io/webappsec-referrer-policy/#determine-requests-referrer
            options.WebApi.Fetch.Referrer = sharedUrl ?? documentUrl;
            options.WebApi.Fetch.Origin = baseUrl.GetLeftPart(UriPartial.Authority);

            options.Host.Factory = static _ => new ImportMetaHost();
            var pageLoader = new PageModuleLoader(
                _network,
                requests,
                client,
                baseUrl,
                options.WebApi.Fetch.MaxResponseBytes,
                options.WebApi.Fetch.Timeout,
                options.WebApi.Fetch.UserAgent,
                credentials,
                sharedUrl is null && classicUrl is null ? (request.Specifier, request.ReferencingLocation) : null,
                entryUrl,
                documentUrl,
                request.Parent.Options.WebApi.Fetch.ReferrerPolicy);
            if (sharedUrl is null)
            {
                // A shared worker's failures go to every page that holds it, which SharedWorkerRun sees to.
                // _page in this lambda would put the provider into the closure that a shared worker's request log keeps.
                var report = PageErrorReporter();
                var name = request.Name;
                pageLoader.LoadFailed = exception => report(exception, name);
            }
            options.Modules.ModuleLoader = pageLoader;
        }

        if (sharedUrl is not null && options.Modules.ModuleLoader is PageModuleLoader loader)
        {
            // Configure before options freeze, using only context-owned state in the retained callback.
            var network = _network;
            options.ConfigureFirstParty(worker =>
            {
                var workerClient = network.ClientFor(worker);
                worker.Options.WebApi.Fetch.HttpClient = workerClient;
                loader.SetClient(workerClient);
            });
        }
        var engine = new Engine(options);
        NavigatorInstaller.InstallWorker(engine, _page.Emulation.AcceptLanguage, request.Parent.Options.Culture);
        PageStorage.InstallCaches(engine, opaque: false);
        PageStorage.InstallIndexedDb(engine, _network,
            request.Parent.Options.WebApi.Fetch.Origin ?? PageUrl.OriginOf(_page.Url));
        PageBudget.For(engine, _options);
        return engine;
    }

    /// <inheritdoc />
    public override void OnWorkerStarted(WorkerConnection connection)
    {
        lock (_gate)
        {
            // Registered before the thread starts, which is the documented order: the moment a pump runs the
            // worker may load, evaluate, call close() and end, so OnWorkerEnded can be invoked before this
            // method returns — and a host that added afterwards would observe the remove before the add.
            _live.Add(connection);
        }

        StartPump(connection, ownerCancellation: PageRuntime.Find(connection.Parent)?.Cancellation?.Token ?? default);
    }

    /// <summary>Records a worker's failure on the page, and does not keep the page alive.</summary>
    private Action<Exception, string> PageErrorReporter()
    {
        var page = new WeakReference<Page>(_page);
        return (exception, name) =>
        {
            if (page.TryGetTarget(out var target)) target.RecordWorkerError(exception, name);
        };
    }

    /// <summary>Uses the same pump for a context-owned worker, without enrolling it in page-wide termination.</summary>
    internal void StartPump(WorkerConnection connection, Action<Exception, string>? reportError = null,
        CancellationToken ownerCancellation = default)
    {
        // Snapshot only the wait and a weak diagnostics destination: the thread must not
        // keep this provider (and its page, engine and request log) alive.
        var idle = _pumpIdle;
        reportError ??= PageErrorReporter();
        var thread = new Thread(() => Pump(connection, idle, reportError, ownerCancellation))
        {
            IsBackground = true,
            Name = "Jint.Browser worker",
        };

        // Thread.Start is the memory-ordering edge the hand-off needs: everything the engine wrote
        // happens-before OnWorkerStarted returns, and this publishes it to the first pump.
        thread.Start();
    }

    /// <inheritdoc />
    /// <remarks>
    /// A signal only, on whichever thread ended the connection — frequently the page's, because
    /// <c>terminate()</c> ends it from there while the worker thread sits inside <c>ProcessTasks</c>. It
    /// must not dispose or pump the worker engine; the loop below observes <c>IsEnded</c> and does both on
    /// the thread that was pumping.
    /// </remarks>
    public override void OnWorkerEnded(WorkerConnection connection, WorkerEndReason reason)
    {
        lock (_gate)
        {
            _live.Remove(connection);
        }
    }

    /// <summary>Ends every worker of this page, which is what closing the page does.</summary>
    /// <remarks>
    /// <c>End()</c> touches only endpoints, a cancellation source and interlocked bookkeeping, so it is safe
    /// from the page's own thread while a worker thread is inside <c>ProcessTasks</c>. Each worker's loop
    /// wakes on the token, leaves, and disposes its engine itself.
    /// </remarks>
    internal void CloseAll()
    {
        _closed = true;

        WorkerConnection[] live;
        lock (_gate)
        {
            live = _live.ToArray();
        }

        foreach (var connection in live)
        {
            try
            {
                connection.End();
            }
            catch (Exception)
            {
                // A connection that cannot be ended is not a reason to leave the rest running.
            }
        }
    }

    private static void Pump(WorkerConnection connection, TimeSpan idle, Action<Exception, string> reportError,
        CancellationToken ownerCancellation)
    {
        var worker = connection.Worker;

        // CreateWorkerEngine installed the task budget before publishing the engine to this thread.
        try
        {
            while (!connection.IsEnded)
            {
                try
                {
                    worker.Tasks.ProcessTask();
                }
                catch (Exception exception) when (PageBudget.IsBudgetFailure(exception))
                {
                    // Recorded on the page, and the worker goes on with a budget of its own — the same
                    // answer the page gives its own drains. Anything else still ends the worker below.
                    reportError(exception, connection.Name);
                }

                if (connection.IsEnded)
                {
                    break;
                }

                var next = worker.Tasks.TimeUntilNextScheduledWork;
                var wait = next is { } due && due < idle ? due : idle;
                if (wait <= TimeSpan.Zero)
                {
                    continue;
                }

                try
                {
                    worker.Tasks.WaitForScheduledWork(wait, connection.TerminationToken);
                }
                catch (OperationCanceledException)
                {
                    // terminate(), or the page closing. The loop leaves through IsEnded on the next turn.
                }
            }
        }
        catch (Exception exception) when (exception is ExecutionCanceledException or OperationCanceledException
            && (connection.TerminationToken.IsCancellationRequested || ownerCancellation.IsCancellationRequested))
        {
            // These tokens describe teardown, not a script failure. Other cancellations and all script
            // errors still reach diagnostics, even if they happen to have the same message.
        }
        catch (Exception exception)
        {
            reportError(exception, connection.Name);
        }
        finally
        {
            try
            {
                // On the pumping thread, after the loop — which is the one place a worker engine may be
                // disposed. Doing it from OnWorkerEnded would be the engine's concurrent-use exception,
                // thrown out of the middle of the page's own script.
                worker.Dispose();
            }
            catch (Exception)
            {
                // A worker that could not be torn down must not take the page's thread with it.
            }
        }
    }
}
