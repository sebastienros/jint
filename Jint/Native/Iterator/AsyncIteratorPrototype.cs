using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Jint.Native.Array;
using Jint.Native.Number;
using Jint.Native.Object;
using Jint.Native.Promise;
using Jint.Native.Symbol;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;

namespace Jint.Native.Iterator;

/// <summary>
/// https://tc39.es/ecma262/#sec-asynciteratorprototype
/// </summary>
[JsObject(UseShape = true)]
internal sealed partial class AsyncIteratorPrototype : Prototype
{
    private static readonly JsString AsyncIteratorToStringTag = new("AsyncIterator");

    internal AsyncIteratorPrototype(
        Engine engine,
        Realm realm,
        ObjectInstance objectPrototype) : base(engine, realm)
    {
        _prototype = objectPrototype;
    }

    protected override void Initialize()
    {
        CreateProperties_Generated();
        CreateSymbols_Generated();
    }

    /// <summary>
    /// https://tc39.es/proposal-async-iterator-helpers/#sec-asynciteratorprototype.constructor
    /// </summary>
    [JsAccessor("constructor")]
    private AsyncIteratorConstructor ConstructorGet(JsValue thisObject) => _engine.Intrinsics.AsyncIterator;

    /// <summary>
    /// https://tc39.es/proposal-async-iterator-helpers/#sec-asynciteratorprototype.constructor
    /// </summary>
    [JsAccessor("constructor", AccessorKind.Set)]
    private JsValue ConstructorSet(JsValue thisObject, JsValue value)
    {
        SetterThatIgnoresPrototypeProperties(thisObject, _engine.Intrinsics.AsyncIterator.PrototypeObject, CommonProperties.Constructor, value);
        return Undefined;
    }

    /// <summary>
    /// https://tc39.es/proposal-async-iterator-helpers/#sec-asynciteratorprototype-@@tostringtag
    /// </summary>
    [JsSymbolAccessor("ToStringTag")]
    private static JsString ToStringTagGet(JsValue thisObject) => AsyncIteratorToStringTag;

