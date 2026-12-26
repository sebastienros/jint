#nullable enable

using Jint.Native.Intl;

namespace Jint.Tests.Runtime;

/// <summary>
/// A host provider that answers what a test overrides and delegates the rest. <see cref="DefaultCldrProvider"/> is sealed
/// on this branch, so a host writes the delegation itself, as <c>Jint.Tests.Test262</c>'s sample provider does too.
/// </summary>
internal abstract class DelegatingCldrProvider : ICldrProvider
{
    private static readonly DefaultCldrProvider Fallback = DefaultCldrProvider.Instance;

    public virtual string[]? GetMonthNames(string locale, string style, string? calendar) => Fallback.GetMonthNames(locale, style, calendar);
    public virtual RelativeTimePatterns? GetRelativeTimePatterns(string locale, string unit, string style) => Fallback.GetRelativeTimePatterns(locale, unit, style);
    public virtual string? GetRelativeTimeSpecialPhrase(string locale, string unit, int value, bool past, string style) => Fallback.GetRelativeTimeSpecialPhrase(locale, unit, value, past, style);
    public virtual string? GetDefaultNumberingSystem(string locale) => Fallback.GetDefaultNumberingSystem(locale);
    public virtual UnitPatterns? GetUnitPatterns(string locale, string unit, string style) => Fallback.GetUnitPatterns(locale, unit, style);

    public virtual ListPatterns? GetListPatterns(string locale, string type, string style) => Fallback.GetListPatterns(locale, type, style);
    public string? GetNumberingSystemDigits(string numberingSystem) => Fallback.GetNumberingSystemDigits(numberingSystem);
    public CompactPatterns? GetCompactPatterns(string locale, string style) => Fallback.GetCompactPatterns(locale, style);
    public CurrencyData? GetCurrencyData(string locale, string currencyCode) => Fallback.GetCurrencyData(locale, currencyCode);
    public DateTimePatterns? GetDateTimePatterns(string locale, string? dateStyle, string? timeStyle) => Fallback.GetDateTimePatterns(locale, dateStyle, timeStyle);
    public string[]? GetWeekdayNames(string locale, string style) => Fallback.GetWeekdayNames(locale, style);
    public string[]? GetDayPeriods(string locale, string style, string? calendar) => Fallback.GetDayPeriods(locale, style, calendar);
    public string[]? GetEraNames(string locale, string style, string? calendar) => Fallback.GetEraNames(locale, style, calendar);
    public string? GetCurrencyDisplayName(string locale, string code) => Fallback.GetCurrencyDisplayName(locale, code);
    public string? GetLikelySubtags(string locale) => Fallback.GetLikelySubtags(locale);
    public WeekInfo? GetWeekInfo(string locale) => Fallback.GetWeekInfo(locale);
    public string SelectPluralCategory(string locale, double value, string type) => Fallback.SelectPluralCategory(locale, value, type);
    public IReadOnlyCollection<string> GetSupportedCalendars() => Fallback.GetSupportedCalendars();
    public IReadOnlyCollection<string> GetSupportedCollations() => Fallback.GetSupportedCollations();
    public IReadOnlyCollection<string> GetSupportedCurrencies() => Fallback.GetSupportedCurrencies();
    public IReadOnlyCollection<string> GetSupportedNumberingSystems() => Fallback.GetSupportedNumberingSystems();
    public IReadOnlyCollection<string> GetSupportedTimeZones() => Fallback.GetSupportedTimeZones();
    public IReadOnlyCollection<string> GetSupportedUnits() => Fallback.GetSupportedUnits();
}
