using Jint.WebApi.Fetch;

namespace Jint.Browser.Runtime;

/// <summary>What one request is for, in the vocabulary a client asks about it in.</summary>
/// <remarks>
/// <para>
/// It is finer than <see cref="RequestInitiator"/> on purpose. The initiator says <i>who</i> asked — a
/// navigation, a script, the document's own markup — and a client asks <i>what for</i>: a `route` handler
/// filtering on `Script`, a request log grouping style sheets. The two are recorded separately because
/// neither can be derived from the other: a module script and a <c>fetch()</c> are both script-initiated.
/// </para>
/// <para>
/// Every member maps onto one of the Chrome DevTools Protocol's <c>Network.ResourceType</c> values, which is
/// the only reason the distinctions are drawn where they are.
/// </para>
/// </remarks>
internal enum PageRequestKind
{
    /// <summary>A navigation's own document.</summary>
    Document,

    /// <summary>A classic or module script the document referenced.</summary>
    Script,

    /// <summary>A style sheet the document referenced.</summary>
    Stylesheet,

    /// <summary>An <c>XMLHttpRequest</c> a script made.</summary>
    Xhr,

    /// <summary>A <c>fetch()</c> a script made.</summary>
    Fetch,

    /// <summary>An <c>EventSource</c> stream a script opened.</summary>
    /// <remarks>
    /// A page's own scripts cannot open one — the feature is not among the ones a page engine is built with
    /// — so this names the streams of a host that granted it through <c>BrowserOptions.ConfigureEngine</c>.
    /// The engine reports them like any other request, so the log would otherwise call a stream a
    /// <c>fetch</c>.
    /// </remarks>
    EventSource,

    /// <summary>An image the document referenced, which is fetched for its size and not decoded.</summary>
    Image,

    /// <summary>A nested browsing context's document — a frame's.</summary>
    Frame,

    /// <summary>A font a script asked a <c>FontFace</c> to load.</summary>
    Font,

    /// <summary>Anything else.</summary>
    Other,
}

/// <summary>One hop of one request, as everything above the transport sees it.</summary>
/// <remarks>
/// <b>Plain CLR data, built on a transport thread.</b> Nothing here is a <c>JsValue</c>, an
/// <see cref="Engine"/> or a native DOM node, which is what lets it be handed to a listener while the script
/// that started the request goes on running.
/// </remarks>
/// <param name="RequestId">The identifier a client addresses this request by, stable across its redirects.</param>
/// <param name="Kind">What the request is for.</param>
/// <param name="Initiator">Who asked for it.</param>
/// <param name="LoaderId">The document the request belongs to.</param>
/// <param name="DocumentUrl">The URL of that document.</param>
/// <param name="Url">The absolute URL of this hop.</param>
/// <param name="Method">The method of this hop.</param>
/// <param name="Headers">The headers this hop will carry, engine-appended ones included.</param>
/// <param name="PostData">The first bytes of the request body, bounded by the capture limit.</param>
/// <param name="HasPostData">Whether the request carries a body at all.</param>
/// <param name="RedirectCount">How many redirects the request has already followed.</param>
/// <param name="RedirectResponse">The redirect that produced this hop, or <see langword="null"/>.</param>
internal sealed record PageNetworkRequest(
    string RequestId,
    PageRequestKind Kind,
    RequestInitiator Initiator,
    string LoaderId,
    string DocumentUrl,
    string Url,
    string Method,
    IReadOnlyList<PageHeader> Headers,
    string? PostData,
    bool HasPostData,
    int RedirectCount,
    PageNetworkResponse? RedirectResponse);

