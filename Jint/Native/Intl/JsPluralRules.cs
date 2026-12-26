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
        JsNumberFormat numberFormat) : base(engine)
    {
        _prototype = prototype;
        Locale = locale;
        PluralRuleType = pluralRuleType;
        NumberFormat = numberFormat;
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
    /// The notation and the digit options, in the formatter that writes a number with them:
    /// https://tc39.es/ecma402/#sec-resolveplural reads the category from that text.
    /// </summary>
    internal JsNumberFormat NumberFormat { get; }

    private bool IsOrdinal => string.Equals(PluralRuleType, "ordinal", StringComparison.Ordinal);

    /// <summary>
    /// The plural category of <paramref name="n"/> in this locale's CLDR rules: "zero", "one", "two", "few", "many" or
    /// "other", read from the number as the digit options write it (1 is "other" in English with two fraction digits).
    /// </summary>
    internal string Select(in IntlMathematicalValue n)
        => n.IsExact || double.IsFinite(n.Number) ? Data.PluralRulesData.Select(Locale, IsOrdinal, NumberFormat.PluralOperandsOf(in n)) : "other";

    /// <summary>
    /// The plural category of the range from <paramref name="x"/> to <paramref name="y"/>, by CLDR's plural ranges over the
    /// two ends' categories: https://tc39.es/ecma402/#sec-intl.pluralrules.prototype.selectrange.
    /// </summary>
    internal string SelectRange(in IntlMathematicalValue x, in IntlMathematicalValue y)
        => Data.PluralRulesData.SelectRange(Locale, Select(in x), Select(in y));

    /// <summary>The categories this locale's rules have, in CLDR's order.</summary>
    internal string[] GetPluralCategories() => Data.PluralRulesData.CategoriesOf(Locale, IsOrdinal);
}
