using System.Globalization;
using Jint.Native.Object;

namespace Jint.Native.Intl;

/// <summary>
/// https://tc39.es/ecma402/#pluralrules-objects
/// Represents an Intl.PluralRules instance for locale-aware plural form selection.
/// </summary>
internal sealed class JsPluralRules : ObjectInstance
{
    internal JsPluralRules(
        Engine engine,
        ObjectInstance prototype,
        string locale,
        string pluralRuleType,
        string notation,
        string? compactDisplay,
        int minimumIntegerDigits,
        int? minimumFractionDigits,
        int? maximumFractionDigits,
        int? minimumSignificantDigits,
        int? maximumSignificantDigits,
        string roundingMode,
        string roundingPriority,
        int roundingIncrement,
        string trailingZeroDisplay,
        CultureInfo cultureInfo,
        JsNumberFormat digits) : base(engine)
    {
        _digits = digits;
        _prototype = prototype;
        Locale = locale;
        PluralRuleType = pluralRuleType;
        Notation = notation;
        CompactDisplay = compactDisplay;
        MinimumIntegerDigits = minimumIntegerDigits;
        MinimumFractionDigits = minimumFractionDigits;
        MaximumFractionDigits = maximumFractionDigits;
        MinimumSignificantDigits = minimumSignificantDigits;
        MaximumSignificantDigits = maximumSignificantDigits;
        RoundingMode = roundingMode;
        RoundingPriority = roundingPriority;
        RoundingIncrement = roundingIncrement;
        TrailingZeroDisplay = trailingZeroDisplay;
        CultureInfo = cultureInfo;
    }

    /// <summary>
    /// The locale used for plural rules.
    /// </summary>
    internal string Locale { get; }

    /// <summary>
    /// The type of plural rules: "cardinal" or "ordinal".
    /// </summary>
    internal string PluralRuleType { get; }

    /// <summary>
    /// The notation style: "standard", "compact", "scientific", or "engineering".
    /// </summary>
    internal string Notation { get; }

    /// <summary>
    /// The compact display form ("short" or "long"); only set when <see cref="Notation"/> is "compact",
    /// otherwise null per the [[CompactDisplay]] internal slot semantics.
    /// </summary>
    internal string? CompactDisplay { get; }

    /// <summary>
    /// Minimum integer digits.
    /// </summary>
    internal int MinimumIntegerDigits { get; }

    /// <summary>
    /// Minimum fraction digits (null if significant digits are used).
    /// </summary>
    internal int? MinimumFractionDigits { get; }

    /// <summary>
    /// Maximum fraction digits (null if significant digits are used).
    /// </summary>
    internal int? MaximumFractionDigits { get; }

    /// <summary>
    /// Minimum significant digits (null if fraction digits are used).
    /// </summary>
    internal int? MinimumSignificantDigits { get; }

    /// <summary>
    /// Maximum significant digits (null if fraction digits are used).
    /// </summary>
    internal int? MaximumSignificantDigits { get; }

    /// <summary>
    /// The rounding mode.
    /// </summary>
    internal string RoundingMode { get; }

    /// <summary>
    /// The rounding priority.
    /// </summary>
    internal string RoundingPriority { get; }

    /// <summary>
    /// The rounding increment.
    /// </summary>
    internal int RoundingIncrement { get; }

    /// <summary>
    /// The trailing zero display mode.
    /// </summary>
    internal string TrailingZeroDisplay { get; }

    /// <summary>
    /// The .NET CultureInfo for the locale.
    /// </summary>
    internal CultureInfo CultureInfo { get; }

    /// <summary>
    /// The number this formatter's digit options round a value to - https://tc39.es/ecma402/#sec-intl.pluralrules.prototype.select
    /// reads its plural operands from FormatNumericToString - written with a <see cref="JsNumberFormat"/> holding the same
    /// options, never shown.
    /// </summary>
    private readonly JsNumberFormat _digits;

    private bool IsOrdinal => string.Equals(PluralRuleType, "ordinal", StringComparison.Ordinal);

    /// <summary>
    /// The plural category of <paramref name="n"/> in this locale's CLDR rules: "zero", "one", "two", "few", "many" or
    /// "other", read from the number as the digit options write it (1 is "other" in English with two fraction digits).
    /// </summary>
    internal string Select(in IntlMathematicalValue n)
        => n.IsExact || double.IsFinite(n.Number) ? Data.PluralRulesData.Select(Locale, IsOrdinal, Operands(in n)) : "other";

    /// <summary>
    /// The plural category of the range from <paramref name="x"/> to <paramref name="y"/>, by CLDR's plural ranges over the
    /// two ends' categories: https://tc39.es/ecma402/#sec-intl.pluralrules.prototype.selectrange.
    /// </summary>
    internal string SelectRange(in IntlMathematicalValue x, in IntlMathematicalValue y)
        => Data.PluralRulesData.SelectRange(Locale, Select(in x), Select(in y));

    /// <summary>The categories this locale's rules have, in CLDR's order.</summary>
    internal string[] GetPluralCategories() => Data.PluralRulesData.CategoriesOf(Locale, IsOrdinal);

    private Data.PluralOperands Operands(in IntlMathematicalValue n)
    {
        var (integerDigits, fractionDigits) = _digits.FormatDigits(in n);
        return Data.PluralOperands.Of(integerDigits, fractionDigits, CompactExponent(n.Number));
    }

    /// <summary>
    /// The exponent compact notation writes a number with, CLDR's <c>e</c> operand: its thousands, millions, billions or
    /// trillions, zero below a thousand and under any other notation (French's "many" reads it).
    /// </summary>
    private int CompactExponent(double n)
    {
        var magnitude = System.Math.Abs(n);
        if (!string.Equals(Notation, "compact", StringComparison.Ordinal) || magnitude < 1000)
        {
            return 0;
        }

        return double.IsInfinity(magnitude) ? 12 : System.Math.Min((int) System.Math.Floor(System.Math.Log10(magnitude)) / 3 * 3, 12);
    }
}
