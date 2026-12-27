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
            if (!TryAdvance(out var slot))
            {
                nextItem = IteratorResult.CreateKeyValueIteratorPosition(_engine);
                return false;
            }

            var value = _data.KeyAt(slot)!;
            nextItem = _keyAndValue
                ? IteratorResult.CreateKeyValueIteratorPosition(_engine, value, value)
                : IteratorResult.CreateValueIteratorPosition(_engine, value);
            return true;
        }

        /// <summary>
        /// %SetIteratorPrototype%.next (https://tc39.es/ecma262/#sec-%setiteratorprototype%.next) for a consumer that
        /// takes the value and never sees the result object: the step of <see cref="TryIteratorStep"/> without it. An
        /// entry step keeps the wrapping path.
        /// </summary>
        internal override bool TryStepValue([NotNullWhen(true)] out JsValue? value)
        {
            if (_keyAndValue)
            {
                return base.TryStepValue(out value);
            }

            if (!TryAdvance(out var slot))
            {
                value = null;
                return false;
            }

            value = _data.KeyAt(slot)!;
            return true;
        }
    }
}
