using System.Net.Http;
using System.Text;
using Jint.Browser.Runtime;
using Jint.Constraints;
using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Modules;
using Jint.WebApi;
using Jint.WebApi.DomException;
using Jint.WebApi.Fetch;
using Jint.WebApi.Performance;
using Jint.WebApi.Workers;

namespace Jint.Browser.Workers;

/// <summary>
/// The module loader a page's workers resolve against: relative to the page's document, fetched over the
/// page's own network position.
/// </summary>
/// <remarks>
/// <para>
/// <b>It blocks, and that is what it is allowed to do.</b> Jint's <c>IModuleLoader</c> is synchronous, and a
/// worker's module graph is loaded on the worker's own thread inside the start job the engine queued there —
/// so the thread that waits is the worker's, and nothing else in the process is held up. The page's loop is
/// not this thread and never enters here.
/// </para>
/// <para>
/// <b>The policy is the context's.</b> The same <c>UrlFilter</c>, cookie jar and client every navigation,
/// subresource and <c>fetch</c> goes through, re-checked per redirect hop — a worker is not a way around the
/// filter that bounds the page that started it.
/// </para>
/// <para>
/// <b>A bare specifier is refused.</b> A worker has no import map, so <c>import 'lodash'</c> has nothing to resolve against:
/// https://html.spec.whatwg.org/multipage/webappapis.html#resolve-a-module-specifier. The URL of <c>new Worker('worker.js')</c>
/// comes here too, and it is a URL and no specifier.
/// </para>
/// </remarks>
internal sealed class PageModuleLoader : ModuleLoader, IModuleReferrerSource
{
    // The base URL of each module that was redirected, by its key.
    private readonly Dictionary<string, string> _baseUrls = new(StringComparer.Ordinal);
    private readonly PageNetwork _network;
    private readonly PageNetworkRecorder _requests;
    private HttpClient _client;
    private readonly Uri _baseUrl;
    private readonly long _maxBytes;
    private readonly TimeSpan _timeout;
    private readonly string? _userAgent;
    private readonly string _credentials;
    private readonly (string Url, string? Referrer)? _workerUrl;
    private readonly Uri? _sharedWorkerUrl;
    private readonly Uri? _creatorReferrer;
    private readonly ReferrerPolicy _creatorReferrerPolicy;
    private bool _mainScriptLoaded;

    internal PageModuleLoader(
        PageNetwork network,
        PageNetworkRecorder requests,
        HttpClient client,
        Uri baseUrl,
        long maxBytes,
        TimeSpan timeout,
        string? userAgent,
        string credentials = "same-origin",
        (string Url, string? Referrer)? workerUrl = null,
        Uri? sharedWorkerUrl = null,
        Uri? creatorReferrer = null,
        ReferrerPolicy creatorReferrerPolicy = ReferrerPolicy.StrictOriginWhenCrossOrigin)
    {
        _userAgent = userAgent;
        _network = network;
        _requests = requests;
        _client = client;
        _baseUrl = baseUrl;
        _maxBytes = maxBytes;
        _timeout = timeout;
        _credentials = credentials;
        _workerUrl = workerUrl;
        _sharedWorkerUrl = sharedWorkerUrl;
        _creatorReferrer = creatorReferrer;
        _creatorReferrerPolicy = creatorReferrerPolicy;
    }

    internal void SetClient(HttpClient client) => _client = client;

    /// <summary>
    /// Tells the host why a script did not load: one <c>importScripts</c> names, whatever stopped it, or the worker's
    /// own when the policy refused it. Script is told no more than that it did not load, so this is where the cause goes.
    /// </summary>
    internal Action<Exception>? LoadFailed { get; set; }