/// <summary>One response, as everything above the transport sees it.</summary>
/// <param name="RequestId">The request this answers.</param>
/// <param name="Url">The URL that produced it.</param>
/// <param name="Status">The status code.</param>
/// <param name="StatusText">The reason phrase, which may be empty.</param>
/// <param name="Headers">The response headers, one entry per value.</param>
/// <param name="MimeType">The essence of the <c>Content-Type</c>, or the empty string.</param>
/// <param name="Charset">The <c>charset</c> parameter of the <c>Content-Type</c>, or the empty string.</param>
/// <param name="FromInterception">Whether a client answered this request instead of the network.</param>
/// <param name="Timing">
/// When the hop that produced this response went out and when its headers came back, or
/// <see langword="null"/> when nothing went on the wire because a client fulfilled the request.
/// </param>
/// <remarks>
/// <see cref="Timing"/> is the engine's own <see cref="FetchTiming"/> rather than a mirror of it, unlike
/// <see cref="PageHeader"/> beside it: the mirrors exist because the shapes they mirror carry the
/// <c>JINT0002</c> preview diagnostic or a vocabulary this package does not share, and this one is neither —
/// it is two readings of a clock with exactly the meaning the <c>Network</c> domain needs.
/// </remarks>
/// <param name="FromCache">Whether no network request was needed.</param>
/// <param name="Revalidated">Whether a 304 validated the stored body.</param>
internal sealed record PageNetworkResponse(
    string RequestId,
    string Url,
    int Status,
    string StatusText,
    IReadOnlyList<PageHeader> Headers,
    string MimeType,
    string Charset,
    bool FromInterception,
    FetchTiming? Timing,
    bool FromCache = false,
    bool Revalidated = false);

/// <summary>An authentication challenge one hop was answered with.</summary>
/// <remarks>
/// <c>Source</c> is always <c>Server</c>: a <c>407</c> is a proxy's, and the proxy belongs to the
/// <c>HttpClient</c> the context was given rather than to this browser.
/// </remarks>
/// <param name="Id">The request the challenge answered.</param>
/// <param name="Url">The absolute URL of the hop that was challenged.</param>
/// <param name="Status">The status the challenge arrived with, always <c>401</c>.</param>
/// <param name="Source">Who is challenging, always <c>Server</c>.</param>
/// <param name="Scheme">The authentication scheme, as the server spelled it.</param>
/// <param name="Realm">The realm the challenge named, or the empty string.</param>
/// <param name="CanProvideCredentials">
/// Whether this browser can turn a username and a password into an answer for <paramref name="Scheme"/> —
/// true only for <c>Basic</c>.
/// </param>
internal sealed record PageNetworkAuthChallenge(
    string Id,
    string Url,
    int Status,
    string Source,
    string Scheme,
    string Realm,
    bool CanProvideCredentials);

/// <summary>What a listener decided about one authentication challenge.</summary>
/// <remarks>
/// The three the protocol's <c>AuthChallengeResponse</c> admits: <c>Default</c> and <c>CancelAuth</c> both
/// deliver the <c>401</c> and are one answer here, because nothing downstream can tell them apart;
/// <c>ProvideCredentials</c> is the one that re-sends the hop.
/// </remarks>
internal sealed class PageNetworkAuthDecision
{
    private PageNetworkAuthDecision()
    {
    }

    /// <summary>Deliver the <c>401</c> — the protocol's <c>Default</c> and its <c>CancelAuth</c>.</summary>
    internal static PageNetworkAuthDecision Proceed { get; } = new();

    internal bool HasCredentials { get; private init; }

    internal string Username { get; private init; } = string.Empty;

    internal string Password { get; private init; } = string.Empty;

    /// <summary>Answer the challenge and send the hop again — <c>Fetch.continueWithAuth</c>.</summary>
    internal static PageNetworkAuthDecision Credentials(string username, string password)
        => new() { HasCredentials = true, Username = username, Password = password };
}

/// <summary>What a listener decided about one response.</summary>
/// <remarks>
/// The response half of <see cref="PageNetworkDecision"/>, and deliberately a separate type: what a client
/// may do to a response is not what it may do to a request. There is no <c>Continue</c> with a rewritten URL
/// or method — the response has already been produced — and <c>Fulfill</c> discards a body that is still on
/// the socket rather than one that was never sent.
/// </remarks>
internal sealed class PageNetworkResponseDecision
{
    private PageNetworkResponseDecision()
    {
    }

    /// <summary>Deliver the response as the server sent it.</summary>
    internal static PageNetworkResponseDecision Proceed { get; } = new() { Kind = PageNetworkDecisionKind.Proceed };

