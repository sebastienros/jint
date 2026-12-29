#if NET8_0_OR_GREATER
namespace Jint.WebApi;

/// <summary>
/// The objects of one kind that an engine has to reach when an evaluation cycle ends, held <b>weakly</b> unless
/// <see cref="Entry.Held"/> says otherwise. Engine thread only.
/// </summary>
/// <remarks>
/// Weak, because a strong list would turn <c>while (true) new MessageChannel();</c> into a leak that the engine itself
/// created. An entry is used again once its object is removed, collected or inert, so that a script which creates a great
/// many objects does not pay for a handle and a finalizer with each. Whoever walks the list frees such entries on the way.
/// <see cref="Add"/> does so only when no entry is free and the list has doubled since the last time, which makes it
/// amortized constant time.
/// </remarks>
/// <param name="isInert">
/// Whether an object is of no interest any more although it is still alive, for a kind that is not removed.
/// </param>
internal sealed class WeakRegistry<T>(Func<T, bool>? isInert = null) where T : class
{
    private const int SearchFloor = 16;

    /// <summary>The first <see cref="_count"/> are in use and the others are free, so that nobody has to walk those.</summary>
    private readonly List<Entry> _entries = [];

    private int _count;
    private int _searchThreshold = SearchFloor;

    /// <summary>Adds an object and returns its entry, for <see cref="Remove"/>.</summary>
    internal Entry Add(T target)
    {
        if (_count == _entries.Count && _count >= _searchThreshold)
        {
            Walk(live: null);
            _searchThreshold = Math.Max(SearchFloor, _count * 2);
        }

        if (_count == _entries.Count)
        {
            _entries.Add(new Entry { Index = _count });
        }

        var entry = _entries[_count++];
        entry.Target = target;
        return entry;
    }

    internal void Remove(Entry entry)
    {
        entry.Target = null;
        entry.Held = null;

        var last = _entries[--_count];
        (_entries[entry.Index], _entries[_count]) = (last, entry);
        (last.Index, entry.Index) = (entry.Index, _count);
    }

    /// <summary>
    /// The objects that are still of interest, in no particular order. A copy, because what the caller does to one may add or
    /// remove others.
    /// </summary>
    internal List<T> GetLive()
    {
        var live = new List<T>(_count);
        Walk(live);
        return live;
    }

    internal void Clear()
    {
        _entries.Clear();
        _count = 0;
        _searchThreshold = SearchFloor;
    }

    private void Walk(List<T>? live)
    {
        // Backwards, because Remove fills the gap with the last entry in use.
        for (var i = _count - 1; i >= 0; i--)
        {
            var entry = _entries[i];
            if (entry.Target is T target && isInert?.Invoke(target) != true)
            {
                live?.Add(target);
            }
            else
            {
                Remove(entry);
            }
        }
    }

    internal sealed class Entry() : WeakReference(null)
    {
        internal int Index { get; set; }

        /// <summary>What the registry keeps alive with this entry, or <see langword="null"/> for an entry that is only weak.</summary>
        internal T? Held { get; set; }
    }
}
#endif
