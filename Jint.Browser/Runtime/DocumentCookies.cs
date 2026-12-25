using System.Text;
using Jint.HtmlParser;
using Jint.WebApi.Fetch;

namespace Jint.Browser.Runtime;

/// <summary>
/// <c>document.cookie</c>, over the same jar every request of the context reads and writes.
/// <para>
/// https://html.spec.whatwg.org/multipage/dom.html#dom-document-cookie
/// </para>
/// </summary>
/// <remarks>
/// <para>
/// <b>One jar, two doors.</b> A cookie a response set is on the next request and in
/// <c>document.cookie</c>; a cookie a script set is on the next request. That is the whole point of the
/// context owning the jar rather than each engine owning one, and it is what makes a login that answers
/// <c>302 Set-Cookie</c> work the way a page expects.
/// </para>
/// <para>
/// <b><c>HttpOnly</c> is enforced here, and it is the reason this is not simply
/// <c>CookieJar.GetCookieHeader</c>.</b> RFC 6265bis §5.5 says a non-HTTP API must not see an
/// <c>HttpOnly</c> cookie and must not overwrite one, which is what makes the attribute worth setting at
/// all; the jar's own interface has no such distinction, because a request is an HTTP API and never needs
/// one. So the default jar is a <see cref="CookieContainerCookieJar"/>, whose container does carry the flag
/// per cookie, and both halves below read it.
/// </para>
/// <para>
/// <b>A host that supplies a jar of its own gets the honest degradation, not a silent one.</b> There is no
/// flag to read on an arbitrary <see cref="CookieJar"/>, so <c>document.cookie</c> falls back to the jar's
/// own two methods — every cookie is visible to script, and a script may overwrite any of them. A host that
/// needs the rule enforced supplies a <see cref="CookieContainerCookieJar"/> (which is also the default) or
/// keeps its <c>HttpOnly</c> cookies out of the jar it hands over.
/// </para>
/// </remarks>
internal static class DocumentCookies
{
    /// <summary>
    /// The <c>name=value</c> pairs a script of <paramref name="document"/>, any document in the page's browsing-context
    /// tree, may see: everything the jar would send, minus the <c>HttpOnly</c> ones.
    /// </summary>
    internal static string Read(PageRuntime runtime, Document document)
    {
        if (runtime.Page.Network is not { } network || ScriptCookies.DocumentUri(document) is not { } uri)
        {
            return "";
        }

        if (network.CookieJar is CookieContainerCookieJar container)
        {
            var builder = new StringBuilder();

            foreach (var cookie in container.GetScriptCookies(uri))
            {
                if (builder.Length != 0)
                {
                    builder.Append("; ");
                }

                builder.Append(cookie.Name).Append('=').Append(cookie.Value);
            }

            return builder.ToString();
        }

        return network.CookieJar.GetCookieHeader(uri) ?? "";
    }

    /// <summary>
    /// Stores one <c>Set-Cookie</c>-shaped string in the same jar, refusing what a non-HTTP API is not allowed to do.
    /// </summary>
    /// <remarks>
    /// Two refusals, both from RFC 6265bis §5.5: a value carrying <c>HttpOnly</c> is ignored outright, and a
    /// value that would replace an existing <c>HttpOnly</c> cookie of the same name, domain and path is ignored too. Both are
    /// silent, as the storage model says — a cookie the browser declines to store is not an exception.
    /// </remarks>
    internal static void Write(PageRuntime runtime, Document document, string header)
    {
        if (runtime.Page.Network is not { } network || ScriptCookies.DocumentUri(document) is not { } uri)
        {
            return;
        }

        if (!SetCookieParser.TryParse(header, out var parsed) || parsed is null)
        {
            return;
        }

        ScriptCookies.Write(network.CookieJar, uri, parsed, header);
    }
}
