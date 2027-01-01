#if NET8_0_OR_GREATER
using System.Net;
using System.Net.Http;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Jint.Constraints;
using Jint.Native;
using Jint.Native.Promise;
using Jint.Runtime;
using Jint.WebApi.Abort;
using Jint.WebApi.DomException;
using Jint.WebApi.Streams;

namespace Jint.WebApi.Fetch;

/// <summary>
/// The body of a fetch handler's response that only exists as a <c>ReadableStream</c>, handed to the host as an
/// <see cref="HttpContent"/> of unknown length that takes one chunk from the stream for each read.
/// </summary>
/// <remarks>
/// <para>
/// It is <see cref="FetchRequestBodyStream"/> pointing the other way. Nothing is read before the host asks, so the
/// stream's own backpressure holds. A chunk is copied on the engine's turn, and no engine object leaves it.
/// </para>
/// <para>
/// Who runs the engine follows the invocation. After <c>InvokeFetchHandlerAsync</c> each read is an entry of its own, as
/// <c>EvaluateAsync</c> is. After <c>InvokeFetchHandler</c> a read only queues its work, and the host pumps.
/// </para>
/// <para>
/// The body ends once: the stream closes or fails, the host disposes it, or the engine takes it away. The first wins.
/// </para>
/// </remarks>
internal sealed class FetchResponseBodyContent : HttpContent, IStreamLockHolder
{
    private readonly Engine _engine;
    private readonly JsReadableStreamDefaultReader _reader;

    // The cycle the stream belongs to. A job for a read carries no memory budget: Issue knows the body's.
    private readonly int _generation;
    private readonly bool _drivesEngine;
    private readonly CancellationToken _invocationToken;

    // Shared by the host's threads and the engine's turn: written under _gate.
    private readonly Lock _gate = new();

    /// <summary>The read of the stream that waits, or that has an answer no read of the host has taken.</summary>
    private ChunkRead? _read;

    /// <summary>What every read throws from now on.</summary>
    private ExceptionDispatchInfo? _failure;

    /// <summary>The stream gives no more chunks.</summary>
    private volatile bool _ended;

    private volatile bool _disposed;
    private volatile bool _takenByEngine;

    /// <summary>A dispose ended a body whose source nothing has cancelled yet.</summary>
    private volatile bool _cancelOwed;

    /// <summary>
    /// What makes the host's token abort <c>request.signal</c>, which lasts as long as the body does. Released on the
    /// engine's turn.
    /// </summary>
    private HostAbortSignalBridge? _abortBridge;

    // The host's own.
    private ReadOnlyMemory<byte> _rest;
    private int _taken;
    private int _reading;

    // The engine's own.
    private bool _cycleIsEnding;

    /// <summary>
    /// The memory operation that every read runs under. Work goes on under the budget it began with, and some of it lasts
    /// as long as the body: a loop that start() began, a fetch behind a clone(), a generator that fetches once it is asked.
    /// With one budget for all of it, a chunk that the host takes starts it over.
    /// </summary>
    private MemoryLimitConstraint.OperationState? _operation;

    internal FetchResponseBodyContent(Engine engine, JsReadableStream stream, bool drivesEngine, CancellationToken invocationToken)
    {
        _engine = engine;
        _drivesEngine = drivesEngine;
        _invocationToken = invocationToken;
        _generation = engine.EventLoopGeneration;

        // From here on the script cannot read the body it answered with.
        _reader = ReadableStreamOperations.AcquireDefaultReader(stream, holder: this);

        engine._webApi!.RegisterResponseBody(this);
    }

    /// <summary>
    /// Hands the invocation's link from the host's token to <c>request.signal</c> to a streamed answer, which is still
    /// being made when the invocation ends.
    /// </summary>
    internal static void TakeOverAbortBridge(HttpResponseMessage response, ref HostAbortSignalBridge? bridge)
    {
        if (response.Content is FetchResponseBodyContent body)
        {
            body._abortBridge = bridge;
            bridge = null;
        }
    }

    /// <summary>Whether the engine has nothing left to do for this body.</summary>
    internal bool IsOver => _ended;

    private Realm Realm => _reader.Realm;

    protected override bool TryComputeLength(out long length)
    {
        length = 0;
        return false;
    }

    protected override Stream CreateContentReadStream(CancellationToken cancellationToken)
        => throw SynchronousRead();

