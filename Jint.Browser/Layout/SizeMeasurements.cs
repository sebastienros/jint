using Jint.HtmlParser;

namespace Jint.Browser.Layout;

// Native measurement data only: never retains a cascade, engine, work callback or token.
// Widths, stretched heights and placement are query-owned because they can depend on siblings.
internal sealed class SizeMeasurements
{
    internal readonly Dictionary<Element, BoxChildren> Children = new(ReferenceEqualityComparer.Instance);
    internal readonly Dictionary<Element, BoxKind> Boxes = new(ReferenceEqualityComparer.Instance);
    internal readonly Dictionary<Element, int> Rows = new(ReferenceEqualityComparer.Instance);

    // The rows of the boxes that an authored height, their own or one inside them, makes taller than their content: what
    // they take without any. Rows has the same number for every other box. Allocated by the first one.
    internal Dictionary<Element, int>? Intrinsic;

    // Whether an element or anything inside it has an authored height (SizeQuery.DefiniteInside). It follows from the styles
    // of the element's subtree, as its rows do, and is dropped when they are.
    internal readonly Dictionary<Element, AuthoredHeights> Heights = new(ReferenceEqualityComparer.Instance);

    internal void SetRows(Element element, int used, int intrinsic)
    {
        Rows[element] = used;
        if (used != intrinsic) (Intrinsic ??= new(ReferenceEqualityComparer.Instance))[element] = intrinsic;
        else Intrinsic?.Remove(element);
    }

    /// <summary>What <paramref name="element"/>, counted at <paramref name="rows"/>, takes without any authored height.</summary>
    internal int IntrinsicOf(Element element, int rows)
        => Intrinsic is not null && Intrinsic.TryGetValue(element, out var intrinsic) ? intrinsic : rows;

    private void RemoveRows(Element element)
    {
        Rows.Remove(element);
        Intrinsic?.Remove(element);
    }

    // The rows whose retained count took a width — a wrapping row's from its lines, a box's with an aspect ratio from its
    // height — and that are coupled somewhere above them, each with the widths the count followed from and its couplings
    // (SizeQuery.WidthCouplings). One with no coupling is not kept here: no change outside its subtree can move it.
    // Allocated by the first one: a document without one pays nothing for it. "Row" below is either kind.
    private Dictionary<Element, (WidthBasis Basis, WidthCoupling[] Couplings)>? _widthDependent;

    // Each container a kept row is coupled through, with the rows coupled through it. An invalidation looks up only the
    // changed element and its ancestors here, so what it costs is the depth of the change, not the number of rows kept:
    // a class toggled outside every container costs a lookup per ancestor and touches no row.
    private Dictionary<Element, Coupling>? _couplings;

    // Scratch for dropping the rows coupled through a container, which forgetting them changes.
    private List<Element>? _dropping;

    /// <summary>
    /// The counts an invalidation took from coupled rows without touching their own subtree, kept with the widths they
    /// followed from and their couplings: a query takes one back when neither width has moved, rather than
    /// recounting the row. A subtree invalidation discards them as it discards any count, since what is inside or
    /// the row itself may have changed. Internal so that a count can test it inline and a page with nothing kept pays
    /// no call.
    /// </summary>
    internal Dictionary<Element, (int Rows, int Intrinsic, WidthBasis Basis, WidthCoupling[] Couplings)>? WidthChecked;

    /// <summary>
    /// The flex row items changes reached since the last query, each with its container: the next query checks each
    /// once (<c>SizeQuery.VerifyPendingCouplings</c>) against what the container's lines were laid out from, and drops
    /// the counts coupled through the container only when one moved. One list, kept and cleared, so queuing allocates
    /// nothing once it has grown.
    /// </summary>
    internal List<(Element Point, Coupling Coupling, int Index)>? PendingCouplings;

    /// <summary>How a container above a coupled row can move its width from outside the row's subtree.</summary>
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

    /// <summary>One place above a coupled row through which a change outside the row's subtree can move its width.</summary>
    internal readonly record struct WidthCoupling(Element Point, CouplingKind Kind);

    /// <summary>
    /// The widths a coupled row's count followed from (<c>SizeQuery.WidthBasis</c>): its own and its content's, or the
    /// one that decides both, given as both.
    /// </summary>
    internal readonly record struct WidthBasis(double Width, double ContentWidth);

