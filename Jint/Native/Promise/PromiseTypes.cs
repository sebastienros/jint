using Jint.Runtime;

namespace Jint.Native.Promise;

/// <summary>
/// The [[PromiseState]] of a promise. A byte, so that it fits beside the other small fields of <see cref="JsPromise"/>.
/// </summary>
internal enum PromiseState : byte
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
/// One registration on a promise, and the state of the job its settlement makes. It stands for both PromiseReaction
/// Records that https://tc39.es/ecma262/#sec-performpromisethen makes: they differ only in type and handler, and only one
/// of them can ever run, so they share one object, and the job says with its <see cref="ReactionType"/> which it is.
/// </summary>
/// <remarks>
/// Script makes one of these per <c>then</c> and per <c>await</c>, so each kind of registration has a class of its own
/// that holds no more than its job needs.
/// </remarks>
internal abstract class PromiseReaction(EventLoopRegistration registration)
{
    /// <summary>
    /// The cycle and the memory budget the job is stamped with. They are those of the registration: a promise can outlive
    /// its cycle and be settled by script of the next one, and stamped with that one's number the job would pass the fence.
    /// </summary>
    internal readonly EventLoopRegistration Registration = registration;

    /// <summary>
    /// The job of https://tc39.es/ecma262/#sec-newpromisereactionjob, for the record of the given <paramref name="type"/>.
    /// </summary>
    internal abstract void Run(Engine engine, ReactionType type, JsValue value);
}

/// <summary>
/// A <c>then</c> on a pending promise, which can still go either way.
/// </summary>
internal sealed class PendingThenReaction(
    PromiseCapability? capability,
    JsValue onFulfilled,
    JsValue onRejected,
    EventLoopRegistration registration) : PromiseReaction(registration)
{
    private readonly PromiseCapability? _capability = capability;
    private readonly JsValue _onFulfilled = onFulfilled;
    private readonly JsValue _onRejected = onRejected;

    internal override void Run(Engine engine, ReactionType type, JsValue value)
        => PromiseOperations.RunReactionJob(engine, _capability, type == ReactionType.Fulfill ? _onFulfilled : _onRejected, type, value);
}

/// <summary>
/// A <c>then</c> on a promise that is settled already, with the one handler that its state selects.
/// </summary>
internal sealed class SettledThenReaction(
    PromiseCapability? capability,
    JsValue handler,
    EventLoopRegistration registration) : PromiseReaction(registration)
{
    private readonly PromiseCapability? _capability = capability;
    private readonly JsValue _handler = handler;

    internal override void Run(Engine engine, ReactionType type, JsValue value)
        => PromiseOperations.RunReactionJob(engine, _capability, _handler, type, value);
}

/// <summary>
/// A registration of the engine itself, whose two handlers are both <paramref name="continuation"/>. It has no result
/// capability.
/// </summary>
internal sealed class ContinuationReaction(
    IPromiseContinuation continuation,
    EventLoopRegistration registration) : PromiseReaction(registration)
{
    private readonly IPromiseContinuation _continuation = continuation;

    internal override void Run(Engine engine, ReactionType type, JsValue value)
    {
        // Invoked directly, no JS function object involved. As for a handler without a capability, a throw completion
        // that escapes has no reject target and is dropped.
        try
        {
            _continuation.Invoke(engine, value, type);
        }
        catch (Exception e) when (ThrowCompletion.Is(e))
        {
        }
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
