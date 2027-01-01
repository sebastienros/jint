using Jint.Native.Function;
using Jint.Native.Iterator;
using Jint.Native.Object;
using Jint.Native.Promise;
using Jint.Runtime;
using Jint.Runtime.Descriptors;

namespace Jint.Native.WeakSet;

internal sealed class WeakSetConstructor : Constructor
{
    private static readonly JsString _functionName = new("WeakSet");

    internal WeakSetConstructor(
        Engine engine,
        Realm realm,
        FunctionPrototype functionPrototype,
        ObjectPrototype objectPrototype)
        : base(engine, realm, _functionName)
    {
        _prototype = functionPrototype;
        PrototypeObject = new WeakSetPrototype(engine, realm, this, objectPrototype);
        _length = new PropertyDescriptor(0, PropertyFlag.Configurable);
        _prototypeDescriptor = new PropertyDescriptor(PrototypeObject, PropertyFlag.AllForbidden);
    }

    private WeakSetPrototype PrototypeObject { get; }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-weakset-iterable
    /// </summary>
    public override ObjectInstance Construct(JsCallArguments arguments, JsValue newTarget)
    {
        if (newTarget.IsUndefined())
        {
            Throw.TypeError(_realm, $"Constructor {GetOwnFunctionNameForMessage()} requires 'new'");
        }

        var set = OrdinaryCreateFromConstructor(
            newTarget,
            static intrinsics => intrinsics.WeakSet.PrototypeObject,
            static (Engine engine, Realm _, object? _) => new JsWeakSet(engine));

        var arg1 = arguments.At(0);
        if (!arg1.IsNullOrUndefined())
        {
            var adder = set.Get("add") as ICallable;

            // Read an array by index in place of its iterator while that is unobservable: the built-in adder, the
            // built-in iterator, and no `return` for a throwing adder's IteratorClose to call. Each step makes the one
            // %ArrayIteratorPrototype%.next would (https://tc39.es/ecma262/#sec-%arrayiteratorprototype%.next): the
            // length read again, so a getter that grows or shrinks the array is seen, and a hole read as undefined,
            // which the adder refuses (https://tc39.es/ecma262/#sec-weakset-iterable, sebastienros/jint#4761).
            JsValue? iteratorMethod = null;
            if (arg1 is JsArray array
                && ReferenceEquals(adder, _engine.Realm.Intrinsics.WeakSet.PrototypeObject.OriginalAddFunction)
                && array.HasOriginalIterator(out iteratorMethod)
                && (!_engine._builtinIteratorChainMayHaveReturn || array.OriginalIteratorInheritsNoReturnMethod))
            {
                for (uint index = 0; index < array.GetLength(); index++)
                {
                    // Check constraints periodically so a huge source array cannot run uninterrupted.
                    if (index > 0 && index % Engine.ConstraintCheckInterval == 0)
                    {
                        _engine.Constraints.Check();
                    }

                    set.WeakSetAdd(array.GetElement(index));
                }

                return set;
            }

            if (adder is null)
            {
                Throw.TypeError(_realm, "add must be callable");
            }

            if (!arg1.TryGetIteratorFromRead(_realm, iteratorMethod, out var iterator))
            {
                Throw.TypeError(_realm, "The value is not iterable");
            }

            var iterable = new IteratorRecord(iterator);
            Exception? interruption = null;
            try
            {
                var args = new JsValue[1];
                var iterations = 0;
                while (iterable.TryIteratorStepValue(out var nextValue))
                {
                    // Check constraints periodically so a huge (or native-backed) iterable cannot run uninterrupted.
                    if (++iterations % Engine.ConstraintCheckInterval == 0)
                    {
                        _engine.Constraints.Check();
                    }

                    args[0] = nextValue;
                    adder.Call(set, args);
                    _engine.CheckAmortizedConstraintsAfterNativeStep();
                }
            }
            catch (Exception e) when (Interruption.Note(e, out interruption))
            {
                throw;
            }
            finally
            {
                // Step 8.d closes for the adder's own abrupt completion (step 8.c); step 8.a's does
                // not, and [[Done]] is what tells the two apart on every iteration, not just the first.
                iterable.CloseIfNotDone(CompletionType.Throw, interruption);
            }
        }

        return set;
    }
}
