using Jint.HtmlParser;

namespace Jint.Browser.Layout;

// Native measurement data only: never retains a cascade, engine, work callback or token.
// Widths, stretched heights and placement are query-owned because they can depend on siblings.
internal sealed class SizeMeasurements
{
    internal readonly Dictionary<Element, IReadOnlyList<Element>> Children = new(ReferenceEqualityComparer.Instance);
    internal readonly Dictionary<Element, bool> Rendered = new(ReferenceEqualityComparer.Instance);
    internal readonly Dictionary<Element, int> Rows = new(ReferenceEqualityComparer.Instance);

    // The wrapping rows whose retained count took a width, each with the width its lines followed from and its
    // couplings: where above it a change outside its own subtree can move that width (SizeQuery.WidthCouplings).
    // Allocated by the first one: a document without wrapping rows pays nothing for it.
    private Dictionary<Element, (double Width, WidthCoupling[] Couplings)>? _widthDependent;

    // The counts an invalidation took from those rows without touching their own subtree, kept with that width and
    // their couplings: a query takes one back when the width has not moved, rather than recounting the row's lines or
    // reading its ancestors' styles again, which have not changed while it is kept. A subtree invalidation discards
    // them as it discards any count, since their items or the row itself may have changed. Internal so that a count can
    // test it inline and a page with nothing kept pays no call.
    internal Dictionary<Element, (int Rows, double Width, WidthCoupling[] Couplings)>? WidthChecked;

    // Scratch for an invalidation: each inclusive ancestor of the changed element, with its child on the way down to it
    // (null for the changed element itself); the rows it drops with the coupling that dropped them; and, per flex row's
    // row items, whether the child on the way down is one of them. The rows noted in one query share a container's
    // array, so a list of a thousand row cards, each holding a wrapping row, is searched once per invalidation, not once
    // per row.
    private Dictionary<Element, Element?>? _changedPath;
    private List<(Element Row, Element Point)>? _dropped;
    private Dictionary<Element[], bool>? _rowItemHits;

    // Scratch for an invalidation: whether a flex row's child on the way down was queued for a check, per container —
    // the child is fixed for the invalidation, so a thousand coupled rows search the container's items once.
    private Dictionary<Element, bool>? _deferred;

    // Each flex row a noted wrapping row is coupled to, with the items its lines were laid out from, their sizes and its
    // inner width, from the query that noted the row. A change to one item's own style or content reaches every row
    // coupled through the container, and moves their widths only if that item's size moved: the rest of its lines did
    // not change, or the change would have reached the rows through them too.
    private Dictionary<Element, (double Available, Element[] Items, FlexRow.Item[] Sizes)>? _pointItems;

    /// <summary>
    /// The items such changes reached since the last query, per flex row, each with the size its lines were laid out
    /// from: the next query checks each item once (<c>SizeQuery.VerifyPendingCouplings</c>), and drops the counts
    /// coupled through a flex row only when one of its items moved. A sidebar class no rule reads costs one item. One
    /// list, kept and cleared, so queuing allocates nothing once it has grown.
    /// </summary>
    internal List<(Element Point, double Available, Element Item, FlexRow.Item Size)>? PendingCouplings;

    /// <summary>Notes what the lines of flex row <paramref name="point"/>, which a noted wrapping row is coupled to, were laid out from.</summary>
    internal void NotePointItems(Element point, double available, Element[] items, FlexRow.Item[] sizes)
        => (_pointItems ??= new(ReferenceEqualityComparer.Instance))[point] = (available, items, sizes);

