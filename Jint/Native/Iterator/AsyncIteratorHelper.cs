using Jint.Native.Generator;
using Jint.Native.Object;
using Jint.Native.Promise;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;

namespace Jint.Native.Iterator;

/// <summary>
/// Base class for async iterator helper instances (map, filter, take, drop, flatMap).
/// https://tc39.es/ecma262/#sec-asynciteratorhelper-objects
/// </summary>
/// <remarks>
/// It is what the reactions of its step settle in the end, because an interruption that ends one of them also ends the helper
/// (<see cref="IInterruptedWaiter.EndInterrupted"/>).
/// </remarks>
internal abstract class AsyncIteratorHelper : ObjectInstance, IInterruptedWaiter
{
    protected readonly IteratorInstance.ObjectIterator Iterated;
    protected GeneratorState State;
    protected int Counter;
    protected bool Exhausted;

    /// <summary>Of the last <see cref="Next"/> that took a step. A helper takes one at a time.</summary>
    private PromiseCapability? _step;

    /// <summary>
    /// The realm the helper was created in, whose errors its steps raise: they run in promise jobs, with no script on the stack.
    /// </summary>
    protected readonly Realm CreationRealm;

    protected AsyncIteratorHelper(Engine engine, IteratorInstance.ObjectIterator iterated) : base(engine)
    {
        Iterated = iterated;
        State = GeneratorState.SuspendedStart;
        Counter = 0;
        Exhausted = false;
        CreationRealm = engine.Realm;
        _prototype = CreationRealm.Intrinsics.AsyncIteratorHelperPrototype;
    }

    /// <summary>
    /// Called by AsyncIteratorHelperPrototype.next() to get a promise of the next value.
    /// </summary>
    public JsValue Next()
    {
        if (State == GeneratorState.Executing)
        {
            Throw.TypeError(_engine.Realm, "Generator is already executing");
            return Undefined;
        }

        if (State == GeneratorState.Completed)
        {
            return CreateResolvedIteratorResultPromise(Undefined, done: true);
        }

        State = GeneratorState.Executing;

        var promiseCapability = PromiseConstructor.NewPromiseCapability(_engine, _engine.Realm.Intrinsics.Promise);
        _step = promiseCapability;

        // After an interruption nobody has the promise, but the helper has ended.
        var completed = false;
        Exception? thrown = null;
        try
        {
            ExecuteStep(promiseCapability);
            completed = true;
        }
        catch (Exception ex) when (ThrowCompletion.Is(ex, ref thrown))
        {
            State = GeneratorState.Completed;
            if (!Exhausted)
            {
                Exhausted = true;
                try { Iterated.Close(CompletionType.Throw); } catch (Exception closeError) when (!Throw.MustPropagateHostException(closeError)) { /* ignore */ }
            }
            promiseCapability.Reject(ThrowCompletion.ValueOf(thrown, CreationRealm));
            completed = true;
        }
        finally
        {
            if (!completed)
            {
                End();
            }
        }

        return promiseCapability.PromiseInstance;
    }

    /// <summary>The helper answers done from now on, and does not close the source.</summary>
    private void End()
    {
        State = GeneratorState.Completed;
        Exhausted = true;
    }

    /// <summary>
    /// Ends the helper as after a throw completion, but the source stays open: its <c>return</c> is script.
    /// </summary>
    void IInterruptedWaiter.EndInterrupted(Exception exception)
    {
        End();
        ((IInterruptedWaiter) _step!).EndInterrupted(exception);
    }

    void IPromiseWaiter.AddWaiting(List<JsPromise> waiting) => _step!.AddWaiting(waiting);

