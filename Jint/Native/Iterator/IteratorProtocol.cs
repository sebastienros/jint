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
    internal static void AddEntriesFromIterable(Realm realm, ObjectInstance target, IteratorRecord iterable, ICallable adder)
    {
        var invoker = CallbackInvoker.Rent(target.Engine, adder, 2);

        Exception? interruption = null;
        try
        {
            while (iterable.TryIteratorStepValue(out var temp))
            {
                var oi = temp as ObjectInstance;
                if (oi is null)
                {
                    Throw.TypeError(realm, "iterator's value must be an object");
                }

                var k = oi.Get(JsString.NumberZeroString);
                var v = oi.Get(JsString.NumberOneString);

                invoker.Call(target, k, v);
            }
        }
        catch (Exception e) when (Interruption.Note(e, out interruption))
        {
            throw;
        }
        finally
        {
            invoker.Return();

            // Steps 2.c/2.e/2.g/2.i close; step 2.a's own abrupt completion does not, and [[Done]] is
            // what tells the two apart on every iteration, not just the first.
            iterable.CloseIfNotDone(CompletionType.Throw, interruption);
        }
    }
}
