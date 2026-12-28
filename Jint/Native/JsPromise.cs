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

    /// <summary>The number of the last <see cref="Interruption"/> that this promise waited for, or 0.</summary>
    private int _lastInterruption;

    /// <summary>
    /// How many it waited for without a gap before that one. A byte, like the other small fields here, so that a promise
    /// is no larger for it.
    /// </summary>
    private byte _earlierInterruptions;

    /// <summary>
    /// Whether this promise is rejected because of an <see cref="Interruption"/> it waited for when that came. Such a
    /// rejection counts as handled, because the exception goes to the host, which would hear of one failure twice.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A promise can wait for several: with <c>Promise.all([a(), b()])</c>, the one that ends <c>b</c> comes before the job
    /// that passes on the error of the first. When another one came between two of them, only the last counts, and a
    /// rejection because of the first is reported.
    /// </para>
    /// <para>
    /// One such exception does not reach the host: a throw wins over what <c>return</c> raises while an iterator is closed,
    /// unless it is a limit (<see cref="Runtime.Throw.MustPropagateHostException"/>). The rejection is not reported then
    /// either.
    /// </para>
    /// </remarks>
    internal bool RejectedByInterruption
        => State == PromiseState.Rejected
           && Value is ErrorInstance { Interruptions: { IsEmpty: false } interruptions }
           && interruptions.First >= _lastInterruption - _earlierInterruptions
           && interruptions.Last <= _lastInterruption;

    /// <summary>
    /// Notes that this promise waits for interruption <paramref name="number"/>, and answers whether that was not known.
    /// </summary>
    internal bool MarkWaitingFor(int number)
    {
        if (_lastInterruption == number)
        {
            return false;
        }

        if (_lastInterruption == 0 || _lastInterruption != number - 1)
        {
            _earlierInterruptions = 0;
        }
        else if (_earlierInterruptions < byte.MaxValue)
        {
            _earlierInterruptions++;
        }

        _lastInterruption = number;
        return true;
    }

    /// <summary>Adds the promises to <paramref name="waiting"/> that the reactions of this one settle.</summary>
    internal void AddWaiting(List<JsPromise> waiting)
    {
        _firstReaction?.AddWaiting(waiting);
        if (_laterReactions is not null)
        {
            foreach (var reaction in _laterReactions)
            {
                reaction.AddWaiting(waiting);
            }
        }
    }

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

    // https://tc39.es/ecma262/#sec-promise-resolve-functions
    internal JsValue Resolve(JsValue result)
    {
        // Note that alreadyResolved logic lives in PromiseCapability

        if (ReferenceEquals(result, this))
        {
            return RejectPromise(_engine.Realm.Intrinsics.TypeError.Construct("Cannot resolve Promise with itself"));
        }

        if (result is not ObjectInstance resultObj)
        {
            return FulfillPromise(result);
        }

        JsValue thenProp;
        Exception? interruption = null;
        try
        {
            thenProp = resultObj.Get("then");
        }
        catch (Exception e) when (ThrowCompletion.Is(e))
        {
            return RejectPromise(ThrowCompletion.ValueOf(e, Realm));
        }
        catch (Exception e) when (Interruption.Note(e, out interruption))
        {
            throw;
        }
        finally
        {
            if (interruption is not null)
            {
                // Nothing else would settle it: whoever called has used up its resolving functions.
                RejectInterrupted(interruption);
            }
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

    private void RejectInterrupted(Exception exception)
    {
        var interruption = Interruption.Of(_engine, exception);
        interruption.MarkWaiting(this);
        RejectPromise(interruption.ErrorOf(Realm, Interruption.OfJob));
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-promise-reject-functions, for <see cref="Promise.PromiseCapability"/>'s intrinsic
    /// fast mode; the [[AlreadyResolved]] guard lives on the capability.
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
