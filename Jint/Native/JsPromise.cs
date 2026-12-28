using System.Threading;
using Jint.Native.Error;
using Jint.Native.Object;
using Jint.Native.Promise;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;

namespace Jint.Native;

internal sealed class JsPromise : ObjectInstance
{
    /// <summary>
    /// The realm whose promise constructor created this promise. HTML uses its global object when it
    /// reports an unhandled rejection, even if the checkpoint which discovers it runs in another realm.
    /// </summary>
    internal Realm Realm { get; }

    internal PromiseState State { get; private set; }

    // valid only in settled state (Fulfilled or Rejected)
    internal JsValue Value { get; private set; } = null!;

    /// <summary>
    /// Lazily allocated ManualResetEventSlim, only created when someone actually
    /// calls UnwrapIfPromise() and needs to wait. This avoids allocating an OS
    /// synchronization primitive for every promise (most are never polled).
    /// </summary>
    private ManualResetEventSlim? _completedEvent;

    /// <summary>
    /// Gets or creates the completed event for synchronous waiting.
    /// Thread-safe via Interlocked.CompareExchange.
    /// </summary>
    internal ManualResetEventSlim CompletedEvent
    {
        get
        {
            if (_completedEvent is not null)
            {
                return _completedEvent;
            }

            var newEvent = new ManualResetEventSlim(State != PromiseState.Pending);
            var existing = Interlocked.CompareExchange(ref _completedEvent, newEvent, null);
            if (existing is not null)
            {
                // Another thread created it first, dispose ours
                newEvent.Dispose();
                return existing;
            }

            return newEvent;
        }
    }

    /// <summary>
    /// Whether this promise has been observed by a reject handler.
    /// Used by HostPromiseRejectionTracker per TC39 spec.
    /// </summary>
    internal bool PromiseIsHandled { get; set; }

    /// <summary><see cref="Engine._interruptions"/> when this promise was made.</summary>
    private readonly int _interruptionsBefore;

    /// <summary>
    /// Whether this promise is rejected because of an exception that the host has got while the promise was already there.
    /// Such a rejection counts as handled, or the host would hear of one failure twice. A promise that is made later and
    /// rejected with the same error is reported as any other: no exception tells the host that this one has failed.
    /// </summary>
    internal bool RejectedByInterruption
        => State == PromiseState.Rejected && Value is ErrorInstance error && error.Interruption > _interruptionsBefore;

    /// <summary>
    /// Which of HTML's two rejection-notification lists this promise is in, for
    /// <see cref="Engine.NotifyAboutRejectedPromises"/>.
    /// </summary>
    /// <remarks>
    /// A byte on the promise rather than two collections on the engine, because the second of HTML's lists is
    /// a <i>weak</i> set (https://html.spec.whatwg.org/multipage/webappapis.html#outstanding-rejected-promises):
    /// membership expressed here dies with the promise, where an engine-held set of every rejection ever
    /// announced would keep them all alive for the engine's lifetime.
    /// </remarks>
    internal PromiseRejectionNotification RejectionNotification { get; set; }

    // [[PromiseFulfillReactions]] and [[PromiseRejectReactions]] as one sequence, because every registration adds to
    // both and only one of the two ever runs. The first registration is all that most promises get, so it has a field
    // of its own, and the list holds the ones after it. Both are nulled again on settle (a settled promise never
    // accumulates reactions).
    private PromiseReaction? _firstReaction;
    private List<PromiseReaction>? _laterReactions;

    internal JsPromise(Engine engine, Realm realm) : base(engine)
    {
        Realm = realm;
        _interruptionsBefore = engine._interruptions;
    }

    /// <summary>
    /// Registers a reaction on this promise, which is pending: step 9 of
    /// https://tc39.es/ecma262/#sec-performpromisethen.
    /// </summary>
    internal void AddReaction(PromiseReaction reaction)
    {
        if (_firstReaction is null)
        {
            _firstReaction = reaction;
        }
        else
        {
            (_laterReactions ??= new List<PromiseReaction>()).Add(reaction);
        }
    }

    // https://tc39.es/ecma262/#sec-createresolvingfunctions
    // Note that functions capture over alreadyResolved
    // that does imply that the same promise can be resolved twice but with different resolving functions
    internal ResolvingFunctions CreateResolvingFunctions()
    {
        var alreadyResolved = false;
        var resolve = ClrFunction.CreateBuiltIn(_engine, _engine.Realm, "", (thisObj, args) =>
        {
            if (alreadyResolved)
            {
                return Undefined;
            }

            alreadyResolved = true;
            return Resolve(thisObj, args);
        }, 1, PropertyFlag.Configurable);

        var reject = ClrFunction.CreateBuiltIn(_engine, _engine.Realm, "", (thisObj, args) =>
        {
            if (alreadyResolved)
            {
                return Undefined;
            }

            alreadyResolved = true;
            return Reject(thisObj, args);
        }, 1, PropertyFlag.Configurable);

        return new ResolvingFunctions(resolve, reject);
    }

