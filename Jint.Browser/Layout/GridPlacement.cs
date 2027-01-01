using System.Globalization;
using Jint.Browser.Styling;
using Jint.HtmlParser;

namespace Jint.Browser.Layout;

/// <summary>
/// Where each item of a grid container goes: https://drafts.csswg.org/css-grid-2/#placement, line-based placement
/// from <c>grid-row</c>/<c>grid-column</c>/<c>grid-area</c> and their longhands, then
/// https://drafts.csswg.org/css-grid-2/#auto-placement-algo for the rest, with the default
/// <c>grid-auto-flow: row</c> and sparse packing. The cells are style-only; the flat model sizes the rows from
/// the items' rows and the columns from the container's width.
/// </summary>
/// <remarks>
/// Not modelled, each stated rather than approximated: named lines and <c>grid-template-areas</c> (a named
/// position is <c>auto</c>), implicit column tracks (a position or span past the explicit grid is clamped into
/// it, since an <c>auto</c> track's width needs content), dense packing (placed as sparse), <c>order</c>, and
/// text directly inside the container, which is no anonymous grid item: only element children take cells.
/// </remarks>
internal sealed class GridPlacement
{
    // https://drafts.csswg.org/css-grid-2/#overlarge-grids lets a UA clamp the implicit grid; a page's CSS cannot make
    // a placement allocate more.
    private const int LineLimit = 1000;
    private const int RowLimit = 10_000;

    private readonly Dictionary<Element, int> _index;
    private readonly Element[] _items;
    private readonly Element[] _outOfFlow;
    private readonly int _columns;
    private readonly int _rows;
    private readonly string _columnTemplate;
    private readonly string _columnGap;
    private readonly bool _rightToLeft;
    private double[]? _tracks;
    private double _gap;

    private GridPlacement(Element[] items, GridArea[] areas, Element[] outOfFlow, int columns, int rows,
        string columnTemplate, string columnGap, bool rightToLeft)
    {
        _items = items;
        Areas = areas;
        _outOfFlow = outOfFlow;
        _columns = columns;
        _rows = rows;
        _columnTemplate = columnTemplate;
        _columnGap = columnGap;
        _rightToLeft = rightToLeft;
        _index = new Dictionary<Element, int>(items.Length, ReferenceEqualityComparer.Instance);
        for (var i = 0; i < items.Length; i++) _index.Add(items[i], i);
    }

    /// <summary>Each in-flow item's grid area, by its index among the in-flow items in tree order.</summary>
    internal GridArea[] Areas { get; }

    /// <summary>The index of <paramref name="item"/> among the in-flow items, or <c>-1</c> for an out-of-flow child.</summary>
    internal int IndexOf(Element item) => _index.TryGetValue(item, out var index) ? index : -1;

    /// <summary>Whether the rows have been sized in this query.</summary>
    internal bool HasRows => Used is not null;

    /// <summary>The rows with what authored heights add to the items, which places them.</summary>
    internal GridRows Used { get; private set; } = null!;

    /// <summary>The rows without any authored height, which the container's intrinsic count takes.</summary>
    internal GridRows Intrinsic { get; private set; } = null!;

    /// <summary>The flat rows an out-of-flow child starts at, below the grid's rows.</summary>
    internal int OutOfFlowStart(Element child)
    {
        for (var i = 0; i < _outOfFlow.Length; i++)
        {
            if (ReferenceEquals(_outOfFlow[i], child)) return Used.OutOfFlowStarts[i];
        }

        return Used.InFlow;
    }

    /// <summary>How many flat rows <paramref name="area"/> spans.</summary>
    internal int AreaRows(GridArea area)
    {
        var rows = 0L;
        for (var row = area.Row; row < area.Row + area.RowSpan; row++) rows += Used.Heights[row];
        return Clamp(rows);
    }

    private static int Clamp(long rows) => (int) Math.Min(int.MaxValue / 2, rows);