    /// <summary>
    /// Called by AsyncIteratorHelperPrototype.return() to close the helper.
    /// </summary>
    public virtual JsValue Return()
    {
        State = GeneratorState.Completed;

        var promiseCapability = PromiseConstructor.NewPromiseCapability(_engine, _engine.Realm.Intrinsics.Promise);

        if (!Exhausted)
        {
            Exhausted = true;
            Exception? thrown = null;
            try
            {
                var iterator = Iterated.Instance;
                var returnMethod = iterator.GetMethod(CommonProperties.Return);
                if (returnMethod is not null)
                {
                    var returnResult = returnMethod.Call(iterator, Arguments.Empty);
                    var returnPromise = (JsPromise) _engine.Realm.Intrinsics.Promise.PromiseResolve(returnResult);

                    var onFulfilled = new ClrFunction(_engine, "", (_, _) =>
                    {
                        promiseCapability.Resolve(CreateIteratorResult(Undefined, done: true));
                        return Undefined;
                    }, 1, PropertyFlag.Configurable);

                    var onRejected = new ClrFunction(_engine, "", (_, args) =>
                    {
                        promiseCapability.Reject(args.At(0));
                        return Undefined;
                    }, 1, PropertyFlag.Configurable);

                    PromiseOperations.PerformPromiseThen(_engine, returnPromise, new StepFunctionsContinuation(onFulfilled, onRejected, promiseCapability));
                    return promiseCapability.PromiseInstance;
                }
            }
            catch (Exception ex) when (ThrowCompletion.Is(ex, ref thrown))
            {
                promiseCapability.Reject(ThrowCompletion.ValueOf(thrown, CreationRealm));
                return promiseCapability.PromiseInstance;
            }
        }

        var doneResult = CreateIteratorResult(Undefined, done: true);
        promiseCapability.Resolve(doneResult);
        return promiseCapability.PromiseInstance;
    }

    protected abstract void ExecuteStep(PromiseCapability promiseCapability);

    /// <summary>
    /// The helper's <c>Await(? IteratorNext(iterated))</c>
    /// (https://tc39.es/proposal-async-iterator-helpers/#sec-asynciteratorprototype.map): calls the [[NextMethod]] that
    /// GetIteratorDirect read once (https://tc39.es/ecma262/#sec-getiteratordirect) and normalizes the result as a
    /// promise. It never reads <c>next</c> again, so a getter on it runs once and a <c>next</c> replaced mid-iteration is
    /// not called (sebastienros/jint#4419).
    /// </summary>
    protected JsPromise CallIteratorNext()
    {
        var result = Iterated.CallNextMethodForAwait();
        return (JsPromise) _engine.Realm.Intrinsics.Promise.PromiseResolve(result);
    }

    protected void CloseIterator(CompletionType completionType)
    {
        Iterated.Close(completionType);
    }

    protected ObjectInstance CreateIteratorResult(JsValue value, bool done)
    {
        return IteratorResult.CreateValueIteratorPosition(_engine, value, JsBoolean.Create(done));
    }

    protected JsValue CreateResolvedIteratorResultPromise(JsValue value, bool done)
    {
        var promiseCapability = PromiseConstructor.NewPromiseCapability(_engine, _engine.Realm.Intrinsics.Promise);
        var result = CreateIteratorResult(value, done);
        promiseCapability.Resolve(result);
        return promiseCapability.PromiseInstance;
    }

    /// <summary>
    /// Helper to resolve promiseCapability with an iterator result {value, done: false},
    /// setting state to SuspendedYield.
    /// </summary>
    protected void ResolveYield(PromiseCapability promiseCapability, JsValue value)
    {
        State = GeneratorState.SuspendedYield;
        promiseCapability.Resolve(CreateIteratorResult(value, done: false));
    }

    /// <summary>
    /// Helper to resolve promiseCapability with {value: undefined, done: true},
    /// setting state to Completed.
    /// </summary>
    protected void ResolveDone(PromiseCapability promiseCapability)
    {
        End();
        promiseCapability.Resolve(CreateIteratorResult(Undefined, done: true));
    }

    /// <summary>
    /// Helper to reject promiseCapability with an error.
    /// </summary>
    protected void RejectWithError(PromiseCapability promiseCapability, JsValue error)
    {
        End();
        try { Iterated.Close(CompletionType.Throw); } catch (Exception closeError) when (!Throw.MustPropagateHostException(closeError)) { /* ignore */ }
        promiseCapability.Reject(error);
    }
}

/// <summary>
/// Async iterator helper for map(mapper) - transforms each element.
/// </summary>
internal sealed class AsyncMapIterator : AsyncIteratorHelper
{
    private readonly ICallable _mapper;

    public AsyncMapIterator(Engine engine, IteratorInstance.ObjectIterator iterated, ICallable mapper) : base(engine, iterated)
    {
        _mapper = mapper;
    }

