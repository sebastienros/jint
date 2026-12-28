using System.Runtime.CompilerServices;
using Jint.Native.Error;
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
    // The job's state is carried by the queued (reaction, type, argument) triple itself instead of a
    // captured closure — see EventLoopJob. The reaction takes its capability and the handler of the type out of
    // its fields; a ContinuationReaction, which has neither, runs without coming here.
    internal static void RunReactionJob(
        Engine engine,
        PromiseCapability? promiseCapability,
        JsValue handler,
        ReactionType type,
        JsValue value)
    {
        if (handler is ICallable callable)
        {
            using var realm = EnterJobRealm(engine, callable);
            try
            {
                var result = callable.Call(JsValue.Undefined, value);
                // If promiseCapability is undefined, just return (spec step g)
                promiseCapability?.Resolve(result);
            }
            catch (Exception e) when (ThrowCompletion.Is(e))
            {
                // If promiseCapability is undefined, this is an assertion failure per spec
                // but we need to handle it gracefully
                promiseCapability?.Reject(ThrowCompletion.ValueOf(e, ((ObjectInstance) callable).CreationRealm));
            }
            catch (Exception e) when (promiseCapability is not null)
            {
                promiseCapability.RejectInterrupted(InterruptedBy(e, ((ObjectInstance) callable).CreationRealm));
                throw;
            }
        }
        else
        {
            // If no handler, capability must be defined per spec
            switch (type)
            {
                case ReactionType.Fulfill:
                    promiseCapability?.Resolve(value);
                    break;

                case ReactionType.Reject:
                    promiseCapability?.Reject(value);
                    break;

                default:
                    throw new ArgumentOutOfRangeException(nameof(type), "Unknown reaction type");
            }
        }
    }

    /// <summary>
    /// The reason to reject the promise with that a job had to settle and that <paramref name="exception"/>, which is no
    /// throw completion, has ended. The caller lets the exception go on to the host.
    /// </summary>
    internal static JsValue InterruptedBy(Exception exception, Realm realm)
        => ErrorInstance.CreateInterruption(realm, "The promise job was interrupted.", exception);

    // https://tc39.es/ecma262/#sec-newpromiseresolvethenablejob
    // The abstract operation NewPromiseResolveThenableJob takes arguments promiseToResolve, thenable, and then. It performs the following steps when called:
    //
    // 1. Let job be a new Job Abstract Closure with no parameters that captures promiseToResolve,
    // thenable, and then and performs the following steps when called:

    //  a. Let resolvingFunctions be CreateResolvingFunctions(promiseToResolve).
    //  b. Let thenCallResult be HostCallJobCallback(then, thenable, « resolvingFunctions.[[Resolve]], resolvingFunctions.[[Reject]] »).
    //  c. If thenCallResult is an abrupt completion, then
    //      i. Let status be Call(resolvingFunctions.[[Reject]], undefined, « thenCallResult.[[Value]] »).
    //      ii. Return Completion(status).
    //  d. Return Completion(thenCallResult).
    // .....Realm stuff....
    // 6. Return the Record { [[Job]]: job, [[Realm]]: thenRealm }.
    //
    // The caller's step — https://tc39.es/ecma262/#sec-promise-resolve-functions step 14, "Let thenJobCallback be
    // HostMakeJobCallback(thenAction)" — happens here too, so that thenMethod is the job callback's [[Callback]]
    // and the captured state, when there is any, is its [[HostDefined]].
    internal static Action NewPromiseResolveThenableJob(Engine engine, JsPromise promise, ObjectInstance thenable, ICallable thenMethod)
    {
        if (engine._jobCallbacks is { } hooks && hooks.Capture(engine) is { } hostDefined)
        {
            return () =>
            {
                using var realm = EnterJobRealm(engine, thenMethod);
                var (resolve, reject) = promise.CreateResolvingFunctions();

                JsValue? error = null;

                // b. Let thenCallResult be HostCallJobCallback(then, thenable, « resolve, reject »).
                var token = hooks.Enter(engine, hostDefined);
                try
                {
                    thenMethod.Call(thenable, resolve as JsValue, reject);
                }
                catch (Exception e) when (ThrowCompletion.Is(e))
                {
                    error = ThrowCompletion.ValueOf(e, ((ObjectInstance) thenMethod).CreationRealm);
                }
                catch (Exception e)
                {
                    reject.Call(JsValue.Undefined, [InterruptedBy(e, promise.Realm)]);
                    throw;
                }
                finally
                {
                    hooks.Exit(engine, token);
                }

                // c. If thenCallResult is an abrupt completion, reject — outside the job callback, as in the spec.
                if (error is not null)
                {
                    reject.Call(JsValue.Undefined, [error]);
                }
            };
        }

        return () =>
        {
            using var realm = EnterJobRealm(engine, thenMethod);
            var (resolve, reject) = promise.CreateResolvingFunctions();

            try
            {
                thenMethod.Call(thenable, resolve as JsValue, reject);
            }
            catch (Exception e) when (ThrowCompletion.Is(e))
            {
                reject.Call(JsValue.Undefined, [ThrowCompletion.ValueOf(e, ((ObjectInstance) thenMethod).CreationRealm)]);
            }
            catch (Exception e)
            {
                reject.Call(JsValue.Undefined, [InterruptedBy(e, promise.Realm)]);
                throw;
            }
        };
    }

    /// <summary>
    /// Makes the realm of <paramref name="callback"/> the running one for its job, as
    /// https://tc39.es/ecma262/#sec-hostenqueuepromisejob does with the realm that
    /// https://tc39.es/ecma262/#sec-newpromisereactionjob and https://tc39.es/ecma262/#sec-newpromiseresolvethenablejob
    /// return with the job. A job starts with no script on the stack, so a built-in callback, which enters no realm of its
    /// own when called, would otherwise create its errors and its results in the engine's. An engine with a single realm
    /// has nothing to enter, and pays the null check only.
    /// </summary>
    internal static RealmScope EnterJobRealm(Engine engine, ICallable callback)
        => engine._secondaryObjectRealms is null ? default : new RealmScope(engine, ((ObjectInstance) callback).CreationRealm);

    // https://tc39.es/ecma262/#sec-triggerpromisereactions
    //
    // 1. For each element reaction of reactions, do
    // a. Let job be NewPromiseReactionJob(reaction, argument).
    // b. Perform HostEnqueuePromiseJob(job.[[Job]], job.[[Realm]]).
    // 2. Return undefined.
    //
    // The reactions are the promise's first registration and the list of the ones after it, in that order.
    internal static JsValue TriggerPromiseReactions(
        Engine engine,
        PromiseReaction? first,
        List<PromiseReaction>? later,
        ReactionType type,
        JsValue argument)
    {
        if (first is not null)
        {
            engine.AddToEventLoop(first, type, argument);
        }

        if (later is not null)
        {
            foreach (var reaction in later)
            {
                engine.AddToEventLoop(reaction, type, argument);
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
        // is the handler itself and the reaction below carries it unchanged; otherwise the reaction carries a
        // HostDefinedReactionHandlers, which runs NewPromiseReactionJob's HostCallJobCallback around the handler.
        var hosted = engine._jobCallbacks is null
            ? null
            : MakeJobCallbacks(engine, onFulfilled, onRejected, resultCapability);

        var registration = engine.CaptureEventLoopRegistration();
        PromiseReaction reaction;
        if (hosted is not null)
        {
            reaction = new ContinuationReaction(hosted, registration);
        }
        else if (promise.State == PromiseState.Pending)
        {
            reaction = new PendingThenReaction(resultCapability, onFulfilled, onRejected, registration);
        }
        else
        {
            var handler = promise.State == PromiseState.Fulfilled ? onFulfilled : onRejected;
            reaction = new SettledThenReaction(resultCapability, handler, registration);
        }

        PerformPromiseThen(engine, promise, reaction);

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
    /// steps 3-10): the reaction carries <paramref name="continuation"/> in place of the spec's
    /// onFulfilled/onRejected closures — those closures are unobservable from user code, so no
    /// JS function objects are materialized — and there is no result capability.
    /// https://tc39.es/ecma262/#await
    /// </summary>
    internal static void PerformPromiseThen(Engine engine, JsPromise promise, IPromiseContinuation continuation)
    {
        // Steps 3-6's HostMakeJobCallback, for the spec's unobservable Await closures and their kin.
        var jobCallback = MakeJobCallback(engine, continuation);
        PerformPromiseThen(engine, promise, new ContinuationReaction(jobCallback, engine.CaptureEventLoopRegistration()));
    }

    /// <summary>
    /// Steps 9-12 of https://tc39.es/ecma262/#sec-performpromisethen, for a reaction whose handlers are already the job
    /// callbacks that HostMakeJobCallback made.
    /// </summary>
    private static void PerformPromiseThen(Engine engine, JsPromise promise, PromiseReaction reaction)
    {
        var wasAlreadyHandled = promise.PromiseIsHandled;

        switch (promise.State)
        {
            case PromiseState.Pending:
                promise.AddReaction(reaction);
                break;

            case PromiseState.Fulfilled:
                engine.AddToEventLoop(reaction, ReactionType.Fulfill, promise.Value);
                break;

            case PromiseState.Rejected:
                engine.AddToEventLoop(reaction, ReactionType.Reject, promise.Value);
                break;

            default:
                Throw.ArgumentOutOfRangeException();
                break;
        }

        // 12. Set promise.[[PromiseIsHandled]] to true.
        promise.PromiseIsHandled = true;

        // If this promise was previously rejected without a handler, notify the host
        // that it's now been handled (HostPromiseRejectionTracker "handle" operation).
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
    /// nothing, in which case the reaction carries the handlers directly.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static HostDefinedReactionHandlers? MakeJobCallbacks(
        Engine engine,
        JsValue onFulfilled,
        JsValue onRejected,
        PromiseCapability? resultCapability)
    {
        var fulfill = onFulfilled as ICallable;
        var reject = onRejected as ICallable;
        if (fulfill is null && reject is null)
        {
            return null;
        }

        var hooks = engine._jobCallbacks!;
        return hooks.Capture(engine) is { } hostDefined
            ? new HostDefinedReactionHandlers(hooks, hostDefined, fulfill, reject, resultCapability)
            : null;
    }

    /// <summary>
    /// "Upon fulfillment of <paramref name="promise"/>, do ..." / "upon rejection of <paramref name="promise"/>,
    /// do ...", the shape most specification algorithms attach to a promise in: engine-internal handlers, no
    /// result promise. <see cref="PerformPromiseThen(Engine, JsPromise, IPromiseContinuation)"/> with a
    /// <see cref="VoidPromiseContinuation"/>, which is what an algorithm should reach for instead of building
    /// a pair of JavaScript functions no script can ever see.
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
        Action<JsValue>? onRejected)
    {
        PerformPromiseThen(engine, promise, new VoidPromiseContinuation(onFulfilled, onRejected));
    }
}
