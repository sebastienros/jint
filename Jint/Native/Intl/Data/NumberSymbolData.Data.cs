// Generated from CLDR 48.2 (https://github.com/unicode-org/cldr/releases/tag/release-48-2) by tools/cldr-dates;
// do not edit. From cldr-common-48.2.zip's common/main/*.xml, checked against cldr-numbers-full-48.2.0.tgz:
// the decimal, group, percent, plus, minus, approximately, monetary, time, exponent, NaN and infinity symbols of each locale's
// symbols[@numberSystem], resolved as ICU's DecimalFormatSymbols resolves them. Of the 766 locales' 59748 pairs of locale and numeric system,
// 350 differ from what their parent locale gives, and the 30 below are those of English and the root; a key is the
// locale for latn and the locale with a -u-nu- extension for any other system. The 13 distinct sets come first, the
// most used first.
// Then the minimumGroupingDigits of cldr-numbers-full-48.2.0.tgz's main/<locale>/numbers.json, for the 0
// locales where it differs from what the parent locale gives, the root giving 1.
// Last, the primary and secondary group sizes of the decimal, percent, currency and accounting patterns, the pattern of a
// negative percentage, the currency and accounting patterns and the separator of a range where it is no en dash, from the
// same XML with the same keys and lookup as the symbols: the 20 pairs that differ, over 10 distinct sets.
// Unicode License v3 (CREDITS.txt). The data is CLDR's own: update it from a later release, not entry by entry.

namespace Jint.Native.Intl.Data;

internal sealed partial class NumberSymbolData
{
    private static readonly NumberSymbols S0 = new(",", ".", "%", "+", "-");
    private static readonly NumberSymbols S1 = new(",", "\u00a0", "%", "+", "-");
    private static readonly NumberSymbols S2 = new(",", "\u202f", "%", "+", "-");
    private static readonly NumberSymbols S3 = new(",", ".", "%", "+", "-", timeSeparator: ".");
    private static readonly NumberSymbols S4 = new(",", ".", "%", "+", "-", exponentSeparator: "e");
    private static readonly NumberSymbols S5 = new(",", "\u00a0", "%", "+", "-", timeSeparator: ".");
    private static readonly NumberSymbols S6 = new(",", "\u00a0", "%", "+", "-", exponentSeparator: "e");
    private static readonly NumberSymbols S7 = new(",", "\u00a0", "%", "+", "-", exponentSeparator: "\u00d710^");
    private static readonly NumberSymbols S8 = new(".", "'", "%", "+", "-");
    private static readonly NumberSymbols S9 = new(".", ",", "%", "+", "-");
    private static readonly NumberSymbols S10 = new(".", ",", "%", "+", "-", exponentSeparator: "e");
    private static readonly NumberSymbols S11 = new("\u066b", "\u066c", "\u066a", "\u200e+\u200e", "\u200e-\u200e", timeSeparator: "\u066b", exponentSeparator: "\u00d7\u06f1\u06f0^");
    private static readonly NumberSymbols S12 = new("\u066b", "\u066c", "\u066a\u061c", "\u061c+", "\u061c-", exponentSeparator: "\u0627\u0633");

    private static readonly NumberPatterns P0 = new(new(3, 3), new(3, 3), new(3, 3), new(3, 3), "-0%", new("0\u00a0\u00a4"), new("0\u00a0\u00a4;(0\u00a0\u00a4)"));
    private static readonly NumberPatterns P1 = new(new(3, 3), new(3, 3), new(3, 3), new(3, 3), "-0\u00a0%", new("0\u00a0\u00a4"), new("0\u00a0\u00a4"));
    private static readonly NumberPatterns P2 = new(new(3, 3), new(3, 3), new(3, 3), new(3, 3), "-0%", new("0\u00a0\u00a4"), new("0\u00a0\u00a4"));
    private static readonly NumberPatterns P3 = new(new(3, 3), new(3, 3), new(3, 3), new(3, 3), "-0%", new("\u00a4\u00a00"), new("\u00a4\u00a00"));
    private static readonly NumberPatterns P4 = new(new(3, 2), new(3, 2), new(3, 2), new(3, 3), "-0%", new("\u00a40"), new("\u00a40;(\u00a40)"));
    private static readonly NumberPatterns P5 = new(new(3, 2), new(3, 3), new(3, 3), new(3, 3), "-0%", new("0\u00a0\u00a4"), new("0\u00a0\u00a4"));
    private static readonly NumberPatterns P6 = new(new(3, 3), new(3, 3), new(3, 3), new(3, 3), "-0%", new("\u00a40"), new("\u00a40;(\u00a40)"));
    private static readonly NumberPatterns P7 = new(new(3, 3), new(3, 3), new(3, 3), new(3, 3), "-0%", new("\u00a4\u00a00;\u00a4-0"), new("\u00a4\u00a00;\u00a4-0"));
    private static readonly NumberPatterns P8 = new(new(3, 3), new(3, 3), new(3, 3), new(3, 3), "-0%", new("\u00a4\u00a00;\u00a4\u00a0-0"), new("\u00a4\u00a00;(\u00a4\u00a00)"));
    private static readonly NumberPatterns P9 = new(new(3, 3), new(3, 3), new(3, 3), new(3, 3), "-0\u00a0%", new("\u00a4\u00a00"), new("\u00a4\u00a00"));

    private static readonly Dictionary<string, NumberSymbols> Entries = new(30, StringComparer.Ordinal)
    {
        ["en-AT"] = S0,
        ["en-AU"] = S10,
        ["en-BE"] = S0,
        ["en-CH"] = S8,
        ["en-CZ"] = S1,
        ["en-DE"] = S0,
        ["en-DK"] = S3,
        ["en-EE"] = S1,
        ["en-ES"] = S0,
        ["en-FI"] = S5,
        ["en-FR"] = S2,
        ["en-GE"] = S2,
        ["en-HU"] = S1,
        ["en-ID"] = S0,
        ["en-IT"] = S0,
        ["en-LT"] = S1,
        ["en-LV"] = S1,
        ["en-NL"] = S0,
        ["en-NO"] = S1,
        ["en-PL"] = S0,
        ["en-PT"] = S1,
        ["en-RO"] = S0,
        ["en-SE"] = S7,
        ["en-SI"] = S4,
        ["en-SK"] = S6,
        ["en-UA"] = S1,
        ["en-ZA"] = S1,
        ["und"] = S9,
        ["und-u-nu-arab"] = S12,
        ["und-u-nu-arabext"] = S11,
    };

    private static readonly Dictionary<string, int> MinimumGroupingDigits = new(0, StringComparer.Ordinal)
    {
    };

    private static readonly Dictionary<string, NumberPatterns> Patterns = new(20, StringComparer.Ordinal)
    {
        ["en"] = P6,
        ["en-150"] = P2,
        ["en-AT"] = P9,
        ["en-CH"] = P7,
        ["en-DE"] = P1,
        ["en-DK"] = P1,
        ["en-FI"] = P1,
        ["en-IN"] = P4,
        ["en-IN-u-nu-arab"] = P5,
        ["en-MV"] = P3,
        ["en-NL"] = P8,
        ["en-NO"] = P1,
        ["en-PL"] = P0,
        ["en-PT"] = P0,
        ["en-RO"] = P0,
        ["en-SE"] = P1,
        ["en-SI"] = P0,
        ["en-SK"] = P0,
        ["und"] = P3,
        ["und-u-nu-arab"] = P2,
    };

    internal static readonly NumberSymbolRows EnglishRows = new(Entries, MinimumGroupingDigits, Patterns);
}
