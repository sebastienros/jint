using System.Runtime.InteropServices;

namespace Jint.Native.Intl.Data;

/// <summary>
/// The symbols a number is written with: CLDR's <c>symbols[@numberSystem]</c> for one locale and one numbering system,
/// the ILND strings https://tc39.es/ecma402/#sec-partitionnumberpattern writes for its decimal, group, percent, plus and
/// minus parts, and for NaN and infinity.
/// </summary>
/// <remarks>
/// A sign or the percent sign can carry bidi controls around the character itself — Arabic's minus is U+061C ARABIC
/// LETTER MARK followed by <c>-</c> — and ICU reports those as literal parts, not as part of the sign;
/// <see cref="HasBidiControls"/> says whether a formatter has to split them off at all.
/// </remarks>
internal sealed class NumberSymbols
{
    internal NumberSymbols(string decimalSeparator, string group, string percentSign, string plusSign, string minusSign, string? currencyDecimal = null, string? currencyGroup = null, string timeSeparator = ":", string exponentSeparator = "E", string nan = "NaN", string infinity = "\u221e", string approximatelySign = "~")
    {
        Decimal = decimalSeparator;
        Group = group;
        PercentSign = percentSign;
        PlusSign = plusSign;
        MinusSign = minusSign;
        CurrencyDecimal = currencyDecimal ?? decimalSeparator;
        CurrencyGroup = currencyGroup ?? group;
        TimeSeparator = timeSeparator;
        ExponentSeparator = exponentSeparator;
        NaN = nan;
        Infinity = infinity;
        ApproximatelySign = approximatelySign;
        HasBidiControls = ContainsBidiControl(percentSign) || ContainsBidiControl(plusSign) || ContainsBidiControl(minusSign);
    }

    internal string Decimal { get; }
    internal string Group { get; }
    internal string PercentSign { get; }
    internal string PlusSign { get; }
    internal string MinusSign { get; }

    /// <summary>The decimal separator of a currency amount, CLDR's <c>currencyDecimal</c>; the ordinary one unless the locale says otherwise.</summary>
    internal string CurrencyDecimal { get; }

    /// <summary>The group separator of a currency amount, CLDR's <c>currencyGroup</c>; the ordinary one unless the locale says otherwise.</summary>
    internal string CurrencyGroup { get; }

    /// <summary>What stands between the hours, the minutes and the seconds of a digital duration: a colon, or Danish's full stop.</summary>
    internal string TimeSeparator { get; }

    /// <summary>What stands between a number and its power of ten in scientific notation: <c>E</c>, or Swedish's <c>×10^</c>.</summary>
    internal string ExponentSeparator { get; }

    /// <summary>What is written for NaN: <c>NaN</c>, or Russian's <c>не число</c>.</summary>
    internal string NaN { get; }

    /// <summary>What is written for infinity, without its sign.</summary>
    internal string Infinity { get; }

    /// <summary>What a range is written with whose ends are the same once rounded: <c>~</c>, or German's <c>≈</c>.</summary>
    internal string ApproximatelySign { get; }

    /// <summary>Whether a sign or the percent sign carries a bidi control that a part list reports as a literal.</summary>
    internal bool HasBidiControls { get; }

    /// <summary>
    /// The three characters CLDR puts around a sign to keep it on the right side of a number in right-to-left text:
    /// U+200E LEFT-TO-RIGHT MARK, U+200F RIGHT-TO-LEFT MARK and U+061C ARABIC LETTER MARK.
    /// </summary>
    internal static bool IsBidiControl(char c) => c is '\u200e' or '\u200f' or '\u061c';

