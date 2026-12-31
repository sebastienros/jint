using System.Globalization;
using Jint.HtmlParser;
using Jint.Browser.Dom.Views;

namespace Jint.Browser.Layout;

/// <summary>
/// https://drafts.csswg.org/css-flexbox/#layout-algorithm - horizontal placement in the synthetic box model: items
/// collected into lines (§9.3), each line's flexible lengths resolved (§9.7), gaps between items. Text is one row wide
/// unless the host measures it.
/// </summary>
internal static class FlexRow
{
    /// <summary>How a container arranges its children in the flat model.</summary>
    internal enum Arrangement : byte
    {
        /// <summary>One below the other, each in its own rows: a block.</summary>
        Flow,

        /// <summary>Side by side on one line, sharing the container's width (<see cref="IsHorizontal"/>).</summary>
        Row,

        /// <summary>
        /// A wrapping row: side by side in as many lines as its width needs (<see cref="Lines"/>), so how many rows it
        /// takes depends on how wide it is.
        /// </summary>
        Wrap,

        /// <summary>A flex column, whose growing items share its height.</summary>
        Column,

        /// <summary>A grid container, whose items are placed in its tracks (<see cref="GridPlacement"/>).</summary>
        Grid,
    }

    /// <summary>
    /// How <paramref name="element"/> arranges its children, from one read of its <c>display</c>: every layout
    /// question that has to tell a flex row, a flex column and a grid apart asks this, so a document without grids
    /// reads no more than it did when only flex rows were told apart. Style alone decides it: where a wrapping row's
    /// lines break needs its width, which only a size query has.
    /// </summary>
    internal static Arrangement ArrangementOf(Element element, CssCascade.Traversal? cascade)
    {
        if (cascade?.Of(element) is not { } style)
        {
            return Arrangement.Flow;
        }

        var display = CssCascade.ValueOf(style, "display");
        if (display is "grid" or "inline-grid")
        {
            return Arrangement.Grid;
        }

        if (display is not ("flex" or "inline-flex"))
        {
            return Arrangement.Flow;
        }

        if (CssCascade.ValueOf(style, "flex-direction") is "column" or "column-reverse")
        {
            return Arrangement.Column;
        }

        return CssCascade.ValueOf(style, "flex-wrap") is "wrap" or "wrap-reverse" ? Arrangement.Wrap : Arrangement.Row;
    }

    /// <summary>
    /// Whether <paramref name="element"/> lays its items out side by side, on one line or wrapping: a wrapping row's
    /// max-content width is still its items on one line (https://drafts.csswg.org/css-flexbox/#intrinsic-main-sizes).
    /// </summary>
    internal static bool IsHorizontal(Element element, CssCascade.Traversal? cascade)
        => ArrangementOf(element, cascade) is Arrangement.Row or Arrangement.Wrap;

    /// <summary>
    /// Whether a wrapping row's lines stack from the bottom (<c>wrap-reverse</c>), which also puts each line's
    /// cross-start edge at its bottom (https://drafts.csswg.org/css-flexbox/#flex-wrap-property).
    /// </summary>
    internal static bool IsWrapReversed(Element element, CssCascade.Traversal? cascade)
        => cascade?.LayoutOf(element) is { } style && CssCascade.ValueOf(style, "flex-wrap") == "wrap-reverse";

    /// <summary>Whether <paramref name="element"/> is a flex container laying its items out in a column.</summary>
    // Not ArrangementOf: a row would go on to read its wrapping, and DefiniteRows asks this of every element.
    internal static bool IsColumn(Element element, CssCascade.Traversal? cascade)
        => cascade?.Of(element) is { } style
            && CssCascade.ValueOf(style, "display") is "flex" or "inline-flex"
            && CssCascade.ValueOf(style, "flex-direction") is "column" or "column-reverse";

    /// <summary>An item's flex-grow factor, zero when it does not grow.</summary>
    internal static double Grow(Element element, CssCascade.Traversal? cascade)
        => Number(cascade?.LayoutOf(element) is { } style ? CssCascade.ValueOf(style, "flex-grow") : null) ?? 0;