    /// <summary>https://html.spec.whatwg.org/multipage/workers.html#import-scripts-into-worker-global-scope</summary>
    internal JsValue ImportScripts(Engine engine, JsValue[] arguments)
    {
        var urls = new Uri[arguments.Length];
        for (var i = 0; i < urls.Length; i++)
        {
            var parsed = PageUrl.Parse(TypeConverter.ToString(arguments[i]),
                engine.Options.WebApi.Fetch.BaseUrl!.AbsoluteUri);
            if (parsed is null || PageUrl.ToUri(parsed) is not { } uri)
            {
                WebApiErrors.ThrowDomException(engine, engine.Realm, DomExceptionNames.Syntax, "Invalid importScripts URL.");
                return JsValue.Undefined;
            }
            urls[i] = uri;
        }
        foreach (var url in urls)
        {
            string source;
            try
            {
                source = LoadScript(engine, url, "same-origin", classic: true);
            }
            catch (Exception exception) when (!Throw.MustPropagateHostException(exception))
            {
                // The message of the cause can name where a redirect led and what the host's policy is, so script
                // gets the URL it asked for and nothing else, as it does from a browser.
                ReportLoadFailure(engine, "importScripts could not load '" + url.AbsoluteUri + "': " + exception.Message, exception);
                WebApiErrors.ThrowDomException(engine, engine.Realm, DomExceptionNames.Network,
                    "The script at '" + url.AbsoluteUri + "' failed to load.", exception);
                return JsValue.Undefined;
            }
            engine.Execute(source, url.AbsoluteUri);
        }
        return JsValue.Undefined;
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/webappapis.html#fetch-a-single-module-script: the base URL of a module is the URL of
    /// its response.
    /// </summary>
    public string ReferrerOf(string? location)
        => location is null ? _baseUrl.AbsoluteUri : _baseUrls.GetValueOrDefault(location, location);

    /// <inheritdoc />
    public override ResolvedSpecifier Resolve(string? referencingModuleLocation, ModuleRequest moduleRequest)
    {
        var specifier = moduleRequest.Specifier;

        if (string.IsNullOrEmpty(specifier))
        {
            Throw.ModuleResolutionException("Invalid Module Specifier", specifier, referencingModuleLocation);
            return default!;
        }

        // The engine asks with the base URL and not with the location (IModuleReferrerSource), so that is what is compared.
        var referrer = ReferrerOf(referencingModuleLocation);
        var isWorkerUrl = _workerUrl is { } worker && worker.Url == specifier && ReferrerOf(worker.Referrer) == referrer;
        if (!PageUrl.IsUrlSpecifier(specifier) && !isWorkerUrl)
        {
            Throw.ModuleResolutionException("A bare specifier needs an import map, and a worker has none", specifier, referencingModuleLocation);
            return default!;
        }

        var resolved = isWorkerUrl ? PageUrl.Parse(specifier, referrer) : PageUrl.ParseSpecifier(specifier, referrer);

        if (resolved is null)
        {
            Throw.ModuleResolutionException("The specifier could not be resolved against the URL of the module", specifier, referencingModuleLocation);
            return default!;
        }

        // Every URL resolves, for import.meta.resolve(); LoadModuleContents says which of them can be loaded.
        var uri = PageUrl.IsNetworkScheme(resolved) ? PageUrl.ToUri(resolved) : null;
        return new ResolvedSpecifier(moduleRequest, uri?.AbsoluteUri ?? resolved.Serialize(), uri, SpecifierType.RelativeOrAbsolute);
    }

    /// <inheritdoc />
    protected override string LoadModuleContents(Engine engine, ResolvedSpecifier resolved)
    {
        if (resolved.Uri is not { } uri)
        {
            Throw.ModuleResolutionException(
                "A worker resolves its modules over the page's network, so only an http(s) URL or a URL "
                + "relative to one can be imported",
                resolved.ModuleRequest.Specifier,
                parent: null);
            return "";
        }

        return LoadScript(engine, uri, _credentials, cors: true);
    }

    /// <summary>Fetches classic worker source through the module loader's bounded network path.</summary>
    /// <remarks>
    /// https://html.spec.whatwg.org/multipage/webappapis.html#fetch-a-classic-worker-script. <c>cors</c> marks a
    /// module script's <c>cors</c>-mode fetch; a classic script - the worker's own, or one <c>importScripts</c>
    /// asks for - is a no-cors load, run but never read.
    /// </remarks>
    internal string LoadScript(Engine engine, Uri uri, string credentials, bool classic = false, bool cors = false)
    {
        var isMainScript = !_mainScriptLoaded && _sharedWorkerUrl is not null && uri == _sharedWorkerUrl;
        try
        {
            return Load(engine, uri, credentials, isMainScript, classic, cors);
        }
        catch (FetchFailureException exception) when (isMainScript && exception.Kind is FetchFailureKind.PolicyDenied or FetchFailureKind.Cors or FetchFailureKind.Intercepted or FetchFailureKind.BadPort)
        {
            // A script that is missing or wrong is the server's answer, and the worker's error event says enough.
            ReportLoadFailure(engine, "The worker's script '" + uri.AbsoluteUri + "' could not be loaded: " + exception.Message, exception);
            throw;
        }
    }

    private void ReportLoadFailure(Engine engine, string message, Exception cause)
    {
        // A worker that is being terminated gives its loads up, and that is no failure to report.
        if (engine.Constraints.Find<CancellationConstraint>()?.Token.IsCancellationRequested != true)
        {
            LoadFailed?.Invoke(new InvalidOperationException(message, cause));
        }
    }

    private string Load(Engine engine, Uri uri, string credentials, bool isMainScript, bool classic, bool cors)
    {
        bool Allowed(Uri target) => _network.UrlFilter(target)
            && (!isMainScript || PageUrl.OriginOf(target.AbsoluteUri) == PageUrl.OriginOf(_sharedWorkerUrl!.AbsoluteUri));

        if (!Allowed(uri))
        {
            _requests.RecordNotFetched(uri.AbsoluteUri, RequestInitiator.Script, PageRequestKind.Script,
                "the browser context's URL filter refused it");
            throw new FetchFailureException(FetchFailureKind.PolicyDenied, "The page's URL filter refused '" + uri + "'.");
        }

        var url = Jint.WebApi.Url.Parsing.UrlParser.Parse(uri.AbsoluteUri)
            ?? throw new InvalidOperationException("'" + uri + "' is not a URL a page can load.");

        if (SubresourceFetch.PortRefusal(url, engine.Options.WebApi.Fetch.BlockBadPorts) is { } refusal)
        {
            _requests.RecordNotFetched(uri.AbsoluteUri, RequestInitiator.Script, PageRequestKind.Script, refusal.Message, refusal);
            throw refusal;
        }

        var request = new FetchRequestSnapshot
        {
            Method = "GET",
            Url = url,
            Headers = [],
            Body = null,
            BodyContent = null,
            Redirect = "follow",
            Credentials = credentials,
            // Startup uses the outside settings; later loads use the worker settings.
            // https://html.spec.whatwg.org/multipage/webappapis.html#fetch-a-classic-worker-script
            Referrer = (isMainScript ? _creatorReferrer : engine.Options.WebApi.Fetch.Referrer) is { } referrer
                ? Jint.WebApi.Url.Parsing.UrlParser.Parse(referrer.AbsoluteUri) : null,
            ReferrerPolicy = isMainScript ? _creatorReferrerPolicy : engine.Options.WebApi.Fetch.ReferrerPolicy,
            ResourceTiming = ResourceTiming.Start(engine, engine._mainRealm, url.Serialize(excludeFragment: true),
                "script", engine.Options.WebApi.Fetch.Origin, credentials),
        };

        var origin = Jint.WebApi.Url.Parsing.UrlParser.Parse(_baseUrl.AbsoluteUri);
        var policy = new FetchPolicy
        {
            HttpCache = _network.HttpCache,
            AllowedSchemes = ["https", "http"],
            UrlFilter = Allowed,
            BlockBadPorts = engine.Options.WebApi.Fetch.BlockBadPorts,
            MaxResponseBytes = _maxBytes,
            MaxRedirects = 20,
            Origin = origin,
            SameOriginReference = origin,
            CookieJar = _network.CookieJar,
            UserAgent = _userAgent,

            // A module import is a "cors"-mode fetch; without the check a worker could read any other
            // origin's JSON or text through import(), with that origin's cookies from a SharedWorker created
            // with credentials: 'include'.
            // https://html.spec.whatwg.org/multipage/webappapis.html#fetch-a-single-module-script
            EnforceCors = cors,
        };

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            engine.Constraints.Find<CancellationConstraint>()?.Token ?? CancellationToken.None);
        cancellation.CancelAfter(_timeout);

        // Dedicated workers use the page log; shared workers use their independent bounded log.
        var observation = _requests.Observe(RequestInitiator.Script, PageRequestKind.Script);

        try
        {
            // Blocking, on the worker's own thread; see the class remarks.
            using var exchange = FetchTransport
                .SendForStreamAsync(_client, request, policy, cancellation.Token, observation)
                .GetAwaiter()
                .GetResult();

            var bytes = SubresourceFetch.ReadBoundedAsync(exchange.Response, _maxBytes, cancellation.Token).GetAwaiter().GetResult();

            // The debt every SendForStreamAsync caller owes its observer; see FetchObservation.FinalResponse.
            observation?.FinalResponse(exchange);
            observation?.Data(bytes);
            observation?.Completed(bytes.Length);
            request.ResourceTiming?.Complete(bytes.Length);

            if (!exchange.Response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException(
                    "'" + uri + "' answered " + ((int) exchange.Response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture) + ".");
            }

            if (bytes.Length > _maxBytes)
            {
                throw new InvalidOperationException("'" + uri + "' is larger than a page may load.");
            }

            if (classic && !JavaScriptMime.IsJavaScript(
                exchange.Response.Content.Headers.ContentType?.MediaType ?? ""))
            {
                throw new InvalidOperationException("'" + uri + "' did not return a JavaScript MIME type.");
            }

            if (cors && exchange.RequestUri != uri)
            {
                _baseUrls[uri.AbsoluteUri] = exchange.RequestUri.AbsoluteUri;
            }

            if (isMainScript)
            {
                _mainScriptLoaded = true;
                WorkerLocationInstaller.Install(engine, exchange.RequestUri);
                var workerPolicy = ReferrerPolicy.StrictOriginWhenCrossOrigin;
                if (exchange.Response.Headers.TryGetValues("Referrer-Policy", out var values))
                {
                    foreach (var value in values)
                    {
                        foreach (var token in value.Split(','))
                        {
                            if (FetchReferrer.TryParse(token.Trim(), out var parsedPolicy)) workerPolicy = parsedPolicy;
                        }
                    }
                }
                // Rebind an engine-private fetch configuration on the worker thread before script runs.
                // https://html.spec.whatwg.org/multipage/workers.html#run-a-worker
                var webApi = engine.TakePrivateWebApiOptions().WebApi;
                var previous = Options.BeginLiveWebApiConfiguration(webApi);
                try
                {
                    webApi.Fetch.BaseUrl = exchange.RequestUri;
                    webApi.Fetch.Referrer = exchange.RequestUri;
                    webApi.Fetch.ReferrerPolicy = workerPolicy;
                }
                finally
                {
                    Options.EndLiveWebApiConfiguration(previous);
                }
            }

            var text = Encoding.UTF8.GetString(bytes);
            return text.Length != 0 && text[0] == '﻿' ? text[1..] : text;
        }
        catch (Exception exception)
        {
            request.ResourceTiming?.Complete(0, failed: true);
            observation?.Failed(exception.Message, exception);
            throw;
        }
    }
}
