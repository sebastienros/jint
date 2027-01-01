#if NET8_0_OR_GREATER
using System.Buffers;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jint.Native;
using Jint.Native.Promise;
using Jint.Runtime;
using Jint.WebApi.Abort;
using Jint.WebApi.Streams;

namespace Jint.WebApi.Fetch;

/// <summary>
/// A network response body, streamed: the HTTP content on one side and a readable <i>byte</i> stream on the
/// other, joined by bounded read-ahead and stream backpressure.
/// <para>
/// https://fetch.spec.whatwg.org/#concept-response-body
/// </para>
/// </summary>
/// <remarks>
/// <para>
/// <b>The stream is a byte stream</b>, as https://fetch.spec.whatwg.org/#concept-body requires of every
/// body ("set up with byte reading support"), so a consumer may read it BYOB and recycle one buffer across
/// the whole download. No <c>autoAllocateChunkSize</c> is set: the transport reads into a pooled array on
/// its own thread and cannot write into a script's buffer across that boundary, so a BYOB read is served
/// out of the controller's queue like any other. What a default reader sees is unchanged — one
/// <c>Uint8Array</c> per chunk the transport produced.
/// </para>
/// <para>
/// <b>The two halves never touch each other's state directly.</b> The engine half — the underlying source's
/// <c>pull</c> and <c>cancel</c>, and everything that reaches the controller — runs on the engine thread and
/// nowhere else. The transport half is an ordinary <c>async</c> loop on the thread pool that reads at most
/// <see cref="ChunkSize"/> bytes at a time and hands each chunk over as a <b>generation-stamped event-loop
/// job</b>, which is the same fence every other cross-thread completion in Jint sits behind: a chunk that
/// arrives after <c>RestoreGlobalSnapshot</c> is discarded at dequeue rather than enqueued into a stream the
/// restored engine can see.
/// </para>
/// <para>
/// <b>Backpressure is the point.</b> The stream permits 64 KiB of read-ahead, and
/// <c>pull</c>'s promise stays pending until that chunk has been enqueued — so the standard's own
/// <c>[[pulling]]</c> guard bounds the loop to one outstanding read, and a consumer that stops reading stops
/// the socket. The signal between them is a <see cref="SemaphoreSlim"/> released once per pull; nothing
/// larger is needed, because there is never more than one pull outstanding.
/// </para>
/// <para>
/// <b>The size cap is enforced per chunk</b>, on the running total of decompressed bytes, so a body that
/// exceeds <c>Options.WebApi.Fetch.MaxResponseBytes</c> errors the stream at the chunk that crossed the line
/// and drops the connection there. Unlike the buffered implementation this replaces, the cap can no longer
/// reject the <c>fetch</c> promise itself: by the time a single byte of the body has been read, the promise
/// has resolved with the response — which is what the standard prescribes and what a browser does. A
/// <c>Content-Length</c> that already exceeds the cap is still refused before the promise settles, because
/// that is known while the headers are being read. So is every end of the body of a request with integrity
/// metadata, which the transport has read and checked before it makes this stream over the bytes.
/// </para>
/// <para>
/// <b>What ends a body early, and who says so to the script.</b> <c>cancel()</c>, a restore and the abort of a
/// document are the engine half's own. An aborted signal is too: an abort algorithm errors the stream with the
/// signal's reason while the signal aborts, also after the last byte has arrived, for as long as the stream is
/// readable (https://fetch.spec.whatwg.org/#abort-fetch). The deadline is noticed by the transport half, which
/// posts the <c>TimeoutError</c> that <c>fetch</c> itself rejects with. An engine cancellation stops the
/// download and settles nothing, as <see cref="FetchOperation"/> does before the headers.
/// </para>
/// </remarks>
internal sealed class FetchBodyStream : IDisposable
{
    /// <summary>
    /// The most bytes one read takes, and therefore the largest chunk a script sees. 64 KiB is what one pull
    /// answers with when the socket has that much ready; a slower server simply produces smaller chunks.
    /// </summary>
    internal const int ChunkSize = 64 * 1024;

