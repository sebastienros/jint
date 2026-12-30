using Jint.Native.Object;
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
internal abstract class PromiseReaction(int generation)
{
    /// <summary>
    /// The evaluation cycle the job is stamped with (<see cref="Engine.EventLoopGeneration"/>). It is that of the
    /// registration: a promise can outlive its cycle and be settled by script of the next one, and stamped with that one's
    /// number the job would pass the fence.
    /// </summary>
    internal readonly int Generation = generation;

    /// <summary>
    /// The job of https://tc39.es/ecma262/#sec-newpromisereactionjob, for the record of the given <paramref name="type"/>.
    /// </summary>
    internal abstract void Run(Engine engine, ReactionType type, JsValue value);

    /// <summary>
    /// Adds the promises to <paramref name="waiting"/> that wait for this reaction to a promise that is pending.
    /// </summary>
    internal abstract void AddWaiting(List<JsPromise> waiting);
}

/// <summary>
/// A <c>then</c> on a pending promise, which can still go either way.
/// </summary>
internal sealed class PendingThenReaction(
    PromiseCapability? capability,
    JsValue onFulfilled,
    JsValue onRejected,
    int generation) : PromiseReaction(generation)
{
    private readonly PromiseCapability? _capability = capability;
    private readonly JsValue _onFulfilled = onFulfilled;
    private readonly JsValue _onRejected = onRejected;

    internal override void Run(Engine engine, ReactionType type, JsValue value)
        => PromiseOperations.RunReactionJob(engine, _capability, type == ReactionType.Fulfill ? _onFulfilled : _onRejected, type, value);

    internal override void AddWaiting(List<JsPromise> waiting)
    {
        _capability?.AddWaiting(waiting);

        // Either can be the only one that tells: Promise.any passes its resolve function and a function of its own.
        PromiseCapability.Of(_onFulfilled)?.AddWaiting(waiting);
        PromiseCapability.Of(_onRejected)?.AddWaiting(waiting);
    }
}

/// <summary>
/// A <c>then</c> on a promise that is settled already, with the one handler that its state selects.
/// </summary>
internal sealed class SettledThenReaction(
    PromiseCapability? capability,
    JsValue handler,
    int generation) : PromiseReaction(generation)
{
    private readonly PromiseCapability? _capability = capability;
    private readonly JsValue _handler = handler;

    internal override void Run(Engine engine, ReactionType type, JsValue value)
        => PromiseOperations.RunReactionJob(engine, _capability, _handler, type, value);

    internal override void AddWaiting(List<JsPromise> waiting)
    {
        // No promise has this one in its list: it goes straight to the queue.
    }
}

/// <summary>
/// A registration of the engine itself, whose two handlers are both <paramref name="continuation"/>. It has no result
/// capability.
/// </summary>
internal sealed class ContinuationReaction(
    IPromiseContinuation continuation,
    int generation) : PromiseReaction(generation)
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

    internal override void AddWaiting(List<JsPromise> waiting) => _continuation.AddWaiting(waiting);
}

/// <summary>
/// The job of https://tc39.es/ecma262/#sec-newpromiseresolvethenablejob. An object and no closure, so that an
/// <see cref="Interruption"/> finds the promises in the queue that wait for another one.
/// </summary>
internal class PromiseResolveThenableJob(Engine engine, JsPromise promise, ObjectInstance thenable, ICallable thenMethod)
{
    /// <summary>promiseToResolve, which <see cref="Thenable"/> settles.</summary>
    internal readonly JsPromise Promise = promise;

    internal readonly ObjectInstance Thenable = thenable;

    protected readonly Engine _engine = engine;
    private readonly ICallable _thenMethod = thenMethod;

    // 1. Let job be a new Job Abstract Closure with no parameters that captures promiseToResolve, thenable, and then and
    //    performs the following steps when called:
    //  a. Let resolvingFunctions be CreateResolvingFunctions(promiseToResolve).
    //  b. Let thenCallResult be HostCallJobCallback(then, thenable, « resolvingFunctions.[[Resolve]], resolvingFunctions.[[Reject]] »).
    //  c. If thenCallResult is an abrupt completion, then
    //      i. Let status be Call(resolvingFunctions.[[Reject]], undefined, « thenCallResult.[[Value]] »).
    //      ii. Return Completion(status).
    //  d. Return Completion(thenCallResult).
    internal void Run()
    {
        using var realm = PromiseOperations.EnterJobRealm(_engine, _thenMethod);
        var resolvingFunctions = new PromiseCapability(_engine, Promise);
        Exception? interruption = null;
        Exception? thrown = null;
        try
        {
            CallThen(resolvingFunctions.ResolveObj, resolvingFunctions.RejectObj);
            interruption = null;
        }
        catch (Exception e) when (ThrowCompletion.Is(e, out interruption, ref thrown))
        {
            interruption = null;
            resolvingFunctions.Reject(ThrowCompletion.ValueOf(thrown, ThrowCompletion.RealmOf(_engine, _thenMethod)));
        }
        finally
        {
            if (interruption is not null)
            {
                resolvingFunctions.RejectInterrupted(interruption, _engine.Realm, Interruption.OfJob);
            }
        }
    }

    /// <summary>https://tc39.es/ecma262/#sec-hostcalljobcallback</summary>
    protected virtual void CallThen(JsValue resolve, JsValue reject) => _thenMethod.Call(Thenable, resolve, reject);
}

/// <summary>
/// The job of a <c>then</c> whose HostMakeJobCallback captured host state. Only the call sits inside the hooks, as in the
/// spec.
/// </summary>
internal sealed class HostDefinedThenableJob(
    Engine engine,
    JsPromise promise,
    ObjectInstance thenable,
    ICallable thenMethod,
    JobCallbackHooks hooks,
    object hostDefined) : PromiseResolveThenableJob(engine, promise, thenable, thenMethod)
{
    private readonly JobCallbackHooks _hooks = hooks;
    private readonly object _hostDefined = hostDefined;

    protected override void CallThen(JsValue resolve, JsValue reject)
    {
        var token = _hooks.Enter(_engine, _hostDefined);
        try
        {
            base.CallThen(resolve, reject);
        }
        finally
        {
            _hooks.Exit(_engine, token);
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
internal interface IPromiseContinuation : IPromiseWaiter
{
    void Invoke(Engine engine, JsValue value, ReactionType type);
}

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
