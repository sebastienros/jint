using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Jint.Native.Object;
using Jint.Runtime;

namespace Jint.Native.Intl;

/// <summary>
/// https://tc39.es/ecma402/#relativetimeformat-objects
/// Represents an Intl.RelativeTimeFormat instance for locale-aware relative time formatting.
/// </summary>
internal sealed class JsRelativeTimeFormat : ObjectInstance
{
    internal JsRelativeTimeFormat(
        Engine engine,
        ObjectInstance prototype,
        string locale,
        in Data.ResolvedNumberingSystem numberingSystem,
        string style,
        string numeric,
        CultureInfo cultureInfo,
        JsNumberFormat numberFormat) : base(engine)
    {
        _prototype = prototype;
        Locale = locale;
        _numberingSystem = numberingSystem;
        Style = style;
        Numeric = numeric;
        CultureInfo = cultureInfo;
        NumberFormat = numberFormat;
    }

    /// <summary>
    /// The locale used for formatting.
    /// </summary>
    internal string Locale { get; }

    private readonly Data.ResolvedNumberingSystem _numberingSystem;

    /// <summary>
    /// The numbering system used for formatting digits.
    /// </summary>
    internal string NumberingSystem => _numberingSystem.Name;

    /// <summary>
    /// The style: "long", "short", or "narrow".
    /// </summary>
    internal string Style { get; }

    /// <summary>
    /// The numeric: "always" or "auto".
    /// </summary>
    internal string Numeric { get; }

    /// <summary>
    /// The NumberFormat instance for formatting numbers (per ECMA-402 17.1.1 step 24).
    /// </summary>
    internal JsNumberFormat NumberFormat { get; }

    /// <summary>
    /// The .NET CultureInfo for locale-specific formatting.
    /// </summary>
    internal CultureInfo CultureInfo { get; }

    /// <summary>
    /// Formats a relative time value.
    /// </summary>
    /// <remarks>
    /// <para>
    /// https://tc39.es/ecma402/#sec-PartitionRelativeTimePattern substitutes one number — through
    /// PartitionNumberPattern, which is where <c>[[NumberingSystem]]</c> is written — into a pattern whose
    /// every other character is a literal. So the digits arrive already transliterated, in
    /// <see cref="NumberFormat"/>'s output, and the pattern text around them is never a number: a
    /// <c>style: "short"</c> abbreviation ending in a full stop keeps that full stop rather than acquiring
    /// the numbering system's decimal separator.
    /// </para>
    /// </remarks>
    internal string Format(double value, string unit)
    {
        var absValue = System.Math.Abs(value);
        // Handle negative zero: value < 0 is false for -0, so we check for negative infinity from 1/value
        var isPast = value < 0 || double.IsNegativeInfinity(1.0 / value);

        if (TryGetSpecialPhrase(absValue, unit, isPast, out var specialPhrase))
        {
            return specialPhrase;
        }

        // Format the number according to locale conventions using NumberFormat
        // Per ECMA-402 17.5.2 step 11: Use PartitionNumberPattern for formatting
        var formattedNumber = NumberFormat.Format(absValue);

        return GetPattern(absValue, unit, isPast).Replace("{0}", formattedNumber);
    }

    /// <summary>
    /// Formats a relative time value and returns parts.
    /// </summary>
    internal JsArray FormatToParts(Realm realm, double value, string unit)
    {
        var result = new JsArray(realm.Intrinsics.Array);
        uint index = 0;

        var absValue = System.Math.Abs(value);
        // Handle negative zero: value < 0 is false for -0, so we check for negative infinity from 1/value
        var isPast = value < 0 || double.IsNegativeInfinity(1.0 / value);

        if (TryGetSpecialPhrase(absValue, unit, isPast, out var specialPhrase))
        {
            AddLiteralPart(realm, result, ref index, specialPhrase);
            return result;
        }

        FormatPatternToParts(realm, result, ref index, GetPattern(absValue, unit, isPast), absValue, unit);
        return result;
    }

    /// <summary>
    /// The pattern a value is written into, such as "in {0} days": the provider's, or CLDR's where it has none.
    /// </summary>
    private string GetPattern(double absValue, string unit, bool isPast)
    {
        var intl = _engine.Options.Intl;
        var patterns = intl.CldrProvider.GetRelativeTimePatterns(Locale, unit, Style)
                       ?? intl.LocaleData.RelativeTimePatterns.GetLocale(Locale).GetPatterns(unit, Style)!;

        if (patterns.FuturePatterns is null && patterns.PastPatterns is null)
        {
            // A provider that tells one from many alone.
            var plural = absValue != 1;
            return isPast
                ? (plural ? patterns.PastPlural : patterns.Past)
                : (plural ? patterns.FuturePlural : patterns.Future);
        }

        var byCategory = isPast ? patterns.PastPatterns : patterns.FuturePatterns;
        if (byCategory is null)
        {
            return "";
        }

        return byCategory.TryGetValue(GetPluralForm(absValue), out var pattern) || byCategory.TryGetValue("other", out pattern)
            ? pattern
            : "";
    }