    /// <summary>
    /// A container kept rows are coupled through: how (it can be a flex row and absolutely positioned at once, for
    /// different rows), the rows, and for a flex row what its lines were laid out from, as of the last query that
    /// described it (<c>SizeQuery.Describe</c>). Only a change that reaches it changes any of that: its own style
    /// invalidates its subtree, which forgets it.
    /// </summary>
    internal sealed class Coupling
    {
        internal readonly HashSet<Element> Rows = new(ReferenceEqualityComparer.Instance);
        internal bool FlexRow;
        internal bool Grid;
        internal bool Absolute;

        /// <summary>The flex row's items that are rows themselves, whose intrinsic widths count their own items.</summary>
        internal Element[]? RowItems;

        /// <summary>The flex row's inner width, items and their sizes, which its lines were laid out from.</summary>
        internal double Available;
        internal Element[]? Items;
        internal FlexRow.Item[]? Sizes;

        /// <summary>
        /// Per item, what its layout state was made of (<c>NativeCssQuery.LayoutSourcesOf</c>) and whether it had content:
        /// unchanged, its size cannot have moved, so a check need not compute it. Null for an item that is a row itself.
        /// </summary>
        internal Styling.NativeCssQuery.LayoutSource[]?[]? Sources;
        internal bool[]? Contents;

        /// <summary>
        /// Per item whose layout values substitute a <c>var()</c>, the rules declaring a custom property that matched it
        /// (<c>NativeCssQuery.CustomSourcesOf</c>): a design token changed by a class on the item moves its size without
        /// changing its layout state. Null for an item that substitutes none.
        /// </summary>
        internal Styling.NativeCssQuery.LayoutSource[]?[]? CustomSources;
    }

    /// <summary>The coupling kept for container <paramref name="point"/>, created when there is none yet.</summary>
    internal Coupling CouplingAt(Element point)
    {
        var couplings = _couplings ??= new(ReferenceEqualityComparer.Instance);
        if (!couplings.TryGetValue(point, out var coupling))
        {
            coupling = new Coupling();
            couplings.Add(point, coupling);
        }

        return coupling;
    }

    /// <summary>
    /// Notes that <paramref name="element"/>'s row count depends on <paramref name="basis"/>, the widths it
    /// followed from, which a change outside its subtree can move only through <paramref name="couplings"/>: an
    /// invalidation that reaches one drops it and the counts up to the container, which include it, and keeps it for
    /// <see cref="TryTakeWidthChecked"/>. Any other invalidation leaves it as it is.
    /// </summary>
    internal void NoteWidthDependent(Element element, WidthBasis basis, WidthCoupling[] couplings)
    {
        Forget(element);
        if (couplings.Length == 0)
        {
            return;
        }

        (_widthDependent ??= new(ReferenceEqualityComparer.Instance))[element] = (basis, couplings);
        foreach (var coupling in couplings)
        {
            CouplingAt(coupling.Point).Rows.Add(element);
        }
    }

    // Stops keeping element as a coupled row, and each container it was coupled through that keeps no other.
    private void Forget(Element element)
    {
        if (_widthDependent is null || !_widthDependent.Remove(element, out var entry))
        {
            return;
        }

        foreach (var coupling in entry.Couplings)
        {
            if (_couplings!.TryGetValue(coupling.Point, out var kept) && kept.Rows.Remove(element) && kept.Rows.Count == 0)
            {
                _couplings.Remove(coupling.Point);
            }
        }
    }

    /// <summary>
    /// Takes back the count an invalidation dropped from coupled row <paramref name="element"/> without touching its
    /// subtree, with the widths it was taken at and its couplings; the caller keeps it only if neither has moved.
    /// </summary>
    internal bool TryTakeWidthChecked(Element element, out int rows, out int intrinsic, out WidthBasis basis, out WidthCoupling[] couplings)
    {
        if (WidthChecked is not null && WidthChecked.Remove(element, out var known))
        {
            (rows, intrinsic, basis, couplings) = known;
            return true;
        }

        (rows, intrinsic, basis, couplings) = (0, 0, default, []);
        return false;
    }

