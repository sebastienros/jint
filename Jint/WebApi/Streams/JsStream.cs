#if NET8_0_OR_GREATER
using Jint.Native;
using Jint.Native.Object;
using Jint.Native.Promise;
using Jint.Runtime;

namespace Jint.WebApi.Streams;

/// <summary>
/// An operation of the engine that holds the lock on a stream, such as a pipe. Script has no reader or writer it could
/// release instead.
/// </summary>
internal interface IStreamLockHolder
{
    /// <summary>
    /// Ends what the operation cannot finish any more, because its jobs and reactions were dropped with their evaluation
    /// cycle. Runs no script.
    /// </summary>
    /// <param name="error">What a stream is errored with for that.</param>
    void EndWithCycle(JsValue error);
}

/// <summary>
/// What a <c>ReadableStream</c> and a <c>WritableStream</c> share: what becomes of a stream that outlives its evaluation
/// cycle.
/// </summary>
/// <remarks>
/// <para>
/// A stream waits for its source or its sink with promise reactions, and the end of a cycle drops those. Nothing would then
/// say that the operation in flight is over, or release the lock of a pipe, and script of the next cycle would wait for the
/// stream for ever. So a stream that has work pending is errored when the cycle ends. An idle one stays usable.
/// </para>
/// <para>
/// The engine knows a stream only while it waits or an operation locks it, so an idle or short-lived one costs nothing. Every
/// call of a source, a sink or a transformer therefore goes through <see cref="WaitUpon"/>. Waits overlap: a transform stream
/// can be cancelled while a chunk is still being transformed.
/// </para>
/// <para>
/// A transferred stream counts as waiting until it has ended, see <see cref="HasOpenChannel"/>.
/// </para>
/// </remarks>
internal abstract class JsStream : ObjectInstance, IPromiseWaiter
{
    private int _waits;
    private WeakRegistry<JsStream>.Entry? _entry;

    private protected JsStream(Engine engine, Realm realm) : base(engine, ObjectClass.Object)
    {
        Realm = realm;
    }

    /// <summary>
    /// The realm the stream was created in, which is the realm every promise it hands out belongs to.
    /// </summary>
    internal Realm Realm { get; }

    /// <summary>
    /// The transform stream this is one side of, or <see langword="null"/>. Its sides wait for each other, so they are
    /// errored together.
    /// </summary>
    internal JsTransformStream? Transform { get; set; }

    /// <summary>The operation of the engine the stream is locked by, or <see langword="null"/>.</summary>
    protected abstract IStreamLockHolder? LockHolder { get; }

    /// <summary>
    /// Whether the stream is one end of a message channel that is still open, because it was transferred
    /// (<see cref="CrossRealmTransform"/>). The channel belongs to the evaluation cycle and is closed with it, so nothing
    /// that is sent through the stream would arrive after that.
    /// </summary>
    internal bool HasOpenChannel
    {
        get;
        set
        {
            field = value;
            UpdateEntry();
        }
    }

    /// <summary>
    /// Whether somebody waits for what the other end of the open channel does next. The promise they have does not lead to the
    /// stream, so the engine has to keep the stream, and with it both ports of the channel, until the promise is settled.
    /// Nobody waits for the pipe that a transfer starts, although it reads or writes all the time.
    /// </summary>
    private bool WaitsForChannel
        => HasOpenChannel && HasPendingRequest && LockHolder is not ReadableStreamPipe { IsUnobserved: true };

    /// <summary>Whether a read or a write of the stream has not been answered.</summary>
    private protected virtual bool HasPendingRequest => _waits > 0;

    /// <summary>Whether the stream waits for its source or its sink in a way that matters to whoever uses it.</summary>
    internal virtual bool HasPendingWork => _waits > 0 || HasOpenChannel;

    /// <summary>
    /// Whether the end of the evaluation cycle errors the stream. The two sides of a transform stream wait for each other.
    /// </summary>
    internal bool EndsWithCycle => Transform?.HasPendingWork ?? HasPendingWork;

    /// <summary>
    /// "Let promise be the result of performing <paramref name="algorithm"/>", one of the source, the sink or the transformer,
    /// with what follows "upon fulfillment of" and "upon rejection of" that promise. The stream waits until then. Neither
    /// happens when the cycle has ended inside the algorithm: <see cref="EndWithCycle"/> has settled what it was for.
    /// </summary>
    internal void WaitUpon<TState>(
        TState state,
        Func<TState, JsPromise> algorithm,
        Action<JsValue> onFulfilled,
        Action<JsValue> onRejected)
    {
        // Before the call and not after it, because the cycle can end inside.
        var wait = BeginWait();
        StreamPromises.PerformThen(Engine, Realm, state, algorithm, new WaitContinuation(this, onFulfilled, onRejected), wait);
    }

