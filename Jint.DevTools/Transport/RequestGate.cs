using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace Jint.DevTools.Transport;

/// <summary>
/// Decides, from the request head alone, whether a request may reach the endpoint at all — the discovery
/// documents and the WebSocket upgrade alike.
/// </summary>
/// <remarks>
/// <para>
/// <b>The endpoint is unauthenticated, so the one thing standing between it and a web page the user happens
/// to have open is this.</b> A page cannot read a cross-origin <c>/json/list</c>, but two things get it there
/// anyway. A WebSocket is not subject to CORS, so a page can open one straight to the loopback port; and DNS
/// rebinding turns the page's own host name into <c>127.0.0.1</c>, after which <c>/json/list</c> is
/// same-origin and its <c>webSocketDebuggerUrl</c> readable. Either way the next step is
/// <c>Runtime.evaluate</c> in the host process.
/// </para>
/// <para>
/// The two checks are Chrome's own remote-debugging checks. <b>A <c>Host</c> header must name an IP literal
/// or <c>localhost</c></b>, which is what a rebinding page cannot send — its <c>Host</c> is its own name —
/// unless the host application allowed that name; the name <see cref="DevToolsServerOptions.Host"/> listens
/// on is allowed implicitly, since it is the one the discovery documents hand out. <b>An <c>Origin</c> header
/// must be on <see cref="DevToolsServerOptions.AllowedOrigins"/></b>, which is what a page's socket cannot
/// avoid sending; a request with none is a protocol client rather than a page — Puppeteer, Playwright,
/// chromedp and .NET's <c>ClientWebSocket</c> send none — and is let through, as Chrome lets it through.
/// </para>
/// <para>
/// Chrome needs the <c>Origin</c> check on the upgrade only, because CORS keeps a page from reading the
/// documents. It is applied to the documents here too: <c>/json/new</c> and <c>/json/close</c> act rather
/// than answer, and refusing a page that names itself costs a protocol client nothing.
/// </para>
/// </remarks>
internal sealed class RequestGate
{
    private readonly HashSet<string> _hostNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _origins = new(StringComparer.OrdinalIgnoreCase) { ChromeFrontEndOrigin };
    private readonly bool _anyOrigin;
    private readonly DevToolsServerOptions _options;

    /// <summary>
    /// The origin of Chrome's bundled front end, the page every <c>devtoolsFrontendUrl</c> this server hands
    /// out opens. It is always allowed: only Chrome's own front end runs at it, and neither a web page nor an
    /// extension can send it, so refusing it would refuse the server's own directions and protect nothing.
    /// </summary>
    internal const string ChromeFrontEndOrigin = "devtools://devtools";

    /// <summary>Snapshots the two lists, which is what makes the options read once.</summary>
    /// <exception cref="ArgumentException">An entry is blank, or a host name carries a port or a path.</exception>
    internal RequestGate(DevToolsServerOptions options)
    {
        _options = options;
        foreach (var name in options.AllowedHostNames)
        {
            if (string.IsNullOrWhiteSpace(name) || name.AsSpan().IndexOfAny(":/[]") >= 0)
            {
                throw new ArgumentException(
                    $"'{name}' is not a host name; DevToolsServerOptions.AllowedHostNames takes names such as 'devbox.internal', without a port.",
                    nameof(options));
            }

            _hostNames.Add(name.Trim());
        }

        foreach (var origin in options.AllowedOrigins)
        {
            if (string.IsNullOrWhiteSpace(origin))
            {
                throw new ArgumentException("DevToolsServerOptions.AllowedOrigins cannot hold a blank entry.", nameof(options));
            }

            var trimmed = origin.Trim();
            if (string.Equals(trimmed, "*", StringComparison.Ordinal))
            {
                _anyOrigin = true;
            }
            else
            {
                // An origin is serialized without a trailing slash; a host that copied one out of an address bar
                // means the same origin.
                _origins.Add(trimmed.TrimEnd('/'));
            }
        }
    }

