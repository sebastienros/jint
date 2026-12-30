using Jint.Native.Promise;
using Jint.Runtime;
using Jint.Runtime.Interop;

namespace Jint.Native.Iterator;

/// <summary>
/// https://tc39.es/ecma262/#sec-asynciteratorclose, the parts its callers share: steps 5 to 8, which decide what the
/// close raises once what <c>return</c> answered has settled (<see cref="AsyncIteratorCloseError"/>), and the whole
/// operation for a built-in that finishes early, which has no frame to suspend and awaits through a promise reaction
/// instead (<see cref="AsyncIteratorClose"/>). Steps 3 to 4.c are <see cref="TryStartAsyncClose(out JsValue)"/>, and the
/// native release once the answer settles is <see cref="CloseNativeStateAfterReturn"/>.
/// </summary>
internal abstract partial class IteratorInstance
{
    /// <summary>
    /// https://tc39.es/ecma262/#sec-asynciteratorclose steps 5 to 8, once step 4.d's Await of what <c>return</c> answered
    /// has settled to <paramref name="settled"/>, a rejection when <paramref name="rejected"/>: the error the close raises
    /// in place of <paramref name="completion"/>, or null when that completion stands.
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

        // Step 7: If innerResult.[[Value]] is not an Object, throw a TypeError exception. The Await is what makes this
        // bite for an async iterator: the check is against the *settled* value, so a return() answering
        // Promise.resolve(42) fails it exactly as a sync one answering 42.
        if (!settled.IsObject())
        {
            return realm.Intrinsics.TypeError.Construct("Iterator returned non-object");
        }

        // Step 8: Return ? completion.
        return null;
    }

    /// <summary>
    /// <c>? AsyncIteratorClose(this, NormalCompletion(<paramref name="value"/>))</c> for a built-in that answers with
    /// <paramref name="capability"/>. Resolves it with <paramref name="value"/> once what <c>return</c> answered has
    /// settled, or at once without a <c>return</c>. Rejects it when reading, calling or awaiting <c>return</c> throws, and
    /// when the answer rejects or is not an object. The <c>TypeError</c> for the last is one of <paramref name="realm"/>:
    /// the caller names it because its steps run in promise jobs, with no script on the stack.
    /// <para>
    /// A host exception out of the close, such as a CLR collection's <c>Dispose</c> that throws, is discarded, and the
    /// caller still answers its value. One that ends the run (<see cref="Throw.MustPropagateHostException"/>) propagates.
    /// </para>
    /// </summary>
    internal void AsyncIteratorClose(JsValue value, PromiseCapability capability, Realm realm)
    {
        JsPromise? promise = null;
        Exception? thrown = null;
        try
        {
            // Steps 3 and 4.a-4.c, then step 4.d: Await(innerResult), whose PromiseResolve reads a promise's constructor
            // and may throw too.
            if (TryStartAsyncClose(out var innerResult))
            {
                promise = (JsPromise) realm.Intrinsics.Promise.PromiseResolve(innerResult);
            }
        }
        catch (Exception e) when (ThrowCompletion.Is(e, ref thrown))
        {
            // Nothing is left to await. The native state is released already unless PromiseResolve threw.
            CloseNativeStateAfterReturn(CompletionType.Throw);
            capability.Reject(ThrowCompletion.ValueOf(thrown, realm));
            return;
        }
        catch (Exception e) when (!Throw.MustPropagateHostException(e))
        {
            CloseNativeStateAfterReturn(CompletionType.Throw);
        }

        if (promise is null)
        {
            capability.Resolve(value);
            return;
        }

        PromiseOperations.PerformPromiseThen(_engine, promise, new AsyncCloseContinuation(this, value, capability, realm));
    }

    /// <summary>
    /// <see cref="CallNextMethod"/> for a built-in that awaits the answer. A host exception, such as one of a CLR
    /// collection's <c>MoveNext</c>, becomes an error of the script when the engine's interop exception handler converts it,
    /// so the built-in rejects its promise as for any other throw completion. In a promise reaction the conversion would
    /// reach no one otherwise. A host exception that the handler leaves to the host propagates as it is.
    /// </summary>
    internal JsValue CallNextMethodForAwait()
    {
        JsValue error;
        Exception? thrown = null;
        try
        {
            return CallNextMethod();
        }
        catch (Exception e) when (!ThrowCompletion.Is(e) && HostException.MayReachScript(_engine, e) && ExceptionFilter.Keep(e, ref thrown))
        {
            try
            {
                HostException.EndCall(_engine, thrown);
                return Undefined;
            }
            catch (JavaScriptException converted)
            {
                error = converted.Error;
            }
        }

        // Not from inside the handler, which would keep the frames below it on the stack.
        throw new JavaScriptException(error);
    }

    /// <summary>
    /// The reaction to the Await of <see cref="AsyncIteratorClose"/>: releases the native state now that the answer has
    /// settled, then takes steps 5 to 8.
    /// </summary>
    private sealed class AsyncCloseContinuation : StepsContinuation
    {
        private readonly IteratorInstance _record;
        private readonly JsValue _value;
        private readonly PromiseCapability _capability;
        private readonly Realm _realm;

        public AsyncCloseContinuation(IteratorInstance record, JsValue value, PromiseCapability capability, Realm realm) : base(capability)
        {
            _record = record;
            _value = value;
            _capability = capability;
            _realm = realm;
        }

        protected override void Run(Engine engine, JsValue value, ReactionType type)
        {
            // Told a throw completion whatever leaves, which discards what a host's Dispose throws.
            _record.CloseNativeStateAfterReturn(CompletionType.Throw);

            var error = AsyncIteratorCloseError(_realm, CompletionType.Normal, value, type == ReactionType.Reject);
            if (error is null)
            {
                _capability.Resolve(_value);
            }
            else
            {
                _capability.Reject(error);
            }
        }
    }
}
