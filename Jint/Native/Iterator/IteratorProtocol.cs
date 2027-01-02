using Jint.Native.Object;
using Jint.Native.Promise;
using Jint.Runtime;

namespace Jint.Native.Iterator;

/// <summary>
/// Handles looping of iterator values, sub-classes can use to implement wanted actions.
/// </summary>
internal abstract class IteratorProtocol
{
    private readonly Engine _engine;
    private readonly int _argCount;
    private IteratorRecord _iterator;

    protected IteratorProtocol(
        Engine engine,
        IteratorRecord iterator,
        int argCount)
    {
        _engine = engine;
        _iterator = iterator;
        _argCount = argCount;
    }

    internal void Execute()
    {
        var args = _engine._jsValueArrayPool.RentArray(_argCount);
        Exception? interruption = null;
        try
        {
            while (_iterator.TryIteratorStepValue(out var currentValue))
            {
                ProcessItem(args, currentValue);
            }
        }
        catch (Exception e) when (Interruption.Note(e, out interruption))
        {
            throw;
        }
        finally
        {
            _engine._jsValueArrayPool.ReturnArray(args);

            // Only ProcessItem is the caller's own abrupt completion; a failure inside the step has
            // set the record's [[Done]] and must propagate unclosed (IteratorStepValue).
            _iterator.CloseIfNotDone(CompletionType.Throw, interruption);
        }

        IterationEnd();
    }

    protected virtual void IterationEnd()
    {
    }

    protected abstract void ProcessItem(JsValue[] arguments, JsValue currentValue);

    /// <summary>
    /// https://tc39.es/ecma262/#sec-add-entries-from-iterable
    /// The error for an entry that is no object belongs to <paramref name="realm"/>, that of the function that adds them.
    /// </summary>
    internal static void AddEntriesFromIterable<TAdder>(Realm realm, Engine engine, IteratorRecord iterable, TAdder adder)
        where TAdder : struct, IEntryAdder
    {
        Exception? interruption = null;
        try
        {
            while (iterable.TryIteratorStepValue(out var temp))
            {
                JsValue k;
                JsValue v;
                if (temp is JsArray pair)
                {
                    k = pair.Get(0);
                    v = pair.Get(1);
                }
                else
                {
                    var oi = temp as ObjectInstance;
                    if (oi is null)
                    {
                        Throw.TypeError(realm, "iterator's value must be an object");
                    }

                    k = oi.Get(JsString.NumberZeroString);
                    v = oi.Get(JsString.NumberOneString);
                }

                adder.Add(k, v);

                // a callback has asked already, in its invoker
                if (typeof(TAdder) != typeof(EntryCallback))
                {
                    engine.CheckAmortizedConstraintsAfterNativeStep();
                }
            }
        }
        catch (Exception e) when (Interruption.Note(e, out interruption))
        {
            throw;
        }
        finally
        {
            // Steps 2.c/2.e/2.g/2.i close; step 2.a's own abrupt completion does not, and [[Done]] is
            // what tells the two apart on every iteration, not just the first.
            iterable.CloseIfNotDone(CompletionType.Throw, interruption);
        }
    }

    /// <summary>
    /// <see cref="AddEntriesFromIterable{TAdder}"/> with an adder that script gave.
    /// </summary>
    internal static void AddEntriesFromIterable(Realm realm, ObjectInstance target, IteratorRecord iterable, ICallable adder)
    {
        var invoker = CallbackInvoker.Rent(target.Engine, adder, 2);
        try
        {
            AddEntriesFromIterable(realm, target.Engine, iterable, new EntryCallback(target, invoker));
        }
        finally
        {
            invoker.Return();
        }
    }

    /// <summary>
    /// The steps of https://tc39.es/ecma262/#sec-set-iterable and https://tc39.es/ecma262/#sec-weakset-iterable that
    /// follow the read of the adder: get the iterator and hand each of its values to <paramref name="adder"/>.
    /// <paramref name="builtInAdder"/> does what <paramref name="originalAdder"/> does, without a call, and no script.
    /// </summary>
    internal static void AddValuesFromIterable<TAdder>(
        Realm realm,
        ObjectInstance target,
        JsValue iterable,
        ICallable adder,
        ICallable originalAdder,
        TAdder builtInAdder)
        where TAdder : struct, IValueAdder
    {
        var engine = target.Engine;
        var isOriginal = ReferenceEquals(adder, originalAdder);

        // Read an array by index in place of its iterator while that is unobservable: the built-in adder, the
        // built-in iterator, and no `return` for a throwing adder's IteratorClose to call. Each step makes the one
        // %ArrayIteratorPrototype%.next would (https://tc39.es/ecma262/#sec-%arrayiteratorprototype%.next): the
        // length read again, so a getter that grows or shrinks the array is seen, and a hole read as undefined,
        // which the adder of a WeakSet refuses (sebastienros/jint#4761).
        JsValue? iteratorMethod = null;
        if (isOriginal
            && iterable is JsArray array
            && array.HasOriginalIterator(out iteratorMethod)
            && (!engine._builtinIteratorChainMayHaveReturn || array.OriginalIteratorInheritsNoReturnMethod))
        {
            for (uint index = 0; index < array.GetLength(); index++)
            {
                // Check constraints periodically so a huge source array cannot run uninterrupted.
                if (index > 0 && index % Engine.ConstraintCheckInterval == 0)
                {
                    engine.Constraints.Check();
                }

                builtInAdder.Add(array.GetElement(index));
                engine.CheckAmortizedConstraintsAfterNativeStep();
            }

            return;
        }

        if (!iterable.TryGetIteratorFromRead(realm, iteratorMethod, out var iterator))
        {
            Throw.TypeError(realm, "The value is not iterable");
        }

        var record = new IteratorRecord(iterator);
        var invoker = isOriginal ? default : CallbackInvoker.Rent(engine, adder, 1);
        Exception? interruption = null;
        try
        {
            while (record.TryIteratorStepValue(out var nextValue))
            {
                if (isOriginal)
                {
                    builtInAdder.Add(nextValue);
                    engine.CheckAmortizedConstraintsAfterNativeStep();
                }
                else
                {
                    invoker.Call(target, nextValue);
                }
            }
        }
        catch (Exception e) when (Interruption.Note(e, out interruption))
        {
            throw;
        }
        finally
        {
            invoker.Return();

            // Step 8.d closes for the adder's own abrupt completion (step 8.c); step 8.a's does
            // not, and [[Done]] is what tells the two apart on every iteration, not just the first.
            record.CloseIfNotDone(CompletionType.Throw, interruption);
        }
    }

    private readonly struct EntryCallback : IEntryAdder
    {
        private readonly ObjectInstance _target;
        private readonly CallbackInvoker _invoker;

        internal EntryCallback(ObjectInstance target, CallbackInvoker invoker)
        {
            _target = target;
            _invoker = invoker;
        }

        public void Add(JsValue key, JsValue value) => _invoker.Call(_target, key, value);
    }
}

/// <summary>
/// What <see cref="IteratorProtocol"/> does with each entry of an iterable. A struct, so that the loop is compiled for it.
/// </summary>
internal interface IEntryAdder
{
    void Add(JsValue key, JsValue value);
}

/// <summary>
/// What <see cref="IteratorProtocol"/> does with each value of an iterable. A struct, so that the loop is compiled for it.
/// </summary>
internal interface IValueAdder
{
    void Add(JsValue value);
}
