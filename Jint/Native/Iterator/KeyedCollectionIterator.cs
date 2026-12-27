using Jint.Runtime;

namespace Jint.Native.Iterator;

/// <summary>
/// The walk that the closures of https://tc39.es/ecma262/#sec-createmapiterator and
/// https://tc39.es/ecma262/#sec-createsetiterator share: by index over [[MapData]] or [[SetData]], re-reading its length
/// after every yield. <see cref="KeyedCollectionCursor"/> is that index: deleted entries are tombstones, so a mutation
/// between two steps cannot move the resume point.
/// </summary>
internal abstract class KeyedCollectionIterator : IteratorInstance
{
    private protected readonly KeyedCollectionData _data;
    private KeyedCollectionCursor _cursor;
    private bool _done;

    private protected KeyedCollectionIterator(Engine engine, KeyedCollectionData data, IteratorBrand brand) : base(engine, brand)
    {
        _data = data;
    }

    /// <summary>
    /// Moves to the next live entry and answers its slot. Once the walk has run off the end the closure has returned, so
    /// an entry added after that is never visited.
    /// </summary>
    private protected bool TryAdvance(out int slot)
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

    /// <summary>
    /// A step that builds no entry array: nothing can observe that the one nobody asked for was left out.
    /// </summary>
    internal sealed override bool TryStepWithoutValue() => TryAdvance(out _);
}
