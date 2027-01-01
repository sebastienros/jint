using Jint.HtmlParser;
using Jint.Browser.Accessibility;
using Jint.Browser.Dom.Views;

namespace Jint.Browser.Layout;

/// <summary>
/// The flat renderer: deterministic boxes from tree order, with horizontal single-line flex rows.
/// <para>
/// Design doc §8, "Input without layout".
/// </para>
/// </summary>
/// <remarks>
/// <para>
/// <b>One model answers both sides.</b> <c>Element.getBoundingClientRect</c>,
/// <c>document.elementFromPoint</c>, <c>DOM.getBoxModel</c>, <c>DOM.getNodeForLocation</c> and
/// <c>Input.dispatchMouseEvent(x, y)</c> are all this class, so a client that reads a box, clicks its centre
/// and asks what was hit gets one consistent story rather than three approximations that disagree.
/// </para>
/// <para>
/// <b>The rows.</b> Every element with a box gets an ordinal <c>i</c> in tree order and owns the row
/// <c>[i·R, (i+1)·R)</c> with <c>R = <see cref="RowHeight"/></c>. Its box starts at that row and is as tall
/// as its whole subtree — <c>R × (1 + descendants with a box)</c> — and as wide as the viewport. Boxes
/// therefore nest exactly as the tree does and never straddle, and the deepest box containing a point is
/// always the owner of the row the point is in, because a descendant's rows all come after its ancestor's
/// first one. So the centre of a leaf hits the leaf, the centre of a container hits a descendant — which is
/// what a browser does — and the click bubbles back up through the container.
/// </para>
/// <para>
/// <b>An authored height adds to the rows.</b> A box with a definite height is as tall as it says, unless its content's
/// rows are taller. What the heights of its children add takes up its own row first and never more than it has room for,
/// so boxes still nest (<c>FlatLayout.Height.cs</c>).
/// </para>
/// <para>
/// <b>Flex rows partition their width.</b> Stacking their children at viewport width makes a trailing icon own
/// the centre of a toolbar. <see cref="FlexRow"/> collects a row's items into lines — one, unless it wraps — and
/// shares each line's width by computed bases, min and max widths, growth, shrinkage and gaps; a line is as tall as
/// its tallest item, and the row is its own row plus its lines. The same rectangles answer hit tests, offsets and
/// resize measurements. Other formatting remains the flat model: no margins, main-axis justification or ordering, and
/// text is one row wide unless the host measures it (<see cref="TextMeasurer"/>, <c>FlatLayout.Text.cs</c>).
/// </para>
/// <para>
/// <b>Grid items are placed in their tracks.</b> <see cref="GridPlacement"/> gives each item of a grid whose column
/// tracks resolve a cell, by CSS Grid 2's line placement and sparse row auto-placement; the item is offset and sized
/// by the columns of its area, and a grid row shares vertical space as a flex row does.
/// </para>
/// <para>
/// <b>PageLayout owns reuse and invalidation.</b> This factory still builds a fresh layout. The page may
/// share its size query and cascade until a Browser-owned mutation, environment change or lifecycle boundary.
/// Unclassified native writers and construction keep query-local measurements. No layout mutation observer
/// is installed, so pages which never read geometry allocate no layout observer records.
/// </para>
/// </remarks>
internal sealed partial class FlatLayout
{
    /// <summary>The height of one row, which is the height of a leaf element's box.</summary>
    /// <remarks>
    /// A line height, and the one number the whole model is built from. It is deliberately not
    /// configurable: a client that computes a coordinate from a box this model gave it gets the same answer
    /// whatever it is, and a host that could change it would change every recorded coordinate with it.
    /// </remarks>
    internal const double RowHeight = 16;

    private readonly List<(Element Element, FlatBox Box, bool Hittable)> _boxes = [];

    private FlatLayout(double viewportWidth, double viewportHeight, double scrollY, Action? checkpoint, CancellationToken token)
    {
        _checkpoint = checkpoint;
        _token = token;
        ViewportWidth = viewportWidth;
        ViewportHeight = viewportHeight;
        ScrollY = scrollY;
    }

    private readonly Action? _checkpoint;
    private readonly CancellationToken _token;
    private int _work;
    private void Step()
    {
        if ((++_work & 255) == 0)
        {
            _token.ThrowIfCancellationRequested();
            _checkpoint?.Invoke();
        }
    }

    /// <summary>The width available to the root box.</summary>
    internal double ViewportWidth { get; }

    /// <summary>The height of the window the boxes are seen through.</summary>
    internal double ViewportHeight { get; }

    /// <summary>How far the page is scrolled, which every viewport-relative answer subtracts.</summary>
    internal double ScrollY { get; }

    /// <summary>How many elements have a box, including children sharing a flex row.</summary>
    internal int Count => _boxes.Count;

    /// <summary>The height of the whole document, sharing vertical space inside flex rows.</summary>
    internal double ContentHeight => _boxes.Count > 0 ? _boxes[0].Box.Height : 0;

    /// <summary>The largest <c>scrollY</c> the document admits, which is zero for a document that fits.</summary>
    internal double MaxScrollY => Math.Max(0, ContentHeight - ViewportHeight);

    /// <summary>Lays <paramref name="document"/> out, or answers an empty layout when there is none.</summary>
    /// <param name="document">The document to walk, or <see langword="null"/>.</param>
    /// <param name="visibility">
    /// What <c>hidden</c> means, which is R7's — the <c>hidden</c> content attribute and the cascade's
    /// <c>display</c> and <c>visibility</c>. The instance is the page's, because its cascade probe latches.
    /// </param>
    /// <param name="viewportWidth">The viewport width, partitioned between children of flex rows.</param>
    /// <param name="viewportHeight">The viewport height, which bounds a hit test.</param>
    /// <param name="scrollY">How far the page is scrolled.</param>
    /// <param name="sizes">Optional measurements from the page's current layout revision.</param>
    /// <param name="checkpoint">Checks the page's execution constraints during traversal.</param>
    /// <param name="token">Cancels this layout read.</param>
    internal static FlatLayout Of(
        Document? document,
        ElementVisibility visibility,
        double viewportWidth,
        double viewportHeight,
        double scrollY,
        SizeQuery? sizes = null,
        Action? checkpoint = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        checkpoint?.Invoke();
        var layout = new FlatLayout(viewportWidth, viewportHeight, scrollY, checkpoint, token);
        sizes ??= new SizeQuery(document, visibility, viewportWidth, visibility.CreateTraversal(document), checkpoint, token);
        foreach (var element in sizes.Boxes())
        {
            layout._boxes.Add((element, sizes.Place(element), !IsUnhittable(element, visibility, sizes.Cascade)));
        }

        return layout;
    }

    /// <summary>
    /// Whether <paramref name="element"/>'s box is <c>visibility: hidden</c> or <c>collapse</c>: laid out, but
    /// never the target of a hit test, which goes to the visible box under it instead.
    /// </summary>
    internal static bool IsInvisible(Element element, ElementVisibility visibility, CssCascade.Traversal? cascade)
        => visibility.RenderingReasonFor(element, cascade) == AxIgnoredReason.NotVisible;

    /// <summary>
    /// Whether <paramref name="element"/> is never the target of a pointer: CSS UI 4 §6.2 makes an element whose
    /// <c>pointer-events</c> computes to <c>none</c> — which its descendants inherit — transparent to the hit test,
    /// so a press lands on what is under it. A canvas grid drawn over its toolbox, a backdrop's decoration, an
    /// overlay that only shows.
    /// </summary>
    internal static bool TakesNoPointer(Element element, CssCascade.Traversal? cascade)
        => cascade?.LayoutOf(element) is { } style && CssCascade.ValueOf(style, "pointer-events") == "none";

    // Not the target of a hit test: invisible, or transparent to the pointer.
    private static bool IsUnhittable(Element element, ElementVisibility visibility, CssCascade.Traversal? cascade)
        => IsInvisible(element, visibility, cascade) || TakesNoPointer(element, cascade);

    /// <summary>
    /// Whether no style sheet decides that <paramref name="element"/> has no rendering: it is metadata, or the content of a
    /// closed <c>&lt;details&gt;</c>. The same goes for everything in it.
    /// </summary>
    internal static bool IsNeverDrawn(Element element) => IsMetadata(element) || IsClosedDetailsContent(element);

    /// <summary>Whether <paramref name="element"/> is metadata content that a rendering never draws.</summary>
    private static bool IsMetadata(Element element)
    {
        if (element is { NamespaceUri: Namespaces.Html, LocalName: "head" })
        {
            return true;
        }

        return element.LocalName is "script" or "style" or "template" or "noscript" or "title" or "meta" or "link";
    }

    /// <summary>
    /// Whether <paramref name="element"/> is the content of a closed <c>&lt;details&gt;</c>: a child other than its
    /// summary, which HTML's rendering puts in the details' content slot with <c>content-visibility: hidden</c>
    /// (https://html.spec.whatwg.org/multipage/rendering.html#the-details-and-summary-elements). Nothing in it is
    /// drawn or hit, and the details is only as tall as its summary, so here it has no box: a closed dropdown's
    /// panel does not cover the open one beside it. Chromium still reports its geometry, which the flat model,
    /// with boxes that are rows, cannot give it without making the details as tall as its content.
    /// </summary>
    private static bool IsClosedDetailsContent(Element element)
        // The summary for the details is its first summary child; any other summary is content like the rest.
        => element.ParentNode is Element { NamespaceUri: Namespaces.Html, LocalName: "details" } details
            && !details.HasAttribute("open")
            && !(element is { NamespaceUri: Namespaces.Html, LocalName: "summary" } && Events.ActivationBehaviors.IsSummaryForItsParentDetails(element));

    /// <summary>The box of <paramref name="element"/> in document coordinates, or <see langword="null"/>.</summary>
    internal FlatBox? DocumentBoxOf(Element element)
    {
        foreach (var (candidate, box, _) in _boxes)
        {
            Step();
            if (ReferenceEquals(candidate, element))
            {
                return box;
            }
        }

        return null;
    }

    /// <summary>The box of <paramref name="element"/> relative to the viewport, or <see langword="null"/>.</summary>
    internal FlatBox? ClientBoxOf(Element element)
        => DocumentBoxOf(element) is { } box ? box with { Y = box.Y - ScrollY } : null;

    /// <summary>
    /// https://drafts.csswg.org/cssom-view/#dom-document-elementfrompoint — the topmost box at
    /// <paramref name="x"/>, <paramref name="y"/> in viewport coordinates, or <see langword="null"/>.
    /// </summary>
    /// <remarks>
    /// The rectangles are checked in reverse tree order, so descendants win. A point outside the viewport hits
    /// nothing, which is what CSSOM View says.
    /// </remarks>
    internal Element? ElementFromPoint(double x, double y)
    {
        if (double.IsNaN(x) || double.IsNaN(y) || x < 0 || y < 0 || x >= ViewportWidth || y >= ViewportHeight)
        {
            return null;
        }

        var documentY = y + ScrollY;
        for (var i = _boxes.Count - 1; i >= 0; i--)
        {
            var (element, box, hittable) = _boxes[i];
            if (hittable && x >= box.X && x < box.Right && documentY >= box.Y && documentY < box.Bottom)
            {
                return element;
            }
        }

        return null;
    }

    // A point read owns the same measurements as a complete layout, but only places branches
    // crossing its vertical coordinate. It must not be consulted again after dispatching a listener.
    internal readonly struct PointQuery(SizeQuery sizes, double width, double height, double scrollY)
    {
        internal FlatBox? ClientBoxOf(Element element)
        {
            if (!sizes.HasBox(element)) return null;
            var box = sizes.Place(element);
            return box with { Y = box.Y - scrollY };
        }

        /// <summary>What an event at an element a pointer hit measures its offsets from.</summary>
        internal HitBox? HitBoxOf(Element element)
            => ClientBoxOf(element) is { } box ? new(box.X + sizes.BorderLeft(element), box.Y) : null;

        /// <summary>Where the content of <paramref name="element"/> starts, inside its border and padding: the edge of an image button's image.</summary>
        internal (double X, double Y)? ContentCornerOf(Element element)
            => ClientBoxOf(element) is { } box ? (box.X + sizes.InsetOf(element).Left, box.Y) : null;

        internal Element? ElementFromPoint(double x, double y)
            => double.IsNaN(x) || double.IsNaN(y) || x < 0 || y < 0 || x >= width || y >= height
                ? null : sizes.ElementFromPoint(x, y + scrollY);

        /// <summary>Whether <paramref name="element"/> has a box that reaches over <paramref name="y"/>.</summary>
        internal bool Covers(Element element, double y) => ClientBoxOf(element) is { } box && y >= box.Y && y < box.Bottom;
    }

