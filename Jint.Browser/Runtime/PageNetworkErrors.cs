using System.Net.Sockets;
using Jint.WebApi.Fetch;

namespace Jint.Browser.Runtime;

/// <summary>
/// The <c>net::ERR_*</c> strings: for a failure that happened, and for the reasons a request can be failed with.
/// </summary>
/// <remarks>
/// The reasons are one table for the two clients that fail a request on purpose: the protocol's <c>Fetch.failRequest</c>,
/// whose <c>Network.ErrorReason</c> values are spelled <c>ConnectionRefused</c>, and a host route's
/// <c>RoutedRequest.AbortAsync</c>, which takes Playwright's <c>connectionrefused</c> — the same words, so the
/// lookup ignores case.
/// </remarks>
internal static class PageNetworkErrors
{
    /// <summary>
    /// Chrome's code for a port that https://fetch.spec.whatwg.org/#port-blocking lists. Neither client can fail a
    /// request with it, so it is not in the table.
    /// </summary>
    internal const string UnsafePort = "net::ERR_UNSAFE_PORT";

    /// <summary>Chrome's code for a request that the client itself refused.</summary>
    internal const string BlockedByClient = "net::ERR_BLOCKED_BY_CLIENT";

    /// <summary>Chrome's code for a request that somebody gave up, and for a navigation that keeps the document.</summary>
    internal const string Aborted = "net::ERR_ABORTED";

    /// <summary>Chrome's code for a failure that has no other.</summary>
    internal const string Failed = "net::ERR_FAILED";

    private static readonly Dictionary<string, string> s_reasons = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Failed"] = Failed,
        ["Aborted"] = Aborted,
        ["TimedOut"] = "net::ERR_TIMED_OUT",
        ["AccessDenied"] = "net::ERR_ACCESS_DENIED",
        ["ConnectionClosed"] = "net::ERR_CONNECTION_CLOSED",
        ["ConnectionReset"] = "net::ERR_CONNECTION_RESET",
        ["ConnectionRefused"] = "net::ERR_CONNECTION_REFUSED",
        ["ConnectionAborted"] = "net::ERR_CONNECTION_ABORTED",
        ["ConnectionFailed"] = "net::ERR_CONNECTION_FAILED",
        ["NameNotResolved"] = "net::ERR_NAME_NOT_RESOLVED",
        ["InternetDisconnected"] = "net::ERR_INTERNET_DISCONNECTED",
        ["AddressUnreachable"] = "net::ERR_ADDRESS_UNREACHABLE",
        ["BlockedByClient"] = BlockedByClient,
        ["BlockedByResponse"] = "net::ERR_BLOCKED_BY_RESPONSE",
    };

    /// <summary>
    /// The <c>net::ERR_*</c> string a client parses, for a request or a navigation that ended in
    /// <paramref name="failure"/>.
    /// </summary>
    /// <remarks>
    /// The outermost cause that has a code of its own decides. The type and the kind of a failure say what happened. Its
    /// message does not: it names the URL, and a URL can hold any text. A cancellation counts only as the failure itself:
    /// as a cause, it says how an attempt of the host's <c>HttpClient</c> ended, and nobody gave the request up.
    /// </remarks>
    internal static string CodeOf(Exception? failure)
    {
        if (failure is OperationCanceledException)
        {
            return Aborted;
        }

        for (var cause = failure; cause is not null; cause = cause.InnerException)
        {
            var code = cause switch
            {
                NavigationFailedException { TimedOut: true } or NavigationFailedException { KeepsDocument: true } => Aborted,
                FetchFailureException { Kind: FetchFailureKind.BadPort } => UnsafePort,
                FetchFailureException { Kind: FetchFailureKind.PolicyDenied } => BlockedByClient,

                // The recorder fails a request with the code that the client or the route chose, so this is that code.
                FetchFailureException { Kind: FetchFailureKind.Intercepted } chosen
                    when chosen.Message.StartsWith("net::ERR_", StringComparison.Ordinal) => chosen.Message,
                SocketException socket => CodeOf(socket.SocketErrorCode),
                _ => null,
            };

            if (code is not null)
            {
                return code;
            }
        }

        return Failed;
    }

    private static string CodeOf(SocketError error) => error switch
    {
        SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain => "net::ERR_NAME_NOT_RESOLVED",
        SocketError.ConnectionRefused => "net::ERR_CONNECTION_REFUSED",
        SocketError.TimedOut => "net::ERR_TIMED_OUT",
        _ => Failed,
    };

    /// <summary>The <c>net::ERR_*</c> string <paramref name="reason"/> stands for, when it is a known reason.</summary>
    internal static bool TryGet(string reason, out string error)
    {
        if (s_reasons.TryGetValue(reason, out var found))
        {
            error = found;
            return true;
        }

        error = Failed;
        return false;
    }
}
