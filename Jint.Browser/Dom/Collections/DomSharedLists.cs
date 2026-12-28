using System.Diagnostics.CodeAnalysis;

namespace Jint.Browser.Dom.Collections;

/// <summary>
/// The live lists of the names that several elements of a form or a document share, kept so that a name gives script the
/// same list each time.
/// </summary>
internal sealed class DomSharedLists<TKey, TList> where TKey : notnull where TList : class
{
    private const int FirstCheck = 8;
    private readonly Dictionary<TKey, TList> _lists = [];
    private int _nextCheck = FirstCheck;

    internal int Count => _lists.Count;

    internal bool TryGet(TKey key, [NotNullWhen(true)] out TList? list) => _lists.TryGetValue(key, out list);

    internal void Remove(TKey key) => _lists.Remove(key);

    /// <summary>Keeps the list of a name that has none.</summary>
    /// <param name="key">The name.</param>
    /// <param name="list">Its list.</param>
    /// <param name="namesInUse">
    /// The names of the tree, once for each element that has one, so that a shared name comes twice. Only walked when it
    /// is time to look for lists whose name is not shared any more.
    /// </param>
    internal void Add(TKey key, TList list, IEnumerable<TKey> namesInUse)
    {
        if (_lists.Count >= _nextCheck) DropUnshared(namesInUse);
        _lists.Add(key, list);
    }

    /// <summary>
    /// Lets go of the lists whose name stopped being shared and was not read again, so that a page that renames its
    /// elements does not collect them. The next look is at twice the number that is left, so its walks stay in proportion
    /// to the lists that were made.
    /// </summary>
    private void DropUnshared(IEnumerable<TKey> namesInUse)
    {
        var counts = new Dictionary<TKey, int>(_lists.Count);
        foreach (var name in namesInUse)
        {
            if (_lists.ContainsKey(name)) counts[name] = counts.GetValueOrDefault(name) + 1;
        }

        foreach (var key in _lists.Keys)
        {
            if (counts.GetValueOrDefault(key) < 2) _lists.Remove(key);
        }

        _nextCheck = Math.Max(FirstCheck, _lists.Count * 2);
    }
}
