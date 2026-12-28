#if NET8_0_OR_GREATER
using Jint.Native;
using Jint.Native.Object;
using Jint.Native.Promise;
using Jint.Runtime;

namespace Jint.WebApi.Streams;

/// <summary>
/// A <c>TransformStream</c> instance.
/// <para>
/// https://streams.spec.whatwg.org/#ts-class
/// </para>
/// </summary>
/// <remarks>
/// A transform stream owns nothing but a pair of streams and a backpressure latch: the writable side's sink
/// runs the transformer, and the readable side's source does nothing but release that latch. Backpressure
/// from the readable side therefore reaches the producer writing into the writable side, which is the whole
/// point of the type.
/// </remarks>
internal sealed class JsTransformStream : ObjectInstance
{
    internal JsTransformStream(Engine engine, Realm realm) : base(engine, ObjectClass.Object)
    {
        Realm = realm;
    }

    /// <summary>The realm the stream was created in.</summary>
    internal Realm Realm { get; }

    /// <summary>https://streams.spec.whatwg.org/#transformstream-readable</summary>
    internal JsReadableStream Readable { get; set; } = null!;

    /// <summary>https://streams.spec.whatwg.org/#transformstream-writable</summary>
    internal JsWritableStream Writable { get; set; } = null!;

    /// <summary>https://streams.spec.whatwg.org/#transformstream-controller</summary>
    internal JsTransformStreamDefaultController Controller { get; set; } = null!;

    /// <summary>
    /// https://streams.spec.whatwg.org/#transformstream-backpressure. The specification starts it as
    /// undefined purely so that <c>TransformStreamSetBackpressure</c>'s "assert it is changing" holds on the
    /// first call; a nullable boolean says the same thing without needing the assertion.
    /// </summary>
    internal bool? Backpressure { get; set; }

    /// <summary>
    /// https://streams.spec.whatwg.org/#transformstream-backpressurechangepromise — resolved whenever
    /// <see cref="Backpressure"/> changes, and replaced by a fresh pending promise each time. A write that
    /// arrives while there is backpressure waits on it.
    /// </summary>
    internal PromiseCapability? BackpressureChangeCapability { get; set; }

    /// <summary>
    /// Whether a side waits for a promise, or the transformer's <c>flush()</c> or <c>cancel()</c> has not settled. The
    /// latter can be all that is pending: a cancel closes the readable side first and errors the writable one last.
    /// </summary>
    internal bool HasPendingWork
        => Readable.HasPendingWork
        || Writable.HasPendingWork
        || Controller.FinishCapability is { } finish && StreamPromises.PromiseOf(finish).State == PromiseState.Pending;

    /// <inheritdoc cref="JsReadableStream.Detached" />
    /// <remarks>
    /// A transform stream that arrived through a transfer has neither <see cref="Controller"/> nor
    /// <see cref="Backpressure"/> — its transfer-receiving steps leave all three slots undefined, because a
    /// transferred transform stream is a readable and a writable that were transferred separately and have no
    /// transformer between them any more.
    /// </remarks>
    internal bool Detached { get; set; }
}
#endif