    /// <summary>Sizes the rows, twice when <paramref name="intrinsicOf"/> says that an item takes fewer rows without authored heights.</summary>
    internal void SizeRows(Func<Element, int> usedOf, Func<Element, int>? intrinsicOf, Action step)
    {
        Used = SizeRows(usedOf, step);
        Intrinsic = intrinsicOf is null ? Used : SizeRows(intrinsicOf, step);
    }

    /// <summary>
    /// Sizes the rows from the items' own rows: a row is as tall as its tallest single-row item, and an item spanning
    /// rows that are together shorter than it grows the last of them (smallest spans first, as §12.5's track sizing
    /// does), so a sidebar spanning a header row and a content row leaves the header row its own height.
    /// </summary>
    private GridRows SizeRows(Func<Element, int> rowsOf, Action step)
    {
        var heights = new long[_rows];
        var spanning = new List<int>();
        for (var i = 0; i < _items.Length; i++)
        {
            step();
            var area = Areas[i];
            if (area.RowSpan == 1)
            {
                heights[area.Row] = Math.Max(heights[area.Row], rowsOf(_items[i]));
            }
            else
            {
                spanning.Add(i);
            }
        }

        // Stable: equal spans keep tree order.
        spanning.Sort((left, right) => Areas[left].RowSpan != Areas[right].RowSpan
            ? Areas[left].RowSpan.CompareTo(Areas[right].RowSpan) : left.CompareTo(right));
        foreach (var i in spanning)
        {
            var area = Areas[i];
            var sum = 0L;
            for (var row = area.Row; row < area.Row + area.RowSpan; row++)
            {
                step();
                sum += heights[row];
            }

            var need = rowsOf(_items[i]);
            if (need > sum) heights[area.Row + area.RowSpan - 1] += need - sum;
        }

        var total = 0L;
        foreach (var height in heights) total += height;
        var inFlow = Clamp(total);
        var outOfFlow = new int[_outOfFlow.Length];
        for (var i = 0; i < _outOfFlow.Length; i++)
        {
            step();
            outOfFlow[i] = Clamp(total);
            total += rowsOf(_outOfFlow[i]);
        }

        return new GridRows(Array.ConvertAll(heights, Clamp), outOfFlow, inFlow, Clamp(total));
    }

    /// <summary>
    /// The horizontal extent of <paramref name="area"/> in a content box <paramref name="available"/> wide: its
    /// offset from the content box's left edge, past the tracks and gaps before it (from the right edge when the
    /// container is right-to-left), and its width, the tracks it spans and the gaps between them.
    /// </summary>
    internal (double Offset, double Width) ColumnExtent(GridArea area, double available)
    {
        if (_tracks is null)
        {
            _tracks = Dom.Views.ResolvedValueText.ColumnTracks(_columnTemplate, available, _columnGap, out _gap)
                ?? Enumerable.Repeat(available / _columns, _columns).ToArray();
        }

        var offset = 0d;
        for (var i = 0; i < area.Column; i++) offset += _tracks[i] + _gap;
        var width = _gap * (area.ColumnSpan - 1);
        for (var i = area.Column; i < area.Column + area.ColumnSpan; i++) width += _tracks[i];
        width = Math.Min(width, available);
        return (_rightToLeft ? available - offset - width : offset, width);
    }

