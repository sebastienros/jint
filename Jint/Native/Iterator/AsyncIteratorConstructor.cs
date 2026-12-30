using Jint.Native.Function;
using Jint.Native.Object;
using Jint.Native.Promise;
using Jint.Native.Symbol;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;

namespace Jint.Native.Iterator;

/// <summary>
/// https://tc39.es/ecma262/#sec-asynciterator-constructor
/// </summary>
[JsObject(UseShape = true)]
internal sealed partial class AsyncIteratorConstructor : Constructor
{
    private static readonly JsString _functionName = new("AsyncIterator");

    internal AsyncIteratorConstructor(
        Engine engine,
        Realm realm,
        FunctionPrototype functionPrototype,
        AsyncIteratorPrototype asyncIteratorPrototype)
        : base(engine, realm, _functionName)
    {
        _prototype = functionPrototype;
        PrototypeObject = asyncIteratorPrototype;
        _length = new PropertyDescriptor(0, PropertyFlag.Configurable);
        _prototypeDescriptor = new PropertyDescriptor(PrototypeObject, PropertyFlag.AllForbidden);
    }

    internal AsyncIteratorPrototype PrototypeObject { get; }

    protected override void Initialize() => CreateProperties_Generated();

    public override ObjectInstance Construct(JsValue[] arguments, JsValue newTarget)
    {
        if (newTarget.IsUndefined() || ReferenceEquals(this, newTarget))
        {
            Throw.TypeError(_realm, "Abstract class AsyncIterator not directly constructable");
        }

        return OrdinaryCreateFromConstructor(
            newTarget,
            static intrinsics => intrinsics.AsyncIterator.PrototypeObject,
            static (Engine engine, Realm realm, object? _) => new JsObject(engine));
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-asynciterator.from
    /// </summary>
    [JsFunction]
    private JsValue From(JsValue thisObject, JsValue o)
    {
        // 1. If O is not an Object, throw a TypeError exception.
        if (o is not ObjectInstance obj)
        {
            Throw.TypeError(_realm, "AsyncIterator.from called on non-object");
            return Undefined;
        }

        ObjectInstance iterator;

        // 2. Let asyncIteratorMethod be ? GetMethod(O, @@asyncIterator).
        var asyncIteratorMethod = obj.GetMethod(GlobalSymbolRegistry.AsyncIterator);

        if (asyncIteratorMethod is not null)
        {
            // 3. If asyncIteratorMethod is not undefined, then
            //    a. Let asyncIterator be ? Call(asyncIteratorMethod, O).
            var result = asyncIteratorMethod.Call(obj);
            if (result is not ObjectInstance asyncIter)
            {
                Throw.TypeError(_realm, "Async iterator result is not an object");
                return Undefined;
            }
            iterator = asyncIter;
        }
        else
        {
            // 4. Else,
            //    a. Let syncIteratorMethod be ? GetMethod(O, @@iterator).
            var syncIteratorMethod = obj.GetMethod(GlobalSymbolRegistry.Iterator);

            if (syncIteratorMethod is not null)
            {
                // b. If syncIteratorMethod is not undefined, then
                //    i. Let syncIterator be ? Call(syncIteratorMethod, O).
                var syncResult = syncIteratorMethod.Call(obj);
                if (syncResult is not ObjectInstance syncIter)
                {
                    Throw.TypeError(_realm, "Iterator result is not an object");
                    return Undefined;
                }

                // ii. Return ! CreateAsyncFromSyncIterator(syncIterator).
                var syncIteratorInstance = new IteratorInstance.ObjectIterator(syncIter);
                return new AsyncFromSyncIterator(_engine, syncIteratorInstance);
            }

            // c. Let iteratorRecord be GetIteratorDirect(O) - use object directly.
            iterator = obj;
        }

        // GetIteratorFlattenable's last steps: read `next` off the iterator once, for the record the wrapper steps. This
        // precedes OrdinaryHasInstance, which a Proxy's getPrototypeOf trap sees, and happens even when the iterator is
        // answered itself (sebastienros/jint#4419). A `next` that is not callable is not rejected here, although
        // the proposal's GetIteratorFlattenable says so: like GetIteratorDirect (tc39/ecma262#274) and core-js,
        // the TypeError comes from the first step's call.
        var iteratorRecord = new IteratorInstance.ObjectIterator(iterator);

        // 5. Let hasInstance be ? OrdinaryHasInstance(%AsyncIterator%, iterator).
        var hasInstance = _engine.Intrinsics.AsyncIterator.OrdinaryHasInstance(iterator);

        // 6. If hasInstance is true, return iterator.
        if (TypeConverter.ToBoolean(hasInstance))
        {
            return iterator;
        }

        // 7. Let wrapper be WrapForValidAsyncIterator
        var wrapper = new WrapForValidAsyncIterator(_engine, iteratorRecord);
        return wrapper;
    }
}

/// <summary>
/// Wrapper instance for AsyncIterator.from when the input is not already an AsyncIterator instance.
/// </summary>
internal sealed class WrapForValidAsyncIterator : ObjectInstance
{
    internal readonly IteratorInstance.ObjectIterator Iterated;