    internal PageNetworkDecisionKind Kind { get; private init; }

    internal int Status { get; private init; }

    internal string? StatusText { get; private init; }

    internal IReadOnlyList<PageHeader>? Headers { get; private init; }

    internal ReadOnlyMemory<byte> Body { get; private init; }

    internal string? Error { get; private init; }

    /// <summary>Deliver the response with its status line or headers rewritten — <c>Fetch.continueResponse</c>.</summary>
    internal static PageNetworkResponseDecision Continue(int? status, string? statusText, IReadOnlyList<PageHeader>? headers)
        => new()
        {
            Kind = PageNetworkDecisionKind.Continue,
            Status = status ?? 0,
            StatusText = statusText,
            Headers = headers,
        };

    /// <summary>Answer with the client's own response — <c>Fetch.fulfillRequest</c> from a response pause.</summary>
    internal static PageNetworkResponseDecision Fulfill(int status, IReadOnlyList<PageHeader>? headers, ReadOnlyMemory<byte> body, string? statusText)
        => new()
        {
            Kind = PageNetworkDecisionKind.Fulfill,
            Status = status,
            StatusText = statusText,
            Headers = headers,
            Body = body,
        };

    /// <summary>Fail it — <c>Fetch.failRequest</c> from a response pause.</summary>
    internal static PageNetworkResponseDecision Fail(string error)
        => new() { Kind = PageNetworkDecisionKind.Fail, Error = error };
}

/// <summary>What a listener decided about one hop.</summary>
/// <remarks>
/// It is deliberately not <c>Jint.WebApi.Fetch.FetchInterception</c>: that type is the engine's preview
/// surface and carries the <c>JINT0002</c> diagnostic, and the recorder is the one place that translates
/// between the two.
/// </remarks>
internal sealed class PageNetworkDecision
{
    private PageNetworkDecision()
    {
    }

    /// <summary>Send the hop as it stands.</summary>
    internal static PageNetworkDecision Proceed { get; } = new() { Kind = PageNetworkDecisionKind.Proceed };

    internal PageNetworkDecisionKind Kind { get; private init; }

    /// <summary>The complete header list to send instead of the hop's own, or <see langword="null"/>.</summary>
    internal IReadOnlyList<PageHeader>? Headers { get; private init; }

    /// <summary>An absolute URL to send to instead, or <see langword="null"/>.</summary>
    internal string? Url { get; private init; }

    /// <summary>A method to use instead, or <see langword="null"/>.</summary>
    internal string? Method { get; private init; }

    /// <summary>A request body to send instead, or <see langword="null"/>.</summary>
    internal byte[]? Body { get; private init; }

    /// <summary>The status a fulfilled request answers with.</summary>
    internal int Status { get; private init; }

    /// <summary>The reason phrase a fulfilled request answers with, or <see langword="null"/>.</summary>
    internal string? StatusText { get; private init; }

    /// <summary>The <c>net::ERR_*</c> string a failed request is reported with.</summary>
    internal string? ErrorText { get; private init; }

    /// <summary>Why a client blocked the request, in the protocol's own vocabulary, or <see langword="null"/>.</summary>
    internal string? BlockedReason { get; private init; }

    /// <summary>Sends the hop with some of it rewritten; anything left <see langword="null"/> is kept.</summary>
    internal static PageNetworkDecision Continue(
        string? url = null,
        string? method = null,
        IReadOnlyList<PageHeader>? headers = null,
        byte[]? body = null)
        => new()
        {
            Kind = PageNetworkDecisionKind.Continue,
            Url = url,
            Method = method,
            Headers = headers,
            Body = body,
        };

    /// <summary>Answers the request without opening a socket.</summary>
    internal static PageNetworkDecision Fulfill(int status, IReadOnlyList<PageHeader>? headers, byte[]? body, string? statusText)
        => new()
        {
            Kind = PageNetworkDecisionKind.Fulfill,
            Status = status,
            Headers = headers,
            Body = body,
            StatusText = statusText,
        };

    /// <summary>Fails the request, and says what a client should be told it failed with.</summary>
    internal static PageNetworkDecision Fail(string errorText, string? blockedReason = null)
        => new() { Kind = PageNetworkDecisionKind.Fail, ErrorText = errorText, BlockedReason = blockedReason };
}