    /// <summary>
    /// Places <paramref name="items"/> (https://drafts.csswg.org/css-grid-2/#auto-placement-algo, row flow, sparse):
    /// first the items with a definite position in both axes, then those locked to a row, then the rest in order
    /// behind the auto-placement cursor. <see langword="null"/> when a page's lines would need more rows than the
    /// model allocates.
    /// </summary>
    internal static GridPlacement? Place(Element[] items, ItemLines[] lines, Element[] outOfFlow, int columns, int explicitRows,
        string columnTemplate, string columnGap, bool rightToLeft, Action step)
    {
        var count = items.Length;
        var rowStarts = new int?[count];
        var rowSpans = new int[count];
        var columnStarts = new int?[count];
        var columnSpans = new int[count];
        var rowShift = 0;
        for (var i = 0; i < count; i++)
        {
            step();
            (rowStarts[i], rowSpans[i]) = Resolve(lines[i].RowStart, lines[i].RowEnd, explicitRows);
            (columnStarts[i], columnSpans[i]) = Resolve(lines[i].ColumnStart, lines[i].ColumnEnd, columns);

            // Implicit columns are not modelled: an area past the explicit grid is moved back into it.
            columnSpans[i] = Math.Min(columnSpans[i], columns);
            if (columnStarts[i] is { } column) columnStarts[i] = Math.Clamp(column, 0, columns - columnSpans[i]);

            // Implicit rows before the explicit grid (a negative line past its start) shift every row down.
            if (rowStarts[i] is { } row && row < -rowShift) rowShift = -row;
        }

        var occupied = new List<bool[]>();
        var areas = new GridArea[count];
        var placed = new bool[count];

        // §8.5 step 1: anything not auto-positioned.
        for (var i = 0; i < count; i++)
        {
            step();
            if (rowStarts[i] is { } row && columnStarts[i] is { } column)
            {
                if (!Occupy(i, row + rowShift, column)) return null;
            }
        }

        // Step 2: items locked to a row, each past the ones this step already put in that row.
        var rowCursors = new Dictionary<int, int>();
        for (var i = 0; i < count; i++)
        {
            step();
            if (rowStarts[i] is not { } start || columnStarts[i] is not null) continue;
            var row = start + rowShift;
            var column = rowCursors.TryGetValue(row, out var past) ? past : 0;
            while (column + columnSpans[i] <= columns && !Fits(row, rowSpans[i], column, columnSpans[i])) column++;

            // No room left in the explicit columns, where a browser would add an implicit one: overlap the last.
            column = Math.Min(column, columns - columnSpans[i]);
            if (!Occupy(i, row, column)) return null;
            rowCursors[row] = column + columnSpans[i];
        }

        // Step 4: the rest, behind the cursor.
        var cursorRow = 0;
        var cursorColumn = 0;
        for (var i = 0; i < count; i++)
        {
            step();
            if (placed[i]) continue;
            if (columnStarts[i] is { } column)
            {
                if (column < cursorColumn) cursorRow++;
                cursorColumn = column;
                while (!Fits(cursorRow, rowSpans[i], column, columnSpans[i]))
                {
                    step();
                    cursorRow++;
                }
            }
            else
            {
                while (true)
                {
                    step();
                    if (cursorColumn + columnSpans[i] > columns)
                    {
                        cursorRow++;
                        cursorColumn = 0;
                    }
                    else if (Fits(cursorRow, rowSpans[i], cursorColumn, columnSpans[i]))
                    {
                        break;
                    }
                    else
                    {
                        cursorColumn++;
                    }
                }
            }

            if (!Occupy(i, cursorRow, cursorColumn)) return null;
        }

        return new GridPlacement(items, areas, outOfFlow, columns, occupied.Count, columnTemplate, columnGap, rightToLeft);

        bool Fits(int row, int rowSpan, int column, int columnSpan)
        {
            for (var r = row; r < row + rowSpan && r < occupied.Count; r++)
            {
                step();
                for (var c = column; c < column + columnSpan; c++)
                {
                    if (occupied[r][c]) return false;
                }
            }

            return true;
        }

        bool Occupy(int item, int row, int column)
        {
            var end = row + rowSpans[item];
            if (end > RowLimit) return false;
            while (occupied.Count < end)
            {
                step();
                occupied.Add(new bool[columns]);
            }

            for (var r = row; r < end; r++)
            {
                for (var c = column; c < column + columnSpans[item]; c++) occupied[r][c] = true;
            }

            areas[item] = new GridArea(row, rowSpans[item], column, columnSpans[item]);
            placed[item] = true;
            return true;
        }
    }