    internal static bool IsReversed(Element element, CssCascade.Traversal? cascade)
    {
        var style = cascade?.LayoutOf(element);
        return style is not null
            && ((CssCascade.ValueOf(style, "flex-direction") == "row-reverse")
                != (CssCascade.ValueOf(style, "direction") == "rtl"));
    }

    internal static string Alignment(Element child, Element parent, CssCascade.Traversal? cascade)
    {
        var alignment = AuthoredAlignment(child, parent, cascade);
        return alignment is null or "" or "normal" ? "stretch" : alignment;
    }

    /// <summary>
    /// The child's <c>align-self</c>, or its parent's <c>align-items</c> when that is <c>auto</c>, before <c>normal</c>
    /// is resolved: a grid resolves it differently for a box with an aspect ratio than a flex row does.
    /// </summary>
    internal static string? AuthoredAlignment(Element child, Element parent, CssCascade.Traversal? cascade)
    {
        var style = cascade?.LayoutOf(child);
        var alignment = style is null ? null : CssCascade.ValueOf(style, "align-self");
        if (alignment is null or "" or "auto")
        {
            style = cascade?.LayoutOf(parent);
            alignment = style is null ? null : CssCascade.ValueOf(style, "align-items");
        }

        return alignment;
    }

    /// <summary>
    /// A length property of a flex item in pixels, resolved as <c>getComputedStyle</c> resolves it — a pagination
    /// button's <c>min-width: 2.5rem</c>, a filter's <c>flex: 0 0 8.5rem</c> — with a percentage of
    /// <paramref name="available"/>; <see langword="null"/> for <c>auto</c>, <c>none</c>, a length that needs layout,
    /// or a percentage of an indefinite <paramref name="available"/> (<see cref="Indefinite"/>).
    /// </summary>
    private static double? Resolved(Styling.NativeCssComputedStyle? style, string name, double available, CssCascade.Traversal? cascade)
        => ResolvedLengths.NonNegativePixels(ResolvedText(style, name, cascade), available);

    // The text of a length property as getComputedStyle resolves it: flex-basis needs its content keyword told apart.
    private static string? ResolvedText(Styling.NativeCssComputedStyle? style, string name, CssCascade.Traversal? cascade)
    {
        if (style is null)
        {
            return null;
        }

        return ResolvedLengths.Resolve(name, style.GetNormalizedProperty(name), style, ViewportOf(cascade));
    }

    private static Viewport ViewportOf(CssCascade.Traversal? cascade)
        => Viewport.Default with { Width = (int) (cascade?.ReadContext?.ViewportWidth ?? Viewport.Default.Width) };

    /// <summary>
    /// What the flex layout algorithm needs of one item (https://drafts.csswg.org/css-flexbox/#algo-main-item): its
    /// flex base size, its used min and max main sizes, its hypothetical main size — the base size clamped by them,
    /// which lines are collected with and a content-sized container counts — its flex factors, and its horizontal
    /// padding and border, which every one of the sizes includes and shrinking leaves alone. The last is zero for an
    /// item that specifies no length, whose padding is not read unless the host measures text.
    /// </summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    internal readonly record struct Item(double Base, double Hypothetical, double Minimum, double Maximum, double Grow, double Shrink, double Edges);

    /// <summary>
    /// The inner width of a row that is being sized from its items (https://drafts.csswg.org/css-flexbox/#algo-main-item,
    /// step 3, and https://drafts.csswg.org/css-flexbox/#flex-basis-property): indefinite, so an item's percentage
    /// flex-basis does not resolve, its percentage width and max-width are <c>auto</c> and <c>none</c>, and its
    /// percentage min-width resolves against zero (https://drafts.csswg.org/css-sizing-3/#cyclic-percentage-contribution).
    /// </summary>
    internal const double Indefinite = double.NaN;