    protected override void ExecuteStep(PromiseCapability promiseCapability)
    {
        var nextPromise = CallIteratorNext();
        var self = this;

        var onFulfilled = new ClrFunction(_engine, "", (_, args) =>
        {
            Exception? thrown = null;
            try
            {
                var iterResult = args.At(0);
                if (iterResult is not ObjectInstance iterResultObj)
                {
                    self.RejectWithError(promiseCapability, self._engine.Realm.Intrinsics.TypeError.Construct("Iterator result is not an object"));
                    return Undefined;
                }

                var done = TypeConverter.ToBoolean(iterResultObj.Get(CommonProperties.Done));
                if (done)
                {
                    self.ResolveDone(promiseCapability);
                    return Undefined;
                }

                var value = iterResultObj.Get(CommonProperties.Value);
                var counter = self.Counter;
                self.Counter++;

                JsValue mapped;
                Exception? thrownInside = null;
                try
                {
                    mapped = self._mapper.Call(Undefined, new[] { value, (JsValue) counter });
                }
                catch (Exception ex) when (ThrowCompletion.Is(ex, ref thrownInside))
                {
                    self.RejectWithError(promiseCapability, ThrowCompletion.ValueOf(thrownInside, self.CreationRealm));
                    return Undefined;
                }

                // The mapped value could be a promise, so resolve it
                var mappedPromise = (JsPromise) self._engine.Realm.Intrinsics.Promise.PromiseResolve(mapped);

                var onMappedFulfilled = new ClrFunction(self._engine, "", (_, innerArgs) =>
                {
                    self.ResolveYield(promiseCapability, innerArgs.At(0));
                    return Undefined;
                }, 1, PropertyFlag.Configurable);

                var onMappedRejected = new ClrFunction(self._engine, "", (_, innerArgs) =>
                {
                    self.RejectWithError(promiseCapability, innerArgs.At(0));
                    return Undefined;
                }, 1, PropertyFlag.Configurable);

                PromiseOperations.PerformPromiseThen(self._engine, mappedPromise, new StepFunctionsContinuation(onMappedFulfilled, onMappedRejected, self));
                return Undefined;
            }
            catch (Exception ex) when (ThrowCompletion.Is(ex, ref thrown))
            {
                self.RejectWithError(promiseCapability, ThrowCompletion.ValueOf(thrown, self.CreationRealm));
                return Undefined;
            }
        }, 1, PropertyFlag.Configurable);

        var onRejected = new ClrFunction(_engine, "", (_, args) =>
        {
            self.RejectWithError(promiseCapability, args.At(0));
            return Undefined;
        }, 1, PropertyFlag.Configurable);

        PromiseOperations.PerformPromiseThen(_engine, nextPromise, new StepFunctionsContinuation(onFulfilled, onRejected, this));
    }
}

/// <summary>
/// Async iterator helper for filter(predicate) - returns elements matching the predicate.
/// </summary>
internal sealed class AsyncFilterIterator : AsyncIteratorHelper
{
    private readonly ICallable _predicate;

    public AsyncFilterIterator(Engine engine, IteratorInstance.ObjectIterator iterated, ICallable predicate) : base(engine, iterated)
    {
        _predicate = predicate;
    }

    protected override void ExecuteStep(PromiseCapability promiseCapability)
    {
        FilterNextStep(promiseCapability);
    }

