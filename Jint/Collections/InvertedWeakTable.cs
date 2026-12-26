using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Jint.Native;
using Jint.Native.Object;

namespace Jint.Collections;

/// <summary>
/// A table with weak keys that stores each value on its key. A value lives as long as its key and the table do.
/// </summary>
/// <remarks>
/// <para>
/// Use it instead of a <see cref="ConditionalWeakTable{TKey,TValue}"/> when script chooses both the keys and what the
/// values refer to. For that table the collector goes through all entries again whenever it found another value alive.
/// When each value leads to the next key, that is once per entry: a script stopped its host for 9 seconds per
/// collection with 5,000 entries, and no constraint can end a collection. Here a value is an ordinary reference of its
/// key, so the collector follows such a chain once.
/// </para>
/// <para>
/// The price is that nothing removes a value when the table dies before its key. The finalizer of
/// <see cref="EntryHandles"/> does, a collection or two later. A value that refers to its own table keeps the table alive as
/// long as the key lives. <see cref="ConditionalWeakTable{TKey,TValue}"/> has the same limit (dotnet/runtime#12255).
/// </para>
/// </remarks>
internal sealed class InvertedWeakTable<TValue> where TValue : class
{
    /// <summary>What the entries name as their table. A key must not refer to the table, or it would keep it alive.</summary>
    private readonly object _id = new();

    private EntryHandles? _handles;

    /// <summary>
    /// The values of well-known symbols. All engines of the process share those, on any thread, and they never die, so
    /// the table can hold their values as well.
    /// </summary>
    private Dictionary<JsSymbol, TValue>? _valuesOfWellKnownSymbols;

    internal bool TryGetValue(JsValue key, [NotNullWhen(true)] out TValue? value)
    {
        if (key is JsSymbol { _wellKnown: true } wellKnown)
        {
            value = null;
            return _valuesOfWellKnownSymbols?.TryGetValue(wellKnown, out value) == true;
        }

        value = (TValue?) WeakEntryList.Find(EntriesOf(key), _id)?.Value;

        // Without this the table could be finalized, and the entry emptied, between the lines above.
        GC.KeepAlive(this);
        return value is not null;
    }

    /// <summary>Stores <paramref name="value"/> for <paramref name="key"/>, an object or a symbol.</summary>
    internal void Set(JsValue key, TValue value)
    {
        if (key is JsSymbol { _wellKnown: true } wellKnown)
        {
            (_valuesOfWellKnownSymbols ??= new Dictionary<JsSymbol, TValue>())[wellKnown] = value;
            return;
        }

        ref var entries = ref EntriesForUpdate(key);
        var entry = WeakEntryList.Find(entries, _id);
        if (entry is null)
        {
            entry = new WeakEntry { Table = _id, Value = value };
            (_handles ??= new EntryHandles(this)).Add(entry);
            WeakEntryList.Add(ref entries, entry);
        }
        else
        {
            entry.Value = value;
        }

        GC.KeepAlive(this);
    }

    internal bool Remove(JsValue key)
    {
        if (key is JsSymbol { _wellKnown: true } wellKnown)
        {
            return _valuesOfWellKnownSymbols?.Remove(wellKnown) == true;
        }

        if (EntriesOf(key) is null)
        {
            return false;
        }

        var entry = WeakEntryList.Remove(ref EntriesForUpdate(key), _id);
        entry?.Clear();
        GC.KeepAlive(this);
        return entry is not null;
    }

    private static object? EntriesOf(JsValue key)
    {
        if (key is ObjectInstance obj)
        {
            return obj._symbols?.WeakEntries;
        }

        return (key as JsSymbol)?._weakEntries;
    }

    private static ref object? EntriesForUpdate(JsValue key)
    {
        if (key is ObjectInstance obj)
        {
            return ref (obj._symbols ??= new SymbolDictionary()).WeakEntries;
        }

        return ref ((JsSymbol) key)._weakEntries;
    }

    /// <summary>
    /// Weak references to the entries of one table. When the table is gone they lead to the values it left on keys that
    /// are still alive.
    /// </summary>
    private sealed class EntryHandles
    {
        // Not WeakReference<T>: that is finalizable itself, and the finalizer below may run after its own.
        private GCHandle[] _handles = new GCHandle[4];
        private int _count;

        /// <summary>Leads to the table until its memory is freed, also while only a finalizer reaches it.</summary>
        private GCHandle _table;

        internal EntryHandles(InvertedWeakTable<TValue> table)
        {
            _table = GCHandle.Alloc(table, GCHandleType.WeakTrackResurrection);
        }

        internal void Add(WeakEntry entry)
        {
            if (_count == _handles.Length)
            {
                MakeRoom();
            }

            // A finalizer can bring a key back: a FinalizationRegistry hands its held value to script. The entry has to
            // be found after that too, so the handle follows it until its memory is freed.
            _handles[_count] = GCHandle.Alloc(entry, GCHandleType.WeakTrackResurrection);
            _count++;
        }