    protected override Task<Stream> CreateContentReadStreamAsync()
    {
        Take();
        return Task.FromResult<Stream>(new BodyStream(this));
    }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        => CopyBodyAsync(stream, CancellationToken.None);

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        => CopyBodyAsync(stream, cancellationToken);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            GiveUp();
        }

        base.Dispose(disposing);
    }

    private static NotSupportedException SynchronousRead()
        => new("The body of this response is a stream the engine produces as it is read, so it cannot be read synchronously. Use ReadAsStreamAsync, CopyToAsync or ReadAsByteArrayAsync.");

    private void Take()
    {
        if (Interlocked.Exchange(ref _taken, 1) != 0)
        {
            Throw.InvalidOperationException("The body of this response is a stream and has been taken already. It can be read once.");
        }
    }

    private async Task CopyBodyAsync(Stream destination, CancellationToken cancellationToken)
    {
        Take();

        while (await NextChunkAsync(cancellationToken).ConfigureAwait(false) is { } chunk)
        {
            await destination.WriteAsync(chunk, cancellationToken).ConfigureAwait(false);

            // A chunk is what the script chose to send now, as an event of an event stream.
            await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _reading, 1) != 0)
        {
            Throw.InvalidOperationException("The response body is already being read. Await a read before you start the next one.");
        }

        try
        {
            ReadOnlyMemory<byte> rest;
            lock (_gate)
            {
                ThrowIfFailed();

                // Under the gate, because a dispose on another thread clears it.
                rest = _rest;
            }

            ThrowIfCanceled(cancellationToken);
            if (buffer.IsEmpty)
            {
                return 0;
            }

            if (rest.IsEmpty)
            {
                if (await NextChunkAsync(cancellationToken).ConfigureAwait(false) is not { } chunk)
                {
                    return 0;
                }

                rest = chunk;
            }

            var count = System.Math.Min(rest.Length, buffer.Length);
            rest.Span.Slice(0, count).CopyTo(buffer.Span);
            _rest = rest.Slice(count);
            return count;
        }
        finally
        {
            Volatile.Write(ref _reading, 0);
        }
    }

    /// <summary>The next chunk of the stream, or <see langword="null"/> at its end.</summary>
    private async ValueTask<byte[]?> NextChunkAsync(CancellationToken cancellationToken)
    {
        ThrowIfCanceled(cancellationToken);

        ChunkRead read;
        lock (_gate)
        {
            ThrowIfFailed();

            // A read that was cancelled left its request, and the chunk is that request's.
            if (_read is null)
            {
                if (_ended)
                {
                    return null;
                }

                _read = new ChunkRead(this);
            }

            read = _read;
        }

        if (!read.Answered.IsCompleted)
        {
            if (_drivesEngine)
            {
                await PullAsEntryAsync(read, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await PullOnPumpAsync(read, cancellationToken).ConfigureAwait(false);
            }
        }

        lock (_gate)
        {
            ThrowIfFailed();
            _read = null;
            return read.Chunk;
        }
    }

    /// <summary>
    /// A read ends with its own token and, for an awaited body, with that of the invocation: the client it was for has
    /// gone. The polled shape has no token of the invocation here, and tells the script with <c>request.signal</c>.
    /// </summary>
    private void ThrowIfCanceled(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _invocationToken.ThrowIfCancellationRequested();
    }

    private void ThrowIfFailed()
    {
        ObjectDisposedException.ThrowIf(_disposed, typeof(HttpContent));
        _failure?.Throw();

        if (!_ended && (_engine.IsDisposed || _engine.IsRetired))
        {
            // Nothing of such an engine is going to run. Abandon has said it, unless the body was made too late.
            Throw.InvalidOperationException(AbandonedMessage("the engine was retired or disposed"));
        }
    }

    private static string AbandonedMessage(string why)
        => $"The response body was abandoned because {why}. Send the body first, then restore, retire or dispose the engine.";

    private async Task PullAsEntryAsync(ChunkRead read, CancellationToken cancellationToken)
    {
        // Either token ends the wait.
        CancellationTokenSource? either = null;
        var wait = cancellationToken;
        if (!wait.CanBeCanceled)
        {
            wait = _invocationToken;
        }
        else if (_invocationToken.CanBeCanceled && wait != _invocationToken)
        {
            either = CancellationTokenSource.CreateLinkedTokenSource(wait, _invocationToken);
            wait = either.Token;
        }

        try
        {
            // The reservation carries the token of the invocation, so pull() runs under what the handler ran under. The
            // token of the read does not stop pull() half way.
            var owner = _engine.ReserveAsyncHostOperation(entryToken: _invocationToken);
            await _engine.RunOnReservationAsync(
                owner,
                (body: this, read),
                static (_, state) => state.body.PullAsEntry(state.read),
                wait,
                generation: _generation).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (either is { IsCancellationRequested: true })
        {
            // Said with the token that fired, not with the one made here.
            ThrowIfCanceled(cancellationToken);
            throw;
        }
        catch (InvalidOperationException) when (_takenByEngine || _disposed)
        {
            // The engine's word for a cycle that ended, or for being busy with the cancel of a dispose. The body has
            // its own.
            lock (_gate)
            {
                ThrowIfFailed();
            }

            throw;
        }
        finally
        {
            either?.Dispose();

            // A dispose that came while this read had the engine could only queue the cancel, and an awaited host does
            // not pump between its entries. The engine is given back now: the dispose wrote the flag before it tried to
            // enter, so the cancel runs here or there.
            if (_cancelOwed && !IsBeyondCancelling)
            {
                TryCancelOnIdleEngine(read);
            }
        }
    }

    private JsValue PullAsEntry(ChunkRead read)
    {
        if (read.Promise is null)
        {
            read.Promise = StreamPromises.NewPromise(_engine, Realm);
            StreamPromises.MarkHandled(StreamPromises.PromiseOf(read.Promise));
        }

        if (_ended)
        {
            read.Promise.Resolve(JsValue.Undefined);
        }
        else
        {
            // An entry of its own, so the limits are fresh for each read.
            _engine.ExecuteWithConstraints(_engine.Options.Strict, () =>
            {
                // What the invocation left to run, such as the reaction to a stream's start(), goes first. It runs on the
                // invocation's budget, and a pull() that it began for this read would too.
                _engine.RunAvailableContinuations();
                Issue(read);
                return true;
            });
        }

        return read.Promise.PromiseInstance;
    }

    private Task PullOnPumpAsync(ChunkRead read, CancellationToken cancellationToken)
    {
        if (!read.Posted)
        {
            read.Posted = true;
            _engine.AddToEventLoop(() => Issue(read), _generation, EventLoopJobKind.Task);
        }

        return read.Answered.WaitAsync(cancellationToken);
    }

    /// <summary>Asks the stream for the chunk of <paramref name="read"/>, once. On the engine's turn.</summary>
    private void Issue(ChunkRead read)
    {
        if (!read.Issued && !_ended)
        {
            read.Issued = true;

            if (_engine._memoryLimitConstraint is { } memoryLimit)
            {
                var operation = memoryLimit.JoinForRead(ref _operation, _reader.Stream?.Maker);
                _engine.RunWithMemoryAccounting(operation, () => Pull(read));
            }
            else
            {
                Pull(read);
            }
        }
    }

    private void Pull(ChunkRead read)
    {
        Exception? interruption = null;
        try
        {
            // A loop, because a chunk in the queue is answered inside the read, and an empty one asks for the next.
            do
            {
                read.Again = false;
                read.Pulling = true;
                try
                {
                    ReadableStreamOperations.DefaultReaderRead(_reader, read);
                }
                finally
                {
                    read.Pulling = false;
                }
            }
            while (read.Again && !_ended);

            interruption = null;
        }
        catch (Exception exception) when (Interruption.Note(exception, out interruption))
        {
            throw;
        }
        finally
        {
            if (interruption is not null)
            {
                // A limit, or an exception of the host, ended pull(). The stream errors with it on a later turn, which
                // may never come, and the chunk pull() was called for may be gone. So the body has failed now.
                var error = Interruption.Of(_engine, interruption).ErrorOf(Realm, Interruption.OfJob);
                Fail(new PromiseRejectedException(error));
            }
        }
    }

    /// <param name="read">The read that gets it.</param>
    /// <param name="chunk">What the stream gave.</param>
    /// <param name="producer">The operation that made a chunk which waited in the queue.</param>
    private void OnChunk(ChunkRead read, JsValue chunk, MemoryLimitConstraint.OperationState? producer = null)
    {
        if (_ended)
        {
            return;
        }

        if (!FetchBody.TryGetChunkBytes(chunk, out var bytes))
        {
            Refuse();
            return;
        }

        if (!bytes.IsEmpty)
        {
            var copy = bytes.ToArray();

            // Here and not at the read: a pipe or a pull() that keeps itself going runs under the budget it began with,
            // whoever asks. It throws when the chunk and its copy do not fit, and then the chunk is not the host's.
            _engine._memoryLimitConstraint?.RestartBudget(_operation, producer);
            read.Chunk = copy;
            read.Answer();
        }
        else if (read.Pulling)
        {
            read.Again = true;
        }
        else
        {
            Pull(read);
        }
    }

    /// <summary>A chunk that is no <c>Uint8Array</c>: the body fails, and the source is cancelled with the reason.</summary>
    private void Refuse()
    {
        var error = Realm.Intrinsics.TypeError.Construct("The response body stream produced a chunk that is not a Uint8Array");
        Fail(new PromiseRejectedException(error));

        try
        {
            CancelSource(error);
        }
        finally
        {
            ReleaseReader();
        }
    }

    private void OnClose()
    {
        End(failure: null, byEngine: false);
        ReleaseReader();
    }

    private void OnError(JsValue error)
    {
        if (_cycleIsEnding)
        {
            // The engine is erroring what it fetched. EndWithCycle follows, and says why the body ended.
            return;
        }

        Fail(new PromiseRejectedException(error));
        ReleaseReader();
    }

    private void Fail(Exception failure) => End(failure, byEngine: false);

    /// <summary>Ends the body, if nothing has ended it before, and answers the read that waits.</summary>
    private void End(Exception? failure, bool byEngine)
    {
        ChunkRead? read;
        lock (_gate)
        {
            if (_ended)
            {
                return;
            }

            if (failure is not null)
            {
                _failure = ExceptionDispatchInfo.Capture(failure);
            }

            _takenByEngine = byEngine;
            _ended = true;
            read = _read;
        }

        read?.Answer();
        ReleaseAbortBridge();
    }

    private void ReleaseAbortBridge() => Interlocked.Exchange(ref _abortBridge, null)?.Release();

    /// <summary>
    /// The engine's transient state is going, see <c>WebApiEngineState.ResetTransientState</c>. Engine thread.
    /// </summary>
    internal void OnEngineReset(bool retiring)
    {
        if (retiring)
        {
            // Nothing else will end it: a retired engine errors no stream.
            End(new InvalidOperationException(AbandonedMessage("the engine was retired")), byEngine: true);
        }
        else
        {
            _cycleIsEnding = true;
        }
    }

    /// <summary>The engine is being disposed, see <c>WebApiEngineState.Dispose</c>.</summary>
    internal void OnEngineDisposed()
        => End(new InvalidOperationException(AbandonedMessage("the engine was disposed")), byEngine: true);

    /// <inheritdoc />
    public void EndWithCycle(JsValue error)
    {
        // A limit ends a cycle too, and then there is no order of the host's calls that would have helped.
        var why = _engine.DescribeAbandonment(
            _generation,
            "The response body",
            onRetirement: "Send the body first, then retire the engine.",
            onCycleEnd: _engine.EventLoop.LastCycleEnd is { ByHost: true }
                ? "Send the body first, then restore the engine."
                : "The rest of the body cannot be produced, so abort the response.");

        End(new InvalidOperationException(why), byEngine: true);

        _reader.Stream!.Abandon(error);
        ReleaseReader();
    }

    /// <summary>
    /// The host disposed the content or its stream: a body that has not ended is cancelled, and with it whatever feeds
    /// it. Any thread, any number of times, and it throws nothing.
    /// </summary>
    private void GiveUp()
    {
        ChunkRead? read;
        bool open;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            // Before the cancel below, which closes the stream: a waiting read must not take that for the end of the body.
            open = !_ended;
            _cancelOwed = open;
            _ended = true;
            read = _read;
            _rest = default;
        }

        // A host that waits for its pump hears at once.
        read?.Signal();

        // The job below may never run, so the token lets go of the engine here. The list entry goes with the job.
        Volatile.Read(ref _abortBridge)?.Detach();

        if (!open || IsBeyondCancelling)
        {
            return;
        }

        // Twice, because a try that fails can hold the engine for a moment, and a read that ends just then is turned away
        // with its own. When the second one fails, that read still has the engine and cancels after it.
        if (!_drivesEngine || !(TryCancelOnIdleEngine(read) || TryCancelOnIdleEngine(read)))
        {
            _engine.AddToEventLoop(() => Cancel(read), _generation, EventLoopJobKind.Task);
        }
    }

    /// <summary>Nothing of the stream is going to run any more, so there is nothing to cancel.</summary>
    private bool IsBeyondCancelling => _engine.IsDisposed || _engine.IsRetired || _engine.HasCycleEnded(_generation);

    /// <summary>
    /// Cancels in an entry of its own, if nothing is using the engine, and says whether it did. Any thread; it throws
    /// nothing.
    /// </summary>
    private bool TryCancelOnIdleEngine(ChunkRead? waiting)
    {
        if (!_engine.TryEnterIdleHostCall(out var ownership))
        {
            return false;
        }

        using (ownership)
        {
            try
            {
                _engine.ExecuteWithConstraints(_engine.Options.Strict, () =>
                {
                    Cancel(waiting);

                    // Nobody pumps between the entries of an awaited host, and a pipe passes the cancel on in jobs.
                    _engine.RunAvailableContinuations();
                    return true;
                });
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // Dispose reports nothing. What is left of the stream goes with the engine.
            }
        }

        return true;
    }

    /// <summary>Cancels the source and lets the stream go. It may be asked again, and then does nothing more.</summary>
    private void Cancel(ChunkRead? waiting)
    {
        _cancelOwed = false;
        try
        {
            CancelSource(Realm.Intrinsics.DomException.CreateException(
                DomExceptionNames.Abort,
                "The host disposed the response before it had read the body."));
        }
        finally
        {
            ReleaseReader();
            ReleaseAbortBridge();

            // The read of an awaited host waits for this promise.
            waiting?.Promise?.Resolve(JsValue.Undefined);
        }
    }

    private void CancelSource(JsValue reason)
    {
        if (_reader.Stream is { State: ReadableStreamState.Readable })
        {
            // Nobody hears what cancel() answers, so a rejection is not the script's to handle.
            StreamPromises.MarkHandled(ReadableStreamOperations.ReaderGenericCancel(_reader, reason));
        }
    }

    private void ReleaseReader()
    {
        if (_reader.Stream is not null)
        {
            ReadableStreamOperations.DefaultReaderRelease(_reader);
        }
    }

    /// <summary>The one read of the stream that is in flight.</summary>
    private sealed class ChunkRead(FetchResponseBodyContent body) : ReadRequest
    {
        private readonly TaskCompletionSource _answered = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Completes when there is a chunk, or the body has ended.</summary>
        internal Task Answered => _answered.Task;

        internal byte[]? Chunk;

        /// <summary>What an awaited read waits for. Engine thread.</summary>
        internal PromiseCapability? Promise;

        internal bool Issued;
        internal bool Posted;
        internal bool Pulling;
        internal bool Again;

        /// <summary>Wakes the host. Any thread.</summary>
        internal void Signal() => _answered.TrySetResult();

        /// <summary><see cref="Signal"/>, and settles what an awaited read waits for. Engine thread.</summary>
        internal void Answer()
        {
            Signal();
            Promise?.Resolve(JsValue.Undefined);
        }

        internal override void ChunkSteps(JsValue chunk) => body.OnChunk(this, chunk);

        internal override void QueuedChunkSteps(JsValue chunk, MemoryLimitConstraint.OperationState? producer)
            => body.OnChunk(this, chunk, producer);

        internal override void CloseSteps() => body.OnClose();

        internal override void ErrorSteps(JsValue error) => body.OnError(error);
    }

    /// <summary>What <see cref="HttpContent.ReadAsStreamAsync()"/> answers.</summary>
    private sealed class BodyStream(FetchResponseBodyContent body) : Stream
    {
        public override bool CanRead => !body._disposed;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            ValidateBufferArguments(buffer, offset, count);
            return body.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => body.ReadAsync(buffer, cancellationToken);

        public override int Read(byte[] buffer, int offset, int count) => throw SynchronousRead();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                body.GiveUp();
            }

            base.Dispose(disposing);
        }
    }
}
#endif