    private void FilterNextStep(PromiseCapability promiseCapability)
    {
        var nextPromise = CallIteratorNext();
        var self = this;

        var onFulfilled = new ClrFunction(_engine, "", (_, args) =>
        {
            Exception? thrown = null;
            try
            {
                var iterResult = args.At(0);
                if (iterResult is not ObjectInstance iterResultObj)
                {
                    self.RejectWithError(promiseCapability, self._engine.Realm.Intrinsics.TypeError.Construct("Iterator result is not an object"));
                    return Undefined;
                }

                var done = TypeConverter.ToBoolean(iterResultObj.Get(CommonProperties.Done));
                if (done)
                {
                    self.ResolveDone(promiseCapability);
                    return Undefined;
                }

                var value = iterResultObj.Get(CommonProperties.Value);
                var counter = self.Counter;
                self.Counter++;

                JsValue selected;
                Exception? thrownInside = null;
                try
                {
                    selected = self._predicate.Call(Undefined, new[] { value, (JsValue) counter });
                }
                catch (Exception ex) when (ThrowCompletion.Is(ex, ref thrownInside))
                {
                    self.RejectWithError(promiseCapability, ThrowCompletion.ValueOf(thrownInside, self.CreationRealm));
                    return Undefined;
                }

                var selectedPromise = (JsPromise) self._engine.Realm.Intrinsics.Promise.PromiseResolve(selected);

                var onSelectedFulfilled = new ClrFunction(self._engine, "", (_, innerArgs) =>
                {
                    var resolvedSelected = innerArgs.At(0);
                    if (TypeConverter.ToBoolean(resolvedSelected))
                    {
                        self.ResolveYield(promiseCapability, value);
                    }
                    else
                    {
                        // Value didn't pass filter, try the next one
                        Exception? thrownInside = null;
                        try
                        {
                            self.FilterNextStep(promiseCapability);
                        }
                        catch (Exception ex) when (ThrowCompletion.Is(ex, ref thrownInside))
                        {
                            // The source's own step failed, so the source is over and is not closed. This runs in a
                            // promise job, where Next's catch no longer rejects.
                            self.State = GeneratorState.Completed;
                            self.Exhausted = true;
                            promiseCapability.Reject(ThrowCompletion.ValueOf(thrownInside, self.CreationRealm));
                        }
                    }
                    return Undefined;
                }, 1, PropertyFlag.Configurable);

                var onSelectedRejected = new ClrFunction(self._engine, "", (_, innerArgs) =>
                {
                    self.RejectWithError(promiseCapability, innerArgs.At(0));
                    return Undefined;
                }, 1, PropertyFlag.Configurable);

                PromiseOperations.PerformPromiseThen(self._engine, selectedPromise, new StepFunctionsContinuation(onSelectedFulfilled, onSelectedRejected, self));
                return Undefined;
            }
            catch (Exception ex) when (ThrowCompletion.Is(ex, ref thrown))
            {
                self.RejectWithError(promiseCapability, ThrowCompletion.ValueOf(thrown, self.CreationRealm));
                return Undefined;
            }
        }, 1, PropertyFlag.Configurable);

        var onRejected = new ClrFunction(_engine, "", (_, args) =>
        {
            self.RejectWithError(promiseCapability, args.At(0));
            return Undefined;
        }, 1, PropertyFlag.Configurable);

        PromiseOperations.PerformPromiseThen(_engine, nextPromise, new StepFunctionsContinuation(onFulfilled, onRejected, this));
    }
}

/// <summary>
/// Async iterator helper for take(limit) - returns the first N elements.
/// </summary>
internal sealed class AsyncTakeIterator : AsyncIteratorHelper
{
    private readonly long _limit;
    private long _taken;

    public AsyncTakeIterator(Engine engine, IteratorInstance.ObjectIterator iterated, long limit) : base(engine, iterated)
    {
        _limit = limit;
        _taken = 0;
    }

    protected override void ExecuteStep(PromiseCapability promiseCapability)
    {
        if (_taken >= _limit)
        {
            State = GeneratorState.Completed;
            Exhausted = true;
            Iterated.AsyncIteratorClose(CreateIteratorResult(Undefined, done: true), promiseCapability, CreationRealm);
            return;
        }

        var nextPromise = CallIteratorNext();
        var self = this;

        var onFulfilled = new ClrFunction(_engine, "", (_, args) =>
        {
            Exception? thrown = null;
            try
            {
                var iterResult = args.At(0);
                if (iterResult is not ObjectInstance iterResultObj)
                {
                    self.RejectWithError(promiseCapability, self._engine.Realm.Intrinsics.TypeError.Construct("Iterator result is not an object"));
                    return Undefined;
                }

                var done = TypeConverter.ToBoolean(iterResultObj.Get(CommonProperties.Done));
                if (done)
                {
                    self.ResolveDone(promiseCapability);
                    return Undefined;
                }

                var value = iterResultObj.Get(CommonProperties.Value);
                self._taken++;
                self.ResolveYield(promiseCapability, value);
                return Undefined;
            }
            catch (Exception ex) when (ThrowCompletion.Is(ex, ref thrown))
            {
                self.RejectWithError(promiseCapability, ThrowCompletion.ValueOf(thrown, self.CreationRealm));
                return Undefined;
            }
        }, 1, PropertyFlag.Configurable);

        var onRejected = new ClrFunction(_engine, "", (_, args) =>
        {
            self.RejectWithError(promiseCapability, args.At(0));
            return Undefined;
        }, 1, PropertyFlag.Configurable);

        PromiseOperations.PerformPromiseThen(_engine, nextPromise, new StepFunctionsContinuation(onFulfilled, onRejected, this));
    }
}

