using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Jint.Native.Intl.Data;
using Jint.Native.Object;
using Jint.Runtime;

namespace Jint.Native.Intl;

/// <summary>
/// https://tc39.es/ecma402/#listformat-objects
/// Represents an Intl.ListFormat instance for locale-aware list formatting.
/// </summary>
internal sealed class JsListFormat : ObjectInstance
{
    private readonly ListTemplates _templates;

    internal JsListFormat(
        Engine engine,
        ObjectInstance prototype,
        string locale,
        string type,
        string style,
        CultureInfo cultureInfo) : base(engine)
    {
        _prototype = prototype;
        Locale = locale;
        ListType = type;
        Style = style;
        CultureInfo = cultureInfo;

        // [[Templates]]: the provider's patterns, or CLDR's where it has none. The type and the style are the
        // constructor's validated options, so CLDR has patterns for them.
        var intl = engine.Options.Intl;
        var patterns = intl.CldrProvider.GetListPatterns(locale, type, style)
                       ?? intl.LocaleData.ListPatterns.GetLocale(locale).GetPatterns(type, style)!;
        _templates = new ListTemplates(patterns, locale);
    }

    /// <summary>
    /// The locale used for formatting.
    /// </summary>
    internal string Locale { get; }

    /// <summary>
    /// The type of list: "conjunction" (and), "disjunction" (or), or "unit".
    /// </summary>
    internal string ListType { get; }

    /// <summary>
    /// The style: "long", "short", or "narrow".
    /// </summary>
    internal string Style { get; }

