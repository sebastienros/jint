#pragma warning disable CA1859 // Use concrete types when possible for improved performance -- most of constructor methods return JsValue

using Jint.Native.Function;
using Jint.Native.Iterator;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;

namespace Jint.Native.Map;

[JsObject(UseShape = true)]
public sealed partial class MapConstructor : Constructor
{
    private static readonly JsString _functionName = new("Map");

    internal MapConstructor(
        Engine engine,
        Realm realm,
        FunctionPrototype functionPrototype,
        ObjectPrototype objectPrototype)
        : base(engine, realm, _functionName)
    {
        _prototype = functionPrototype;
        PrototypeObject = new MapPrototype(engine, realm, this, objectPrototype);
        _length = new PropertyDescriptor(0, PropertyFlag.Configurable);
        _prototypeDescriptor = new PropertyDescriptor(PrototypeObject, PropertyFlag.AllForbidden);
    }

    private MapPrototype PrototypeObject { get; }

    protected override void Initialize()
    {
        CreateProperties_Generated();
        CreateSymbols_Generated();
    }

    public JsMap Construct() => ConstructMap(this, capacity: 0);

    /// <summary>
    /// https://tc39.es/ecma262/#sec-map-iterable
    /// </summary>
    public override ObjectInstance Construct(JsCallArguments arguments, JsValue newTarget)
    {
        var map = ConstructMap(newTarget, KeyedCollectionData.GetInitialCapacity(arguments.At(0)));

        if (arguments.Length > 0 && !arguments[0].IsNullOrUndefined())
        {
            // Steps 5 and 6 come before step 7 asks for the iterator.
            var adder = ((ObjectInstance) map).Get("set") as ICallable;
            if (adder is null)
            {
                Throw.TypeError(_realm, "set must be callable");
            }

            var iterator = arguments.At(0).GetIterator(_realm);

            if (ReferenceEquals(adder, _realm.Intrinsics.Map.PrototypeObject.OriginalSetFunction))
            {
                IteratorProtocol.AddEntriesFromIterable(_realm, _engine, iterator, new EntryAdder(map));
            }
            else
            {
                IteratorProtocol.AddEntriesFromIterable(_realm, map, iterator, adder);
            }
        }

        return map;
    }

    private JsMap ConstructMap(JsValue newTarget, int capacity)
    {
        if (newTarget.IsUndefined())
        {
            Throw.TypeError(_realm, $"Constructor {GetOwnFunctionNameForMessage()} requires 'new'");
        }

        if (ReferenceEquals(newTarget, this))
        {
            return new JsMap(_engine, capacity)
            {
                _prototype = PrototypeObject
            };
        }

        var map = OrdinaryCreateFromConstructor(
            newTarget,
            static intrinsics => intrinsics.Map.PrototypeObject,
            static (Engine engine, Realm _, object? _) => new JsMap(engine));

        return map;
    }


    /// <summary>
    /// https://tc39.es/proposal-array-grouping/#sec-map.groupby
    /// </summary>
    [JsFunction]
    private JsValue GroupBy(JsValue thisObject, JsValue items, JsValue callbackfn)
    {
        var grouping = GroupByHelper.GroupBy(_engine, _realm, items, callbackfn, mapMode: true);
        var map = (JsMap) Construct(_realm.Intrinsics.Map);
        foreach (var pair in grouping)
        {
            map.Set(pair.Key, pair.Value);
        }

        return map;
    }

    [JsSymbolAccessor("Species")]
    private static JsValue Species(JsValue thisObject)
    {
        return thisObject;
    }

    /// <summary>What the original <c>Map.prototype.set</c> does, which runs no script.</summary>
    private readonly struct EntryAdder : IEntryAdder
    {
        private readonly JsMap _map;

        internal EntryAdder(JsMap map)
        {
            _map = map;
        }

        public void Add(JsValue key, JsValue value) => _map.Set(key, value);
    }
}