    /// <summary>
    /// Splits the bidi controls off both ends of <paramref name="symbol"/>, which is how ICU's formatted value reports
    /// a sign: the controls as literals around it, and only what is left as the sign.
    /// </summary>
    internal static void SplitBidiControls(string symbol, out string leading, out string core, out string trailing)
    {
        var start = 0;
        while (start < symbol.Length && IsBidiControl(symbol[start]))
        {
            start++;
        }

        var end = symbol.Length;
        while (end > start && IsBidiControl(symbol[end - 1]))
        {
            end--;
        }

        leading = start == 0 ? "" : symbol.Substring(0, start);
        core = start == 0 && end == symbol.Length ? symbol : symbol.Substring(start, end - start);
        trailing = end == symbol.Length ? "" : symbol.Substring(end);
    }

    private static bool ContainsBidiControl(string value)
    {
        foreach (var c in value)
        {
            if (IsBidiControl(c))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// How many digits stand in the group before the decimal separator and in each group before that one: 3 and 2 where
/// 1234567 is <c>12,34,567</c>. Both are 0 where the locale's pattern has no group separator.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct GroupSizes(int Primary, int Secondary);

/// <summary>
/// What CLDR's number patterns say of a locale in one numbering system: the group sizes of the decimal, percent, currency
/// and accounting patterns, which need not agree (Marathi writes <c>12,34,567</c> and <c>1,234,567%</c>), the text
/// around a percentage and around an amount, and the text between the ends of a range.
/// </summary>
/// <remarks>
/// <c>PercentPattern</c> is the pattern of a negative percentage: <c>-</c> where a number's sign, <c>0</c> where its digits
/// and <c>%</c> where the percent sign goes, as in <c>-0%</c>, Turkish's <c>-%0</c> and Anii's <c>% -0</c>. Anything else
/// is a literal.
/// </remarks>
internal sealed record NumberPatterns(
    GroupSizes Decimal,
    GroupSizes Percent,
    GroupSizes Currency,
    GroupSizes Accounting,
    string PercentPattern,
    CurrencyPattern CurrencyPattern,
    CurrencyPattern AccountingPattern,
    string RangeSeparator = "\u2013");

/// <summary>
/// The text around an amount by the sign it is written with: <c>¤</c> where its currency goes, <c>0</c> where its digits and
/// <c>-</c> where its sign does. Anything else is a literal.
/// </summary>
internal sealed class CurrencyPattern
{
    /// <param name="pattern">
    /// CLDR's, with <c>0</c> for the digits, and its negative subpattern where it has one: <c>¤0;(¤0)</c>. Without one the sign
    /// stands before it all (https://www.unicode.org/reports/tr35/tr35-numbers.html#Number_Patterns).
    /// </param>
    internal CurrencyPattern(string pattern)
    {
        var separator = pattern.IndexOf(';');
        Unsigned = separator < 0 ? pattern : pattern.Substring(0, separator);
        var signed = "-" + Unsigned;
        Negative = separator < 0 ? signed : pattern.Substring(separator + 1);
        Positive = Negative.Contains('-') ? Negative : signed;
    }

    /// <summary>For an amount without a sign.</summary>
    internal string Unsigned { get; }

    /// <summary>For an amount with a minus sign, which parentheses can stand for.</summary>
    internal string Negative { get; }

    /// <summary>For an amount with a plus sign: as in ICU, it stands where a minus sign does, Swiss German's <c>CHF+5.00</c>.</summary>
    internal string Positive { get; }
}

/// <summary>
/// What CLDR says of writing a number in one locale and one numbering system. <c>MinimumGroupingDigits</c> is how many
/// digits stand before the first group separator under <c>useGrouping: "auto"</c>: 1 in most locales, 2 in Spanish or
/// Polish, which write 1234 and 12.345.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct LocaleNumberData(NumberSymbols Symbols, int MinimumGroupingDigits, NumberPatterns Patterns);

/// <summary>
/// The locales that differ from what their parent gives: a key of the symbols and the patterns is the locale for <c>latn</c>, and
/// the locale with a <c>-u-nu-</c> extension for another numbering system.
/// </summary>
internal sealed class NumberSymbolRows(
    Dictionary<string, NumberSymbols> symbols,
    Dictionary<string, int> minimumGroupingDigits,
    Dictionary<string, NumberPatterns> patterns)
{
    internal Dictionary<string, NumberSymbols> Symbols { get; } = symbols;

    internal Dictionary<string, int> MinimumGroupingDigits { get; } = minimumGroupingDigits;

    internal Dictionary<string, NumberPatterns> Patterns { get; } = patterns;

    /// <summary>These rows and those of <paramref name="other"/>, which has none for the same locale.</summary>
    internal NumberSymbolRows With(NumberSymbolRows other)
        => new(Join(Symbols, other.Symbols), Join(MinimumGroupingDigits, other.MinimumGroupingDigits), Join(Patterns, other.Patterns));

    private static Dictionary<string, T> Join<T>(Dictionary<string, T> first, Dictionary<string, T> second)
    {
        var joined = new Dictionary<string, T>(first.Count + second.Count, StringComparer.Ordinal);
        foreach (var rows in new[] { first, second })
        {
            foreach (var row in rows)
            {
                joined.Add(row.Key, row.Value);
            }
        }

        return joined;
    }
}

/// <summary>
/// Each locale's number symbols and patterns for each numbering system, as ICU's <c>DecimalFormatSymbols</c> and
/// <c>getPatternForStyle</c> resolve CLDR's: the numbering system's own through the locale's parents, then the
/// <c>latn</c> ones; and each locale's minimum grouping digits, whatever the system. <c>tools/cldr-dates</c> generates the rows,
/// those of English in <c>NumberSymbolData.Data.cs</c> and the others in <c>Jint.Localization</c>.
/// </summary>
internal sealed partial class NumberSymbolData
{
    private readonly DateTimePatternData _locales;
    private readonly Lazy<NumberSymbolRows> _rows;

    /// <param name="locales">The date and time data whose locales and parents this data follows.</param>
    /// <param name="rows">Gives the rows; called when a number is first written.</param>
    /// <param name="english">The data with English and the root, for rows of the other languages.</param>
    internal NumberSymbolData(DateTimePatternData locales, Func<NumberSymbolRows> rows, NumberSymbolData? english = null)
    {
        _locales = locales;
        _rows = new Lazy<NumberSymbolRows>(english is null ? rows : () => rows().With(english._rows.Value));
    }

    /// <summary>
    /// The data of the CLDR locale that serves <paramref name="locale"/> (<see cref="DateTimePatternData.ResolveDataLocale"/>)
    /// for <paramref name="numberingSystem"/>, from one walk through its parents.
    /// </summary>
    /// <remarks>
    /// A system the locale's parents define nothing for writes the locale's Latin symbols, which is how
    /// <c>de-u-nu-thai</c> gets German's comma and the root's own Arabic separators reach <c>en-u-nu-arab</c>.
    /// </remarks>
    internal LocaleNumberData Of(string locale, string numberingSystem)
    {
        var rows = _rows.Value;
        NumberSymbols? symbols = null;
        NumberSymbols? latinSymbols = null;
        NumberPatterns? patterns = null;
        NumberPatterns? latinPatterns = null;
        var minimumGroupingDigits = 0;

        var isLatin = string.Equals(numberingSystem, "latn", StringComparison.Ordinal);
        for (var current = _locales.ResolveDataLocale(locale); current is not null; current = _locales.GetParentLocale(current))
        {
            if (!isLatin)
            {
                var key = current + "-u-nu-" + numberingSystem;
                symbols ??= rows.Symbols.GetValueOrDefault(key);
                patterns ??= rows.Patterns.GetValueOrDefault(key);
            }

            latinSymbols ??= rows.Symbols.GetValueOrDefault(current);
            latinPatterns ??= rows.Patterns.GetValueOrDefault(current);
            if (minimumGroupingDigits == 0)
            {
                rows.MinimumGroupingDigits.TryGetValue(current, out minimumGroupingDigits);
            }
        }

        // the root's latn values are always entries, and its minimum is 1
        return new LocaleNumberData(symbols ?? latinSymbols!, System.Math.Max(1, minimumGroupingDigits), patterns ?? latinPatterns!);
    }
}
