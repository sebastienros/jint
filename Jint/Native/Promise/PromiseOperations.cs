using System.Runtime.CompilerServices;
using Jint.Native.Object;
using Jint.Runtime;

namespace Jint.Native.Promise;

internal static class PromiseOperations
{
    // https://tc39.es/ecma262/#sec-newpromisereactionjob
    //
    // 1. Let job be a new Job Abstract Closure with no parameters that captures reaction and argument and performs the following steps when called:
    //      a. Assert: reaction is a PromiseReaction Record.
    //      b. Let promiseCapability be reaction.[[Capability]].
    //      c. Let type be reaction.[[Type]].
    //      d. Let handler be reaction.[[Handler]].
    //      e. If handler is empty, then
    //          i. If type is Fulfill, let handlerResult be NormalCompletion(argument).
    //          ii. Else,
    //              1. Assert: type is Reject.
    //              2. Let handlerResult be ThrowCompletion(argument).
    //      f. Else, let handlerResult be HostCallJobCallback(handler, undefined, « argument »).
    //      g. If promiseCapability is undefined, then
    //          i. Assert: handlerResult is not an abrupt completion.
    //          ii. Return NormalCompletion(empty).
    //      h. Assert: promiseCapability is a PromiseCapability Record.
    //          i. If handlerResult is an abrupt completion, then
    //          i. Let status be Call(promiseCapability.[[Reject]], undefined, « handlerResult.[[Value]] »).
    //      j. Else,
    //          i. Let status be Call(promiseCapability.[[Resolve]], undefined, « handlerResult.[[Value]] »).
    //      k. Return Completion(status).
    //
    // The job's state is carried by the queued (reaction, argument) pair itself instead of a
    // captured closure — see EventLoopJob.
    internal static void RunReactionJob(Engine engine, PromiseReaction reaction, JsValue value)
    {
        if (reaction.Continuation is { } continuation)
        {
            // Engine-internal handler (e.g. an await continuation): invoked directly, no JS
            // function object involved. These reactions never carry a capability, so mirror
            // the JS-handler path below: a throw completion that escapes has no reject
            // target and is dropped.
            try
            {
                continuation.Invoke(engine, value, reaction.Type);
            }
            catch (Exception e) when (ThrowCompletion.Is(e))
            {
            }

            return;
        }

        RunReactionJob(engine, reaction.Capability, reaction.Handler, reaction.Type, value);
    }

    // hooks and hostDefined are those of a handler whose HostMakeJobCallback captured something. Only the handler runs
    // inside them, as in the spec, so a thenable that the derived promise adopts captures the state outside of them.
    internal static void RunReactionJob(
        Engine engine,
        PromiseCapability? promiseCapability,
        JsValue? handler,
        ReactionType type,
        JsValue value,
        JobCallbackHooks? hooks = null,
        object? hostDefined = null)
    {
        var callable = handler as ICallable;
        using var realm = callable is null ? default : EnterJobRealm(engine, callable);
        Exception? interruption = null;
        try
        {
            if (callable is not null)
            {
                try
                {
                    var result = hooks is null
                        ? callable.Call(JsValue.Undefined, value)
                        : CallJobCallback(engine, hooks, hostDefined!, callable, value);

                    // If promiseCapability is undefined, just return (spec step g)
                    promiseCapability?.Resolve(result);
                }
                catch (Exception e) when (ThrowCompletion.Is(e))
                {
                    // If promiseCapability is undefined, this is an assertion failure per spec
                    // but we need to handle it gracefully
                    promiseCapability?.Reject(ThrowCompletion.ValueOf(e, ThrowCompletion.RealmOf(engine, callable)));
                }
            }
            else if (type == ReactionType.Fulfill)
            {
                promiseCapability?.Resolve(value);
            }
            else
            {
                promiseCapability?.Reject(value);
            }

            interruption = null;
        }
        catch (Exception e) when (promiseCapability is not null && Interruption.Note(e, out interruption))
        {
            throw;
        }
        finally
        {
            if (interruption is not null)
            {
                promiseCapability!.RejectInterrupted(interruption, engine.Realm, Interruption.OfJob);
            }
        }
    }

    // https://tc39.es/ecma262/#sec-hostcalljobcallback
    private static JsValue CallJobCallback(Engine engine, JobCallbackHooks hooks, object hostDefined, ICallable callback, JsValue value)
    {
        var token = hooks.Enter(engine, hostDefined);
        try
        {
            return callback.Call(JsValue.Undefined, value);
        }
        finally
        {
            hooks.Exit(engine, token);
        }
    }

    // https://tc39.es/ecma262/#sec-newpromiseresolvethenablejob
    //
    // The caller's step — https://tc39.es/ecma262/#sec-promise-resolve-functions step 14, "Let thenJobCallback be
    // HostMakeJobCallback(thenAction)" — happens here too, so that thenMethod is the job callback's [[Callback]]
    // and the captured state, when there is any, is its [[HostDefined]].
    internal static Action NewPromiseResolveThenableJob(Engine engine, JsPromise promise, ObjectInstance thenable, ICallable thenMethod)
    {
        var job = engine._jobCallbacks is { } hooks && hooks.Capture(engine) is { } hostDefined
            ? new HostDefinedThenableJob(engine, promise, thenable, thenMethod, hooks, hostDefined)
            : new PromiseResolveThenableJob(engine, promise, thenable, thenMethod);

        return job.Run;
    }