    /// <summary>Whether <paramref name="element"/> is absolutely positioned, out of its parent's flow.</summary>
    private static bool IsOutOfFlow(Element element, CssCascade.Traversal? cascade)
        => cascade?.LayoutOf(element) is { } style
            && CssCascade.ValueOf(style, "position") is "absolute" or "fixed";

    /// <summary>
    /// The used width of a left or right border (https://drafts.csswg.org/css-backgrounds-3/#border-width), given the names
    /// of its style and its width: none unless its style draws one; <c>thin</c>, <c>medium</c> — what a border given only a
    /// style has — and <c>thick</c> are the 1, 3 and 5px browsers draw; and a length is
    /// <see href="https://drafts.csswg.org/css-values-4/#snap-a-length-as-a-border-width">snapped</see> down to whole
    /// pixels, but never to none.
    /// </summary>
    internal static double BorderWidth(Styling.NativeCssComputedStyle style, string drawn, string width, Viewport viewport)
    {
        if (CssCascade.ValueOf(style, drawn) is null or "" or "none" or "hidden")
        {
            return 0;
        }

        var text = ResolvedLengths.Resolve(width, style.GetNormalizedProperty(width), style, viewport);
        var pixels = text.Trim().ToLowerInvariant() switch
        {
            "thin" => 1,
            "" or "medium" => 3,
            "thick" => 5,
            _ => ResolvedLengths.NonNegativePixels(text, 0) ?? 0,
        };
        return pixels is > 0 and < 1 ? 1 : Math.Floor(pixels);
    }

