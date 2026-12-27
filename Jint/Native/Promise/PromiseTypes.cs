using Jint.Constraints;
using Jint.Runtime;

namespace Jint.Native.Promise;

internal enum PromiseState
{
    Pending,
    Fulfilled,
    Rejected
}

/// <summary>
/// The [[Type]] of a PromiseReaction Record: which side of a registration a job runs. A byte, so that it fits beside
/// the other small fields of <see cref="EventLoopJob"/>.
/// </summary>
internal enum ReactionType : byte
{
    Fulfill,
    Reject
}

/// <summary>
/// One registration on a promise: the fulfill and the reject PromiseReaction Record that
/// https://tc39.es/ecma262/#sec-performpromisethen makes as a pair, and the state of the job its settlement makes. They
/// differ only in type and handler, and only one of them can ever run, so they share one record, and the job says with
/// its <see cref="ReactionType"/> which it is.
/// </summary>
/// <remarks>
/// <c>Generation</c> is the evaluation cycle of the registration (<see cref="Engine.EventLoopGeneration"/>), and the
/// job is stamped with it. A promise can outlive its cycle and be settled by script of the next one, and stamped with
/// that one's number the job would pass the fence.
/// </remarks>
internal sealed record PromiseReaction(
    int Generation,
    PromiseCapability? Capability,
    JsValue? OnFulfilled,
    JsValue? OnRejected,
    IPromiseContinuation? Continuation,
    MemoryLimitConstraint.OperationState? MemoryState)
{
    /// <summary>
    /// A registration whose two handlers are both <paramref name="continuation"/>.
    /// </summary>
    internal PromiseReaction(IPromiseContinuation continuation, EventLoopRegistration registration)
        : this(registration.Generation, Capability: null, OnFulfilled: null, OnRejected: null, continuation, registration.MemoryState)
    {
    }
}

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

/// <summary>
/// The handle <see cref="Engine.TaskOperations.RegisterPromise"/> returns: a JavaScript promise plus the
/// two functions that settle it. Only the engine can hand one out — settling requires the resolving functions
/// the engine built for that particular promise, so a host-constructed instance could never mean anything.
/// </summary>
/// <remarks>
/// <see cref="Resolve"/> and <see cref="Reject"/> take a <b>CLR</b> value, and the conversion to a
/// <see cref="JsValue"/> runs on the engine's thread as part of the settlement job rather than on the thread
/// that called them. That is what the parameter type is for: a host settling from a
/// <see cref="System.Threading.Tasks.Task"/> continuation holds a CLR value and has no safe place to convert
/// it, because a <see cref="JsValue"/> belongs to the engine that built it and that engine may be busy.
/// Passing a <see cref="JsValue"/> is still correct and costs nothing extra — conversion returns it
/// unchanged — and <see langword="null"/> settles with <see cref="JsValue.Null"/>.
/// </remarks>
// Written out longhand rather than declared positionally purely so the constructor can be internal: a
// positional record takes no accessibility modifier on its primary constructor. The property, deconstruction
// and `with` surface below is exactly what a positional record would have generated, so "simplifying" this
// back to one silently re-exposes the public constructor.
public sealed record ManualPromise
{
    internal ManualPromise(JsValue promise, Action<object?> resolve, Action<object?> reject)
    {
        Promise = promise;
        Resolve = resolve;
        Reject = reject;
    }

    /// <summary>
    /// The promise handed to script.
    /// </summary>
    public JsValue Promise { get; init; }

    /// <summary>
    /// Fulfills <see cref="Promise"/> with the value passed to it, converted on the engine's thread.
    /// May be called from any thread.
    /// </summary>
    public Action<object?> Resolve { get; init; }

    /// <summary>
    /// Rejects <see cref="Promise"/> with the value passed to it, converted on the engine's thread.
    /// May be called from any thread.
    /// </summary>
    /// <remarks>
    /// An <see cref="Exception"/> becomes a JavaScript <c>Error</c>, as one thrown by a host method does. Its message is
    /// general unless <see cref="Options.InteropOptions.ExposeDetailedExceptionMessages"/> is on, and
    /// <see cref="JintException.TryGetClrException"/> returns the exception to the host. To choose what script reads, pass
    /// a string, or an error that <see cref="Jint.Native.Error.ErrorConstructor.Construct(string)"/> made on the engine's
    /// thread.
    /// </remarks>
    public Action<object?> Reject { get; init; }

    /// <summary>
    /// Deconstructs the handle into its three parts, as <c>var (promise, resolve, reject) = …</c>.
    /// </summary>
    public void Deconstruct(out JsValue Promise, out Action<object?> Resolve, out Action<object?> Reject)
    {
        Promise = this.Promise;
        Resolve = this.Resolve;
        Reject = this.Reject;
    }
}

/// <summary>
/// https://tc39.es/ecma262/#sec-host-promise-rejection-tracker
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

/// <summary>
/// Which of HTML's two rejection lists a promise is in, which is what defers a report to the microtask
/// checkpoint that follows the job the rejection happened in rather than raising it where it happened.
/// </summary>
/// <remarks>
/// https://html.spec.whatwg.org/multipage/webappapis.html#unhandled-promise-rejections
/// </remarks>
internal enum PromiseRejectionNotification : byte
{
    /// <summary>
    /// In neither list: nothing is owed about this promise. Every promise starts here, and one that has been
    /// announced and then handled ends here.
    /// </summary>
    None = 0,

    /// <summary>
    /// In the event loop's <i>about-to-be-notified rejected promises</i> list: rejected with nothing
    /// attached, and reported as unhandled at the next checkpoint <b>unless</b> a handler is attached before
    /// then — which is exactly why <c>Promise.reject(e).catch(f)</c> reports nothing at all.
    /// </summary>
    AboutToBeNotified,

    /// <summary>
    /// In the <i>outstanding rejected promises</i> weak set: already reported as unhandled, so a handler
    /// attached later is worth a second report. A rejection whose report was cancelled with
    /// <c>preventDefault()</c> does not reach this state — HTML's step 3 calls such a rejection handled.
    /// </summary>
    Outstanding,

    /// <summary>
    /// Left the weak set with a <c>rejectionhandled</c> notification owed, which the next checkpoint pays.
    /// </summary>
    HandledNotificationPending,
}
