using Jint.Native.Object;
using Jint.Native.Promise;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;

namespace Jint.Native.Iterator;

/// <summary>
/// https://tc39.es/ecma262/#sec-async-from-sync-iterator-objects
/// </summary>
internal sealed class AsyncFromSyncIterator : ObjectInstance
{
    public AsyncFromSyncIterator(Engine engine, Realm realm, IteratorInstance syncIterator) : base(engine)
    {
        SyncIterator = syncIterator;
        _prototype = realm.Intrinsics.AsyncFromSyncIteratorPrototype;
    }

    /// <summary>
    /// Gets the underlying sync iterator.
    /// </summary>
    internal IteratorInstance SyncIterator { get; }

    /// <summary>
    /// The completion of the AsyncIteratorClose that calls this wrapper's <c>return</c>
    /// (<see cref="IteratorInstance.TryStartAsyncClose(CompletionType, out JsValue)"/>). For a sync iterator without a
    /// <c>return</c>, that function releases the native state, and a throw that closes the loop wins over what a host's
    /// <c>Dispose</c> throws then. Script never sees a wrapper, so nobody else calls its <c>return</c> but <c>yield*</c>,
    /// which forwards a return completion.
    /// </summary>
    internal CompletionType ClosingCompletion { get; set; } = CompletionType.Normal;
}

/// <summary>
/// https://tc39.es/ecma262/#sec-%asyncfromsynciteratorprototype%-object
/// </summary>
[JsObject(UseShape = true)]
internal sealed partial class AsyncFromSyncIteratorPrototype : ObjectInstance
{
    private readonly Realm _realm;

    internal AsyncFromSyncIteratorPrototype(Engine engine, Realm realm, AsyncIteratorPrototype asyncIteratorPrototype) : base(engine)
    {
        _realm = realm;
        _prototype = asyncIteratorPrototype;
    }

    protected override void Initialize() => CreateProperties_Generated();

