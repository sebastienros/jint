using System.Collections.Concurrent;
using System.Net.Http;
using Jint.HtmlParser;
using Jint.Runtime;
using Jint.Runtime.Modules;
using Jint.WebApi.Fetch;
using Jint.WebApi.Url.Parsing;

namespace Jint.Browser.Runtime.Parsing;

/// <summary>
/// The module loader a page's own module scripts and its <c>import()</c> calls resolve against: the
/// document's base URL, its import map, and the page's network position.
/// </summary>
/// <remarks>
/// <para>
/// <b>It is asynchronous, and that is the whole reason it is not
/// <see cref="Workers.PageModuleLoader"/>.</b> A worker loads its graph on its own thread inside its start
/// job, so blocking there holds nothing else up; a page loads its graph on the thread that owns the engine,
/// the DOM and every timer the page has running, so blocking there would stop the page. Implementing
/// <c>IAsyncModuleLoader</c> means the fetch is started and the engine given back, and the page loop drives
/// the load to completion by pumping — which is what lets a timer fire while a module graph is in flight.
/// </para>
/// <para>
/// <b>An inline <c>&lt;script type="module"&gt;</c> is a module with a URL of its own.</b> It is registered
/// here under the document's URL with a fragment that names it, so that its relative imports resolve against
/// the document exactly as an external module's would, its identity in the module map is its own, and a
/// stack trace names something a reader can find.
/// </para>
/// <para>
/// <b>A bare specifier needs an import map</b>, and without a matching entry it is refused with the reason
/// rather than quietly resolved to a path on the origin — which is what treating <c>lodash</c> as
/// <c>./lodash</c> would do.
/// </para>
/// </remarks>
internal sealed class PageModuleScriptLoader : AsyncModuleLoader, IAsyncModuleLoader, IModuleReferrerSource
{
    private readonly PageNetwork _network;
    private readonly PageNetworkRecorder _requests;
    private readonly EmulationState _emulation;
    private readonly Dictionary<string, string> _inline = new(StringComparer.Ordinal);

    // The base URL of each module whose key is another one: an inline module, and one that was redirected. The second is
    // written on the thread that fetched it.
    private readonly ConcurrentDictionary<string, string> _baseUrls = new(StringComparer.Ordinal);
    private readonly long _maxBytes;
    private readonly bool _shareParses;

    private int _inlineCount;

    internal PageModuleScriptLoader(
        PageNetwork network,
        PageNetworkRecorder requests,
        EmulationState emulation,
        Func<string> baseUrl,
        long maxBytes,
        bool shareParses = false)
    {
        _shareParses = shareParses;
        _emulation = emulation;
        _network = network;
        _requests = requests;
        _maxBytes = maxBytes;
        BaseUrlSource = baseUrl;
    }

