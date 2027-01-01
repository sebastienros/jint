#if NET8_0_OR_GREATER
using Jint.Constraints;
using Jint.Native;
using Jint.Native.Promise;
using Jint.Runtime;

namespace Jint.WebApi.Streams;

/// <summary>
/// The state a <c>ReadableStream</c> is in: the specification's <c>[[state]]</c> slot, whose values are the
/// strings "<c>readable</c>", "<c>closed</c>" and "<c>errored</c>".
/// <para>
/// https://streams.spec.whatwg.org/#rs-internal-slots
/// </para>
/// </summary>
internal enum ReadableStreamState
{
    Readable,
    Closed,
    Errored,
}

/// <summary>
/// A <c>ReadableStream</c> instance.
/// <para>
/// https://streams.spec.whatwg.org/#rs-class
/// </para>
/// </summary>
/// <remarks>
/// <para>
/// Every WebIDL attribute of the interface lives in CLR state here rather than as an own property, and
/// <see cref="ReadableStreamPrototype"/> reads it through a brand check — so
/// <c>Object.getOwnPropertyNames(new ReadableStream())</c> is empty, exactly as in a browser.
/// </para>
/// <para>
/// The <c>[[controller]]</c> slot is a <see cref="JsReadableStreamDefaultController"/> or, for a stream
/// constructed with <c>type: "bytes"</c>, a <see cref="JsReadableByteStreamController"/>.
/// </para>
/// </remarks>
internal sealed class JsReadableStream : JsStream
{
    /// <summary>
    /// https://streams.spec.whatwg.org/#initialize-readable-stream — the whole of it: the state starts
    /// "<c>readable</c>", the reader and stored error start undefined, and the stream starts undisturbed.
    /// </summary>
    internal JsReadableStream(Engine engine, Realm realm) : base(engine, realm)
    {
        Maker = engine._memoryLimitConstraint?.CaptureProducer();
    }

    /// <summary>
    /// The operation that made the stream, which what feeds it goes on under as a rule. See
    /// <see cref="MemoryLimitConstraint.JoinForRead"/>.
    /// </summary>
    internal MemoryLimitConstraint.OperationState? Maker { get; }

    /// <summary>https://streams.spec.whatwg.org/#readablestream-state</summary>
    internal ReadableStreamState State
    {
        get;
        set
        {
            field = value;

            if (value != ReadableStreamState.Readable && LeftReadable is { } left)
            {
                LeftReadable = null;
                left();
            }
        }
    } = ReadableStreamState.Readable;

    /// <summary>
    /// Run once, when the stream is closed or errored, for whoever feeds it from outside and then has something to
    /// let go of: a fetched body stops observing its request's signal. It runs no script.
    /// </summary>
    internal Action? LeftReadable { get; set; }

    /// <summary>https://streams.spec.whatwg.org/#readablestream-storederror</summary>
    internal JsValue StoredError { get; set; } = Undefined;

    /// <summary>
    /// https://streams.spec.whatwg.org/#readablestream-disturbed — set once the stream has been read from
    /// or canceled. Nothing inside this specification reads it; it exists for the specifications built on
    /// top, and is maintained so that they can be.
    /// </summary>
    internal bool Disturbed { get; set; }

    /// <summary>
    /// <c>[[Detached]]</c>, the slot every transferable object carries —
    /// https://html.spec.whatwg.org/multipage/structured-data.html#transferable-objects. Set once the stream
    /// has been transferred, which is what makes a second transfer a <c>DataCloneError</c>.
    /// </summary>
    /// <remarks>
    /// Nothing else consults it, and it is deliberately not what makes a transferred stream unusable: the pipe
    /// the transfer started holds a reader, so the original is <i>locked</i> for as long as it has anything
    /// left to give. The slot is what still refuses the transfer once that pipe has finished and released it.
    /// </remarks>
    internal bool Detached { get; set; }