    /// <summary>
    /// Makes the realm of <paramref name="callback"/> the running one for its job, as
    /// https://tc39.es/ecma262/#sec-hostenqueuepromisejob does with the realm that
    /// https://tc39.es/ecma262/#sec-newpromisereactionjob and https://tc39.es/ecma262/#sec-newpromiseresolvethenablejob
    /// return with the job. A job starts with no script on the stack, so a built-in callback, which enters no realm of its
    /// own when called, would otherwise create its errors and its results in the engine's. An engine with a single realm
    /// has nothing to enter.
    /// </summary>
    internal static RealmScope EnterJobRealm(Engine engine, ICallable callback)
        => new(engine, ThrowCompletion.RealmOf(engine, callback));

    // https://tc39.es/ecma262/#sec-triggerpromisereactions
    //
    // 1. For each element reaction of reactions, do
    // a. Let job be NewPromiseReactionJob(reaction, argument).
    // b. Perform HostEnqueuePromiseJob(job.[[Job]], job.[[Realm]]).
    // 2. Return undefined.
    internal static JsValue TriggerPromiseReactions(Engine engine, List<PromiseReaction>? reactions, JsValue result)
    {
        if (reactions is not null)
        {
            foreach (var reaction in reactions)
            {
                engine.AddToEventLoop(reaction, result);
            }
        }

        return JsValue.Undefined;
    }

    // https://tc39.es/ecma262/#sec-performpromisethen
    internal static JsValue PerformPromiseThen(
        Engine engine,
        JsPromise promise,
        JsValue onFulfilled,
        JsValue onRejected,
        PromiseCapability? resultCapability)
    {
        // 3-6. Let onFulfilledJobCallback / onRejectedJobCallback be HostMakeJobCallback(onFulfilled / onRejected)
        // for whichever of the two is callable. With no hooks installed — or nothing captured — the job callback
        // is the handler itself and the reactions below carry it unchanged; otherwise both reactions carry one
        // HostDefinedReactionHandlers, which runs NewPromiseReactionJob's HostCallJobCallback around the handler.
        if (engine._jobCallbacks is not null)
        {
            var hosted = MakeJobCallbacks(engine, onFulfilled, onRejected, resultCapability);
            if (hosted is not null)
            {
                PerformPromiseThenWithJobCallback(engine, promise, hosted);
                return resultCapability is null ? JsValue.Undefined : resultCapability.PromiseInstance;
            }
        }

        var wasAlreadyHandled = promise.PromiseIsHandled;
        var generation = engine.EventLoopGeneration;

        switch (promise.State)
        {
            case PromiseState.Pending:
                (promise.PromiseFulfillReactions ??= new List<PromiseReaction>()).Add(new PromiseReaction(ReactionType.Fulfill, generation, resultCapability, onFulfilled));
                (promise.PromiseRejectReactions ??= new List<PromiseReaction>()).Add(new PromiseReaction(ReactionType.Reject, generation, resultCapability, onRejected));
                break;

            case PromiseState.Fulfilled:
                engine.AddToEventLoop(new PromiseReaction(ReactionType.Fulfill, generation, resultCapability, onFulfilled), promise.Value);

                break;
            case PromiseState.Rejected:
                engine.AddToEventLoop(new PromiseReaction(ReactionType.Reject, generation, resultCapability, onRejected), promise.Value);

                break;
            default:
                Throw.ArgumentOutOfRangeException();
                break;
        }

        // https://tc39.es/ecma262/#sec-performpromisethen
        // 12. Set promise.[[PromiseIsHandled]] to true.
        promise.PromiseIsHandled = true;

        // If this promise was previously rejected without a handler, notify the host
        // that it's now been handled (HostPromiseRejectionTracker "handle" operation).
        if (promise.State == PromiseState.Rejected && !wasAlreadyHandled)
        {
            engine._host.HostPromiseRejectionTracker(promise, PromiseRejectionOperation.Handle);
        }

        //13. If resultCapability is undefined, then
        //      a. Return undefined
        //14. Else
        //      a. Return resultCapability.[[Promise]]
        if (resultCapability is null)
        {
            return JsValue.Undefined;
        }

        return resultCapability.PromiseInstance;
    }

    /// <summary>
    /// PerformPromiseThen for engine-internal continuations (the Await abstract operation's
    /// steps 3-10): both reactions carry <paramref name="continuation"/> in place of the spec's
    /// onFulfilled/onRejected closures — those closures are unobservable from user code, so no
    /// JS function objects are materialized — and there is no result capability.
    /// https://tc39.es/ecma262/#await
    /// </summary>
    internal static void PerformPromiseThen(Engine engine, JsPromise promise, IPromiseContinuation continuation)
    {
        // Steps 3-6's HostMakeJobCallback, for the spec's unobservable Await closures and their kin.
        PerformPromiseThenWithJobCallback(engine, promise, MakeJobCallback(engine, continuation));
    }

