#if NET8_0_OR_GREATER
using Jint.Native;
using Jint.Runtime;

namespace Jint.WebApi.Streams;

/// <summary>
/// A <c>ReadableStreamDefaultController</c> instance.
/// <para>
/// https://streams.spec.whatwg.org/#rs-default-controller-class
/// </para>
/// </summary>
/// <remarks>
/// The three algorithm slots are nullable because <c>ReadableStreamDefaultControllerClearAlgorithms</c>
/// sets them to undefined — which the specification does the moment they can no longer be needed,
/// specifically so that a stream stops retaining the underlying source's closures once it is closed or
/// errored.
/// </remarks>
internal sealed class JsReadableStreamDefaultController : JsReadableStreamController
{
    internal JsReadableStreamDefaultController(Engine engine, Realm realm) : base(engine, realm)
    {
    }

    /// <summary>
    /// https://streams.spec.whatwg.org/#readablestreamdefaultcontroller-queue and
    /// <c>[[queueTotalSize]]</c>, which the standard keeps synchronized as one structure.
    /// </summary>
    internal StreamQueue Queue { get; } = new();

    /// <summary>https://streams.spec.whatwg.org/#readablestreamdefaultcontroller-started</summary>
    internal bool Started { get; set; }

    /// <summary>https://streams.spec.whatwg.org/#readablestreamdefaultcontroller-closerequested</summary>
    internal bool CloseRequested { get; set; }

    /// <summary>https://streams.spec.whatwg.org/#readablestreamdefaultcontroller-pullagain</summary>
    internal bool PullAgain { get; set; }

    /// <summary>https://streams.spec.whatwg.org/#readablestreamdefaultcontroller-pulling</summary>
    internal bool Pulling { get; set; }

    /// <summary>https://streams.spec.whatwg.org/#readablestreamdefaultcontroller-strategyhwm</summary>
    internal double StrategyHighWaterMark { get; set; }

    /// <summary>https://streams.spec.whatwg.org/#readablestreamdefaultcontroller-strategysizealgorithm</summary>
    internal Func<JsValue, double>? StrategySizeAlgorithm { get; set; }

    /// <summary>https://streams.spec.whatwg.org/#readablestreamdefaultcontroller-pullalgorithm</summary>
    internal Func<JsPromise>? PullAlgorithm { get; set; }

    /// <summary>https://streams.spec.whatwg.org/#readablestreamdefaultcontroller-cancelalgorithm</summary>
    internal Func<JsValue, JsPromise>? CancelAlgorithm { get; set; }

    /// <summary>
    /// https://streams.spec.whatwg.org/#rs-default-controller-private-pull
    /// </summary>
    internal override void PullSteps(ReadRequest readRequest)
        => ReadableStreamDefaultControllerOperations.PullSteps(this, readRequest);

    /// <summary>
    /// https://streams.spec.whatwg.org/#rs-default-controller-private-cancel
    /// </summary>
    internal override JsPromise CancelSteps(JsValue reason)
        => ReadableStreamDefaultControllerOperations.CancelSteps(this, reason);

    /// <summary>
    /// https://streams.spec.whatwg.org/#abstract-opdef-readablestreamdefaultcontroller-releasesteps — the
    /// default controller has nothing to do when a reader releases the lock. The byte controller's
    /// counterpart, which downgrades its head pull-into descriptor, is what this member exists for.
    /// </summary>
    internal override void ReleaseSteps()
    {
    }

    /// <inheritdoc />
    internal override bool HasPendingWork => !CloseRequested && (!Started || Pulling);

    /// <inheritdoc />
    internal override void Error(JsValue error) => ReadableStreamDefaultControllerOperations.Error(this, error);
}
#endif