        /// <summary>Drops the handles of removed entries and of dead keys, and grows when that frees less than half.</summary>
        private void MakeRoom()
        {
            var live = 0;
            for (var i = 0; i < _count; i++)
            {
                var handle = _handles[i];
                if (handle.Target is WeakEntry { Table: not null })
                {
                    _handles[live++] = handle;
                }
                else
                {
                    handle.Free();
                }
            }

            _count = live;
            if (live > _handles.Length / 2)
            {
                System.Array.Resize(ref _handles, _handles.Length * 2);
            }
        }

#pragma warning disable MA0055
        ~EntryHandles()
#pragma warning restore MA0055
        {
            // .NET Framework also finalizes what is still in use when the process ends.
            if (Environment.HasShutdownStarted)
            {
                return;
            }

            if (_table.IsAllocated)
            {
                // Another finalizer of the same collection can bring the table back, as it can a key. The table then
                // goes on using this object, so nothing is touched until its memory is freed.
                if (_table.Target is not null)
                {
                    GC.ReRegisterForFinalize(this);
                    return;
                }

                _table.Free();
            }

            for (var i = 0; i < _count; i++)
            {
                (_handles[i].Target as WeakEntry)?.Clear();
                _handles[i].Free();
            }
        }
    }
}

/// <summary>The value one table keeps on one key.</summary>
internal sealed class WeakEntry
{
    /// <summary>The identity of the table, or null once the entry is removed or its table is gone.</summary>
    internal object? Table;

    internal object? Value;

    internal WeakEntry? Next;

    /// <summary>
    /// Runs on the finalizer thread too, but only for a table whose memory is freed. The engine's thread at most passes
    /// such an entry while it looks for another one, and sees it with or without its table.
    /// </summary>
    internal void Clear()
    {
        Table = null;
        Value = null;
    }
}

/// <summary>
/// The entries of one key: a linked list while they are few, which is nearly always one, and an index above that.
/// </summary>
internal static class WeakEntryList
{
    private const int MaxListLength = 8;

    internal static WeakEntry? Find(object? entries, object table)
    {
        if (entries is WeakEntry entry)
        {
            do
            {
                if (ReferenceEquals(entry.Table, table))
                {
                    return entry;
                }

                entry = entry.Next!;
            }
            while (entry is not null);

            return null;
        }

        return entries is Index index && index.Entries.TryGetValue(table, out var found) ? found : null;
    }

    internal static void Add(ref object? entries, WeakEntry added)
    {
        if (entries is Index index)
        {
            index.Add(added);
            return;
        }

        // The entries of dead tables leave here, so a key that outlives many tables does not collect them.
        WeakEntry? live = null;
        var count = 0;
        for (var entry = (WeakEntry?) entries; entry is not null;)
        {
            var next = entry.Next;
            if (entry.Table is not null)
            {
                entry.Next = live;
                live = entry;
                count++;
            }

            entry = next;
        }

        if (count < MaxListLength)
        {
            added.Next = live;
            entries = added;
            return;
        }

        index = new Index();
        for (var entry = live; entry is not null;)
        {
            var next = entry.Next;
            entry.Next = null;
            index.Add(entry);
            entry = next;
        }

        index.Add(added);
        entries = index;
    }

    internal static WeakEntry? Remove(ref object? entries, object table)
    {
        if (entries is Index index)
        {
            if (index.Entries.TryGetValue(table, out var indexed))
            {
                index.Entries.Remove(table);
            }

            return indexed;
        }

        WeakEntry? previous = null;
        for (var entry = (WeakEntry?) entries; entry is not null; entry = entry.Next)
        {
            if (ReferenceEquals(entry.Table, table))
            {
                if (previous is null)
                {
                    entries = entry.Next;
                }
                else
                {
                    previous.Next = entry.Next;
                }

                return entry;
            }

            previous = entry;
        }

        return null;
    }

    private sealed class Index
    {
        internal Dictionary<object, WeakEntry> Entries = new();
        private int _sweepAt = MaxListLength * 4;

        internal void Add(WeakEntry added)
        {
            if (Entries.Count >= _sweepAt)
            {
                var live = new Dictionary<object, WeakEntry>();
                foreach (var pair in Entries)
                {
                    if (pair.Value.Table is not null)
                    {
                        live.Add(pair.Key, pair.Value);
                    }
                }

                Entries = live;
                _sweepAt = System.Math.Max(_sweepAt, live.Count * 2);
            }

            // A table that dies right now empties its entry, which then stays until the next sweep.
            if (added.Table is { } table)
            {
                Entries.Add(table, added);
            }
        }
    }
}