    /// <summary>
    /// Loads a module through the process's parse of its text when <see cref="BrowserOptions.ShareParsedScripts"/>
    /// allows it, as classic scripts are: an admin's modules are the same programs on every page of a test suite.
    /// A module that does not parse, or another kind of module, is handed to the engine's own load, which reports
    /// it the way it always has.
    /// </summary>
    void IAsyncModuleLoader.LoadModuleAsync(Engine engine, ResolvedSpecifier resolved, ModuleLoadCompletion completion)
    {
        var request = resolved.ModuleRequest;
        if (!_shareParses || request.IsBytesModule() || request.IsTextModule() || request.IsJsonModule()
            || !Jint.DevTools.PreparedScriptCache.Suits(engine.Options))
        {
            LoadModuleAsync(engine, resolved, completion);
            return;
        }

        var retain = engine.Options.RetainFunctionSourceText;
        var task = LoadModuleContentsAsync(engine, resolved, completion.CancellationToken);
        if (task.IsCompleted)
        {
            Settle(task, resolved, completion, retain);
            return;
        }

        _ = task.ContinueWith(
            t => Settle(t, resolved, completion, retain),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static void Settle(Task<string> task, ResolvedSpecifier resolved, ModuleLoadCompletion completion, bool retain)
    {
        if (task.IsFaulted)
        {
            var exception = task.Exception?.InnerExceptions.Count == 1 ? task.Exception.InnerExceptions[0] : task.Exception;
            completion.SetError(exception ?? new InvalidOperationException("Module load failed"));
            return;
        }

        if (task.IsCanceled)
        {
            if (completion.CancellationToken.IsCancellationRequested)
            {
                completion.SetConstraintError(new OperationCanceledException(completion.CancelledToken));
            }
            else
            {
                completion.SetError(new TaskCanceledException(task));
            }

            return;
        }

        var code = task.Result;
        if (code is not null && code.Length >= PreparedModuleCache.MinimumLength)
        {
            try
            {
                completion.SetSource(code, PreparedModuleCache.GetOrPrepare(code, ModuleFactory.LocationOf(resolved), retain));
                return;
            }
            catch (ScriptPreparationException)
            {
            }
        }

        if (code is null)
        {
            completion.SetError(new InvalidOperationException("'LoadModuleContentsAsync' returned null for '" + resolved.ModuleRequest.Specifier + "'."));
            return;
        }

        completion.SetSource(code);
    }

    /// <summary>
    /// The base URL the document has now. A module script takes it when it is prepared, and an <c>import()</c> takes it when
    /// no script with a URL asks, as from an event handler or from code of the host.
    /// </summary>
    internal string BaseUrl => BaseUrlSource();

    internal Func<string> BaseUrlSource { get; set; }

    /// <summary>The document's import map, or <see langword="null"/> when it declared none.</summary>
    internal ImportMap? Map { get; set; }

    internal Element? ImportMapElement { get; set; }

    /// <summary>
    /// The <c>src</c> of the module script that starts now. An import map is for what scripts import, not for the script element.
    /// </summary>
    internal string? StartingUrl { get; set; }

    internal int PendingScripts { get; set; }

    /// <summary>
    /// What runs the inserted scripts that are not async, the running one first:
    /// https://html.spec.whatwg.org/multipage/scripting.html#list-of-scripts-that-will-execute-in-order-as-soon-as-possible.
    /// </summary>
    internal Queue<Action> InOrder { get; } = new();

    internal PageModuleScriptLoader ForDocument(Func<string> baseUrl)
        => new(_network, _requests, _emulation, baseUrl, _maxBytes);

    /// <summary>Registers an inline module's source with its base URL and answers the specifier that names it.</summary>
    internal string AddInline(string source, string baseUrl)
    {
        var key = baseUrl;
        var url = UrlParser.Parse(key);

        if (url is not null)
        {
            url.Fragment = "jint-inline-module-" + _inlineCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
            key = url.Serialize();
        }
        else
        {
            key += "#jint-inline-module-" + _inlineCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        _inlineCount++;
        _inline[key] = source;
        _baseUrls[key] = baseUrl;
        return key;
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/webappapis.html#resolve-a-module-specifier: the base URL of the script or module that
    /// asks, and without one the base URL of the document.
    /// </summary>
    public string ReferrerOf(string? location)
        => location is not null && _baseUrls.TryGetValue(location, out var baseUrl) ? baseUrl
            : UrlParser.Parse(location ?? "") is null ? BaseUrl
            : location!;

    /// <inheritdoc />
    public override ResolvedSpecifier Resolve(string? referencingModuleLocation, ModuleRequest moduleRequest)
    {
        var specifier = moduleRequest.Specifier;

        if (string.IsNullOrEmpty(specifier))
        {
            Throw.ModuleResolutionException("Invalid Module Specifier", specifier, referencingModuleLocation);
            return default!;
        }

        if (_inline.ContainsKey(specifier))
        {
            return new ResolvedSpecifier(moduleRequest, specifier, Uri: null, SpecifierType.RelativeOrAbsolute);
        }

        // The base URL also chooses the scope of the import map.
        var referrer = ReferrerOf(referencingModuleLocation);
        var url = PageUrl.ParseSpecifier(specifier, referrer);
        string? absolute = null;

        if (string.Equals(specifier, StartingUrl, StringComparison.Ordinal))
        {
            StartingUrl = null;
        }
        else if (Map is { } map)
        {
            absolute = map.Resolve(specifier, url, referrer, out var blocked);
            if (blocked is not null)
            {
                Throw.ModuleResolutionException(blocked, specifier, referencingModuleLocation);
                return default!;
            }
        }

        absolute ??= url?.Serialize();

        if (absolute is null)
        {
            Throw.ModuleResolutionException(
                PageUrl.IsUrlSpecifier(specifier)
                    ? "The specifier could not be resolved against the document's base URL"
                    : "A bare specifier can only be resolved through an import map, and this document's map has no entry for it",
                specifier,
                referencingModuleLocation);
            return default!;
        }

        Uri.TryCreate(absolute, UriKind.Absolute, out var uri);
        return new ResolvedSpecifier(moduleRequest, absolute, uri, SpecifierType.RelativeOrAbsolute);
    }

    /// <inheritdoc />
    protected override async Task<string> LoadModuleContentsAsync(Engine engine, ResolvedSpecifier resolved, CancellationToken cancellationToken)
    {
        if (_inline.TryGetValue(resolved.Key, out var source))
        {
            return source;
        }

        var url = UrlParser.Parse(resolved.Key)
            ?? throw new InvalidOperationException("'" + resolved.Key + "' is not a URL a page can load.");

        if (!PageUrl.IsNetworkScheme(url))
        {
            throw new InvalidOperationException(
                "A page resolves its modules over its own network, so only an http(s) URL can be imported; '"
                + resolved.Key + "' is not one.");
        }

        // Read on the engine thread, which is where a host's client factory is documented to be called.
        var client = _network.ClientFor(engine);
        var referrer = UrlParser.Parse(BaseUrl);

        // The document's origin, never its base URL: a <base href> is the page's to choose, so an origin taken
        // from it would let a page name another origin as its own and skip the CORS check below.
        var origin = engine._webApi?.FetchNetwork.Origin;

        // https://html.spec.whatwg.org/multipage/document-lifecycle.html#abort-a-document drops the tasks of the requests that it
        // cancels, so an import neither fails nor completes then.
        var load = PageRuntime.Find(engine)?.LoadToken ?? CancellationToken.None;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, load);
        FetchedSubresource fetched;
        try
        {
            fetched = await FetchAsync(engine, client, url, referrer, origin, request.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (load.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            throw;
        }

        // https://html.spec.whatwg.org/multipage/webappapis.html#fetch-a-single-module-script step 13: a
        // module whose MIME type is not a JavaScript one is a failure, unlike a classic script, which is
        // fetched with no type check at all.
        if (!IsJavaScript(fetched.ContentType))
        {
            throw new InvalidOperationException(
                "'" + fetched.Url + "' answered with a '" + (fetched.ContentType ?? "")
                + "' content type, and a module script has to be served as JavaScript.");
        }

        // https://html.spec.whatwg.org/multipage/webappapis.html#fetch-a-single-module-script: the base URL of the module is the
        // URL of its response.
        if (!string.Equals(fetched.Url, url.Serialize(excludeFragment: true), StringComparison.Ordinal))
        {
            _baseUrls[resolved.Key] = fetched.Fragment is null ? fetched.Url : fetched.Url + "#" + fetched.Fragment;
        }

        return fetched.Text();
    }

    private Task<FetchedSubresource> FetchAsync(Engine engine, HttpClient client, UrlRecord url, UrlRecord? referrer, UrlRecord? origin,
        CancellationToken cancellationToken)
        => SubresourceFetch.LoadAsync(
            _network,
            client,
            new SubresourceRequest(
                url,
                referrer,
                origin,
                _maxBytes,
                MaxRedirects,
                RequestInitiator.Subresource,
                _emulation.EffectiveUserAgent,
                engine.Options.WebApi.Fetch.BlockBadPorts,
                PageRequestKind.Script,
                Jint.WebApi.Performance.ResourceTiming.Start(engine, engine.Realm,
                    url.Serialize(excludeFragment: true), "script", referrer?.SerializeOrigin(), JsRequest.CredentialsSameOrigin),
                // A module script is fetched in "cors" mode, so a cross-origin one - a JSON or text import
                // that would hand script the bytes above all - needs the other origin's consent.
                EnforceCors: true),
            _requests,
            cancellationToken);

    /// <summary>How many hops a module's redirect chain may follow.</summary>
    private const int MaxRedirects = 20;

    private static bool IsJavaScript(string? contentType)
    {
        if (string.IsNullOrEmpty(contentType))
        {
            return false;
        }

        var essence = MimeType.Parse(contentType)?.Essence;
        return essence is not null && JavaScriptMime.IsJavaScript(essence);
    }
}
