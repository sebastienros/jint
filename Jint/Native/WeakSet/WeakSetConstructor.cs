using Jint.Native.Function;
using Jint.Native.Iterator;
using Jint.Native.Object;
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
            if (adder is null)
            {
                Throw.TypeError(_realm, "add must be callable");
            }

            IteratorProtocol.AddValuesFromIterable(
                _realm,
                set,
                arg1,
                adder,
                _realm.Intrinsics.WeakSet.PrototypeObject.OriginalAddFunction,
                new ValueAdder(set));
        }

        return set;
    }

    /// <summary>What the original <c>WeakSet.prototype.add</c> does, which runs no script.</summary>
    private readonly struct ValueAdder : IValueAdder
    {
        private readonly JsWeakSet _set;

        internal ValueAdder(JsWeakSet set)
        {
            _set = set;
        }

        public void Add(JsValue value) => _set.WeakSetAdd(value);
    }
}