    // What a cyclic percentage that resolves against zero is taken of: min-width's and padding's.
    private static double CyclicBasis(double available) => double.IsNaN(available) ? 0 : available;

    /// <summary>
    /// <paramref name="child"/>'s sizes as a flex item of a row <paramref name="available"/> wide: its flex base size —
    /// its flex-basis, else its width, else <paramref name="autoBasis"/>'s content estimate or one row — its
    /// <c>min-width</c> or else its automatic minimum, its <c>max-width</c>, its hypothetical width between them (§9.2
    /// step 3.E), and its growth and shrinkage. A <c>content</c> basis skips the width (§9.2 step 3.E), except while a
    /// row is sized from its items (<see cref="Indefinite"/>): then an item whose basis is no length counts its width,
    /// as Edge's does. Under the initial <c>box-sizing: content-box</c> a specified length sizes the content box, and
    /// the item's border box, which every width here is, adds its horizontal padding and border; under
    /// <c>border-box</c> it sizes the border box, which is still no narrower than those
    /// (https://drafts.csswg.org/css-box-sizing-3/#box-sizing). They are read only for an item that specifies a length.
    /// </summary>
    /// <param name="child">The item.</param>
    /// <param name="available">The container's inner width, which percentages resolve against, or <see cref="Indefinite"/>.</param>
    /// <param name="cascade">The query's cascade.</param>
    /// <param name="autoBasis">The content width an item with an automatic basis starts from.</param>
    /// <param name="autoMinimum">The min-content width of an item's content, for its automatic minimum.</param>
    /// <param name="measured">Whether the host measures text: a content width then includes the item's padding and border.</param>
    internal static Item ItemOf(Element child, double available, CssCascade.Traversal? cascade, Func<Element, double>? autoBasis, Func<Element, double>? autoMinimum, bool measured = false)
    {
        var style = cascade?.LayoutOf(child);
        double? edges = measured && style is not null && !InlineText.IsDrawnWithoutText(child) ? HorizontalEdges(style, available, cascade) : null;
        var flexBasis = ResolvedText(style, "flex-basis", cascade);
        var basis = ResolvedLengths.NonNegativePixels(flexBasis, available) is { } length ? BorderBox(length)
            : (flexBasis != "content" || double.IsNaN(available)) && Resolved(style, "width", available, cascade) is { } width ? BorderBox(width)
            : autoBasis?.Invoke(child) ?? FlatLayout.RowHeight;
        var maximum = Resolved(style, "max-width", available, cascade) is { } max ? BorderBox(max) : double.PositiveInfinity;
        var minimum = Resolved(style, "min-width", CyclicBasis(available), cascade) is { } min ? BorderBox(min) : AutomaticMinimum();
        minimum = Math.Max(minimum, edges ?? 0);
        var grow = Number(style is null ? null : CssCascade.ValueOf(style, "flex-grow")) ?? 0;
        var shrink = Number(style is null ? null : CssCascade.ValueOf(style, "flex-shrink")) ?? 1;
        return new Item(basis, Math.Max(Math.Min(basis, maximum), minimum), minimum, maximum, grow, shrink, edges ?? 0);

        double BorderBox(double specified) => BorderBoxWidth(style!, specified, edges ??= HorizontalEdges(style!, available, cascade));

        // https://drafts.csswg.org/css-flexbox/#min-size-auto: an item that is not a scroll container does not shrink
        // below its content's minimum width. Without text measurement content is taken to be at least one
        // row wide — enough for a port, a toggle or an icon to keep a box a pointer can hit — and a row of items as wide
        // as autoMinimum makes it (its min-content width). The content size suggestion is capped by a definite width,
        // never by the flex basis: a `flex: 1 0 0%` column holding a checkbox keeps its row, it does not collapse to
        // nothing under its neighbour. An item with no content has none to keep, and the whole is clamped by the item's
        // max-width.
        double AutomaticMinimum()
        {
            if (IsScrollContainer(style) || !HasContent(child))
            {
                return 0;
            }

            var content = autoMinimum?.Invoke(child) ?? FlatLayout.RowHeight;
            var specified = Resolved(style, "width", available, cascade) is { } width ? BorderBox(width) : double.PositiveInfinity;
            return Math.Min(Math.Min(specified, content), maximum);
        }
    }

