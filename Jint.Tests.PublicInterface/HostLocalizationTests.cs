#nullable enable

using System.Globalization;
using System.Reflection;
using Jint.Native.Intl;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// The languages a host gets: English from Jint alone, and every one of CLDR's with <c>UseLocalization</c> of the package
/// <c>Jint.Localization</c>. <see cref="HostLocalizationTimeZoneTests"/> has the time zones.
/// </summary>
public class HostLocalizationTests
{
    private const string TextsOfALocale = """
        (locale => {
            const date = new Date(Date.UTC(2026, 11, 24, 15, 30, 5));
            return [
                (1234567.5).toLocaleString(locale),
                date.toLocaleDateString(locale),
                new Intl.DateTimeFormat(locale, { dateStyle: "full" }).format(date),
                new Intl.NumberFormat(locale, { style: "currency", currency: "EUR", currencyDisplay: "name" }).format(2),
                new Intl.NumberFormat(locale, { style: "unit", unit: "day", unitDisplay: "long" }).format(2),
                new Intl.NumberFormat(locale, { notation: "compact", compactDisplay: "long" }).format(2000000),
                new Intl.ListFormat(locale).format(["a", "b"]),
                new Intl.RelativeTimeFormat(locale).format(-2, "day"),
                new Intl.DisplayNames(locale, { type: "region" }).of("FR"),
                new Intl.DurationFormat(locale, { style: "long" }).format({ hours: 2 }),
            ].join("\n");
        })
        """;

    private const string English = """
        1,234,567.5
        12/24/2026
        Thursday, December 24, 2026
        2.00 euros
        2 days
        2 million
        a and b
        2 days ago
        France
        2 hours
        """;

    private const string German = """
        1.234.567,5
        24.12.2026
        Donnerstag, 24. Dezember 2026
        2,00 Euro
        2 Tage
        2 Millionen
        a und b
        vor 2 Tagen
        Frankreich
        2 Stunden
        """;

    private const string ResolvedLocales = """
        (locale => [
            Intl.DateTimeFormat, Intl.NumberFormat, Intl.ListFormat, Intl.RelativeTimeFormat, Intl.DurationFormat
        ].map(service => new service(locale).resolvedOptions().locale)
            .concat(new Intl.DisplayNames(locale, { type: "region" }).resolvedOptions().locale)
            .join())
        """;

    private static Engine NewEngine(bool localized = false, string culture = "en-US") => new(options =>
    {
        options.TimeZone = TimeZoneInfo.Utc;
        options.Culture = CultureInfo.GetCultureInfo(culture);
        if (localized)
        {
            options.UseLocalization();
        }
    });

    private static Engine NewEngine(ICldrProvider provider) => new(options =>
    {
        options.TimeZone = TimeZoneInfo.Utc;
        options.Culture = CultureInfo.GetCultureInfo("en-US");
        options.Intl.CldrProvider = provider;
    });

    private static ICldrProvider LocalizedProvider => new Options().UseLocalization().Intl.CldrProvider;

    private static string Texts(Engine engine, string locale) => Lines(engine.Evaluate($"{TextsOfALocale}({locale})").AsString());

    private static string Lines(string text) => text.Replace("\r\n", "\n");

    [Test]
    public void WithoutThePackageAnotherLanguageIsWrittenInEnglish()
    {
        var engine = NewEngine();

        Texts(engine, "'de'").Should().Be(Lines(English));
        engine.Evaluate($"{ResolvedLocales}('de')").AsString().Should().Be("en-US,en-US,en-US,en-US,en-US,en-US");
    }

    [Test]
    public void WithoutThePackageTheCultureOfAnotherLanguageIsWrittenInEnglish()
    {
        var engine = NewEngine(culture: "de-DE");

        Texts(engine, "undefined").Should().Be(Lines(English));
        engine.Evaluate($"{ResolvedLocales}()").AsString().Should().Be("en-US,en-US,en-US,en-US,en-US,en-US");
        engine.Evaluate("new Date(Date.UTC(2026, 11, 24)).toLocaleString()").AsString().Should().Be("12/24/2026, 12:00:00 AM");
        engine.Evaluate("Temporal.PlainDate.from('2026-12-24').toLocaleString()").AsString().Should().Be("12/24/2026");
    }

