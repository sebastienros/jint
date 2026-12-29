using Jint.Browser.Dom;
using Jint.Browser.Workers;
using Jint.Constraints;
using Jint.DevTools;
using Jint.WebApi;

namespace Jint.Browser.Runtime;

/// <summary>
/// Builds the engine one navigation runs in: the web APIs a page needs, the page's sinks, its network
/// position, its storage partition, its workers and the DOM.
/// </summary>
/// <remarks>
/// <para>
/// One engine per top-level navigation, so "per document" and "per engine" coincide and no
/// <c>WindowProxy</c> is needed: the previous engine's token is cancelled, it is disposed on the page loop,
/// and the new one starts with a clean realm.
/// </para>
/// <para>
/// <b>Every network grant is the context's, not the engine's.</b> The client, the URL filter, the cookie jar
/// and the storage partition are one per <see cref="BrowserContext"/>, so two pages of a context share them
/// and two contexts share nothing — which is what a browser profile is. The base URL, the referrer and the
/// origin are the <i>document</i>'s, so they change with every navigation.
/// </para>
/// <para>
/// <b>Storage is granted only to a document with an origin.</b> A document loaded from <c>about:blank</c>, a
/// <c>data:</c> URL or <see cref="Page.SetContentAsync"/> has an opaque one, so the feature is withheld and
/// two throwing accessors take its place — see <see cref="PageStorage"/>.
/// </para>
/// <para>
/// The host's own configuration runs last, so it can change anything set here, including the feature set,
/// the observer and the filter.
/// </para>
/// </remarks>
internal static class BrowserEngineFactory
{
    internal static Engine Create(PageEngineRequest request)
    {
        var page = request.Page;
        var options = request.Options;
        var recorder = request.Recorder;
        var origin = request.Origin ?? PageUrl.OriginOf(request.Url);
        var opaqueCaches = PageStorage.IsSecureOpaqueUrl(request.Url, origin);

        // One source per engine, cancelled when this document is left or the page closes: it is what the
        // fetch machinery reads through Constraints.Find<CancellationConstraint>(), so a navigation really
        // does abandon whatever the outgoing document had in flight.
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(request.PageClosing);
        var hasStorage = false;

        // The document's own module loader, built before the engine because the engine is built around it.
        // The parser driver fills in its import map, and the page runtime below answers its base URL.
        var modules = new Parsing.PageModuleScriptLoader(
            request.Network,
            request.Requests,
            request.Emulation,
            () => request.Url,
            options.MaxSubresourceBytes,
            options.ShareParsedScripts);

        var engine = new Engine(o =>
        {
            // First, and before anything else this callback writes: the profile is expanded onto a private
            // snapshot before the engine builds anything, and re-expanded over whatever the host's own
            // ConfigureEngine callbacks write below — so it wins over them however they loosen it.
            if (options.EffectiveUntrustedLimits is { } limits)
            {
                o.ForUntrustedCode(limits);
            }
            else
            {
                // With no profile, the same two constraints ForUntrustedCode would have registered are
                // registered here instead, so that one code path in PageBudget brackets a turn either way.
                // Factories rather than instances, which is also what makes a worker inherit them.
                o.AddConstraint(static () => new OperationDeadlineConstraint());

                if (options.MemoryLimit > 0)
                {
                    o.LimitMemory(options.MemoryLimit);
                }
            }

            o.ObserveCancellation(cancellation.Token);

            hasStorage = PageStorage.Configure(o, request.Network, request.SessionStores, origin);

            // What a document may reach the network with. The four network features are one decision, not
            // four: a page is a browsing position, and every one of them is bounded by the same
            // options.WebApi.Fetch group the context configures below - the HttpClient, AllowedSchemes
            // (http admits ws, https admits wss), UrlFilter, MaxRedirects and MaxConcurrentRequests. So a
            // host that has written a network policy for this context has already written the socket's and
            // the stream's, and granting them adds no reach a page did not already have.
            //
            // WebSocket and EventSource are also what Jint.Browser's own protocol layer reports on:
            // Network.webSocketCreated and its three siblings are raised from the socket observer wired a
            // hundred lines below, and an EventSource's stream is in the request log as
            // ResourceType: EventSource. A page that could not open either left both of those unreachable.
            var features = WebApiFeatures.Default
                | WebApiFeatures.XmlHttpRequest
                | WebApiFeatures.Fetch
                | WebApiFeatures.WebSocket
                | WebApiFeatures.EventSource
                | WebApiFeatures.IndexedDb
                | WebApiFeatures.Workers;

            if (hasStorage)
            {
                features |= WebApiFeatures.Storage;
            }

            // Secure origins use the context's partition, never the engine's ephemeral default provider.
            if (PageStorage.ConfigureCaches(o, request.Network, origin) || opaqueCaches)
            {
                features |= WebApiFeatures.CacheApi;
            }

            o.UseWebApis(features);

            // A browser writes every language and knows the history of every time zone, whatever the page asks for or the client
            // emulates.
            o.UseLocalization();

            // The page-sized names for three engine settings, applied here rather than left to the host so
            // that one BrowserOptions is the whole configuration of a page. Before the host's own callbacks
            // below, which is what still lets a host override any of them per engine.
            o.WebApi.Timers.MaxActiveTimers = options.MaxActiveTimers;
            o.WebApi.Fetch.MaxResponseBytes = options.MaxResponseBytes;
            o.WebApi.Fetch.Timeout = options.FetchTimeout;

            // https://chromedevtools.github.io/devtools-protocol/tot/Emulation/#method-setTimezoneOverride
            // and #method-setLocaleOverride. Both are Options a realm's Date and Intl objects are built
            // from, so they are the two overrides that reach a document only by being applied to the engine
            // that document runs in — which is this one, built once per navigation. The commands say so.
            if (request.Emulation.TimeZone is { } timeZone)
            {
                o.TimeZone = timeZone;
            }

            if (request.Emulation.Locale is { } locale)
            {
                o.Culture = locale;
            }

            // https://html.spec.whatwg.org/multipage/webappapis.html#integration-with-the-javascript-module-system:
            // a document can always import, whether from a <script type="module"> or an import() inside a
            // classic script. A host that installs its own loader afterwards replaces this one, and the
            // driver then leaves module scripts alone rather than resolving them against a stranger.
            o.UseModules(modules);
            o.Host.Factory = static _ => new Parsing.ImportMetaHost();

            if (options.RecordErrors)
            {
                // Installing a sink is not only a recording: it is what makes an exception escaping a timer,
                // a listener or a microtask a report instead of an eruption out of the pump.
                o.WebApi.Diagnostics.Sink = new PageRecorder.Diagnostics(recorder);
            }

            if (options.RecordConsoleMessages)
            {
                o.WebApi.Console.Sink = new PageRecorder.Console(recorder);
            }

            if (options.ConsoleSinkDecorator is { } decorateConsole)
            {
                o.WebApi.Console.Sink = decorateConsole(o.WebApi.Console.Sink)
                    ?? throw new InvalidOperationException("The console sink decorator must return a non-null sink.");
            }

            ConfigureFetch(o, request, origin);

            o.WebApi.Workers.Provider = request.Workers;

            // So that a stack trace in a recorded error names the function it came from, and so that the
            // protocol can hand a client the source of a page's own script later.
            o.RetainFunctionSourceText = true;

            foreach (var configure in options.EngineConfiguration)
            {
                configure(o);
            }

            // https://chromedevtools.github.io/devtools-protocol/tot/Runtime/#event-consoleAPICalled: a page
            // target is adopted after its engine is built and re-adopts every document's engine, so the sink
            // a target binds to has to be there already, wrapping whatever the page and the host installed.
            // Outermost and last, so that it sees what every decorator and host callback produced, and
            // skipped when a host's own callback already called UseDevTools. Until a client attaches it only
            // forwards, and asks the engine for no stack trace the inner sink did not want (#4589).
            if (o.WebApi.Console.Sink is not DevToolsConsoleSink)
            {
                o.WebApi.Console.Sink = new DevToolsConsoleSink(o.WebApi.Console.Sink);
            }
        });

        var runtime = PageRuntime.Attach(engine, page, options, recorder, request.Network, request.Requests, request.Emulation, request.Url, request.Referrer);
        runtime.Cancellation = cancellation;
        runtime.Modules = ReferenceEquals(engine.Options.Modules.ModuleLoader, modules) ? modules : null;
        modules.BaseUrlSource = () => runtime.BaseUri;

        // What a script's request resolves a relative URL against and sends as its referrer: the calling
        // realm's document, read when the request is made rather than once here.
        if (engine._webApi is { } webApi)
        {
            webApi.EnvironmentSettings = runtime;
        }

        Dom.Files.FileTransferInstaller.Install(runtime);
        DomBindings.Install(engine);
        runtime.Dom.MaxNodes = options.MaxDomNodes;
        runtime.Dom.ScriptingEnabled = runtime.ScriptingEnabled;
        WindowInstaller.Install(runtime);
        SharedWorkerConstructor.Install(runtime, request.Workers);
        PageStorage.InstallCaches(engine, opaqueCaches);
        PageStorage.InstallIndexedDb(engine, request.Network, origin);

        // Where an activation behaviour's default action goes now that there is a page behind it: a link
        // navigates, a form submits, a file chooser is reported. Without this the events bridge records what
        // it was asked for instead, which is what a binding-only engine gets.
        Events.BrowserEventRealm.Of(engine).ActivationHost = new PageActivationHost(runtime);

        if (!hasStorage)
        {
            PageStorage.InstallOpaque(engine);
        }

        return engine;
    }

#pragma warning disable JINT0002 // FetchObserver is the engine's own network seam; the page's request log is what it is for.
    private static void ConfigureFetch(Options options, PageEngineRequest request, string origin)
    {
        var fetch = options.WebApi.Fetch;

        fetch.UrlFilter = request.Network.UrlFilter;
        fetch.CookieJar = request.Network.CookieJar;
        fetch.HttpCache = request.Network.HttpCache;
        fetch.Observer = request.Requests;

        // A page's script is not the user: it may not set Host, Cookie, Origin and the rest of the
        // forbidden request-headers, nor read a Set-Cookie off a response. Core fetch leaves both to the
        // host, because server-side they are exactly what a script needs; a page is where they belong.
        fetch.EnforceForbiddenHeaders = true;

        // And it is held to the same-origin policy: a fetch, an XMLHttpRequest or an EventSource that leaves the
        // document's origin is CORS-checked, preflighted where it must be, and read through the CORS or opaque
        // filter. So is a module script, which is a cors-mode fetch; the document and its classic subresources are
        // this package's own loads and are not.
        fetch.EnforceCors = true;

        // The socket half of the same recorder. Two engine seams, one page-side consumer: a socket is not a
        // request, so it takes no entry in the log and only reaches the Network domain's own four events.
        fetch.WebSocketObserver = request.Requests.Sockets;

        // https://fetch.spec.whatwg.org/#default-user-agent-value: what this document's fetches, its
        // XMLHttpRequests and — through the worker provider — its workers put on the wire is the same string
        // navigator.userAgent answers. An override a client sets *after* the engine was built reaches the
        // wire through PageNetworkState.Apply, which rewrites the header per hop, and reaches script through
        // Engine.WebApi.UserAgent, which EmulationState publishes to the engine showing the document.
        fetch.UserAgent = request.Emulation.EffectiveUserAgent;
        options.WebApi.Navigator.UserAgent = request.Emulation.EffectiveUserAgent;

        if (request.Network.Client is { } client)
        {
            fetch.HttpClient = client;
        }

        if (request.Network.ClientFactory is { } factory)
        {
            fetch.HttpClientFactory = factory;
        }

        // https://html.spec.whatwg.org/multipage/webappapis.html#api-base-url is the document's *base* URL, and
        // the referrer of a script's request is the document's own URL
        // (https://w3c.github.io/webappsec-referrer-policy/#determine-requests-referrer), never the document it
        // came from. A <base href> and pushState move both after this is read, so Create installs the page
        // runtime to answer per realm; these are only what a realm with no document yet uses.
        var documentUrl = Uri.TryCreate(request.Url, UriKind.Absolute, out var parsed) ? parsed : null;
        fetch.BaseUrl = documentUrl;

        // An opaque origin sends no Origin header and no referrer, and makes every same-origin credentials check
        // fail, which is exactly what a document with no origin should do.
        if (!string.Equals(origin, PageUrl.OpaqueOrigin, StringComparison.Ordinal))
        {
            fetch.Origin = origin;
            fetch.Referrer = documentUrl;
        }
    }
#pragma warning restore JINT0002
}

