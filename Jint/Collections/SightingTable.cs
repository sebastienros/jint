using System.Diagnostics;

namespace Jint.Collections;

/// <summary>
/// Remembers the hashes of keys that were seen once, for a cache that stores a value on the second sighting of its key,
/// so that a key which never comes back costs the cache nothing.
/// <para>
/// A hash belongs to one set of the table, and a new sighting pushes out the oldest of its set. A key is therefore
/// recognized the second time unless a whole set of others was first seen in between, and keys that come in turn are
/// all recognized as long as one set holds them. With a single place per hash, two keys that share it and come in turn
/// take it from each other every time, and neither is ever recognized.
/// </para>
/// <para>
/// The table never grows, and it holds hashes only, so it keeps no source text and no engine alive. What it gets wrong
/// has to be benign for its user: a new key counts as seen when another had the same hash. Engines on several threads
/// may use one table without a lock: a race loses a sighting or stores one twice, and the key is recognized later.
/// </para>
/// </summary>
internal sealed class SightingTable
{
    private readonly int[] _hashes;
    private readonly int _setSize;

    /// <summary>
    /// Creates a table of <paramref name="sets"/> sets that hold <paramref name="setSize"/> sightings each, both of
    /// them powers of two.
    /// </summary>
    public SightingTable(int setSize, int sets = 1)
    {
        Debug.Assert(setSize > 1 && (setSize & (setSize - 1)) == 0);
        Debug.Assert(sets > 0 && (sets & (sets - 1)) == 0);

        _hashes = new int[setSize * sets];
        _setSize = setSize;
    }

    /// <summary>
    /// Whether the table still holds a sighting of this hash; when it does not, it does from now on.
    /// </summary>
    public bool SeenBefore(int hash)
    {
        if (hash == 0)
        {
            // Zero is what an empty place holds.
            hash = 1;
        }

        var set = _hashes.AsSpan(SetOf(hash), _setSize);
        if (set.IndexOf(hash) >= 0)
        {
            return true;
        }

        set.Slice(0, set.Length - 1).CopyTo(set.Slice(1));
        set[0] = hash;
        return false;
    }

    /// <summary>
    /// Where the set of this hash begins. String hashes differ from process to process, so a test that needs keys
    /// sharing a set has to ask.
    /// </summary>
    public int SetOf(int hash) => hash & (_hashes.Length - _setSize);
}