    // ---- transport half: touched on the thread pool, never by the engine ----

    private readonly HttpResponseMessage _message;
    private readonly Stream _content;
    private readonly long _maxBytes;

    /// <summary>
    /// The host's observer for this request, or <see langword="null"/> when there is none. Every call to it
    /// is made from the read loop, on a thread pool thread, which is the contract a <c>FetchObserver</c> is
    /// documented under.
    /// </summary>
    private readonly FetchObservation? _observation;
    private readonly FetchResourceTiming? _resourceTiming;

    /// <summary>
    /// Released once per <c>pull</c>. Never more than one release is outstanding, because the standard's own
    /// <c>[[pulling]]</c> guard admits one pull at a time.
    /// </summary>
    private readonly SemaphoreSlim _demand = new(0);

    private long _total;

    // ---- what can end the download early: set by Attach before the read loop starts, and read by both halves ----

    private EngineCancellation _engineCancellation;
    private CancellationToken _signalToken;
    private TimeSpan _timeout;

    // ---- engine half: touched on the engine thread, never by the transport ----

    private Engine _engine = null!;
    private Realm _realm = null!;
    private EventLoopRegistration _registration;
    private JsReadableStream _stream = null!;
    private JsAbortSignal _signal = null!;

    /// <summary>
    /// What the signal holds for this body, kept to take it from the signal again. It holds the body weakly: a signal
    /// can outlive any number of them, and must not keep what script has dropped, with the bytes queued in it.
    /// </summary>
    private Action? _abortAlgorithm;
    private CancellationTokenSource _cancellation = null!;
    private PromiseCapability? _pull;
    private bool _finished;

    internal FetchBodyStream(HttpResponseMessage message, Stream content, long maxBytes, FetchObservation? observation = null,
        FetchResourceTiming? resourceTiming = null)
    {
        _message = message;
        _content = content;
        _maxBytes = maxBytes;
        _observation = observation;
        _resourceTiming = resourceTiming;
    }

    /// <summary>
    /// Lets go of everything the transport half holds. Called for a body that will never be read — a response
    /// whose settle job the generation fence discarded, one abandoned before its stream existed, or one whose
    /// signal aborted before then — and again from the read loop's own exit, which is why it must be safe to
    /// call twice.
    /// </summary>
    public void Dispose()
    {
        _message.Dispose();
        _demand.Dispose();
    }

