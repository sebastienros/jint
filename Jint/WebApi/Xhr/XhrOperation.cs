#if NET8_0_OR_GREATER
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jint.Constraints;
using Jint.Native;
using Jint.Runtime;
using Jint.WebApi.DomException;
using Jint.WebApi.Fetch;
using Jint.WebApi.Files;
using Jint.WebApi.Performance;
using Jint.WebApi.Timers;
using Jint.WebApi.Url.Parsing;

namespace Jint.WebApi.Xhr;

/// <summary>
/// How one <c>XMLHttpRequest</c> ended, as the four answers
/// https://xhr.spec.whatwg.org/#handle-errors chooses between.
/// </summary>
internal enum XhrOutcome
{
    /// <summary>The response arrived whole.</summary>
    Success,

    /// <summary>A network error — DNS, TLS, a refused policy, a body past the cap.</summary>
    NetworkError,

    /// <summary>A deadline: the object's own <c>timeout</c>, or the host's.</summary>
    Timeout,

    /// <summary><c>abort()</c>, which settles nothing because it has already settled itself.</summary>
    Aborted,

    /// <summary>The engine was cancelled or restored; nothing is settled at all.</summary>
    Abandoned,
}

/// <summary>
/// One <c>send()</c>, from the synchronous checks on the engine thread to the events fired on a later pump —
/// or, for a synchronous request, to the blocking wait that finishes before <c>send()</c> returns.
/// <para>
/// https://xhr.spec.whatwg.org/#dom-xmlhttprequest-send
/// </para>
/// </summary>
/// <remarks>
/// <para>
/// Patterned on <c>FetchOperation</c> and obeying the same three rules: the <b>event-loop generation and the
/// realm are captured at registration</b> so a response arriving after <c>RestoreGlobalSnapshot</c> never
/// reaches the restored engine; the outcome is <b>classified off the engine thread into plain CLR data</b>;
/// and the engine-thread half runs from a generation-stamped job.
/// </para>
/// <para>
/// <b>The synchronous flag is the one thing it does differently, and it is why the design works.</b>
/// <c>FetchTransport</c> mentions no <c>Engine</c>, no <c>Realm</c> and no <c>JsValue</c> — its own class
/// remarks say so, because the HTTP half of <c>fetch</c> already runs on a thread pool thread while script
/// goes on running. A synchronous request therefore <i>blocks on that task directly</i> rather than pumping
/// the engine, so it can never deadlock with a host's own loop: the work it waits for needs no engine turn to
/// make progress, and no job it queued is waiting behind it. Every event a synchronous request fires is fired
/// after the wait, on the caller's own stack.
/// </para>
/// <para>
/// <b>There are two deadlines, and only one of them is CLR-side.</b> The host's own
/// <c>Options.WebApi.Fetch.Timeout</c> is a cancellation token source for every request, so an engine nobody
/// pumps still lets go of its socket. The object's own <c>timeout</c> attribute is
/// <see cref="RearmTimeout">an entry on the engine's timer queue</see> for an asynchronous request — a task,
/// which is what stops it firing inside a long-running one — and a cancellation token source for a
/// synchronous one, which holds the engine thread by definition and so has no loop to be a task on.
/// </para>
/// </remarks>
internal sealed class XhrOperation : IDisposable
{
    /// <summary>The read size the response-body loop uses.</summary>
    private const int ChunkSize = 16 * 1024;

    private readonly JsXmlHttpRequest _xhr;
    private readonly Engine _engine;
    private readonly Realm _realm;
    private readonly WebApiEngineState _state;

    /// <summary>
    /// The "client" referrer, resolved when <c>send()</c> builds this operation: the request snapshot may be
    /// built off the engine thread, and a browser host answers from the document.
    /// </summary>
    private readonly UrlRecord? _referrer;
    private readonly EventLoopRegistration _registration;

    private readonly string _method;
    private readonly UrlRecord _url;
    private readonly ReadOnlyMemory<byte>? _body;

    /// <summary>
    /// The <c>Blob</c> a <c>blob:</c> URL named when <c>open()</c> ran, or <see langword="null"/> for every
    /// other URL — see <see cref="DeliverBlobUrl"/>.
    /// </summary>
    private readonly JsBlob? _blobUrlEntry;

    /// <summary>
    /// The engine's own cancellation, captured when the request was opened: a registered
    /// <see cref="CancellationConstraint"/>'s token and the token of the <c>*Async</c> call the script was
    /// running under, which this request goes on observing after that call has returned. A request cancelled
    /// through either settles nothing at all: a constraint that became an <c>error</c> event would no longer
    /// bound anything.
    /// </summary>
    private readonly EngineCancellation _engineCancellation;

    private readonly CancellationTokenSource _abortSource = new();
    private readonly CancellationTokenSource _hostDeadline = new();
    private readonly CancellationTokenSource _scriptDeadline = new();
    private readonly CancellationTokenSource _cancellation;