    public WrapForValidAsyncIterator(Engine engine, IteratorInstance.ObjectIterator iterated) : base(engine)
    {
        Iterated = iterated;
        _prototype = engine.Realm.Intrinsics.WrapForValidAsyncIteratorPrototype;
    }
}

/// <summary>
/// https://tc39.es/ecma262/#sec-%wrapforvalidasynciteratorprototype%-object
/// </summary>
[JsObject(UseShape = true)]
internal sealed partial class WrapForValidAsyncIteratorPrototype : Prototype
{
    internal WrapForValidAsyncIteratorPrototype(
        Engine engine,
        Realm realm,
        AsyncIteratorPrototype asyncIteratorPrototype) : base(engine, realm)
    {
        _prototype = asyncIteratorPrototype;
    }

    protected override void Initialize() => CreateProperties_Generated();

    /// <summary>
    /// https://tc39.es/proposal-async-iterator-helpers/#sec-wrapforvalidasynciteratorprototype.next
    /// IteratorNext on the wrapped record, wrapped in a promise: the call is to the [[NextMethod]] that AsyncIterator.from
    /// read once, never <c>next</c> read again (sebastienros/jint#4419).
    /// </summary>
    [JsFunction]
    private JsValue Next(JsValue thisObject)
    {
        // Wrappers can be chained to any depth, and the method this calls may be that of another one.
        _engine._stackGuard.EnsureNativeStackHeadroom();

        if (thisObject is not WrapForValidAsyncIterator wrapper)
        {
            Throw.TypeError(_realm, "Method WrapForValidAsyncIterator.prototype.next called on incompatible receiver");
            return Undefined;
        }

        var promiseCapability = PromiseConstructor.NewPromiseCapability(_engine, _realm.Intrinsics.Promise);

        Exception? thrown = null;
        try
        {
            // Call(iteratorRecord.[[NextMethod]], iteratorRecord.[[Iterator]])
            var result = wrapper.Iterated.CallNextMethod();

            // Normalize the result to a promise
            var resultPromise = (JsPromise) _realm.Intrinsics.Promise.PromiseResolve(result);

            // Chain to extract the iterator result
            var onFulfilled = new ClrFunction(_engine, "", (_, args) =>
            {
                var iterResult = args.At(0);
                if (iterResult is not ObjectInstance iterResultObj)
                {
                    throw new JavaScriptException(_realm.Intrinsics.TypeError.Construct("Iterator result is not an object"));
                }
                return iterResultObj;
            }, 1, PropertyFlag.Configurable);

            PromiseOperations.PerformPromiseThen(_engine, resultPromise, onFulfilled, Undefined, promiseCapability);
        }
        catch (Exception ex) when (ThrowCompletion.Is(ex, ref thrown))
        {
            promiseCapability.Reject(ThrowCompletion.ValueOf(thrown, _realm));
        }

        return promiseCapability.PromiseInstance;
    }

    /// <summary>
    /// %WrapForValidAsyncIteratorPrototype%.return()
    /// </summary>
    [JsFunction]
    private JsValue Return(JsValue thisObject)
    {
        // Wrappers can be chained to any depth, and the method this calls may be that of another one.
        _engine._stackGuard.EnsureNativeStackHeadroom();

        if (thisObject is not WrapForValidAsyncIterator wrapper)
        {
            Throw.TypeError(_realm, "Method WrapForValidAsyncIterator.prototype.return called on incompatible receiver");
            return Undefined;
        }

        var promiseCapability = PromiseConstructor.NewPromiseCapability(_engine, _realm.Intrinsics.Promise);

        Exception? thrown = null;
        try
        {
            var iterator = wrapper.Iterated.Instance;
            var returnMethod = iterator.GetMethod(CommonProperties.Return);

            if (returnMethod is null)
            {
                // Return a resolved promise with {value: undefined, done: true}
                var doneResult = IteratorResult.CreateValueIteratorPosition(_engine, Undefined, JsBoolean.True);
                promiseCapability.Resolve(doneResult);
            }
            else
            {
                var result = returnMethod.Call(iterator, Arguments.Empty);

                // Normalize the result to a promise
                var resultPromise = (JsPromise) _realm.Intrinsics.Promise.PromiseResolve(result);

                var onFulfilled = new ClrFunction(_engine, "", (_, args) =>
                {
                    var iterResult = args.At(0);
                    if (iterResult is not ObjectInstance iterResultObj)
                    {
                        throw new JavaScriptException(_realm.Intrinsics.TypeError.Construct("Iterator result is not an object"));
                    }
                    return iterResultObj;
                }, 1, PropertyFlag.Configurable);

                PromiseOperations.PerformPromiseThen(_engine, resultPromise, onFulfilled, Undefined, promiseCapability);
            }
        }
        catch (Exception ex) when (ThrowCompletion.Is(ex, ref thrown))
        {
            promiseCapability.Reject(ThrowCompletion.ValueOf(thrown, _realm));
        }

        return promiseCapability.PromiseInstance;
    }
}