    /// <summary>
    /// Builds the <c>ReadableStream</c> the response's <c>body</c> attribute answers with and starts the
    /// transport loop behind it. Runs on the engine thread, in the realm the fetch was started in.
    /// </summary>
    /// <param name="engine">The engine whose event loop the chunks are delivered on.</param>
    /// <param name="realm">The realm the fetch started in, which owns the stream and its promises.</param>
    /// <param name="signal">
    /// The request's signal, which has not aborted. Its sources hold it, so the stream does not have to for an
    /// abort to arrive; it does to read the reason, and to stop observing it.
    /// </param>
    /// <param name="engineCancellation">
    /// The engine's own cancellation, as the fetch captured it when it started.
    /// </param>
    /// <param name="timeout">The whole of <c>Options.WebApi.Fetch.Timeout</c>, for the error that says it passed.</param>
    /// <param name="remainingTimeout">
    /// What is left of <c>Options.WebApi.Fetch.Timeout</c>, which the standard has no counterpart for and
    /// which is documented as covering the whole request "from the call to the last byte of the body". Kept
    /// CLR-side, like the header half of the deadline, so that an engine nobody pumps still lets go of its
    /// socket.
    /// </param>
    internal JsReadableStream Attach(
        Engine engine,
        Realm realm,
        JsAbortSignal signal,
        EngineCancellation engineCancellation,
        TimeSpan timeout,
        TimeSpan? remainingTimeout)
    {
        _engine = engine;
        _realm = realm;
        _registration = engine.CaptureEventLoopRegistration();
        _signal = signal;
        _signalToken = signal.CancellationToken;
        _engineCancellation = engineCancellation;
        _timeout = timeout;

        // The body gets a token source of its own rather than sharing the header phase's, which the settle job
        // is about to dispose. It links the raw tokens captured at the start, never a source somebody else owns,
        // so it cannot be handed one that was disposed under it. The read loop disposes it.
        _cancellation = engineCancellation.CreateLinkedTokenSource(_signalToken);

        if (remainingTimeout is { } remaining)
        {
            if (remaining <= TimeSpan.Zero)
            {
                _cancellation.Cancel();
            }
            else
            {
                _cancellation.CancelAfter(remaining);
            }
        }

        // Fetch's transport can finish a small response even when script only inspects its headers.
        // The byte controller stops pulling once this bounded queue fills; a live or larger response
        // still holds its network lease until EOF, cancellation or failure.
        _stream = ReadableStreamOperations.CreateReadableByteStream(
            engine, realm, static () => JsValue.Undefined, PullAlgorithm, CancelAlgorithm, highWaterMark: ChunkSize);

        engine._webApi?.RegisterBodyStream(this);

        // "If response's body is non-null and is readable, then error response's body" — a body that has
        // arrived completely is readable until it has been read, so this outlives the download. Until then the
        // engine's list of bodies holds this object, and afterwards the stream does, through its algorithms and
        // LeftReadable, so the signal need not.
        _abortAlgorithm = AbortAlgorithmFor(new WeakReference<FetchBodyStream>(this));
        signal.AddAbortAlgorithm(_abortAlgorithm);
        _stream.LeftReadable = StopObservingSignal;

        // Task.Run rather than a bare call so the first read can never happen on the engine's thread, whatever
        // the demand count happens to be when this runs.
        _ = Task.Run(ReadLoopAsync);

        return _stream;
    }

    /// <summary>
    /// Ends the body because the evaluation cycle it belongs to has ended, see
    /// <c>WebApiEngineState.ResetTransientState</c>, or because the engine is being disposed, see
    /// <c>WebApiEngineState.Dispose</c>. Engine thread.
    /// </summary>
    /// <remarks>
    /// The controller is <b>errored</b> rather than left pending: a host holding on to the response across a
    /// restore gets a stream that says it failed instead of one that never produces another byte. The
    /// reactions that erroring schedules carry the ending cycle's generation and are discarded when the
    /// restore bumps it, which is what keeps the previous cycle's continuations out of the restored engine.
    /// </remarks>
    internal void Abandon(string why)
    {
        if (_finished)
        {
            return;
        }

        _finished = true;
        CancelTransport();

        ReadableByteStreamControllerOperations.Error(
            _stream.ByteController,
            _realm.Intrinsics.TypeError.Construct($"Failed to fetch: {why} while the response body was still streaming"));

        ResolvePull();
    }

    /// <summary>
    /// Cancels the rest of the body and leaves the stream as it is, see <c>WebApiEngineState.DiscardRequests</c>: a read that
    /// waits stays pending. Engine thread.
    /// </summary>
    internal void Discard()
    {
        if (_finished)
        {
            return;
        }

        _finished = true;
        Volatile.Write(ref _discarded, true);
        StopObservingSignal();
        CancelTransport();
    }

    private bool _discarded;

    /// <summary>
    /// The abort algorithm of the request's signal, https://fetch.spec.whatwg.org/#abort-fetch: errors the stream
    /// with the signal's reason. What waits in the queue is dropped. The signal's token has cancelled the
    /// download already.
    /// </summary>
    private void OnSignalAborted()
    {
        // No job, so no generation fence stands before it: the stream of an ended cycle stays as that end left it.
        if (!_engine.HasCycleEnded(_registration.Generation))
        {
            Fail(_signal.Reason);
        }
    }

