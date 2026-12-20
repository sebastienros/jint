#if NET8_0_OR_GREATER
using System.Net.Http;
using Jint.WebApi.Files;

namespace Jint.WebApi.Fetch;

/// <summary>
/// A request's response tainting, https://fetch.spec.whatwg.org/#concept-request-response-tainting — which
/// filter the response a page's script receives goes through.
/// </summary>
/// <remarks>
/// Only an engine whose host turned <c>Options.WebApi.Fetch.EnforceCors</c> on ever taints a response; every
/// other one answers <see cref="Basic"/> throughout, because it has no origin to cross.
/// </remarks>
internal enum ResponseTainting
{
    /// <summary>The request never left its origin: the script sees the whole response.</summary>
    Basic,

    /// <summary>A <c>cors</c>-mode request that left its origin: CORS-checked, and its headers filtered.</summary>
    Cors,

    /// <summary>A <c>no-cors</c>-mode request that left its origin: the script sees an opaque response.</summary>
    Opaque,
}

/// <summary>
/// The CORS protocol, https://fetch.spec.whatwg.org/#http-cors-protocol, as far as the transport and the
/// header guards need it: the safelists, the CORS check, the preflight's verdict and the CORS filter.
/// </summary>
/// <remarks>
/// Engine-free, for the reason <see cref="HeaderList"/> is: the check runs on a transport thread. Nothing here
/// is consulted unless <c>Options.WebApi.Fetch.EnforceCors</c> is on, which <c>Jint.Browser</c> does for a page
/// and its workers; an engine running server-side has no origin for a response to cross.
/// </remarks>
internal static class FetchCors
{
    private const int MaxSafelistedValueLength = 128;
    private const int MaxSafelistedValueSize = 1024;

    private static readonly string[] _safelistedResponseHeaderNames =
        ["cache-control", "content-language", "content-length", "content-type", "expires", "last-modified", "pragma"];

    /// <summary>https://fetch.spec.whatwg.org/#cors-safelisted-method — <c>GET</c>, <c>HEAD</c> or <c>POST</c>.</summary>
    internal static bool IsSafelistedMethod(string method) => method is "GET" or "HEAD" or "POST";

