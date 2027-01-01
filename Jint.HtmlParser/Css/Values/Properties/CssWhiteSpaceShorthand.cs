namespace Jint.HtmlParser.Css.Values.Properties;

// CSS Text 4 §3 (https://drafts.csswg.org/css-text-4/#white-space-property): normal | pre | pre-wrap | pre-line |
// <'white-space-collapse'> || <'text-wrap-mode'>. Its white-space-trim is left out: no browser implements it, and the
// catalog does not know the longhand.
internal static class CssWhiteSpaceShorthand
{
    internal static readonly string[] Longhands = ["white-space-collapse", "text-wrap-mode"];

    private const string Collapse = "collapse";
    private const string Wrap = "wrap";

    private static readonly (string Name, string Collapse, string Wrap)[] Named =
    [
        ("normal", Collapse, Wrap),
        ("pre", "preserve", "nowrap"),
        ("pre-wrap", "preserve", Wrap),
        ("pre-line", "preserve-breaks", Wrap),
    ];

    /// <summary>The longhand values in registry order, or null when the lowercase keywords are not a valid value.</summary>
    internal static string[]? Expand(IReadOnlyList<string> keywords)
    {
        if (keywords.Count == 1)
        {
            foreach (var (name, collapse, wrap) in Named)
            {
                if (name == keywords[0]) return [collapse, wrap];
            }
        }

        string? collapsing = null;
        string? wrapping = null;
        foreach (var keyword in keywords)
        {
            if (collapsing is null && IsCollapse(keyword)) collapsing = keyword;
            else if (wrapping is null && IsWrapMode(keyword)) wrapping = keyword;
            else return null;
        }

        return [collapsing ?? Collapse, wrapping ?? Wrap];
    }

    /// <summary>The shortest text that expands back to these values: a name when they have one.</summary>
    internal static string Serialize(string[] values)
    {
        foreach (var (name, collapse, wrap) in Named)
        {
            if (values[0] == collapse && values[1] == wrap) return name;
        }

        return values[1] == Wrap ? values[0] : values[0] == Collapse ? values[1] : values[0] + " " + values[1];
    }

    internal static bool IsCollapse(string? keyword)
        => keyword is Collapse or "preserve" or "preserve-breaks" or "preserve-spaces" or "break-spaces" or "discard";

    internal static bool IsWrapMode(string? keyword) => keyword is Wrap or "nowrap";
}
