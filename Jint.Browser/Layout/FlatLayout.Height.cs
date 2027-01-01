using Jint.HtmlParser;
using Jint.Browser.Dom.Views;

namespace Jint.Browser.Layout;

// What an authored height changes in the model (box-model.md, "A definite height"): how tall a box is, and how its
// children share a box that is shorter than their heights. Everything here starts from HeightText or DefiniteInside, so a
// document without a height takes the paths of the row rule.
internal sealed partial class FlatLayout
{
    internal sealed partial class SizeQuery
    {
        // DefiniteOf's answer beside a number of pixels and NaN, which is indefinite: definite in a size only the layout
        // knows, since a flex container gives it (https://drafts.csswg.org/css-flexbox/#definite-sizes).
        private const double Flexed = double.PositiveInfinity;

        // Each allocated by the first authored height a query meets.
        private Dictionary<Element, string?>? _heightTexts;
        private Dictionary<Element, double>? _definite;
        private Dictionary<Element, double>? _childrenSizes;

        // The boxes placed shorter than HeightOf says, because what holds them has no room for the rest.
        private Dictionary<Element, double>? _fitted;

        // The lines of each wrapping row, or the rows of each grid, as its items are placed in them.
        private Dictionary<Element, (double[] Tops, double[] Sizes)>? _bands;

        /// <summary>
        /// The authored height of <paramref name="element"/>, resolved as <c>getComputedStyle</c> resolves it, or
        /// <see langword="null"/> for <c>auto</c>, a content-sized keyword, and an inline box, which has none
        /// (https://www.w3.org/TR/CSS2/visudet.html#the-height-property). Asked of every box, so the style is read only of
        /// one that a rule or an inline style can give a height.
        /// </summary>
        private string? HeightText(Element element)
        {
            if (cascade is null || Measurements.Heights.TryGetValue(element, out var heights) && (heights & AuthoredHeights.Own) == 0)
            {
                return null;
            }

            if (_heightTexts is not null && _heightTexts.TryGetValue(element, out var text))
            {
                return text;
            }

            if (!cascade.MayHaveAuthoredHeight(element))
            {
                return null;
            }

            var style = cascade.LayoutOf(element);
            text = ResolvedLengths.Resolve("height", style.GetNormalizedProperty("height"), style, ViewportOf()).Trim();
            if (ResolvedLengths.NonNegativePixels(text, 1) is null || HasBox(element) && IsInline(element))
            {
                text = null;
            }

            (_heightTexts ??= new(ReferenceEqualityComparer.Instance)).Add(element, text);
            return text;
        }

        // The pixels of an authored height that is no percentage.
        private static double? PixelsOf(string? text) => ResolvedLengths.NonNegativePixels(text, double.NaN);

        /// <summary>
        /// Whether anything inside <paramref name="element"/> has an authored height: only then do its children not simply
        /// stack from its second row. Walks the elements and not the boxes, which would read the style of each one, and
        /// stops at the first height. What it learns is kept with the row counts.
        /// </summary>
        private bool DefiniteInside(Element element)
        {
            if (cascade is null)
            {
                return false;
            }

            var known = Measurements.Heights;
            if (known.TryGetValue(element, out var heights))
            {
                return (heights & AuthoredHeights.Inside) != 0;
            }

            var own = HeightText(element) is null ? AuthoredHeights.None : AuthoredHeights.Own;
            var holder = element;
            var node = element.FirstChild;
            while (true)
            {
                Step();
                if (node is null)
                {
                    if (ReferenceEquals(holder, element))
                    {
                        known[element] = own;
                        return false;
                    }

                    known[holder] = AuthoredHeights.None;
                    node = holder.NextSibling;
                    holder = (Element) holder.ParentNode!;
                }
                else if (node is not Element child || IsMetadata(child))
                {
                    node = node.NextSibling;
                }
                else if (known.TryGetValue(child, out heights))
                {
                    if (heights != AuthoredHeights.None) break;
                    node = node.NextSibling;
                }
                else if (HeightText(child) is not null)
                {
                    break;
                }
                else
                {
                    (holder, node) = (child, child.FirstChild);
                }
            }

            for (; !ReferenceEquals(holder, element); holder = (Element) holder.ParentNode!)
            {
                Step();
                known[holder] = AuthoredHeights.Inside;
            }

            known[element] = own | AuthoredHeights.Inside;
            return true;
        }

        /// <summary>
        /// The definite height of an in-flow box (https://www.w3.org/TR/CSS2/visudet.html#the-height-property): a length, or
        /// a percentage of a containing block whose height is definite in pixels. It follows from the styles of the box and
        /// its ancestors alone, as a count that is kept must.
        /// </summary>
        private double? OwnHeight(Element element)
            => HeightText(element) is not { } text || IsOutOfFlow(element, cascade) ? null
                : PixelsOf(text) ?? (DefiniteOf(element) is var definite && double.IsFinite(definite) ? definite : null);

