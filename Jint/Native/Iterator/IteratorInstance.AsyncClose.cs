using System.Diagnostics.CodeAnalysis;
using Jint.Native.Promise;
using Jint.Runtime;

namespace Jint.Native.Iterator;

/// <summary>
/// https://tc39.es/ecma262/#sec-asynciteratorclose, the parts every caller shares: steps 5 to 8, which decide what the
/// close raises once what <c>return</c> answered has settled (<see cref="AsyncIteratorCloseError"/>), and the whole
/// operation for a built-in, which has no frame to suspend and awaits through a promise reaction instead
/// (<see cref="AsyncIteratorClose(CompletionType, Action{JsValue})"/>). Steps 3 to 4.c are
/// <see cref="TryStartAsyncClose(out JsValue)"/>, and the native release once the answer settles is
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
    /// A <see cref="JavaScriptException"/> from starting the close is innerResult's throw completion. Under a throw
    /// completion a host exception is discarded with it, as <see cref="Close"/> discards one then, but never one that
    /// ends the run (<see cref="Throw.MustPropagateHostException"/>): a constraint that trips inside <c>return</c> still
    /// stops the engine. Under any other completion a host exception, such as a host's <c>Dispose</c> throwing in the
    /// native release, is what the close raises when the engine's interop exception handler converts it
    /// (<see cref="ConvertsHostException"/>), and otherwise propagates as it is.
    /// </para>
    /// <para>
    /// A built-in iterator's native state goes as the other asynchronous closes release it: at once without a
    /// <c>return</c> or when starting the close throws, and otherwise once the answer has settled, told a throw
    /// completion whenever one leaves the close (<see cref="CloseNativeStateAfterReturn"/>).
    /// </para>
    /// </summary>
    internal void AsyncIteratorClose(CompletionType completion, Action<JsValue?> onClosed)
    {
        var engine = _engine;
        var realm = engine.Realm;

        // Steps 3 to 4.c, and the start of step 4.d. Null for step 4.b: with no `return` there is nothing to await. onClosed
        // runs outside the try, so that nothing it raises is taken for the close's own.
        JsPromise? promise;
        try
        {
            promise = TryStartAsyncClose(out var innerResult) ? ResolveReturned(innerResult) : null;
        }
        catch (Exception e) when (IsError(engine, e) || completion == CompletionType.Throw && !Throw.MustPropagateHostException(e))
        {
            // Under a throw completion, which wins anyway, it does not matter what the exception stands for.
            onClosed(completion == CompletionType.Throw ? null : ErrorOf(engine, realm, e));
            return;
        }

        if (promise is null)
        {
            // Step 4.b: If return is undefined, return ? completion.
            onClosed(null);
            return;
        }

        PromiseOperations.PerformPromiseThen(engine, promise, new AsyncCloseContinuation(this, completion, realm, onClosed));
    }

    /// <summary>
    /// Step 4.d's Await(innerResult). Its PromiseResolve(%Promise%, value) reads a promise's constructor, which may throw,
    /// and that is an abrupt innerResult too, so the native state is released at once.
    /// </summary>
    private JsPromise ResolveReturned(JsValue innerResult)
    {
        var resolved = false;
        try
        {
            var promise = PromiseConstructor.ResolveForAwaitToPromise(_engine, innerResult);
            resolved = true;
            return promise;
        }
        finally
        {
            if (!resolved)
            {
                CloseNativeStateAfterReturn(CompletionType.Throw);
            }
        }
    }

    /// <summary>
    /// The step of a built-in that awaits, <c>? IteratorNext(this)</c> and the PromiseResolve of the Await: calls the
    /// [[NextMethod]] that GetIteratorDirect read once (https://tc39.es/ecma262/#sec-getiteratordirect), never <c>next</c>
    /// read again (sebastienros/jint#4419), and normalizes what it answered as a promise. False, with the error created in
    /// <paramref name="realm"/>, when that threw. A host exception, such as one of a CLR collection's <c>MoveNext</c>,
    /// counts as thrown when the engine's interop exception handler converts it (<see cref="ConvertsHostException"/>): a
    /// step usually runs inside a promise reaction, whose conversion would reach no one and leave the built-in's promise
    /// pending (sebastienros/jint#4500). Declined by the handler, it propagates as it is.
    /// </summary>
    internal bool TryCallNextMethod(Realm realm, [NotNullWhen(true)] out JsPromise? answer, [NotNullWhen(false)] out JsValue? error)
    {
        try
        {
            answer = (JsPromise) _engine.Realm.Intrinsics.Promise.PromiseResolve(CallNextMethod());
            error = null;
            return true;
        }
        catch (Exception e) when (IsError(_engine, e))
        {
            answer = null;
            error = ErrorOf(_engine, realm, e);
            return false;
        }
    }

    /// <summary>
    /// Whether <paramref name="exception"/> stands for a JavaScript error: a throw completion
    /// (<see cref="ThrowCompletion"/>), or a host exception that is converted (<see cref="ConvertsHostException"/>). Asked
    /// from the exception filter and not in the <c>catch</c> block, which would have to throw again what it cannot
    /// handle. Iterators step and close one another as deep as script likes, and such a handler keeps its part of the
    /// stack until the exception has left the outermost one.
    /// </summary>
    private static bool IsError(Engine engine, Exception exception)
        => ThrowCompletion.Is(exception) || ConvertsHostException(engine, exception);

    /// <summary>
    /// The error an exception that <see cref="IsError"/> accepted stands for. Call it from the <c>catch</c> block, never the
    /// filter: it runs engine code, which must see the stack already unwound.
    /// </summary>
    private static JsValue ErrorOf(Engine engine, Realm realm, Exception exception)
        => ThrowCompletion.Is(exception) ? ThrowCompletion.ValueOf(exception, realm) : ConvertHostException(engine, exception);

    /// <summary>
    /// Whether the engine's interop exception handler converts a host exception into a JavaScript error
    /// (<see cref="Options.InteropOptions.ExceptionHandler"/>, which <c>CatchClrExceptions</c> installs), as a
    /// <see cref="Runtime.Interop.ClrFunction"/> asks it for one on its way out. A built-in that runs in a promise reaction
    /// with no capability to reject has to convert it itself and reject its own promise, or the conversion reaches no
    /// one and that promise stays pending. False, and the exception propagates, when the handler declines it or it ends
    /// the run (<see cref="Throw.MustPropagateHostException"/>).
    /// </summary>
    private static bool ConvertsHostException(Engine engine, Exception exception)
        => exception is not JavaScriptException
            && !Throw.MustPropagateHostException(exception)
            && engine.Options.Interop.ExceptionHandler(exception);

    /// <summary>
    /// The JavaScript error a host exception becomes that <see cref="ConvertsHostException"/> accepted. For a <c>catch</c>
    /// block, as <see cref="ErrorOf"/>.
    /// </summary>
    private static JsValue ConvertHostException(Engine engine, Exception exception)
    {
        try
        {
            Throw.FromClrException(engine, exception);
            return Undefined;
        }
        catch (JavaScriptException converted)
        {
            return converted.Error;
        }
    }

    /// <summary>
    /// <see cref="AsyncIteratorClose(CompletionType, Action{JsValue})"/> for a caller that answers with
    /// <paramref name="capability"/>: rejected with the error the close raises, and otherwise settled with
    /// <paramref name="value"/>, rejected for a throw completion (the error it carries) and resolved for any other.
    /// </summary>
    internal void AsyncIteratorClose(CompletionType completion, JsValue value, PromiseCapability capability)
    {
        AsyncIteratorClose(completion, error =>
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
        });
    }

    /// <summary>
    /// The reaction to the Await of <see cref="AsyncIteratorClose(CompletionType, Action{JsValue})"/>: releases the native
    /// state now that the answer has settled, then takes steps 5 to 8. It runs in the realm that was running when the
    /// close started: the <c>TypeError</c> of step 7 belongs to it, and so does what the caller creates once the close is
    /// over. A host's <c>Dispose</c> can throw out of the release only when no throw is leaving the close, and its
    /// exception is then what the close raises, converted as <see cref="ConvertsHostException"/> says; this
    /// reaction has no capability that would take it otherwise. Declined by the engine's interop exception handler, it
    /// propagates as it is.
    /// </summary>
    private sealed class AsyncCloseContinuation : IPromiseContinuation
    {
        private readonly IteratorInstance _record;
        private readonly CompletionType _completion;
        private readonly Realm _realm;
        private readonly Action<JsValue?> _onClosed;

        public AsyncCloseContinuation(IteratorInstance record, CompletionType completion, Realm realm, Action<JsValue?> onClosed)
        {
            _record = record;
            _completion = completion;
            _realm = realm;
            _onClosed = onClosed;
        }

        public void Invoke(Engine engine, JsValue value, ReactionType type)
        {
            using var realm = new RealmScope(engine, _realm);
            var error = AsyncIteratorCloseError(_realm, _completion, value, type == ReactionType.Reject);
            try
            {
                _record.CloseNativeStateAfterReturn(_completion == CompletionType.Throw || error is not null ? CompletionType.Throw : _completion);
            }
            catch (Exception e) when (ConvertsHostException(engine, e))
            {
                error = ConvertHostException(engine, e);
            }

            _onClosed(error);
        }
    }
}
