#if NET8_0_OR_GREATER
using Jint.Native;
using Jint.Native.Object;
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
/// A stream waits for its source or its sink with promise reactions, and the end of a cycle drops those. Nothing would then
/// say that the operation in flight is over, or release the lock of a pipe, and script of the next cycle would wait for the
/// stream for ever. So a stream that has work pending is errored when the cycle ends. An idle one stays usable.
/// </remarks>
internal abstract class JsStream : ObjectInstance
{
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

    /// <summary>Whether the stream waits for a promise of its source or its sink.</summary>
    internal abstract bool HasPendingWork { get; }

    /// <summary>Whether the stream is closed or errored.</summary>
    protected abstract bool HasEnded { get; }

    /// <summary>Whether the end of a cycle has nothing left to do here, now or later.</summary>
    internal bool IsInert => HasEnded && !HasPendingWork && LockHolder is null;

    /// <summary>Applies the end of the evaluation cycle to the stream and to the operation that locks it.</summary>
    /// <param name="error">What to error it with.</param>
    internal void EndWithCycle(JsValue error)
    {
        LockHolder?.EndWithCycle(error);

        if (Transform?.HasPendingWork ?? HasPendingWork)
        {
            Abandon(error);
        }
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
}
#endif