    /// <summary>
    /// The rest of <see cref="PerformPromiseThen(Engine, JsPromise, IPromiseContinuation)"/> once HostMakeJobCallback
    /// has run: <paramref name="continuation"/> is the job callback both reactions carry, unchanged.
    /// </summary>
    private static void PerformPromiseThenWithJobCallback(Engine engine, JsPromise promise, IPromiseContinuation continuation)
    {
        var wasAlreadyHandled = promise.PromiseIsHandled;
        var generation = engine.EventLoopGeneration;

        switch (promise.State)
        {
            case PromiseState.Pending:
                (promise.PromiseFulfillReactions ??= new List<PromiseReaction>()).Add(new PromiseReaction(ReactionType.Fulfill, generation, Capability: null, Handler: null, continuation));
                (promise.PromiseRejectReactions ??= new List<PromiseReaction>()).Add(new PromiseReaction(ReactionType.Reject, generation, Capability: null, Handler: null, continuation));
                break;

            case PromiseState.Fulfilled:
                engine.AddToEventLoop(new PromiseReaction(ReactionType.Fulfill, generation, Capability: null, Handler: null, continuation), promise.Value);
                break;

            case PromiseState.Rejected:
                engine.AddToEventLoop(new PromiseReaction(ReactionType.Reject, generation, Capability: null, Handler: null, continuation), promise.Value);
                break;

            default:
                Throw.ArgumentOutOfRangeException();
                break;
        }

        // 12. Set promise.[[PromiseIsHandled]] to true.
        promise.PromiseIsHandled = true;

        if (promise.State == PromiseState.Rejected && !wasAlreadyHandled)
        {
            engine._host.HostPromiseRejectionTracker(promise, PromiseRejectionOperation.Handle);
        }
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-hostmakejobcallback for an engine-internal reaction continuation: the
    /// continuation itself on an engine with no <see cref="Options.HostOptions.JobCallbacks"/> or when they
    /// capture nothing, otherwise a <see cref="HostDefinedContinuation"/> carrying what they captured. Every
    /// reaction that does not come from <see cref="PerformPromiseThen(Engine, JsPromise, IPromiseContinuation)"/> —
    /// the await fast path that enqueues its single reaction directly — must come through here, or an installed
    /// hook silently stops seeing it.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static IPromiseContinuation MakeJobCallback(Engine engine, IPromiseContinuation continuation)
    {
        var hooks = engine._jobCallbacks;
        if (hooks is null)
        {
            return continuation;
        }

        return MakeHostDefinedJobCallback(engine, hooks, continuation);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static IPromiseContinuation MakeHostDefinedJobCallback(Engine engine, JobCallbackHooks hooks, IPromiseContinuation continuation)
    {
        return hooks.Capture(engine) is { } hostDefined
            ? new HostDefinedContinuation(hooks, hostDefined, continuation)
            : continuation;
    }

    /// <summary>
    /// HostMakeJobCallback for a <c>then</c>'s two handlers, once for the pair: <see langword="null"/> when
    /// neither is callable — the spec makes no job callback for an empty handler — or when the hooks capture
    /// nothing, in which case the reactions carry the handlers directly.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static HostDefinedReactionHandlers? MakeJobCallbacks(
        Engine engine,
        JsValue onFulfilled,
        JsValue onRejected,
        PromiseCapability? resultCapability)
    {
        if (onFulfilled is not ICallable && onRejected is not ICallable)
        {
            return null;
        }

        var hooks = engine._jobCallbacks!;
        return hooks.Capture(engine) is { } hostDefined
            ? new HostDefinedReactionHandlers(hooks, hostDefined, onFulfilled, onRejected, resultCapability)
            : null;
    }

    /// <summary>
    /// "Upon fulfillment of <paramref name="promise"/>, do ..." / "upon rejection of <paramref name="promise"/>,
    /// do ...", the shape most specification algorithms attach to a promise in: engine-internal handlers, no
    /// result promise. <see cref="PerformPromiseThen(Engine, JsPromise, IPromiseContinuation)"/> with a
    /// <see cref="VoidPromiseContinuation"/>, which is what an algorithm should reach for instead of building
    /// a pair of JavaScript functions no script can ever see. An algorithm that settles one promise in the end names it as
    /// <paramref name="waiter"/>; without one, an <see cref="Interruption"/> does not know that it waits.
    /// </summary>
    /// <remarks>
    /// A JavaScript exception raised by a handler has nowhere to go — there is no result capability to
    /// reject — and is dropped by the reaction job, exactly as one from a JavaScript handler attached
    /// without a capability is.
    /// </remarks>
    internal static void UponPromise(
        Engine engine,
        JsPromise promise,
        Action<JsValue>? onFulfilled,
        Action<JsValue>? onRejected,
        IPromiseWaiter? waiter)
    {
        PerformPromiseThen(engine, promise, new VoidPromiseContinuation(onFulfilled, onRejected, waiter));
    }
}
