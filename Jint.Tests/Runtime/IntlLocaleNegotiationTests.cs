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

    [TestCase("en-CZ", "en-CZ")]
    [TestCase("kk-Arab", "kk-Arab")]
    [TestCase("kok-Latn", "kok-Latn")]
    [TestCase("ku", "ku")]
    [TestCase("yue", "yue")]
    [TestCase("blo", "blo")]
    [TestCase("ar-EH", "ar-EH")]
    [TestCase("en-US", "en-US")]
    [TestCase("zh-TW", "zh-TW")]
    [TestCase("zh-HK", "zh-HK")]
    [TestCase("sr-RS", "sr-RS")]
    [TestCase("pa-PK", "pa-PK")]
    [TestCase("uz-UZ", "uz-UZ")]
    [TestCase("en-ZZ", "en")]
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
    [TestCase("en-CZ", "2 yr ago")]
    [TestCase("yue", "2 年前")]
    [TestCase("ku", "berî 2 salan")]
    [TestCase("kk-Arab", "2 جىل بۇرىن")]
    [TestCase("kok-Latn", "2 vorsam adim")]
    [TestCase("zh-TW", "2 年前")]
    public void ALocaleDotNetLacksWritesItsOwnData(string locale, string expected)
    {
        NewEngine().Evaluate($"new Intl.RelativeTimeFormat('{locale}', {{ style: 'short' }}).format(-2, 'year')").AsString()
            .Should().Be(expected);
    }

    [Test]
    public void SupportedLocalesOfAnswersFromTheSameLocales()
    {
        NewEngine().Evaluate("Intl.DateTimeFormat.supportedLocalesOf(['ku', 'yue', 'en-CZ', 'zz', 'kk-Arab']).join()").AsString()
            .Should().Be("ku,yue,en-CZ,kk-Arab");
    }

    /// <summary>Plural rules are CLDR's per language but for a few locales, so a region resolves to its language's rules.</summary>
    [TestCase("af-NA", "af")]
    [TestCase("en-US", "en")]
    [TestCase("pt-PT", "pt-PT")]
    [TestCase("pt-BR", "pt")]
    [TestCase("kok-Latn-IN", "kok-Latn")]
    [TestCase("zh-TW", "zh")]
    [TestCase("sr-Latn-RS", "sr")]
    [TestCase("agq", "en-US")]
    public void PluralRulesResolvesTheLocaleItsRulesAreFor(string requested, string expected)
    {
        NewEngine().Evaluate($"new Intl.PluralRules('{requested}').resolvedOptions().locale").AsString().Should().Be(expected);
    }

    [Test]
    public void PluralRulesSupportsTheLocalesCldrGivesRules()
    {
        NewEngine().Evaluate("Intl.PluralRules.supportedLocalesOf(['af-NA', 'agq', 'yue', 'und']).join()").AsString().Should().Be("af-NA,yue");
    }

    /// <summary>
    /// Intl.Collator still negotiates against .NET's cultures, whose names on ICU include <c>zh-Hant-TW</c> but not
    /// <c>zh-TW</c>; the script-less form keeps a Traditional Chinese region from truncating to Simplified <c>zh</c>.
    /// </summary>
    [TestCase("zh-TW")]
    [TestCase("zh-HK")]
    public void ACollatorKeepsAChineseRegion(string locale)
    {
        NewEngine().Evaluate($"new Intl.Collator('{locale}').resolvedOptions().locale").AsString().Should().Be(locale);
    }
}