    /// <summary>
    /// One axis of https://drafts.csswg.org/css-grid-2/#line-placement and its conflict handling (§8.3.1): the
    /// start line, 0-based and possibly before the explicit grid, or <see langword="null"/> for an automatic
    /// position, and the span. A negative line counts back from the end of the <paramref name="tracks"/>-track
    /// explicit grid, so <c>1 / -1</c> spans all of it.
    /// </summary>
    private static (int? Start, int Span) Resolve(GridLine start, GridLine end, int tracks)
    {
        int Index(int line) => line > 0 ? line - 1 : tracks + 1 + line;

        if (start.Kind == GridLineKind.Line && end.Kind == GridLineKind.Line)
        {
            var (from, to) = (Index(start.Value), Index(end.Value));
            if (from > to) (from, to) = (to, from);
            return (from, Math.Max(1, to - from));
        }

        if (start.Kind == GridLineKind.Line)
        {
            return (Index(start.Value), end.Kind == GridLineKind.Span ? end.Value : 1);
        }

        if (end.Kind == GridLineKind.Line)
        {
            var span = start.Kind == GridLineKind.Span ? start.Value : 1;
            return (Index(end.Value) - span, span);
        }

        // Two spans: the end one is dropped.
        return (null, start.Kind == GridLineKind.Span ? start.Value : end.Kind == GridLineKind.Span ? end.Value : 1);
    }

    /// <summary>
    /// The four lines of an item from its placement properties. A browser expands <c>grid-area</c>, <c>grid-row</c>
    /// and <c>grid-column</c> into the longhands, so for each line the declaration that wins the cascade among the
    /// longhand and the two shorthands covering it decides; the catalog keeps the shorthands as authored (with any
    /// <c>var()</c> substituted), so the winners are compared and the shorthands split here. A part a shorthand leaves
    /// out is <c>auto</c>, or the same name, which this model does not resolve either.
    /// </summary>
    internal static ItemLines LinesOf(NativeCssComputedStyle style)
    {
        var area = Authored(style, "grid-area");
        var row = Authored(style, "grid-row");
        var column = Authored(style, "grid-column");
        return new ItemLines(
            Edge(style, Authored(style, "grid-row-start"), row, 0, area, 0),
            Edge(style, Authored(style, "grid-row-end"), row, 1, area, 2),
            Edge(style, Authored(style, "grid-column-start"), column, 0, area, 1),
            Edge(style, Authored(style, "grid-column-end"), column, 1, area, 3));

        // Any declaration that won on the item competes: initial, unset, inherit and a var() invalid at computed-value
        // time too, whose text ("" when initial) is auto, so a more specific reset beats a less specific line.
        static NativeCssProperty? Authored(NativeCssComputedStyle style, string name)
            => style.GetNormalizedProperty(name) is { Source: not null } property ? property : null;

        // One line: the longhand, or its part of the shorthand or of grid-area, whichever declaration wins.
        static GridLine Edge(NativeCssComputedStyle style, NativeCssProperty? longhand,
            NativeCssProperty? shorthand, int shorthandPart, NativeCssProperty? area, int areaPart)
        {
            var winner = longhand;
            var part = 0;
            if (shorthand is not null && (winner is null || style.CompareWinners(shorthand, winner) > 0))
            {
                (winner, part) = (shorthand, shorthandPart);
            }

            if (area is not null && (winner is null || style.CompareWinners(area, winner) > 0))
            {
                (winner, part) = (area, areaPart);
            }

            if (winner is null) return default;
            var parts = winner.Text.Split('/');
            return part < parts.Length ? Line(parts[part].Trim()) : default;
        }
    }