        // Whether an in-flow box has a height that does not behave as auto: a flex row or a grid does not stretch it.
        private bool HasOwnHeight(Element element) => OwnHeight(element) is not null || IsPercentageOfFlexed(element);

        private bool IsPercentageOfFlexed(Element element)
            => HeightText(element) is { } text && PixelsOf(text) is null && !IsOutOfFlow(element, cascade) && double.IsPositiveInfinity(DefiniteOf(element));

        private double PercentageOfFlexed(Element element, double parentHeight)
            => Math.Max(ResolvedLengths.NonNegativePixels(HeightText(element), parentHeight) ?? 0, IntrinsicRows(element) * RowHeight);

        // A positioned flex column with a pixel height shares it with its growing items, so its rows cover it. Any other
        // positioned box keeps its content's rows, and Overlay gives it the height.
        private double? PositionedColumnHeight(Element element)
            => HeightText(element) is { } text && IsOutOfFlow(element, cascade) && FlexRow.IsColumn(element, cascade) ? PixelsOf(text) : null;

        /// <summary>
        /// Whether <paramref name="element"/>'s height is the viewport's or a part of it: the root, the body, or a box whose
        /// height is a percentage, as that of every parent up to the body, such as an app's
        /// <c>#root { height: 100% }</c>. The overflow of the body is the viewport's
        /// (https://drafts.csswg.org/css-overflow-3/#overflow-propagation), so these heights bound nothing: the document is
        /// as long as what is in it.
        /// </summary>
        private bool IsViewportSized(Element element)
        {
            var body = document is null ? null : Dom.DomDocumentElements.Body(document);
            for (var box = element; ; box = BoxParent(box)!)
            {
                Step();
                if (ReferenceEquals(box, document?.DocumentElement) || ReferenceEquals(box, body))
                {
                    return true;
                }

                if (HeightText(box) is not { } text || PixelsOf(text) is not null || IsOutOfFlow(box, cascade))
                {
                    return false;
                }
            }
        }

        /// <summary>
        /// What a percentage height inside <paramref name="target"/> is of: its height in pixels, <see cref="Flexed"/>, or
        /// <see cref="double.NaN"/> when it is not definite.
        /// </summary>
        private double DefiniteOf(Element target)
        {
            var known = _definite ??= new(ReferenceEqualityComparer.Instance);
            if (known.TryGetValue(target, out var value))
            {
                return value;
            }

            var ancestors = _scratchAncestors;
            var start = ancestors.Count;
            try
            {
                for (var element = target; !known.TryGetValue(element, out value); element = BoxParent(element)!)
                {
                    Step();
                    if (DefiniteWithoutParent(element, out value))
                    {
                        known.Add(element, value);
                        break;
                    }

                    ancestors.Add(element);
                }

                // From here on value is what the parent's is.
                while (ancestors.Count > start)
                {
                    Step();
                    var element = ancestors[^1];
                    ancestors.RemoveAt(ancestors.Count - 1);
                    var text = HeightText(element);
                    value = !double.IsNaN(value) && (text is null || double.IsPositiveInfinity(value) || GrowsInColumn(element, BoxParent(element)!))
                        ? Flexed
                        : ResolvedLengths.NonNegativePixels(text, value) ?? double.NaN;
                    known.Add(element, value);
                }
            }
            finally
            {
                if (ancestors.Count > start) ancestors.RemoveRange(start, ancestors.Count - start);
            }

            return value;
        }

        private bool GrowsInColumn(Element element, Element parent)
            => FlexRow.IsColumn(parent, cascade) && FlexRow.Grow(element, cascade) > 0;

        // Whether element's style alone decides DefiniteOf: false when it takes its height, or the size its percentage is
        // of, from its parent.
        private bool DefiniteWithoutParent(Element element, out double value)
        {
            var text = HeightText(element);
            if (BoxParent(element) is not { } parent)
            {
                // The root, in the initial containing block.
                value = ResolvedLengths.NonNegativePixels(text, ViewportOf().Height) ?? double.NaN;
                return true;
            }

            value = PixelsOf(text) ?? double.NaN;

            // A percentage of a positioned box's containing block is left to the rows (Overlay), and one of a grid item is
            // of an area this model sizes from its items.
            if (IsOutOfFlow(element, cascade))
            {
                return true;
            }

            return FlexRow.ArrangementOf(parent, cascade) switch
            {
                FlexRow.Arrangement.Grid when GridOf(parent) is not null => true,
                FlexRow.Arrangement.Column when FlexRow.Grow(element, cascade) > 0 => false,
                FlexRow.Arrangement.Row when text is null && FlexRow.Alignment(element, parent, cascade) == "stretch" => false,
                _ => text is null || !double.IsNaN(value),
            };
        }

