using System.Diagnostics.CodeAnalysis;
using Jint.Native.Promise;
using Jint.Runtime;
using Jint.Runtime.Interop;

namespace Jint.Native.Iterator;

/// <summary>
/// https://tc39.es/ecma262/#sec-asynciteratorclose, the parts every caller shares: steps 5 to 8, which decide what the
/// close raises once what <c>return</c> answered has settled (<see cref="AsyncIteratorCloseError"/>), and the whole
/// operation for a built-in, which has no frame to suspend and awaits through a promise reaction instead
/// (<see cref="AsyncIteratorClose(Realm, CompletionType, Action{JsValue}, IPromiseWaiter, Exception)"/>). Steps 3 to 4.c are
/// <see cref="TryStartAsyncClose(CompletionType, Exception, out JsValue)"/>, and the native release once the answer settles is
/// <see cref="CloseNativeStateAfterReturn"/>.
/// </summary>
internal abstract partial class IteratorInstance
{
    /// <summary>
    /// https://tc39.es/ecma262/#sec-asynciteratorclose steps 5 to 8, once step 4.d's Await of what <c>return</c> answered
    /// has settled to <paramref name="settled"/>, a rejection when <paramref name="rejected"/>: the error the close raises
    /// in place of <paramref name="completion"/>, or null when that completion stands. A throw completion always stands
    /// (step 5). Otherwise a rejection is raised as it is (step 6), and an answer that is not an object is a
    /// <c>TypeError</c> created in <paramref name="realm"/> (step 7). Reading or calling <c>return</c>, or the Await's
    /// PromiseResolve, throwing is passed as a rejection: innerResult is a throw completion either way.
    /// </summary>
    internal static JsValue? AsyncIteratorCloseError(Realm realm, CompletionType completion, JsValue settled, bool rejected)
    {
        // Step 5: If completion is a throw completion, return ? completion.
        if (completion == CompletionType.Throw)
        {
            return null;
        }

        // Step 6: If innerResult is a throw completion, return ? innerResult.
        if (rejected)
        {
            return settled;
        }

        // Step 7: If innerResult.[[Value]] is not an Object, throw a TypeError exception. The check is against the
        // settled value, so Promise.resolve(42) fails it exactly as 42 does.
        if (!settled.IsObject())
        {
            return realm.Intrinsics.TypeError.Construct("Iterator returned non-object");
        }

        // Step 8: Return ? completion.
        return null;
    }

    /// <summary>
    /// AsyncIteratorClose(this, <paramref name="completion"/>) for a built-in: steps 3 to 4.c here, step 4.d's Await of
    /// what <c>return</c> answered through a promise reaction, and steps 5 to 8 once it settles.
    /// <paramref name="onClosed"/> receives the error the close raises, or null when the completion stands, and runs at
    /// once when there is nothing to await: no <c>return</c> (step 4.b), or reading, calling or awaiting it threw.
    /// <para>
    /// A throw completion from starting the close is innerResult's. So is a host exception, of a function that
    /// <c>return</c> calls or of a host's <c>Dispose</c> in the native release, when the engine's interop exception
    /// handler converts it (<see cref="ErrorOf"/>). Under a throw completion the close drops either
    /// (<see cref="CloseDiscards"/>). A host exception that is not converted propagates as it is, and so does what ends
    /// the run, such as a constraint that trips inside <c>return</c>.
    /// </para>
    /// <para>
    /// A built-in iterator's native state goes as the other asynchronous closes release it: at once without a
    /// <c>return</c> or when starting the close throws, and otherwise once the answer has settled, told a throw
    /// completion whenever one leaves the close (<see cref="CloseNativeStateAfterReturn"/>).
    /// </para>
    /// </summary>
    /// <param name="realm">The realm of the built-in that closes the iterator, which what the close creates belongs to.</param>
    /// <param name="completion">The type of the completion that closes the iterator.</param>
    /// <param name="onClosed">Gets what the close raises.</param>
    /// <param name="waiter">What <paramref name="onClosed"/> settles in the end.</param>
    /// <param name="interruption">What closes the iterator, when that is no completion but an <see cref="Interruption"/>.</param>
    internal void AsyncIteratorClose(
        Realm realm,
        CompletionType completion,
        Action<JsValue?> onClosed,
        IPromiseWaiter? waiter,
        Exception? interruption = null)
    {
        var engine = _engine;

        // Steps 3 to 4.c, and the start of step 4.d. Null for step 4.b: with no `return` there is nothing to await. onClosed
        // runs outside the try, so that nothing it raises is taken for the close's own.
        JsPromise? promise;
        try
        {
            promise = TryStartAsyncClose(completion, interruption, out var innerResult)
                ? ResolveReturned(realm, innerResult, interruption)
                : null;
        }
        catch (Exception e) when (CloseDiscards(completion, interruption, e))
        {
            // Step 5: a throw completion wins.
            onClosed(null);
            return;
        }
        catch (Exception e) when (HostException.MayReachScript(engine, e))
        {
            // Step 5 again, for a host exception that has become an error of the script.
            var error = ErrorOf(engine, realm, e);
            onClosed(completion == CompletionType.Throw ? null : error);
            return;
        }

        if (promise is null)
        {
            // Step 4.b: If return is undefined, return ? completion.
            onClosed(null);
            return;
        }

        PromiseOperations.PerformPromiseThen(engine, promise, new AsyncCloseContinuation(this, completion, realm, onClosed, waiter));
    }

