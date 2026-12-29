using System.Diagnostics.CodeAnalysis;
using Jint.Native.Generator;
using Jint.Native.Object;
using Jint.Native.Promise;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;

namespace Jint.Native.Iterator;

/// <summary>
/// Base class for async iterator helper instances (map, filter, take, drop, flatMap).
/// https://tc39.es/proposal-async-iterator-helpers/#sec-async-iterator-helper-objects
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

    /// <summary>The realm of the method that made this helper, in which its steps run.</summary>
    protected readonly Realm Realm;

    /// <summary>Of the last <see cref="Next"/> that took a step. A helper takes one at a time.</summary>
    private PromiseCapability? _step;

    protected AsyncIteratorHelper(Engine engine, Realm realm, IteratorInstance.ObjectIterator iterated) : base(engine)
    {
        Iterated = iterated;
        Realm = realm;
        State = GeneratorState.SuspendedStart;
        Counter = 0;
        Exhausted = false;
        _prototype = realm.Intrinsics.AsyncIteratorHelperPrototype;
    }

    /// <summary>
    /// Called by AsyncIteratorHelperPrototype.next() to get a promise of the next value.
    /// </summary>
    public JsValue Next(Realm realm)
    {
        if (State == GeneratorState.Executing)
        {
            Throw.TypeError(realm, "Generator is already executing");
            return Undefined;
        }

        if (State == GeneratorState.Completed)
        {
            return CreateResolvedIteratorResultPromise(realm, Undefined, done: true);
        }

        State = GeneratorState.Executing;

        var promiseCapability = PromiseConstructor.NewPromiseCapability(_engine, realm.Intrinsics.Promise);
        _step = promiseCapability;

        // A step that fails rejects the promise and does not throw. After an interruption nobody has the promise, but the
        // helper has ended.
        var completed = false;
        try
        {
            ExecuteStep(promiseCapability);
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
    /// Ends the helper as <see cref="RejectSourceStep"/> does. Where an abrupt completion closes the source,
    /// <see cref="CloseInterrupted"/> has done that already.
    /// </summary>
    void IInterruptedWaiter.EndInterrupted(Exception exception)
    {
        End();
        _step!.RejectInterrupted(exception, Realm, Interruption.OfJob);
    }

    void IPromiseWaiter.AddWaiting(List<JsPromise> waiting) => _step!.AddWaiting(waiting);

    /// <summary>
    /// Called by AsyncIteratorHelperPrototype.return() to close the helper: the body's
    /// IfAbruptCloseAsyncIterator(completion, iterated) on the return completion its Yield received
    /// (https://tc39.es/proposal-async-iterator-helpers/#sec-asynciteratorprototype.map), an AsyncIteratorClose that
    /// awaits what <c>return</c> answered, so a rejection or an answer that is not an object fails the
    /// <c>return()</c>. A source already done, failed or closed is not closed again.
    /// </summary>
    public virtual JsValue Return(Realm realm)
    {
        State = GeneratorState.Completed;

        var promiseCapability = PromiseConstructor.NewPromiseCapability(_engine, realm.Intrinsics.Promise);
        CloseSource(promiseCapability, CompletionType.Return, CreateIteratorResult(Undefined, done: true));
        return promiseCapability.PromiseInstance;
    }

    /// <summary>
    /// AsyncIteratorClose(iterated, <paramref name="completion"/>) (https://tc39.es/ecma262/#sec-asynciteratorclose),
    /// which awaits what <c>return</c> answered before <paramref name="promiseCapability"/> settles: rejected with what
    /// the close raises, or else with <paramref name="value"/>, rejected for a throw completion and resolved for any other.
    /// A source that is already <see cref="Exhausted"/> is not closed again, and the capability settles at once. It used to
    /// be a synchronous IteratorClose inside a <c>try</c> that swallowed everything, so the helper settled before the
    /// close had and a <c>return</c> that threw, rejected or answered a primitive went unnoticed (sebastienros/jint#4500).
    /// </summary>
    protected void CloseSource(PromiseCapability promiseCapability, CompletionType completion, JsValue value)
    {
        if (Exhausted)
        {
            if (completion == CompletionType.Throw)
            {
                promiseCapability.Reject(value);
            }
            else
            {
                promiseCapability.Resolve(value);
            }

            return;
        }

        Exhausted = true;
        Iterated.AsyncIteratorClose(Realm, completion, value, promiseCapability);
    }

    protected abstract void ExecuteStep(PromiseCapability promiseCapability);

    /// <summary>
    /// The helper's <c>? Await(? IteratorNext(iterated))</c>
    /// (https://tc39.es/proposal-async-iterator-helpers/#sec-asynciteratorprototype.map) up to the Await. Answers null when
    /// the step failed, having rejected the capability through <see cref="RejectSourceStep"/>. See
    /// <see cref="IteratorInstance.TryCallNextMethod"/>.
    /// </summary>
    protected JsPromise? CallIteratorNext(PromiseCapability promiseCapability)
    {
        var stepped = false;
        try
        {
            if (!Iterated.TryCallNextMethod(Realm, out var answer, out var error))
            {
                RejectSourceStep(promiseCapability, error);
            }

            stepped = true;
            return answer;
        }
        finally
        {
            if (!stepped)
            {
                // An interruption of the source's own step does not close the source either.
                End();
            }
        }
    }

    /// <summary>
    /// The helper's <c>? IteratorComplete(next)</c> on what the source's step settled to. Answers true, with the result,
    /// when the source has a value. Otherwise the helper is over: a done result completes it, and one that is not an
    /// object, or whose <c>done</c> throws, rejects it through <see cref="RejectSourceStep"/>.
    /// </summary>
    protected bool TryCompleteStep(JsValue next, PromiseCapability promiseCapability, [NotNullWhen(true)] out ObjectInstance? result)
    {
        result = next as ObjectInstance;
        if (result is null)
        {
            RejectSourceStep(promiseCapability, Realm.Intrinsics.TypeError.Construct("Iterator result is not an object"));
            return false;
        }

        bool done;
        try
        {
            done = TypeConverter.ToBoolean(result.Get(CommonProperties.Done));
        }
        catch (Exception ex) when (ThrowCompletion.Is(ex))
        {
            RejectSourceStep(promiseCapability, ThrowCompletion.ValueOf(ex, Realm));
            result = null;
            return false;
        }

        if (done)
        {
            ResolveDone(promiseCapability);
            result = null;
            return false;
        }

        return true;
    }

    /// <summary>
    /// The helper's <c>? IteratorValue(next)</c>. Answers false when the <c>value</c> getter threw, having rejected the
    /// capability through <see cref="RejectSourceStep"/>.
    /// </summary>
    protected bool TryGetStepValue(ObjectInstance result, PromiseCapability promiseCapability, out JsValue value)
    {
        try
        {
            value = result.Get(CommonProperties.Value);
            return true;
        }
        catch (Exception ex) when (ThrowCompletion.Is(ex))
        {
            RejectSourceStep(promiseCapability, ThrowCompletion.ValueOf(ex, Realm));
            value = Undefined;
            return false;
        }
    }

    protected ObjectInstance CreateIteratorResult(JsValue value, bool done)
    {
        return IteratorResult.CreateValueIteratorPosition(_engine, value, JsBoolean.Create(done));
    }

    protected JsValue CreateResolvedIteratorResultPromise(Realm realm, JsValue value, bool done)
    {
        var promiseCapability = PromiseConstructor.NewPromiseCapability(_engine, realm.Intrinsics.Promise);
        var result = CreateIteratorResult(value, done);
        promiseCapability.Resolve(result);
        return promiseCapability.PromiseInstance;
    }

    /// <summary>
    /// Helper to resolve promiseCapability with an iterator result {value, done: false},
    /// setting state to SuspendedYield. A helper that is already completed stays completed: a <c>return()</c> that came
    /// in while the step was in flight has closed the source, so the step still answers its value, and a later
    /// <c>next()</c> answers done rather than stepping the closed source again. The state used to go back to
    /// SuspendedYield (sebastienros/jint#4500).
    /// </summary>
    protected void ResolveYield(PromiseCapability promiseCapability, JsValue value)
    {
        if (State != GeneratorState.Completed)
        {
            State = GeneratorState.SuspendedYield;
        }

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
    /// IfAbruptCloseAsyncIterator(value, iterated)
    /// (https://tc39.es/proposal-async-iterator-helpers/#sec-ifabruptcloseasynciterator), for a failure of what the
    /// helper calls with a value — the mapper or predicate, the await of what it answered, flatMap's inner iterator:
    /// closes the source with the throw completion and, once what <c>return</c> answered has settled, rejects with the
    /// error, which nothing the close does replaces. The helper is completed.
    /// </summary>
    protected void RejectWithError(PromiseCapability promiseCapability, JsValue error)
    {
        State = GeneratorState.Completed;
        CloseSource(promiseCapability, CompletionType.Throw, error);
    }

    /// <summary>
    /// <see cref="IteratorInstance.CloseInterrupted"/> for the source, unless it is <see cref="Exhausted"/>. Does nothing
    /// without an <paramref name="interruption"/>.
    /// </summary>
    protected void CloseInterrupted(Exception? interruption)
    {
        if (interruption is null || Exhausted)
        {
            return;
        }

        End();
        Iterated.CloseInterrupted(Realm, interruption);
    }

    /// <summary>
    /// <see cref="IteratorInstance.TryCallAwaited"/> for the source, which a <c>return()</c> of this helper may have closed
    /// in the meantime.
    /// </summary>
    protected bool TryCallAwaited(ICallable callback, JsValue value, PromiseCapability promiseCapability, [NotNullWhen(true)] out JsPromise? answer)
    {
        var counter = Counter;
        Counter++;

        Exception? interruption = null;
        Exception? thrown = null;
        try
        {
            answer = (JsPromise) Realm.Intrinsics.Promise.PromiseResolve(callback.Call(Undefined, new[] { value, (JsValue) counter }));
            interruption = null;
            return true;
        }
        catch (Exception ex) when (ThrowCompletion.Is(ex, out interruption) && ExceptionFilter.Keep(ex, ref thrown))
        {
            interruption = null;
            answer = null;
            RejectWithError(promiseCapability, ThrowCompletion.ValueOf(thrown, Realm));
            return false;
        }
        finally
        {
            CloseInterrupted(interruption);
        }
    }

    /// <summary>
    /// A failure of the source's own step — its <c>next</c> throwing, the promise it answered rejecting or settling to
    /// something other than an object, its <c>done</c> or <c>value</c> throwing. Those are <c>?</c> steps, so the error
    /// completes the helper as it is, and the source is not closed, then or by a later <c>return()</c>
    /// (sebastienros/jint#4439).
    /// </summary>
    protected void RejectSourceStep(PromiseCapability promiseCapability, JsValue error)
    {
        End();
        promiseCapability.Reject(error);
    }

    /// <summary>
    /// The reaction to the source's step promise rejecting: <see cref="RejectSourceStep"/>.
    /// </summary>
    protected ClrFunction CreateSourceStepRejectedHandler(PromiseCapability promiseCapability)
    {
        return ClrFunction.CreateBuiltIn(_engine, "", (_, args) =>
        {
            RejectSourceStep(promiseCapability, args.At(0));
            return Undefined;
        }, 1, PropertyFlag.Configurable);
    }
}

/// <summary>
/// Async iterator helper for map(mapper) - transforms each element.
/// </summary>
internal sealed class AsyncMapIterator : AsyncIteratorHelper
{
    private readonly ICallable _mapper;

    public AsyncMapIterator(Engine engine, Realm realm, IteratorInstance.ObjectIterator iterated, ICallable mapper) : base(engine, realm, iterated)
    {
        _mapper = mapper;
    }

    protected override void ExecuteStep(PromiseCapability promiseCapability)
    {
        var nextPromise = CallIteratorNext(promiseCapability);
        if (nextPromise is null)
        {
            return;
        }

        var self = this;

        var onFulfilled = ClrFunction.CreateBuiltIn(_engine, "", (_, args) =>
        {
            if (!self.TryCompleteStep(args.At(0), promiseCapability, out var iterResultObj)
                || !self.TryGetStepValue(iterResultObj, promiseCapability, out var value))
            {
                return Undefined;
            }

            if (!self.TryCallAwaited(self._mapper, value, promiseCapability, out var mappedPromise))
            {
                return Undefined;
            }

            var onMappedFulfilled = ClrFunction.CreateBuiltIn(self._engine, "", (_, innerArgs) =>
            {
                self.ResolveYield(promiseCapability, innerArgs.At(0));
                return Undefined;
            }, 1, PropertyFlag.Configurable);

            var onMappedRejected = ClrFunction.CreateBuiltIn(self._engine, "", (_, innerArgs) =>
            {
                self.RejectWithError(promiseCapability, innerArgs.At(0));
                return Undefined;
            }, 1, PropertyFlag.Configurable);

            PromiseOperations.PerformPromiseThen(self._engine, mappedPromise, new StepFunctionsContinuation(onMappedFulfilled, onMappedRejected, self));
            return Undefined;
        }, 1, PropertyFlag.Configurable);

        PromiseOperations.PerformPromiseThen(_engine, nextPromise, new StepFunctionsContinuation(onFulfilled, CreateSourceStepRejectedHandler(promiseCapability), this));
    }
}

/// <summary>
/// Async iterator helper for filter(predicate) - returns elements matching the predicate.
/// </summary>
internal sealed class AsyncFilterIterator : AsyncIteratorHelper
{
    private readonly ICallable _predicate;

    public AsyncFilterIterator(Engine engine, Realm realm, IteratorInstance.ObjectIterator iterated, ICallable predicate) : base(engine, realm, iterated)
    {
        _predicate = predicate;
    }

    protected override void ExecuteStep(PromiseCapability promiseCapability)
    {
        FilterNextStep(promiseCapability);
    }

    private void FilterNextStep(PromiseCapability promiseCapability)
    {
        var nextPromise = CallIteratorNext(promiseCapability);
        if (nextPromise is null)
        {
            return;
        }

        var self = this;

        var onFulfilled = ClrFunction.CreateBuiltIn(_engine, "", (_, args) =>
        {
            if (!self.TryCompleteStep(args.At(0), promiseCapability, out var iterResultObj)
                || !self.TryGetStepValue(iterResultObj, promiseCapability, out var value))
            {
                return Undefined;
            }

            if (!self.TryCallAwaited(self._predicate, value, promiseCapability, out var selectedPromise))
            {
                return Undefined;
            }

            var onSelectedFulfilled = ClrFunction.CreateBuiltIn(self._engine, "", (_, innerArgs) =>
            {
                var resolvedSelected = innerArgs.At(0);
                if (TypeConverter.ToBoolean(resolvedSelected))
                {
                    self.ResolveYield(promiseCapability, value);
                }
                else
                {
                    // Value didn't pass filter, try the next one
                    self.FilterNextStep(promiseCapability);
                }
                return Undefined;
            }, 1, PropertyFlag.Configurable);

            var onSelectedRejected = ClrFunction.CreateBuiltIn(self._engine, "", (_, innerArgs) =>
            {
                self.RejectWithError(promiseCapability, innerArgs.At(0));
                return Undefined;
            }, 1, PropertyFlag.Configurable);

            PromiseOperations.PerformPromiseThen(self._engine, selectedPromise, new StepFunctionsContinuation(onSelectedFulfilled, onSelectedRejected, self));
            return Undefined;
        }, 1, PropertyFlag.Configurable);

        PromiseOperations.PerformPromiseThen(_engine, nextPromise, new StepFunctionsContinuation(onFulfilled, CreateSourceStepRejectedHandler(promiseCapability), this));
    }
}

/// <summary>
/// Async iterator helper for take(limit) - returns the first N elements.
/// </summary>
internal sealed class AsyncTakeIterator : AsyncIteratorHelper
{
    private readonly long _limit;
    private long _taken;

    public AsyncTakeIterator(Engine engine, Realm realm, IteratorInstance.ObjectIterator iterated, long limit) : base(engine, realm, iterated)
    {
        _limit = limit;
        _taken = 0;
    }

    protected override void ExecuteStep(PromiseCapability promiseCapability)
    {
        if (_taken >= _limit)
        {
            // https://tc39.es/proposal-async-iterator-helpers/#sec-asynciteratorprototype.take step 6.b.i: Return
            // ? AsyncIteratorClose(iterated, NormalCompletion(undefined)). The step finishes once what `return` answered
            // has settled, and fails if it threw, rejected or answered something other than an object.
            State = GeneratorState.Completed;
            CloseSource(promiseCapability, CompletionType.Normal, CreateIteratorResult(Undefined, done: true));
            return;
        }

        var nextPromise = CallIteratorNext(promiseCapability);
        if (nextPromise is null)
        {
            return;
        }

        var self = this;

        var onFulfilled = ClrFunction.CreateBuiltIn(_engine, "", (_, args) =>
        {
            if (self.TryCompleteStep(args.At(0), promiseCapability, out var iterResultObj)
                && self.TryGetStepValue(iterResultObj, promiseCapability, out var value))
            {
                self._taken++;
                self.ResolveYield(promiseCapability, value);
            }

            return Undefined;
        }, 1, PropertyFlag.Configurable);

        PromiseOperations.PerformPromiseThen(_engine, nextPromise, new StepFunctionsContinuation(onFulfilled, CreateSourceStepRejectedHandler(promiseCapability), this));
    }
}

/// <summary>
/// Async iterator helper for drop(limit) - skips the first N elements.
/// </summary>
internal sealed class AsyncDropIterator : AsyncIteratorHelper
{
    private long _remaining;
    private bool _dropping;

    public AsyncDropIterator(Engine engine, Realm realm, IteratorInstance.ObjectIterator iterated, long limit) : base(engine, realm, iterated)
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
        var nextPromise = CallIteratorNext(promiseCapability);
        if (nextPromise is null)
        {
            return;
        }

        var self = this;

        var onFulfilled = ClrFunction.CreateBuiltIn(_engine, "", (_, args) =>
        {
            if (!self.TryCompleteStep(args.At(0), promiseCapability, out var iterResultObj))
            {
                return Undefined;
            }

            if (self._dropping)
            {
                self._remaining--;
                if (self._remaining <= 0)
                {
                    self._dropping = false;
                }

                // Skip this value, continue dropping: a dropped step reads only `done`.
                self.DropStep(promiseCapability);
                return Undefined;
            }

            if (self.TryGetStepValue(iterResultObj, promiseCapability, out var value))
            {
                self.ResolveYield(promiseCapability, value);
            }

            return Undefined;
        }, 1, PropertyFlag.Configurable);

        PromiseOperations.PerformPromiseThen(_engine, nextPromise, new StepFunctionsContinuation(onFulfilled, CreateSourceStepRejectedHandler(promiseCapability), this));
    }
}

/// <summary>
/// Async iterator helper for flatMap(mapper) - maps and flattens one level.
/// </summary>
internal sealed class AsyncFlatMapIterator : AsyncIteratorHelper
{
    private readonly ICallable _mapper;
    private IteratorInstance.ObjectIterator? _innerIterator;

    public AsyncFlatMapIterator(Engine engine, Realm realm, IteratorInstance.ObjectIterator iterated, ICallable mapper) : base(engine, realm, iterated)
    {
        _mapper = mapper;
    }

    /// <summary>
    /// return() with an inner iterator open closes that one first, with the return completion, and awaits what its
    /// <c>return</c> answered; only then is the source closed. When the inner close completes, the source is closed with
    /// the return completion as the base <see cref="AsyncIteratorHelper.Return"/> does; when it raises an error, the
    /// source is closed with that throw completion, and the error is what return() rejects with. That is the order
    /// tc39/proposal-async-iterator-helpers#30 settled on, and what a nested <c>for await</c> does, since the proposal's
    /// own text for this step is stale (it calls the sync IteratorClose with its arguments swapped). The inner iterator
    /// used to be closed synchronously, so a rejection or an answer that is not an object from its <c>return</c> was
    /// lost, and the source was closed before the inner close had settled (sebastienros/jint#4500).
    /// </summary>
    public override JsValue Return(Realm realm)
    {
        State = GeneratorState.Completed;

        var promiseCapability = PromiseConstructor.NewPromiseCapability(_engine, realm.Intrinsics.Promise);
        var doneResult = CreateIteratorResult(Undefined, done: true);

        // An inner iterator on a source that is already Exhausted belongs to a step that was in flight when an earlier
        // return() closed the source: the helper was completed then, so it closes nothing now, the source a second time
        // least of all.
        var inner = _innerIterator;
        if (inner is null || Exhausted)
        {
            _innerIterator = null;
            CloseSource(promiseCapability, CompletionType.Return, doneResult);
            return promiseCapability.PromiseInstance;
        }

        // The source is spoken for from here: a second return() while the inner close is in flight finds it Exhausted
        // and resolves at once, as a completed helper does, rather than closing the source ahead of this one.
        _innerIterator = null;
        Exhausted = true;
        var innerClosed = false;
        Exception? interruption = null;
        try
        {
            inner.AsyncIteratorClose(Realm, CompletionType.Return, CloseSourceAfterInner, promiseCapability);
        }
        catch (Exception ex) when (Interruption.Note(ex, out interruption))
        {
            throw;
        }
        finally
        {
            if (interruption is not null && !innerClosed)
            {
                Iterated.CloseInterrupted(Realm, interruption);
            }
        }

        return promiseCapability.PromiseInstance;

        void CloseSourceAfterInner(JsValue? innerError)
        {
            innerClosed = true;
            if (innerError is null)
            {
                Iterated.AsyncIteratorClose(Realm, CompletionType.Return, doneResult, promiseCapability);
            }
            else
            {
                Iterated.AsyncIteratorClose(Realm, CompletionType.Throw, innerError, promiseCapability);
            }
        }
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
            JsPromise? innerPromise = null;
            JsValue? stepError;
            Exception? stepInterruption = null;
            try
            {
                _innerIterator.TryCallNextMethod(Realm, out innerPromise, out stepError);
                stepInterruption = null;
            }
            catch (Exception ex) when (Interruption.Note(ex, out stepInterruption))
            {
                throw;
            }
            finally
            {
                if (innerPromise is null)
                {
                    // The inner iterator is not closed, then or by a later return() (sebastienros/jint#4500).
                    _innerIterator = null;
                    CloseInterrupted(stepInterruption);
                }
            }

            if (innerPromise is null)
            {
                // IfAbruptCloseAsyncIterator(innerNextPromise, iterated)
                // (https://tc39.es/proposal-async-iterator-helpers/#sec-asynciteratorprototype.flatmap), and the same for
                // innerNext, whose Await reads a promise's constructor in PromiseResolve.
                RejectWithError(promiseCapability, stepError!);
                return;
            }

            var self = this;

            var onInnerFulfilled = ClrFunction.CreateBuiltIn(_engine, "", (_, args) =>
            {
                Exception? interruption = null;
                Exception? thrown = null;
                try
                {
                    var iterResult = args.At(0);
                    if (iterResult is not ObjectInstance iterResultObj)
                    {
                        // IteratorComplete(innerNext) on something other than an object fails the step, as for await's
                        // check does, and IfAbruptCloseAsyncIterator closes the outer iterator. It used to count as the
                        // inner iterator's end (sebastienros/jint#4439).
                        self._innerIterator = null;
                        self.RejectWithError(promiseCapability, self.Realm.Intrinsics.TypeError.Construct("Iterator result is not an object"));
                        return Undefined;
                    }

                    var done = TypeConverter.ToBoolean(iterResultObj.Get(CommonProperties.Done));
                    if (done)
                    {
                        self._innerIterator = null;
                        self.FlatMapStep(promiseCapability);
                        interruption = null;
                        return Undefined;
                    }

                    var value = iterResultObj.Get(CommonProperties.Value);
                    self.ResolveYield(promiseCapability, value);
                    interruption = null;
                    return Undefined;
                }
                catch (Exception ex) when (ThrowCompletion.Is(ex, out interruption) && ExceptionFilter.Keep(ex, ref thrown))
                {
                    interruption = null;
                    self._innerIterator = null;
                    self.RejectWithError(promiseCapability, ThrowCompletion.ValueOf(thrown, self.Realm));
                    return Undefined;
                }
                finally
                {
                    if (interruption is not null)
                    {
                        self._innerIterator = null;
                        self.CloseInterrupted(interruption);
                    }
                }
            }, 1, PropertyFlag.Configurable);

            var onInnerRejected = ClrFunction.CreateBuiltIn(_engine, "", (_, args) =>
            {
                self._innerIterator = null;
                self.RejectWithError(promiseCapability, args.At(0));
                return Undefined;
            }, 1, PropertyFlag.Configurable);

            PromiseOperations.PerformPromiseThen(_engine, innerPromise, new StepFunctionsContinuation(onInnerFulfilled, onInnerRejected, this));
            return;
        }

        // Get next from outer iterator
        var nextPromise = CallIteratorNext(promiseCapability);
        if (nextPromise is null)
        {
            return;
        }

        var outerSelf = this;

        var onFulfilled = ClrFunction.CreateBuiltIn(_engine, "", (_, args) =>
        {
            if (!outerSelf.TryCompleteStep(args.At(0), promiseCapability, out var iterResultObj)
                || !outerSelf.TryGetStepValue(iterResultObj, promiseCapability, out var value))
            {
                return Undefined;
            }

            if (!outerSelf.TryCallAwaited(outerSelf._mapper, value, promiseCapability, out var mappedPromise))
            {
                return Undefined;
            }

            var onMappedFulfilled = ClrFunction.CreateBuiltIn(outerSelf._engine, "", (_, innerArgs) =>
            {
                Exception? interruption = null;
                Exception? thrown = null;
                try
                {
                    // GetIteratorFlattenable(mapped, async): a TypeError for anything that is not an object, a
                    // string included; then @@asyncIterator, else @@iterator behind CreateAsyncFromSyncIterator, so
                    // that each value a sync iterable answers is awaited (sebastienros/jint#4439), else the object
                    // itself. IfAbruptCloseAsyncIterator(innerIterator, iterated) is the catch below.
                    outerSelf._innerIterator = AsyncIteratorConstructor.GetIteratorFlattenable(
                        outerSelf._engine,
                        outerSelf.Realm,
                        innerArgs.At(0),
                        "flatMap mapper must return an iterable or iterator");
                    outerSelf.FlatMapStep(promiseCapability);
                    interruption = null;
                    return Undefined;
                }
                catch (Exception ex) when (ThrowCompletion.Is(ex, out interruption) && ExceptionFilter.Keep(ex, ref thrown))
                {
                    interruption = null;
                    outerSelf.RejectWithError(promiseCapability, ThrowCompletion.ValueOf(thrown, outerSelf.Realm));
                    return Undefined;
                }
                finally
                {
                    outerSelf.CloseInterrupted(interruption);
                }
            }, 1, PropertyFlag.Configurable);

            var onMappedRejected = ClrFunction.CreateBuiltIn(outerSelf._engine, "", (_, innerArgs) =>
            {
                outerSelf.RejectWithError(promiseCapability, innerArgs.At(0));
                return Undefined;
            }, 1, PropertyFlag.Configurable);

            PromiseOperations.PerformPromiseThen(outerSelf._engine, mappedPromise, new StepFunctionsContinuation(onMappedFulfilled, onMappedRejected, outerSelf));
            return Undefined;
        }, 1, PropertyFlag.Configurable);

        PromiseOperations.PerformPromiseThen(_engine, nextPromise, new StepFunctionsContinuation(onFulfilled, CreateSourceStepRejectedHandler(promiseCapability), this));
    }
}
