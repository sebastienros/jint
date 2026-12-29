using Jint.Native.Function;
using Jint.Native.Iterator;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;

namespace Jint.Native.WeakMap;

internal sealed class WeakMapConstructor : Constructor
{
    private static readonly JsString _functionName = new JsString("WeakMap");

    internal WeakMapConstructor(
        Engine engine,
        Realm realm,
        FunctionPrototype prototype,
        ObjectPrototype objectPrototype)
        : base(engine, realm, _functionName)
    {
        _prototype = prototype;
        PrototypeObject = new WeakMapPrototype(engine, realm, this, objectPrototype);
        _length = new PropertyDescriptor(0, PropertyFlag.Configurable);
        _prototypeDescriptor = new PropertyDescriptor(PrototypeObject, PropertyFlag.AllForbidden);
    }

    public WeakMapPrototype PrototypeObject { get; }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-weakmap-iterable
    /// </summary>
    public override ObjectInstance Construct(JsCallArguments arguments, JsValue newTarget)
    {
        if (newTarget.IsUndefined())
        {
            Throw.TypeError(_realm, $"Constructor {GetOwnFunctionNameForMessage()} requires 'new'");
        }

        var map = OrdinaryCreateFromConstructor(
            newTarget,
            static intrinsics => intrinsics.WeakMap.PrototypeObject,
            static (Engine engine, Realm _, object? _) => new JsWeakMap(engine));
        if (arguments.Length > 0 && !arguments[0].IsNullOrUndefined())
        {
            // Steps 5 and 6 come before step 7 asks for the iterator.
            var adder = map.Get("set") as ICallable;
            if (adder is null)
            {
                Throw.TypeError(_realm, "set must be callable");
            }

            var iterator = arguments.At(0).GetIterator(_realm);

            IteratorProtocol.AddEntriesFromIterable(_realm, map, iterator, adder);
        }

        return map;
    }
}