    /// <summary>
    /// The timer-queue id of an asynchronous request's <c>timeout</c>, or zero when it has none — the
    /// attribute is 0, the request is synchronous, or the timer has already fired.
    /// </summary>
    private int _timeoutTimerId;

    /// <summary>
    /// This request's side of the host's <c>FetchObserver</c>, kept so that the failure path — which is not
    /// inside the send — can report the one terminal call the observer is owed.
    /// </summary>
    private FetchObservation? _observation;
    private FetchResourceTiming? _resourceTiming;

    /// <summary>
    /// When the request was sent, on <see cref="DeadlineClock"/>, so a re-armed <c>timeout</c> measures from the
    /// right instant.
    /// </summary>
    private long _sentAt;

    private int _released;

    internal XhrOperation(
        JsXmlHttpRequest xhr,
        Engine engine,
        Realm realm,
        WebApiEngineState state,
        string method,
        UrlRecord url,
        ReadOnlyMemory<byte>? body,
        JsBlob? blobUrlEntry = null)
    {
        _xhr = xhr;
        _engine = engine;
        _realm = realm;
        _state = state;
        _referrer = state.ClientReferrer(realm);
        _method = method;
        _url = url;
        _body = body;
        _blobUrlEntry = blobUrlEntry;
        _registration = engine.CaptureEventLoopRegistration();
        _engineCancellation = engine.CaptureCancellation();
        _cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            _engineCancellation.ConstraintToken,
            _engineCancellation.EntryToken,
            _abortSource.Token,
            _hostDeadline.Token,
            _scriptDeadline.Token);
    }

    /// <summary>
    /// Whether this engine may open a socket at all — <see cref="WebApiFeatures.Fetch"/>, or an
    /// <c>HttpClient</c> the host named, which is the same decision said a different way.
    /// </summary>
    /// <remarks>
    /// Installing <c>XMLHttpRequest</c> is installing an interface; granting the network is a separate act, so
    /// an engine that named only the one flag gets an object whose <c>send()</c> fails exactly as a
    /// <c>fetch</c> refused by the policy does.
    /// </remarks>
    private static bool HasNetworkGrant(Engine engine, Options.FetchOptions options)
        => (engine._webApiFeatures & WebApiFeatures.Fetch) != WebApiFeatures.None
        || options.HttpClient is not null
        || options.HttpClientFactory is not null;

    /// <summary>
    /// The asynchronous half of <c>send()</c>: everything that can be checked on the engine thread, then the
    /// task and its continuation.
    /// </summary>
    internal void Start()
    {
        if (IsBlobUrl)
        {
            // Scheme fetch's `blob` arm. Queued rather than delivered here, because an asynchronous
            // XMLHttpRequest fires every one of its events from a task and a script that has not returned
            // from send() has had no chance to register a handler.
            Post(() => DeliverBlobUrl(reportProgress: true));
            return;
        }

        if (IsDataUrl)
        {
            // Scheme fetch's `data` arm, queued for the same reason as the blob arm above.
            Post(() => DeliverDataUrl(reportProgress: true));
            return;
        }

        if (!TryBegin(out var client, out var policy, out var failure))
        {
            // Every one of these failures is the standard's network error, and for an asynchronous request a
            // network error is reported from a task rather than from send()'s own stack.
            Post(() =>
            {
                Release();
                Settle(XhrOutcome.NetworkError);
            });
            return;
        }

        _state.RegisterXhr(this);
        Arm();

        Task<XhrResponseData> task;
        try
        {
            task = SendAsync(client!, policy!, reportProgress: true);
        }
        catch (Exception ex)
        {
            // A client whose handler throws synchronously — a host DelegatingHandler, a disposed client.
            task = Task.FromException<XhrResponseData>(ex);
        }

        _ = task.ContinueWith(
            static (t, state) => ((XhrOperation) state!).CompleteAsynchronously(t),
            this,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>
    /// The synchronous half of <c>send()</c>: the same request, waited for on the calling thread, with every
    /// event fired afterwards on that same stack.
    /// </summary>
    /// <remarks>
    /// The wait is <see cref="Task{TResult}.GetAwaiter"/> rather than a pump, deliberately — see the class
    /// remarks for why that is the design and not a shortcut.
    /// </remarks>
    internal void RunSynchronously()
    {
        if (IsBlobUrl)
        {
            // No task and no wait: the bytes are already in hand, and a synchronous request fires its events
            // on the caller's own stack anyway.
            DeliverBlobUrl(reportProgress: false);
            return;
        }

        if (IsDataUrl)
        {
            DeliverDataUrl(reportProgress: false);
            return;
        }

        if (!TryBegin(out var client, out var policy, out var failure))
        {
            Release();

            // The request error steps throw for a synchronous request, which is the whole of how send()
            // reports a failure the caller can catch.
            _xhr.RunRequestErrorSteps(
                JsXmlHttpRequestEventTarget.ErrorEventType,
                DomExceptionNames.Network,
                failure ?? "The request failed.");
            return;
        }

        _state.RegisterXhr(this);
        Arm();

        XhrOutcome outcome;
        XhrResponseData? data = null;

        try
        {
            // The blocking wait the synchronous flag is: see the class remarks for why it cannot deadlock.
            data = SendAsync(client!, policy!, reportProgress: false).GetAwaiter().GetResult();
            outcome = XhrOutcome.Success;
        }
        catch (Exception ex) when (!ConstraintFailure.MustPropagate(ex))
        {
            outcome = Classify(ex);
        }

        Release();

        if (outcome == XhrOutcome.Abandoned || !ReferenceEquals(_xhr.CurrentOperation, this))
        {
            return;
        }

        if (outcome == XhrOutcome.Success)
        {
            var head = data!;
            _xhr.ReceiveResponseHead(head.Status, head.StatusText, head.Headers, head.Url, head.DeclaredLength);
            if (head.Body is { Length: > 0 })
            {
                _xhr.ReceiveBodyChunk(head.Body);
            }

            _xhr.HandleResponseEndOfBody();
            return;
        }

        Settle(outcome);
    }

    /// <summary>
    /// Whether this request names a <c>blob:</c> URL, which scheme fetch answers without a transport.
    /// </summary>
    private bool IsBlobUrl => string.Equals(_url.Scheme, "blob", StringComparison.Ordinal);

    /// <summary>
    /// https://fetch.spec.whatwg.org/#scheme-fetch, the <c>blob</c> arm, delivered through the same three
    /// calls a real response takes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Every network check is skipped, which is the algorithm's own order rather than a shortcut: a blob URL
    /// names bytes this engine's own script created, so there is no socket for
    /// <c>Options.WebApi.Fetch.AllowedSchemes</c>, the host's <c>UrlFilter</c>, the concurrency cap or the
    /// network grant to bound. That is what makes <c>xhr.open('GET', URL.createObjectURL(blob))</c> work on
    /// an engine that named <c>WebApiFeatures.XmlHttpRequest</c> and nothing else — see
    /// <see cref="BlobUrlFetch"/>.
    /// </para>
    /// <para>
    /// The request's own <c>Range</c> header is honoured, so a 206 with a <c>Content-Range</c> is what a
    /// script asking for part of a blob gets, exactly as it would from a server.
    /// </para>
    /// </remarks>
    private void DeliverBlobUrl(bool reportProgress)
    {
        if (_blobUrlEntry is null
            || !BlobUrlFetch.TryBuild(_blobUrlEntry, _method, _xhr.AuthorRequestHeaders.Get("Range"), out var built))
        {
            FailLocalResponse(reportProgress);
            return;
        }

        DeliverLocalResponse(in built);
    }

    /// <summary>
    /// Whether this request names a <c>data:</c> URL, which scheme fetch answers without a transport.
    /// </summary>
    private bool IsDataUrl => DataUrl.Is(_url);

    /// <summary>
    /// https://fetch.spec.whatwg.org/#scheme-fetch, the <c>data</c> arm, delivered through the same three
    /// calls a real response takes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Every network check is skipped and the network grant is not needed, exactly as for a blob URL: the
    /// bytes are in the URL. <c>Options.WebApi.Fetch.MaxResponseBytes</c> still bounds the decoded body, with
    /// the network error a body over it gets from the transport — see <see cref="DataUrlFetch"/>.
    /// </para>
    /// <para>
    /// Unlike the blob arm, any method is answered: a <c>POST</c> gets the body, and a <c>HEAD</c> gets the
    /// <c>Content-Type</c> and no body. The response carries no <c>Content-Length</c>, so the progress events
    /// report a total of 0 and <c>lengthComputable</c> false, which is what
    /// https://xhr.spec.whatwg.org/#dom-xmlhttprequest-send's "extracting a length from this's response's
    /// header list" gives.
    /// </para>
    /// </remarks>
    private void DeliverDataUrl(bool reportProgress)
    {
        if (_state.FetchOptions is not { } options
            || !DataUrlFetch.TryBuild(_url, _method, options.MaxResponseBytes, out var built, out _))
        {
            FailLocalResponse(reportProgress);
            return;
        }

        DeliverLocalResponse(in built);
    }

    /// <summary>
    /// A blob or data URL that scheme fetch refused: the network error, as an <c>error</c> event for an
    /// asynchronous request and as a <c>NetworkError</c> thrown out of <c>send()</c> for a synchronous one.
    /// </summary>
    private void FailLocalResponse(bool reportProgress)
    {
        Release();

        if (reportProgress)
        {
            Settle(XhrOutcome.NetworkError);
            return;
        }

        _xhr.RunRequestErrorSteps(
            JsXmlHttpRequestEventTarget.ErrorEventType,
            DomExceptionNames.Network,
            "The request failed.");
    }

    /// <summary>
    /// A response scheme fetch built without a transport, handed over the way a transport's is: the head,
    /// the bytes as one chunk, then the end of the body.
    /// </summary>
    private void DeliverLocalResponse(in LocalSchemeResponse built)
    {
        Release();

        var headers = new HeaderList();
        headers.Entries.AddRange(built.Headers);

        // The upload, if there was one, is over by the time there is a response, as on the transport's path.
        _xhr.UploadedLength = _body?.Length ?? 0;

        _xhr.ReceiveResponseHead(
            built.Status,
            built.StatusText,
            headers,
            _url.Serialize(excludeFragment: true),
            ExtractLength(headers));

        if (built.Body is { Length: > 0 } body)
        {
            _xhr.ReceiveBodyChunk(body.ToArray());
        }

        _xhr.HandleResponseEndOfBody();
    }

    /// <summary>
    /// https://fetch.spec.whatwg.org/#content-length-header's "extracting a length", reduced to the one
    /// header a response built in memory carries: its value when it is a single non-negative integer, and 0
    /// otherwise — which is what https://xhr.spec.whatwg.org/#dom-xmlhttprequest-send does with a length that
    /// is not an integer.
    /// </summary>
    private static long ExtractLength(HeaderList headers)
        => long.TryParse(headers.Get("content-length"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var length)
            ? length
            : 0;

    /// <summary>
    /// The checks <c>fetch</c> makes on the engine thread before a socket is opened: the network grant, the
    /// destination policy, the concurrency cap and the host's client.
    /// </summary>
    /// <remarks>
    /// A refusal carries a message for the host's benefit and never reaches script: what the script sees is
    /// an <c>error</c> event or a <c>NetworkError</c> <c>DOMException</c> whose text says only that the
    /// request failed — a message naming the rule would let a script map the host's internal network by
    /// probing it, which is the reasoning <c>FetchOperation.NetworkError</c> already sets out.
    /// </remarks>
    private bool TryBegin(out HttpClient? client, out FetchPolicy? policy, out string? failure)
    {
        client = null;
        policy = null;
        failure = null;

        var options = _state.FetchOptions;
        if (options is null)
        {
            failure = "The request failed.";
            return false;
        }

        var network = _state.FetchNetwork;

        // The observer hears of a refusal before the transport, as it does for fetch. Script is told no more.
        void Refused(string reason, Exception? exception = null)
            => FetchObservation.Create(network.Observer, FetchInitiator.XmlHttpRequest)
                ?.Refused(_url, _method, _xhr.AuthorRequestHeaders.Entries, _body, _body is not null, reason, exception);

        if (!HasNetworkGrant(_engine, options))
        {
            Refused("This engine has no network grant.");
            failure = "The request failed: this engine has no network grant. Enable WebApiFeatures.Fetch, or set Options.WebApi.Fetch.HttpClient.";
            return false;
        }

        policy = new FetchPolicy
        {
            HttpCache = options.HttpCache,
            AllowedSchemes = [.. options.AllowedSchemes],
            UrlFilter = options.UrlFilter ?? (static _ => true),
            BlockBadPorts = options.BlockBadPorts,
            MaxResponseBytes = options.MaxResponseBytes,
            MaxRedirects = options.MaxRedirects,
            Origin = network.Origin,
            SameOriginReference = network.SameOriginReference,
            CookieJar = network.CookieJar,
            UserAgent = options.UserAgent,
            EnforceCors = network.EnforceCors,
        };

        // The first hop's policy check runs here, on the engine thread, so a refused URL never reaches a
        // socket and never costs a task. Every redirect hop is re-checked inside the transport.
        if (!policy.Allows(_url, out _))
        {
            var denial = policy.Refusal(_url);
            Refused(denial.Message, denial);
            failure = "The request failed.";
            return false;
        }

        if (_state.ActiveXhrCount >= options.MaxConcurrentRequests)
        {
            Refused($"The engine already has {options.MaxConcurrentRequests} XMLHttpRequests in flight.");
            failure = $"The request failed: the engine already has {options.MaxConcurrentRequests} XMLHttpRequests in flight, which is its Options.WebApi.Fetch.MaxConcurrentRequests limit.";
            return false;
        }

        try
        {
            client = FetchTransport.ResolveClient(_engine, options);
        }
        catch (Exception ex) when (!ConstraintFailure.MustPropagate(ex))
        {
            // A host HttpClientFactory that threw. Unlike fetch, where the failure becomes the rejection of
            // the promise the call returned, there is no promise here — it becomes the request's failure.
            Refused("The HttpClient factory failed: " + ex.Message, ex);
            failure = "The request failed.";
            return false;
        }

        if (client is null)
        {
            Refused("Options.WebApi.Fetch.HttpClientFactory returned null.");
            failure = "The request failed: Options.WebApi.Fetch.HttpClientFactory returned null.";
            return false;
        }

        return true;
    }

    /// <summary>Arms both deadlines and records when the request was sent.</summary>
    private void Arm()
    {
        _sentAt = DeadlineClock.GetTimestamp();

        var hostTimeout = _state.FetchOptions!.Timeout;
        if (hostTimeout > TimeSpan.Zero && hostTimeout != Timeout.InfiniteTimeSpan)
        {
            _hostDeadline.CancelAfter(hostTimeout);
        }

        RearmTimeout(_xhr.TimeoutMilliseconds);
    }

    /// <summary>
    /// The clock that enforces the object's own <c>timeout</c>: the timer queue's for an asynchronous request,
    /// and the system's for a synchronous one, whose deadline is a cancellation token source.
    /// </summary>
    private TimeProvider DeadlineClock => _xhr.SynchronousFlag ? TimeProvider.System : _state.TimeProvider;

    /// <summary>What is left until the request has been under way for that long, or zero when it has been already.</summary>
    private TimeSpan RemainingUntil(uint milliseconds)
    {
        var remaining = TimeSpan.FromMilliseconds(milliseconds) - DeadlineClock.GetElapsedTime(_sentAt);
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    /// <summary>
    /// The object's own <c>timeout</c>, armed or re-armed. Whichever lane it is on, the deadline is measured
    /// from when the request was sent — https://xhr.spec.whatwg.org/#dom-xmlhttprequest-timeout: "it will
    /// still be measured relative to the start of fetching" — so assigning <c>timeout</c> mid-flight really
    /// does shorten, lengthen or remove it.
    /// </summary>
    internal void RearmTimeout(uint milliseconds)
    {
        if (_xhr.SynchronousFlag)
        {
            RearmSynchronousDeadline(milliseconds);
            return;
        }

        // Whatever was scheduled measured a deadline this call replaces. Cancelling is O(1) and the entry is
        // discarded when it surfaces, so re-arming a timeout every few milliseconds costs the heap nothing it
        // does not already carry for a script that does the same with setTimeout.
        CancelTimeoutTimer();

        if (milliseconds == 0)
        {
            return;
        }

        // Never null: WebApiRegistration.NeedsTimerQueue names XmlHttpRequest, exactly so that this timer has
        // somewhere to live.
        var timers = _state.Timers!;

        var delay = (long) Math.Ceiling(RemainingUntil(milliseconds).TotalMilliseconds);

        // The cap the timer globals answer QuotaExceededError on is deliberately not consulted, exactly as
        // requestIdleCallback's own timeout does not consult it: this entry is not one a script registered,
        // and what bounds how many of them can exist at once is Options.WebApi.Fetch.MaxConcurrentRequests.
        // It does occupy a slot while it waits.
        var entry = new TimerEntry(
            timers,
            _realm,
            new TimeoutAlgorithm(this),
            [],
            delay,
            repeat: false,
            _registration);

        _timeoutTimerId = timers.Schedule(entry);
    }

    /// <summary>
    /// The synchronous request's deadline: a cancellation token source, because <c>send()</c> holds the
    /// engine thread until it returns and there is therefore no turn of the event loop for a task to take.
    /// That is the specification's own shape for it — https://xhr.spec.whatwg.org/#dom-xmlhttprequest-send's
    /// synchronous arm <i>pauses</i> "until either processedResponse is true or this's timeout is not 0 and
    /// this's timeout milliseconds have passed", where the asynchronous arm waits in parallel.
    /// </summary>
    private void RearmSynchronousDeadline(uint milliseconds)
    {
        try
        {
            if (milliseconds == 0)
            {
                // No deadline at all: the wait is abandoned rather than left to fire against a request that
                // no longer has one.
                _scriptDeadline.CancelAfter(Timeout.InfiniteTimeSpan);
                return;
            }

            _scriptDeadline.CancelAfter(RemainingUntil(milliseconds));
        }
        catch (ObjectDisposedException)
        {
            // Raced with a settle that already released the sources; the request is over either way.
        }
    }

    /// <summary>
    /// Drops the scheduled <c>timeout</c>, if there is one. Every call site is on the engine thread, which is
    /// the only thread the timer queue may be touched from.
    /// </summary>
    private void CancelTimeoutTimer()
    {
        if (_timeoutTimerId == 0)
        {
            return;
        }

        _state.Timers?.Cancel(_timeoutTimerId);
        _timeoutTimerId = 0;
    }

    /// <summary>
    /// The request, the redirect loop and the bounded body read — every line of it off the engine thread.
    /// </summary>
    private async Task<XhrResponseData> SendAsync(HttpClient client, FetchPolicy policy, bool reportProgress)
    {
        try
        {
            return await SendCoreAsync(client, policy, reportProgress).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            // The observer is owed exactly one terminal call, and every failure of this request arrives here:
            // a refused hop, a blown cap, an abort, a timeout, a transport error. Reporting it is what keeps a
            // host network log from showing an XMLHttpRequest as sent and never answered.
            _observation?.Failed(exception.Message, exception);
            _resourceTiming?.Complete(0, failed: true);
            throw;
        }
    }

    private async Task<XhrResponseData> SendCoreAsync(HttpClient client, FetchPolicy policy, bool reportProgress)
    {
        var network = _state.FetchNetwork;
        var uploadLength = _body?.Length ?? 0;
        _resourceTiming = ResourceTiming.Start(_engine, _realm, _url.Serialize(excludeFragment: true),
            "xmlhttprequest", network.SameOriginReference?.SerializeOrigin(),
            _xhr.WithCredentials ? JsRequest.CredentialsInclude : JsRequest.CredentialsSameOrigin);

        var request = new FetchRequestSnapshot
        {
            Method = _method,
            Url = _url,
            Headers = new List<HeaderEntry>(_xhr.AuthorRequestHeaders.Entries),
            Body = _body,
            Redirect = JsRequest.RedirectFollow,

            // https://xhr.spec.whatwg.org/#dom-xmlhttprequest-withcredentials: the member selects the request's
            // credentials mode, and "same-origin" is what an XMLHttpRequest starts with.
            Credentials = _xhr.WithCredentials ? JsRequest.CredentialsInclude : JsRequest.CredentialsSameOrigin,

            // https://xhr.spec.whatwg.org/#the-send()-method step 11: "use-CORS-preflight flag is set if this's
            // upload listener flag is set". Read only when the transport enforces CORS.
            UseCorsPreflight = _xhr.UploadListenerFlag,
            Referrer = _referrer,
            ReferrerPolicy = network.ReferrerPolicy,
            ResourceTiming = _resourceTiming,
        };

        var observation = FetchObservation.Create(network.Observer, FetchInitiator.XmlHttpRequest);
        _observation = observation;

        using var exchange = await FetchTransport
            .SendForStreamAsync(client, request, policy, _cancellation.Token, observation)
            .ConfigureAwait(false);

        var response = exchange.Response;
        var status = (int) response.StatusCode;

        // Read before the headers are collected, and not only for the cap below: a response built in memory
        // computes its length on first access and only then carries the header.
        var declaredLength = response.Content.Headers.ContentLength;

        var headers = new HeaderList();
        Collect(headers, response.Headers);
        Collect(headers, response.Content.Headers);

        // The same rule main fetch applies: a HEAD carries the headers a GET would have had and none of the
        // bytes they describe, and a null body status transfers nothing either.
        var hasBody = !FetchValues.IsNullBodyStatus(status)
            && !string.Equals(exchange.Method, "HEAD", StringComparison.Ordinal);

        if (hasBody && declaredLength is { } declared && declared > policy.MaxResponseBytes)
        {
            throw TooLarge(policy);
        }

        var head = new XhrResponseData
        {
            Status = status,
            StatusText = response.ReasonPhrase ?? string.Empty,
            Headers = headers,
            Url = exchange.Url.Serialize(excludeFragment: true),
            DeclaredLength = hasBody ? declaredLength ?? 0 : 0,
        };

        // The final response, reported here rather than by the redirect loop, which only reports the hops it
        // walks past — the debt FetchObservation.FinalResponse names, paid with the headers already collected
        // above rather than by reading them off the response a second time.
        Observe(observation, head, exchange);

        // https://fetch.spec.whatwg.org/#concept-filtered-response-cors: a cross-origin response reaches script
        // through the CORS filter, after the observer was told the whole list. An XMLHttpRequest is always in
        // cors mode, so an opaque response cannot arise here.
        if (exchange.Tainting == ResponseTainting.Cors)
        {
            FetchCors.FilterResponseHeaders(head.Headers.Entries, exchange.IncludeCredentials);
        }

        if (!hasBody)
        {
            observation?.Completed(0);
            _resourceTiming?.Complete(0);
        }

        if (reportProgress)
        {
            // The upload is over by the time a response has a status line, whatever the content reported.
            Post(() =>
            {
                _xhr.UploadedLength = uploadLength;
                _xhr.ReceiveResponseHead(head.Status, head.StatusText, head.Headers, head.Url, head.DeclaredLength);
            });
        }

        if (!hasBody)
        {
            return head;
        }

        System.IO.Stream body;
        try
        {
            body = await response.Content.ReadAsStreamAsync(_cancellation.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not FetchFailureException)
        {
            throw new FetchFailureException(FetchFailureKind.Network, $"Reading the response body of '{head.Url}' failed: {ex.Message}", ex);
        }

        var buffer = new byte[ChunkSize];
        var collected = reportProgress ? null : new System.IO.MemoryStream();
        long total = 0;

        while (true)
        {
            var read = await body.ReadAsync(buffer.AsMemory(), _cancellation.Token).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > policy.MaxResponseBytes)
            {
                throw TooLarge(policy);
            }

            // The debt every SendForStreamAsync caller owes its observer, the body half of it: this loop is
            // what pulls the bytes off the wire, so it is the only place OnData can be raised from.
            observation?.Data(buffer.AsSpan(0, read));

            // A copy per chunk, because the buffer is about to be reused and the engine thread has not read
            // it yet — for the synchronous path the copy goes straight into the collector instead.
            if (collected is not null)
            {
                collected.Write(buffer, 0, read);
                continue;
            }

            var chunk = buffer.AsSpan(0, read).ToArray();
            Post(() => _xhr.ReceiveBodyChunk(chunk));
        }

        observation?.Completed(total);
        _resourceTiming?.Complete(total);

        return collected is null
            ? head
            : head with { Body = collected.ToArray() };
    }

    /// <summary>
    /// Hands the final response to the observer, with the headers this request already collected.
    /// </summary>
    private static void Observe(FetchObservation? observation, XhrResponseData head, FetchExchange exchange)
    {
        if (observation is null)
        {
            return;
        }

        var entries = head.Headers.Entries;
        var reported = new FetchHeader[entries.Count];
        for (var i = 0; i < entries.Count; i++)
        {
            reported[i] = new FetchHeader(entries[i].LowerName, entries[i].Value);
        }

        observation.FinalResponse(exchange, reported);
    }

    private static FetchFailureException TooLarge(FetchPolicy policy)
        => new(FetchFailureKind.ResponseTooLarge, $"The response body exceeded the {policy.MaxResponseBytes} byte limit set by Options.WebApi.Fetch.MaxResponseBytes.");

    /// <summary>
    /// Every value of every header becomes its own entry, so a response carrying several <c>Set-Cookie</c>
    /// headers is not silently folded into one.
    /// </summary>
    private static void Collect(HeaderList headers, System.Net.Http.Headers.HttpHeaders source)
    {
        foreach (var header in source.NonValidated)
        {
            foreach (var value in header.Value)
            {
                headers.Append(header.Key, value);
            }
        }
    }

    /// <summary>
    /// Off the engine thread: classify the outcome and queue the engine-thread half behind whatever chunk
    /// jobs are already in the queue.
    /// </summary>
    private void CompleteAsynchronously(Task<XhrResponseData> task)
    {
        var outcome = task.IsCompletedSuccessfully
            ? XhrOutcome.Success
            : Classify(Unwrap(task.Exception));

        if (outcome == XhrOutcome.Abandoned)
        {
            // Nothing is settled, but the bookkeeping still has to happen on the engine thread.
            Post(Release, evenIfSuperseded: true);
            return;
        }

        Post(() =>
        {
            Release();

            if (outcome == XhrOutcome.Success)
            {
                _xhr.HandleResponseEndOfBody();
                return;
            }

            Settle(outcome);
        });
    }

    /// <summary>
    /// The transport failure itself rather than the <see cref="AggregateException"/> wrapper, which says
    /// nothing a classification can use.
    /// </summary>
    private static Exception? Unwrap(AggregateException? exception)
        => exception is { InnerExceptions.Count: 1 } ? exception.InnerExceptions[0] : exception;

    /// <summary>
    /// https://xhr.spec.whatwg.org/#handle-errors, in the order it names: timed out, then aborted, then a
    /// network error. The engine's own cancellation comes first of all and settles nothing.
    /// </summary>
    private XhrOutcome Classify(Exception? exception)
    {
        if (exception is OperationCanceledException || _cancellation.IsCancellationRequested)
        {
            if (_engineCancellation.IsCancellationRequested)
            {
                return XhrOutcome.Abandoned;
            }

            if (_abortSource.IsCancellationRequested)
            {
                return XhrOutcome.Aborted;
            }

            if (_scriptDeadline.IsCancellationRequested || _hostDeadline.IsCancellationRequested)
            {
                return XhrOutcome.Timeout;
            }

            // Neither source fired, so the engine abandoned the request at a global-snapshot restore — and
            // the restore's own generation fence discards the job below.
            return XhrOutcome.Abandoned;
        }

        return XhrOutcome.NetworkError;
    }

    /// <summary>
    /// The engine-thread half of a failure: the request error steps for whichever event the outcome names.
    /// </summary>
    private void Settle(XhrOutcome outcome)
    {
        if (!ReferenceEquals(_xhr.CurrentOperation, this))
        {
            // Superseded by an abort(), an open() or a restore, each of which has already done whatever it
            // owed the object.
            return;
        }

        switch (outcome)
        {
            case XhrOutcome.Timeout:
                _xhr.RunRequestErrorSteps(
                    JsXmlHttpRequestEventTarget.TimeoutEventType,
                    DomExceptionNames.Timeout,
                    "The request timed out.");
                break;

            case XhrOutcome.NetworkError:
                _xhr.RunRequestErrorSteps(
                    JsXmlHttpRequestEventTarget.ErrorEventType,
                    DomExceptionNames.Network,
                    "The request failed.");
                break;

            default:
                // Aborted and Abandoned both settle nothing: abort() already ran the steps on its own stack,
                // and an abandoned request has nobody left to tell.
                break;
        }
    }

    /// <summary>
    /// The task an asynchronous request's <c>timeout</c> runs when the loop reaches it: terminate the fetch
    /// controller, then https://xhr.spec.whatwg.org/#handle-errors' <c>timeout</c> arm.
    /// </summary>
    /// <remarks>
    /// Being a task rather than a wall-clock deadline is the whole point, and it is what
    /// <c>xhr/xhr-timeout-longtask.any.js</c> asserts: a response that arrived while a long-running task held
    /// the loop is delivered by the job already queued behind it, and this deadline — promoted only once that
    /// queue has run dry — then finds the request finished and does nothing.
    /// </remarks>
    private void HandleTimeoutTimer()
    {
        _timeoutTimerId = 0;
        _xhr.HandleTimeout(this);
    }

    /// <summary>
    /// Queues one engine-thread job carrying the generation this request was registered in, and entering the
    /// realm it started in.
    /// </summary>
    private void Post(Action action, bool evenIfSuperseded = false)
    {
        _engine.AddToEventLoop(() => RunOnEngineThread(action, evenIfSuperseded), _registration, EventLoopJobKind.Task);
    }

    /// <summary>
    /// On the engine thread, in the realm the request started in — and only while this operation is
    /// still the one its object names, so an <c>abort()</c> or a second <c>open()</c> silences whatever
    /// the transport had already queued.
    /// </summary>
    private void RunOnEngineThread(Action action, bool evenIfSuperseded)
    {
        if (!evenIfSuperseded && !ReferenceEquals(_xhr.CurrentOperation, this))
        {
            return;
        }

        var entered = false;
        if (!ReferenceEquals(_engine.Realm, _realm))
        {
            _engine.EnterExecutionContext(_realm.GlobalEnv, _realm.GlobalEnv, _realm, privateEnvironment: null, strict: _engine.Options.Strict);
            entered = true;
        }

        try
        {
            action();
        }
        finally
        {
            if (entered)
            {
                _engine.LeaveExecutionContext();
            }
        }
    }

    private void Release() => Dispose();

    /// <summary>
    /// Leaves the in-flight set and frees the four cancellation sources, exactly once. Every call site is
    /// on the engine thread; the interlock is there because a cancelled request can reach it from both the
    /// settle job and <c>abort()</c>.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _released, 1) != 0)
        {
            return;
        }

        _state.UnregisterXhr(this);
        CancelTimeoutTimer();
        _cancellation.Dispose();
        _abortSource.Dispose();
        _hostDeadline.Dispose();
        _scriptDeadline.Dispose();
    }

    /// <summary>
    /// <c>abort()</c> and <c>open()</c>: cancel the transport so the socket goes at once. Whatever the
    /// transport does next finds itself superseded, because the object no longer names this operation.
    /// </summary>
    internal void Abandon()
    {
        try
        {
            _abortSource.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Raced with a settle that already released it; there is nothing left to cancel.
        }

        Release();
    }

    /// <summary>
    /// A <c>RestoreGlobalSnapshot</c>: the same cancellation, plus the object's own half of it, because there
    /// will be no job to run it.
    /// </summary>
    internal void AbandonForRestore()
    {
        Abandon();
        _xhr.AbandonForRestore();
    }

    /// <summary>
    /// Cancels the request and leaves the object in its state without an event, see
    /// <see cref="WebApiEngineState.DiscardRequests"/>.
    /// </summary>
    internal void Discard() => _xhr.DiscardOperation(this);

    /// <summary>
    /// One <c>send()</c>'s response as plain CLR data, classified off the engine thread.
    /// </summary>
    /// <remarks>
    /// <see cref="Body"/> is filled only for a synchronous request, where nothing was reported chunk by
    /// chunk; the asynchronous path hands its bytes over as it reads them and leaves this null.
    /// </remarks>
    private sealed record XhrResponseData
    {
        internal required int Status { get; init; }

        internal required string StatusText { get; init; }

        internal required HeaderList Headers { get; init; }

        internal required string Url { get; init; }

        /// <summary>What <c>Content-Length</c> declared, or 0 for a response with no body to read.</summary>
        internal required long DeclaredLength { get; init; }

        internal byte[]? Body { get; init; }
    }

    /// <summary>
    /// The <c>timeout</c> timer's task in the shape the timer queue takes its callbacks in — the same shape
    /// <c>EventSource</c>'s reconnection delay and <c>requestIdleCallback</c>'s timeout are written as.
    /// </summary>
    private sealed class TimeoutAlgorithm : ICallable
    {
        private readonly XhrOperation _operation;

        internal TimeoutAlgorithm(XhrOperation operation)
        {
            _operation = operation;
        }

        public JsValue Call(JsValue thisObject, params JsCallArguments arguments)
        {
            _operation.HandleTimeoutTimer();
            return JsValue.Undefined;
        }
    }
}
#endif
