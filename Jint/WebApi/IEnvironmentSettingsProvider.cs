#if NET8_0_OR_GREATER
using Jint.Runtime;
using Jint.WebApi.Url.Parsing;

namespace Jint.WebApi;

/// <summary>
/// A host's answers about the https://html.spec.whatwg.org/multipage/webappapis.html#environment-settings-object
/// of a realm, asked on the engine thread each time a web API needs one.
/// </summary>
/// <remarks>
/// <c>Options.WebApi.Fetch.BaseUrl</c> and <c>Referrer</c> are read once per engine, while a document's base
/// URL and URL move — a <c>&lt;base href&gt;</c>, a <c>pushState</c> — and a child frame has its own. A browser
/// host installs one on <c>WebApiEngineState.EnvironmentSettings</c>; a member that declines leaves the
/// setting the answer, so an engine without one behaves as it always has.
/// </remarks>
internal interface IEnvironmentSettingsProvider
{
    /// <summary>
    /// https://html.spec.whatwg.org/multipage/webappapis.html#api-base-url of <paramref name="realm"/>, or
    /// <see langword="null"/> to leave <c>Options.WebApi.Fetch.BaseUrl</c> the answer.
    /// </summary>
    UrlRecord? ApiBaseUrl(Realm realm);

    /// <summary>
    /// The referrer source of a request from <paramref name="realm"/> whose referrer is <c>"client"</c>, per
    /// https://w3c.github.io/webappsec-referrer-policy/#determine-requests-referrer: <see langword="true"/>
    /// with the URL, or with <see langword="null"/> for no referrer; <see langword="false"/> leaves
    /// <c>Options.WebApi.Fetch.Referrer</c> the answer.
    /// </summary>
    bool TryGetClientReferrer(Realm realm, out UrlRecord? referrer);
}
#endif
