using System.Diagnostics.CodeAnalysis;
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

    internal IteratorInstance ConstructEntryIterator(JsSet set)
    {
        var instance = new SetIterator(Engine, set, keyAndValue: true);
        return instance;
    }

    internal IteratorInstance ConstructValueIterator(JsSet set)
    {
        var instance = new SetIterator(Engine, set, keyAndValue: false);
        return instance;
    }

    /// <summary>
    /// The iterator of https://tc39.es/ecma262/#sec-createsetiterator, over a Set's values or its entries.
    /// </summary>
    private sealed class SetIterator : KeyedCollectionIterator
    {
        private readonly bool _keyAndValue;

        public SetIterator(Engine engine, JsSet set, bool keyAndValue) : base(engine, set._data, IteratorBrand.Set)
        {
            _prototype = engine.Realm.Intrinsics.SetIteratorPrototype;
            _keyAndValue = keyAndValue;
        }

        public override bool TryIteratorStep(out ObjectInstance nextItem)
        {
            var stepped = TryStepValue(out var value);
            nextItem = IteratorResult.CreateValueIteratorPosition(_engine, value, JsBoolean.Create(!stepped));
            return stepped;
        }

        /// <summary>
        /// %SetIteratorPrototype%.next (https://tc39.es/ecma262/#sec-%setiteratorprototype%.next), without the result
        /// object that only a caller of <c>next</c> sees.
        /// </summary>
        internal override bool TryStepValue([NotNullWhen(true)] out JsValue? value)
        {
            if (!TryAdvance(out var slot))
            {
                value = null;
                return false;
            }

            var element = _data.KeyAt(slot)!;
            value = _keyAndValue ? new JsArray(_engine, [element, element]) : element;
            return true;
        }
    }
}