        /// <summary>
        /// The rows of a box as if no height in its subtree, nor its own, were authored: what its content needs, and what it
        /// keeps when its parent has no room for more. Nothing a script sizes from a box changes them.
        /// </summary>
        private int IntrinsicRows(Element element) => Measurements.IntrinsicOf(element, CountRows(element));

        private static int RowsCovering(double pixels) => (int) Math.Min(int.MaxValue / 2, Math.Ceiling(pixels / RowHeight));

        private bool HasDefiniteChild(Element element)
        {
            if (Measurements.Intrinsic is not { Count: > 0 } intrinsic)
            {
                return false;
            }

            foreach (var child in Children(element))
            {
                Step();
                if (intrinsic.ContainsKey(child)) return true;
            }

            return false;
        }

        /// <summary>
        /// <paramref name="rows"/>, or the rows its in-flow children use when those are more. What their heights add takes up
        /// the box's own row first, so that a child as tall as its container does not make it taller. A box with a height of
        /// its own does not grow, unless the viewport scrolls what overflows it.
        /// </summary>
        private int GrownRows(Element element, FlexRow.Arrangement arrangement, int rows)
        {
            if (!HasDefiniteChild(element)
                || HeightText(element) is not null && (IsOutOfFlow(element, cascade) || OwnHeight(element) is not null && !IsViewportSized(element)))
            {
                return rows;
            }

            return Math.Max(rows, RowsCovering(ChildrenSize(element, arrangement,
                child => IsOutOfFlow(child, cascade) ? 0 : CountRows(child) * RowHeight)));
        }

        // What the children of a box take together: one below the other, side by side, or in lines or grid rows.
        private double ChildrenSize(Element element, FlexRow.Arrangement arrangement, Func<Element, double> sizeOf)
        {
            if (arrangement == FlexRow.Arrangement.Grid && GridOf(element) is { } grid)
            {
                return SizedRows(grid, element).Used.InFlow * RowHeight;
            }

            var size = 0d;
            if (arrangement == FlexRow.Arrangement.Wrap && LinesOf(element) is { Count: > 1 } lines)
            {
                foreach (var line in LineRows(lines).Used) size += line * RowHeight;
                return size;
            }

            foreach (var child in Children(element))
            {
                Step();
                var own = sizeOf(child);
                size = arrangement is FlexRow.Arrangement.Row or FlexRow.Arrangement.Wrap ? Math.Max(size, own) : size + own;
            }

            return size;
        }

        // A height reported as it is and not rounded up to the rows it takes: an aspect ratio's or an authored one, unless
        // the content is taller (for a ratio that is CSS Sizing 4's automatic minimum). Children whose heights need no more
        // rows than it covers are not: rounding them up would make a box of 360px with a child of 360px 368px tall.
        private double? ExactHeight(Element element)
        {
            if ((RatioHeight(element) ?? OwnHeight(element)) is not { } pixels)
            {
                return null;
            }

            var arrangement = FlexRow.ArrangementOf(element, cascade);
            var content = ContentRows(element, arrangement, out _);
            var grown = GrownRows(element, arrangement, content);
            return Math.Max(pixels, (grown > RowsCovering(pixels) ? grown : content) * RowHeight);
        }

        // The height of a child before its container shares or stretches anything. An item that a definite container sizes
        // does not count the heights inside it: what a script sized from the item would keep it from shrinking again.
        private double BaseHeight(Element child, Element parent, FlexRow.Arrangement arrangement)
        {
            var used = CountRows(child);
            var intrinsic = IntrinsicRows(child);
            if (used == intrinsic && HeightText(child) is null || IsOutOfFlow(child, cascade))
            {
                return intrinsic * RowHeight;
            }

            return SizedByParent(child, parent, arrangement)
                ? Math.Max((double.IsPositiveInfinity(DefiniteOf(child)) ? intrinsic : used) * RowHeight, OwnHeight(child) ?? 0)
                : HeightOf(child);
        }