    /// <summary>
    /// Step 4.d's Await(innerResult). Its PromiseResolve(%Promise%, value) reads a promise's constructor, which may throw,
    /// and that is an abrupt innerResult too, so the native state is released at once.
    /// </summary>
    private JsPromise ResolveReturned(Realm realm, JsValue innerResult, Exception? interruption)
    {
        JsPromise? promise = null;
        Exception? raised = null;
        try
        {
            promise = realm.Intrinsics.Promise.ResolveForAwaitToPromise(innerResult);
            return promise;
        }
        catch (Exception e) when (Interruption.Note(e, out raised))
        {
            throw;
        }
        finally
        {
            if (promise is null)
            {
                CloseNativeStateAfterReturn(CompletionType.Throw, raised ?? interruption);
            }
        }
    }

    /// <summary>
    /// The step of a built-in that awaits, <c>? IteratorNext(this)</c> and the PromiseResolve of the Await: calls the
    /// [[NextMethod]] that GetIteratorDirect read once (https://tc39.es/ecma262/#sec-getiteratordirect), never <c>next</c>
    /// read again (sebastienros/jint#4419), and normalizes what it answered as a promise. False, with the error created in
    /// <paramref name="realm"/>, when that threw. A host exception counts as thrown when the engine's interop exception
    /// handler converts it, in the iterator of a CLR collection or here (<see cref="ErrorOf"/>), and otherwise propagates as
    /// it is.
    /// </summary>
    internal bool TryCallNextMethod(Realm realm, [NotNullWhen(true)] out JsPromise? answer, [NotNullWhen(false)] out JsValue? error)
    {
        try
        {
            answer = (JsPromise) realm.Intrinsics.Promise.PromiseResolve(CallNextMethod());
            error = null;
            return true;
        }
        catch (Exception e) when (HostException.MayReachScript(_engine, e))
        {
            answer = null;
            error = ErrorOf(_engine, realm, e);
            return false;
        }
    }

    /// <summary>
    /// The error that an exception stands for which <see cref="HostException.MayReachScript"/> let in: a throw completion
    /// (<see cref="ThrowCompletion"/>), or a host exception that the engine's interop exception handler converts, as a
    /// function converts one on its way out. A built-in that runs in a promise reaction with no capability to reject has to
    /// convert it itself and reject its own promise, or the conversion reaches no one and that promise stays pending
    /// (sebastienros/jint#4500). Throws the host exception again when the handler leaves it to the host.
    /// </summary>
    private static JsValue ErrorOf(Engine engine, Realm realm, Exception exception)
    {
        if (ThrowCompletion.Is(exception))
        {
            return ThrowCompletion.ValueOf(exception, realm);
        }

        try
        {
            Throw.MeaningfulException(engine, exception);
            return Undefined;
        }
        catch (JavaScriptException converted)
        {
            return converted.Error;
        }
    }

