using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Jint.Native.Object;
using Jint.Runtime;

namespace Jint.Native.Iterator;

/// <summary>
/// The kind that https://tc39.es/ecma262/#sec-createmapiterator and https://tc39.es/ecma262/#sec-createsetiterator take.
/// </summary>
internal enum KeyedCollectionIteratorKind : byte
{
    Key,
    Value,
    KeyAndValue,
}

/// <summary>
/// The iterator of a Map or a Set. The closures of https://tc39.es/ecma262/#sec-createmapiterator and
/// https://tc39.es/ecma262/#sec-createsetiterator walk [[MapData]] or [[SetData]] by index and re-read its length after
/// every yield. <see cref="KeyedCollectionCursor"/> is that index: deleted entries are tombstones, so a mutation between
/// two steps cannot move the resume point.
/// </summary>
internal sealed class KeyedCollectionIterator : IteratorInstance
{
    private readonly KeyedCollectionData _data;
    private KeyedCollectionCursor _cursor;
    private readonly KeyedCollectionIteratorKind _kind;
    private bool _done;

    internal KeyedCollectionIterator(
        Engine engine,
        KeyedCollectionData data,
        KeyedCollectionIteratorKind kind,
        ObjectInstance prototype,
        IteratorBrand brand) : base(engine, prototype, brand)
    {
        _data = data;
        _kind = kind;
    }

    /// <summary>
    /// %MapIteratorPrototype%.next (https://tc39.es/ecma262/#sec-%mapiteratorprototype%.next) and
    /// %SetIteratorPrototype%.next (https://tc39.es/ecma262/#sec-%setiteratorprototype%.next).
    /// </summary>
    public override bool TryIteratorStep(out ObjectInstance nextItem)
    {
        if (!TryAdvance(out var slot))
        {
            nextItem = IteratorResult.CreateKeyValueIteratorPosition(_engine);
            return false;
        }

        nextItem = IteratorResult.CreateValueIteratorPosition(_engine, GetValue(slot));
        return true;
    }

    /// <summary>
    /// The same step without the result object, which only a caller of <c>next</c> sees.
    /// </summary>
    internal override bool TryStepValue([NotNullWhen(true)] out JsValue? value)
    {
        if (!TryAdvance(out var slot))
        {
            value = null;
            return false;
        }

        value = GetValue(slot);
        return true;
    }

    /// <summary>
    /// A step that builds no entry array: nothing can observe that the one nobody asked for was left out.
    /// </summary>
    internal override bool TryStepWithoutValue() => TryAdvance(out _);

    /// <summary>
    /// Moves to the next live entry and answers its slot. Once the walk has run off the end the closure has returned, so
    /// an entry added after that is never visited.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryAdvance(out int slot)
    {
        if (!_done)
        {
            slot = _data.Next(ref _cursor);
            if (slot >= 0)
            {
                return true;
            }

            _done = true;
        }

        slot = -1;
        return false;
    }

    // A function of the host can answer a C# null where it owes a value, and a script can store it in a Map. No key can be
    // one: the lookup refuses it.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private JsValue GetValue(int slot) => _kind switch
    {
        KeyedCollectionIteratorKind.Key => _data.KeyAt(slot)!,
        KeyedCollectionIteratorKind.Value => _data.ValueAt(slot) ?? Undefined,
        _ => CreateEntry(slot),
    };

    /// <summary>
    /// The pair a step over entries yields: a Map's key and value, and a Set's element twice.
    /// </summary>
    private JsArray CreateEntry(int slot)
    {
        var key = _data.KeyAt(slot)!;
        return new JsArray(_engine, [key, _brand == IteratorBrand.Set ? key : _data.ValueAt(slot) ?? Undefined]);
    }
}