/// <summary>
/// Async iterator helper for drop(limit) - skips the first N elements.
/// </summary>
internal sealed class AsyncDropIterator : AsyncIteratorHelper
{
    private long _remaining;
    private bool _dropping;

    public AsyncDropIterator(Engine engine, IteratorInstance.ObjectIterator iterated, long limit) : base(engine, iterated)
    {
        _remaining = limit;
        _dropping = limit > 0;
    }

    protected override void ExecuteStep(PromiseCapability promiseCapability)
    {
        DropStep(promiseCapability);
    }

    private void DropStep(PromiseCapability promiseCapability)
    {
        var nextPromise = CallIteratorNext();
        var self = this;

        var onFulfilled = new ClrFunction(_engine, "", (_, args) =>
        {
            Exception? thrown = null;
            try
            {
                var iterResult = args.At(0);
                if (iterResult is not ObjectInstance iterResultObj)
                {
                    self.RejectWithError(promiseCapability, self._engine.Realm.Intrinsics.TypeError.Construct("Iterator result is not an object"));
                    return Undefined;
                }

                var done = TypeConverter.ToBoolean(iterResultObj.Get(CommonProperties.Done));
                if (done)
                {
                    self.ResolveDone(promiseCapability);
                    return Undefined;
                }

                if (self._dropping)
                {
                    self._remaining--;
                    if (self._remaining <= 0)
                    {
                        self._dropping = false;
                    }
                    // Skip this value, continue dropping
                    self.DropStep(promiseCapability);
                    return Undefined;
                }

                var value = iterResultObj.Get(CommonProperties.Value);
                self.ResolveYield(promiseCapability, value);
                return Undefined;
            }
            catch (Exception ex) when (ThrowCompletion.Is(ex, ref thrown))
            {
                self.RejectWithError(promiseCapability, ThrowCompletion.ValueOf(thrown, self.CreationRealm));
                return Undefined;
            }
        }, 1, PropertyFlag.Configurable);

        var onRejected = new ClrFunction(_engine, "", (_, args) =>
        {
            self.RejectWithError(promiseCapability, args.At(0));
            return Undefined;
        }, 1, PropertyFlag.Configurable);

        PromiseOperations.PerformPromiseThen(_engine, nextPromise, new StepFunctionsContinuation(onFulfilled, onRejected, this));
    }
}

/// <summary>
/// Async iterator helper for flatMap(mapper) - maps and flattens one level.
/// </summary>
internal sealed class AsyncFlatMapIterator : AsyncIteratorHelper
{
    private readonly ICallable _mapper;
    private IteratorInstance.ObjectIterator? _innerIterator;

    public AsyncFlatMapIterator(Engine engine, IteratorInstance.ObjectIterator iterated, ICallable mapper) : base(engine, iterated)
    {
        _mapper = mapper;
    }

    public override JsValue Return()
    {
        State = GeneratorState.Completed;

        var promiseCapability = PromiseConstructor.NewPromiseCapability(_engine, _engine.Realm.Intrinsics.Promise);

        Exception? thrown = null;
        try
        {
            if (_innerIterator is not null)
            {
                var inner = _innerIterator;
                _innerIterator = null;
                inner.Close(CompletionType.Return);
            }

            if (!Exhausted)
            {
                Exhausted = true;
                var iterator = Iterated.Instance;
                var returnMethod = iterator.GetMethod(CommonProperties.Return);
                if (returnMethod is not null)
                {
                    var returnResult = returnMethod.Call(iterator, Arguments.Empty);
                    var returnPromise = (JsPromise) _engine.Realm.Intrinsics.Promise.PromiseResolve(returnResult);

                    var onFulfilled = new ClrFunction(_engine, "", (_, _) =>
                    {
                        promiseCapability.Resolve(CreateIteratorResult(Undefined, done: true));
                        return Undefined;
                    }, 1, PropertyFlag.Configurable);

                    var onRejected = new ClrFunction(_engine, "", (_, args) =>
                    {
                        promiseCapability.Reject(args.At(0));
                        return Undefined;
                    }, 1, PropertyFlag.Configurable);

                    PromiseOperations.PerformPromiseThen(_engine, returnPromise, new StepFunctionsContinuation(onFulfilled, onRejected, promiseCapability));
                    return promiseCapability.PromiseInstance;
                }
            }
        }
        catch (Exception ex) when (ThrowCompletion.Is(ex, ref thrown))
        {
            promiseCapability.Reject(ThrowCompletion.ValueOf(thrown, CreationRealm));
            return promiseCapability.PromiseInstance;
        }

        promiseCapability.Resolve(CreateIteratorResult(Undefined, done: true));
        return promiseCapability.PromiseInstance;
    }

