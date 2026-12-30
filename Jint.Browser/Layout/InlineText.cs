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

    // https://html.spec.whatwg.org/multipage/rendering.html#replaced-elements and #form-controls: an element whose
    // rendering is not made of its children's text. What is inside is a fallback, a value or a list the user opens.
    internal static bool IsDrawnWithoutText(Element element) => element.NamespaceUri == Namespaces.Svg
        || element is
        {
            NamespaceUri: Namespaces.Html,
            LocalName: "img" or "iframe" or "video" or "audio" or "canvas" or "embed" or "object"
                or "input" or "select" or "textarea" or "meter" or "progress"
        };

    /// <summary>Whether <paramref name="element"/> is never an inline box, whatever its <c>display</c>.</summary>
    internal static bool IsReplacedOrControl(Element element)
        => IsDrawnWithoutText(element) || element is { NamespaceUri: Namespaces.Html, LocalName: "button" };

    /// <summary>
    /// Whether nothing is left of <paramref name="text"/> under <paramref name="whiteSpace"/>
    /// (https://drafts.csswg.org/css-text-3/#white-space-phase-1): <c>pre-line</c> keeps its line breaks.
    /// </summary>
    internal static bool Collapses(string text, string whiteSpace)
        => whiteSpace is not ("pre" or "pre-wrap" or "break-spaces")
            && text.AsSpan().IndexOfAnyExcept(whiteSpace == "pre-line" ? " \t" : " \t\r\n") < 0;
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
        }

        _hash = hash.ToHashCode();
    }

    internal ReadOnlySpan<TextRun> Runs => _runs;

    public bool Equals(TextParagraph? other)
        => ReferenceEquals(this, other) || other is not null && _hash == other._hash && Runs.SequenceEqual(other.Runs);

    public override bool Equals(object? obj) => Equals(obj as TextParagraph);

    public override int GetHashCode() => _hash;
}