    /// <summary>
    /// Drops the counts of the rows coupled through flex row <paramref name="point"/>, whose item a pending check found
    /// moved, and every count between each of them and the container, keeping each row's for <see cref="TryTakeWidthChecked"/>.
    /// The container and what is above it were dropped by the change itself.
    /// </summary>
    internal void DropCoupledTo(Element point, Action checkpoint, CancellationToken token)
    {
        if (_couplings is not null && _couplings.TryGetValue(point, out var coupling))
        {
            var work = 0;
            Drop(point, coupling, checkpoint, token, ref work);
        }
    }

    private void Drop(Element point, Coupling coupling, Action checkpoint, CancellationToken token, ref int work)
    {
        var rows = _dropping ??= [];
        rows.AddRange(coupling.Rows);

        // Keep every count before dropping any: a coupled row inside another is the outer one's descendant.
        foreach (var row in rows)
        {
            if ((++work & 255) == 0) { token.ThrowIfCancellationRequested(); checkpoint(); }
            if (Rows.TryGetValue(row, out var count) && _widthDependent!.TryGetValue(row, out var entry))
            {
                (WidthChecked ??= new(ReferenceEqualityComparer.Instance))[row] = (count, IntrinsicOf(row, count), entry.Basis, entry.Couplings);
            }
        }

        foreach (var row in rows)
        {
            // An absolutely positioned box is sized by its containing block, which can be outside a row above it: that
            // row's own width then says nothing about the count it took from inside the box.
            var positioned = _widthDependent!.TryGetValue(row, out var entry) ? InnermostPositioned(entry.Couplings) : null;
            var outside = false;
            Forget(row);
            for (Element? ancestor = row; ancestor is not null; ancestor = ancestor.ParentNode as Element)
            {
                if ((++work & 255) == 0) { token.ThrowIfCancellationRequested(); checkpoint(); }
                RemoveRows(ancestor);
                if (outside) WidthChecked?.Remove(ancestor);
                outside |= ReferenceEquals(ancestor, positioned);
                if (ReferenceEquals(ancestor, point)) break;
            }
        }

        rows.Clear();
    }

    // The nearest absolutely positioned inclusive ancestor of the row these couplings are of, listed from the inside out.
    private static Element? InnermostPositioned(WidthCoupling[] couplings)
    {
        foreach (var coupling in couplings)
        {
            if (coupling.Kind == CouplingKind.Content) return coupling.Point;
        }

        return null;
    }

    // Drops the counts of the rows whose width a change at changed can have moved without invalidating their own
    // subtree. Only changed and its ancestors can be containers it reaches; at each, the child on the way down decides
    // for every row coupled through it at once.
    private void InvalidateWidthDependent(Element changed, Action checkpoint, CancellationToken token, ref int work)
    {
        if (_couplings is not { Count: > 0 } couplings)
        {
            return;
        }

        Element? item = null;
        for (Element? point = changed; point is not null; point = point.ParentNode as Element)
        {
            if ((++work & 255) == 0) { token.ThrowIfCancellationRequested(); checkpoint(); }
            if (couplings.TryGetValue(point, out var coupling) && Reaches(point, coupling, item, changed))
            {
                Drop(point, coupling, checkpoint, token, ref work);
            }

            // An element without a box of its own is no item: a change to it is one to the items of what is above it.
            if (!IsContents(point)) item = point;
        }
    }

    // Whether element was display: contents when it was last measured, so that its children stand in its parent's box.
    private bool IsContents(Element element) => Boxes.TryGetValue(element, out var kind) && kind == BoxKind.Contents;

    // Whether a change at changed, whose way down from point passes through item, can move the widths of the rows coupled
    // through point. No item means that the change is to which items point has: changed is point, or a box-less element
    // whose children are its items. A change to a flex row's item whose old size is known is queued for the next query to
    // check instead.
    private bool Reaches(Element point, Coupling coupling, Element? item, Element changed)
    {
        if (coupling.Absolute || item is null)
        {
            return true;
        }

        var own = ReferenceEquals(item, changed);
        if (coupling.Grid && own)
        {
            return true;
        }

        if (coupling.FlexRow && (own || coupling.RowItems is { } rows && Array.IndexOf(rows, item) >= 0))
        {
            return !Defer(point, coupling, item);
        }

        return false;
    }

