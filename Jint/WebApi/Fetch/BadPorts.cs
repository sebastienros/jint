#if NET8_0_OR_GREATER
using Jint.WebApi.Url.Parsing;

namespace Jint.WebApi.Fetch;

/// <summary>
/// Port blocking, https://fetch.spec.whatwg.org/#port-blocking: the ports of other protocols, which no HTTP
/// request is sent to.
/// </summary>
internal static class BadPorts
{
    /// <summary>
    /// "Should fetching a request be blocked due to a bad port": an HTTP(S) URL whose port is on the list.
    /// </summary>
    /// <remarks>
    /// <c>ws</c> and <c>wss</c> count, because the handshake of a <c>WebSocket</c> is a fetch of the <c>http</c>
    /// or <c>https</c> URL they stand for (https://websockets.spec.whatwg.org/#concept-websocket-establish). A
    /// URL record has no port when it is the default one of its scheme, and neither 80 nor 443 is listed.
    /// </remarks>
    internal static bool Blocks(UrlRecord url)
        => url.Port is { } port
            && url.Scheme is "http" or "https" or "ws" or "wss"
            && IsBad(port);

    private const string Remedy = "Set Options.WebApi.Fetch.BlockBadPorts to false to allow it.";

    /// <summary>What the host is told about a URL <see cref="Blocks"/> refused. Script never reads it.</summary>
    internal static string Explain(UrlRecord url)
        => $"Port {url.Port} is a bad port of the Fetch Standard, so the request to '{url.Serialize()}' was refused. {Remedy}";

    /// <summary>
    /// Whether a failure is <see cref="Explain"/>'s, also inside a longer message. A browser reports such a request
    /// with a code of its own, and the reason is all that is left of the refusal by then.
    /// </summary>
    internal static bool Explains(string reason) => reason.Contains(Remedy, StringComparison.Ordinal);

    private static bool IsBad(int port) => port is
        0 or 1 or 7 or 9 or 11 or 13 or 15 or 17 or 19 or 20 or 21 or 22 or 23 or 25 or 37 or 42 or 43 or 53 or 69
        or 77 or 79 or 87 or 95 or 101 or 102 or 103 or 104 or 109 or 110 or 111 or 113 or 115 or 117 or 119 or 123
        or 135 or 137 or 139 or 143 or 161 or 179 or 389 or 427 or 465 or 512 or 513 or 514 or 515 or 526 or 530
        or 531 or 532 or 540 or 548 or 554 or 556 or 563 or 587 or 601 or 636 or 989 or 990 or 993 or 995 or 1719
        or 1720 or 1723 or 2049 or 3659 or 4045 or 4190 or 5060 or 5061 or 6000 or 6566 or 6665 or 6666 or 6667
        or 6668 or 6669 or 6679 or 6697 or 10080;
}
#endif
