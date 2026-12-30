using System.Globalization;
using Jint.HtmlParser.Css.Syntax;
using Item = Jint.HtmlParser.Css.Values.Properties.CssBoxShorthands.Item;

namespace Jint.HtmlParser.Css.Values.Properties;

// CSS Fonts 4 §2.7 (https://drafts.csswg.org/css-fonts-4/#font-prop): up to four order-free components, then the size
// with an optional line height, then the family list. The declarations, FontFaceSet and the canvas all read it here.
// Renderless: keywords are lowered, a size, a line height and the family list keep their declared text.
internal static class CssFontShorthand
{
    private const int Style = 0;
    private const int Variant = 1;
    private const int Weight = 2;
    private const int Stretch = 3;
    private const int Size = 4;
    private const int LineHeight = 5;
    private const int Family = 6;

    // The longhands the shorthand sets, in the order it serializes them, then those it only resets (§2.7). The
    // font-variant-* sub-properties are not in the catalog, and font-variant stands for them.
    internal static readonly string[] Longhands =
    [
        "font-style", "font-variant", "font-weight", "font-stretch", "font-size", "line-height", "font-family",
        "font-feature-settings", "font-kerning", "font-language-override", "font-optical-sizing", "font-size-adjust",
        "font-variation-settings"
    ];

    // font-size's medium is Chromium's 16px.
    internal static readonly string[] Initials =
        ["normal", "normal", "normal", "normal", "16px", "normal", "serif", "normal", "auto", "normal", "auto", "none", "normal"];

    /// <summary>The longhand values in registry order, or null when the text is not a valid value.</summary>
    internal static string[]? Expand(string text, CssValueWork work) => TryParse(text, work, out var values, out _) ? values : null;

    /// <summary>
    /// The values of <see cref="Longhands"/> and the names in the family list. A system font keyword names no family of
    /// the list. A headless user agent has no user preferences to take one from, so its longhands are the initial values
    /// (§2.7) but for the generic family of the platform's interface.
    /// </summary>
    internal static bool TryParse(string text, CssValueWork work, out string[] values, out string[] families)
    {
        values = [];
        families = [];
        if (CssBoxShorthands.Layers(text, work) is not { } lists) return false;
        var items = lists[0];
        var result = (string[]) Initials.Clone();
        if (lists.Count == 1 && items.Count == 1 && IsSystemFont(items[0].Keyword))
        {
            result[Family] = "system-ui";
            values = result;
            return true;
        }

        var index = 0;
        var set = 0;
        for (var count = 0; count < 4 && index < items.Count; count++)
        {
            work.Charge(1);
            var item = items[index];
            if (item.Keyword != "normal")
            {
                var component = ComponentOf(item, work);
                if (component < 0) break;
                if ((set & (1 << component)) != 0) return false;
                set |= 1 << component;
                result[component] = Canonical(item);
                // The angle of an oblique style follows it at once. A math function there is left to be the size.
                if (item.Keyword == "oblique" && index + 1 < items.Count && IsObliqueAngle(items[index + 1].Value, work))
                    result[component] += " " + Canonical(items[++index]);
            }
            index++;
        }

        if (index >= items.Count || !CssLayoutValues.AcceptsComponent("font-size", items[index].Value, work)) return false;
        result[Size] = Canonical(items[index++]);
        if (index < items.Count && items[index].IsSlash)
        {
            if (++index >= items.Count || !CssLayoutValues.AcceptsComponent("line-height", items[index].Value, work)) return false;
            result[LineHeight] = Canonical(items[index++]);
        }

        if (index >= items.Count) return false;
        var start = items[index].Value.Span.Start;
        lists[0] = items.GetRange(index, items.Count - index);
        var names = new string[lists.Count];
        for (var i = 0; i < names.Length; i++)
        {
            work.Charge(1);
            if (!CssFontFaceValues.TryFamilyName(lists[i].ConvertAll(static item => item.Value), out names[i])) return false;
        }

        work.Charge(text.Length - start);
        result[Family] = text[start..].Trim();
        values = result;
        families = names;
        return true;
    }

    /// <summary>
    /// The shortest text that expands back to these values, or empty when there is none: a longhand the shorthand only
    /// resets has another value than its initial one, or a variant or width is one that the shorthand cannot name.
    /// </summary>
    internal static string Serialize(string[] values, bool computed, CssValueWork work)
    {
        for (var i = Family + 1; i < values.Length; i++)
        {
            work.Charge(1);
            if (!Is(values[i], Initials[i])) return "";
        }

        if (!Is(values[Variant], "normal") && !Is(values[Variant], "small-caps")) return "";
        if (!Is(values[Stretch], "normal") && !IsWidth(values[Stretch].ToLowerInvariant())) return "";
        var parts = new List<string>(8);
        for (var i = Style; i <= Stretch; i++)
        {
            // 400 is what a normal weight computes to; a declared 400 stays.
            if (!Is(values[i], "normal") && !(computed && i == Weight && values[i] == "400")) parts.Add(values[i]);
        }

        parts.Add(values[Size]);
        if (!Is(values[LineHeight], "normal"))
        {
            parts.Add("/");
            parts.Add(values[LineHeight]);
        }

        parts.Add(values[Family]);
        return string.Join(' ', parts);
    }

    private static int ComponentOf(Item item, CssValueWork work) => item.Keyword switch
    {
        _ when IsStyle(item.Keyword) => Style,
        "small-caps" => Variant,
        _ when IsWidth(item.Keyword) => Stretch,
        _ when IsWeight(item.Value, work) => Weight,
        _ => -1,
    };

    // The four below are also what the grammar of the longhands asks (CssLayoutValues).

    // §2.2: bold | <number [1,1000]> | bolder | lighter. The shorthand and the longhand take normal on their own.
    internal static bool IsWeight(CssComponentValue item, CssValueWork work)
    {
        if (CssLayoutValues.Keyword(item) is "bold" or "bolder" or "lighter") return true;
        if (item.TokenKind != CssTokenKind.Number) return false;
        work.Charge(item.Token.NumberText.Length);
        return double.TryParse(item.Token.NumberText, NumberStyles.Float, CultureInfo.InvariantCulture, out var weight) &&
            weight is >= 1 and <= 1000;
    }

    // §2.4: the keywords of a style but normal. Not its left and right, which no browser implements.
    internal static bool IsStyle(string keyword) => keyword is "italic" or "oblique";

    // §2.4: <angle [-90deg,90deg]>.
    internal static bool IsObliqueAngle(CssComponentValue item, CssValueWork work)
    {
        if (item.TokenKind != CssTokenKind.Dimension) return false;
        work.Charge(item.Token.NumberText.Length);
        return CssTransformList.Angle(item.Token) is >= -90 and <= 90;
    }

    // §2.3, the keywords of CSS Fonts 3, which are the only widths the shorthand takes.
    internal static bool IsWidth(string keyword) => keyword is "ultra-condensed" or "extra-condensed" or "condensed" or
        "semi-condensed" or "semi-expanded" or "expanded" or "extra-expanded" or "ultra-expanded";

    private static bool IsSystemFont(string keyword) =>
        keyword is "caption" or "icon" or "menu" or "message-box" or "small-caption" or "status-bar";

    private static string Canonical(Item item) => item.Keyword.Length != 0 ? item.Keyword : CssText.WithLeadingZero(item.Text);

    private static bool Is(string text, string keyword) => CssAscii.EqualsIgnoreCase(text, keyword);
}