/// <summary>Everything one page engine is built from, gathered so the factory takes one argument.</summary>
/// <param name="Page">The page the engine belongs to.</param>
/// <param name="Options">What every page of this browser is built from.</param>
/// <param name="Recorder">Where errors and console output go.</param>
/// <param name="Requests">Where the network log goes.</param>
/// <param name="Network">The context's client, filter, jar and storage partition.</param>
/// <param name="Workers">The page's worker provider.</param>
/// <param name="SessionStores">The page's <c>sessionStorage</c>, one store per origin.</param>
/// <param name="Emulation">What a client asked the page to pretend it is.</param>
/// <param name="Url">The document's URL, which is its base URL and decides its origin.</param>
/// <param name="Referrer">The document this one was reached from, or the empty string.</param>
/// <param name="PageClosing">Cancelled when the page closes, so every engine token is linked to it.</param>
/// <param name="Origin">A creator-inherited origin, or null to derive it from the document URL.</param>
internal readonly record struct PageEngineRequest(
    Page Page,
    BrowserOptions Options,
    PageRecorder Recorder,
    PageNetworkRecorder Requests,
    PageNetwork Network,
    ThreadPerWorkerProvider Workers,
    Dictionary<string, Jint.WebApi.StorageProvider> SessionStores,
    EmulationState Emulation,
    string Url,
    string Referrer,
    CancellationToken PageClosing,
    string? Origin = null);