    /// <summary>
    /// Answers why <paramref name="request"/> is refused, or <see langword="null"/> when it may proceed.
    /// </summary>
    internal string? Refusal(HttpRequestHead request)
    {
        if (request.HasRepeatedGateHeader)
        {
            return "A request may carry one Host header and one Origin header.";
        }

        // Chrome refuses only a Host that is present and wrong. Every browser sends one, so a request without
        // one is not a page, and HTTP/1.0 clients are allowed to omit it.
        if (!string.IsNullOrEmpty(request.Host) && !IsAllowedHost(request.Host))
        {
            return "Host header is specified and is not an IP address or localhost. Add the name to DevToolsServerOptions.AllowedHostNames to allow it.";
        }

        if (request.Origin is { } origin && !_anyOrigin && !_origins.Contains(origin))
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"Rejected a request from the '{origin}' origin. Add it to DevToolsServerOptions.AllowedOrigins to allow connections from it, or add '*' to allow every origin.");
        }

        return null;
    }

    private bool IsAllowedHost(string host)
    {
        if (!TrySplitPort(host, out var name))
        {
            return false;
        }

        if (name.StartsWith('['))
        {
            return IPAddress.TryParse(name.AsSpan(1, name.Length - 2), out var v6) && v6.AddressFamily == AddressFamily.InterNetworkV6;
        }

        return IsDottedQuad(name)
            || string.Equals(name, "localhost", StringComparison.OrdinalIgnoreCase)
            || _hostNames.Contains(name)
            || IsListeningName(name);
    }

    /// <summary>
    /// Whether <paramref name="name"/> is the name <see cref="DevToolsServerOptions.Host"/> listens on, which
    /// <c>/json/version</c> and <c>/json/list</c> put in every address they hand out; refusing it would refuse
    /// the server's own directions.
    /// </summary>
    /// <remarks>
    /// Read per request rather than snapshotted, because the listener and the discovery documents read
    /// <see cref="DevToolsServerOptions.Host"/> when the server starts, not when it is constructed; a
    /// snapshot would refuse a name set in between, which is the one the server then advertises.
    /// </remarks>
    private bool IsListeningName(string name)
    {
        var listening = _options.Host;
        return !string.IsNullOrWhiteSpace(listening)
            && string.Equals(name, listening.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Separates the host from an optional <c>:port</c>, refusing anything that is not one of the two shapes
    /// RFC 9110 allows: a name or address, or a bracketed IPv6 address.
    /// </summary>
    private static bool TrySplitPort(string host, out string name)
    {
        string port;
        if (host.StartsWith('['))
        {
            var close = host.IndexOf(']', StringComparison.Ordinal);
            if (close < 0)
            {
                name = "";
                return false;
            }

            name = host.Substring(0, close + 1);
            var rest = host.AsSpan(close + 1);
            if (rest.Length == 0)
            {
                return true;
            }

            if (rest[0] != ':')
            {
                return false;
            }

            port = rest.Slice(1).ToString();
        }
        else
        {
            var colon = host.IndexOf(':', StringComparison.Ordinal);
            if (colon < 0)
            {
                name = host;
                return true;
            }

            // A second colon is an IPv6 address without its brackets, which is not a Host header.
            if (host.IndexOf(':', colon + 1) >= 0)
            {
                name = "";
                return false;
            }

            name = host.Substring(0, colon);
            port = host.Substring(colon + 1);
        }

        foreach (var c in port)
        {
            if (!char.IsAsciiDigit(c))
            {
                return false;
            }
        }

        return port.Length <= 5;
    }

    /// <summary>
    /// Whether <paramref name="name"/> is an IPv4 address in the dotted-quad form a browser writes.
    /// </summary>
    /// <remarks>
    /// Stricter than <see cref="IPAddress.TryParse(string, out IPAddress)"/>, which also reads <c>127.1</c> and
    /// a bare number: a browser canonicalizes an IPv4 host before it sends it, so neither shape arrives from
    /// one, and neither needs to be told apart from a name.
    /// </remarks>
    private static bool IsDottedQuad(string name)
    {
        var parts = 0;
        var digits = 0;
        foreach (var c in name)
        {
            if (c == '.')
            {
                if (digits == 0)
                {
                    return false;
                }

                parts++;
                digits = 0;
            }
            else if (char.IsAsciiDigit(c) && digits < 3)
            {
                digits++;
            }
            else
            {
                return false;
            }
        }

        return parts == 3 && digits > 0 && IPAddress.TryParse(name, out _);
    }
}
