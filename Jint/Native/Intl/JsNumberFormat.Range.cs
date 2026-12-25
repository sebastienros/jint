using System.Runtime.InteropServices;
using System.Text;

namespace Jint.Native.Intl;

/// <summary>One part of a formatted range: what https://tc39.es/ecma402/#sec-formatnumericrangetoparts reports.</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct NumberRangePart(string Type, string Value, string Source);

internal sealed partial class JsNumberFormat
{
    private const string StartRange = "startRange";
    private const string EndRange = "endRange";
    private const string Shared = "shared";

    /// <summary>https://tc39.es/ecma402/#sec-formatnumericrange</summary>
    internal string FormatRange(in IntlMathematicalValue start, in IntlMathematicalValue end)
    {
        var builder = new StringBuilder();
        foreach (var part in FormatRangeToParts(in start, in end))
        {
            builder.Append(part.Value);
        }

        return builder.ToString();
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-partitionnumberrangepattern with its last step,
    /// https://tc39.es/ecma402/#sec-collapsenumberrange, which leaves it to the implementation what of the two ends is written
    /// once. This is what ICU's <c>NumberRangeFormatter</c> does by default.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item>The name of a unit or a currency is written once, in the plural category of the range: <c>1–2 meters</c>.</item>
    /// <item>
    /// What else is around the digits, which is the sign, the currency's symbol, the percent sign and the abbreviation of
    /// compact notation, is written once if both ends have the same and it is longer than one character: <c>US$3–5</c>,
    /// <c>+$3–5</c> and <c>1–2 thousand</c>, but <c>$3 – $5</c> and <c>1K – 2K</c>.
    /// </item>
    /// <item>An exponent is written with each end: <c>1E3 – 2E3</c>.</item>
    /// <item>The separator has a space on both sides if the first end keeps anything beside its digits.</item>
    /// </list>
    /// </remarks>
    internal List<NumberRangePart> FormatRangeToParts(in IntlMathematicalValue start, in IntlMathematicalValue end)
    {
        var result = new List<NumberRangePart>();
        var first = RangeEndOf(in start);
        var last = RangeEndOf(in end);
        if (first.IsWrittenAs(in last))
        {
            var body = BodyOf(in start, out var sign);
            AddRangeParts(result, FinishParts(WritePattern(in body, sign with { ShowApproximately = true })), Shared);
            return result;
        }

        var name = Affixes.None;
        if (HasName)
        {
            name = NameAffixes.Of(Data.PluralRulesData.SelectRange(Locale, first.Category, last.Category));
            if (!name.HasNumber)
            {
                // Arabic has a word for two years, which a range that ends with two is not
                name = NameAffixes.Of("other");
            }
        }

        var isCollapsed = first.AffixLength > 1 && string.Equals(first.Affixes, last.Affixes, StringComparison.Ordinal);
        var isSpaced = first.HasExponent || (!isCollapsed && first.AffixLength > 0);

        AddRangeParts(result, name.BeforeNumber, Shared);
        AddRangeParts(result, FinishParts(first.Prefix), isCollapsed ? Shared : StartRange);
        AddRangeParts(result, FinishParts(first.Number), StartRange);
        if (!isCollapsed)
        {
            AddRangeParts(result, FinishParts(first.Suffix), StartRange);
        }

        AddRangePart(result, "literal", isSpaced ? Spaced(_rangeSeparator) : _rangeSeparator, Shared);

        if (!isCollapsed)
        {
            AddRangeParts(result, FinishParts(last.Prefix), EndRange);
        }

        AddRangeParts(result, FinishParts(last.Number), EndRange);
        AddRangeParts(result, FinishParts(last.Suffix), isCollapsed ? Shared : EndRange);
        AddRangeParts(result, name.AfterNumber, Shared);
        return result;
    }

    /// <summary>Whether the style writes the name of a unit or a currency, which <see cref="NameAffixes"/> has.</summary>
    private bool HasName => Style switch
    {
        "currency" => IsCurrencyName,
        "unit" => !NameAffixes.IsPercentSign,
        _ => false,
    };

    private RangeEnd RangeEndOf(in IntlMathematicalValue value)
    {
        var body = BodyOf(in value, out var sign);
        return new RangeEnd(WritePattern(in body, sign, withName: false), HasName ? NameAffixes.CategoryOf(Locale, in body) : "other");
    }

    /// <summary>The separator with a space at each end that has none, for which ICU does not take any other character.</summary>
    private static string Spaced(string separator)
        => string.Concat(separator[0] == ' ' ? "" : " ", separator, separator[separator.Length - 1] == ' ' ? "" : " ");

    private static void AddRangeParts(List<NumberRangePart> result, IEnumerable<NumberFormatPart> parts, string source)
    {
        foreach (var part in parts)
        {
            AddRangePart(result, part.Type, part.Value, source);
        }
    }

    /// <summary>Adds a part, or adds to the literal before it, which belongs to both ends if its two halves do not come from one.</summary>
    private static void AddRangePart(List<NumberRangePart> result, string type, string value, string source)
    {
        if (type is "literal" && result.Count > 0 && result[result.Count - 1] is { Type: "literal" } literal)
        {
            result[result.Count - 1] = new NumberRangePart(
                "literal",
                literal.Value + value,
                string.Equals(literal.Source, source, StringComparison.Ordinal) ? source : Shared);
        }
        else
        {
            result.Add(new NumberRangePart(type, value, source));
        }
    }

    /// <summary>One end of a range without the name both share: its digits with their exponent, and what is around them.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly struct RangeEnd
    {
        private readonly List<NumberFormatPart> _parts;
        private readonly int _numberStart;
        private readonly int _numberEnd;

        internal RangeEnd(List<NumberFormatPart> parts, string category)
        {
            _parts = parts;
            Category = category;

            // An abbreviation can stand for the number, French's "mille" for 1000, and is all prefix then
            var numberStart = parts.FindIndex(IsNumber);
            _numberStart = numberStart < 0 ? parts.Count : numberStart;
            _numberEnd = numberStart < 0 ? parts.Count : parts.FindLastIndex(IsNumber) + 1;

            var affixes = new StringBuilder();
            AppendAffix(affixes, parts, 0, _numberStart);
            affixes.Append(DigitsMark);
            AppendAffix(affixes, parts, _numberEnd, parts.Count);
            Affixes = affixes.ToString();
        }

        private static void AppendAffix(StringBuilder affixes, List<NumberFormatPart> parts, int start, int end)
        {
            for (var i = start; i < end; i++)
            {
                if (!parts[i].IsCurrencySpacing)
                {
                    affixes.Append(parts[i].Value);
                }
            }
        }

        private const char DigitsMark = '\0';

        /// <summary>The plural category that selects the name beside the number.</summary>
        internal string Category { get; }

        /// <summary>The text around the digits, with <see cref="DigitsMark"/> for them.</summary>
        internal string Affixes { get; }

        internal bool HasExponent => _numberEnd > _numberStart && _parts[_numberEnd - 1].Type is "exponentInteger";

        internal List<NumberFormatPart> Prefix => _parts.GetRange(0, _numberStart);

        internal List<NumberFormatPart> Number => _parts.GetRange(_numberStart, _numberEnd - _numberStart);

        internal List<NumberFormatPart> Suffix => _parts.GetRange(_numberEnd, _parts.Count - _numberEnd);

        /// <summary>How many characters are around the digits, one outside the basic plane counting once.</summary>
        internal int AffixLength
        {
            get
            {
                var length = 0;
                foreach (var c in Affixes)
                {
                    if (c != DigitsMark && !char.IsLowSurrogate(c))
                    {
                        length++;
                    }
                }

                return length;
            }
        }

        /// <summary>Whether two numbers are the same as they are written, 2.9 and 3.1 without fraction digits.</summary>
        internal bool IsWrittenAs(in RangeEnd other)
        {
            if (_parts.Count != other._parts.Count)
            {
                return false;
            }

            for (var i = 0; i < _parts.Count; i++)
            {
                if (_parts[i] != other._parts[i])
                {
                    return false;
                }
            }

            return true;
        }

        private static bool IsNumber(NumberFormatPart part) => part.Type
            is "integer" or "group" or "decimal" or "fraction"
            or "exponentSeparator" or "exponentMinusSign" or "exponentInteger"
            or "nan" or "infinity";
    }
}