/// <summary>Which of the four things a listener decided.</summary>
internal enum PageNetworkDecisionKind
{
    /// <summary>Send it unchanged.</summary>
    Proceed,

    /// <summary>Send it with the decision's rewrites applied.</summary>
    Continue,

    /// <summary>Answer it from the decision.</summary>
    Fulfill,

    /// <summary>Fail it.</summary>
    Fail,
}

/// <summary>
/// What one watcher of a page's network is told, in the order the transport does it, and the one call that
/// may answer back.
/// </summary>
/// <remarks>
/// <para>
/// <b>Every member runs on a transport thread and must never touch the engine or the DOM.</b> That is the
/// <c>FetchObserver</c> contract this seam sits directly on top of, and it is deliberate rather than
/// incidental: <see cref="RequestWillBeSentAsync"/> is where a protocol client's interception blocks, and it
/// blocks the one fetch it belongs to. Delivering it on the page loop instead would deadlock the one case a
/// page cannot pump through — the fetch of a <c>&lt;script src&gt;</c> a running script inserted, which
/// blocks the loop rather than pumping it, because pumping from inside a running script would run the page's
/// jobs in the middle of one.
/// </para>
/// <para>
/// <b>The order is the observer's</b>: <see cref="RequestWillBeSentAsync"/> per hop, then
/// <see cref="ResponseReceived"/> for the final response, then <see cref="DataReceived"/> per body chunk,
/// then exactly one of <see cref="LoadingFinished"/> and <see cref="LoadingFailed"/>. A redirect is reported
/// as the next hop's <see cref="PageNetworkRequest.RedirectResponse"/> and never as a response of its own,
/// which is what Chrome does too.
/// </para>
/// <para>
/// <b>A listener that throws is ignored</b>, for the reason the observer's own notifications are: there is no
/// engine thread to report it to and a transfer must not depend on a watcher.
/// </para>
/// </remarks>
internal interface IPageNetworkListener
{
    /// <summary>One hop is about to be sent; answer what should happen to it.</summary>
    /// <param name="request">The hop.</param>
    /// <param name="cancellationToken">Cancelled when the fetch is abandoned or times out.</param>
    /// <remarks>
    /// The whole fetch is still bounded by the page's own timeouts, so a client that pauses a request and
    /// never answers costs that request its deadline and nothing else.
    /// </remarks>
    ValueTask<PageNetworkDecision> RequestWillBeSentAsync(PageNetworkRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// The final response's headers are in and its body has not been read; answer what should happen to it.
    /// </summary>
    /// <param name="request">The request, as its last hop went out.</param>
    /// <param name="response">The response, as the server sent it.</param>
    /// <param name="body">The bounded read of this response's body, valid only until this call returns.</param>
    /// <param name="cancellationToken">Cancelled when the fetch is abandoned or times out.</param>
    /// <remarks>
    /// <para>
    /// <b>The ask, and <see cref="ResponseReceived"/> is the notification.</b> They are separate calls and
    /// both happen, in that order, exactly as the engine's own <c>OnResponseAsync</c> and <c>OnResponse</c>
    /// are — so a client that rewrote a status sees its own value in the announcement that follows. The wait
    /// is bounded by the page's own timeouts, and it holds the transport thread the request is on.
    /// </para>
    /// <para>
    /// <b><paramref name="body"/> is offered and never made.</b> A listener that never reads costs the page
    /// nothing and leaves the response streaming; one that reads spends the page's own allowance, and the
    /// document receives every original byte exactly once either way.
    /// </para>
    /// </remarks>
    ValueTask<PageNetworkResponseDecision> ResponseWillBeDeliveredAsync(
        PageNetworkRequest request,
        PageNetworkResponse response,
        PageResponseBodyReader body,
        CancellationToken cancellationToken);

    /// <summary>
    /// A server answered a hop with <c>401</c> and an authentication challenge; answer what should be done
    /// about it.
    /// </summary>
    /// <param name="request">The hop that was challenged, as it went out.</param>
    /// <param name="challenge">What the server asked for, and whether this browser can answer it.</param>
    /// <param name="cancellationToken">Cancelled when the fetch is abandoned or times out.</param>
    /// <remarks>
    /// <b>There is no notification beside this one</b>, unlike the request and the response: a challenge is
    /// only ever a question. A listener that is not interested answers
    /// <see cref="PageNetworkAuthDecision.Proceed"/> and the <c>401</c> is delivered to the page as any other
    /// response, having already been reported as one.
    /// </remarks>
    ValueTask<PageNetworkAuthDecision> AuthRequiredAsync(
        PageNetworkRequest request,
        PageNetworkAuthChallenge challenge,
        CancellationToken cancellationToken);

    /// <summary>The final response, after any answer above has been applied.</summary>
    /// <param name="request">The request, as its last hop went out.</param>
    /// <param name="response">The response.</param>
    void ResponseReceived(PageNetworkRequest request, PageNetworkResponse response);

    /// <summary>Some of the body arrived.</summary>
    /// <param name="requestId">The request.</param>
    /// <param name="length">How many bytes this chunk was.</param>
    void DataReceived(string requestId, int length);

    /// <summary>The body has been read to its end.</summary>
    /// <param name="requestId">The request.</param>
    /// <param name="encodedLength">How many bytes the body turned out to be.</param>
    void LoadingFinished(string requestId, long encodedLength);

    /// <summary>The request failed instead of finishing.</summary>
    /// <param name="requestId">The request.</param>
    /// <param name="kind">What the request was for, because a failure carries its resource type.</param>
    /// <param name="errorText">The <c>net::ERR_*</c> string a client parses.</param>
    /// <param name="canceled">Whether it was abandoned rather than refused.</param>
    /// <param name="blockedReason">Why a client blocked it, or <see langword="null"/>.</param>
    void LoadingFailed(string requestId, PageRequestKind kind, string errorText, bool canceled, string? blockedReason);

    /// <summary>A socket was constructed.</summary>
    /// <param name="socketId">The socket, which is not a request identifier.</param>
    /// <param name="url">The URL the script asked for.</param>
    /// <remarks>
    /// <b>The four socket calls are outside the request lifecycle</b>, and that is the point of them being
    /// four calls rather than entries in the log: a socket stays open for as long as the page wants it, so
    /// counting one as an outstanding request would leave a host waiting for a network that never goes quiet.
    /// </remarks>
    void WebSocketCreated(string socketId, string url);

    /// <summary>A socket's opening handshake is going out.</summary>
    /// <param name="socketId">The socket.</param>
    /// <param name="headers">The headers this engine set on it; the rest are inside <c>ClientWebSocket</c>.</param>
    void WebSocketHandshakeRequest(string socketId, IReadOnlyList<PageHeader> headers);

    /// <summary>A socket's opening handshake was answered.</summary>
    /// <param name="socketId">The socket.</param>
    /// <param name="status">The HTTP status, which is <c>101</c> for a handshake that succeeded.</param>
    /// <param name="statusText">The reason phrase, which may be empty.</param>
    /// <param name="headers">The response headers.</param>
    void WebSocketHandshakeResponse(string socketId, int status, string statusText, IReadOnlyList<PageHeader> headers);

    /// <summary>A socket closed, for any reason.</summary>
    /// <param name="socketId">The socket.</param>
    void WebSocketClosed(string socketId);

    /// <summary>
    /// A reference the page saw and deliberately did not follow, or a request of its script or a navigation that was refused.
    /// </summary>
    /// <param name="request">The request that was never sent.</param>
    /// <param name="errorText">The <c>net::ERR_*</c> string for what kept it from being sent.</param>
    /// <remarks>
    /// <b>A divergence from Chrome, and a deliberate one.</b> Chrome fetches an image; this browser has
    /// nothing to render one with, so it records the reference and opens no socket. Reporting it as a request
    /// that was blocked is what lets a client see everything the document asked for rather than the subset
    /// something chose to fetch — which is exactly what <see cref="Page.Requests"/> already promises.
    /// </remarks>
    void NotFetched(PageNetworkRequest request, string errorText);
}