    /// <summary>
    /// Drops the counts of the wrapping rows coupled through flex row <paramref name="point"/>, whose item a pending
    /// check found moved, and every count between each of them and the container, keeping each for
    /// <see cref="TryTakeWidthChecked"/>. The container and what is above it were dropped by the change itself.
    /// </summary>
    internal void DropCoupledTo(Element point, Action checkpoint, CancellationToken token)
    {
        _pointItems?.Remove(point);
        if (_widthDependent is not { Count: > 0 } dependent)
        {
            return;
        }

        var work = 0;
        var dropped = _dropped ??= [];
        foreach (var (element, (width, couplings)) in dependent)
        {
            if ((++work & 255) == 0) { token.ThrowIfCancellationRequested(); checkpoint(); }
            foreach (var coupling in couplings)
            {
                if (coupling.Kind == CouplingKind.Items && ReferenceEquals(coupling.Point, point))
                {
                    dropped.Add((element, point));
                    if (Rows.TryGetValue(element, out var rows))
                    {
                        (WidthChecked ??= new(ReferenceEqualityComparer.Instance))[element] = (rows, width, couplings);
                    }

                    break;
                }
            }
        }

        DropCounts(dropped, dependent, checkpoint, token, ref work);
    }

    private void DropCounts(List<(Element Row, Element Point)> dropped, Dictionary<Element, (double Width, WidthCoupling[] Couplings)> dependent,
        Action checkpoint, CancellationToken token, ref int work)
    {
        foreach (var (element, point) in dropped)
        {
            dependent.Remove(element);
            for (Element? ancestor = element; ancestor is not null; ancestor = ancestor.ParentNode as Element)
            {
                if ((++work & 255) == 0) { token.ThrowIfCancellationRequested(); checkpoint(); }
                Rows.Remove(ancestor);
                if (ReferenceEquals(ancestor, point)) break;
            }
        }

        dropped.Clear();
    }

    /// <summary>How a container above a wrapping row can move its width from outside the row's subtree.</summary>
    internal enum CouplingKind : byte
    {
        /// <summary>A flex row, whose items' hypothetical widths share its width: a change to an item's own style, or
        /// inside an item that is itself a row, whose intrinsic widths count its items.</summary>
        Items,

        /// <summary>A grid, which places its children by their own styles: a change to a child's own style.</summary>
        Placement,

        /// <summary>An absolutely positioned box, which can shrink to fit its content: any change inside it.</summary>
        Content,
    }

    /// <summary>
    /// One place above a wrapping row through which a change outside the row's subtree can move its width:
    /// <paramref name="Point"/>, how (<paramref name="Kind"/>), and for a flex row the items that are rows themselves.
    /// </summary>
    internal readonly record struct WidthCoupling(Element Point, CouplingKind Kind, Element[]? RowItems);

    /// <summary>
    /// Notes that <paramref name="element"/>'s row count depends on <paramref name="width"/>, the width its lines
    /// followed from, which a change outside its subtree can move only through <paramref name="couplings"/>: an
    /// invalidation through one of them drops it and its ancestors' counts, which include it, and keeps it for
    /// <see cref="TryTakeWidthChecked"/>. Any other invalidation leaves it as it is.
    /// </summary>
    internal void NoteWidthDependent(Element element, double width, WidthCoupling[] couplings)
        => (_widthDependent ??= new(ReferenceEqualityComparer.Instance))[element] = (width, couplings);

    /// <summary>
    /// Takes back the count an invalidation dropped from wrapping row <paramref name="element"/> without touching its
    /// subtree, with the width it was taken at and its couplings; the caller keeps it only if that width has not moved.
    /// </summary>
    internal bool TryTakeWidthChecked(Element element, out int rows, out double width, out WidthCoupling[] couplings)
    {
        if (WidthChecked is not null && WidthChecked.Remove(element, out var known))
        {
            (rows, width, couplings) = known;
            return true;
        }

        (rows, width, couplings) = (0, 0, []);
        return false;
    }