    /// <summary>
    /// <see cref="AsyncIteratorClose(Realm, CompletionType, Action{JsValue}, IPromiseWaiter, Exception)"/> for a caller that answers with
    /// <paramref name="capability"/>: rejected with the error the close raises, and otherwise settled with
    /// <paramref name="value"/>, rejected for a throw completion (the error it carries) and resolved for any other.
    /// </summary>
    internal void AsyncIteratorClose(Realm realm, CompletionType completion, JsValue value, PromiseCapability capability)
    {
        AsyncIteratorClose(realm, completion, error =>
        {
            if (error is not null)
            {
                capability.Reject(error);
            }
            else if (completion == CompletionType.Throw)
            {
                capability.Reject(value);
            }
            else
            {
                capability.Resolve(value);
            }
        }, capability);
    }

    /// <summary>
    /// AsyncIteratorClose for an <paramref name="interruption"/> that goes on after it, so nothing waits for the answer.
    /// </summary>
    internal void CloseInterrupted(Realm realm, Exception interruption)
        => AsyncIteratorClose(realm, CompletionType.Throw, static _ => { }, waiter: null, interruption);

    /// <summary>
    /// Calls the <paramref name="callback"/> of a built-in and takes the PromiseResolve of the Await of its
    /// <paramref name="answer"/>, with IfAbruptCloseAsyncIterator
    /// (https://tc39.es/proposal-async-iterator-helpers/#sec-ifabruptcloseasynciterator) for both. False when that has
    /// closed the iterator, and rejects <paramref name="capability"/>. An interruption closes it as well. For a
    /// <paramref name="helper"/> over this iterator both go through it, because its <c>return()</c> may have closed the
    /// iterator in the meantime.
    /// </summary>
    internal bool TryCallAwaited(
        Realm realm,
        ICallable callback,
        JsValue thisArg,
        JsCallArguments arguments,
        PromiseCapability capability,
        [NotNullWhen(true)] out JsPromise? answer,
        AsyncIteratorHelper? helper = null)
    {
        Exception? interruption = null;
        Exception? thrown = null;
        try
        {
            answer = (JsPromise) realm.Intrinsics.Promise.PromiseResolve(callback.Call(thisArg, arguments));
            interruption = null;
            return true;
        }
        catch (Exception e) when (ThrowCompletion.Is(e, out interruption, ref thrown))
        {
            answer = null;
            interruption = null;
            var error = ThrowCompletion.ValueOf(thrown, realm);
            if (helper is null)
            {
                AsyncIteratorClose(realm, CompletionType.Throw, error, capability);
            }
            else
            {
                helper.RejectWithError(capability, error);
            }

            return false;
        }
        finally
        {
            if (helper is not null)
            {
                helper.CloseInterrupted(interruption);
            }
            else if (interruption is not null)
            {
                CloseInterrupted(realm, interruption);
            }
        }
    }

    /// <summary>
    /// The reaction to the Await of <see cref="AsyncIteratorClose(Realm, CompletionType, Action{JsValue}, IPromiseWaiter, Exception)"/>: releases the native
    /// state now that the answer has settled, then takes steps 5 to 8. It runs in the realm of the built-in that
    /// closes: the <c>TypeError</c> of step 7 belongs to it, and so does what the caller creates once the close is
    /// over. A host's <c>Dispose</c> can throw out of the release only when no throw is leaving the close, and its
    /// exception is then what the close raises, converted as <see cref="ErrorOf"/> converts one; this
    /// reaction has no capability that would take it otherwise. Declined by the engine's interop exception handler, it
    /// propagates as it is.
    /// </summary>
    private sealed class AsyncCloseContinuation : StepsContinuation
    {
        private readonly IteratorInstance _record;
        private readonly CompletionType _completion;
        private readonly Realm _realm;
        private readonly Action<JsValue?> _onClosed;

        public AsyncCloseContinuation(
            IteratorInstance record,
            CompletionType completion,
            Realm realm,
            Action<JsValue?> onClosed,
            IPromiseWaiter? waiter) : base(waiter)
        {
            _record = record;
            _completion = completion;
            _realm = realm;
            _onClosed = onClosed;
        }

        protected override void Run(Engine engine, JsValue value, ReactionType type)
        {
            using var realm = new RealmScope(engine, _realm);
            var error = AsyncIteratorCloseError(_realm, _completion, value, type == ReactionType.Reject);
            try
            {
                _record.CloseNativeStateAfterReturn(_completion == CompletionType.Throw || error is not null ? CompletionType.Throw : _completion);
            }
            catch (Exception e) when (HostException.MayReachScript(engine, e))
            {
                error = ErrorOf(engine, _realm, e);
            }

            _onClosed(error);
        }
    }
}