    // https://tc39.es/ecma262/#sec-promise-resolve-functions
    private JsValue Resolve(JsValue thisObject, JsCallArguments arguments)
    {
        var result = arguments.At(0);
        return Resolve(result);
    }

    internal JsValue Resolve(JsValue result)
    {
        // Note that alreadyResolved logic lives in CreateResolvingFunctions method

        if (ReferenceEquals(result, this))
        {
            return RejectPromise(_engine.Realm.Intrinsics.TypeError.Construct("Cannot resolve Promise with itself"));
        }

        if (result is not ObjectInstance resultObj)
        {
            return FulfillPromise(result);
        }

        JsValue thenProp;
        try
        {
            thenProp = resultObj.Get("then");
        }
        catch (Exception e) when (ThrowCompletion.Is(e))
        {
            return RejectPromise(ThrowCompletion.ValueOf(e, Realm));
        }
        catch (Exception e)
        {
            // Nothing else would settle it: whoever called has used up its resolving functions.
            RejectPromise(PromiseOperations.InterruptedBy(e, Realm));
            throw;
        }

        if (thenProp is not ICallable thenMethod)
        {
            return FulfillPromise(result);
        }

        var realm = _engine.Realm;
        var job = PromiseOperations.NewPromiseResolveThenableJob(_engine, this, resultObj, thenMethod);
        _engine._host.HostEnqueuePromiseJob(job, realm);

        return Undefined;
    }

    // https://tc39.es/ecma262/#sec-promise-reject-functions
    private JsValue Reject(JsValue thisObject, JsCallArguments arguments)
    {
        // Note that alreadyResolved logic lives in CreateResolvingFunctions method

        var reason = arguments.At(0);

        return RejectPromise(reason);
    }

    /// <summary>
    /// Reject entry point for <see cref="Promise.PromiseCapability"/>'s intrinsic fast mode;
    /// the [[AlreadyResolved]] guard lives on the capability.
    /// </summary>
    internal JsValue Reject(JsValue reason) => RejectPromise(reason);


    // https://tc39.es/ecma262/#sec-rejectpromise
    // 1. Assert: The value of promise.[[PromiseState]] is pending.
    // 2. Let reactions be promise.[[PromiseRejectReactions]].
    // 3. Set promise.[[PromiseResult]] to reason.
    // 4. Set promise.[[PromiseFulfillReactions]] to undefined.
    // 5. Set promise.[[PromiseRejectReactions]] to undefined.
    // 6. Set promise.[[PromiseState]] to rejected.
    // 7. If promise.[[PromiseIsHandled]] is false, perform HostPromiseRejectionTracker(promise, "reject").
    // 8. Return TriggerPromiseReactions(reactions, reason).
    private JsValue RejectPromise(JsValue reason)
    {
        if (State != PromiseState.Pending)
        {
            Throw.InvalidOperationException("Promise should be in Pending state");
        }

        Settle(PromiseState.Rejected, reason);

        var firstReaction = _firstReaction;
        var laterReactions = _laterReactions;
        _firstReaction = null;
        _laterReactions = null;
        _completedEvent?.Set();

        // 7. If promise.[[PromiseIsHandled]] is false, perform HostPromiseRejectionTracker(promise, "reject").
        PromiseIsHandled |= RejectedByInterruption;
        if (!PromiseIsHandled)
        {
            _engine._host.HostPromiseRejectionTracker(this, PromiseRejectionOperation.Reject);
        }

        return PromiseOperations.TriggerPromiseReactions(_engine, firstReaction, laterReactions, ReactionType.Reject, reason);
    }

    // https://tc39.es/ecma262/#sec-fulfillpromise
    private JsValue FulfillPromise(JsValue result)
    {
        if (State != PromiseState.Pending)
        {
            Throw.InvalidOperationException("Promise should be in Pending state");
        }

        Settle(PromiseState.Fulfilled, result);
        var firstReaction = _firstReaction;
        var laterReactions = _laterReactions;
        _firstReaction = null;
        _laterReactions = null;
        _completedEvent?.Set();

        return PromiseOperations.TriggerPromiseReactions(_engine, firstReaction, laterReactions, ReactionType.Fulfill, result);
    }

    private void Settle(PromiseState state, JsValue result)
    {
        State = state;
        Value = result;
    }
}
