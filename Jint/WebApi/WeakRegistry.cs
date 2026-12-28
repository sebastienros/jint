#if NET8_0_OR_GREATER
namespace Jint.WebApi;

/// <summary>
/// The objects of one kind that an engine has to reach when an evaluation cycle ends, held <b>weakly</b>. Engine thread
/// only.
/// </summary>
/// <remarks>
/// Weak, because a strong list would turn <c>while (true) new MessageChannel();</c> into a leak that the engine itself
/// created. Pruned in amortized constant time rather than on every registration: the threshold doubles, so a script that
/// creates a great many objects does not turn each creation into a walk of everything before it.
/// </remarks>
/// <param name="isInert">Whether an object is of no interest any more although it is still alive.</param>
internal sealed class WeakRegistry<T>(Func<T, bool> isInert) where T : class
{
    private const int PruneFloor = 16;

    private readonly List<WeakReference<T>> _entries = [];
    private int _pruneThreshold = PruneFloor;

    internal void Add(T target)
    {
        if (_entries.Count >= _pruneThreshold)
        {
            _entries.RemoveAll(entry => !entry.TryGetTarget(out var candidate) || isInert(candidate));
            _pruneThreshold = Math.Max(PruneFloor, _entries.Count * 2);
        }

        _entries.Add(new WeakReference<T>(target));
    }

    /// <summary>
    /// The objects that are still alive, as a copy: what the caller does to one may register or end others.
    /// </summary>
    internal List<T> GetLive()
    {
        var live = new List<T>(_entries.Count);
        foreach (var entry in _entries)
        {
            if (entry.TryGetTarget(out var target))
            {
                live.Add(target);
            }
        }

        return live;
    }

    internal void Clear()
    {
        _entries.Clear();
        _pruneThreshold = PruneFloor;
    }
}
#endif
