#nullable enable

using System.Globalization;

namespace Jint.Tests.Runtime;

/// <summary>
/// A service whose data is CLDR's negotiates a tag against the locales that data serves - cldr-json's, CLDR's
/// default-content ones and their script-less forms (https://tc39.es/ecma402/#sec-resolvelocale's [[AvailableLocales]]) -
/// not against the cultures the host's .NET has, so the answer is the same on every platform. Intl.PluralRules negotiates
/// against the locales CLDR gives plural rules, and Intl.Collator, which still compares with .NET, against .NET's cultures.
/// Every expected value is what Node 26 (ICU 78.3, CLDR 48) answers.
/// </summary>
public class IntlLocaleNegotiationTests
{
    private static Engine NewEngine() => EveryLanguage.NewEngine(options => options.Culture = CultureInfo.GetCultureInfo("en-US"));

    [Theory]
    [InlineData("en-CZ", "en-CZ")]
    [InlineData("kk-Arab", "kk-Arab")]
    [InlineData("kok-Latn", "kok-Latn")]
    [InlineData("ku", "ku")]
    [InlineData("yue", "yue")]
    [InlineData("blo", "blo")]
    [InlineData("ar-EH", "ar-EH")]
    [InlineData("en-US", "en-US")]
    [InlineData("zh-TW", "zh-TW")]
    [InlineData("zh-HK", "zh-HK")]
    [InlineData("sr-RS", "sr-RS")]
    [InlineData("pa-PK", "pa-PK")]
    [InlineData("uz-UZ", "uz-UZ")]
    [InlineData("en-ZZ", "en")]
    public void AFormatterResolvesTheLocaleCldrServes(string requested, string expected)
    {
        var engine = NewEngine();
        foreach (var service in new[] { "DateTimeFormat", "NumberFormat", "RelativeTimeFormat" })
        {
            engine.Evaluate($"new Intl.{service}('{requested}').resolvedOptions().locale").AsString()
                .Should().Be(expected, "Intl.{0} negotiates against the CLDR locales", service);
        }
    }

    /// <summary>A locale .NET lacks now writes its own data rather than the default locale's English.</summary>
    [Theory]
    [InlineData("en-CZ", "2 yr ago")]
    [InlineData("yue", "2 年前")]
    [InlineData("ku", "berî 2 salan")]
    [InlineData("kk-Arab", "2 جىل بۇرىن")]
    [InlineData("kok-Latn", "2 vorsam adim")]
    [InlineData("zh-TW", "2 年前")]
    public void ALocaleDotNetLacksWritesItsOwnData(string locale, string expected)
    {
        NewEngine().Evaluate($"new Intl.RelativeTimeFormat('{locale}', {{ style: 'short' }}).format(-2, 'year')").AsString()
            .Should().Be(expected);
    }

    [Fact]
    public void SupportedLocalesOfAnswersFromTheSameLocales()
    {
        NewEngine().Evaluate("Intl.DateTimeFormat.supportedLocalesOf(['ku', 'yue', 'en-CZ', 'zz', 'kk-Arab']).join()").AsString()
            .Should().Be("ku,yue,en-CZ,kk-Arab");
    }

    /// <summary>Plural rules are CLDR's per language but for a few locales, so a region resolves to its language's rules.</summary>
    [Theory]
    [InlineData("af-NA", "af")]
    [InlineData("en-US", "en")]
    [InlineData("pt-PT", "pt-PT")]
    [InlineData("pt-BR", "pt")]
    [InlineData("kok-Latn-IN", "kok-Latn")]
    [InlineData("zh-TW", "zh")]
    [InlineData("sr-Latn-RS", "sr")]
    [InlineData("agq", "en-US")]
    public void PluralRulesResolvesTheLocaleItsRulesAreFor(string requested, string expected)
    {
        NewEngine().Evaluate($"new Intl.PluralRules('{requested}').resolvedOptions().locale").AsString().Should().Be(expected);
    }

    [Fact]
    public void PluralRulesSupportsTheLocalesCldrGivesRules()
    {
        NewEngine().Evaluate("Intl.PluralRules.supportedLocalesOf(['af-NA', 'agq', 'yue', 'und']).join()").AsString().Should().Be("af-NA,yue");
    }

    /// <summary>
    /// Intl.Collator still negotiates against .NET's cultures, whose names on ICU include <c>zh-Hant-TW</c> but not
    /// <c>zh-TW</c>; the script-less form keeps a Traditional Chinese region from truncating to Simplified <c>zh</c>.
    /// </summary>
    [Theory]
    [InlineData("zh-TW")]
    [InlineData("zh-HK")]
    public void ACollatorKeepsAChineseRegion(string locale)
    {
        NewEngine().Evaluate($"new Intl.Collator('{locale}').resolvedOptions().locale").AsString().Should().Be(locale);
    }
}