    /// <summary>
    /// Whether a box is a scroll container (https://drafts.csswg.org/css-overflow-3/#scroll-container), whose automatic
    /// minimum is zero: either axis <c>hidden</c>, <c>scroll</c> or <c>auto</c>, a <c>visible</c> or <c>clip</c> other
    /// axis then computing to <c>auto</c> or <c>hidden</c>. <c>clip</c> on both axes clips without making one.
    /// </summary>
    private static bool IsScrollContainer(Styling.NativeCssComputedStyle? style)
    {
        return style is not null && (Scrolls(CssCascade.ValueOf(style, "overflow-x")) || Scrolls(CssCascade.ValueOf(style, "overflow-y")));

        static bool Scrolls(string? overflow) => overflow is "hidden" or "scroll" or "auto" or "overlay";
    }

    // The border box a specified length gives an item whose horizontal padding and border are edges.
    private static double BorderBoxWidth(Styling.NativeCssComputedStyle style, double specified, double edges)
        => CssCascade.ValueOf(style, "box-sizing") == "border-box" ? Math.Max(specified, edges) : specified + edges;

    /// <summary>
    /// An item's horizontal padding, a percentage of <paramref name="available"/>, and its border where its style draws one.
    /// </summary>
    private static double HorizontalEdges(Styling.NativeCssComputedStyle style, double available, CssCascade.Traversal? cascade)
    {
        var basis = CyclicBasis(available);
        var viewport = ViewportOf(cascade);
        return (Resolved(style, "padding-left", basis, cascade) ?? 0) + (Resolved(style, "padding-right", basis, cascade) ?? 0)
            + FlatLayout.BorderWidth(style, "border-left-style", "border-left-width", viewport)
            + FlatLayout.BorderWidth(style, "border-right-style", "border-right-width", viewport);
    }

    /// <summary>
    /// <paramref name="child"/>'s min-content contribution to a row container's own min-content width
    /// (https://drafts.csswg.org/css-flexbox/#intrinsic-item-contributions): the larger of its content's min-content
    /// width and its <c>width</c> as a border box, no more than its base size when it cannot grow and no less when it
    /// cannot shrink, then clamped by its min and max widths.
    /// </summary>
    internal static double MinContribution(Element child, in Item item, double available, CssCascade.Traversal? cascade, Func<Element, double>? autoMinimum)
    {
        var style = cascade?.LayoutOf(child);
        var size = HasContent(child) ? autoMinimum?.Invoke(child) ?? FlatLayout.RowHeight : 0;
        size = Math.Max(size, Resolved(style, "width", available, cascade) is { } width ? BorderBoxWidth(style!, width, item.Edges) : 0);
        if (item.Grow == 0) size = Math.Min(size, item.Base);
        if (item.Shrink == 0) size = Math.Max(size, item.Base);
        return Math.Max(Math.Min(size, item.Maximum), item.Minimum);
    }