    /// <summary>
    /// https://streams.spec.whatwg.org/#readablestream-reader — the reader the stream is locked to, or
    /// <see langword="null"/> when it is not locked.
    /// </summary>
    internal JsReadableStreamReader? Reader
    {
        get;
        set
        {
            field = value;
            UpdateEntry();
        }
    }

    /// <summary>
    /// https://streams.spec.whatwg.org/#readablestream-controller. Assigned by
    /// <see cref="ReadableStreamOperations.SetUpDefaultController"/> or
    /// <see cref="ReadableByteStreamControllerOperations.SetUp"/> before the stream can be reached by
    /// anything, which is what makes the non-nullable declaration honest.
    /// </summary>
    internal JsReadableStreamController Controller { get; set; } = null!;

    /// <summary>
    /// The controller of a stream the engine built itself through
    /// <see cref="ReadableStreamOperations.CreateReadableStream"/> — a tee branch, a transform stream's
    /// readable side, <c>ReadableStream.from</c>. Those are default controllers by construction, which is
    /// what makes the cast safe; a stream reached from script goes through the polymorphic members on
    /// <see cref="JsReadableStreamController"/> instead.
    /// </summary>
    internal JsReadableStreamDefaultController DefaultController => (JsReadableStreamDefaultController) Controller;

    /// <summary>
    /// The controller of a stream the engine built itself through
    /// <see cref="ReadableStreamOperations.CreateReadableByteStream"/> — a byte tee's branch, a body's
    /// stream, a blob's stream. Those are byte controllers by construction, which is what makes the cast
    /// safe; the same rule as <see cref="DefaultController"/>, on the other side of the pair.
    /// </summary>
    internal JsReadableByteStreamController ByteController => (JsReadableByteStreamController) Controller;

    /// <inheritdoc />
    protected override IStreamLockHolder? LockHolder => Reader?.Holder;

    /// <inheritdoc />
    /// <remarks>
    /// After <c>close()</c> the source has nothing more to give, so what it still does is of no interest. Its <c>cancel()</c>
    /// is, to whoever has the promise of the stream's.
    /// </remarks>
    internal override bool HasPendingWork
        => base.HasPendingWork && (InFlightCancel is not null || (State == ReadableStreamState.Readable && !Controller.CloseRequested));

    /// <summary>
    /// What <see cref="ReadableStreamOperations.Cancel"/> has answered, while the <c>cancel()</c> of the source is running.
    /// </summary>
    internal PromiseCapability? InFlightCancel { get; set; }

    /// <inheritdoc />
    /// <remarks>The pull of a read does not say it: a channel ends that one at once.</remarks>
    private protected override bool HasPendingRequest => Reader is JsReadableStreamDefaultReader { ReadRequests.Count: > 0 };

    /// <summary>The tee this stream is a branch of, or <see langword="null"/>.</summary>
    internal StreamTee? Tee { get; set; }

    /// <inheritdoc />
    /// <remarks>
    /// A loop, because the original of a tee can be a branch of another one, as deep as script likes. The cycle has ended, so
    /// no job could go on where the stack runs low.
    /// </remarks>
    internal override void AbandonSide(JsValue error)
    {
        for (var stream = this; stream is not null; stream = stream.AbandonAlone(error))
        {
        }
    }

    /// <summary>Abandons this stream, and returns the original of its tee if that one has to follow.</summary>
    private JsReadableStream? AbandonAlone(JsValue error)
    {
        if (State == ReadableStreamState.Readable)
        {
            Controller.Error(error);
            return Tee?.OnBranchAbandoned(this, error);
        }

        if (InFlightCancel is { } cancel)
        {
            InFlightCancel = null;
            cancel.Reject(error);
        }

        return null;
    }

    /// <inheritdoc />
    private protected override void AddWaitingOfSide(List<JsPromise> waiting)
    {
        Reader?.AddWaiting(waiting);
        InFlightCancel?.AddWaiting(waiting);
    }
}
#endif
