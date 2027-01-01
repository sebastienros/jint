using System.Globalization;
using Jint.Browser.Dom.Views;
using Jint.Browser.Runtime;

namespace Jint.Browser.Layout;

/// <summary>
/// The one place that calls a host's <see cref="TextMeasurer"/>: it checks what comes back and keeps it for the document. A
/// page without a measurer has none.
/// </summary>
internal sealed class PageText(TextMeasurer measurer, PageRuntime runtime)
{
    // Emptied when full. Every read of geometry is a new query while a measurer is set, and it asks about all text above
    // the box, so what a document shows has to fit.
    internal const int MaxEntries = 4096;
    internal const int MaxCharacters = 4_000_000;

    // As many rows as FlatLayout.DefiniteRows allows a box.
    private const double MaxHeight = int.MaxValue / 2 * FlatLayout.RowHeight;

    [ThreadStatic]
    private static Page? _measuring;

    private readonly Dictionary<(TextParagraph Paragraph, double Available), TextSize> _sizes = new();
    private long _characters;

    /// <summary>How many answers are kept.</summary>
    internal int Count => _sizes.Count;

    /// <summary>
    /// The page whose measurer runs on this thread, if one does. The page cannot go on before the measurer returns, so a call
    /// that waits for the page would never end.
    /// </summary>
    internal static Page? Measuring => _measuring;

    /// <summary>What a call into <see cref="Measuring"/> fails with.</summary>
    internal static InvalidOperationException CalledBack()
        => new("A text measurer cannot call the page it measures for, or close its context or browser: the page waits for the measurer.");

    /// <summary>The size of <paramref name="paragraph"/> wrapped at <paramref name="available"/>, asked for once.</summary>
    internal TextSize SizeOf(TextParagraph paragraph, double available)
    {
        if (_sizes.TryGetValue((paragraph, available), out var size))
        {
            return size;
        }

        size = Ask(paragraph, available);
        if (_sizes.Count >= MaxEntries || _characters + paragraph.Length > MaxCharacters)
        {
            _sizes.Clear();
            _characters = 0;
        }

        if (paragraph.Length <= MaxCharacters)
        {
            _sizes.Add((paragraph, available), size);
            _characters += paragraph.Length;
        }

        return size;
    }

    private TextSize Ask(TextParagraph paragraph, double available)
    {
        // The call cannot be interrupted, and a query's own checkpoint checks fully on every 256th step only.
        runtime.Engine.Constraints.Check();
        TextSize size;
        _measuring = runtime.Page;
        try
        {
            size = measurer.Measure(paragraph.Runs, available);
        }
        catch (Exception exception)
        {
            // Unwrapped, a script could catch an ArgumentException or a NotSupportedException (DomFailures.Guard), and a
            // TimeoutException would read as the budget of the page.
            throw new InvalidOperationException($"The text measurer {measurer.GetType()} failed: {exception.Message}", exception);
        }
        finally
        {
            _measuring = null;
        }

        runtime.Engine.Constraints.Check();
        if (!IsSize(size.Width) || !IsSize(size.Height))
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture,
                $"The text measurer {measurer.GetType()} answered {size.Width} x {size.Height}. A size must be finite and not negative."));
        }

        return new(Math.Min(size.Width, ResolvedLengths.MaxPixels), Math.Min(size.Height, MaxHeight));

        static bool IsSize(double value) => double.IsFinite(value) && value >= 0;
    }
}