    /// <summary>
    /// https://drafts.csswg.org/css-flexbox/#resolve-flexible-lengths for the items of one line: grow or shrink by
    /// whether their hypothetical sizes fill <paramref name="available"/> (the line's inner width less its gaps),
    /// freeze the inflexible items at their hypothetical sizes, then share the free space by flex factor, clamping and
    /// freezing the items that violate their min or max width until none is left to resolve. Each pass freezes at
    /// least one item, so the loop ends.
    /// </summary>
    internal static void Resolve(ReadOnlySpan<Item> items, double available, Span<double> widths, Action? step, CancellationToken cancellationToken)
    {
        var count = items.Length;
        Span<bool> frozen = count <= 64 ? stackalloc bool[count] : new bool[count];
        Span<double> adjustments = count <= 64 ? stackalloc double[count] : new double[count];
        var hypotheticalTotal = 0d;
        for (var i = 0; i < count; i++)
        {
            hypotheticalTotal += items[i].Hypothetical;
        }

        // Step 1: the flex factor in use. Step 2: an item that cannot flex that way, or whose base size is already
        // past its hypothetical size in that direction, is frozen at its hypothetical size.
        var growing = hypotheticalTotal < available;
        var initialFree = available;
        for (var i = 0; i < count; i++)
        {
            var item = items[i];
            var factor = growing ? item.Grow : item.Shrink;
            frozen[i] = factor == 0 || (growing ? item.Base > item.Hypothetical : item.Base < item.Hypothetical);
            widths[i] = frozen[i] ? item.Hypothetical : item.Base;
            initialFree -= widths[i];
        }

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Step 4.b: the remaining free space, scaled down when the unfrozen factors sum to less than one.
            var remaining = available;
            var factors = 0d;
            var scaledShrink = 0d;
            var unfrozen = false;
            for (var i = 0; i < count; i++)
            {
                step?.Invoke();
                if (frozen[i])
                {
                    remaining -= widths[i];
                    continue;
                }

                unfrozen = true;
                remaining -= items[i].Base;
                factors += growing ? items[i].Grow : items[i].Shrink;
                scaledShrink += items[i].Shrink * InnerBase(items[i]);
            }

            if (!unfrozen)
            {
                return;
            }

            if (factors < 1 && Math.Abs(initialFree * factors) < Math.Abs(remaining))
            {
                remaining = initialFree * factors;
            }

            // Step 4.c and 4.d: distribute, then clamp each unfrozen item by its min and max widths.
            var violation = 0d;
            for (var i = 0; i < count; i++)
            {
                if (frozen[i])
                {
                    continue;
                }

                var item = items[i];
                var target = item.Base;
                if (remaining != 0)
                {
                    target += growing
                        ? remaining * item.Grow / factors
                        : scaledShrink > 0 ? remaining * item.Shrink * InnerBase(item) / scaledShrink : 0;

                    // Factors large enough to overflow share nothing, rather than leaving a width no step can settle.
                    if (!double.IsFinite(target))
                    {
                        target = item.Base;
                    }
                }

                var clamped = Math.Max(Math.Max(Math.Min(target, item.Maximum), item.Minimum), 0);
                adjustments[i] = clamped - target;
                violation += adjustments[i];
                widths[i] = clamped;
            }

            // Step 4.e: freeze every item when nothing was clamped, else the ones clamped the way the total went.
            for (var i = 0; i < count; i++)
            {
                if (!frozen[i])
                {
                    frozen[i] = violation == 0 || (violation > 0 ? adjustments[i] > 0 : adjustments[i] < 0);
                }
            }
        }