    // Drops the counts of the wrapping rows whose width a change at changed can have moved without invalidating their
    // own subtree, and every count between each of them and the coupling that drops it; that coupling and what is above
    // it are changed's ancestors, which the caller drops.
    private void InvalidateWidthDependent(Element changed, Action checkpoint, CancellationToken token, ref int work)
    {
        if (_widthDependent is not { Count: > 0 } dependent)
        {
            return;
        }

        var path = _changedPath ??= new(ReferenceEqualityComparer.Instance);
        var dropped = _dropped ??= [];
        var hits = _rowItemHits ??= new(ReferenceEqualityComparer.Instance);
        Element? below = null;
        for (Element? ancestor = changed; ancestor is not null; ancestor = ancestor.ParentNode as Element)
        {
            if ((++work & 255) == 0) { token.ThrowIfCancellationRequested(); checkpoint(); }
            path[ancestor] = below;
            below = ancestor;
        }

        // Keep every count before dropping any: a wrapping row inside another is the outer one's descendant.
        foreach (var (element, (width, couplings)) in dependent)
        {
            if ((++work & 255) == 0) { token.ThrowIfCancellationRequested(); checkpoint(); }
            if (DroppingCoupling(couplings, changed, path, hits) is { } point)
            {
                dropped.Add((element, point));
                if (Rows.TryGetValue(element, out var rows))
                {
                    (WidthChecked ??= new(ReferenceEqualityComparer.Instance))[element] = (rows, width, couplings);
                }
            }
        }

        DropCounts(dropped, dependent, checkpoint, token, ref work);
        path.Clear();
        hits.Clear();
        _deferred?.Clear();
    }

    // The coupling a change at changed reaches, or null: it must be inside the coupling's container, and then reach it
    // through the container's child list (changed is the container), an item's own style (changed is the item on the
    // way down), an item that is a row itself, or, in an absolutely positioned box, anywhere.
    // An array of row items belongs to one container, whose child on the way down is fixed for the invalidation, so
    // its answer is memoised by the array itself. A change that reaches a flex row through one of its items, whose size
    // the row's lines were laid out from and are remembered, drops nothing yet: the item is checked by the next query.
    private Element? DroppingCoupling(WidthCoupling[] couplings, Element changed, Dictionary<Element, Element?> path,
        Dictionary<Element[], bool> hits)
    {
        foreach (var coupling in couplings)
        {
            if (!path.TryGetValue(coupling.Point, out var item))
            {
                continue;
            }

            if (coupling.Kind == CouplingKind.Content || item is null)
            {
                return coupling.Point;
            }

            if (!ReferenceEquals(item, changed)
                && !(coupling.Kind == CouplingKind.Items && coupling.RowItems is { } rows && IsRowItem(rows, item, hits)))
            {
                continue;
            }

            if (coupling.Kind != CouplingKind.Items || !TryDefer(coupling.Point, item))
            {
                return coupling.Point;
            }
        }

        return null;

        static bool IsRowItem(Element[] rows, Element item, Dictionary<Element[], bool> hits)
        {
            if (!hits.TryGetValue(rows, out var hit))
            {
                hit = Array.IndexOf(rows, item) >= 0;
                hits.Add(rows, hit);
            }

            return hit;
        }
    }

    // Queues item of flex row point for the next query to check against the size its lines were laid out from, once
    // however many rows are coupled through it and however many changes reach it; false when that size is not known.
    private bool TryDefer(Element point, Element item)
    {
        var deferred = _deferred ??= new(ReferenceEqualityComparer.Instance);
        if (!deferred.TryGetValue(point, out var queued))
        {
            queued = Defer(point, item);
            deferred.Add(point, queued);
        }

        return queued;
    }

    private bool Defer(Element point, Element item)
    {
        if (_pointItems is null || !_pointItems.TryGetValue(point, out var known) || Array.IndexOf(known.Items, item) is not (>= 0 and var index))
        {
            return false;
        }

        var pending = PendingCouplings ??= [];
        foreach (var queued in pending)
        {
            if (ReferenceEquals(queued.Point, point) && ReferenceEquals(queued.Item, item)) return true;
        }

        pending.Add((point, known.Available, item, known.Sizes[index]));
        return true;
    }

    internal void InvalidateChildren(Element parent, Action checkpoint, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        checkpoint();
        // Only used when selector dependencies prove that a child-list edit cannot change
        // existing siblings' rendering. Flex sizes and positions are never retained.
        Children.Remove(parent);
        _pointItems?.Remove(parent);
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
            _pointItems?.Remove(element);
            if (PendingCouplings is { Count: > 0 } checks)
            {
                // A container whose own subtree changed has its rows' counts evicted already: nothing to check.
                for (var i = checks.Count - 1; i >= 0; i--)
                {
                    if (ReferenceEquals(checks[i].Point, element)) checks.RemoveAt(i);
                }
            }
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