    /// <summary>https://fetch.spec.whatwg.org/#cors-safelisted-request-header.</summary>
    internal static bool IsSafelistedRequestHeader(string name, string value)
    {
        if (value.Length > MaxSafelistedValueLength)
        {
            return false;
        }

        switch (HeaderList.Lowercase(name))
        {
            case "accept":
                return !ContainsUnsafeByte(value);

            case "accept-language":
            case "content-language":
                foreach (var c in value)
                {
                    if (c is not ((>= '0' and <= '9') or (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or ' ' or '*' or ',' or '-' or '.' or ';' or '='))
                    {
                        return false;
                    }
                }

                return true;

            case "content-type":
                if (ContainsUnsafeByte(value) || MimeType.Parse(value) is not { } mime)
                {
                    return false;
                }

                return mime.Essence is "application/x-www-form-urlencoded" or "multipart/form-data" or "text/plain";

            case "range":
                // "parse a single range header value" with allowWhitespace false, and a range start.
                foreach (var c in value)
                {
                    if (HeaderList.IsHttpWhitespace(c))
                    {
                        return false;
                    }
                }

                return BlobUrlFetch.TryParseSingleRange(value, out var start, out _) && start is not null;

            default:
                return false;
        }
    }

    /// <summary>https://fetch.spec.whatwg.org/#no-cors-safelisted-request-header-name.</summary>
    internal static bool IsNoCorsSafelistedRequestHeaderName(string name)
        => HeaderList.Lowercase(name) is "accept" or "accept-language" or "content-language" or "content-type";

    /// <summary>https://fetch.spec.whatwg.org/#no-cors-safelisted-request-header.</summary>
    internal static bool IsNoCorsSafelistedRequestHeader(string name, string value)
        => IsNoCorsSafelistedRequestHeaderName(name) && IsSafelistedRequestHeader(name, value);

    /// <summary>
    /// https://fetch.spec.whatwg.org/#cors-unsafe-request-header-names — the lowercased, sorted, distinct names
    /// a preflight has to ask about.
    /// </summary>
    internal static List<string> UnsafeRequestHeaderNames(List<HeaderEntry> headers)
    {
        var unsafeNames = new List<string>();
        var potentiallyUnsafe = new List<string>();
        var safelistValueSize = 0;

        foreach (var header in headers)
        {
            if (!IsSafelistedRequestHeader(header.LowerName, header.Value))
            {
                unsafeNames.Add(header.LowerName);
            }
            else
            {
                potentiallyUnsafe.Add(header.LowerName);
                safelistValueSize += header.Value.Length;
            }
        }

        if (safelistValueSize > MaxSafelistedValueSize)
        {
            unsafeNames.AddRange(potentiallyUnsafe);
        }

        unsafeNames.Sort(StringComparer.Ordinal);
        for (var i = unsafeNames.Count - 1; i > 0; i--)
        {
            if (string.Equals(unsafeNames[i], unsafeNames[i - 1], StringComparison.Ordinal))
            {
                unsafeNames.RemoveAt(i);
            }
        }

        return unsafeNames;
    }

    /// <summary>
    /// https://fetch.spec.whatwg.org/#cors-check — whether the response lets <paramref name="origin"/> read it.
    /// </summary>
    /// <param name="response">The response, a redirect's included.</param>
    /// <param name="origin">The request's origin, byte-serialized: <c>null</c> for an opaque or tainted one.</param>
    /// <param name="includeCredentials">Whether the request's credentials mode is <c>include</c>.</param>
    internal static bool Check(HttpResponseMessage response, string origin, bool includeCredentials)
    {
        var allowOrigin = Get(response, "access-control-allow-origin");
        if (allowOrigin is null)
        {
            return false;
        }

        if (!includeCredentials && string.Equals(allowOrigin, "*", StringComparison.Ordinal))
        {
            return true;
        }

        if (!string.Equals(allowOrigin, origin, StringComparison.Ordinal))
        {
            return false;
        }

        if (!includeCredentials)
        {
            return true;
        }

        return string.Equals(Get(response, "access-control-allow-credentials"), "true", StringComparison.Ordinal);
    }

    /// <summary>
    /// https://fetch.spec.whatwg.org/#cors-preflight-fetch from its step 7: whether a preflight's answer allows
    /// the request it was asked about.
    /// </summary>
    internal static bool PreflightAllows(
        HttpResponseMessage response,
        string origin,
        bool includeCredentials,
        string method,
        List<string> unsafeHeaderNames)
    {
        var status = (int) response.StatusCode;
        if (status is < 200 or > 299 || !Check(response, origin, includeCredentials))
        {
            return false;
        }

        // "extracting header list values" — a value that does not parse is a network error, not an empty list.
        if (!TryExtract(response, "access-control-allow-methods", out var methods)
            || !TryExtract(response, "access-control-allow-headers", out var headerNames))
        {
            return false;
        }

        if (!IsSafelistedMethod(method)
            && !Has(methods, method, StringComparison.Ordinal)
            && (includeCredentials || !Has(methods, "*", StringComparison.Ordinal)))
        {
            return false;
        }

        var wildcard = !includeCredentials && Has(headerNames, "*", StringComparison.Ordinal);
        foreach (var name in unsafeHeaderNames)
        {
            if (Has(headerNames, name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // https://fetch.spec.whatwg.org/#cors-non-wildcard-request-header-name: `*` never covers Authorization.
            if (!wildcard || string.Equals(name, "authorization", StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The header half of https://fetch.spec.whatwg.org/#concept-filtered-response-cors: only the safelisted
    /// response-header names, and the names <c>Access-Control-Expose-Headers</c> lists, reach script.
    /// </summary>
    internal static void FilterResponseHeaders(List<HeaderEntry> headers, bool includeCredentials)
    {
        var exposed = new List<string>();
        foreach (var header in headers)
        {
            if (string.Equals(header.LowerName, "access-control-expose-headers", StringComparison.Ordinal))
            {
                foreach (var name in FetchValues.GetDecodeAndSplit(header.Value))
                {
                    if (HeaderList.IsName(name))
                    {
                        exposed.Add(name);
                    }
                }
            }
        }

        // https://fetch.spec.whatwg.org/#cors-safelisted-response-header-name: with credentials, `*` is a name.
        var exposeAll = !includeCredentials && Has(exposed, "*", StringComparison.Ordinal);

        headers.RemoveAll(header =>
            FetchValues.IsForbiddenResponseHeaderName(header.LowerName)
            || !(exposeAll
                || Array.IndexOf(_safelistedResponseHeaderNames, header.LowerName) >= 0
                || Has(exposed, header.LowerName, StringComparison.OrdinalIgnoreCase)));
    }

    private static bool Has(List<string> values, string value, StringComparison comparison)
    {
        foreach (var candidate in values)
        {
            if (string.Equals(candidate, value, comparison))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>https://fetch.spec.whatwg.org/#cors-unsafe-request-header-byte.</summary>
    private static bool ContainsUnsafeByte(string value)
    {
        foreach (var c in value)
        {
            if ((c < 0x20 && c != '\t') || c is '"' or '(' or ')' or ':' or '<' or '>' or '?' or '@' or '[' or '\\' or ']' or '{' or '}' or (char) 0x7F)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>"Get" a header from a response: every value of the name, combined with <c>", "</c>.</summary>
    private static string? Get(HttpResponseMessage response, string name)
    {
        if (!response.Headers.NonValidated.TryGetValues(name, out var values)
            && !response.Content.Headers.NonValidated.TryGetValues(name, out values))
        {
            return null;
        }

        return string.Join(", ", values);
    }

    /// <summary>
    /// https://fetch.spec.whatwg.org/#extract-header-list-values for a list of tokens: an absent header is an
    /// empty list, and a piece that is not a token makes the whole value a failure.
    /// </summary>
    private static bool TryExtract(HttpResponseMessage response, string name, out List<string> values)
    {
        values = [];
        if (Get(response, name) is not { } combined)
        {
            return true;
        }

        foreach (var piece in FetchValues.GetDecodeAndSplit(combined))
        {
            if (piece.Length == 0)
            {
                continue;
            }

            if (!HeaderList.IsName(piece))
            {
                return false;
            }

            values.Add(piece);
        }

        return true;
    }
}
#endif