        /// <summary>
        /// Where the children of <paramref name="parent"/> start below its top when it is <paramref name="height"/> tall: at
        /// its second row, or at its top when the heights inside it leave its own row no room.
        /// </summary>
        private double StartOf(Element parent, double height)
        {
            if (!DefiniteInside(parent))
            {
                return RowHeight;
            }

            var known = _childrenSizes ??= new(ReferenceEqualityComparer.Instance);
            if (!known.TryGetValue(parent, out var size))
            {
                var arrangement = FlexRow.ArrangementOf(parent, cascade);
                size = ChildrenSize(parent, arrangement, child => BaseHeight(child, parent, arrangement));
                known[parent] = size;
            }

            return RowHeight + size <= height ? RowHeight : 0;
        }

        // How far down a placed box reaches, before Overlay: its height, or what its parent had room for. Its children are
        // placed in this and not in what Overlay adds, which later siblings of the box cover.
        private double ExtentOf(Element element) => _fitted is not null && _fitted.TryGetValue(element, out var extent) ? extent : HeightOf(element);

        // The extent a placed box's children have to fit in; without a height inside it they always do.
        private double RoomIn(Element parent) => DefiniteInside(parent) ? ExtentOf(parent) : double.PositiveInfinity;

        private void Fit(Element element, double room)
        {
            if (HeightOf(element) > room) (_fitted ??= new(ReferenceEqualityComparer.Instance))[element] = Math.Max(0, room);
        }

        // What a box keeps in a parent without room for its height.
        private double LeastHeight(Element element) => Math.Min(HeightOf(element), IntrinsicRows(element) * RowHeight);

        // Where an out-of-flow child starts in a box height tall: at top, or moved up as far as it must be to end inside it.
        private double PlaceOutOfFlow(Element child, double top, double height)
        {
            if (double.IsFinite(height))
            {
                top = Math.Max(0, Math.Min(top, height - LeastHeight(child)));
                Fit(child, height - top);
            }

            return top;
        }

        /// <summary>
        /// Places boxes of these <paramref name="sizes"/> one below the other from <paramref name="start"/>, or from the last
        /// to the first, and answers their tops. What their heights add is given in order while there is room in
        /// <paramref name="height"/>, and each keeps its <paramref name="least"/>, for which a box always has room: nothing
        /// sticks out below it and everything stays reachable.
        /// </summary>
        private static double[] Squeeze(double[] sizes, double[] least, double start, double height, bool reverse)
        {
            var needed = least.Sum();
            var tops = new double[sizes.Length];
            var y = start;
            for (var next = 0; next < sizes.Length; next++)
            {
                var i = reverse ? sizes.Length - 1 - next : next;
                needed -= least[i];
                sizes[i] = Math.Min(sizes[i], Math.Max(least[i], height - y - needed));
                tops[i] = y;
                y += sizes[i];
            }

            return tops;
        }

        /// <summary>Places every child of a block or a column that holds an authored height.</summary>
        private void PlaceInFlow(Element parent, FlatBox parentBox)
        {
            var height = ExtentOf(parent);
            var contentX = parentBox.X + InsetOf(parent).Left;
            var children = new List<Element>();
            foreach (var child in Children(parent))
            {
                Step();
                children.Add(child);
            }

            // An out-of-flow child takes its turn in what the others leave.
            var sizes = new double[children.Count];
            var least = new double[children.Count];
            for (var i = 0; i < sizes.Length; i++)
            {
                Step();
                var rows = LeastHeight(children[i]);
                (sizes[i], least[i]) = IsOutOfFlow(children[i], cascade) ? (rows, 0) : (HeightOf(children[i]), rows);
            }

            var tops = Squeeze(sizes, least, StartOf(parent, height), height, reverse: false);
            for (var i = 0; i < sizes.Length; i++)
            {
                Step();
                var child = children[i];
                var top = tops[i];
                if (IsOutOfFlow(child, cascade)) top = PlaceOutOfFlow(child, top, height);
                else Fit(child, sizes[i]);
                _positions[child] = new FlatBox(PlacedX(child, contentX), PlacedY(child, parentBox, parentBox.Y + top), 0, 0);
            }
        }

        // Where the lines of a wrapping row (https://drafts.csswg.org/css-flexbox/#algo-cross-line), from the bottom under
        // wrap-reverse, or the rows of a grid start below its top, and how tall they are. Once per container.
        private (double[] Tops, double[] Sizes) BandsOf(Element container, int[] used, int[] intrinsic, bool reverse)
        {
            var known = _bands ??= new(ReferenceEqualityComparer.Instance);
            if (!known.TryGetValue(container, out var bands))
            {
                var sizes = Array.ConvertAll(used, rows => rows * RowHeight);
                var least = Array.ConvertAll(intrinsic, rows => rows * RowHeight);
                var room = RoomIn(container);
                bands = (Squeeze(sizes, least, StartOf(container, room), room, reverse), sizes);
                known.Add(container, bands);
            }

            return bands;
        }
    }
}