    /// <summary>
    /// https://tc39.es/proposal-async-iterator-helpers/#sec-asynciteratorprototype-@@tostringtag
    /// </summary>
    [JsSymbolAccessor("ToStringTag", AccessorKind.Set)]
    private JsValue ToStringTagSet(JsValue thisObject, JsValue value)
    {
        SetterThatIgnoresPrototypeProperties(thisObject, _engine.Intrinsics.AsyncIterator.PrototypeObject, GlobalSymbolRegistry.ToStringTag, value);
        return Undefined;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-SetterThatIgnoresPrototypeProperties
    /// </summary>
    private void SetterThatIgnoresPrototypeProperties(JsValue thisValue, ObjectInstance home, JsValue p, JsValue v)
    {
        if (thisValue is not ObjectInstance objectInstance)
        {
            Throw.TypeError(_realm, "Iterator prototype setter called on non-object");
            return;
        }

        if (SameValue(thisValue, home))
        {
            Throw.TypeError(_realm, "Cannot set property on Iterator prototype directly");
            return;
        }

        // step 4's `desc is undefined` is the only thing the descriptor was ever consulted for
        if (!objectInstance.HasOwnProperty(p))
        {
            objectInstance.CreateDataPropertyOrThrow(p, v);
        }
        else
        {
            objectInstance.Set(p, v, throwOnError: true);
        }
    }

    private static IteratorInstance.ObjectIterator GetIteratorDirect(ObjectInstance objectInstance) => new(objectInstance);

    /// <summary>
    /// https://tc39.es/ecma262/#sec-iteratorclose
    /// Close an iterator by calling its return() method directly.
    /// </summary>
    private static void IteratorClose(ObjectInstance obj, CompletionType completionType)
    {
        // See the identical helper on IteratorPrototype: step 4 runs before innerResult is
        // inspected, so neither the GetMethod of step 2 nor the call of step 3.c may replace the
        // error that triggered the close - but an exception that ends the run, a constraint that
        // tripped inside "return", is no such error and propagates (Throw.MustPropagateHostException).
        ICallable? returnMethod;
        try
        {
            returnMethod = obj.GetMethod(CommonProperties.Return);
        }
        catch (Exception e) when (completionType == CompletionType.Throw && !Throw.MustPropagateHostException(e))
        {
            return;
        }

        if (returnMethod is null)
        {
            return;
        }

        try
        {
            returnMethod.Call(obj, Arguments.Empty);
        }
        catch (Exception e) when (completionType == CompletionType.Throw && !Throw.MustPropagateHostException(e))
        {
            // Ignore errors from return when completion is throw
        }
    }

    /// <summary>
    /// Validates thisObject is an ObjectInstance and extracts a callable argument.
    /// Closes the iterator on validation failure.
    /// </summary>
    private ObjectInstance ValidateThisAndGetCallable(JsValue thisObject, JsValue arg, string methodName, out ICallable callable)
    {
        if (thisObject is not ObjectInstance o)
        {
            Throw.TypeError(_realm, $"AsyncIterator.prototype.{methodName} called on non-object");
            callable = null!;
            return null!;
        }

        try
        {
            callable = GetCallable(arg);
        }
        catch
        {
            IteratorClose(o, CompletionType.Throw);
            throw;
        }

        return o;
    }

    /// <summary>
    /// Validates thisObject and extracts a numeric limit argument.
    /// Closes the iterator on validation failure.
    /// </summary>
    private ObjectInstance ValidateThisAndGetLimit(JsValue thisObject, JsValue arg, string methodName, out long limit)
    {
        if (thisObject is not ObjectInstance o)
        {
            Throw.TypeError(_realm, $"AsyncIterator.prototype.{methodName} called on non-object");
            limit = 0;
            return null!;
        }

        double numLimit;
        try
        {
            numLimit = TypeConverter.ToNumber(arg);
        }
        catch
        {
            IteratorClose(o, CompletionType.Throw);
            throw;
        }

        if (double.IsNaN(numLimit))
        {
            IteratorClose(o, CompletionType.Throw);
            Throw.RangeError(_realm, "NaN must be positive");
            limit = 0;
            return null!;
        }

        // Kept in lockstep with the synchronous Iterator.prototype.take/drop: a finite limit above
        // 2**53 - 1 is a RangeError, while Infinity stays valid as an unbounded limit. test262 has
        // no AsyncIterator directory, so nothing upstream pins this - the two validators agreeing does.
        if (double.IsFinite(numLimit) && numLimit > NumberConstructor.MaxSafeInteger)
        {
            IteratorClose(o, CompletionType.Throw);
            Throw.RangeError(_realm, $"{TypeConverter.ToString(numLimit)} exceeds the maximum safe integer");
            limit = 0;
            return null!;
        }

        var integerLimit = TypeConverter.ToIntegerOrInfinity(numLimit);

        if (integerLimit < 0)
        {
            IteratorClose(o, CompletionType.Throw);
            Throw.RangeError(_realm, $"{TypeConverter.ToString(integerLimit)} must be positive");
            limit = 0;
            return null!;
        }

        limit = double.IsPositiveInfinity(integerLimit) ? long.MaxValue : (long) integerLimit;
        return o;
    }

    // ---- Shared async iteration infrastructure ----

    /// <summary>
    /// A consuming method's <c>Await(? IteratorNext(iterated))</c>: calls the [[NextMethod]] that GetIteratorDirect read
    /// once (https://tc39.es/ecma262/#sec-getiteratordirect), never <c>next</c> read again (sebastienros/jint#4419), and
    /// normalizes the result as a promise. Returns null and rejects the capability on failure: a host exception from the
    /// step, such as a CLR collection's <c>MoveNext</c>, included, when the engine's interop exception handler converts
    /// it (<see cref="IteratorInstance.TryConvertHostException"/>). A later step runs inside a promise reaction, whose
    /// conversion would reach no one and leave the promise pending (sebastienros/jint#4500). Declined by the handler, it
    /// propagates as it is.
    /// </summary>
    private JsPromise? CallIteratorNext(IteratorInstance.ObjectIterator iterated, PromiseCapability promiseCapability)
    {
        try
        {
            var result = iterated.CallNextMethod();
            return (JsPromise) _engine.Realm.Intrinsics.Promise.PromiseResolve(result);
        }
        catch (Exception ex) when (ThrowCompletion.Is(ex))
        {
            promiseCapability.Reject(ThrowCompletion.ValueOf(ex, _realm));
            return null;
        }
        catch (Exception e) when (!Throw.MustPropagateHostException(e))
        {
            if (!IteratorInstance.TryConvertHostException(_engine, e, out var error))
            {
                throw;
            }

            promiseCapability.Reject(error);
            return null;
        }
    }

    /// <summary>
    /// Shared async iteration loop. Calls next() on the iterator, extracts done/value,
    /// and invokes the callback for each value. The callback handles method-specific logic
    /// and calls continueLoop() to iterate further, or resolves/rejects the capability to finish.
    /// </summary>
    private void AsyncIterateLoop(
        IteratorInstance.ObjectIterator iterated,
        PromiseCapability promiseCapability,
        Action<JsValue, PromiseCapability> onDone,
        Action<JsValue, int, PromiseCapability> onValue,
        int counter = 0)
    {
        var nextPromise = CallIteratorNext(iterated, promiseCapability);
        if (nextPromise is null)
        {
            return; // Already rejected
        }

        var capturedCounter = counter;

        var onFulfilled = ClrFunction.CreateBuiltIn(_engine, "", (_, args) =>
        {
            try
            {
                var iterResult = args.At(0);
                if (iterResult is not ObjectInstance iterResultObj)
                {
                    promiseCapability.Reject(_engine.Realm.Intrinsics.TypeError.Construct("Iterator result is not an object"));
                    return Undefined;
                }

                var done = TypeConverter.ToBoolean(iterResultObj.Get(CommonProperties.Done));
                if (done)
                {
                    onDone(Undefined, promiseCapability);
                    return Undefined;
                }

                var value = iterResultObj.Get(CommonProperties.Value);
                onValue(value, capturedCounter, promiseCapability);
                return Undefined;
            }
            catch (Exception ex) when (ThrowCompletion.Is(ex))
            {
                promiseCapability.Reject(ThrowCompletion.ValueOf(ex, _realm));
                return Undefined;
            }
        }, 1, PropertyFlag.Configurable);

        var onRejected = ClrFunction.CreateBuiltIn(_engine, "", (_, args) =>
        {
            promiseCapability.Reject(args.At(0));
            return Undefined;
        }, 1, PropertyFlag.Configurable);

        PromiseOperations.PerformPromiseThen(_engine, nextPromise, new StepFunctionsContinuation(onFulfilled, onRejected, promiseCapability));
    }

    /// <summary>
    /// Chains on a promise result from a callback (predicate/reducer/procedure), then invokes
    /// the handler with the resolved value. A rejection is IfAbruptCloseAsyncIterator
    /// (https://tc39.es/proposal-async-iterator-helpers/#sec-ifabruptcloseasynciterator): the iterator is closed with the
    /// throw completion, and the capability rejects once what <c>return</c> answered has settled.
    /// </summary>
    private void ChainCallbackResult(
        IteratorInstance.ObjectIterator iterated,
        JsValue callbackResult,
        PromiseCapability promiseCapability,
        Action<JsValue> onResolved)
    {
        var resultPromise = (JsPromise) _engine.Realm.Intrinsics.Promise.PromiseResolve(callbackResult);

        var onFulfilled = ClrFunction.CreateBuiltIn(_engine, "", (_, innerArgs) =>
        {
            onResolved(innerArgs.At(0));
            return Undefined;
        }, 1, PropertyFlag.Configurable);

        var onRejected = ClrFunction.CreateBuiltIn(_engine, "", (_, innerArgs) =>
        {
            iterated.AsyncIteratorClose(CompletionType.Throw, innerArgs.At(0), promiseCapability);
            return Undefined;
        }, 1, PropertyFlag.Configurable);

        PromiseOperations.PerformPromiseThen(_engine, resultPromise, new StepFunctionsContinuation(onFulfilled, onRejected, promiseCapability));
    }

    // ---- Symbol methods ----

    /// <summary>
    /// https://tc39.es/ecma262/#sec-asynciteratorprototype-asynciterator
    /// </summary>
    [JsSymbolFunction("AsyncIterator", Length = 0, Flags = PropertyFlag.Configurable | PropertyFlag.Writable)]
    private static JsValue AsyncIterator(JsValue thisObject) => thisObject;

    /// <summary>
    /// https://tc39.es/ecma262/#sec-%asynciteratorprototype%-%symbol.asyncdispose%
    /// </summary>
    [JsSymbolFunction("AsyncDispose", Length = 0, Flags = PropertyFlag.Configurable | PropertyFlag.Writable)]
    private JsValue AsyncDispose(JsValue thisObject)
    {
        var o = thisObject;
        var promiseCapability = PromiseConstructor.NewPromiseCapability(_engine, _engine.Realm.Intrinsics.Promise);

        ICallable? returnMethod;
        try
        {
            returnMethod = o.IsObject() ? o.AsObject().GetMethod(CommonProperties.Return) : null;
        }
        catch (Exception ex) when (ThrowCompletion.Is(ex))
        {
            promiseCapability.Reject(ThrowCompletion.ValueOf(ex, _realm));
            return promiseCapability.PromiseInstance;
        }

        if (returnMethod is null)
        {
            promiseCapability.Resolve(Undefined);
        }
        else
        {
            JsValue result;
            try
            {
                // step 6.a: Call(return, O, « ») — the spec forwards no arguments to return.
                result = returnMethod.Call(o, Arguments.Empty);
            }
            catch (Exception ex) when (ThrowCompletion.Is(ex))
            {
                promiseCapability.Reject(ThrowCompletion.ValueOf(ex, _realm));
                return promiseCapability.PromiseInstance;
            }

            JsPromise resultWrapper;
            try
            {
                resultWrapper = (JsPromise) _engine.Realm.Intrinsics.Promise.PromiseResolve(result);
            }
            catch (Exception ex) when (ThrowCompletion.Is(ex))
            {
                promiseCapability.Reject(ThrowCompletion.ValueOf(ex, _realm));
                return promiseCapability.PromiseInstance;
            }

            var onFulfilled = ClrFunction.CreateBuiltIn(_engine, "", (_, _) => Undefined, 1, PropertyFlag.Configurable);
            PromiseOperations.PerformPromiseThen(_engine, resultWrapper, onFulfilled, null!, promiseCapability);
        }

        return promiseCapability.PromiseInstance;
    }

    // ---- Helper-returning methods ----

    [JsFunction]
    private AsyncMapIterator Map(JsValue thisObject, JsValue mapperArg)
    {
        var o = ValidateThisAndGetCallable(thisObject, mapperArg, "map", out var mapper);
        return new AsyncMapIterator(_engine, GetIteratorDirect(o), mapper);
    }

    [JsFunction]
    private AsyncFilterIterator Filter(JsValue thisObject, JsValue predicateArg)
    {
        var o = ValidateThisAndGetCallable(thisObject, predicateArg, "filter", out var predicate);
        return new AsyncFilterIterator(_engine, GetIteratorDirect(o), predicate);
    }

    [JsFunction]
    private AsyncTakeIterator Take(JsValue thisObject, JsValue limitArg)
    {
        var o = ValidateThisAndGetLimit(thisObject, limitArg, "take", out var limit);
        return new AsyncTakeIterator(_engine, GetIteratorDirect(o), limit);
    }

    [JsFunction]
    private AsyncDropIterator Drop(JsValue thisObject, JsValue limitArg)
    {
        var o = ValidateThisAndGetLimit(thisObject, limitArg, "drop", out var limit);
        return new AsyncDropIterator(_engine, GetIteratorDirect(o), limit);
    }

    [JsFunction]
    private AsyncFlatMapIterator FlatMap(JsValue thisObject, JsValue mapperArg)
    {
        var o = ValidateThisAndGetCallable(thisObject, mapperArg, "flatMap", out var mapper);
        return new AsyncFlatMapIterator(_engine, GetIteratorDirect(o), mapper);
    }

    // ---- Consuming methods (return promises) ----

    [JsFunction(Length = 1)]
    private JsValue Reduce(JsValue thisObject, JsCallArguments arguments)
    {
        var o = ValidateThisAndGetCallable(thisObject, arguments.At(0), "reduce", out var reducer);
        var iterated = GetIteratorDirect(o);
        var promiseCapability = PromiseConstructor.NewPromiseCapability(_engine, _engine.Realm.Intrinsics.Promise);
        var hasInitialValue = arguments.Length >= 2;
        var accumulator = hasInitialValue ? arguments.At(1) : Undefined;

        AsyncReduceLoop(iterated, reducer, accumulator, hasInitialValue, 0, promiseCapability);
        return promiseCapability.PromiseInstance;
    }

    private void AsyncReduceLoop(
        IteratorInstance.ObjectIterator iterated,
        ICallable reducer,
        JsValue accumulator,
        bool hasAccumulator,
        int counter,
        PromiseCapability promiseCapability)
    {
        var capturedAccumulator = accumulator;
        var capturedHasAccumulator = hasAccumulator;

        AsyncIterateLoop(iterated, promiseCapability,
            onDone: (_, cap) =>
            {
                if (!capturedHasAccumulator)
                {
                    cap.Reject(_engine.Realm.Intrinsics.TypeError.Construct("Reduce of empty iterator with no initial value"));
                }
                else
                {
                    cap.Resolve(capturedAccumulator);
                }
            },
            onValue: (value, idx, cap) =>
            {
                if (!capturedHasAccumulator)
                {
                    AsyncReduceLoop(iterated, reducer, value, true, idx + 1, cap);
                    return;
                }

                JsValue newAccumulator;
                try
                {
                    newAccumulator = reducer.Call(Undefined, new[] { capturedAccumulator, value, (JsValue) idx });
                }
                catch (Exception ex) when (ThrowCompletion.Is(ex))
                {
                    // IfAbruptCloseAsyncIterator(result, iterated).
                    iterated.AsyncIteratorClose(CompletionType.Throw, ThrowCompletion.ValueOf(ex, _realm), cap);
                    return;
                }

                ChainCallbackResult(iterated, newAccumulator, cap, resolved =>
                {
                    AsyncReduceLoop(iterated, reducer, resolved, true, idx + 1, cap);
                });
            },
            counter: counter);
    }

    [JsFunction]
    private JsValue ToArray(JsValue thisObject)
    {
        if (thisObject is not ObjectInstance o)
        {
            Throw.TypeError(_realm, "AsyncIterator.prototype.toArray called on non-object");
            return Undefined;
        }

        var iterated = GetIteratorDirect(o);
        var promiseCapability = PromiseConstructor.NewPromiseCapability(_engine, _engine.Realm.Intrinsics.Promise);
        var items = new List<JsValue>();

        AsyncCollectLoop(iterated, items, promiseCapability);
        return promiseCapability.PromiseInstance;
    }

    private void AsyncCollectLoop(
        IteratorInstance.ObjectIterator iterated,
        List<JsValue> items,
        PromiseCapability promiseCapability)
    {
        AsyncIterateLoop(iterated, promiseCapability,
            onDone: (_, cap) =>
            {
                var array = new JsArray(_engine, items.ToArray());
                cap.Resolve(array);
            },
            onValue: (value, _, _) =>
            {
                if (_engine._hasMaxArraySize && (uint) items.Count >= _engine.Options.Constraints.MaxArraySize)
                {
                    StopCollectionPastMaxArraySize(iterated, items.Count);
                }

                items.Add(value);
                AsyncCollectLoop(iterated, items, promiseCapability);
            });
    }

    /// <summary>
    /// <c>toArray</c> has been handed one value more than <c>MaxArraySize</c> allows: the iterator is closed with a throw
    /// completion, as an abrupt completion of the built-in's own closes it
    /// (https://tc39.es/ecma262/#sec-asynciteratorclose), and the run ends in the same exception every other array
    /// past the limit raises (sebastienros/jint#4520). The close is started and not awaited: the promise of
    /// <c>toArray</c> is never settled, because the exception ends the run, and a throw completion lets that win over
    /// what <c>return</c> answers, as it does everywhere a built-in leaves by a throw. Out of line, so that the common
    /// path of the loop is as it was.
    /// </summary>
    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void StopCollectionPastMaxArraySize(IteratorInstance.ObjectIterator iterated, int count)
    {
        iterated.AsyncIteratorClose(CompletionType.Throw, static _ => { }, waiter: null);
        ArrayInstance.ThrowMaximumArraySizeReachedException(_engine, (ulong) count + 1);
    }

    [JsFunction]
    private JsValue ForEach(JsValue thisObject, JsValue procedureArg)
    {
        var o = ValidateThisAndGetCallable(thisObject, procedureArg, "forEach", out var procedure);
        var iterated = GetIteratorDirect(o);
        var promiseCapability = PromiseConstructor.NewPromiseCapability(_engine, _engine.Realm.Intrinsics.Promise);

        AsyncConsumeLoop(iterated, procedure, promiseCapability,
            onDone: cap => cap.Resolve(Undefined),
            shouldStop: null);

        return promiseCapability.PromiseInstance;
    }

    /// <summary>
    /// https://tc39.es/proposal-async-iterator-helpers/#sec-asynciteratorprototype.some: finishing early is
    /// <c>return ? AsyncIteratorClose(iterated, NormalCompletion(true))</c>, so the promise settles with true only once
    /// what <c>return</c> answered has settled, and rejects if it threw, rejected or answered something other than an
    /// object (sebastienros/jint#4500).
    /// </summary>
    [JsFunction]
    private JsValue Some(JsValue thisObject, JsValue predicateArg)
    {
        var o = ValidateThisAndGetCallable(thisObject, predicateArg, "some", out var predicate);
        var iterated = GetIteratorDirect(o);
        var promiseCapability = PromiseConstructor.NewPromiseCapability(_engine, _engine.Realm.Intrinsics.Promise);

        AsyncConsumeLoop(iterated, predicate, promiseCapability,
            onDone: cap => cap.Resolve(JsBoolean.False),
            shouldStop: (resolved, value, cap) =>
            {
                if (!TypeConverter.ToBoolean(resolved)) return false;
                iterated.AsyncIteratorClose(CompletionType.Normal, JsBoolean.True, cap);
                return true;
            });

        return promiseCapability.PromiseInstance;
    }

    /// <summary>
    /// https://tc39.es/proposal-async-iterator-helpers/#sec-asynciteratorprototype.every: finishing early is
    /// <c>return ? AsyncIteratorClose(iterated, NormalCompletion(false))</c>, so the promise settles with false only once
    /// what <c>return</c> answered has settled, and rejects if it threw, rejected or answered something other than an
    /// object (sebastienros/jint#4500).
    /// </summary>
    [JsFunction]
    private JsValue Every(JsValue thisObject, JsValue predicateArg)
    {
        var o = ValidateThisAndGetCallable(thisObject, predicateArg, "every", out var predicate);
        var iterated = GetIteratorDirect(o);
        var promiseCapability = PromiseConstructor.NewPromiseCapability(_engine, _engine.Realm.Intrinsics.Promise);

        AsyncConsumeLoop(iterated, predicate, promiseCapability,
            onDone: cap => cap.Resolve(JsBoolean.True),
            shouldStop: (resolved, value, cap) =>
            {
                if (TypeConverter.ToBoolean(resolved)) return false;
                iterated.AsyncIteratorClose(CompletionType.Normal, JsBoolean.False, cap);
                return true;
            });

        return promiseCapability.PromiseInstance;
    }

    /// <summary>
    /// https://tc39.es/proposal-async-iterator-helpers/#sec-asynciteratorprototype.find: finishing early is
    /// <c>return ? AsyncIteratorClose(iterated, NormalCompletion(value))</c>, so the promise settles with the value only once
    /// what <c>return</c> answered has settled, and rejects if it threw, rejected or answered something other than an
    /// object (sebastienros/jint#4500).
    /// </summary>
    [JsFunction]
    private JsValue Find(JsValue thisObject, JsValue predicateArg)
    {
        var o = ValidateThisAndGetCallable(thisObject, predicateArg, "find", out var predicate);
        var iterated = GetIteratorDirect(o);
        var promiseCapability = PromiseConstructor.NewPromiseCapability(_engine, _engine.Realm.Intrinsics.Promise);

        AsyncConsumeLoop(iterated, predicate, promiseCapability,
            onDone: cap => cap.Resolve(Undefined),
            shouldStop: (resolved, value, cap) =>
            {
                if (!TypeConverter.ToBoolean(resolved)) return false;
                iterated.AsyncIteratorClose(CompletionType.Normal, value, cap);
                return true;
            });

        return promiseCapability.PromiseInstance;
    }

    /// <summary>
    /// Shared async consumption loop for forEach/some/every/find.
    /// Calls the callback for each value, chains on its result. If shouldStop returns true,
    /// the loop terminates (shouldStop is responsible for resolving). Otherwise continues.
    /// </summary>
    private void AsyncConsumeLoop(
        IteratorInstance.ObjectIterator iterated,
        ICallable callback,
        PromiseCapability promiseCapability,
        Action<PromiseCapability> onDone,
        Func<JsValue, JsValue, PromiseCapability, bool>? shouldStop,
        int counter = 0)
    {
        AsyncIterateLoop(iterated, promiseCapability,
            onDone: (_, cap) => onDone(cap),
            onValue: (value, idx, cap) =>
            {
                JsValue callResult;
                try
                {
                    callResult = callback.Call(Undefined, new[] { value, (JsValue) idx });
                }
                catch (Exception ex) when (ThrowCompletion.Is(ex))
                {
                    // IfAbruptCloseAsyncIterator(result, iterated).
                    iterated.AsyncIteratorClose(CompletionType.Throw, ThrowCompletion.ValueOf(ex, _realm), cap);
                    return;
                }

                ChainCallbackResult(iterated, callResult, cap, resolved =>
                {
                    if (shouldStop is not null && shouldStop(resolved, value, cap))
                    {
                        return;
                    }

                    AsyncConsumeLoop(iterated, callback, cap, onDone, shouldStop, idx + 1);
                });
            },
            counter: counter);
    }
}
