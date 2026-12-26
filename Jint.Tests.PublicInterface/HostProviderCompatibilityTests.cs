#nullable enable
#pragma warning disable CS0618 // the obsolete members are what this file is about

using System.Globalization;
using Jint.Native.Intl;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// An <see cref="ICldrProvider"/> as hosts wrote them until 4.19, when the default provider was sealed: a class of their own that
/// answers for some data and hands the rest to <see cref="DefaultCldrProvider.Instance"/>.
/// </summary>
public class HostProviderCompatibilityTests
{
    private const string GermanTexts = """
        [
            (1234567.5).toLocaleString("de"),
            new Date(Date.UTC(2026, 11, 24)).toLocaleDateString("de", { dateStyle: "full", timeZone: "UTC" }),
            new Intl.RelativeTimeFormat("de").format(-2, "day"),
            new Intl.ListFormat("de").format(["a", "b"]),
            new Intl.NumberFormat("de", { style: "unit", unit: "day", unitDisplay: "long" }).format(2),
            new Intl.DateTimeFormat("de").resolvedOptions().locale,
        ].join(" | ")
        """;

    /// <summary>Such a provider says nothing about the languages, so it has those of the provider whose place it takes.</summary>
    [Fact]
    public void AProviderOfItsOwnAfterUseLocalizationHasEveryLanguageBelowIt()
    {
        var engine = new Engine(options =>
        {
            options.Culture = CultureInfo.GetCultureInfo("en-US");
            options.UseLocalization();
            options.Intl.CldrProvider = new OwnDays();
        });

        // "2 days ago" and "a and b" are what the provider itself answers with, from DefaultCldrProvider.Instance
        engine.Evaluate(GermanTexts).AsString()
            .Should().Be("1.234.567,5 | Donnerstag, 24. Dezember 2026 | 2 days ago | a and b | 2 Tage (host) | de");
    }

    [Fact]
    public void AProviderOfItsOwnWithoutThePackageHasEnglishBelowIt()
    {
        var engine = new Engine(options =>
        {
            options.Culture = CultureInfo.GetCultureInfo("en-US");
            options.Intl.CldrProvider = new OwnDays();
        });

        engine.Evaluate(GermanTexts).AsString()
            .Should().Be("1,234,567.5 | Thursday, December 24, 2026 | 2 days ago | a and b | 2 days | en-US");
    }

    /// <summary>The order matters: UseLocalization sets the provider, so it takes the place of one that was there.</summary>
    [Fact]
    public void UseLocalizationReplacesAProviderSetBeforeIt()
    {
        var engine = new Engine(options =>
        {
            options.Culture = CultureInfo.GetCultureInfo("en-US");
            options.Intl.CldrProvider = new OwnDays();
            options.UseLocalization();
        });

        engine.Evaluate(GermanTexts).AsString()
            .Should().Be("1.234.567,5 | Donnerstag, 24. Dezember 2026 | vor 2 Tagen | a und b | 2 Tage | de");
    }

    /// <summary>Jint asks for none of them, and a host that does gets an answer as before.</summary>
    [Fact]
    public void TheObsoleteMembersStillAnswer()
    {
        ICldrProvider provider = DefaultCldrProvider.Instance;

        provider.GetCompactPatterns("en", "short")!.Patterns[3].Should().Be("{0}K");
        provider.GetCompactPatterns("de", "short").Should().BeNull();
        provider.GetDateTimePatterns("en", "full", "full").Should().BeNull();
        provider.GetLikelySubtags("de").Should().Be("de-Latn-DE");
        provider.SelectPluralCategory("en", 1, "cardinal").Should().Be("one");
        provider.SelectPluralCategory("en", 2, "ordinal").Should().Be("two");
        provider.SelectPluralCategory("pl", 2, "cardinal").Should().Be("few");
        provider.SelectPluralCategory("en", 1.5, "cardinal").Should().Be("other");
        provider.GetSupportedCalendars().Should().Contain(["gregory", "hebrew", "islamic-umalqura"]);
        provider.GetWeekInfo("en-US")!.MinimalDays.Should().Be(1);
        provider.GetWeekInfo("de-DE")!.MinimalDays.Should().Be(4);
    }

    private sealed class OwnDays : ICldrProvider
    {
        private static readonly DefaultCldrProvider Fallback = DefaultCldrProvider.Instance;

        public UnitPatterns? GetUnitPatterns(string locale, string unit, string style)
            => locale == "de" && unit == "day"
                ? new UnitPatterns { DisplayName = "Tage", One = "{0} Tag (host)", Other = "{0} Tage (host)" }
                : Fallback.GetUnitPatterns(locale, unit, style);

        public CompactPatterns? GetCompactPatterns(string locale, string style) => throw new NotSupportedException();
        public DateTimePatterns? GetDateTimePatterns(string locale, string? dateStyle, string? timeStyle) => throw new NotSupportedException();
        public string? GetLikelySubtags(string locale) => throw new NotSupportedException();
        public string SelectPluralCategory(string locale, double value, string type) => throw new NotSupportedException();
        public IReadOnlyCollection<string> GetSupportedCalendars() => throw new NotSupportedException();

        public ListPatterns? GetListPatterns(string locale, string type, string style) => Fallback.GetListPatterns(locale, type, style);
        public RelativeTimePatterns? GetRelativeTimePatterns(string locale, string unit, string style) => Fallback.GetRelativeTimePatterns(locale, unit, style);
        public string? GetRelativeTimeSpecialPhrase(string locale, string unit, int value, bool past, string style) => Fallback.GetRelativeTimeSpecialPhrase(locale, unit, value, past, style);
        public string? GetNumberingSystemDigits(string numberingSystem) => Fallback.GetNumberingSystemDigits(numberingSystem);
        public string? GetDefaultNumberingSystem(string locale) => Fallback.GetDefaultNumberingSystem(locale);
        public CurrencyData? GetCurrencyData(string locale, string currencyCode) => Fallback.GetCurrencyData(locale, currencyCode);
        public string[]? GetMonthNames(string locale, string style, string? calendar) => Fallback.GetMonthNames(locale, style, calendar);
        public string[]? GetWeekdayNames(string locale, string style) => Fallback.GetWeekdayNames(locale, style);
        public string[]? GetDayPeriods(string locale, string style, string? calendar) => Fallback.GetDayPeriods(locale, style, calendar);
        public string[]? GetEraNames(string locale, string style, string? calendar) => Fallback.GetEraNames(locale, style, calendar);
        public string? GetCurrencyDisplayName(string locale, string code) => Fallback.GetCurrencyDisplayName(locale, code);
        public WeekInfo? GetWeekInfo(string locale) => Fallback.GetWeekInfo(locale);
        public IReadOnlyCollection<string> GetSupportedCollations() => Fallback.GetSupportedCollations();
        public IReadOnlyCollection<string> GetSupportedCurrencies() => Fallback.GetSupportedCurrencies();
        public IReadOnlyCollection<string> GetSupportedNumberingSystems() => Fallback.GetSupportedNumberingSystems();
        public IReadOnlyCollection<string> GetSupportedTimeZones() => Fallback.GetSupportedTimeZones();
        public IReadOnlyCollection<string> GetSupportedUnits() => Fallback.GetSupportedUnits();
    }
}