    /// <summary>
    /// Formats a pattern like "in {0} days" or "{0} days ago" to parts.
    /// </summary>
    private void FormatPatternToParts(Realm realm, JsArray result, ref uint index, string pattern, double value, string unit)
    {
        const string placeholder = "{0}";
        var placeholderIndex = pattern.IndexOf(placeholder, StringComparison.Ordinal);

        if (placeholderIndex < 0)
        {
            // No placeholder found, treat as literal
            AddLiteralPart(realm, result, ref index, pattern);
            return;
        }

        // Add literal before placeholder
        if (placeholderIndex > 0)
        {
            AddLiteralPart(realm, result, ref index, pattern.Substring(0, placeholderIndex));
        }

        // Add number parts
        AddNumberParts(realm, result, ref index, value, unit, CultureInfo, NumberingSystem);

        // Add literal after placeholder
        var afterPlaceholder = placeholderIndex + placeholder.Length;
        if (afterPlaceholder < pattern.Length)
        {
            AddLiteralPart(realm, result, ref index, pattern.Substring(afterPlaceholder));
        }
    }

    private void AddLiteralPart(Realm realm, JsArray result, ref uint index, string value)
    {
        var part = OrdinaryObjectCreate(_engine, realm.Intrinsics.Object.PrototypeObject);
        part.Set("type", "literal");
        part.Set("value", value);
        result.SetIndexValue(index++, part, updateLength: true);
    }

    /// <summary>
    /// Adds number parts using NumberFormat (per ECMA-402 17.5.2 step 11: use PartitionNumberPattern).
    /// </summary>
    private void AddNumberParts(Realm realm, JsArray result, ref uint index, double value, string unit, CultureInfo cultureInfo, string numberingSystem)
    {
        // Use NumberFormat to get properly formatted parts with grouping separators
        var numberParts = NumberFormat.FormatToParts(value);

        // Copy parts from NumberFormat, adding "unit" property to each
        foreach (var numberPart in numberParts)
        {
            var part = OrdinaryObjectCreate(_engine, realm.Intrinsics.Object.PrototypeObject);
            part.Set("type", numberPart.Type);
            part.Set("value", numberPart.Value);
            part.Set("unit", unit);
            result.SetIndexValue(index++, part, updateLength: true);
        }
    }

    /// <summary>
    /// The phrase <c>numeric: "auto"</c> writes instead of a number ("yesterday", "übermorgen"). The spec looks it up by
    /// ToString(value) among the patterns' fields, which CLDR has for -2 to 2 at most, so only an integer value has one:
    /// 0.6 days is "in 0.6 days", not "tomorrow" (https://tc39.es/ecma402/#sec-PartitionRelativeTimePattern).
    /// </summary>
    private bool TryGetSpecialPhrase(double absValue, string unit, bool isPast, [NotNullWhen(true)] out string? phrase)
    {
        phrase = null;
        if (!string.Equals(Numeric, "auto", StringComparison.Ordinal) || absValue > int.MaxValue || absValue != System.Math.Floor(absValue))
        {
            return false;
        }

        phrase = GetSpecialPhrase((int) absValue, unit, isPast);
        return phrase is not null;
    }

    /// <summary>The provider's phrase, or CLDR's where it has none.</summary>
    private string? GetSpecialPhrase(int value, string unit, bool isPast)
    {
        var intl = _engine.Options.Intl;
        return intl.CldrProvider.GetRelativeTimeSpecialPhrase(Locale, unit, value, isPast, Style)
               ?? intl.LocaleData.RelativeTimePatterns.GetLocale(Locale).GetPhrase(unit, Style, isPast ? -value : value);
    }

    /// <summary>
    /// The plural category of <paramref name="value"/> in this locale's CLDR cardinal rules, read from the number as this
    /// formatter's NumberFormat writes it: https://tc39.es/ecma402/#sec-PartitionRelativeTimePattern's ResolvePlural.
    /// </summary>
    private string GetPluralForm(double value)
        => Data.PluralRulesData.Select(Locale, ordinal: false, NumberFormat.PluralOperandsOf(IntlMathematicalValue.Of(value)));
}
