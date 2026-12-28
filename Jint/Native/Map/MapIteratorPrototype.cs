using Jint.Native.Iterator;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;

namespace Jint.Native.Map;

/// <summary>
/// https://tc39.es/ecma262/#sec-%mapiteratorprototype%-object
/// </summary>
[JsObject(UseShape = true)]
internal sealed partial class MapIteratorPrototype : IteratorPrototype
{
    [JsSymbol("ToStringTag", Flags = PropertyFlag.Configurable)] private static readonly JsString MapIteratorToStringTag = new("Map Iterator");

    internal MapIteratorPrototype(
        Engine engine,
        Realm realm,
        IteratorPrototype iteratorPrototype) : base(engine, realm, iteratorPrototype, IteratorBrand.Map)
    {
    }

    protected override void Initialize()
    {
        CreateProperties_Generated();
        CreateSymbols_Generated();
    }

    [JsFunction(Name = "next", CaptureField = nameof(_originalNextFunction))]
    private JsValue NextHandler(JsValue thisObject) => Next(thisObject, IteratorBrand.Map);

    internal IteratorInstance ConstructEntryIterator(JsMap map) => Construct(map, KeyedCollectionIteratorKind.KeyAndValue);

    internal IteratorInstance ConstructKeyIterator(JsMap map) => Construct(map, KeyedCollectionIteratorKind.Key);

    internal IteratorInstance ConstructValueIterator(JsMap map) => Construct(map, KeyedCollectionIteratorKind.Value);

    private KeyedCollectionIterator Construct(JsMap map, KeyedCollectionIteratorKind kind)
        => new(_engine, map._data, kind, prototype: this, IteratorBrand.Map);
}
