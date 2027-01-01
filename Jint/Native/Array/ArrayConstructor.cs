#pragma warning disable CA1859 // Use concrete types when possible for improved performance -- most of constructor methods return JsValue

using System.Collections;
using System.Runtime.CompilerServices;
using Jint.Native.Function;
using Jint.Native.Generator;
using Jint.Native.Iterator;
using Jint.Native.Object;
using Jint.Native.Promise;
using Jint.Native.Symbol;
using Jint.Pooling;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;

namespace Jint.Native.Array;

[JsObject(UseShape = true)]
public sealed partial class ArrayConstructor : Constructor
{
    private const int ConstraintCheckInterval = Engine.ConstraintCheckInterval;

    private static readonly JsString _functionName = new JsString("Array");

    internal ArrayConstructor(
        Engine engine,
        Realm realm,
        FunctionPrototype functionPrototype,
        ObjectPrototype objectPrototype)
        : base(engine, realm, _functionName)
    {
        _prototype = functionPrototype;
        PrototypeObject = new ArrayPrototype(engine, realm, this, objectPrototype);
        _length = new PropertyDescriptor(1, PropertyFlag.Configurable);
        _prototypeDescriptor = new PropertyDescriptor(PrototypeObject, PropertyFlag.AllForbidden);
    }

    public ArrayPrototype PrototypeObject { get; }