    /// <summary>
    /// The .NET CultureInfo for locale-specific formatting.
    /// </summary>
    internal CultureInfo CultureInfo { get; }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-formatlist
    /// </summary>
    internal string Format(string[] list)
    {
        if (list.Length < 2)
        {
            return list.Length == 0 ? "" : list[0];
        }

        var parts = CreatePartsFromList(list);
        var result = new ValueStringBuilder();
        foreach (var part in parts)
        {
            result.Append(part.Value);
        }

        return result.ToString();
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-formatlisttoparts
    /// </summary>
    internal JsArray FormatToParts(Realm realm, string[] list)
    {
        var parts = CreatePartsFromList(list);
        var result = new JsArray(realm.Intrinsics.Array, (uint) parts.Count);
        var objectPrototype = realm.Intrinsics.Object.PrototypeObject;
        for (var i = 0; i < parts.Count; i++)
        {
            var part = OrdinaryObjectCreate(_engine, objectPrototype);
            part.CreateDataPropertyOrThrow("type", parts[i].IsElement ? "element" : "literal");
            part.CreateDataPropertyOrThrow("value", parts[i].Value);
            result.SetIndexValue((uint) i, part, updateLength: false);
        }

        result.SetLength((uint) parts.Count);
        return result;
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-createpartsfromlist
    /// The specification nests the patterns from the end: the end pattern joins the last two elements, and each pattern
    /// before it joins an element (its <c>{0}</c>) to the parts of everything after it (its <c>{1}</c>). So the parts are
    /// what each pattern writes before its <c>{1}</c>, first to last, then the last element, then what each writes after
    /// its <c>{1}</c>, last to first - one pass, where nesting the lists would copy them once per element.
    /// </summary>
    internal List<ListPart> CreatePartsFromList(string[] list)
    {
        var size = list.Length;
        var parts = new List<ListPart>(2 * size + 1);
        if (size == 0)
        {
            return parts;
        }

        var last = list[size - 1];
        if (size == 1)
        {
            parts.Add(new ListPart(IsElement: true, last));
            return parts;
        }

        // The index into [[Templates]] is chosen by the element after the pattern, as ICU chooses Spanish's and Hebrew's
        // conjunctions: only the pair and the end pattern are ever followed by a single element.
        var templates = _templates;
        var end = size == 2 ? templates.PairBefore(last) : templates.EndBefore(last);
        for (var i = 0; i < size - 1; i++)
        {
            PatternAt(i).AppendBefore(parts, list[i]);
        }

        parts.Add(new ListPart(IsElement: true, last));
        for (var i = size - 2; i >= 0; i--)
        {
            PatternAt(i).AppendAfter(parts, list[i]);
        }

        return parts;

        ListTemplate PatternAt(int i) => i == size - 2 ? end : i == 0 ? templates.Start : templates.Middle;
    }

    /// <summary>A record of CreatePartsFromList's result: an element, or the literal text of a pattern.</summary>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct ListPart(bool IsElement, string Value);

    /// <summary>
    /// One pattern, split around its placeholders: <c>Before {x} Between {y} After</c>, where <c>{x}</c> is <c>{0}</c>,
    /// the element the pattern joins, unless <see cref="HeadLast"/> says the pattern writes <c>{1}</c> first.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct ListTemplate(string Before, string Between, string After, bool HeadLast)
    {
        private static readonly ListTemplate _commaFallback = Parse("{0}, {1}");

        /// <summary>
        /// Splits <paramref name="pattern"/> at <c>{0}</c> and <c>{1}</c>. CLDR's patterns each place both once; a
        /// provider's pattern that does not is joined with a comma, as the formatter always joined one.
        /// </summary>
        internal static ListTemplate Parse(string pattern)
        {
            var head = pattern.IndexOf("{0}", StringComparison.Ordinal);
            var rest = pattern.IndexOf("{1}", StringComparison.Ordinal);
            if (head < 0
                || rest < 0
                || pattern.IndexOf("{0}", head + 3, StringComparison.Ordinal) >= 0
                || pattern.IndexOf("{1}", rest + 3, StringComparison.Ordinal) >= 0)
            {
                return _commaFallback;
            }

            var first = System.Math.Min(head, rest);
            var second = System.Math.Max(head, rest);
            return new ListTemplate(
                pattern.Substring(0, first),
                pattern.Substring(first + 3, second - first - 3),
                pattern.Substring(second + 3),
                HeadLast: rest < head);
        }

        /// <summary>Appends what the pattern writes before its <c>{1}</c>, with <paramref name="head"/> as its <c>{0}</c>.</summary>
        internal void AppendBefore(List<ListPart> parts, string head)
        {
            AppendLiteral(parts, Before);
            if (!HeadLast)
            {
                parts.Add(new ListPart(IsElement: true, head));
                AppendLiteral(parts, Between);
            }
        }

        /// <summary>Appends what the pattern writes after its <c>{1}</c>, with <paramref name="head"/> as its <c>{0}</c>.</summary>
        internal void AppendAfter(List<ListPart> parts, string head)
        {
            if (HeadLast)
            {
                AppendLiteral(parts, Between);
                parts.Add(new ListPart(IsElement: true, head));
            }

            AppendLiteral(parts, After);
        }

        // https://tc39.es/ecma402/#sec-partitionpattern appends a literal only where there is text.
        private static void AppendLiteral(List<ListPart> parts, string literal)
        {
            if (literal.Length > 0)
            {
                parts.Add(new ListPart(IsElement: false, literal));
            }
        }
    }

    /// <summary>
    /// A formatter's [[Templates]]: its four patterns, and the pair and end patterns ICU's ListFormatter writes instead
    /// before some elements - Spanish "e" for "y" and "u" for "o", Hebrew "ו-" for "ו" (icu4c listformatter.cpp,
    /// <c>createPatternHandler</c>). ICU replaces a pattern only where it is exactly CLDR's, so a provider's other
    /// patterns are written as they are.
    /// </summary>
    private sealed class ListTemplates
    {
        private readonly ListTemplate _pair;
        private readonly ListTemplate _end;

        // Set once, by the constructor's Contextual.
        private ListTemplate _pairBeforeMatch;
        private ListTemplate _endBeforeMatch;
        private Func<string, bool>? _matches;

        internal ListTemplates(ListPatterns patterns, string locale)
        {
            Start = ListTemplate.Parse(patterns.Start);
            Middle = ListTemplate.Parse(patterns.Middle);
            _pair = ListTemplate.Parse(patterns.Two);
            _end = ListTemplate.Parse(patterns.End);
            _pairBeforeMatch = _pair;
            _endBeforeMatch = _end;

            var dash = locale.IndexOf('-');
            var language = dash < 0 ? locale : locale.Substring(0, dash);
            if (string.Equals(language, "es", StringComparison.Ordinal))
            {
                // "y" becomes "e" where either pattern is "y"; failing that, "o" becomes "u".
                if (!Contextual(patterns, "{0} y {1}", "{0} e {1}", StartsLikeI))
                {
                    Contextual(patterns, "{0} o {1}", "{0} u {1}", StartsLikeO);
                }
            }
            else if (language is "he" or "iw")
            {
                Contextual(patterns, "{0} ו{1}", "{0} ו-{1}", DoesNotStartHebrew);
            }
        }

        internal ListTemplate Start { get; }

        internal ListTemplate Middle { get; }

        /// <summary>The pattern of a list of two, whose second element is <paramref name="next"/>.</summary>
        internal ListTemplate PairBefore(string next) => _matches?.Invoke(next) == true ? _pairBeforeMatch : _pair;

        /// <summary>The pattern that joins the last two elements of a longer list, the last being <paramref name="next"/>.</summary>
        internal ListTemplate EndBefore(string next) => _matches?.Invoke(next) == true ? _endBeforeMatch : _end;

        private bool Contextual(ListPatterns patterns, string pattern, string replacement, Func<string, bool> matches)
        {
            var pairMatches = string.Equals(patterns.Two, pattern, StringComparison.Ordinal);
            var endMatches = string.Equals(patterns.End, pattern, StringComparison.Ordinal);
            if (!pairMatches && !endMatches)
            {
                return false;
            }

            var template = ListTemplate.Parse(replacement);
            if (pairMatches)
            {
                _pairBeforeMatch = template;
            }

            if (endMatches)
            {
                _endBeforeMatch = template;
            }

            _matches = matches;
            return true;
        }
    }

    /// <summary>
    /// Whether Spanish writes "e" before <paramref name="text"/>: it starts with "i", or with "hi" but not "hia" or
    /// "hie", in either case (icu4c's <c>shouldChangeToE</c>).
    /// </summary>
    private static bool StartsLikeI(string text)
    {
        if (text.Length == 0)
        {
            return false;
        }

        if (text[0] is 'h' or 'H' && text.Length > 1 && (text[1] is 'i' or 'I'))
        {
            return text.Length == 2 || text[2] is not ('a' or 'A' or 'e' or 'E');
        }

        return text[0] is 'i' or 'I';
    }

    /// <summary>
    /// Whether Spanish writes "u" before <paramref name="text"/>: it starts with "o", "ho" or "8", in either case, or it
    /// is "11" or starts with "11 " (icu4c's <c>shouldChangeToU</c>).
    /// </summary>
    private static bool StartsLikeO(string text)
    {
        if (text.Length == 0)
        {
            return false;
        }

        if (text[0] is 'o' or 'O' or '8')
        {
            return true;
        }

        if (text[0] is 'h' or 'H' && text.Length > 1 && (text[1] is 'o' or 'O'))
        {
            return true;
        }

        return text.Length >= 2 && text[0] == '1' && text[1] == '1' && (text.Length == 2 || text[2] == ' ');
    }

    /// <summary>
    /// Whether Hebrew writes "ו-" before <paramref name="text"/>: its first character is not of the Hebrew script
    /// (icu4c's <c>shouldChangeToVavDash</c>); an empty element is not.
    /// </summary>
    private static bool DoesNotStartHebrew(string text) => text.Length > 0 && !IsHebrewScript(text[0]);

    /// <summary>
    /// Whether <paramref name="c"/> has Unicode 17's Script property Hebrew, which only Basic Multilingual Plane
    /// characters have (Scripts.txt).
    /// </summary>
    private static bool IsHebrewScript(char c)
    {
        return c switch
        {
            >= '֑' and <= 'ׇ' => true,
            >= 'א' and <= 'ת' => true,
            >= 'ׯ' and <= '״' => true,
            >= 'יִ' and <= 'ﭏ' => c is not ('﬷' or '﬽' or '﬿' or '﭂' or '﭅'),
            _ => false,
        };
    }
}