    // Queues item of flex row point for the next query to check, once however many changes reach it; false when what
    // the container's lines were laid out from does not include it.
    private bool Defer(Element point, Coupling coupling, Element item)
    {
        if (coupling.Items is not { } items || Array.IndexOf(items, item) is not (>= 0 and var index))
        {
            return false;
        }

        var pending = PendingCouplings ??= [];
        foreach (var queued in pending)
        {
            if (ReferenceEquals(queued.Point, point) && queued.Index == index) return true;
        }

        pending.Add((point, coupling, index));
        return true;
    }

    internal void InvalidateChildren(Element parent, Action checkpoint, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        checkpoint();
        // Only used when selector dependencies prove that a child-list edit cannot change
        // existing siblings' rendering. Flex sizes and positions are never retained.
        var work = 0;
        InvalidateWidthDependent(parent, checkpoint, token, ref work);
        InvalidateHolders(parent, checkpoint, token, ref work);
        token.ThrowIfCancellationRequested();
    }

    // Drops what a change among the children of parent, or to whether one has a box, can move above it: the children of
    // the box that holds them, which is above parent when that has none of its own, and the counts of every ancestor.
    private void InvalidateHolders(Element? parent, Action checkpoint, CancellationToken token, ref int work)
    {
        var holds = true;
        for (var ancestor = parent; ancestor is not null; ancestor = ancestor.ParentNode as Element)
        {
            if ((++work & 255) == 0) { token.ThrowIfCancellationRequested(); checkpoint(); }
            if (holds)
            {
                Children.Remove(ancestor);
                holds = IsContents(ancestor);
            }

            RemoveRows(ancestor);
            Heights.Remove(ancestor);
            WidthChecked?.Remove(ancestor);
        }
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
            Boxes.Remove(element);
            RemoveRows(element);
            Heights.Remove(element);
            WidthChecked?.Remove(element);
            Forget(element);
            _couplings?.Remove(element);
            if (PendingCouplings is { Count: > 0 } checks)
            {
                // A container whose own subtree changed has its rows' counts evicted already: nothing to check.
                for (var i = checks.Count - 1; i >= 0; i--)
                {
                    if (ReferenceEquals(checks[i].Point, element)) checks.RemoveAt(i);
                }
            }
        }
        InvalidateHolders(root.ParentNode as Element, checkpoint, token, ref work);
        token.ThrowIfCancellationRequested();
    }
}

/// <summary>What an element adds to the box tree (https://drafts.csswg.org/css-display-3/#box-generation).</summary>
internal enum BoxKind : byte
{
    /// <summary>Nothing, and nothing inside it does: it is not rendered.</summary>
    None,

    /// <summary>A box, which holds the boxes of its content.</summary>
    Box,

    /// <summary>No box of its own: <c>display: contents</c> puts its children in its place in the box around it.</summary>
    Contents,
}

/// <summary>Where an element's subtree has an authored height that is not <c>auto</c>.</summary>
[Flags]
internal enum AuthoredHeights : byte
{
    /// <summary>Nowhere: its boxes are as tall as their rows.</summary>
    None = 0,

    /// <summary>On the element itself.</summary>
    Own = 1,

    /// <summary>On something inside it.</summary>
    Inside = 2,
}

/// <summary>
/// The elements whose boxes are directly inside <paramref name="parent"/>'s, in tree order, found as far as a query has
/// asked: its rendered child elements, with the children of one that has no box of its own (<see cref="BoxKind.Contents"/>)
/// in its place.
/// </summary>
internal sealed class BoxChildren(Element parent) : List<Element>
{
    /// <summary>The node to look at next, or <see langword="null"/> when every child is found.</summary>
    internal Node? Next { get; private set; } = parent.FirstChild;

    /// <summary>Moves past <see cref="Next"/>, to its own children first when they stand in its place.</summary>
    internal void Advance(bool enter)
    {
        var node = Next!;
        Next = enter ? node.FirstChild : null;
        while (Next is null && !ReferenceEquals(node, parent))
        {
            Next = node.NextSibling;
            node = node.ParentNode!;
        }
    }
}