        // Step 4.c scales a shrink factor by the inner flex base size: the wider content gives up more, padding nothing.
        static double InnerBase(in Item item) => Math.Max(0, item.Base - item.Edges);
    }

    /// <summary>
    /// The flex lines of one row container in one size query: its in-flow items collected into lines
    /// (https://drafts.csswg.org/css-flexbox/#algo-line-break), each line's lengths resolved on its own
    /// (<see cref="Resolve"/>), and each item's main-axis offset in the content box, its gaps included
    /// (https://drafts.csswg.org/css-align-3/#column-row-gap). A row that does not wrap is one line however wide its
    /// items are.
    /// </summary>
    internal sealed class Lines
    {
        // A sum of percentages that lands a hair over the line, as 3 × 33.333333% can, still fits: a layout unit is 1/64px.
        private const double Tolerance = 1d / 64;

        private readonly int[] _starts;
        private readonly int[]? _lineOf;

        /// <param name="items">The container's in-flow items with boxes, in order.</param>
        /// <param name="sizes">Their sizes (<see cref="ItemOf"/>).</param>
        /// <param name="available">The container's inner width.</param>
        /// <param name="gap">Its <c>column-gap</c>, between adjacent items of a line.</param>
        /// <param name="wrap">Whether it wraps, which lets a line end before its last item.</param>
        /// <param name="reverse">Whether the main axis runs right to left (<see cref="IsReversed"/>).</param>
        /// <param name="step">Accounts for the work.</param>
        /// <param name="cancellationToken">Cancels it.</param>
        internal Lines(Element[] items, Item[] sizes, double available, double gap, bool wrap, bool reverse, Action? step, CancellationToken cancellationToken)
        {
            Items = items;
            Sizes = sizes;
            Available = available;
            Widths = new double[items.Length];
            Offsets = new double[items.Length];
            List<int>? breaks = null;
            if (wrap)
            {
                // §9.3 step 5: collect items until the next one's outer hypothetical size, and the gap before it, would not fit.
                var used = 0d;
                var start = 0;
                for (var i = 0; i < items.Length; i++)
                {
                    step?.Invoke();
                    var outer = sizes[i].Hypothetical;
                    if (i > start && used + gap + outer > available + Tolerance)
                    {
                        (breaks ??= []).Add(i);
                        start = i;
                        used = outer;
                    }
                    else
                    {
                        used += (i > start ? gap : 0) + outer;
                    }
                }
            }

            _starts = new int[(breaks?.Count ?? 0) + 2];
            for (var line = 1; line < _starts.Length - 1; line++)
            {
                _starts[line] = breaks![line - 1];
            }

            _starts[^1] = items.Length;
            if (breaks is not null)
            {
                _lineOf = new int[items.Length];
            }

            for (var line = 0; line < Count; line++)
            {
                var start = _starts[line];
                var length = _starts[line + 1] - start;
                Resolve(sizes.AsSpan(start, length), available - (gap * Math.Max(0, length - 1)), Widths.AsSpan(start, length), step, cancellationToken);
                var x = reverse ? available : 0;
                for (var i = start; i < start + length; i++)
                {
                    if (_lineOf is not null) _lineOf[i] = line;
                    if (reverse)
                    {
                        x -= Widths[i];
                        Offsets[i] = x;
                        x -= gap;
                    }
                    else
                    {
                        Offsets[i] = x;
                        x += Widths[i] + gap;
                    }
                }
            }
        }

        /// <summary>The container's in-flow items with boxes, in tree order.</summary>
        internal Element[] Items { get; }

        /// <summary>Each item's sizes (<see cref="ItemOf"/>), which the lines were collected and resolved from.</summary>
        internal Item[] Sizes { get; }

        /// <summary>The container's inner width, which the sizes' percentages resolved against.</summary>
        internal double Available { get; }

        /// <summary>Each item's used width.</summary>
        internal double[] Widths { get; }

        /// <summary>Each item's left edge, from the container's content box.</summary>
        internal double[] Offsets { get; }

        /// <summary>How many lines there are: one for a row that does not wrap, or whose items fit.</summary>
        internal int Count => _starts.Length - 1;

        /// <summary>The index of the first item of <paramref name="line"/>.</summary>
        internal int Start(int line) => _starts[line];

        /// <summary>The index after the last item of <paramref name="line"/>.</summary>
        internal int End(int line) => _starts[line + 1];

        /// <summary>The line the item at <paramref name="index"/> is in.</summary>
        internal int LineOf(int index) => _lineOf?[index] ?? 0;

        /// <summary>The rows each line takes, its tallest item's, once a layout has counted them.</summary>
        internal int[]? Rows { get; set; }

        /// <summary>How far below the container's own row each line starts, in pixels, once a layout has counted them.</summary>
        internal double[]? Tops { get; set; }
    }

    // Whether an item has anything for its content-based minimum to keep: an element, or text that is not blank.
    internal static bool HasContent(Element item)
    {
        for (var node = item.FirstChild; node is not null; node = node.NextSibling)
        {
            if (node is Element || node is Text text && !string.IsNullOrWhiteSpace(text.Data))
            {
                return true;
            }
        }

        return false;
    }

    private static double? Number(string? value)
        => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            && double.IsFinite(number) && number >= 0 ? number : null;
}
