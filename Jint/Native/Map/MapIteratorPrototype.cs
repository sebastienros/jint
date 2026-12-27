using System.Diagnostics.CodeAnalysis;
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

    internal IteratorInstance ConstructEntryIterator(JsMap map)
    {
        var instance = new MapIterator(Engine, map, MapIteratorKind.KeyAndValue)
        {
            _prototype = this
        };

        return instance;
    }

    internal IteratorInstance ConstructKeyIterator(JsMap map)
    {
        var instance = new MapIterator(Engine, map, MapIteratorKind.Key)
        {
            _prototype = this
        };

        return instance;
    }

    internal IteratorInstance ConstructValueIterator(JsMap map)
    {
        var instance = new MapIterator(Engine, map, MapIteratorKind.Value)
        {
            _prototype = this
        };

        return instance;
    }

    private enum MapIteratorKind
    {
        Key,
        Value,
        KeyAndValue,
    }

    /// <summary>
    /// The iterator of https://tc39.es/ecma262/#sec-createmapiterator, over a Map's keys, its values or its entries.
    /// </summary>
    private sealed class MapIterator : KeyedCollectionIterator
    {
        private readonly MapIteratorKind _kind;

        public MapIterator(Engine engine, JsMap map, MapIteratorKind kind) : base(engine, map._data, IteratorBrand.Map)
        {
            _kind = kind;
        }

        public override bool TryIteratorStep(out ObjectInstance nextItem)
        {
            if (!TryAdvance(out var slot))
            {
                nextItem = IteratorResult.CreateKeyValueIteratorPosition(_engine);
                return false;
            }

            nextItem = _kind switch
            {
                MapIteratorKind.Key => IteratorResult.CreateValueIteratorPosition(_engine, _data.KeyAt(slot)!),
                MapIteratorKind.Value => IteratorResult.CreateValueIteratorPosition(_engine, _data.ValueAt(slot)),
                _ => IteratorResult.CreateKeyValueIteratorPosition(_engine, _data.KeyAt(slot)!, _data.ValueAt(slot)),
            };
            return true;
        }

        /// <summary>
        /// %MapIteratorPrototype%.next (https://tc39.es/ecma262/#sec-%mapiteratorprototype%.next) for a consumer that
        /// takes the value and never sees the result object: the step of <see cref="TryIteratorStep"/> without it. An
        /// entry step keeps the wrapping path.
        /// </summary>
        internal override bool TryStepValue([NotNullWhen(true)] out JsValue? value)
        {
            if (_kind == MapIteratorKind.KeyAndValue)
            {
                return base.TryStepValue(out value);
            }

            if (!TryAdvance(out var slot))
            {
                value = null;
                return false;
            }

            // A function of the host can answer a C# null where it owes a value, and a script can store it. No key can be
            // one: the lookup refuses it.
            value = _kind == MapIteratorKind.Key ? _data.KeyAt(slot)! : _data.ValueAt(slot) ?? Undefined;
            return true;
        }
    }
}