    /// <summary>
    /// A <c>&lt;grid-line&gt;</c> (https://drafts.csswg.org/css-grid-2/#typedef-grid-row-start-grid-line): a line
    /// number, <c>span</c> and a count, or <c>auto</c>. A name, alone or beside a number, is <c>auto</c> here: named
    /// lines and areas are not resolved.
    /// </summary>
    private static GridLine Line(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return default;
        var span = false;
        int? number = null;
        var named = false;
        foreach (var token in text.Split((char[]?) null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.Equals("span", StringComparison.OrdinalIgnoreCase)) span = true;
            else if (int.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value)) number = value;
            else named = true;
        }

        if (span)
        {
            // "span <name>" spans one track: the name is not resolved.
            return number switch
            {
                null => new GridLine(GridLineKind.Span, 1),
                > 0 => new GridLine(GridLineKind.Span, Math.Min(number.Value, LineLimit)),
                _ => default,
            };
        }

        return number is { } line && line != 0 && !named
            ? new GridLine(GridLineKind.Line, Math.Clamp(line, -LineLimit, LineLimit))
            : default;
    }

    /// <summary>
    /// How many tracks a track list declares (https://drafts.csswg.org/css-grid-2/#track-sizing), whatever their
    /// sizes: line names are skipped and an integer <c>repeat()</c> multiplies its tracks; an <c>auto-fill</c> or
    /// <c>auto-fit</c> repeat counts once. <c>none</c>, or a list it cannot read, declares none. Only negative row
    /// lines need it.
    /// </summary>
    internal static int TrackCount(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Trim().Equals("none", StringComparison.OrdinalIgnoreCase)) return 0;
        return Math.Min(LineLimit, Count(text.AsSpan()));

        static int Count(ReadOnlySpan<char> list)
        {
            var count = 0;
            var i = 0;
            while (i < list.Length)
            {
                if (char.IsWhiteSpace(list[i]))
                {
                    i++;
                    continue;
                }

                var start = i;
                var depth = 0;
                for (; i < list.Length && (depth > 0 || !char.IsWhiteSpace(list[i])); i++)
                {
                    if (list[i] is '(' or '[') depth++;
                    else if (list[i] is ')' or ']') depth = Math.Max(0, depth - 1);
                }

                var token = list[start..i];
                if (token[0] == '[') continue;
                if (token.StartsWith("repeat(", StringComparison.OrdinalIgnoreCase) && token[^1] == ')')
                {
                    var arguments = token[7..^1];
                    var comma = arguments.IndexOf(',');
                    if (comma < 0) return count;
                    var repeat = int.TryParse(arguments[..comma].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var times)
                        ? Math.Clamp(times, 1, LineLimit) : 1;
                    count += repeat * Count(arguments[(comma + 1)..]);
                }
                else
                {
                    count++;
                }

                if (count > LineLimit) return count;
            }

            return count;
        }
    }
}

/// <summary>A grid area in 0-based tracks: its first row and column, and how many of each it spans.</summary>
internal readonly record struct GridArea(int Row, int RowSpan, int Column, int ColumnSpan);

/// <summary>The sizes of a grid's rows, in flat rows.</summary>
/// <param name="Heights">How many each grid row takes.</param>
/// <param name="OutOfFlowStarts">Where each out-of-flow child starts, from the content box's top.</param>
/// <param name="InFlow">How many the grid's own rows take together, where its out-of-flow children start.</param>
/// <param name="Content">How many its content takes: its rows, then its out-of-flow children, stacked.</param>
internal sealed record GridRows(int[] Heights, int[] OutOfFlowStarts, int InFlow, int Content);

internal enum GridLineKind : byte { Auto, Line, Span }

/// <summary>One placement property's value: <c>auto</c>, a line number (negative counts from the end), or a span.</summary>
internal readonly record struct GridLine(GridLineKind Kind, int Value);

/// <summary>An item's four placement properties, resolved to lines.</summary>
internal readonly record struct ItemLines(GridLine RowStart, GridLine RowEnd, GridLine ColumnStart, GridLine ColumnEnd);