    /// <summary>
    /// https://tc39.es/ecma262/#sec-%asyncfromsynciteratorprototype%.next
    /// </summary>
    [JsFunction(Length = 1)]
    private JsValue Next(AsyncFromSyncIterator thisObject, JsValue[] arguments)
    {
        var promiseCapability = PromiseConstructor.NewPromiseCapability(_engine, _realm.Intrinsics.Promise);
        var syncIterator = thisObject.SyncIterator;
        var value = arguments.At(0);

        ObjectInstance result;
        Exception? thrown = null;
        try
        {
            // Per spec step 5: "If value is present" — distinguish 0-arg call from 1-arg call so the
            // wrapped sync iterator's next receives the same argument count.
            result = syncIterator.IteratorNext(arguments.Length > 0 ? value : null);
        }
        catch (Exception e) when (ThrowCompletion.Is(e, ref thrown))
        {
            promiseCapability.Reject(ThrowCompletion.ValueOf(thrown, _realm));
            return promiseCapability.PromiseInstance;
        }

        return AsyncFromSyncIteratorContinuation(result, promiseCapability, syncIterator, closeOnRejection: true);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-%asyncfromsynciteratorprototype%.return
    /// </summary>
    [JsFunction(Length = 1)]
    private JsValue Return(AsyncFromSyncIterator thisObject, JsValue[] arguments)
    {
        var promiseCapability = PromiseConstructor.NewPromiseCapability(_engine, _realm.Intrinsics.Promise);
        var syncIterator = thisObject.SyncIterator;
        var value = arguments.At(0);

        // Get the return method from the sync iterator (IfAbruptRejectPromise)
        ICallable? returnMethod;
        Exception? thrown = null;
        try
        {
            returnMethod = syncIterator.Instance.GetMethod(CommonProperties.Return);
        }
        catch (Exception e) when (ThrowCompletion.Is(e, ref thrown))
        {
            promiseCapability.Reject(ThrowCompletion.ValueOf(thrown, _realm));
            return promiseCapability.PromiseInstance;
        }

        if (returnMethod is null)
        {
            // Step 8: if return is undefined, resolve a done result, which is all the script sees. A built-in sync
            // iterator may still hold native state that its own close releases - a CLR collection's iterator disposes
            // its host enumerator - and the IteratorClose of a sync loop reaches it (sebastienros/jint#4408).
            try
            {
                syncIterator.CloseWithoutReturn(thisObject.ClosingCompletion);
            }
            catch (Exception e) when (ThrowCompletion.Is(e, ref thrown))
            {
                promiseCapability.Reject(ThrowCompletion.ValueOf(thrown, _realm));
                return promiseCapability.PromiseInstance;
            }

            var iterResult = IteratorResult.CreateValueIteratorPosition(_engine, value, done: JsBoolean.True);
            promiseCapability.Resolve(iterResult);
            return promiseCapability.PromiseInstance;
        }

        ObjectInstance result;
        try
        {
            var jsResult = returnMethod.Call(syncIterator.Instance, arguments.Length > 0 ? [value] : Arguments.Empty);
            if (jsResult is not ObjectInstance oi)
            {
                // Per spec step 10: reject promise instead of throwing synchronously
                var typeError = _realm.Intrinsics.TypeError.Construct("Iterator result is not an object");
                promiseCapability.Reject(typeError);
                return promiseCapability.PromiseInstance;
            }
            result = oi;
        }
        catch (Exception e) when (ThrowCompletion.Is(e, ref thrown))
        {
            promiseCapability.Reject(ThrowCompletion.ValueOf(thrown, _realm));
            return promiseCapability.PromiseInstance;
        }

        return AsyncFromSyncIteratorContinuation(result, promiseCapability, syncIterator, closeOnRejection: false);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-%asyncfromsynciteratorprototype%.throw
    /// </summary>
    [JsFunction(Length = 1)]
    private JsValue Throw(AsyncFromSyncIterator thisObject, JsValue[] arguments)
    {
        var promiseCapability = PromiseConstructor.NewPromiseCapability(_engine, _realm.Intrinsics.Promise);
        var syncIterator = thisObject.SyncIterator;
        var value = arguments.At(0);

        // Get the throw method from the sync iterator (IfAbruptRejectPromise)
        ICallable? throwMethod;
        Exception? thrown = null;
        try
        {
            throwMethod = syncIterator.Instance.GetMethod(CommonProperties.Throw);
        }
        catch (Exception e) when (ThrowCompletion.Is(e, ref thrown))
        {
            promiseCapability.Reject(ThrowCompletion.ValueOf(thrown, _realm));
            return promiseCapability.PromiseInstance;
        }

        if (throwMethod is null)
        {
            // Per spec step 7: close the iterator first, then reject with TypeError
            try
            {
                syncIterator.Close(CompletionType.Normal);
            }
            catch (Exception closeError) when (ThrowCompletion.Is(closeError, ref thrown))
            {
                // IfAbruptRejectPromise: if close throws, reject with that error
                promiseCapability.Reject(ThrowCompletion.ValueOf(thrown, _realm));
                return promiseCapability.PromiseInstance;
            }

            var typeError = _realm.Intrinsics.TypeError.Construct("The iterator does not provide a throw method");
            promiseCapability.Reject(typeError);
            return promiseCapability.PromiseInstance;
        }

        ObjectInstance result;
        try
        {
            var jsResult = throwMethod.Call(syncIterator.Instance, arguments.Length > 0 ? [value] : Arguments.Empty);
            if (jsResult is not ObjectInstance oi)
            {
                // Per spec step 10: reject promise instead of throwing synchronously
                var typeError = _realm.Intrinsics.TypeError.Construct("Iterator result is not an object");
                promiseCapability.Reject(typeError);
                return promiseCapability.PromiseInstance;
            }
            result = oi;
        }
        catch (Exception e) when (ThrowCompletion.Is(e, ref thrown))
        {
            promiseCapability.Reject(ThrowCompletion.ValueOf(thrown, _realm));
            return promiseCapability.PromiseInstance;
        }

        // Per spec step 13: closeOnRejection is true for throw
        return AsyncFromSyncIteratorContinuation(result, promiseCapability, syncIterator, closeOnRejection: true);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-asyncfromsynciteratorcontinuation
    /// </summary>
    private JsValue AsyncFromSyncIteratorContinuation(
        ObjectInstance result,
        PromiseCapability promiseCapability,
        IteratorInstance syncIteratorRecord,
        bool closeOnRejection)
    {
        // 1. Let done be IteratorComplete(result)
        // 2. Let value be IteratorValue(result)
        // IfAbruptRejectPromise for both
        bool done;
        JsValue value;
        Exception? thrown = null;
        try
        {
            done = TypeConverter.ToBoolean(result.Get(CommonProperties.Done));
            value = result.Get(CommonProperties.Value);
        }
        catch (Exception e) when (ThrowCompletion.Is(e, ref thrown))
        {
            promiseCapability.Reject(ThrowCompletion.ValueOf(thrown, _realm));
            return promiseCapability.PromiseInstance;
        }

        // 3. Let valueWrapper be PromiseResolve(%Promise%, value)
        JsPromise valueWrapper;
        Exception? interruption = null;
        try
        {
            valueWrapper = (JsPromise) _engine.Intrinsics.Promise.PromiseResolve(value);
            interruption = null;
        }
        catch (Exception e) when (ThrowCompletion.Is(e, out interruption, ref thrown))
        {
            interruption = null;
            // 6. If valueWrapper is an abrupt completion, done is false, and closeOnRejection is true, then
            //    a. Set valueWrapper to IteratorClose(syncIteratorRecord, valueWrapper). A throw completion: the close
            //       discards what `return` throws (https://tc39.es/ecma262/#sec-iteratorclose step 5) and propagates
            //       only what is for the host.
            if (!done && closeOnRejection)
            {
                syncIteratorRecord.Close(CompletionType.Throw);
            }
            // 7. IfAbruptRejectPromise(valueWrapper, promiseCapability).
            promiseCapability.Reject(ThrowCompletion.ValueOf(thrown, _realm));
            return promiseCapability.PromiseInstance;
        }
        finally
        {
            // An interruption is no completion, but it ends the iteration as one does.
            if (interruption is not null && !done && closeOnRejection)
            {
                syncIteratorRecord.Close(CompletionType.Throw, interruption);
            }
        }

        // 8-9. Let onFulfilled be CreateBuiltinFunction(unwrap, 1, "", « »).
        var onFulfilled = ClrFunction.CreateBuiltIn(_engine, "", (_, args) =>
        {
            var resolvedValue = args.At(0);
            return IteratorResult.CreateValueIteratorPosition(_engine, resolvedValue, done ? JsBoolean.True : JsBoolean.False);
        }, 1, PropertyFlag.Configurable);

        // 11-13. Determine onRejected based on done and closeOnRejection
        JsValue onRejected;
        if (done || !closeOnRejection)
        {
            // 11. If done is true, or if closeOnRejection is false, then
            //     a. Let onRejected be undefined.
            onRejected = Undefined;
        }
        else
        {
            // 12. Else,
            //     a. Let closeIterator be a new Abstract Closure that closes the iterator
            //     b. Let onRejected be CreateBuiltinFunction(closeIterator, 1, "", « »).
            var iteratorToClose = syncIteratorRecord;
            onRejected = ClrFunction.CreateBuiltIn(_engine, "", (thisObj, args) =>
            {
                var error = args.At(0);
                // Close the iterator and re-throw the error. IteratorClose with a throw completion discards what
                // `return` throws itself, so the original error stands; what still comes out of it is for the host, and
                // does not reject the promise.
                iteratorToClose.Close(CompletionType.Throw);
                // Re-throw to propagate to the promise chain
                throw new JavaScriptException(error);
            }, 1, PropertyFlag.Configurable);
        }

        // 14. Perform PerformPromiseThen(valueWrapper, onFulfilled, onRejected, promiseCapability).
        PromiseOperations.PerformPromiseThen(_engine, valueWrapper, onFulfilled, onRejected, promiseCapability);

        // 15. Return promiseCapability.[[Promise]]
        return promiseCapability.PromiseInstance;
    }
}