    protected override void Initialize()
    {
        CreateProperties_Generated();
        CreateSymbols_Generated();
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-array.from
    /// </summary>
    [JsFunction(Length = 1)]
    private JsValue From(JsValue thisObject, JsCallArguments arguments)
    {
        var items = arguments.At(0);
        var mapFunction = arguments.At(1);
        var callable = !mapFunction.IsUndefined() ? GetCallable(mapFunction) : null;
        var thisArg = arguments.At(2);

        if (items.IsNullOrUndefined())
        {
            Throw.TypeError(_realm, "Cannot convert undefined or null to object");
        }

        var usingIterator = GetMethod(_realm, items, GlobalSymbolRegistry.Iterator);
        if (usingIterator is not null)
        {
            // Step 5.a: IsConstructor(C), which is a question about the [[Construct]] slot, not about the CLR
            // interface the implementing type declares -- an arrow function, a generator, an async function, a
            // method with a [[HomeObject]] and a bound function over a non-constructor all implement
            // IConstructor and are all rejected by IsConstructor. Fall back to ArrayCreate for those.
            if (!ReferenceEquals(this, thisObject) && thisObject.IsConstructor)
            {
                var instance = ((IConstructor) thisObject).Construct([], thisObject);
                var iterator = items.GetIterator(_realm, method: usingIterator);
                var protocol = new ArrayProtocol(_engine, thisArg, instance, iterator, callable);
                protocol.Execute();
                return instance;
            }

            return ConstructFromIterator(items, usingIterator, callable, thisArg);
        }

        if (items is IObjectWrapper { Target: IEnumerable enumerable })
        {
            return ConstructArrayFromIEnumerable(enumerable);
        }

        var source = ArrayOperations.For(_realm, items, forWrite: false);
        return ConstructArrayFromArrayLike(thisObject, source, callable, thisArg);
    }

    /// <summary>
    /// Iterator branch of Array.from for the plain-array result: accumulates into a pooled
    /// builder and materializes an exact-size dense array instead of per-item
    /// CreateDataPropertyOrThrow writes. The loop structure mirrors
    /// <see cref="IteratorProtocol.Execute"/>, including closing the iterator on the mapper's
    /// own abrupt completion (never the step's); materialization happens after the loop so a
    /// length-related throw does not trigger an extra iterator close.
    /// </summary>
    private JsArray ConstructFromIterator(JsValue items, ICallable usingIterator, ICallable? callable, JsValue thisArg)
    {
        var iterator = items.GetIterator(_realm, method: usingIterator);

        var builder = new JsValueListBuilder(16);
        var invoker = callable is not null ? CallbackInvoker.Rent(_engine, callable, 2) : default;

        // The list grows with what the source yields, so the limit is checked as it grows and the iterator is closed
        // when it is passed, rather than after the source has been drained (sebastienros/jint#4520).
        var maxLength = _engine.Options.Constraints.MaxArraySize;
        Exception? interruption = null;
        try
        {
            var iterations = 0;
            long index = -1;
            while (iterator.TryIteratorStepValue(out var jsValue))
            {
                if (++iterations % ConstraintCheckInterval == 0)
                {
                    _engine.Constraints.Check();
                }

                index++;

                if ((uint) builder.Length >= maxLength)
                {
                    ArrayInstance.ThrowMaximumArraySizeReachedException(_engine, (ulong) builder.Length + 1);
                }

                if (callable is not null)
                {
                    jsValue = invoker.Call(thisArg, jsValue, index);
                }

                builder.Add(jsValue);
            }

            return ConstructFromBuilder(ref builder);
        }
        catch (Exception e) when (Interruption.Note(e, out interruption))
        {
            throw;
        }
        finally
        {
            builder.Dispose();
            invoker.Return();

            // Only the mapper is the caller's own abrupt completion; a failure inside the step
            // has set the record's [[Done]] and must propagate unclosed (IteratorStepValue).
            iterator.CloseIfNotDone(CompletionType.Throw, interruption);
        }
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-array.fromasync
    /// </summary>
    [JsFunction(Length = 1)]
    private JsValue FromAsync(JsValue thisObject, JsCallArguments arguments)
    {
        var asyncItems = arguments.At(0);
        var mapfn = arguments.At(1);
        var thisArg = arguments.At(2);

        // 1. Let C be the this value.
        var c = thisObject;

        // 2. Let promiseCapability be ! NewPromiseCapability(%Promise%).
        var promiseCapability = PromiseConstructor.NewPromiseCapability(_engine, _realm.Intrinsics.Promise);

        // 3. Let fromAsyncClosure be a new Abstract Closure with no parameters that captures C, mapfn, and thisArg
        //    and performs the following steps when called:
        // 4. Perform ! Call(fromAsyncClosure, undefined).
        // The closure is called synchronously per spec (step 4)
        FromAsyncClosure(c, asyncItems, mapfn, thisArg, promiseCapability);

        // 5. Return promiseCapability.[[Promise]].
        return promiseCapability.PromiseInstance;
    }

    private void FromAsyncClosure(JsValue c, JsValue asyncItems, JsValue mapfn, JsValue thisArg, PromiseCapability promiseCapability)
    {
        Exception? thrown = null;
        try
        {
            FromAsyncClosureImpl(c, asyncItems, mapfn, thisArg, promiseCapability);
        }
        catch (Exception e) when (ThrowCompletion.Is(e, ref thrown))
        {
            promiseCapability.Reject(ThrowCompletion.ValueOf(thrown, _realm));
        }
    }

    private void FromAsyncClosureImpl(JsValue c, JsValue asyncItems, JsValue mapfn, JsValue thisArg, PromiseCapability promiseCapability)
    {
        // a. If mapfn is undefined, let mapping be false.
        // b. Else,
        //    i. If IsCallable(mapfn) is false, throw a TypeError exception.
        //    ii. Let mapping be true.
        ICallable? callable = null;
        if (!mapfn.IsUndefined())
        {
            if (mapfn is not ICallable mapCallable)
            {
                Throw.TypeError(_realm, "mapfn is not a function");
                return;
            }
            callable = mapCallable;
        }

        // c. Let usingAsyncIterator be ? GetMethod(asyncItems, @@asyncIterator).
        if (asyncItems.IsNullOrUndefined())
        {
            Throw.TypeError(_realm, "Cannot convert undefined or null to object");
            return;
        }

        var usingAsyncIterator = GetMethod(_realm, asyncItems, GlobalSymbolRegistry.AsyncIterator);

        // d. If usingAsyncIterator is undefined, then
        //    i. Let usingSyncIterator be ? GetMethod(asyncItems, @@iterator).
        ICallable? usingSyncIterator = null;
        if (usingAsyncIterator is null)
        {
            usingSyncIterator = GetMethod(_realm, asyncItems, GlobalSymbolRegistry.Iterator);
        }

        // e. If usingAsyncIterator is not undefined or usingSyncIterator is not undefined, then
        if (usingAsyncIterator is not null || usingSyncIterator is not null)
        {
            FromAsyncWithIterator(c, asyncItems, callable, thisArg, promiseCapability, usingAsyncIterator, usingSyncIterator);
        }
        else
        {
            // f. Else,
            //    i. NOTE: asyncItems is neither an AsyncIterable nor an Iterable so assume it is an array-like object.
            FromAsyncWithArrayLike(c, asyncItems, callable, thisArg, promiseCapability);
        }
    }

    private void FromAsyncWithIterator(
        JsValue c,
        JsValue asyncItems,
        ICallable? callable,
        JsValue thisArg,
        PromiseCapability promiseCapability,
        ICallable? usingAsyncIterator,
        ICallable? usingSyncIterator)
    {
        // The iterator record comes first, https://tc39.es/ecma262/#sec-array.fromasync: ? GetIteratorFromMethod
        // (or CreateAsyncFromSyncIterator around it), and only then does the result get constructed, so a throwing
        // or non-object iterator method never reaches the constructor.
        // The loop calls the record's [[NextMethod]], which GetIteratorFromMethod read once, and never reads `next`
        // again (sebastienros/jint#4410).
        IteratorInstance iterator;
        if (usingAsyncIterator is not null)
        {
            // Use async iterator directly - GetIterator with Async hint handles the wrapping
            iterator = asyncItems.GetIterator(_realm, GeneratorKind.Async, usingAsyncIterator).Iterator;
        }
        else
        {
            // CreateAsyncFromSyncIterator, https://tc39.es/ecma262/#sec-createasyncfromsynciterator: the record around
            // the wrapper, whose [[NextMethod]] is the wrapper's own `next`.
            var syncIterator = asyncItems.GetIterator(_realm, GeneratorKind.Sync, usingSyncIterator!);
            iterator = new IteratorInstance.ObjectIterator(new AsyncFromSyncIterator(_engine, syncIterator.Iterator));
        }

        // If iteratorRecord is not undefined: If IsConstructor(C), let A be ? Construct(C), else ! ArrayCreate(0).
        ObjectInstance instance;
        if (!ReferenceEquals(this, c) && c.IsConstructor)
        {
            instance = ((IConstructor) c).Construct([], c);
        }
        else
        {
            instance = ArrayCreate(0);
        }

        var target = ArrayOperations.For(instance, forWrite: true);
        FromAsyncIteratorLoop(iterator, target, callable, thisArg, promiseCapability, 0);
    }

    private static void AsyncIteratorClose(Engine engine, IteratorInstance iteratorRecord)
    {
        try
        {
            try
            {
                var iterator = iteratorRecord.Instance;
                var returnMethod = iterator.GetMethod(CommonProperties.Return);
                returnMethod?.Call(iterator, Arguments.Empty);
            }
            finally
            {
                // A CLR collection's iterator the record holds - itself, or behind the CreateAsyncFromSyncIterator wrapper
                // - disposes its host enumerator in its native close, as a for await loop's close does: in place of a
                // missing `return` (AsyncIteratorClose step 4.b, https://tc39.es/ecma262/#sec-asynciteratorclose;
                // sebastienros/jint#4410), and after one, since nothing here awaits what it answered (sebastienros/jint#4406).
                iteratorRecord.CloseNativeStateAfterReturn(CompletionType.Throw);
            }
        }
        catch (Exception e) when (!Throw.MustPropagateHostException(e))
        {
            // Every caller closes with a throw completion, which wins over what the close raises (AsyncIteratorClose
            // step 5) - but never over an exception that ends the run, a constraint that tripped inside `return` among
            // them, which the filter lets through.
        }
    }

    private void FromAsyncIteratorLoop(
        IteratorInstance iterator,
        ArrayOperations target,
        ICallable? callable,
        JsValue thisArg,
        PromiseCapability promiseCapability,
        ulong k)
    {
        Exception? thrown = null;
        try
        {
            // Call(iteratorRecord.[[NextMethod]], iteratorRecord.[[Iterator]])
            var next = iterator.CallNextMethodForAwait();

            // The result should be a promise (or wrap it in one)
            var promiseResolve = _realm.Intrinsics.Promise.PromiseResolve(next);

            var capturedK = k;
            PromiseOperations.UponPromise(_engine, (JsPromise) promiseResolve, iterResult =>
            {
                if (iterResult is not ObjectInstance iterResultObj)
                {
                    promiseCapability.Reject(_realm.Intrinsics.TypeError.Construct("Iterator result is not an object"));
                    return;
                }

                // ? IteratorComplete(nextResult) and ? IteratorValue(nextResult): a getter that throws rejects the result
                // and leaves the source open. This runs in a promise job, where nothing further out would reject it.
                bool done;
                JsValue value;
                Exception? thrown = null;
                try
                {
                    done = TypeConverter.ToBoolean(iterResultObj.Get(CommonProperties.Done));
                    value = iterResultObj.Get(CommonProperties.Value);
                }
                catch (Exception e) when (ThrowCompletion.Is(e, ref thrown))
                {
                    promiseCapability.Reject(ThrowCompletion.ValueOf(thrown, _realm));
                    return;
                }

                if (done)
                {
                    // Iteration complete - Set(A, "length", k, true)
                    Exception? thrownInside = null;
                    try
                    {
                        target.SetLength(capturedK);
                        promiseCapability.Resolve(target.Target);
                    }
                    catch (Exception e) when (ThrowCompletion.Is(e, ref thrownInside))
                    {
                        promiseCapability.Reject(ThrowCompletion.ValueOf(thrownInside, _realm));
                    }
                    return;
                }

                ProcessAsyncIteratorValue(value, target, callable, thisArg, promiseCapability, capturedK, iterator,
                    () => FromAsyncIteratorLoop(iterator, target, callable, thisArg, promiseCapability, capturedK + 1));
            },
            reason => promiseCapability.Reject(reason),
            promiseCapability);
        }
        catch (Exception e) when (ThrowCompletion.Is(e, ref thrown))
        {
            promiseCapability.Reject(ThrowCompletion.ValueOf(thrown, _realm));
        }
    }

    /// <summary>
    /// One element of https://tc39.es/proposal-array-from-async/#sec-array.fromAsync step 3.e's repeat loop.
    /// </summary>
    /// <remarks>
    /// <c>continueLoop</c> is the next turn of that loop, and is invoked directly rather than through a job
    /// of its own: the loop's only job boundaries are its Awaits, so an extra hop would sever the algorithm
    /// across jobs the specification does not have. It cannot recurse, because the next turn's own Await
    /// ends in a <c>PerformPromiseThen</c>, which queues rather than calls.
    /// </remarks>
    private void ProcessAsyncIteratorValue(
        JsValue value,
        ArrayOperations target,
        ICallable? callable,
        JsValue thisArg,
        PromiseCapability promiseCapability,
        ulong k,
        IteratorInstance iterator,
        Action continueLoop)
    {
        if (callable is not null)
        {
            // When mapping, await the value first, then apply mapfn
            JsValue valuePromise;
            Exception? thrown = null;
            try
            {
                valuePromise = _realm.Intrinsics.Promise.PromiseResolve(value);
            }
            catch (Exception e) when (ThrowCompletion.Is(e, ref thrown))
            {
                // The Await's PromiseResolve reading a promise's constructor threw: IfAbruptCloseAsyncIterator.
                AsyncIteratorClose(_engine, iterator);
                promiseCapability.Reject(ThrowCompletion.ValueOf(thrown, _realm));
                return;
            }

            PromiseOperations.UponPromise(_engine, (JsPromise) valuePromise,
                resolvedValue => ProcessMappedValue(resolvedValue, target, callable, thisArg, promiseCapability, k, continueLoop, iterator),
                reason =>
                {
                    AsyncIteratorClose(_engine, iterator);
                    promiseCapability.Reject(reason);
                },
                promiseCapability);
        }
        else
        {
            // Per spec 3.j.ii.8: when mapping is false, mappedValue = nextValue (no await)
            ProcessMappedValue(value, target, callable, thisArg, promiseCapability, k, continueLoop, iterator);
        }
    }

    private void ProcessMappedValue(
        JsValue value,
        ArrayOperations target,
        ICallable? callable,
        JsValue thisArg,
        PromiseCapability promiseCapability,
        ulong k,
        Action continueLoop,
        IteratorInstance? iterator = null)
    {
        Exception? thrown = null;
        try
        {
            if (callable is not null)
            {
                // Apply mapfn - IfAbruptCloseAsyncIterator
                JsValue mappedValue;
                Exception? thrownInside = null;
                try
                {
                    mappedValue = callable.Call(thisArg, value, k);
                }
                catch (Exception e) when (ThrowCompletion.Is(e, ref thrownInside))
                {
                    if (iterator is not null) AsyncIteratorClose(_engine, iterator);
                    promiseCapability.Reject(ThrowCompletion.ValueOf(thrownInside, _realm));
                    return;
                }

                // Await the mapped value
                var mappedPromise = _realm.Intrinsics.Promise.PromiseResolve(mappedValue);

                var capturedIterator = iterator;
                PromiseOperations.UponPromise(_engine, (JsPromise) mappedPromise, resolvedMapped =>
                {
                    Exception? thrownInside = null;
                    try
                    {
                        target.CreateDataPropertyOrThrow(k, resolvedMapped);
                    }
                    catch (Exception e2) when (ThrowCompletion.Is(e2, ref thrownInside))
                    {
                        if (capturedIterator is not null) AsyncIteratorClose(_engine, capturedIterator);
                        promiseCapability.Reject(ThrowCompletion.ValueOf(thrownInside, _realm));
                        return;
                    }

                    continueLoop();
                },
                reason =>
                {
                    if (capturedIterator is not null) AsyncIteratorClose(_engine, capturedIterator);
                    promiseCapability.Reject(reason);
                },
                promiseCapability);
            }
            else
            {
                Exception? thrownInside = null;
                try
                {
                    target.CreateDataPropertyOrThrow(k, value);
                }
                catch (Exception e) when (ThrowCompletion.Is(e, ref thrownInside))
                {
                    if (iterator is not null) AsyncIteratorClose(_engine, iterator);
                    promiseCapability.Reject(ThrowCompletion.ValueOf(thrownInside, _realm));
                    return;
                }

                continueLoop();
            }
        }
        catch (Exception e) when (ThrowCompletion.Is(e, ref thrown))
        {
            if (iterator is not null) AsyncIteratorClose(_engine, iterator);
            promiseCapability.Reject(ThrowCompletion.ValueOf(thrown, _realm));
        }
    }

    private void FromAsyncWithArrayLike(
        JsValue c,
        JsValue asyncItems,
        ICallable? callable,
        JsValue thisArg,
        PromiseCapability promiseCapability)
    {
        Exception? thrown = null;
        try
        {
            // ii. Let arrayLike be ! ToObject(asyncItems).
            var arrayLike = TypeConverter.ToObject(_realm, asyncItems);

            // iii. Let len be ? LengthOfArrayLike(arrayLike).
            var longLen = arrayLike.LengthOfArrayLike();

            // iv. If IsConstructor(C) is true, then
            //     1. Let A be ? Construct(C, « 𝔽(len) »).
            // v. Else,
            //     1. Let A be ? ArrayCreate(len).
            ObjectInstance a;
            if (!ReferenceEquals(c, this) && c.IsConstructor)
            {
                a = ((IConstructor) c).Construct([(JsNumber) longLen], c);
            }
            else
            {
                // ArrayCreate step 1: If length > 2^32 - 1, throw a RangeError
                if (longLen > ArrayOperations.MaxArrayLength)
                {
                    Throw.RangeError(_realm, "Invalid array length");
                    return;
                }

                a = ArrayCreate((uint) longLen);
            }

            var len = longLen;

            var target = ArrayOperations.For(a, forWrite: true);
            FromAsyncArrayLikeLoop(arrayLike, target, callable, thisArg, promiseCapability, 0, len);
        }
        catch (Exception e) when (ThrowCompletion.Is(e, ref thrown))
        {
            promiseCapability.Reject(ThrowCompletion.ValueOf(thrown, _realm));
        }
    }

    private void FromAsyncArrayLikeLoop(
        ObjectInstance arrayLike,
        ArrayOperations target,
        ICallable? callable,
        JsValue thisArg,
        PromiseCapability promiseCapability,
        ulong k,
        ulong len)
    {
        if (k >= len)
        {
            // Done - Set(A, "length", len, true)
            Exception? thrownInside = null;
            try
            {
                target.SetLength(len);
                promiseCapability.Resolve(target.Target);
            }
            catch (Exception e) when (ThrowCompletion.Is(e, ref thrownInside))
            {
                promiseCapability.Reject(ThrowCompletion.ValueOf(thrownInside, _realm));
            }
            return;
        }

        Exception? thrown = null;
        try
        {
            // Get the value at k
            var pk = k;
            var kValue = arrayLike.Get(pk);

            // Await the value
            var valuePromise = _realm.Intrinsics.Promise.PromiseResolve(kValue);

            var capturedK = k;
            PromiseOperations.UponPromise(_engine, (JsPromise) valuePromise,
                resolvedValue => ProcessArrayLikeMappedValue(arrayLike, resolvedValue, target, callable, thisArg, promiseCapability, capturedK, len),
                reason => promiseCapability.Reject(reason),
                promiseCapability);
        }
        catch (Exception e) when (ThrowCompletion.Is(e, ref thrown))
        {
            promiseCapability.Reject(ThrowCompletion.ValueOf(thrown, _realm));
        }
    }

    private void ProcessArrayLikeMappedValue(
        ObjectInstance arrayLike,
        JsValue value,
        ArrayOperations target,
        ICallable? callable,
        JsValue thisArg,
        PromiseCapability promiseCapability,
        ulong k,
        ulong len)
    {
        Exception? thrown = null;
        try
        {
            if (callable is not null)
            {
                // Apply mapfn
                var mappedValue = callable.Call(thisArg, value, k);

                // Await the mapped value
                var mappedPromise = _realm.Intrinsics.Promise.PromiseResolve(mappedValue);

                var capturedK = k;
                PromiseOperations.UponPromise(_engine, (JsPromise) mappedPromise, resolvedMapped =>
                {
                    Exception? thrown = null;
                    try
                    {
                        target.CreateDataPropertyOrThrow(capturedK, resolvedMapped);
                    }
                    catch (Exception e) when (ThrowCompletion.Is(e, ref thrown))
                    {
                        promiseCapability.Reject(ThrowCompletion.ValueOf(thrown, _realm));
                        return;
                    }

                    // The next turn of the repeat loop, in this very job: the loop's job boundaries are its
                    // Awaits and nothing else, and the next turn's own Await keeps this from recursing.
                    FromAsyncArrayLikeLoop(arrayLike, target, callable, thisArg, promiseCapability, capturedK + 1, len);
                },
                reason => promiseCapability.Reject(reason),
                promiseCapability);
            }
            else
            {
                target.CreateDataPropertyOrThrow(k, value);
                FromAsyncArrayLikeLoop(arrayLike, target, callable, thisArg, promiseCapability, k + 1, len);
            }
        }
        catch (Exception e) when (ThrowCompletion.Is(e, ref thrown))
        {
            promiseCapability.Reject(ThrowCompletion.ValueOf(thrown, _realm));
        }
    }

    /// <summary>
    /// The array-like branch of https://tc39.es/ecma262/#sec-array.from. The length is read once, before the loop: a
    /// mapper that changes it neither ends the loop earlier nor makes it longer.
    /// </summary>
    private ObjectInstance ConstructArrayFromArrayLike(
        JsValue thisObj,
        ArrayOperations source,
        ICallable? callable,
        JsValue thisArg)
    {
        var length = source.GetLongLength();

        ObjectInstance a;
        // Step 6.b: IsConstructor(C) -- see the note on the iterator branch above.
        if (!ReferenceEquals(thisObj, this) && thisObj.IsConstructor)
        {
            var argumentsList = new JsValue[] { length };
            a = Construct((IConstructor) thisObj, argumentsList);
        }
        else
        {
            a = ArrayCreate(length);
        }

        var invoker = callable is not null ? CallbackInvoker.Rent(_engine, callable, 2) : default;

        var target = ArrayOperations.For(a, forWrite: true);
        for (ulong i = 0; i < length; i++)
        {
            // Check constraints periodically so a huge array-like length cannot run uninterrupted.
            if (i > 0 && i % ConstraintCheckInterval == 0)
            {
                _engine.Constraints.Check();
            }

            var value = source.Get(i);
            if (callable is not null)
            {
                value = invoker.Call(thisArg, value, i);
            }

            target.CreateDataPropertyOrThrow(i, value);
        }

        invoker.Return();

        target.SetLength(length);
        return a;
    }

    private sealed class ArrayProtocol : IteratorProtocol
    {
        private readonly JsValue _thisArg;
        private readonly ArrayOperations _instance;
        private readonly ICallable? _callable;
        private long _index = -1;

        public ArrayProtocol(
            Engine engine,
            JsValue thisArg,
            ObjectInstance instance,
            IteratorRecord iterator,
            ICallable? callable) : base(engine, iterator, 2)
        {
            _thisArg = thisArg;
            _instance = ArrayOperations.For(instance, forWrite: true);
            _callable = callable;
        }

        protected override void ProcessItem(JsValue[] arguments, JsValue currentValue)
        {
            _index++;
            JsValue jsValue;
            if (_callable is not null)
            {
                arguments[0] = currentValue;
                arguments[1] = _index;
                jsValue = _callable.Call(_thisArg, arguments);
            }
            else
            {
                jsValue = currentValue;
            }

            _instance.CreateDataPropertyOrThrow((ulong) _index, jsValue);
        }

        protected override void IterationEnd()
        {
            _instance.SetLength((ulong) (_index + 1));
        }
    }

    [JsFunction]
    private JsValue Of(JsValue thisObject, JsCallArguments arguments)
    {
        var len = arguments.Length;
        ObjectInstance a;
        if (thisObject.IsConstructor)
        {
            a = ((IConstructor) thisObject).Construct([len], thisObject);
        }
        else
        {
            a = _realm.Intrinsics.Array.Construct(len);
        }

        if (a is JsArray ai)
        {
            // faster for real arrays
            for (uint k = 0; k < arguments.Length; k++)
            {
                var kValue = arguments[(int) k];
                ai.SetIndexValue(k, kValue, updateLength: k == arguments.Length - 1);
            }
        }
        else
        {
            // slower version
            for (uint k = 0; k < arguments.Length; k++)
            {
                var kValue = arguments[(int) k];
                var key = JsString.Create(k);
                a.CreateDataPropertyOrThrow(key, kValue);
            }

            a.Set(CommonProperties.Length, len, true);
        }

        return a;
    }

    [JsSymbolAccessor("Species")]
    private static JsValue Species(JsValue thisObject) => thisObject;

    // Leaf for exactly one shape of argument, and framed for every other. IsArray on a revoked Proxy
    // throws a TypeError (JsProxy.IsArray -> AssertNotRevoked), and "argument is not a revoked proxy"
    // is not something a FastCallGuard can express — but "argument is one of our own arrays" is, and
    // it settles the question outright: InternalTypes.Array is set by ArrayInstance's constructors
    // and nothing else, and ArrayInstance seals IsArray() to true. So a guarded call is a flag test
    // and a return, while the answer-is-false calls the guard turns away — including the proxy whose
    // TypeError needs the frame — take the framed path exactly as before.
    [JsFunction(Length = 1, Leaf = true, LeafArg0 = FastCallGuard.Array)]
    private static JsValue IsArray(JsValue thisObject, JsValue o)
    {
        return IsArray(o);
    }

    private static JsValue IsArray(JsValue o)
    {
        if (!(o is ObjectInstance oi))
        {
            return JsBoolean.False;
        }

        return oi.IsArray();
    }

    protected internal override JsValue Call(JsValue thisObject, JsCallArguments arguments)
    {
        return Construct(arguments, this);
    }

    public JsArray Construct(JsCallArguments arguments)
    {
        return (JsArray) Construct(arguments, this);
    }

    public override ObjectInstance Construct(JsCallArguments arguments, JsValue newTarget)
    {
        if (newTarget.IsUndefined())
        {
            newTarget = this;
        }

        var proto = ReferenceEquals(newTarget, this)
            ? PrototypeObject
            : _realm.Intrinsics.Function.GetPrototypeFromConstructor(
                newTarget,
                static intrinsics => intrinsics.Array.PrototypeObject);

        // check if we can figure out good size
        var capacity = arguments.Length > 0 ? (ulong) arguments.Length : 0;
        if (arguments.Length == 1 && arguments[0].IsNumber())
        {
            var number = ((JsNumber) arguments[0])._value;
            ValidateLength(number);
            capacity = (ulong) number;
        }
        return Construct(arguments, capacity, proto);
    }

    public JsArray Construct(int capacity)
    {
        return Construct([], (uint) capacity);
    }

    public JsArray Construct(uint capacity)
    {
        return Construct([], capacity);
    }

    public JsArray Construct(JsCallArguments arguments, uint capacity)
    {
        return Construct(arguments, capacity, PrototypeObject);
    }

    private JsArray Construct(JsCallArguments arguments, ulong capacity, ObjectInstance prototypeObject)
    {
        JsArray instance;
        if (arguments.Length == 1)
        {
            switch (arguments[0])
            {
                case JsNumber number:
                    ValidateLength(number._value);
                    // `new Array(N)` is a length declaration; the slots are notionally sparse
                    // and may never be written. Use the lazy variant so we don't allocate a
                    // JsValue?[N] backing array up front (~80 MB on dromaeo-object-array).
                    instance = ArrayCreateLazy((ulong) number._value, prototypeObject);
                    break;
                case IObjectWrapper objectWrapper:
                    instance = objectWrapper.Target is IEnumerable enumerable
                        ? ConstructArrayFromIEnumerable(enumerable)
                        : ArrayCreate(0, prototypeObject);
                    break;
                case JsArray array:
                    // direct copy
                    instance = (JsArray) ConstructArrayFromArrayLike(Undefined, ArrayOperations.For(array, forWrite: false), callable: null, this);
                    break;
                default:
                    instance = ArrayCreate(capacity, prototypeObject);
                    instance.SetLengthValue(JsNumber.PositiveZero);
                    instance.Push(arguments);
                    break;
            }
        }
        else
        {
            instance = ArrayCreate((ulong) arguments.Length, prototypeObject);
            instance.SetLengthValue(JsNumber.PositiveZero);
            if (arguments.Length > 0)
            {
                instance.Push(arguments);
            }
        }

        return instance;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-arraycreate
    /// </summary>
    internal JsArray ArrayCreate(ulong length, ObjectInstance? proto = null)
    {
        if (length > ArrayOperations.MaxArrayLength)
        {
            Throw.RangeError(_realm, "Invalid array length " + length);
        }

        proto ??= PrototypeObject;
        var instance = new JsArray(this, (uint) length, (uint) length)
        {
            _prototype = proto
        };
        return instance;
    }

    /// <summary>
    /// Like <see cref="ArrayCreate"/> but defers backing-array allocation until a slot is
    /// actually written. Use for the user-facing <c>new Array(N)</c> path where the slots
    /// are notionally sparse. Internal callers that immediately fill <paramref name="length"/>
    /// consecutive slots should use <see cref="ArrayCreate"/> so the doubling-growth loop is
    /// amortized over a single up-front allocation.
    /// </summary>
    internal JsArray ArrayCreateLazy(ulong length, ObjectInstance? proto = null)
    {
        if (length > ArrayOperations.MaxArrayLength)
        {
            Throw.RangeError(_realm, "Invalid array length " + length);
        }

        proto ??= PrototypeObject;
        var instance = new JsArray(this, capacity: 0, length: (uint) length)
        {
            _prototype = proto
        };
        return instance;
    }

    private JsArray ConstructArrayFromIEnumerable(IEnumerable enumerable)
    {
        var jsArray = Construct(Arguments.Empty);
        var tempArray = _engine._jsValueArrayPool.RentArray(1);
        // try/finally so the rented pool array is returned even when a periodic Check() throws.
        try
        {
            long count = 0;
            foreach (var item in enumerable)
            {
                // Check constraints periodically so a huge enumerable cannot run uninterrupted.
                if (count > 0 && count % ConstraintCheckInterval == 0)
                {
                    _engine.Constraints.Check();
                }
                count++;

                var jsItem = FromObject(Engine, item);
                tempArray[0] = jsItem;
                _realm.Intrinsics.Array.PrototypeObject.Push(jsArray, tempArray);
            }
        }
        finally
        {
            _engine._jsValueArrayPool.ReturnArray(tempArray);
        }

        return jsArray;
    }

    public JsArray ConstructFast(JsValue[] contents)
    {
        var array = new JsValue[contents.Length];
        System.Array.Copy(contents, array, contents.Length);
        return new JsArray(this, array);
    }

    /// <summary>
    /// Same copy as <see cref="ConstructFast(JsValue[])"/>, but throws <see cref="MemoryLimitExceededException"/> past
    /// <c>MaxArraySize</c>. For built-ins whose element count a script chooses; the public overload stays unchecked.
    /// </summary>
    internal JsArray ConstructFastChecked(JsValue[] contents)
    {
        // The ownership-taking array constructor does not validate its length (see ConstructFromBuilder).
        ValidateElementCount((uint) contents.Length);
        return ConstructFast(contents);
    }

    internal JsArray ConstructFast(List<JsValue> contents)
    {
        // The ownership-taking array constructor does not validate its length (see ConstructFromBuilder).
        ValidateElementCount((uint) contents.Count);

        var array = new JsValue[contents.Count];
        contents.CopyTo(array);
        return new JsArray(this, array);
    }

    /// <summary>
    /// The <c>MaxArraySize</c> check of <c>ArrayCreate</c>, for the constructors that take ownership of (or copy) a
    /// finished element list and so never reach it.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ValidateElementCount(uint length)
    {
        if (length > _engine.Options.Constraints.MaxArraySize)
        {
            ArrayInstance.ThrowMaximumArraySizeReachedException(_engine, length);
        }
    }

    /// <summary>
    /// Materializes accumulated builder contents into a plain array instance via an
    /// exact-size backing array the result takes ownership of. The caller still owns
    /// the builder and is responsible for disposing it.
    /// </summary>
    internal JsArray ConstructFromBuilder(ref JsValueListBuilder builder)
    {
        var length = (uint) builder.Length;

        // The ownership-taking constructor skips capacity validation; the incremental
        // write path enforced MaxArraySize through EnsureCapacity, so keep parity here.
        ValidateElementCount(length);

        if (length <= ArrayInstance.MaxDenseArrayLengthInternal)
        {
            return new JsArray(this, builder.ToArray());
        }

        // The incremental write path would have converted an array this large to sparse
        // backing; preserve that policy by replaying the values into a sparse-backed array.
        var a = ArrayCreate(length);
        for (uint i = 0; i < length; i++)
        {
            if (i > 0 && i % ConstraintCheckInterval == 0)
            {
                _engine.Constraints.Check();
            }

            var value = builder[(int) i];
            if (value is not null)
            {
                a.SetIndexValue(i, value, updateLength: false);
            }
        }

        return a;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-arrayspeciescreate
    /// </summary>
    internal ObjectInstance ArraySpeciesCreate(ObjectInstance originalArray, ulong length)
    {
        var isArray = originalArray.IsArray();
        if (!isArray)
        {
            return ArrayCreate(length);
        }

        var c = originalArray.Get(CommonProperties.Constructor);

        if (c.IsConstructor)
        {
            var thisRealm = _engine.ExecutionContext.Realm;
            var realmC = GetFunctionRealm(c);
            if (!ReferenceEquals(thisRealm, realmC))
            {
                if (ReferenceEquals(c, realmC.Intrinsics.Array))
                {
                    c = Undefined;
                }
            }
        }

        if (c.IsObject())
        {
            c = c.Get(GlobalSymbolRegistry.Species);
            if (c.IsNull())
            {
                c = Undefined;
            }
        }

        if (c.IsUndefined())
        {
            return ArrayCreate(length);
        }

        if (!c.IsConstructor)
        {
            // Not interpolating c: rendering a JsValue runs the full JavaScript ToString algorithm,
            // so a user toString would be called (and could throw) while the error is being built.
            Throw.TypeError(_realm, "The constructor's [Symbol.species] property is not a constructor");
        }

        return ((IConstructor) c).Construct([JsNumber.Create(length)], c);
    }

    internal JsArray CreateArrayFromList<T>(List<T> values) where T : JsValue
    {
        var jsArray = ArrayCreate((uint) values.Count);
        var index = 0;
        for (; index < values.Count; index++)
        {
            var item = values[index];
            jsArray.SetIndexValue((uint) index, item, false);
        }

        jsArray.SetLength((uint) index);
        return jsArray;
    }

    internal JsArray CreateArrayFromList<T>(T[] values) where T : JsValue
    {
        var jsArray = ArrayCreate((uint) values.Length);
        var index = 0;
        for (; index < values.Length; index++)
        {
            var item = values[index];
            jsArray.SetIndexValue((uint) index, item, false);
        }

        jsArray.SetLength((uint) index);
        return jsArray;
    }

    private void ValidateLength(double length)
    {
        if (length < 0 || length > ArrayOperations.MaxArrayLikeLength || ((long) length) != length)
        {
            Throw.RangeError(_realm, "Invalid array length");
        }
    }
}