    private EventLoopRegistration BeginWait()
    {
        _waits++;
        UpdateEntry();
        return Engine.CaptureEventLoopRegistration();
    }

    /// <summary>
    /// "Let startResult be the result of performing startAlgorithm. (This might throw an exception.) Let startPromise be a
    /// promise resolved with startResult." — https://streams.spec.whatwg.org/#set-up-readable-stream-default-controller and
    /// its two counterparts, with the reactions to that promise.
    /// </summary>
    /// <remarks>
    /// The return type of <c>start()</c> is <c>any</c>, so an exception it raises is not converted to a rejection and
    /// propagates out of the constructor. There is no stream then that anybody could wait for.
    /// </remarks>
    internal void Start(Func<JsValue> startAlgorithm, Action<JsValue> onFulfilled, Action<JsValue> onRejected)
    {
        var wait = BeginWait();
        JsPromise? promise = null;
        try
        {
            promise = StreamPromises.ResolvedWith(Engine, Realm, startAlgorithm());
        }
        finally
        {
            if (promise is null)
            {
                EndWait();
            }
        }

        PromiseOperations.PerformPromiseThen(Engine, promise, new WaitContinuation(this, onFulfilled, onRejected), wait);
    }

    private void EndWait()
    {
        _waits--;
        UpdateEntry();
    }

    /// <summary>Enters the stream with the engine or takes it out. Also for a change of <see cref="LockHolder"/>.</summary>
    internal void UpdateEntry()
    {
        if (_waits > 0 || HasOpenChannel || LockHolder is not null)
        {
            _entry ??= Engine.WaitingStreams.Add(this);
            _entry.Held = WaitsForChannel ? this : null;
        }
        else if (_entry is not null)
        {
            Engine.WaitingStreams.Remove(_entry);
            _entry = null;
        }
    }

    /// <summary>Applies the end of the evaluation cycle to the stream and to the operation that locks it.</summary>
    /// <param name="error">What to error it with.</param>
    internal void EndWithCycle(JsValue error)
    {
        LockHolder?.EndWithCycle(error);

        if (EndsWithCycle)
        {
            Abandon(error);
        }

        // The reactions that would end the waits were dropped, and the channel is closed. This also updates the entry.
        _waits = 0;
        HasOpenChannel = false;
    }

    /// <summary>
    /// Errors the stream, and the other side of a transform stream with it, without a call to the source, the sink or the
    /// transformer: they are script of the cycle that ended.
    /// </summary>
    /// <param name="error">What to error it with. A stream that is errored already keeps its own.</param>
    internal void Abandon(JsValue error)
    {
        if (Transform is { } transform)
        {
            TransformStreamOperations.Abandon(transform, error);
        }
        else
        {
            AbandonSide(error);
        }
    }

    /// <summary><see cref="Abandon"/> for this stream alone.</summary>
    internal abstract void AbandonSide(JsValue error);

    /// <summary>
    /// Adds every promise that script has of the stream. An error of the source, the sink or the transformer rejects them
    /// all, those of the other side of a transform stream too.
    /// </summary>
    public void AddWaiting(List<JsPromise> waiting)
    {
        if (Transform is { } transform)
        {
            transform.Readable.AddWaitingOfSide(waiting);
            transform.Writable.AddWaitingOfSide(waiting);

            // Not there for a transform stream that arrived through a transfer.
            transform.Controller?.FinishCapability?.AddWaiting(waiting);
        }
        else
        {
            AddWaitingOfSide(waiting);
        }
    }

    /// <summary><see cref="AddWaiting"/> for this stream alone.</summary>
    private protected abstract void AddWaitingOfSide(List<JsPromise> waiting);

    private sealed class WaitContinuation(JsStream stream, Action<JsValue> onFulfilled, Action<JsValue> onRejected)
        : IPromiseContinuation
    {
        public void Invoke(Engine engine, JsValue value, ReactionType type)
        {
            stream.EndWait();

            var handler = type == ReactionType.Fulfill ? onFulfilled : onRejected;
            handler(value);
        }

        public void AddWaiting(List<JsPromise> waiting) => stream.AddWaiting(waiting);
    }
}
#endif