    /// <summary>
    /// A synchronous size-only query: ancestors decide visibility and width; flex siblings also determine
    /// distributed widths and stretched heights. Unrelated document branches need no rows.
    /// PageLayout may retain native measurement data across classified writes, never its old cascade or guards.
    /// Native mutation scopes, parsing and unclassified callbacks always get independent queries.
    /// </summary>
    internal sealed partial class SizeQuery(
        Document? document,
        ElementVisibility visibility,
        double viewportWidth,
        CssCascade.Traversal? cascade, SizeMeasurements? measurements, PageLayoutDiagnostics? diagnostics,
        PageText? pageText, Action? checkpoint = null, CancellationToken token = default)
    {
        internal SizeQuery(Document? document, ElementVisibility visibility, double viewportWidth,
            CssCascade.Traversal? cascade, Action? checkpoint = null, CancellationToken token = default)
            : this(document, visibility, viewportWidth, cascade, null, null, null, checkpoint, token) { }

        private int _work;
        internal SizeMeasurements Measurements { get; } = measurements ?? new();
        private readonly HashSet<Element>? _retainedRows = diagnostics is null || measurements is null
            ? null : new(measurements.Rows.Keys, ReferenceEqualityComparer.Instance);

        // The elements whose boxes are directly inside element's, found one by one as the caller goes on, so that a query
        // which stops early reads no style of the siblings after it.
        private ChildSequence Children(Element element) => new(this, ListOf(element));

        private struct ChildSequence(SizeQuery query, BoxChildren children)
        {
            private int _next;

            public Element Current { get; private set; } = null!;

            public readonly ChildSequence GetEnumerator() => this;

            public bool MoveNext()
            {
                if (query.ChildAt(children, _next) is not { } child) return false;
                _next++;
                Current = child;
                return true;
            }
        }

        private BoxChildren ListOf(Element element)
        {
            if (!Measurements.Children.TryGetValue(element, out var children))
            {
                children = new BoxChildren(element);
                Measurements.Children.Add(element, children);
            }

            return children;
        }

        private Element? ChildAt(BoxChildren children, int index)
        {
            while (children.Count <= index)
            {
                if (children.Next is not { } node)
                {
                    return null;
                }

                Step();
                var kind = node is Element child ? KindOf(child) : BoxKind.None;
                children.Advance(enter: kind == BoxKind.Contents);
                if (kind == BoxKind.Box)
                {
                    children.Add((Element) node);
                }
            }

            return children[index];
        }

        /// <summary>
        /// The element whose box holds <paramref name="element"/>'s: its parent, or, when that has no box of its own
        /// (<see cref="BoxKind.Contents"/>), the nearest ancestor that has one.
        /// </summary>
        internal Element? BoxParent(Element element)
        {
            var parent = element.ParentNode as Element;
            while (parent is not null && KindOf(parent) == BoxKind.Contents)
            {
                Step();
                parent = parent.ParentNode as Element;
            }

            return parent;
        }

        /// <summary>Every element that has a box, in tree order.</summary>
        internal IEnumerable<Element> Boxes()
        {
            if (document?.DocumentElement is not { } root || !HasBox(root))
            {
                yield break;
            }

            yield return root;
            var open = new Stack<(BoxChildren Children, int Next)>();
            open.Push((ListOf(root), 0));
            while (open.TryPop(out var level))
            {
                Step();
                if (ChildAt(level.Children, level.Next) is not { } child)
                {
                    continue;
                }

                yield return child;
                open.Push((level.Children, level.Next + 1));
                open.Push((ListOf(child), 0));
            }
        }

        private void Step()
        {
            if ((++_work & 255) == 0) { token.ThrowIfCancellationRequested(); checkpoint?.Invoke(); }
        }
        internal CssCascade.Traversal? Cascade => cascade;

        private Dictionary<Element, int> _rows => Measurements.Rows;
        private readonly Dictionary<Element, double> _widths = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<Element, (double Left, double Right)> _insets = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<Element, double> _heights = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<Element, FlatBox> _sizes = new(ReferenceEqualityComparer.Instance);

        private readonly Dictionary<Element, FlatBox> _positions = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<Element, (int Next, double Offset)> _childrenPlaced = new(ReferenceEqualityComparer.Instance);
        private readonly List<(Element Element, bool Visited, FlatBox Box)> _pointPending = [];
        private readonly List<Element> _scratchAncestors = [];
        private readonly List<(Element Element, bool Visited)> _rowPending = [];
        private readonly List<(Element Element, int Next, int Rows, int Limit, bool Horizontal)> _heightUpToPending = [];
        private Viewport? _viewport;

        // Allocated by the first grid a query meets: a document without one pays nothing for it.
        private Dictionary<Element, GridPlacement?>? _grids;

        // Allocated by the first flex row a query lays out: its lines, and which line and index each of its items has.
        private Dictionary<Element, FlexRow.Lines>? _flexLines;
        private Dictionary<Element, (FlexRow.Lines Lines, int Index)>? _flexItems;

        // The items of each flex row that are rows themselves, for the couplings of the counts inside it that take a width.
        private Dictionary<Element, Element[]?>? _rowItems;

        // A row container's max-content and min-content widths as a flex item, which no container's width decides, by
        // the depth they were asked at: a value cut off by the depth limit is an answer for that depth only.
        private Dictionary<(Element Element, int Depth), double>? _maxContent;
        private Dictionary<(Element Element, int Depth), double>? _minContent;

        private bool TryRows(Element element, out int rows)
        {
            if (!_rows.TryGetValue(element, out rows)) return false;
            if (_retainedRows?.Remove(element) == true) diagnostics!.RetainedRowUsed();
            return true;
        }

        /// <summary>CSSOM View's topmost box, with the complete layout's reverse tree-order precedence.</summary>
        internal Element? ElementFromPoint(double x, double y)
        {
            token.ThrowIfCancellationRequested();
            checkpoint?.Invoke();
            if (document?.DocumentElement is not { } root || !HasBox(root)) return null;
            var pending = _pointPending;
            var start = pending.Count;
            try
            {
                pending.Add((root, false, default));
                while (pending.Count > start)
                {
                    var frame = pending[^1];
                    pending.RemoveAt(pending.Count - 1);
                    Step();
                    if (frame.Visited)
                    {
                        var visitedBox = frame.Box;
                        if (x >= visitedBox.X && y < visitedBox.Bottom)
                        {
                            var right = double.IsNaN(visitedBox.Width)
                                ? visitedBox.X + WidthOf(frame.Element)
                                : visitedBox.Right;
                            if (x < right && !IsUnhittable(frame.Element, visibility, cascade))
                            {
                                token.ThrowIfCancellationRequested();
                                checkpoint?.Invoke();
                                return frame.Element;
                            }
                        }
                        continue;
                    }
                    var position = PositionOf(frame.Element);
                    // Overlay never shifts Y upward, and every descendant fits vertically inside what its
                    // ancestor occupies. Prune elements below y without measuring their subtrees.
                    if (y < position.Y) continue;

                    FlatBox box;
                    if (!_sizes.ContainsKey(frame.Element) && CanPruneHeightBounded(frame.Element))
                    {
                        var needed = y - position.Y;
                        if (needed >= RowHeight)
                        {
                            var requiredRows = (int) Math.Min(int.MaxValue, Math.Floor(needed / RowHeight) + 1);
                            if (HeightUpTo(frame.Element, requiredRows * RowHeight) <= needed)
                            {
                                continue;
                            }
                        }
                        // Defer WidthOf until (and only if) no descendant handles the point, which is above the bottom.
                        box = new FlatBox(position.X, position.Y, double.NaN, double.PositiveInfinity);
                    }
                    else
                    {
                        box = BoxAt(frame.Element, position);
                        if (y >= ReachOf(frame.Element, box)) continue;
                    }
                    pending.Add((frame.Element, true, box));
                    foreach (var child in Children(frame.Element))
                    {
                        Step();
                        pending.Add((child, false, default));
                    }
                }
                token.ThrowIfCancellationRequested();
                checkpoint?.Invoke();
                return null;
            }
            finally
            {
                if (pending.Count > start) pending.RemoveRange(start, pending.Count - start);
            }
        }

        private bool CanPruneHeightBounded(Element element)
        {
            if (cascade?.LayoutOf(element) is { } style && CssCascade.ValueOf(style, "position") == "absolute")
            {
                return false;
            }

            // Its height is its own, or its box may be squeezed into its parent's: its rows bound neither.
            if (HeightText(element) is not null || DefiniteInside(element))
            {
                return false;
            }

            if (BoxParent(element) is { } parent)
            {
                // A box sized by its parent, or a grid item stretched to its area, is taller than its own rows,
                // which are all HeightUpTo counts.
                var arrangement = FlexRow.ArrangementOf(parent, cascade);
                if (SizedByParent(element, parent, arrangement)
                    || arrangement == FlexRow.Arrangement.Grid && StretchedInGrid(element, parent) is not null)
                {
                    return false;
                }
            }
            return RatioHeight(element) is null;
        }

        // The same placement serves a whole layout and a single rectangle. A rectangle needs its
        // ancestors and preceding siblings, but never the positions of unrelated descendants.
        internal FlatBox Place(Element target)
        {
            if (!HasBox(target))
            {
                return FlatBox.Empty;
            }

            return BoxAt(target, PositionOf(target));
        }

        // The box of an element placed at position.
        private FlatBox BoxAt(Element element, FlatBox position)
        {
            return Overlay(element, new FlatBox(position.X, position.Y, Measure(element).Width, PlacedHeight(element)));
        }

        private FlatBox PositionOf(Element target)
        {
            if (_positions.TryGetValue(target, out var position))
            {
                return position;
            }

            var ancestors = _scratchAncestors;
            var start = ancestors.Count;
            try
            {
                for (var element = target; !_positions.ContainsKey(element); element = BoxParent(element)!)
                {
                    Step();
                    if (ReferenceEquals(element, document?.DocumentElement))
                    {
                        _positions.Add(element, FlatBox.Empty);
                        break;
                    }

                    ancestors.Add(element);
                }

                while (ancestors.Count > start)
                {
                    var element = ancestors[^1];
                    ancestors.RemoveAt(ancestors.Count - 1);
                    Step();
                    if (_positions.ContainsKey(element))
                    {
                        continue;
                    }

                    var parent = BoxParent(element)!;
                    var parentBox = _positions[parent];
                    var arrangement = FlexRow.ArrangementOf(parent, cascade);
                    if (arrangement == FlexRow.Arrangement.Grid && GridOf(parent) is { } grid)
                    {
                        _positions[element] = PlaceInGrid(element, parent, parentBox, grid);
                        continue;
                    }

                    if (arrangement is FlexRow.Arrangement.Row or FlexRow.Arrangement.Wrap)
                    {
                        _positions[element] = PlaceInRow(element, parent, parentBox);
                        continue;
                    }

                    if (DefiniteInside(parent))
                    {
                        PlaceInFlow(parent, parentBox);
                        continue;
                    }

                    var (next, offset) = _childrenPlaced.TryGetValue(parent, out var placed) ? placed : (0, RowHeight);
                    var contentX = parentBox.X + InsetOf(parent).Left;
                    var children = ListOf(parent);
                    for (; ChildAt(children, next) is { } child; next++)
                    {
                        Step();
                        _positions[child] = new FlatBox(PlacedX(child, contentX), PlacedY(child, parentBox, parentBox.Y + offset), 0, 0);
                        if (ReferenceEquals(child, element))
                        {
                            // Its height affects the next sibling, not its own vertical origin. Leave
                            // this index pending so a later sibling query measures it when needed.
                            break;
                        }

                        offset += OccupiedHeight(child);
                    }

                    _childrenPlaced[parent] = (next, offset);
                }
            }
            finally
            {
                if (ancestors.Count > start) ancestors.RemoveRange(start, ancestors.Count - start);
            }

            return _positions[target];
        }

        /// <summary>
        /// The left edge of <paramref name="child"/>: <paramref name="staticX"/>, where the flow puts it, unless it is
        /// absolutely positioned. CSS 2 §10.3.7: such a box starts its <c>left</c> from its containing block's left edge —
        /// that of the block's padding box, inside its border (§10.1) — or, with <c>left: auto</c>, ends its <c>right</c>
        /// from that block's right edge; with both auto it keeps its static position. CSS Transforms 1 §6: a translation then moves it, and nothing else. Popper
        /// places dropdown menus, tooltips and popovers this way — <c>inset: 0 0 auto auto</c> and a
        /// <c>translate()</c> it works out from the offset parent — so a menu wider than its toggle opens back
        /// into the viewport instead of past its edge. Vertically, <see cref="PlacedY"/> places it.
        /// </summary>
        private double PlacedX(Element child, double staticX)
        {
            if (cascade?.LayoutOf(child) is not { } style
                || CssCascade.ValueOf(style, "position") is not ({ } position and ("absolute" or "fixed")))
            {
                return staticX;
            }

            var block = ContainingBlock(child, position);
            var blockX = block is not null && _positions.TryGetValue(block, out var placed) ? placed.X + BorderLeft(block) : 0;
            var blockWidth = block is not null ? PaddingWidth(block) : ViewportOf().Width;
            var x = staticX;
            if (OffsetOf(style, "left", blockWidth) is { } left)
            {
                x = blockX + left;
            }
            else if (OffsetOf(style, "right", blockWidth) is { } right)
            {
                x = blockX + blockWidth - right - WidthOf(child);
            }

            return x + TranslationX(style, child);
        }

        /// <summary>
        /// The top edge of <paramref name="child"/>: <paramref name="staticY"/>, its row, unless it is absolutely
        /// positioned with a vertical inset that keeps it inside both its containing block and its parent. CSS 2
        /// §10.6.4: <c>top</c> puts it that far below the containing block's top, or, with <c>top: auto</c>,
        /// <c>bottom</c> ends it that far above the block's bottom — a card's badges laid along the bottom of its
        /// image header with <c>bottom: 12px</c>. A box the inset would move outside either keeps its row: every
        /// descendant then still fits vertically inside its ancestors, which the hit test relies on. Its rows, and
        /// what follows it, stay where the flow puts them; its descendants move with it.
        /// </summary>
        private double PlacedY(Element child, FlatBox parentBox, double staticY)
        {
            if (cascade?.LayoutOf(child) is not { } style
                || CssCascade.ValueOf(style, "position") != "absolute"
                || PositionedAncestor(child) is not { } block
                || !_positions.TryGetValue(block, out var blockBox))
            {
                return staticY;
            }

            var blockHeight = PlacedHeight(block);
            var height = ExtentOf(child);
            double y;
            if (OffsetOf(style, "top", blockHeight) is { } top)
            {
                y = blockBox.Y + top;
            }
            else if (OffsetOf(style, "bottom", blockHeight) is { } bottom)
            {
                y = blockBox.Y + blockHeight - bottom - height;
            }
            else
            {
                return staticY;
            }

            var parentBottom = parentBox.Y + ExtentOf(BoxParent(child)!);
            return y >= blockBox.Y && y + height <= blockBox.Y + ExtentOf(block) && y >= parentBox.Y && y + height <= parentBottom
                ? y
                : staticY;
        }

        // CSS 2 §10.1: an absolutely positioned box's nearest positioned ancestor, or null for the viewport, which holds a
        // fixed box and one without such an ancestor.
        private Element? ContainingBlock(Element element, string position) => position == "absolute" ? PositionedAncestor(element) : null;

        // The width of that containing block. An ancestor's is known when a box asks: WidthOf goes from the root down.
        private double PositioningWidth(Element element, string position)
            => ContainingBlock(element, position) is { } block ? PaddingWidth(block) : ViewportOf().Width;

        /// <summary>
        /// https://drafts.csswg.org/cssom-view/#dom-htmlelement-offsetparent: the nearest ancestor that is positioned —
        /// whose <c>position</c> is not <c>static</c> — below the body, or <see langword="null"/>. It is both the
        /// containing block an absolutely positioned box is placed in and the offset parent script measures from,
        /// which Popper's placement relies on agreeing. An ancestor without a box of its own is neither.
        /// </summary>
        internal Element? PositionedAncestor(Element element)
        {
            var body = element.OwnerDocument is { } owner ? Dom.DomDocumentElements.Body(owner) : null;
            for (var ancestor = BoxParent(element); ancestor is not null && !ReferenceEquals(ancestor, body); ancestor = BoxParent(ancestor))
            {
                Step();
                if (cascade?.LayoutOf(ancestor) is { } style && CssCascade.ValueOf(style, "position") is { } position
                    && position is not ("" or "static"))
                {
                    return ancestor;
                }
            }

            return null;
        }

        // An inset in pixels, negative ones included, resolved as getComputedStyle resolves it; a percentage is of the
        // containing block's width. Null for auto.
        private double? OffsetOf(Styling.NativeCssComputedStyle style, string name, double basis)
            => ResolvedLengths.Pixels(ResolvedLengths.Resolve(name, style.GetNormalizedProperty(name), style, ViewportOf()), basis);

        // The horizontal distance a transform made of one translation moves the box: translate(), translateX(),
        // translate3d(), or a matrix() that only translates, as Popper and Bootstrap write them. A percentage is of the
        // box's own width. Anything else — a rotation, a scale, several functions — moves nothing here.
        private double TranslationX(Styling.NativeCssComputedStyle style, Element element)
        {
            var text = ResolvedLengths.Resolve("transform", style.GetNormalizedProperty("transform"), style, ViewportOf()).Trim();
            var open = text.IndexOf('(', StringComparison.Ordinal);
            if (open <= 0 || ResolvedLengths.Close(text, open) != text.Length - 1)
            {
                return 0;
            }

            var arguments = ResolvedValueText.Split(text[(open + 1)..^1], ',');
            var argument = text[..open].Trim().ToLowerInvariant() switch
            {
                "translate" or "translatex" or "translate3d" => arguments[0],
                "matrix" when arguments is ["1", "0", "0", "1", var e, _] => e + "px",
                _ => null,
            };

            return ResolvedLengths.Pixels(argument, WidthOf(element)) ?? 0;
        }

        /// <summary>
        /// An absolutely positioned box with a pixel height of its own covers that height, or with its top and
        /// bottom set its parent's height, as far as its parent's box goes, or less than its row when nothing is
        /// inside it: a layer of an editor — Monaco's lines — is as tall as the editor, so a press
        /// below the last line is still on it. It is out of flow, so its rows, and every other box, stay as
        /// they are: its parent does not grow with it, which would feed back into an editor sizing its
        /// layers from its container.
        /// </summary>
        private FlatBox Overlay(Element target, FlatBox box)
        {
            if (cascade?.LayoutOf(target) is not { } style
                || CssCascade.ValueOf(style, "position") != "absolute"
                || BoxParent(target) is not { } parent
                || !HasBox(parent))
            {
                return box;
            }

            // CSS 2 §10.6.4: with both its top and its bottom set and an auto height, it spans its containing
            // block down to its bottom offset — a canvas laid over its host with inset: 0, or a caption kept clear
            // of a badge below it with inset: 1rem 1rem 3.25rem. A percentage bottom is of the parent's height.
            var container = Place(parent);
            var height = CssCascade.ValueOf(style, "height");
            double pixels;
            var bottom = 0d;
            if (height is null or "" or "auto")
            {
                if (CssCascade.ValueOf(style, "top") is null or "" or "auto" || CssCascade.ValueOf(style, "bottom") is null or "" or "auto")
                {
                    return box;
                }

                pixels = double.PositiveInfinity;
                bottom = LengthOf(style, "bottom", container.Height) ?? 0;
            }
            // A percentage height is left to the rows: an input laid over its label with height: 100% would cover the
            // label's icon below it, and the hit test does not paint a positioned box above the content after it.
            else if (ResolvedLengths.Resolve("height", style.GetNormalizedProperty("height"), style, ViewportOf()) is not { } resolved
                || !resolved.EndsWith("px", StringComparison.Ordinal) || ResolvedLengths.NonNegativePixels(resolved, 0) is not { } length)
            {
                return box;
            }
            else
            {
                pixels = length;
            }

            // Shorter than its row only without boxes inside it, which have to stay inside it.
            if (pixels < box.Height)
            {
                return ChildAt(ListOf(target), 0) is not null ? box : box with { Height = pixels };
            }

            var room = (double.IsFinite(pixels) ? ReachOf(parent, container) : container.Bottom - bottom) - box.Y;
            return room > box.Height ? box with { Height = Math.Min(pixels, room) } : box;
        }

        internal FlatBox Measure(Element target)
        {
            if (!_sizes.TryGetValue(target, out var size))
            {
                size = HasBox(target) ? new FlatBox(0, 0, WidthOf(target), ReportedHeight(target)) : FlatBox.Empty;
                _sizes.Add(target, size);
            }

            return size;
        }

        internal bool TryGetSize(Element target, out FlatBox size) => _sizes.TryGetValue(target, out size);

        internal double Width(Element target) => HasBox(target) ? WidthOf(target) : 0;

        // A positioned box's own height can differ from its rows (Overlay), which needs its place.
        internal double Height(Element target)
            => !HasBox(target) ? 0 : IsOutOfFlow(target, cascade) ? Place(target).Height : ReportedHeight(target);

        internal bool HasBox(Element target) => KindOf(target) == BoxKind.Box;

        /// <summary>What <paramref name="target"/> adds to the box tree, which its ancestors decide too.</summary>
        private BoxKind KindOf(Element target)
        {
            if (Measurements.Boxes.TryGetValue(target, out var known))
            {
                return known;
            }

            var ancestors = _unresolvedAncestors;
            var start = ancestors.Count;
            try
            {
                return KindOf(target, ancestors, start);
            }
            finally
            {
                if (ancestors.Count > start) ancestors.RemoveRange(start, ancestors.Count - start);
            }
        }

        // The ancestors a KindOf in flight has yet to decide, for every one in flight: deciding one can re-enter.
        private readonly List<Element> _unresolvedAncestors = [];

        private BoxKind KindOf(Element target, List<Element> ancestors, int start)
        {
            var kind = BoxKind.None;
            for (Element? element = target; element is not null; element = (element.ParentNode as Element))
            {
                Step();
                if (Measurements.Boxes.TryGetValue(element, out kind))
                {
                    break;
                }

                ancestors.Add(element);
                if (ReferenceEquals(element, document?.DocumentElement))
                {
                    kind = BoxKind.Box;
                    break;
                }
            }

            while (ancestors.Count > start)
            {
                Step();
                var ancestor = ancestors[^1];
                ancestors.RemoveAt(ancestors.Count - 1);
                kind = kind == BoxKind.None ? kind : OwnKindOf(ancestor);
                Measurements.Boxes.Add(ancestor, kind);
            }

            return kind;
        }

        /// <summary>
        /// What <paramref name="element"/> adds to the box tree when everything around it is rendered.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The rendered set is HTML's, minus what a rendering would have needed and this has not: the metadata
        /// content a browser never draws (<c>&lt;head&gt;</c> and everything in it, plus a
        /// <c>&lt;script&gt;</c>, <c>&lt;style&gt;</c>, <c>&lt;template&gt;</c> or <c>&lt;noscript&gt;</c>
        /// wherever it sits), and whatever R7's <see cref="ElementVisibility"/> calls not rendered — the
        /// <c>hidden</c> content attribute, <c>display: none</c> and <c>visibility: hidden|collapse</c> from the
        /// cascade. <c>aria-hidden</c> deliberately does <b>not</b> remove a box: it removes a node from the
        /// accessibility tree and changes nothing about the rendering, which is why the question asked here is
        /// <c>RenderingReasonFor</c> and not <c>ReasonFor</c>.
        /// </para>
        /// <para>
        /// <b>One simplification, stated rather than hidden: an excluded element takes its subtree with it.</b>
        /// That is right for <c>display: none</c> and for the metadata elements, and wrong for
        /// <c>visibility: hidden</c>, which CSS inherits and a <c>visibility: visible</c> descendant escapes. A
        /// model whose boxes are rows cannot give a descendant a row inside a parent that has none, so the
        /// choice is between this and giving the descendant a box that does not nest; the nesting is what the
        /// hit test depends on.
        /// </para>
        /// </remarks>
        private BoxKind OwnKindOf(Element element)
        {
            if (IsNeverDrawn(element))
            {
                return BoxKind.None;
            }

            var reason = visibility.RenderingReasonFor(element, cascade);
            if (reason is not (AxIgnoredReason.None or AxIgnoredReason.NotVisible))
            {
                return BoxKind.None;
            }

            // Before its position is asked, which means nothing without a box.
            if (cascade?.LayoutOf(element) is { } style && CssCascade.ValueOf(style, "display") == "contents")
            {
                return BoxKind.Contents;
            }

            // A visibility: hidden box is still laid out, as CSS 2 §11.2 says, so hiding an editor's caret moves
            // nothing; it is only not hit (IsInvisible). One out of flow takes no space in a browser at all, so an
            // overlay that hides itself keeps no box. One hidden with its parent keeps its rows, as the parent does:
            // a caret positioned in a hidden layer appears and disappears with it without moving anything.
            return reason == AxIgnoredReason.None || !IsOutOfFlow(element, cascade)
                || BoxParent(element) is { } parent && visibility.RenderingReasonFor(parent, cascade) == AxIgnoredReason.NotVisible
                    ? BoxKind.Box
                    : BoxKind.None;
        }

        private double WidthOf(Element target)
        {
            if (_widths.TryGetValue(target, out var cachedWidth))
            {
                return cachedWidth;
            }

            var ancestors = _scratchAncestors;
            var start = ancestors.Count;
            try
            {
                for (var element = target; !_widths.ContainsKey(element); element = BoxParent(element)!)
                {
                    Step();
                    if (ReferenceEquals(element, document?.DocumentElement))
                    {
                        _widths.Add(element, viewportWidth);
                        break;
                    }

                    ancestors.Add(element);
                }

                while (ancestors.Count > start)
                {
                    var element = ancestors[^1];
                    ancestors.RemoveAt(ancestors.Count - 1);
                    Step();
                    if (_widths.ContainsKey(element))
                    {
                        continue;
                    }

                    var parent = BoxParent(element)!;
                    var width = ContentWidth(parent);
                    var arrangement = FlexRow.ArrangementOf(parent, cascade);
                    // A flex row's lines record every in-flow item's width at once; a child they did not record is out
                    // of flow, which they read already, so its own width is the one any other box takes.
                    if (arrangement is not (FlexRow.Arrangement.Row or FlexRow.Arrangement.Wrap) || !IsItemOf(parent, element))
                    {
                        // Only a flex row, a grid or an absolutely positioned box sizes a child from content outside it;
                        // WidthCouplings assumes so, and changes with any shrink-to-fit this gains (float, fit-content in flow).
                        // The boxes a TextMeasurer shrinks need no coupling: with one, no count is kept between queries.
                        _widths.Add(element, PositionedWidth(element)
                            ?? (arrangement == FlexRow.Arrangement.Grid ? GridItemWidth(element, parent, width) : null)
                            ?? BlockWidth(element, width) ?? width);
                    }
                }
            }
            finally
            {
                if (ancestors.Count > start) ancestors.RemoveRange(start, ancestors.Count - start);
            }

            return _widths[target];
        }

        /// <summary>
        /// The width of an absolutely positioned box (https://www.w3.org/TR/CSS2/visudet.html#abs-non-replaced-width): its
        /// own width; or, when that is <c>auto</c> and neither its left nor its right offset is, what they leave of its
        /// containing block; or else the shrink-to-fit width — its preferred width bounded by the containing block's. It is
        /// clamped by its max-width and min-width, and never less than its own padding and border. Percentages are of the
        /// containing block too, which is its positioned ancestor's padding box or the viewport, and not always its parent.
        /// <see langword="null"/> for a box in flow. Its margins are not applied, as no box's are.
        /// </summary>
        private double? PositionedWidth(Element element)
        {
            if (cascade?.LayoutOf(element) is not { } style
                || CssCascade.ValueOf(style, "position") is not ({ } position and ("absolute" or "fixed")))
            {
                return null;
            }

            var available = PositioningWidth(element, position);
            var (leftEdge, rightEdge) = Inset(style, available);
            var edges = leftEdge + rightEdge;
            var extra = CssCascade.ValueOf(style, "box-sizing") is "border-box" ? 0 : edges;
            double width;
            if (LengthOf(style, "width", available) is { } own)
            {
                width = own + extra;
            }
            else if (CssCascade.ValueOf(style, "width") is not ("fit-content" or "min-content" or "max-content")
                && OffsetOf(style, "left", available) is { } left && OffsetOf(style, "right", available) is { } right)
            {
                width = available - left - right;
            }
            else
            {
                width = pageText is null
                    ? Math.Min(available, PreferredContentWidth(element, 0) + edges)
                    : ShrinkToFit(element, available - edges) + edges;
            }

            if (LengthOf(style, "max-width", available) is { } maximum) width = Math.Min(width, maximum + extra);
            if (LengthOf(style, "min-width", available) is { } minimum) width = Math.Max(width, minimum + extra);
            return Math.Max(width, edges);
        }

        /// <summary>
        /// A length property in pixels, resolved as <c>getComputedStyle</c> resolves it — <c>15rem</c>, <c>2em</c>,
        /// <c>50vw</c> or a <c>calc()</c> of them become px — with a percentage, in math too, taken of <paramref name="basis"/>.
        /// <see langword="null"/> for <c>auto</c>, <c>none</c>, or a length that needs layout to resolve.
        /// </summary>
        private double? LengthOf(Styling.NativeCssComputedStyle style, string name, double basis)
            => ResolvedLengths.NonNegativePixels(ResolvedLengths.Resolve(name, style.GetNormalizedProperty(name), style, ViewportOf()), basis);

        /// <summary>
        /// The width of a grid item (https://drafts.csswg.org/css-grid-2/#layout-algorithm, for column tracks
        /// it can size without content): the tracks of the area placement gives it and the gaps between them — a
        /// dashboard widget is as wide as its cells, and a main column beside a sidebar as wide as its track.
        /// <see langword="null"/> for a child that is not a placed item: out of flow, or in a grid laid out as a block.
        /// </summary>
        private double? GridItemWidth(Element element, Element parent, double available)
            => GridOf(parent) is { } grid && grid.IndexOf(element) is >= 0 and var index
                ? grid.ColumnExtent(grid.Areas[index], available).Width
                : null;

        /// <summary>
        /// Where the items of grid container <paramref name="container"/> go (<see cref="GridPlacement"/>), once per
        /// query, or <see langword="null"/> for a grid laid out as a block: one whose column tracks need content to
        /// size (<c>auto</c>, an <c>auto-fill</c> repeat, line names), or whose <c>grid-auto-flow</c> is a column.
        /// Style-only: it needs no width and no rows, so a width query and a row count can both ask for it.
        /// </summary>
        private GridPlacement? GridOf(Element container)
        {
            _grids ??= new(ReferenceEqualityComparer.Instance);
            if (!_grids.TryGetValue(container, out var grid))
            {
                grid = CreateGrid(container);
                _grids.Add(container, grid);
            }

            return grid;
        }

        private GridPlacement? CreateGrid(Element container)
        {
            if (cascade?.LayoutOf(container) is not { } style
                || CssCascade.ValueOf(style, "grid-auto-flow") is { } flow && flow.Contains("column", StringComparison.Ordinal))
            {
                return null;
            }

            // Absolute lengths, as getComputedStyle reads them: a gap of 1rem is 16px. The width only sizes the tracks,
            // never whether there are any, so counting them needs none.
            var viewport = ViewportOf();
            var columns = ResolvedLengths.Resolve("grid-template-columns", style.GetNormalizedProperty("grid-template-columns"), style, viewport);
            var columnGap = ResolvedLengths.Resolve("column-gap", style.GetNormalizedProperty("column-gap"), style, viewport);
            if (ResolvedValueText.ColumnTracks(columns, 0, columnGap, out _) is not { Length: > 0 } tracks)
            {
                return null;
            }

            var items = new List<Element>();
            var outOfFlow = new List<Element>();
            foreach (var child in Children(container))
            {
                Step();
                (IsOutOfFlow(child, cascade) ? outOfFlow : items).Add(child);
            }

            var lines = new ItemLines[items.Count];
            for (var i = 0; i < lines.Length; i++)
            {
                Step();
                lines[i] = GridPlacement.LinesOf(cascade.LayoutOf(items[i]));
            }

            return GridPlacement.Place([.. items], lines, [.. outOfFlow], tracks.Length,
                GridPlacement.TrackCount(CssCascade.ValueOf(style, "grid-template-rows")), columns, columnGap,
                CssCascade.ValueOf(style, "direction") == "rtl", Step);
        }

        // Sizes the rows of a placed grid from its items' rows, when this query has not. Out-of-flow children count their
        // intrinsic rows in both counts.
        private GridPlacement SizedRows(GridPlacement grid, Element container)
        {
            if (!grid.HasRows)
            {
                grid.SizeRows(child => grid.IndexOf(child) < 0 ? IntrinsicRows(child) : CountRows(child),
                    HasDefiniteChild(container) ? IntrinsicRows : null, Step);
            }

            return grid;
        }

        /// <summary>
        /// Where a child of grid container <paramref name="parent"/> starts: an item at its area's first column and
        /// first row, lower in the area when it aligns to the centre or the end rather than stretching; an
        /// out-of-flow child at the content box's left edge, below the grid's rows, keeping rows of its own as it
        /// would in a block until its insets move it.
        /// </summary>
        private FlatBox PlaceInGrid(Element element, Element parent, FlatBox parentBox, GridPlacement grid)
        {
            SizedRows(grid, parent);
            var contentX = parentBox.X + InsetOf(parent).Left;
            var index = grid.IndexOf(element);
            var room = RoomIn(parent);
            if (index < 0)
            {
                var below = PlaceOutOfFlow(element, PlacedStartOf(parent, room) + (grid.OutOfFlowStart(element) * RowHeight), room);
                return new FlatBox(PlacedX(element, contentX), PlacedY(element, parentBox, parentBox.Y + below), 0, 0);
            }

            var area = grid.Areas[index];
            var last = area.Row + area.RowSpan - 1;
            var (tops, sizes) = BandsOf(parent, grid.Used.Heights, grid.Intrinsic.Heights, reverse: false);
            var areaHeight = tops[last] + sizes[last] - tops[area.Row];
            if (double.IsFinite(room)) Fit(element, areaHeight);
            var (offset, _) = grid.ColumnExtent(area, ContentWidth(parent));
            var cross = 0d;
            var alignment = FlexRow.Alignment(element, parent, cascade);
            if (alignment is "center" or "end" or "flex-end" or "self-end")
            {
                var space = areaHeight - ExtentOf(element);
                cross = alignment == "center" ? space / 2 : space;
            }

            return new FlatBox(PlacedX(element, contentX + offset), PlacedY(element, parentBox, parentBox.Y + tops[area.Row] + cross), 0, 0);
        }

        /// <summary>
        /// The height of a grid item that stretches (https://drafts.csswg.org/css-align-3/#valdef-align-self-normal,
        /// <c>normal</c> behaving as <c>stretch</c>): its area's rows, so a sidebar spanning both rows of a shell is
        /// as tall as the two together and the main column beside it as tall as the first. <see langword="null"/> for
        /// one that aligns elsewhere and keeps its own rows, for one with a height of its own, for one with a preferred
        /// aspect ratio whose alignment is <c>normal</c>, which then behaves as <c>start</c> and keeps its ratio, and for a
        /// child that is not a placed item.
        /// </summary>
        private double? StretchedInGrid(Element element, Element parent)
        {
            if (GridOf(parent) is not { } grid || grid.IndexOf(element) is not (>= 0 and var index) || HasOwnHeight(element))
            {
                return null;
            }

            var alignment = FlexRow.AuthoredAlignment(element, parent, cascade);
            if (alignment is null or "" or "normal" ? RatioHeight(element) is not null : alignment != "stretch")
            {
                return null;
            }

            return SizedRows(grid, parent).AreaRows(grid.Areas[index]) * RowHeight;
        }

        /// <summary>
        /// The width of a block-level or inline-block box in normal flow
        /// (https://www.w3.org/TR/CSS2/visudet.html#blockwidth): its own width, else its containing block's, clamped
        /// by its min-width and max-width — a limited-width form row is a quarter of the form. Its horizontal margins
        /// are not applied: it stays at its parent's left edge. <see langword="null"/> for a box that fills its
        /// parent, and for an inline box, which width does not apply to. With a <see cref="TextMeasurer"/> an inline box
        /// and an auto width inline-block can shrink to their text instead (<see cref="ShrunkWidth"/>).
        /// </summary>
        private double? BlockWidth(Element element, double available)
        {
            // Without a measurer there is no shrink-to-fit: an inline-block's width is its own or its parent's, never its
            // content's. WidthCouplings relies on that, so making one shrink to fit makes it a coupling too.
            if (cascade?.LayoutOf(element) is not { } style)
            {
                return null;
            }

            if (CssCascade.ValueOf(style, "display") is not ("block" or "flow-root" or "list-item" or "flex" or "grid"
                or "inline-block" or "inline-flex" or "inline-grid"))
            {
                return pageText is null ? null : ShrunkWidth(element, style, available);
            }

            var authored = LengthOf(style, "width", available);
            var maximum = LengthOf(style, "max-width", available);
            var minimum = LengthOf(style, "min-width", available);
            var shrunk = pageText is null || authored is not null ? null : ShrunkWidth(element, style, available);
            if (authored is null && maximum is null && minimum is null)
            {
                return shrunk;
            }

            // CSS Box Sizing 3: under the initial content-box, width, min-width and max-width size the content, and the
            // box is that plus its own horizontal padding and border; under border-box they size the box itself,
            // which its padding and border still have to fit in.
            var (left, right) = Inset(style, available);
            var edges = left + right;
            var extra = CssCascade.ValueOf(style, "box-sizing") is "border-box" ? 0 : edges;
            var width = authored is { } own ? own + extra : shrunk ?? available;
            if (maximum is { } max) width = Math.Min(width, max + extra);
            if (minimum is { } min) width = Math.Max(width, min + extra);
            return Math.Max(width, edges);
        }

        /// <summary>
        /// The width <paramref name="element"/>'s children are laid out in (CSS 2 §10.1): its content box, its width
        /// less its left and right padding and border.
        /// </summary>
        private double ContentWidth(Element element)
        {
            var (left, right) = InsetOf(element);
            return Math.Max(0, WidthOf(element) - left - right);
        }

        /// <summary>
        /// How far <paramref name="element"/>'s content box is inset from its border box on the left and the right:
        /// its padding and its border, a border counting only when its style draws one (CSS Backgrounds 3: a
        /// <c>none</c> or <c>hidden</c> style computes the width to 0). A card's 1px border and 16px padding put its
        /// copy 17px in from its edge. A percentage in the padding is of the containing block's width
        /// (<see cref="ContainingWidth(Element, Styling.NativeCssComputedStyle)"/>), not of the box's own. Vertical padding is not modelled: rows stay rows.
        /// </summary>
        internal (double Left, double Right) InsetOf(Element element)
        {
            if (!_insets.TryGetValue(element, out var inset))
            {
                inset = cascade?.LayoutOf(element) is { } style ? Inset(style, ContainingWidth(element, style)) : (0, 0);
                _insets.Add(element, inset);
            }

            return inset;
        }

        /// <summary>
        /// Whether <paramref name="element"/>'s box is inline. A replaced element, a form control and a gauge are boxes of
        /// their own although their display computes to inline
        /// (https://html.spec.whatwg.org/multipage/rendering.html#widgets), and a flex or grid item, a float, an absolutely
        /// positioned box and the root are blocks (https://drafts.csswg.org/css-display-3/#transformations).
        /// </summary>
        internal bool IsInline(Element element)
            => cascade?.LayoutOf(element) is { } style && CssCascade.ValueOf(style, "display") == "inline"
                && !IsReplacedOrControl(element)
                && (element is not { NamespaceUri: Jint.HtmlParser.Namespaces.Svg, LocalName: "svg" } || element.ParentNode is Element { NamespaceUri: Jint.HtmlParser.Namespaces.Svg })
                && !IsOutOfFlow(element, cascade)
                && CssCascade.ValueOf(style, "float") is null or "" or "none"
                // Only the root has a box and no box around it.
                && BoxParent(element) is { } parent && FlexRow.ArrangementOf(parent, cascade) == FlexRow.Arrangement.Flow;

        /// <summary>
        /// Whether <paramref name="element"/> is a replaced element, a form control or a gauge, whose box is one of its own
        /// whatever its display computes to (https://html.spec.whatwg.org/multipage/rendering.html#widgets).
        /// </summary>
        internal static bool IsReplacedOrControl(Element element) => element is
        {
            NamespaceUri: Jint.HtmlParser.Namespaces.Html,
            LocalName: "img" or "iframe" or "video" or "audio" or "canvas" or "embed" or "object"
                or "input" or "select" or "textarea" or "button" or "meter" or "progress"
        };

        /// <summary>
        /// The width a percentage margin or padding of <paramref name="element"/> is of, or <see langword="null"/> without a
        /// box that has sides: one not rendered, inline, or replaced by its contents.
        /// </summary>
        internal double? ContainingWidth(Element element)
            => HasBox(element) && !IsInline(element) && cascade?.LayoutOf(element) is { } style
                ? ContainingWidth(element, style)
                : null;

        /// <summary>
        /// The width of <paramref name="element"/>'s containing block (CSS 2 §10.1), which its percentage padding is taken
        /// of (§8.4): its parent's content width; for a grid item the width of its area
        /// (https://drafts.csswg.org/css-grid-2/#grid-items); for an absolutely positioned box the padding box of its
        /// positioned ancestor, or the viewport, which also contains the root.
        /// </summary>
        private double ContainingWidth(Element element, Styling.NativeCssComputedStyle style)
        {
            // Goes from the root down and leaves the inset of every ancestor known, so that ContentWidth below, which
            // reads the parent's, does not recurse up the tree.
            WidthOf(element);
            if (CssCascade.ValueOf(style, "position") is { } position and ("absolute" or "fixed"))
            {
                return PositioningWidth(element, position);
            }

            if (ReferenceEquals(element, document?.DocumentElement) || BoxParent(element) is not { } parent)
            {
                return viewportWidth;
            }

            var width = ContentWidth(parent);
            return FlexRow.ArrangementOf(parent, cascade) == FlexRow.Arrangement.Grid ? GridItemWidth(element, parent, width) ?? width : width;
        }

        private (double Left, double Right) Inset(Styling.NativeCssComputedStyle style, double basis)
        {
            var (left, right) = Borders(style);
            return ((LengthOf(style, "padding-left", basis) ?? 0) + left, (LengthOf(style, "padding-right", basis) ?? 0) + right);
        }

        private (double Left, double Right) Borders(Styling.NativeCssComputedStyle style)
            => (BorderWidth(style, "border-left-style", "border-left-width", ViewportOf()),
                BorderWidth(style, "border-right-style", "border-right-width", ViewportOf()));

        /// <summary>How wide <paramref name="element"/>'s left border is, which is how far in its padding box starts.</summary>
        internal double BorderLeft(Element element) => cascade?.LayoutOf(element) is { } style ? Borders(style).Left : 0;

        /// <summary>
        /// The width of <paramref name="element"/>'s padding box, which holds the absolutely positioned boxes it contains
        /// (CSS 2 §10.1) and which <c>clientWidth</c> reports.
        /// </summary>
        internal double PaddingWidth(Element element)
        {
            var (left, right) = cascade?.LayoutOf(element) is { } style ? Borders(style) : (0, 0);
            return Math.Max(0, WidthOf(element) - left - right);
        }

        /// <summary>How far to the right a transform moved <paramref name="element"/>, which only a positioned box is.</summary>
        internal double TranslationX(Element element)
            => IsOutOfFlow(element, cascade) && cascade?.LayoutOf(element) is { } style ? TranslationX(style, element) : 0;

        /// <summary>
        /// The preferred (max-content) width of a box's content: a horizontal flex row's items side by side, else its widest
        /// in-flow child or, with a <see cref="TextMeasurer"/>, its text; without one, one row for text.
        /// </summary>
        /// <param name="element">The box.</param>
        /// <param name="depth">How many levels up the width is asked for.</param>
        /// <param name="minimum">Its min-content width instead (https://drafts.csswg.org/css-sizing-3/#min-content), which only a measurer asks for.</param>
        private double PreferredContentWidth(Element element, int depth, bool minimum = false)
        {
            if (depth >= IntrinsicDepth)
            {
                return RowHeight;
            }

            if (FlexRow.IsHorizontal(element, cascade))
            {
                return (minimum ? MinContent(element, depth) : ContentBasis(element, depth)) - IntrinsicInset(element);
            }

            var widest = 0d;
            var wrapAt = minimum ? 0 : double.PositiveInfinity;
            var measured = pageText is not null && TryTextWidth(element, wrapAt, out widest);
            foreach (var child in Children(element))
            {
                Step();

                // An absolutely positioned child is out of flow, and does not widen its parent.
                if (!IsOutOfFlow(child, cascade))
                {
                    widest = Math.Max(widest, measured && TryInlineWidth(child, wrapAt, out var inline) ? inline : PreferredWidth(child, depth + 1, minimum));
                }
            }

            return measured || widest > 0 ? widest : RowHeight;
        }

        /// <summary>
        /// What an in-flow box adds to its parent's preferred width: its own authored width, else its content's, with its
        /// padding and border, clamped by its min-width and max-width. A percentage here is of the width being worked out,
        /// and does not count (https://drafts.csswg.org/css-sizing-3/#cyclic-percentage-contribution).
        /// </summary>
        private double PreferredWidth(Element element, int depth, bool minimum)
        {
            if (cascade?.LayoutOf(element) is not { } style)
            {
                return PreferredContentWidth(element, depth, minimum);
            }

            var edges = IntrinsicInset(element);
            var extra = CssCascade.ValueOf(style, "box-sizing") is "border-box" ? 0 : edges;
            var width = LengthOf(style, "width", FlexRow.Indefinite) is { } authored ? authored + extra : PreferredContentWidth(element, depth, minimum) + edges;
            if (LengthOf(style, "max-width", FlexRow.Indefinite) is { } most) width = Math.Min(width, most + extra);
            if (LengthOf(style, "min-width", 0) is { } least) width = Math.Max(width, least + extra);
            return Math.Max(width, edges);
        }

        /// <summary>
        /// The content size a flex item with an automatic basis starts from (css-flexbox §9.2 step 3.E, max-content,
        /// https://drafts.csswg.org/css-flexbox/#intrinsic-main-sizes): a row container is as
        /// wide as its in-flow items' hypothetical widths side by side — each one's base size clamped by its min and
        /// max widths, the width <c>getBoundingClientRect</c> gives it in the row — the gaps between them, and its own
        /// padding and border, so a toolbar group holds its buttons and the spacer after it starts where it ends. A
        /// wrapping row counts its items on one line, as its max-content width does. Anything else is one row, or with a
        /// <see cref="TextMeasurer"/> its preferred content width and its padding and border (<see cref="MeasuredContent"/>).
        /// </summary>
        /// <remarks>
        /// Nested rows are counted <see cref="IntrinsicDepth"/> levels down. While a row is sized from its items its
        /// width is indefinite (<see cref="FlexRow.Indefinite"/>): an item's percentage flex-basis is its content and its
        /// percentage lengths do not resolve, so the answer depends on no container's width. It is cached per query by
        /// element and depth, since a row cut off by the limit is sized differently when it is asked about closer to the
        /// top. The guard allocates nothing: the delegates the nested items need are made on a cache miss only.
        /// </remarks>
        private double ContentBasis(Element element, int depth)
        {
            if (depth >= IntrinsicDepth || !FlexRow.IsHorizontal(element, cascade))
            {
                return pageText is null ? RowHeight : MeasuredContent(element, depth, minimum: false);
            }

            return _maxContent is not null && _maxContent.TryGetValue((element, depth), out var known)
                ? known
                : ContentBasisCore(element, depth);
        }

        private double ContentBasisCore(Element element, int depth)
        {
            var sum = 0d;
            var items = 0;
            Func<Element, double> nestedBasis = nested => ContentBasis(nested, depth + 1);
            Func<Element, double> nestedMinimum = nested => MinContent(nested, depth + 1);
            foreach (var child in Children(element))
            {
                Step();
                if (!IsOutOfFlow(child, cascade))
                {
                    sum += FlexRow.ItemOf(child, FlexRow.Indefinite, cascade, nestedBasis, nestedMinimum, pageText is not null).Hypothetical;
                    items++;
                }
            }

            // https://drafts.csswg.org/css-flexbox/#flex-items: each run of text directly inside is an item of its own.
            var measured = false;
            if (pageText is not null && InlineTextOf(element) is { IsEmpty: false } text)
            {
                measured = true;
                foreach (var paragraph in text.Paragraphs)
                {
                    sum += pageText.SizeOf(paragraph, double.PositiveInfinity).Width;
                    items++;
                }
            }

            var size = Math.Max(measured ? 0 : RowHeight, sum + IntrinsicGaps(element, items)) + IntrinsicInset(element);
            (_maxContent ??= new())[(element, depth)] = size;
            return size;
        }

        /// <summary>
        /// The min-content width of a row container's content, which its automatic minimum as a flex item keeps
        /// (https://drafts.csswg.org/css-flexbox/#min-size-auto): its in-flow items' min-content contributions side by
        /// side with the gaps between them, or, when it wraps, the largest of them; and its own padding and border.
        /// A toolbar group is never shrunk below its buttons. Anything else is one row, or with a
        /// <see cref="TextMeasurer"/> its min-content width (<see cref="MeasuredContent"/>).
        /// </summary>
        /// <remarks>
        /// Every item without a min-width reaches this through its automatic minimum, a leaf included, so the guard
        /// allocates nothing; the delegates the nested items need are made on a cache miss only. Cached by element and
        /// depth, as <see cref="ContentBasis"/> is.
        /// </remarks>
        private double MinContent(Element element, int depth)
        {
            var arrangement = depth >= IntrinsicDepth ? FlexRow.Arrangement.Flow : FlexRow.ArrangementOf(element, cascade);
            if (arrangement is not (FlexRow.Arrangement.Row or FlexRow.Arrangement.Wrap))
            {
                return pageText is null ? RowHeight : MeasuredContent(element, depth, minimum: true);
            }

            return _minContent is not null && _minContent.TryGetValue((element, depth), out var known)
                ? known
                : MinContentCore(element, arrangement, depth);
        }

        private double MinContentCore(Element element, FlexRow.Arrangement arrangement, int depth)
        {
            var total = 0d;
            var items = 0;
            Func<Element, double> nestedBasis = nested => ContentBasis(nested, depth + 1);
            Func<Element, double> nestedMinimum = nested => MinContent(nested, depth + 1);
            foreach (var child in Children(element))
            {
                Step();
                if (!IsOutOfFlow(child, cascade))
                {
                    var item = FlexRow.ItemOf(child, FlexRow.Indefinite, cascade, nestedBasis, nestedMinimum, pageText is not null);
                    var contribution = FlexRow.MinContribution(child, item, FlexRow.Indefinite, cascade, nestedMinimum);
                    total = arrangement == FlexRow.Arrangement.Wrap ? Math.Max(total, contribution) : total + contribution;
                    items++;
                }
            }

            var measured = false;
            if (pageText is not null && InlineTextOf(element) is { IsEmpty: false } text)
            {
                measured = true;
                foreach (var paragraph in text.Paragraphs)
                {
                    var contribution = pageText.SizeOf(paragraph, 0).Width;
                    total = arrangement == FlexRow.Arrangement.Wrap ? Math.Max(total, contribution) : total + contribution;
                    items++;
                }
            }

            var gaps = arrangement == FlexRow.Arrangement.Wrap ? 0 : IntrinsicGaps(element, items);
            var size = Math.Max(measured ? 0 : RowHeight, total + gaps) + IntrinsicInset(element);
            (_minContent ??= new())[(element, depth)] = size;
            return size;
        }

        // How many levels of nested rows an intrinsic width counts: deeper ones are one row, and the recursion stays bounded.
        private const int IntrinsicDepth = 8;

        // The gaps between a row's items in its intrinsic widths. A percentage gap is cyclic there and contributes
        // nothing (CSS Box Alignment §8.3), and so does percentage padding (CSS Sizing 3 §5.2.1).
        private double IntrinsicGaps(Element element, int items)
            => items > 1 && cascade?.LayoutOf(element) is { } style ? (LengthOf(style, "column-gap", 0) ?? 0) * (items - 1) : 0;

        private double IntrinsicInset(Element element)
        {
            if (cascade?.LayoutOf(element) is not { } style)
            {
                return 0;
            }

            var (left, right) = Inset(style, 0);
            return left + right;
        }

        // The content sizes of an item of a row available wide, for its automatic basis and minimum. The percentages in
        // its padding are cyclic only while the row is sized from its items: here the row has its width, and they count.
        private (Func<Element, double> Basis, Func<Element, double> Minimum) AutomaticSizes(double available)
            => (item => ContentBasis(item, 0) + PercentagePadding(item, available), item => MinContent(item, 0) + PercentagePadding(item, available));

        private double PercentagePadding(Element item, double available)
        {
            return cascade?.LayoutOf(item) is { } style ? Percentage(style, "padding-left") + Percentage(style, "padding-right") : 0;

            double Percentage(Styling.NativeCssComputedStyle style, string name)
                => CssCascade.ValueOf(style, name)?.Contains('%') == true ? (LengthOf(style, name, available) ?? 0) - (LengthOf(style, name, 0) ?? 0) : 0;
        }

        /// <summary>
        /// A flex row's <c>column-gap</c> in pixels, a percentage of its inner width
        /// (https://drafts.csswg.org/css-align-3/#column-row-gap); <c>normal</c> is zero in a flex container.
        /// </summary>
        private double ColumnGap(Element container, double available)
            => cascade?.LayoutOf(container) is { } style ? LengthOf(style, "column-gap", available) ?? 0 : 0;

        /// <summary>
        /// The lines of row container <paramref name="container"/> (<see cref="FlexRow.Lines"/>), once per query, from
        /// its inner width: every in-flow item's width and offset. An absolutely positioned child is not an item
        /// (https://drafts.csswg.org/css-flexbox/#abspos-items), so it takes no share of a line and no gap.
        /// </summary>
        // Whether child is an in-flow item of flex row container, as its lines found when they read every child's position:
        // asking them again costs a lookup rather than another style read per item.
        private bool IsItemOf(Element container, Element child)
        {
            var lines = LinesOf(container);
            return _flexItems is not null && _flexItems.TryGetValue(child, out var item) && ReferenceEquals(item.Lines, lines);
        }

        // Every item of a row asks this for its width, its place and its stretched height, so a hit allocates nothing.
        private FlexRow.Lines LinesOf(Element container)
            => _flexLines is not null && _flexLines.TryGetValue(container, out var lines) ? lines : CreateLines(container);

        private FlexRow.Lines CreateLines(Element container)
        {
            diagnostics?.FlexLinesBuilt();
            var available = ContentWidth(container);
            var items = new List<Element>();
            foreach (var child in Children(container))
            {
                Step();
                if (!IsOutOfFlow(child, cascade))
                {
                    items.Add(child);
                }
            }

            var sizes = new FlexRow.Item[items.Count];
            var (basis, minimum) = AutomaticSizes(available);
            for (var i = 0; i < sizes.Length; i++)
            {
                Step();
                sizes[i] = FlexRow.ItemOf(items[i], available, cascade, basis, minimum, pageText is not null);
            }

            var gap = items.Count > 1 ? ColumnGap(container, available) : 0;
            var lines = new FlexRow.Lines([.. items], sizes, available, gap, FlexRow.ArrangementOf(container, cascade) == FlexRow.Arrangement.Wrap,
                FlexRow.IsReversed(container, cascade), Step, token);
            (_flexLines ??= new(ReferenceEqualityComparer.Instance))[container] = lines;
            _flexItems ??= new(ReferenceEqualityComparer.Instance);
            for (var i = 0; i < items.Count; i++)
            {
                Step();
                _flexItems[items[i]] = (lines, i);
                _widths.TryAdd(items[i], lines.Widths[i]);
            }

            return lines;
        }

        /// <summary>
        /// Where a child of flex row <paramref name="parent"/> starts (https://drafts.csswg.org/css-flexbox/#algo-main-align,
        /// https://drafts.csswg.org/css-flexbox/#algo-cross-align): an item at its offset in its line, at its line's top
        /// below the row's own row, lower in the line when it aligns to the centre or the end — the cross-start edge is
        /// a line's bottom under <c>wrap-reverse</c>. An absolutely positioned child is placed as the row's sole item
        /// would be, at its content box's main-start edge, until its insets move it.
        /// </summary>
        private FlatBox PlaceInRow(Element element, Element parent, FlatBox parentBox)
        {
            var contentX = parentBox.X + InsetOf(parent).Left;
            var room = RoomIn(parent);
            var top = PlacedStartOf(parent, room);
            if (!IsItemOf(parent, element))
            {
                var x = FlexRow.IsReversed(parent, cascade) ? ContentWidth(parent) - WidthOf(element) : 0;
                return new FlatBox(PlacedX(element, contentX + x), PlacedY(element, parentBox, parentBox.Y + PlaceOutOfFlow(element, top, room)), 0, 0);
            }

            var lines = LinesOf(parent);
            var index = _flexItems![element].Index;
            var alignment = FlexRow.Alignment(element, parent, cascade);
            if (alignment is "flex-start" or "flex-end" && FlexRow.IsWrapReversed(parent, cascade))
            {
                alignment = alignment == "flex-start" ? "flex-end" : "flex-start";
            }

            // The one line of a row is as tall as what the row has below its start.
            double? lineHeight = double.IsFinite(room) ? room - top : null;
            if (lines.Count > 1)
            {
                var (used, intrinsic) = LineRows(lines);
                var (tops, sizes) = BandsOf(parent, used, intrinsic, FlexRow.IsWrapReversed(parent, cascade));
                (top, lineHeight) = (tops[lines.LineOf(index)], sizes[lines.LineOf(index)]);
            }

            if (double.IsFinite(room)) Fit(element, lineHeight!.Value);
            var cross = 0d;
            if (alignment is "center" or "flex-end" or "end")
            {
                var space = (lineHeight ?? OccupiedHeight(parent) - RowHeight) - ExtentOf(element);
                cross = alignment == "center" ? space / 2 : space;
            }

            return new FlatBox(PlacedX(element, contentX + lines.Offsets[index]), PlacedY(element, parentBox, parentBox.Y + top + cross), 0, 0);
        }

        // The rows each line of a wrapping row takes, used and intrinsic: its tallest item's
        // (https://drafts.csswg.org/css-flexbox/#algo-cross-line).
        private (int[] Used, int[] Intrinsic) LineRows(FlexRow.Lines lines)
        {
            if (lines.Rows is { } known)
            {
                return known;
            }

            var (used, intrinsic) = (new int[lines.Count], new int[lines.Count]);
            for (var line = 0; line < used.Length; line++)
            {
                for (var i = lines.Start(line); i < lines.End(line); i++)
                {
                    Step();
                    used[line] = Math.Max(used[line], CountRows(lines.Items[i]));
                    intrinsic[line] = Math.Max(intrinsic[line], IntrinsicRows(lines.Items[i]));
                }
            }

            lines.Rows = (used, intrinsic);
            return (used, intrinsic);
        }

        /// <summary>
        /// The rows a wrapping row's content takes: its lines', one under the other, and no fewer than any child's,
        /// an absolutely positioned one included. Where its lines break depends on its width, which a change outside its
        /// subtree can move, so <paramref name="widthDependent"/> says when the count took more than one item. Heights
        /// inside it do not count (<see cref="IntrinsicRows"/>).
        /// </summary>
        private int WrappedRows(Element element, out bool widthDependent)
        {
            widthDependent = false;
            var rows = 0;
            var items = 0;
            foreach (var child in Children(element))
            {
                Step();
                rows = Math.Max(rows, IntrinsicRows(child));
                if (!IsOutOfFlow(child, cascade)) items++;
            }

            // One item is one line, however wide the row is.
            if (items < 2)
            {
                return rows;
            }

            widthDependent = true;
            var lines = LinesOf(element);
            if (lines.Count > 1)
            {
                var total = 0;
                foreach (var line in LineRows(lines).Intrinsic)
                {
                    total += line;
                }

                rows = Math.Max(rows, total);
            }

            return rows;
        }

        /// <summary>
        /// The width a count follows from — a wrapping row's through its lines, a box's with an aspect ratio through its
        /// height — for a retained count to be checked against (<see cref="SizeMeasurements.TryTakeWidthChecked"/>). A box
        /// in a block or a column is as wide as its own style makes it in its parent's content box, and its style has not
        /// changed while its count is kept, so that width is its parent's, which every box in the same parent shares and
        /// which needs none of their styles. A box whose width also depends on its siblings — a flex or grid item — or
        /// follows from a containing block that need not be its parent — an absolutely positioned one, which
        /// <paramref name="couplings"/> then starts with — answers its own two: the one a ratio divides, and the content
        /// width lines are broken in, which a percentage padding moves alone when the box has a width of its own.
        /// </summary>
        private SizeMeasurements.WidthBasis WidthBasis(Element element, SizeMeasurements.WidthCoupling[] couplings)
        {
            if (BoxParent(element) is { } parent && !ReferenceEquals(element, document?.DocumentElement)
                && !(couplings.Length > 0 && ReferenceEquals(couplings[0].Point, element))
                && FlexRow.ArrangementOf(parent, cascade) is FlexRow.Arrangement.Flow or FlexRow.Arrangement.Column)
            {
                var available = ContentWidth(parent);
                return new(available, available);
            }

            return new(WidthOf(element), ContentWidth(element));
        }

        /// <summary>
        /// Where above <paramref name="element"/> a change outside its own subtree can move its width
        /// (<see cref="SizeMeasurements.NoteWidthDependent"/>). A width follows from the element's own style and its
        /// parent's width — an absolutely positioned box's, from its containing block's, an ancestor as well — all the way
        /// up, and a change to any of those styles invalidates the element's subtree. Content outside it counts in three
        /// places only: the items of a flex row share its width by their hypothetical widths, which follow from each
        /// item's own style and, for an item that is itself a row, from its items
        /// (<see cref="ContentBasis"/>, <see cref="MinContent"/>); a grid places its children by their own styles; and an
        /// absolutely positioned box can shrink to fit everything inside it. An item's own style includes, for its
        /// automatic minimum, whether it has any child element or text that is not blank (<c>FlexRow.HasContent</c>): a
        /// change to its children is reported on the item itself, so it reaches the coupling as a change to the item. A
        /// Bootstrap <c>.row</c> in a block container has no coupling, and one in a flex app shell is coupled to the
        /// shell's items, so a class toggled inside its sidebar moves nothing while one on the sidebar itself does. The
        /// styles read here are the ones its width already read.
        /// </summary>
        private SizeMeasurements.WidthCoupling[] WidthCouplings(Element element)
        {
            List<SizeMeasurements.WidthCoupling>? couplings = null;
            for (var current = element; BoxParent(current) is { } parent; current = parent)
            {
                Step();
                if (IsOutOfFlow(current, cascade))
                {
                    (couplings ??= []).Add(new(current, SizeMeasurements.CouplingKind.Content));
                }

                switch (FlexRow.ArrangementOf(parent, cascade))
                {
                    case FlexRow.Arrangement.Row or FlexRow.Arrangement.Wrap:
                        (couplings ??= []).Add(new(parent, SizeMeasurements.CouplingKind.Items));
                        break;
                    case FlexRow.Arrangement.Grid:
                        (couplings ??= []).Add(new(parent, SizeMeasurements.CouplingKind.Placement));
                        break;
                }
            }

            return couplings is null ? [] : [.. couplings];
        }

        // Notes a count this query took from element's width, with what it followed from and what can move it.
        private void NoteWidthDependent(Element element)
        {
            var couplings = WidthCouplings(element);
            NoteWidthDependent(element, WidthBasis(element, couplings), couplings);
        }

        // Notes a count as following from basis and couplings, and describes each container once per query.
        private void NoteWidthDependent(Element element, SizeMeasurements.WidthBasis basis, SizeMeasurements.WidthCoupling[] couplings)
        {
            Measurements.NoteWidthDependent(element, basis, couplings);
            foreach (var coupling in couplings)
            {
                Describe(coupling);
            }
        }

        // The containers this query has described, by kind: every row coupled through one shares its description.
        private HashSet<SizeMeasurements.WidthCoupling>? _described;

        /// <summary>
        /// Records how container <paramref name="coupling"/> couples its rows, from this query's styles: for a flex row,
        /// which items are rows themselves and what its lines were laid out from — inner width, items, sizes, and per item
        /// what its layout state was made of and whether it had content — which a later change to one item is checked
        /// against. A row's width went through its container's lines, so this query has them.
        /// </summary>
        private void Describe(SizeMeasurements.WidthCoupling coupling)
        {
            if (!(_described ??= []).Add(coupling))
            {
                return;
            }

            var kept = Measurements.CouplingAt(coupling.Point);
            switch (coupling.Kind)
            {
                case SizeMeasurements.CouplingKind.Content:
                    kept.Absolute = true;
                    return;
                case SizeMeasurements.CouplingKind.Placement:
                    kept.Grid = true;
                    return;
            }

            kept.FlexRow = true;
            kept.RowItems = RowItemsOf(coupling.Point);
            if (_flexLines is null || !_flexLines.TryGetValue(coupling.Point, out var lines))
            {
                return;
            }

            var sources = new Styling.NativeCssQuery.LayoutSource[]?[lines.Items.Length];
            var customs = new Styling.NativeCssQuery.LayoutSource[]?[lines.Items.Length];
            var contents = new bool[lines.Items.Length];
            for (var i = 0; i < sources.Length; i++)
            {
                Step();
                var item = lines.Items[i];
                contents[i] = FlexRow.HasContent(item);
                if (cascade is not null && (kept.RowItems is null || Array.IndexOf(kept.RowItems, item) < 0))
                {
                    sources[i] = cascade.LayoutSourcesOf(item);

                    // A var() takes its text from the item's custom properties, which rules outside its layout state can
                    // declare; inherited ones come from the container or above, which a change invalidates as a subtree.
                    if (cascade.SubstitutesVariables(sources[i]!))
                    {
                        customs[i] = cascade.CustomSourcesOf(item);
                    }
                }
            }

            (kept.Available, kept.Items, kept.Sizes, kept.Sources, kept.Contents, kept.CustomSources)
                = (lines.Available, lines.Items, lines.Sizes, sources, contents, customs);
        }

        /// <summary>
        /// Checks, before this query reads anything, the flex row items that changes since the last query reached
        /// (<see cref="SizeMeasurements.PendingCouplings"/>) against what the container's lines were laid out from. Only
        /// the items' own sizes can have moved — any other change reaching the rows coupled through the container dropped
        /// them already — so equal sizes leave every line, and every count coupled through the container, as it was. An
        /// item whose layout state is made of the same rules and inline style and whose content is as it was cannot have
        /// moved, which needs only the layout state its own layout reads build anyway; anything else has its size computed
        /// again. A moved size drops those counts, for them to come back or be recounted by their own widths.
        /// </summary>
        internal void VerifyPendingCouplings()
        {
            if (Measurements.PendingCouplings is not { Count: > 0 } pending)
            {
                return;
            }

            foreach (var (point, coupling, index) in pending)
            {
                Step();
                if (!ItemUnchanged(point, coupling, index))
                {
                    Measurements.DropCoupledTo(point, checkpoint ?? NoCheckpoint, token);
                }
            }

            pending.Clear();
        }

        private static void NoCheckpoint() { }

        // The container itself needs no check: a change to its style or an ancestor's invalidates its subtree, which
        // discards what is queued for it, and one reaching its width from above reaches the coupled rows through their
        // own couplings, which drop or check them on their own. So its inner width is the one its lines were laid out at.
        private bool ItemUnchanged(Element point, SizeMeasurements.Coupling coupling, int index)
        {
            var item = coupling.Items![index];
            if (!ReferenceEquals(BoxParent(item), point))
            {
                return false;
            }

            if (coupling.Sources?[index] is { } sources && FlexRow.HasContent(item) == coupling.Contents![index]
                && cascade?.LayoutSourcesAre(item, sources) == true
                && (coupling.CustomSources![index] is not { } customs || cascade.CustomSourcesAre(item, customs)))
            {
                return true;
            }

            var available = coupling.Available;
            var (basis, minimum) = AutomaticSizes(available);
            return HasBox(item) && !IsOutOfFlow(item, cascade)
                && FlexRow.ItemOf(item, available, cascade, basis, minimum) == coupling.Sizes![index];
        }

        // The in-flow items of flex row container that are rows themselves, whose intrinsic widths count their own items:
        // the only items whose hypothetical widths follow from more than their own style. Once per container per query.
        private Element[]? RowItemsOf(Element container)
        {
            _rowItems ??= new(ReferenceEqualityComparer.Instance);
            if (_rowItems.TryGetValue(container, out var known))
            {
                return known;
            }

            List<Element>? rows = null;
            foreach (var child in Children(container))
            {
                Step();
                if (!IsOutOfFlow(child, cascade) && FlexRow.IsHorizontal(child, cascade))
                {
                    (rows ??= []).Add(child);
                }
            }

            var items = rows?.ToArray();
            _rowItems.Add(container, items);
            return items;
        }

        // The height of an item a flex row stretches: its line's when the row has several, else the row's below its own row.
        private double StretchedInRow(Element element, Element parent, FlexRow.Arrangement arrangement)
        {
            if (arrangement == FlexRow.Arrangement.Wrap && LinesOf(parent) is { Count: > 1 } lines && IsItemOf(parent, element))
            {
                return LineRows(lines).Used[lines.LineOf(_flexItems![element].Index)] * RowHeight;
            }

            var height = SharedHeight(element, parent);
            return height - StartOf(parent, height);
        }

        private double HeightOf(Element target)
        {
            if (_heights.TryGetValue(target, out var cachedHeight))
            {
                return cachedHeight;
            }

            var ancestors = _scratchAncestors;
            var start = ancestors.Count;
            try
            {
                var element = target;
                while (!_heights.ContainsKey(element))
                {
                    Step();
                    var parent = BoxParent(element);
                    var arrangement = parent is null ? FlexRow.Arrangement.Flow : FlexRow.ArrangementOf(parent, cascade);
                    if (parent is null || !SizedByParent(element, parent, arrangement) && !IsPercentageOfFlexed(element))
                    {
                        var rows = CountRows(element);
                        _heights.Add(element, (arrangement == FlexRow.Arrangement.Grid ? StretchedInGrid(element, parent!) : null)
                            ?? ExactHeight(element) ?? rows * RowHeight);
                        break;
                    }

                    ancestors.Add(element);
                    element = parent;
                }

                while (ancestors.Count > start)
                {
                    element = ancestors[^1];
                    ancestors.RemoveAt(ancestors.Count - 1);
                    Step();
                    var parent = BoxParent(element)!;
                    var arrangement = FlexRow.ArrangementOf(parent, cascade);
                    _heights.Add(element, !SizedByParent(element, parent, arrangement) ? PercentageOfFlexed(element, _heights[parent])
                        : arrangement is FlexRow.Arrangement.Row or FlexRow.Arrangement.Wrap ? StretchedInRow(element, parent, arrangement)
                        : Grown(element, parent, SharedHeight(element, parent)));
                }
            }
            finally
            {
                if (ancestors.Count > start) ancestors.RemoveRange(start, ancestors.Count - start);
            }

            return _heights[target];
        }

        // A horizontal flex row stretches the items without a height of their own to its height; a column grows the items
        // that flex-grow. A grid stretches its items to their areas, which its rows size, not its own height (StretchedInGrid).
        private bool SizedByParent(Element element, Element parent, FlexRow.Arrangement arrangement)
            => arrangement switch
            {
                FlexRow.Arrangement.Row or FlexRow.Arrangement.Wrap => FlexRow.Alignment(element, parent, cascade) == "stretch" && !HasOwnHeight(element),
                FlexRow.Arrangement.Column => FlexRow.Grow(element, cascade) > 0,
                _ => false,
            };

        /// <summary>
        /// https://drafts.csswg.org/css-flexbox/#resolve-flexible-lengths, along a column: the height of a
        /// container left over by its items' rows is shared between the items that grow — a designer's canvas
        /// fills the column a full-height layout gives it. An item is never shorter than its rows.
        /// </summary>
        private double Grown(Element element, Element parent, double parentHeight)
        {
            var own = BaseHeight(element, parent, FlexRow.Arrangement.Column);
            var content = 0d;
            var growth = 0d;
            foreach (var child in Children(parent))
            {
                Step();
                content += BaseHeight(child, parent, FlexRow.Arrangement.Column);
                growth += FlexRow.Grow(child, cascade);
            }

            var free = parentHeight - StartOf(parent, parentHeight) - content;
            return free > 0 && growth > 0 ? own + (free * FlexRow.Grow(element, cascade) / Math.Max(1, growth)) : own;
        }

        /// <summary>
        /// The height an authored <c>aspect-ratio</c> gives a box whose height is <c>auto</c>
        /// (https://drafts.csswg.org/css-sizing-4/#aspect-ratio): its used width divided by the ratio — a card's
        /// 16:9 image header as wide as the card. <see langword="null"/> without a ratio, for <c>auto</c> alone
        /// (a non-replaced box has no natural ratio), or when the height is authored. The content still wins when
        /// it is taller, which the callers apply: the ratio only sets a minimum on the rows.
        /// </summary>
        private double? RatioHeight(Element element) => RatioHeight(element, out _);

        // widthDependent also for a box without a width, which has no height from its ratio until it gets one.
        private double? RatioHeight(Element element, out bool widthDependent)
        {
            widthDependent = false;
            if (cascade?.LayoutOf(element) is not { } style
                || CssCascade.ValueOf(style, "height") is not (null or "" or "auto")
                || Ratio(CssCascade.ValueOf(style, "aspect-ratio")) is not { } ratio)
            {
                return null;
            }

            widthDependent = true;
            var width = WidthOf(element);
            return width > 0 ? width / ratio : null;

            // <ratio> is <number> [ / <number> ]?, with an optional auto keyword on either side.
            static double? Ratio(string? value)
            {
                if (value is null) return null;
                var text = value.Replace("auto", "", StringComparison.OrdinalIgnoreCase).Trim();
                if (text.Length == 0) return null;
                var slash = text.IndexOf('/');
                if (!double.TryParse(slash < 0 ? text : text[..slash], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var width)) return null;
                var height = 1d;
                if (slash >= 0 && !double.TryParse(text[(slash + 1)..], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out height)) return null;
                return width > 0 && height > 0 && double.IsFinite(width / height) ? width / height : null;
            }
        }

        /// <summary>
        /// The rows a box's content takes: its own row and its children's, side by side in a horizontal flex row. The one
        /// place that counts them, for a whole count and for the end of a bounded one (<see cref="HeightUpTo"/>). No
        /// authored height inside the box counts: <see cref="GrownRows"/> adds those.
        /// </summary>
        private int ContentRows(Element element, FlexRow.Arrangement arrangement, out bool widthDependent)
        {
            widthDependent = false;
            if (arrangement == FlexRow.Arrangement.Grid && GridOf(element) is { } grid)
            {
                return SizedRows(grid, element).Intrinsic.Content + 1;
            }

            if (arrangement == FlexRow.Arrangement.Wrap)
            {
                return WrappedRows(element, out widthDependent) + 1;
            }

            var rows = 0;
            var horizontal = arrangement == FlexRow.Arrangement.Row;
            foreach (var child in Children(element))
            {
                Step();
                var count = IntrinsicRows(child);
                rows = horizontal ? Math.Max(rows, count) : rows + count;
            }

            return rows + 1;
        }

        /// <summary>
        /// Counts <paramref name="element"/>, whose children are counted: its intrinsic rows, as if no height inside it were
        /// authored, and its used rows, which its own height and, in a box that grows with its content, theirs add to.
        /// </summary>
        private void CountFromChildren(Element element)
        {
            var arrangement = FlexRow.ArrangementOf(element, cascade);
            var content = ContentRows(element, arrangement, out var widthDependent);
            var ratio = RatioHeight(element, out var ratioDependent);
            var intrinsic = Math.Max(content, RowsCovering(ratio ?? PositionedColumnHeight(element) ?? 0));
            var used = Math.Max(GrownRows(element, arrangement, intrinsic), RowsCovering(OwnHeight(element) ?? 0));
            Measurements.SetRows(element, used, intrinsic);
            if (widthDependent || ratioDependent)
            {
                NoteWidthDependent(element);
            }
        }

        /// <summary>The page's viewport, which vw, vh and rem lengths resolve against.</summary>
        private Viewport ViewportOf()
            => _viewport ??= document is not null && Styling.NativeCssStyleSheets.RealmOf(document) is { } host
                && Runtime.PageRuntime.FindBrowsingContext(host.Engine, document) is { } runtime
                    ? runtime.Viewport
                    : Viewport.Default with { Width = (int) viewportWidth };

        // A scroll clamp only needs proof that the document reaches the viewport's bottom.
        // Stop at that bound; partial counts must never enter the exact-size cache.
        internal double HeightUpTo(Element target, double limit)
        {
            if (!HasBox(target))
            {
                return 0;
            }

            var required = (int) Math.Min(int.MaxValue, Math.Ceiling(limit / RowHeight));
            var pending = _heightUpToPending;
            var start = pending.Count;
            var element = target;
            var bound = required;
            var result = 0;
            try
            {
                while (true)
                {
                    Step();
                    if (TryRows(element, out _))
                    {
                        result = Math.Min(IntrinsicRows(element), bound);
                    }
                    else
                    {
                        var arrangement = FlexRow.ArrangementOf(element, cascade);
                        if (arrangement == FlexRow.Arrangement.Grid && GridOf(element) is not null || arrangement == FlexRow.Arrangement.Wrap)
                        {
                            // A grid's rows come from where its items are placed, and a wrapping row's from its lines,
                            // not from a prefix of their children.
                            result = Math.Min(IntrinsicRows(element), bound);
                        }
                        else
                        {
                            pending.Add((element, 0, 1, bound, arrangement == FlexRow.Arrangement.Row));
                        }
                    }

                    while (pending.Count > start)
                    {
                        var frame = pending[^1];
                        pending.RemoveAt(pending.Count - 1);
                        Step();
                        var rows = frame.Next == 0 ? frame.Rows
                            : frame.Horizontal ? Math.Max(frame.Rows, result + 1) : frame.Rows + result;
                        if (rows >= frame.Limit)
                        {
                            result = frame.Limit;
                            continue;
                        }

                        if (ChildAt(ListOf(frame.Element), frame.Next) is not { } child)
                        {
                            // Every child came in under its bound, so each is counted.
                            if (!_rows.ContainsKey(frame.Element)) CountFromChildren(frame.Element);
                            result = Math.Min(IntrinsicRows(frame.Element), frame.Limit);
                            continue;
                        }

                        element = child;
                        bound = frame.Horizontal ? frame.Limit - 1 : frame.Limit - rows;
                        pending.Add((frame.Element, frame.Next + 1, rows, frame.Limit, frame.Horizontal));
                        break;
                    }

                    if (pending.Count == start)
                    {
                        // The intrinsic rows are never more than the box is tall, so they can prove the limit. Short of
                        // it, a box that authored heights make taller is as tall as it says.
                        return result < required && Measurements.Intrinsic?.ContainsKey(target) == true ? OccupiedHeight(target) : result * RowHeight;
                    }
                }
            }
            finally
            {
                if (pending.Count > start) pending.RemoveRange(start, pending.Count - start);
            }
        }

        private int CountRows(Element target)
        {
            if (TryRows(target, out var cachedRows))
            {
                return cachedRows;
            }

            if (!HasBox(target))
            {
                return 0;
            }

            var pending = _rowPending;
            var start = pending.Count;
            try
            {
                pending.Add((target, false));
                while (pending.Count > start)
                {
                    var item = pending[^1];
                    pending.RemoveAt(pending.Count - 1);
                    Step();
                    var (element, visited) = item;
                    if (TryRows(element, out _))
                    {
                        continue;
                    }

                    if (!visited)
                    {
                        // A count that took a width and that an invalidation outside its subtree dropped is taken back
                        // while that width has not moved: what is inside the box and its own style have not. Tested
                        // inline first, so a page with nothing kept, one without such a count included, makes no call.
                        if (Measurements.WidthChecked is { Count: > 0 }
                            && Measurements.TryTakeWidthChecked(element, out var checkedRows, out var checkedIntrinsic, out var checkedBasis, out var checkedCouplings)
                            && WidthBasis(element, checkedCouplings) == checkedBasis)
                        {
                            Measurements.SetRows(element, checkedRows, checkedIntrinsic);
                            NoteWidthDependent(element, checkedBasis, checkedCouplings);
                            diagnostics?.WidthCheckedRowUsed();
                            continue;
                        }

                        pending.Add((element, true));
                        foreach (var child in Children(element))
                        {
                            Step();
                            pending.Add((child, false));
                        }
                    }
                    else
                    {
                        CountFromChildren(element);
                    }
                }
            }
            finally
            {
                if (pending.Count > start) pending.RemoveRange(start, pending.Count - start);
            }

            return _rows[target];
        }

    }
}