    [Test]
    public void WithThePackageAnotherLanguageIsWrittenInItself()
    {
        var engine = NewEngine(localized: true);

        Texts(engine, "'de'").Should().Be(Lines(German));
        Texts(engine, "undefined").Should().Be(Lines(English));
        engine.Evaluate($"{ResolvedLocales}('de')").AsString().Should().Be("de,de,de,de,de,de");
    }

    [Test]
    public void WithThePackageTheCultureOfAnotherLanguageIsWrittenInIt()
    {
        var engine = NewEngine(localized: true, culture: "de-DE");

        Texts(engine, "undefined").Should().Be(Lines(German));
        engine.Evaluate($"{ResolvedLocales}()").AsString().Should().Be("de-DE,de-DE,de-DE,de-DE,de-DE,de-DE");
    }

    /// <summary>
    /// The choice belongs to an engine and not to the process, whichever comes first and with a date pattern that both have
    /// already resolved for the same tag.
    /// </summary>
    [Test]
    public void EnginesWithAndWithoutThePackageRunSideBySide()
    {
        var english = NewEngine();
        var full = NewEngine(localized: true);

        for (var i = 0; i < 2; i++)
        {
            Texts(english, "'de-AT'").Should().Be(Lines(English));
            Texts(full, "'de'").Should().Be(Lines(German));
            Texts(full, "'de-AT'").Should().Contain("Donnerstag, 24. Dezember 2026");
            Texts(english, "'de'").Should().Be(Lines(English));
        }

        Texts(NewEngine(), "'de'").Should().Be(Lines(English));
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-lookupsupportedlocales: a locale without data is not supported, and the first requested one
    /// that has data is used.
    /// </summary>
    [Test]
    public void OnlyALocaleWithDataIsSupported()
    {
        const string Script = """
            JSON.stringify([Intl.DateTimeFormat, Intl.NumberFormat, Intl.ListFormat, Intl.RelativeTimeFormat, Intl.DurationFormat, Intl.DisplayNames]
                .map(service => service.supportedLocalesOf(["de", "en-GB", "zh-Hant-TW", "en"]).join()))
            """;

        NewEngine().Evaluate(Script).AsString()
            .Should().Be("""["en-GB,en","en-GB,en","en-GB,en","en-GB,en","en-GB,en","en-GB,en"]""");
        NewEngine(localized: true).Evaluate(Script).AsString()
            .Should().Be("""["de,en-GB,zh-Hant-TW,en","de,en-GB,zh-Hant-TW,en","de,en-GB,zh-Hant-TW,en","de,en-GB,zh-Hant-TW,en","de,en-GB,zh-Hant-TW,en","de,en-GB,zh-Hant-TW,en"]""");

        const string Date = "new Date(Date.UTC(2026, 11, 24)).toLocaleDateString(['de', 'en-GB'])";
        NewEngine().Evaluate(Date).AsString().Should().Be("24/12/2026", "en-GB is the first with data");
        NewEngine(localized: true).Evaluate(Date).AsString().Should().Be("24.12.2026");
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-resolvelocale: the keywords that count are those of the requested locale that matched. The
    /// default locale has none.
    /// </summary>
    [TestCase("new Intl.NumberFormat('ar-EG-u-nu-arab').format(12)", "12", "\u0661\u0662")]
    [TestCase("new Intl.NumberFormat('ar-EG-u-nu-arab').resolvedOptions().locale", "en-US", "ar-EG-u-nu-arab")]
    [TestCase("new Intl.NumberFormat(['ar-EG-u-nu-arab', 'en-GB']).format(12)", "12", "\u0661\u0662")]
    [TestCase("new Intl.NumberFormat(['de', 'ar-EG-u-nu-arab', 'en-GB-u-nu-thai']).format(12)", "\u0e51\u0e52", "12")]
    [TestCase("new Intl.RelativeTimeFormat('ar-EG-u-nu-arab').resolvedOptions().numberingSystem", "latn", "arab")]
    [TestCase("new Intl.DurationFormat('ar-EG-u-nu-arab').resolvedOptions().numberingSystem", "latn", "arab")]
    [TestCase("new Intl.DateTimeFormat('th-TH-u-ca-buddhist-nu-thai').resolvedOptions().calendar", "gregory", "buddhist")]
    [TestCase("new Intl.DateTimeFormat('th-TH-u-ca-buddhist-nu-thai').resolvedOptions().numberingSystem", "latn", "thai")]
    [TestCase("new Intl.DateTimeFormat('de-u-hc-h23', { hour: 'numeric' }).resolvedOptions().hourCycle", "h12", "h23")]
    [TestCase("new Intl.DateTimeFormat(['de-u-hc-h12', 'en-GB'], { hour: 'numeric' }).resolvedOptions().hourCycle", "h23", "h12")]
    public void TheKeywordsOfALocaleWithoutDataDoNotApply(string script, string withoutThePackage, string withThePackage)
    {
        NewEngine().Evaluate(script).AsString().Should().Be(withoutThePackage);
        NewEngine(localized: true).Evaluate(script).AsString().Should().Be(withThePackage);
    }

    /// <summary>
    /// What writes no text of CLDR's needs no data of the language, so it knows every one without the package.
    /// </summary>
    [TestCase("new Intl.PluralRules('pl').select(2)", "few")]
    [TestCase("new Intl.PluralRules('pl').resolvedOptions().locale", "pl")]
    [TestCase("new Intl.Collator('sv').resolvedOptions().locale", "sv")]
    [TestCase("['z', 'ä', 'a'].sort(new Intl.Collator('sv').compare).join()", "a,z,ä")]
    [TestCase("new Intl.Segmenter('ja').resolvedOptions().locale", "ja")]
    [TestCase("Intl.Segmenter.supportedLocalesOf(['ja', 'de']).join()", "ja,de")]
    [TestCase("new Intl.Locale('ar-EG').getNumberingSystems().join()", "arab")]
    [TestCase("new Intl.Locale('fa').getTextInfo().direction", "rtl")]
    [TestCase("new Intl.Locale('zh-TW').maximize().toString()", "zh-Hant-TW")]
    [TestCase("'I'.toLocaleLowerCase('tr')", "ı")]
    public void WhatWritesNoTextKnowsEveryLanguage(string script, string expected)
    {
        NewEngine().Evaluate(script).AsString().Should().Be(expected);
        NewEngine(localized: true).Evaluate(script).AsString().Should().Be(expected);
    }

    [Test]
    public void WhatWritesNoTextKnowsTheCultureOfTheEngine()
    {
        var engine = NewEngine(culture: "pl-PL");

        engine.Evaluate("new Intl.PluralRules().select(2)").AsString().Should().Be("few");
        engine.Evaluate("[new Intl.PluralRules(), new Intl.Collator(), new Intl.Segmenter()].map(s => s.resolvedOptions().locale).join()")
            .AsString().Should().Be("pl-PL,pl-PL,pl-PL");
    }

    /// <summary>
    /// The provider of the package has no public type, so a host's own is built on the instance the package installed.
    /// </summary>
    [Test]
    public void AProviderBuiltOnThePackagesKeepsEveryLanguage()
    {
        var engine = new Engine(options =>
        {
            options.TimeZone = TimeZoneInfo.Utc;
            options.UseLocalization();
            options.Intl.CldrProvider = new Thalers(options.Intl.CldrProvider);
        });

        engine.Evaluate("new Intl.NumberFormat('de', { style: 'currency', currency: 'EUR' }).format(2)").AsString().Should().Be("2,00\u00a0Taler");
        engine.Evaluate("new Intl.ListFormat('de').format(['a', 'b'])").AsString().Should().Be("a und b");
        engine.Evaluate("new Date(Date.UTC(2026, 11, 24)).toLocaleDateString('de', { dateStyle: 'full' })")
            .AsString().Should().Be("Donnerstag, 24. Dezember 2026");
    }

    [Test]
    public void AProviderThatDerivesFromTheDefaultOneIsEnglish()
    {
        var engine = NewEngine(new Shouted());

        engine.Evaluate("new Intl.DisplayNames('de', { type: 'currency' }).of('EUR')").AsString().Should().Be("EURO!");
        engine.Evaluate("new Intl.ListFormat('de').format(['a', 'b'])").AsString().Should().Be("a and b");
        engine.Evaluate("new Intl.ListFormat('de').resolvedOptions().locale").AsString().Should().Be("en-US");
    }

    /// <summary>
    /// A provider built on another one takes its texts and not what it overrides, and one that is not Jint's has English below it.
    /// </summary>
    [Test]
    public void AProviderBuiltOnAHostsOwnHasTheTextsBelowThat()
    {
        var overLocalized = NewEngine(new Shouted(new Thalers(LocalizedProvider)));
        overLocalized.Evaluate("new Intl.DisplayNames('de', { type: 'currency' }).of('JPY')").AsString().Should().Be("JAPANISCHER YEN!");
        overLocalized.Evaluate("new Intl.NumberFormat('de', { style: 'currency', currency: 'EUR' }).format(2)").AsString().Should().Be("2,00\u00a0€");

        var overScratch = NewEngine(new Shouted(new OneListPattern()));
        overScratch.Evaluate("new Intl.DisplayNames('de', { type: 'currency' }).of('JPY')").AsString().Should().Be("JAPANESE YEN!");
        overScratch.Evaluate("new Intl.ListFormat('de').format(['a', 'b'])").AsString().Should().Be("a and b");
    }

    /// <summary>
    /// A provider that derives from no class of Jint's has English below it, for what it has no answer for and for what it is not asked.
    /// </summary>
    [Test]
    public void AProviderWrittenFromScratchHasEnglishBelowIt()
    {
        var engine = NewEngine(new OneListPattern());

        engine.Evaluate("new Intl.DateTimeFormat('de').resolvedOptions().locale").AsString().Should().Be("en-US");
        engine.Evaluate("new Date(Date.UTC(2026, 11, 24)).toLocaleDateString('de', { dateStyle: 'full' })")
            .AsString().Should().Be("Thursday, December 24, 2026");
        engine.Evaluate("new Intl.RelativeTimeFormat('de').format(-2, 'day')").AsString().Should().Be("2 days ago");
        engine.Evaluate("new Intl.RelativeTimeFormat('en-GB', { style: 'short' }).format(-2, 'year')").AsString().Should().Be("2 yr ago");
        engine.Evaluate("new Intl.ListFormat('de').format(['a', 'b'])").AsString().Should().Be("a + b", "that is its own answer");
    }

    /// <summary>
    /// Set after <c>UseLocalization</c>, such a provider keeps every language: it has none of its own to put in their place.
    /// </summary>
    [Test]
    public void AProviderWrittenFromScratchKeepsTheLanguagesOfTheOneItReplaces()
    {
        var engine = new Engine(options =>
        {
            options.TimeZone = TimeZoneInfo.Utc;
            options.Culture = CultureInfo.GetCultureInfo("en-US");
            options.UseLocalization();
            options.Intl.CldrProvider = new OneListPattern();
        });

        engine.Evaluate("new Intl.DateTimeFormat('de').resolvedOptions().locale").AsString().Should().Be("de");
        engine.Evaluate("new Date(Date.UTC(2026, 11, 24)).toLocaleDateString('de', { dateStyle: 'full' })")
            .AsString().Should().Be("Donnerstag, 24. Dezember 2026");
        engine.Evaluate("new Intl.RelativeTimeFormat('de').format(-2, 'day')").AsString().Should().Be("vor 2 Tagen");
        engine.Evaluate("new Intl.RelativeTimeFormat('de').formatToParts(-2, 'day').map(p => p.value).join('')").AsString().Should().Be("vor 2 Tagen");
        engine.Evaluate("new Intl.RelativeTimeFormat('de', { numeric: 'auto' }).format(-1, 'day')").AsString().Should().Be("gestern");
        engine.Evaluate("new Intl.ListFormat('de').format(['a', 'b'])").AsString().Should().Be("a + b", "that is its own answer");
    }

    /// <summary>
    /// A host that calls the provider itself, past the negotiation script goes through.
    /// </summary>
    [Test]
    public void AProviderAnswersInItsOwnLanguages()
    {
        DefaultCldrProvider.Instance.GetListPatterns("de", "conjunction", "long")!.Two.Should().Be("{0} and {1}");
        DefaultCldrProvider.Instance.GetCurrencyDisplayName("ja", "USD").Should().Be("US Dollar");
        DefaultCldrProvider.Instance.GetUnitPatterns("xx-unknown", "day", "long")!.Other.Should().Be("{0} days");
        LocalizedProvider.GetListPatterns("de", "conjunction", "long")!.Two.Should().Be("{0} und {1}");
        LocalizedProvider.GetCurrencyDisplayName("ja", "USD").Should().Be("米ドル");
    }

    /// <summary>
    /// Everything the package adds to a host's vocabulary. What it is made of can change as long as this stays.
    /// </summary>
    [Test]
    public void ThePackageHasOnePublicMethod()
    {
        var type = typeof(LocalizationExtensions).Assembly.GetExportedTypes().Should().ContainSingle().Subject;
        type.FullName.Should().Be("Jint.LocalizationExtensions");

        const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        type.GetMembers(Declared)
            .Where(member => member is FieldInfo { IsPublic: true } or FieldInfo { IsFamily: true } or MethodBase { IsPublic: true } or MethodBase { IsFamily: true })
            .Select(member => member.ToString())
            .Should().Equal("Jint.Options UseLocalization(Jint.Options)");
    }

    /// <summary>
    /// The package is compiled against Jint for .NET Standard 2.0 and runs with every other build of it. Those lack the members
    /// Jint adds only where .NET has none of the name, and a reference to such a one fails when it is first used.
    /// </summary>
    [Test]
    public void EveryMemberThePackageUsesExistsInThisBuildOfJint()
    {
        const int FirstMemberReference = 0x0A000001;
        var module = typeof(LocalizationExtensions).Module;
        var ofJint = 0;
        for (var token = FirstMemberReference; ; token++)
        {
            MemberInfo? member;
            try
            {
                member = module.ResolveMember(token);
            }
            catch (ArgumentOutOfRangeException)
            {
                break;
            }

            member.Should().NotBeNull();
            if (member!.Module.Assembly == typeof(Engine).Assembly)
            {
                ofJint++;
            }
        }

        ofJint.Should().BeGreaterThan(5);
    }

    [Test]
    public void OptionsThatAnEngineReadCannotBeLocalizedAnymore()
    {
        var options = new Options();
        _ = new Engine(options);

        options.Invoking(o => o.UseLocalization()).Should().Throw<InvalidOperationException>();
    }

    private sealed class Thalers(ICldrProvider localeData) : DefaultCldrProvider(localeData)
    {
        public override CurrencyData? GetCurrencyData(string locale, string currencyCode)
            => new() { Symbol = "Taler", DisplayName = "Taler" };
    }

    private sealed class Shouted : DefaultCldrProvider
    {
        public Shouted()
        {
        }

        public Shouted(ICldrProvider localeData) : base(localeData)
        {
        }

        public override string? GetCurrencyDisplayName(string locale, string code)
            => base.GetCurrencyDisplayName(locale, code)?.ToUpperInvariant() + "!";
    }

    /// <summary>Implements the interface itself, and answers with one pattern of its own and no other text.</summary>
    private sealed class OneListPattern : ICldrProvider
    {
        public ListPatterns? GetListPatterns(string locale, string type, string style)
            => new() { Start = "{0} + {1}", Middle = "{0} + {1}", End = "{0} + {1}", Two = "{0} + {1}" };

        public RelativeTimePatterns? GetRelativeTimePatterns(string locale, string unit, string style) => null;
        public string? GetRelativeTimeSpecialPhrase(string locale, string unit, int value, bool past, string style) => null;
        public string? GetNumberingSystemDigits(string numberingSystem) => null;
        public string? GetDefaultNumberingSystem(string locale) => null;
        public CurrencyData? GetCurrencyData(string locale, string currencyCode) => null;
        public UnitPatterns? GetUnitPatterns(string locale, string unit, string style) => null;
        public string? GetDefaultCalendar(string locale) => null;
        public string[]? GetMonthNames(string locale, string style, string? calendar) => null;
        public string[]? GetWeekdayNames(string locale, string style) => null;
        public string[]? GetDayPeriods(string locale, string style, string? calendar) => null;
        public string[]? GetEraNames(string locale, string style, string? calendar) => null;
        public string? GetCurrencyDisplayName(string locale, string code) => null;
        public WeekInfo? GetWeekInfo(string locale) => null;
        public string[]? GetHourCycles(string locale) => null;
        public string[]? GetCalendars(string locale) => null;
        public IReadOnlyCollection<string> GetSupportedCollations() => [];
        public IReadOnlyCollection<string> GetSupportedCurrencies() => [];
        public IReadOnlyCollection<string> GetSupportedNumberingSystems() => ["latn"];
        public IReadOnlyCollection<string> GetSupportedTimeZones() => [];
        public IReadOnlyCollection<string> GetSupportedUnits() => [];
    }
}
