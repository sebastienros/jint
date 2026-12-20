using Jint.HtmlParser;

namespace Jint.Browser.Layout;

// Native measurement data only: never retains a cascade, engine, work callback or token.
// Widths, stretched heights and placement are query-owned because they can depend on siblings.
internal sealed class SizeMeasurements
{
    internal readonly Dictionary<Element, IReadOnlyList<Element>> Children = new(ReferenceEqualityComparer.Instance);
    internal readonly Dictionary<Element, bool> Rendered = new(ReferenceEqualityComparer.Instance);
    internal readonly Dictionary<Element, int> Rows = new(ReferenceEqualityComparer.Instance);

    // The wrapping rows whose retained count took a width, each with the width its lines followed from and its anchor:
    // the highest element a change inside which can move that width from outside the row's own subtree (see
    // SizeQuery.WidthAnchor). Allocated by the first one: a document without wrapping rows pays nothing for it.
    private Dictionary<Element, (double Width, Element Anchor)>? _widthDependent;

    // The counts an invalidation inside their anchor took from those rows without touching their own subtree, kept with
    // that width and anchor: a query takes one back when the width has not moved, rather than recounting the row's
    // lines. A subtree invalidation discards them as it discards any count, since their items or the row itself may have
    // changed. Internal so that a count can test it inline and a page with nothing kept pays no call.
    internal Dictionary<Element, (int Rows, double Width, Element Anchor)>? WidthChecked;

    // Scratch for an invalidation: the changed element's inclusive ancestors, and the rows it drops.
    private HashSet<Element>? _changedAncestors;
    private List<Element>? _dropped;

    /// <summary>
    /// Notes that <paramref name="element"/>'s row count depends on <paramref name="width"/>, the width its lines
    /// followed from, which only a change inside <paramref name="anchor"/>'s subtree or to an ancestor's style can move:
    /// an invalidation there drops it and its ancestors' counts, which include it, and keeps it for
    /// <see cref="TryTakeWidthChecked"/>. An invalidation anywhere else leaves it as it is.
    /// </summary>
    internal void NoteWidthDependent(Element element, double width, Element anchor)
        => (_widthDependent ??= new(ReferenceEqualityComparer.Instance))[element] = (width, anchor);

    /// <summary>
    /// Takes back the count an invalidation dropped from wrapping row <paramref name="element"/> without touching its
    /// subtree, with the width it was taken at and its anchor; the caller keeps it only if that width has not moved.
    /// </summary>
    internal bool TryTakeWidthChecked(Element element, out int rows, out double width, out Element? anchor)
    {
        if (WidthChecked is not null && WidthChecked.Remove(element, out var known))
        {
            (rows, width, anchor) = known;
            return true;
        }

        (rows, width, anchor) = (0, 0, null);
        return false;
    }

    // Drops the counts of the wrapping rows whose anchor is an inclusive ancestor of changed, which are the only ones
    // whose width the change can have moved without invalidating their own subtree, and every count between each of
    // them and its anchor; the anchor and what is above it are changed's ancestors, which the caller drops.
    private void InvalidateWidthDependent(Element changed, Action checkpoint, CancellationToken token, ref int work)
    {
        if (_widthDependent is not { Count: > 0 } dependent)
        {
            return;
        }

        var ancestors = _changedAncestors ??= new(ReferenceEqualityComparer.Instance);
        var dropped = _dropped ??= [];
        for (Element? ancestor = changed; ancestor is not null; ancestor = ancestor.ParentNode as Element)
        {
            if ((++work & 255) == 0) { token.ThrowIfCancellationRequested(); checkpoint(); }
            ancestors.Add(ancestor);
        }

        // Keep every count before dropping any: a wrapping row inside another is the outer one's descendant.
        foreach (var (element, (width, anchor)) in dependent)
        {
            if ((++work & 255) == 0) { token.ThrowIfCancellationRequested(); checkpoint(); }
            if (ancestors.Contains(anchor))
            {
                dropped.Add(element);
                if (Rows.TryGetValue(element, out var rows))
                {
                    (WidthChecked ??= new(ReferenceEqualityComparer.Instance))[element] = (rows, width, anchor);
                }
            }
        }

        foreach (var element in dropped)
        {
            dependent.Remove(element, out var entry);
            for (Element? ancestor = element; ancestor is not null; ancestor = ancestor.ParentNode as Element)
            {
                if ((++work & 255) == 0) { token.ThrowIfCancellationRequested(); checkpoint(); }
                Rows.Remove(ancestor);
                if (ReferenceEquals(ancestor, entry.Anchor)) break;
            }
        }

        ancestors.Clear();
        dropped.Clear();
    }

    internal void InvalidateChildren(Element parent, Action checkpoint, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        checkpoint();
        // Only used when selector dependencies prove that a child-list edit cannot change
        // existing siblings' rendering. Flex sizes and positions are never retained.
        Children.Remove(parent);
        var work = 0;
        InvalidateWidthDependent(parent, checkpoint, token, ref work);
        for (Element? ancestor = parent; ancestor is not null; ancestor = ancestor.ParentNode as Element)
        {
            if ((++work & 255) == 0) { token.ThrowIfCancellationRequested(); checkpoint(); }
            Rows.Remove(ancestor);
            WidthChecked?.Remove(ancestor);
        }
        token.ThrowIfCancellationRequested();
    }

    internal void Invalidate(Element root, Action checkpoint, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        checkpoint();
        var pending = new Stack<Element>();
        var visited = new HashSet<Element>(ReferenceEqualityComparer.Instance);
        pending.Push(root);
        var work = 0;
        InvalidateWidthDependent(root, checkpoint, token, ref work);
        while (pending.TryPop(out var element))
        {
            if ((++work & 255) == 0) { token.ThrowIfCancellationRequested(); checkpoint(); }
            if (!visited.Add(element)) continue;
            // Follow BOTH snapshots and current links: removals/reparenting must evict detached
            // measurements too, without keeping a second document tree.
            if (Children.Remove(element, out var previous))
                foreach (var child in previous) pending.Push(child);
            for (var child = element.FirstChild; child is not null; child = child.NextSibling)
            {
                if ((++work & 255) == 0) { token.ThrowIfCancellationRequested(); checkpoint(); }
                if (child is Element next) pending.Push(next);
            }
            Rendered.Remove(element);
            Rows.Remove(element);
            WidthChecked?.Remove(element);
            _widthDependent?.Remove(element);
        }
        for (var ancestor = root.ParentNode as Element; ancestor is not null; ancestor = ancestor.ParentNode as Element)
        {
            if ((++work & 255) == 0) { token.ThrowIfCancellationRequested(); checkpoint(); }
            Rows.Remove(ancestor);
            WidthChecked?.Remove(ancestor);
        }
        token.ThrowIfCancellationRequested();
    }
}