/// <summary>
/// Where the box of an element a pointer hit starts, in client coordinates, as the hit test found it: a listener can move
/// the element before the event that measures from it is dispatched.
/// </summary>
/// <param name="PaddingLeft">The left edge of its padding box, inside its border, which <c>offsetX</c> is measured from.</param>
/// <param name="Top">The top of its box, which <c>offsetY</c> is measured from: a top border takes no row.</param>
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
internal readonly record struct HitBox(double PaddingLeft, double Top);

/// <summary>One element's rectangle, in whichever coordinate space the caller asked for.</summary>
/// <param name="X">The left edge, including a flex item's horizontal offset.</param>
/// <param name="Y">The top edge.</param>
/// <param name="Width">The containing width, partitioned between flex items.</param>
/// <param name="Height">The synthetic subtree height, sharing rows between flex items.</param>
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
internal readonly record struct FlatBox(double X, double Y, double Width, double Height)
{
    /// <summary>The rectangle a hidden element answers, which is the origin with no extent.</summary>
    internal static FlatBox Empty { get; }

    /// <summary>The right edge.</summary>
    internal double Right => X + Width;

    /// <summary>The bottom edge.</summary>
    internal double Bottom => Y + Height;

    /// <summary>The horizontal centre, which is where a client clicks.</summary>
    internal double CenterX => X + (Width / 2);

    /// <summary>The vertical centre.</summary>
    internal double CenterY => Y + (Height / 2);

    /// <summary>The four corners, clockwise from the top left — the protocol's <c>Quad</c>.</summary>
    internal double[] ToQuad() => [X, Y, Right, Y, Right, Bottom, X, Bottom];
}
