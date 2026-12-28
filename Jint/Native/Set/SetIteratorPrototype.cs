using Jint.Native.Iterator;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;

namespace Jint.Native.Set;

/// <summary>
/// https://tc39.es/ecma262/#sec-%setiteratorprototype%-object
/// </summary>
[JsObject(UseShape = true)]
internal sealed partial class SetIteratorPrototype : IteratorPrototype
{
    [JsSymbol("ToStringTag", Flags = PropertyFlag.Configurable)] private static readonly JsString SetIteratorToStringTag = new("Set Iterator");

    internal SetIteratorPrototype(
        Engine engine,
        Realm realm,
        IteratorPrototype iteratorPrototype) : base(engine, realm, iteratorPrototype, IteratorBrand.Set)
    {
    }

    protected override void Initialize()
    {
        CreateProperties_Generated();
        CreateSymbols_Generated();
    }

    [JsFunction(Name = "next", CaptureField = nameof(_originalNextFunction))]
    private JsValue NextHandler(JsValue thisObject) => Next(thisObject, IteratorBrand.Set);

    internal IteratorInstance ConstructEntryIterator(JsSet set) => Construct(set, KeyedCollectionIteratorKind.KeyAndValue);

    internal IteratorInstance ConstructValueIterator(JsSet set) => Construct(set, KeyedCollectionIteratorKind.Key);

    private KeyedCollectionIterator Construct(JsSet set, KeyedCollectionIteratorKind kind)
        => new(_engine, set._data, kind, prototype: this, IteratorBrand.Set);
}