    // Static, so that the delegate can capture nothing of the body but the weak reference.
    private static Action AbortAlgorithmFor(WeakReference<FetchBodyStream> body)
        => () =>
        {
            if (body.TryGetTarget(out var target))
            {
                target.OnSignalAborted();
            }
        };

    private void StopObservingSignal() => _signal.RemoveAbortAlgorithm(_abortAlgorithm!);

    /// <summary>
    /// Tells the host's observer and the resource timing that the body ended early, both of which hear of the end of
    /// a request from whoever holds its body by then. Any thread; only the first end of a request counts.
    /// </summary>
    internal void ReportFailure(string reason, Exception? exception = null)
    {
        _observation?.Failed(reason, exception);
        _resourceTiming?.Complete(_total, failed: true);
    }

    /// <summary>
    /// https://streams.spec.whatwg.org/#dictdef-underlyingsource — the pull algorithm. Its promise stays
    /// pending until the chunk it asked for has been enqueued, which is what makes the standard's
    /// <c>[[pulling]]</c> guard the backpressure valve for the socket.
    /// </summary>
    private JsPromise PullAlgorithm()
    {
        if (_finished)
        {
            return StreamPromises.ResolvedWithUndefined(_engine, _realm);
        }

        if (_pull is null)
        {
            _pull = StreamPromises.NewPromise(_engine, _realm);
            try
            {
                _demand.Release();
            }
            catch (ObjectDisposedException)
            {
                // The read loop has already exited and let go of the transport; the outcome it posted is on
                // its way through the event loop and will settle this pull.
            }
        }

        return StreamPromises.PromiseOf(_pull);
    }

    /// <summary>
    /// The cancel algorithm: <c>response.body.cancel()</c>, a reader's <c>cancel()</c>, or a pipe that gave
    /// up. The connection goes with it — there is nothing left to read it for.
    /// </summary>
    private JsPromise CancelAlgorithm(JsValue reason)
    {
        Finish();
        return StreamPromises.ResolvedWithUndefined(_engine, _realm);
    }

