namespace Jint.Native.Promise;

internal enum PromiseState
{
    Pending,
    Fulfilled,
    Rejected
}

internal enum ReactionType
{
    Fulfill,
    Reject
}

/// <summary>
/// What <c>then</c> or <c>await</c> leaves on a promise, and the state of the job its settlement makes.
/// https://tc39.es/ecma262/#sec-performpromisethen
/// </summary>
/// <remarks>
/// <c>Generation</c> is the evaluation cycle of the registration (<see cref="Engine.EventLoopGeneration"/>), and the
/// job is stamped with it. A promise can outlive its cycle and be settled by script of the next one, and stamped with
/// that one's number the job would pass the fence.
/// </remarks>
internal sealed record PromiseReaction(
    ReactionType Type,
    int Generation,
    PromiseCapability? Capability,
    JsValue? Handler,
    IPromiseContinuation? Continuation = null
);

/// <summary>
/// An engine-internal reaction target invoked directly by the promise reaction job in place of
/// a JS-callable handler. Used where the spec's handler closure can never be observed from user
/// code (await continuations and similar engine bookkeeping), so no JS function object, delegate
/// or name/length descriptors need to be materialized per reaction. Reactions carrying a
/// continuation never have a result capability.
/// </summary>
internal interface IPromiseContinuation
{
    void Invoke(Engine engine, JsValue value, ReactionType type);
}

internal sealed record ResolvingFunctions(
    Function.Function Resolve,
    Function.Function Reject
);

public sealed record ManualPromise(
    JsValue Promise,
    Action<JsValue> Resolve,
    Action<JsValue> Reject
);

/// <summary>
/// Internal version of ManualPromise that accepts CLR objects for thread-safe Task interop.
/// </summary>
internal sealed record ManualPromiseWithClrValue(
    JsValue Promise,
    Action<object?> Resolve,
    Action<object?> Reject
);

/// <summary>
/// https://tc39.es/ecma262/#sec-hostpromiserejectiontracker
/// Operation type for the HostPromiseRejectionTracker abstract operation.
/// </summary>
public enum PromiseRejectionOperation
{
    /// <summary>
    /// The promise was rejected without a handler.
    /// </summary>
    Reject,

    /// <summary>
    /// A handler was added to a previously unhandled rejected promise.
    /// </summary>
    Handle
}
