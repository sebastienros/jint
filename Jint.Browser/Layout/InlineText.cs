using Jint.HtmlParser;

namespace Jint.Browser.Layout;

/// <summary>
/// The text one box lays out itself (CSS 2 §9.2.1): what a <see cref="TextMeasurer"/> is asked about.
/// </summary>
/// <param name="Paragraphs">
/// The text a line break does not divide: a <c>&lt;br&gt;</c>, a block-level child, or in a flex or grid container an item
/// ends one. Text that collapses to nothing is not among them.
/// </param>
/// <param name="OnlyInline">Whether the box holds nothing in flow but text and inline boxes.</param>
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
internal readonly record struct InlineText(TextParagraph[] Paragraphs, bool OnlyInline)
{
    internal bool IsEmpty => Paragraphs.Length == 0;

    // What is inside these is a fallback, a value or a list the user opens, not text of the box. A button draws its content.
    internal static bool IsDrawnWithoutText(Element element) => element.NamespaceUri == Namespaces.Svg
        || FlatLayout.SizeQuery.IsReplacedOrControl(element) && element.LocalName != "button";

    /// <summary>
    /// Whether nothing is left of <paramref name="run"/> at either end of a line
    /// (https://drafts.csswg.org/css-text-3/#white-space-phase-2): <c>pre-line</c> keeps its line breaks. A value without a
    /// name of its own starts with its <c>white-space-collapse</c>, such as <c>preserve-breaks nowrap</c>.
    /// </summary>
    internal static bool Collapses(TextRun run)
    {
        var whiteSpace = run.Style.WhiteSpace;
        if (whiteSpace is "pre" or "pre-wrap" || Starts("break-spaces") || Starts("preserve-spaces"))
        {
            return false;
        }

        return run.Text.AsSpan().IndexOfAnyExcept(whiteSpace == "pre-line" || Starts("preserve-breaks") ? " \t" : " \t\r\n") < 0;

        bool Starts(string collapse) => whiteSpace.StartsWith(collapse, StringComparison.Ordinal);
    }
}

/// <summary>Runs that are laid out together, compared by value: equal text in equal styles has one size.</summary>
internal sealed class TextParagraph : IEquatable<TextParagraph>
{
    private readonly TextRun[] _runs;
    private readonly int _hash;

    internal TextParagraph(TextRun[] runs)
    {
        _runs = runs;
        var hash = new HashCode();
        foreach (var run in runs)
        {
            hash.Add(run);
            Length += run.Text.Length;
        }

        _hash = hash.ToHashCode();
    }

    internal ReadOnlySpan<TextRun> Runs => _runs;

    /// <summary>The characters of all runs.</summary>
    internal long Length { get; }

    public bool Equals(TextParagraph? other)
        => ReferenceEquals(this, other) || other is not null && _hash == other._hash && Runs.SequenceEqual(other.Runs);

    public override bool Equals(object? obj) => Equals(obj as TextParagraph);

    public override int GetHashCode() => _hash;
}