    /// <summary>
    /// The transport loop. Nothing here touches the engine: every outcome leaves as a generation-stamped
    /// job, and the engine half decides what it means.
    /// </summary>
    private async Task ReadLoopAsync()
    {
        var token = _cancellation.Token;
        var buffer = ArrayPool<byte>.Shared.Rent(ChunkSize);

        try
        {
            while (true)
            {
                await _demand.WaitAsync(token).ConfigureAwait(false);

                int read;
                try
                {
                    read = await _content.ReadAsync(buffer.AsMemory(0, ChunkSize), token).ConfigureAwait(false);
                }
                // A read that the token ended has not failed, whatever it threw; see below.
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    var failed = "Reading the response body failed: " + ex.Message;
                    ReportFailure(failed, ex);
                    Post(null, new FetchFailureException(FetchFailureKind.Network, failed, ex));
                    return;
                }

                if (read == 0)
                {
                    _observation?.Completed(_total);
                    _resourceTiming?.Complete(_total);
                    Post(null, null);
                    return;
                }

                // Counted before the chunk is handed over, so the cap is never overshot by a whole chunk and
                // the connection is dropped as soon as the limit is known to be broken.
                _total += read;
                if (_total > _maxBytes)
                {
                    var message = $"The response body exceeded the {_maxBytes} byte limit set by Options.WebApi.Fetch.MaxResponseBytes.";
                    ReportFailure(message);
                    Post(null, new FetchFailureException(FetchFailureKind.ResponseTooLarge, message));
                    return;
                }

                // The observer sees the chunk before the engine does, and sees it as a window onto the
                // pooled buffer: one that keeps the bytes copies them, which is what its contract says.
                _observation?.Data(buffer.AsSpan(0, read));

                Post(buffer.AsSpan(0, read).ToArray(), null);
            }
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            EndCancelled();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            Dispose();
            _cancellation.Dispose();
        }
    }

    /// <summary>
    /// The transport half of a cancelled download: works out what cancelled the token, tells the observer, and for
    /// the deadline alone posts an outcome. Everything else has settled the engine half itself, or is an engine
    /// cancellation, which settles nothing.
    /// </summary>
    private void EndCancelled()
    {
        var timedOut = false;
        string reason;
        if (Volatile.Read(ref _discarded))
        {
            reason = FetchOperation.DiscardedReason;
        }
        else if (_engineCancellation.IsCancellationRequested)
        {
            // Asked before the signal and the deadline, as in FetchOperation: a constraint that became an error
            // of the script would no longer bound anything.
            reason = FetchOperation.EngineCancelledReason;
        }
        else if (_signalToken.IsCancellationRequested)
        {
            reason = FetchOperation.AbortedReason;
        }
        else if (Volatile.Read(ref _finished))
        {
            // The engine half sets this before it cancels: cancel(), or the end of the evaluation cycle.
            reason = "The response body was not read to its end.";
        }
        else
        {
            timedOut = true;
            reason = FetchOperation.TimeoutMessage(_timeout);
        }

        // The fetch promise resolved when the headers arrived, so this is the observer's only notice that the
        // body ended early.
        ReportFailure(reason, timedOut ? null : new OperationCanceledException(reason));

        if (timedOut)
        {
            _engine.AddToEventLoop(TimeOut, _registration, EventLoopJobKind.Task);
        }
    }

    private void Post(byte[]? chunk, FetchFailureException? failure)
    {
        _engine.AddToEventLoop(() => Deliver(chunk, failure), _registration, EventLoopJobKind.Task);
    }

    /// <summary>
    /// The engine-thread half of one transport outcome: a chunk, the end of the body, or a failure.
    /// </summary>
    private void Deliver(byte[]? chunk, FetchFailureException? failure)
    {
        if (_finished)
        {
            return;
        }

        if (failure is not null)
        {
            Fail(FetchOperation.NetworkError(_realm, failure));
            return;
        }

        if (chunk is null)
        {
            _finished = true;
            _engine._webApi?.UnregisterBodyStream(this);
            ByteStreams.CloseAndReleasePendingByob(_stream.ByteController);
            ResolvePull();
            return;
        }

        // The array is the transport's own copy, taken out of the pooled buffer before it was posted, so
        // nothing else will ever read it and the byte controller can take it as it stands.
        ByteStreams.EnqueueOwnedBytes(_stream.ByteController, chunk);

        // Resolved after the enqueue, so the reaction that lets the controller pull again observes the chunk
        // already in the queue.
        ResolvePull();
    }

    /// <summary>The engine-thread half of a passed deadline.</summary>
    private void TimeOut()
    {
        if (!_finished)
        {
            Fail(FetchOperation.TimeoutError(_realm, _timeout));
        }
    }

    /// <summary>
    /// Errors the stream, if it is still readable, and takes nothing more from the transport.
    /// </summary>
    private void Fail(JsValue error)
    {
        _finished = true;
        _engine._webApi?.UnregisterBodyStream(this);
        ReadableByteStreamControllerOperations.Error(_stream.ByteController, error);
        ResolvePull();
    }

    /// <summary>
    /// Ends the body from the engine side, without touching the stream: the caller has already closed,
    /// errored or cancelled it.
    /// </summary>
    private void Finish()
    {
        if (_finished)
        {
            return;
        }

        _finished = true;
        _engine._webApi?.UnregisterBodyStream(this);
        CancelTransport();
        ResolvePull();
    }

    private void CancelTransport()
    {
        try
        {
            _cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The loop finished and disposed it first; there is nothing left to cancel.
        }
    }

    private void ResolvePull()
    {
        var pull = _pull;
        _pull = null;
        pull?.Resolve(JsValue.Undefined);
    }
}
#endif