    protected override void ExecuteStep(PromiseCapability promiseCapability)
    {
        FlatMapStep(promiseCapability);
    }

    private void FlatMapStep(PromiseCapability promiseCapability)
    {
        // If we have an inner iterator, consume from it first
        if (_innerIterator is not null)
        {
            // IteratorNext(innerIterator) (https://tc39.es/proposal-async-iterator-helpers/#sec-asynciteratorprototype.flatmap)
            // calls the [[NextMethod]] GetIteratorFlattenable read once, never `next` read again; one that was not
            // callable fails the step with a TypeError (sebastienros/jint#4419).
            // IfAbruptCloseAsyncIterator(innerNextPromise, iterated): whoever catches what it throws closes the outer iterator
            // and completes the helper. The inner iterator is not closed, then or by a later return().
            var innerIterator = _innerIterator;
            _innerIterator = null;
            var innerResult = innerIterator.CallNextMethodForAwait();
            _innerIterator = innerIterator;

            var innerPromise = (JsPromise) _engine.Realm.Intrinsics.Promise.PromiseResolve(innerResult);
            var self = this;

            var onInnerFulfilled = new ClrFunction(_engine, "", (_, args) =>
            {
                Exception? thrown = null;
                try
                {
                    var iterResult = args.At(0);
                    if (iterResult is not ObjectInstance iterResultObj)
                    {
                        self._innerIterator = null;
                        self.FlatMapStep(promiseCapability);
                        return Undefined;
                    }

                    var done = TypeConverter.ToBoolean(iterResultObj.Get(CommonProperties.Done));
                    if (done)
                    {
                        self._innerIterator = null;
                        self.FlatMapStep(promiseCapability);
                        return Undefined;
                    }

                    var value = iterResultObj.Get(CommonProperties.Value);
                    self.ResolveYield(promiseCapability, value);
                    return Undefined;
                }
                catch (Exception ex) when (ThrowCompletion.Is(ex, ref thrown))
                {
                    self._innerIterator = null;
                    self.RejectWithError(promiseCapability, ThrowCompletion.ValueOf(thrown, self.CreationRealm));
                    return Undefined;
                }
            }, 1, PropertyFlag.Configurable);

            var onInnerRejected = new ClrFunction(_engine, "", (_, args) =>
            {
                self._innerIterator = null;
                self.RejectWithError(promiseCapability, args.At(0));
                return Undefined;
            }, 1, PropertyFlag.Configurable);

            PromiseOperations.PerformPromiseThen(_engine, innerPromise, new StepFunctionsContinuation(onInnerFulfilled, onInnerRejected, this));
            return;
        }

        // Get next from outer iterator
        var nextPromise = CallIteratorNext();
        var outerSelf = this;

        var onFulfilled = new ClrFunction(_engine, "", (_, args) =>
        {
            Exception? thrown = null;
            try
            {
                var iterResult = args.At(0);
                if (iterResult is not ObjectInstance iterResultObj)
                {
                    outerSelf.RejectWithError(promiseCapability, outerSelf._engine.Realm.Intrinsics.TypeError.Construct("Iterator result is not an object"));
                    return Undefined;
                }

                var done = TypeConverter.ToBoolean(iterResultObj.Get(CommonProperties.Done));
                if (done)
                {
                    outerSelf.ResolveDone(promiseCapability);
                    return Undefined;
                }

                var value = iterResultObj.Get(CommonProperties.Value);
                var counter = outerSelf.Counter;
                outerSelf.Counter++;

                JsValue mapped;
                Exception? thrownInside = null;
                try
                {
                    mapped = outerSelf._mapper.Call(Undefined, new[] { value, (JsValue) counter });
                }
                catch (Exception ex) when (ThrowCompletion.Is(ex, ref thrownInside))
                {
                    outerSelf.RejectWithError(promiseCapability, ThrowCompletion.ValueOf(thrownInside, outerSelf.CreationRealm));
                    return Undefined;
                }

                var mappedPromise = (JsPromise) outerSelf._engine.Realm.Intrinsics.Promise.PromiseResolve(mapped);

                var onMappedFulfilled = new ClrFunction(outerSelf._engine, "", (_, innerArgs) =>
                {
                    Exception? thrownInside = null;
                    try
                    {
                        var resolvedMapped = innerArgs.At(0);

                        if (resolvedMapped is not ObjectInstance mappedObj)
                        {
                            outerSelf.RejectWithError(promiseCapability, outerSelf._engine.Realm.Intrinsics.TypeError.Construct("flatMap mapper must return an iterable or iterator"));
                            return Undefined;
                        }

                        // Try @@asyncIterator first, then @@iterator, then use directly
                        ObjectInstance innerIteratorObj;
                        var asyncMethod = mappedObj.GetMethod(Symbol.GlobalSymbolRegistry.AsyncIterator);
                        if (asyncMethod is not null)
                        {
                            var asyncResult = asyncMethod.Call(mappedObj);
                            if (asyncResult is not ObjectInstance asyncObj)
                            {
                                outerSelf.RejectWithError(promiseCapability, outerSelf._engine.Realm.Intrinsics.TypeError.Construct("Iterator result is not an object"));
                                return Undefined;
                            }
                            innerIteratorObj = asyncObj;
                        }
                        else
                        {
                            var syncMethod = mappedObj.GetMethod(Symbol.GlobalSymbolRegistry.Iterator);
                            if (syncMethod is not null)
                            {
                                var syncResult = syncMethod.Call(mappedObj);
                                if (syncResult is not ObjectInstance syncObj)
                                {
                                    outerSelf.RejectWithError(promiseCapability, outerSelf._engine.Realm.Intrinsics.TypeError.Construct("Iterator result is not an object"));
                                    return Undefined;
                                }
                                innerIteratorObj = syncObj;
                            }
                            else
                            {
                                innerIteratorObj = mappedObj;
                            }
                        }

                        outerSelf._innerIterator = new IteratorInstance.ObjectIterator(innerIteratorObj);
                        outerSelf.FlatMapStep(promiseCapability);
                        return Undefined;
                    }
                    catch (Exception ex) when (ThrowCompletion.Is(ex, ref thrownInside))
                    {
                        outerSelf.RejectWithError(promiseCapability, ThrowCompletion.ValueOf(thrownInside, outerSelf.CreationRealm));
                        return Undefined;
                    }
                }, 1, PropertyFlag.Configurable);

                var onMappedRejected = new ClrFunction(outerSelf._engine, "", (_, innerArgs) =>
                {
                    outerSelf.RejectWithError(promiseCapability, innerArgs.At(0));
                    return Undefined;
                }, 1, PropertyFlag.Configurable);

                PromiseOperations.PerformPromiseThen(outerSelf._engine, mappedPromise, new StepFunctionsContinuation(onMappedFulfilled, onMappedRejected, outerSelf));
                return Undefined;
            }
            catch (Exception ex) when (ThrowCompletion.Is(ex, ref thrown))
            {
                outerSelf.RejectWithError(promiseCapability, ThrowCompletion.ValueOf(thrown, outerSelf.CreationRealm));
                return Undefined;
            }
        }, 1, PropertyFlag.Configurable);

        var onRejected = new ClrFunction(_engine, "", (_, args) =>
        {
            outerSelf.RejectWithError(promiseCapability, args.At(0));
            return Undefined;
        }, 1, PropertyFlag.Configurable);

        PromiseOperations.PerformPromiseThen(_engine, nextPromise, new StepFunctionsContinuation(onFulfilled, onRejected, this));
    }
}
