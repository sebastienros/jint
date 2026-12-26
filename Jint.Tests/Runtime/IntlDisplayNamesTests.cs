#nullable enable

using Jint.Native.Intl;

namespace Jint.Tests.Runtime;

/// <summary>
/// <c>Intl.DisplayNames</c> names a language, region, script, currency, calendar or date-time field in the locale's language:
/// https://tc39.es/ecma402/#sec-Intl.DisplayNames.prototype.of leaves the names to the implementation, and Jint's are CLDR's.
/// The expected values are Node 26's (ICU 78.3) unless a test says otherwise.
/// </summary>
[Parallelizable(ParallelScope.All)]
public class IntlDisplayNamesTests
{
    private const string Standard = "languageDisplay: 'standard'";
    private const string Short = "style: 'short'";
    private const string Narrow = "style: 'narrow'";
    private const string None = "fallback: 'none'";

    [TestCase("de", "language", "fr", "Französisch")]
    [TestCase("de", "script", "Cyrl", "Kyrillisch")]
    [TestCase("de", "region", "US", "Vereinigte Staaten")]
    [TestCase("de", "currency", "USD", "US-Dollar")]
    [TestCase("de", "calendar", "buddhist", "Buddhistischer Kalender")]
    [TestCase("de", "dateTimeField", "month", "Monat")]
    [TestCase("ja", "language", "fr", "フランス語")]
    [TestCase("ja", "script", "Cyrl", "キリル文字")]
    [TestCase("ja", "region", "DE", "ドイツ")]
    [TestCase("ja", "currency", "USD", "米ドル")]
    [TestCase("ja", "calendar", "buddhist", "仏暦")]
    [TestCase("ja", "dateTimeField", "month", "月")]
    [TestCase("en", "language", "fr", "French")]
    [TestCase("en", "script", "Kore", "Korean")]
    [TestCase("en", "region", "HK", "Hong Kong SAR China")]
    [TestCase("en", "currency", "XXX", "Unknown Currency")]
    [TestCase("en", "calendar", "islamic-umalqura", "Hijri Calendar (Umm al-Qura)")]
    [TestCase("en", "dateTimeField", "weekday", "day of the week")]
    [TestCase("ru", "currency", "JPY", "японская иена")]
    [TestCase("ru", "dateTimeField", "timeZoneName", "часовой пояс")]
    [TestCase("ar", "currency", "USD", "دولار أمريكي")]
    [TestCase("fr-CA", "currency", "USD", "dollar des États-Unis")]
    [TestCase("zh-TW", "region", "DE", "德國")]
    [TestCase("sr-Latn", "region", "DE", "Nemačka")]
    [TestCase("pt-PT", "language", "de", "alemão")]
    [TestCase("en-AU", "region", "US", "United States")]
    public void ANameIsInTheLocalesLanguage(string locale, string type, string code, string expected)
        => Of(locale, type, code).Should().Be(expected);

    /// <summary>The dialect display has one name for a language and its script or region where CLDR does.</summary>
    [TestCase("en", "en-GB", "British English")]
    [TestCase("en", "zh-Hans", "Simplified Chinese")]
    [TestCase("en", "nl-BE", "Flemish")]
    [TestCase("en", "es-419", "Latin American Spanish")]
    [TestCase("en", "sr-Latn-RS", "Serbian (Latin, Serbia)")]
    [TestCase("en", "ca-ES-valencia", "Catalan (Spain, Valencian)")]
    [TestCase("de", "de-AT", "Österreichisches Deutsch")]
    [TestCase("de", "zh-Hans", "Chinesisch (vereinfacht)")]
    [TestCase("de", "pt-BR", "Portugiesisch (Brasilien)")]
    [TestCase("fr", "fr-CA", "français canadien")]
    [TestCase("ar", "en-GB", "الإنجليزية (المملكة المتحدة)")]
    [TestCase("ja", "sr-Latn-RS", "セルビア語 (ラテン文字、セルビア)")]
    [TestCase("zh", "sr-Latn-RS", "塞尔维亚语（拉丁文，塞尔维亚）")]
    public void ADialectHasANameOfItsOwn(string locale, string code, string expected)
        => Of(locale, "language", code).Should().Be(expected);

    /// <summary>The standard display names every subtag by itself.</summary>
    [TestCase("en", "en-GB", "English (United Kingdom)")]
    [TestCase("en", "zh-Hans", "Chinese (Simplified)")]
    [TestCase("de", "de-CH", "Deutsch (Schweiz)")]
    [TestCase("de", "zh-Hans", "Chinesisch (Vereinfacht)")]
    [TestCase("ja", "zh-Hans-CN", "中国語 (簡体字、中国)")]
    [TestCase("zh", "zh-Hant-HK", "中文（繁体，中国香港特别行政区）")]
    public void TheStandardDisplayNamesEachSubtag(string locale, string code, string expected)
        => Of(locale, "language", code, Standard).Should().Be(expected);

    /// <summary>
    /// The dialect of a language and a script leaves the region to name:
    /// https://www.unicode.org/reports/tr35/tr35-general.html#locale_display_name_algorithm. ICU 78 answers
    /// <c>Chinese (Traditional, Taiwan)</c>, since its second lookup still has the first one's text.
    /// </summary>
    [Test]
    public void TheDialectIsTheLongestThatHasAName()
        => Of("en", "language", "zh-Hant-TW").Should().Be("Traditional Chinese (Taiwan)");

    /// <summary>Parentheses in a name become brackets where the name stands in parentheses, in the pattern's width.</summary>
    [TestCase("en", "my-MM", "Burmese (Myanmar [Burma])")]
    [TestCase("ja", "my-MM", "ミャンマー語 (ミャンマー [ビルマ])")]
    [TestCase("zh", "es-CC", "西班牙语（科科斯［基林］群岛）")]
    public void ParenthesesDoNotNest(string locale, string code, string expected)
        => Of(locale, "language", code).Should().Be(expected);

    /// <summary>
    /// A script by itself has CLDR's stand-alone name, which says more than the one that stands beside a language. ICU gives the
    /// latter for both (ICU-9301), <c>Simplified</c> and <c>Vereinfacht</c>.
    /// </summary>
    [TestCase("en", "Hans", "Simplified Han")]
    [TestCase("en", "Hant", "Traditional Han")]
    [TestCase("de", "Hans", "Vereinfachtes Chinesisch")]
    public void AScriptByItselfHasItsStandAloneName(string locale, string code, string expected)
    {
        Of(locale, "script", code).Should().Be(expected);
        Of(locale, "script", code, Short).Should().Be(expected);
    }

    /// <summary>Few names have a short form, and CLDR has no narrower one but for a field.</summary>
    [TestCase("en", "region", "US", "US", "US")]
    [TestCase("en", "region", "HK", "Hong Kong", "Hong Kong")]
    [TestCase("en", "region", "DE", "Germany", "Germany")]
    [TestCase("en", "language", "en-GB", "UK English", "UK English")]
    [TestCase("de", "language", "en-US", "Englisch (USA)", "Englisch (USA)")]
    [TestCase("ar", "language", "en-GB", "الإنجليزية المملكة المتحدة", "الإنجليزية المملكة المتحدة")]
    [TestCase("en", "script", "Cans", "UCAS", "UCAS")]
    [TestCase("en", "currency", "USD", "US Dollar", "US Dollar")]
    [TestCase("en", "calendar", "gregory", "Gregorian Calendar", "Gregorian Calendar")]
    [TestCase("en", "dateTimeField", "year", "yr.", "yr")]
    [TestCase("en", "dateTimeField", "weekday", "day of wk.", "day of wk.")]
    [TestCase("de", "dateTimeField", "era", "Ep.", "E")]
    [TestCase("ru", "dateTimeField", "minute", "мин.", "мин")]
    public void AStyleChoosesTheShorterName(string locale, string type, string code, string expectedShort, string expectedNarrow)
    {
        Of(locale, type, code, Short).Should().Be(expectedShort);
        Of(locale, type, code, Narrow).Should().Be(expectedNarrow);
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-canonicalcodefordisplaynames: a code is canonicalized before it is looked up, and it is the
    /// canonical one that comes back where there is no name. Node looks up and returns some of these as they were written.
    /// </summary>
    [TestCase("language", "ZH-hans", "Simplified Chinese")]
    [TestCase("language", "iw", "Hebrew")]
    [TestCase("language", "XX", "xx")]
    [TestCase("region", "us", "United States")]
    [TestCase("region", "xy", "XY")]
    [TestCase("script", "cYRL", "Cyrillic")]
    [TestCase("script", "xxxx", "Xxxx")]
    [TestCase("currency", "usd", "US Dollar")]
    [TestCase("currency", "qqq", "QQQ")]
    [TestCase("calendar", "BUDDHIST", "Buddhist Calendar")]
    [TestCase("calendar", "Mayan", "mayan")]
    public void ACodeIsCanonicalized(string type, string code, string expected)
        => Of("en", type, code).Should().Be(expected);

    /// <summary>A code that another took the place of has that one's name.</summary>
    [TestCase("region", "BU", "Myanmar (Burma)")]
    [TestCase("region", "UK", "United Kingdom")]
    [TestCase("region", "276", "Germany")]
    [TestCase("calendar", "islamicc", "Hijri Calendar (tabular, civil epoch)")]
    [TestCase("calendar", "ethiopic-amete-alem", "Ethiopic Amete Alem Calendar")]
    public void AReplacedCodeHasTheNameOfItsReplacement(string type, string code, string expected)
        => Of("en", type, code).Should().Be(expected);

    /// <summary>
    /// A few currencies have only the names that stand beside a number. The one of the category other then answers, where ICU
    /// gives the code.
    /// </summary>
    [TestCase("ca", "CNX", "dòlars del Banc Popular Xinès")]
    [TestCase("tok", "AFN", "mani Akan")]
    public void ACurrencyWithoutANameOfItsOwnHasTheOneBesideANumber(string locale, string code, string expected)
        => Of(locale, "currency", code).Should().Be(expected);

    /// <summary>
    /// A tag has a name if all of its subtags do, whatever the fallback. With <c>fallback: "code"</c> ICU puts a code into the
    /// name instead, <c>English (XY)</c>, but answers undefined for it with <c>"none"</c>.
    /// </summary>
    [TestCase("language", "xx")]
    [TestCase("language", "en-XY")]
    [TestCase("language", "en-Xxxx")]
    [TestCase("language", "de-abcde")]
    [TestCase("region", "XY")]
    [TestCase("script", "Xxxx")]
    [TestCase("currency", "QQQ")]
    [TestCase("calendar", "mayan")]
    public void TheFallbackAnswersForWhatHasNoName(string type, string code)
    {
        Of("en", type, code).Should().Be(code);
        Of("en", type, code, None).Should().Be("undefined");
    }

    [TestCase("language", "'zh-cmn'")]
    [TestCase("language", "'root'")]
    [TestCase("region", "'\u00df\u00df'")]
    [TestCase("region", "'\u0661\u0662\u0663'")]
    [TestCase("script", "'\u00df\u00df\u00df\u00df'")]
    [TestCase("currency", "'\u00e9\u00e9\u00e9'")]
    [TestCase("calendar", "'gregorian'")]
    [TestCase("dateTimeField", "'Month'")]
    [TestCase("language", "")]
    [TestCase("region", "")]
    [TestCase("dateTimeField", "")]
    public void ACodeOfTheWrongFormIsARangeError(string type, string argument)
        => EveryLanguage.NewEngine().Evaluate($"try {{ new Intl.DisplayNames('en', {{ type: '{type}' }}).of({argument}) }} catch (e) {{ e.name }}").AsString()
            .Should().Be("RangeError");

    /// <summary>A provider's name takes the place of CLDR's in every locale, and null is no name.</summary>
    [Test]
    public void AProviderNamesACurrency()
    {
        var engine = new Engine(options => options.Intl.CldrProvider = new Credits());

        engine.Evaluate("new Intl.DisplayNames('de', { type: 'currency' }).of('eur')").AsString().Should().Be("EUR in de");
        engine.Evaluate("new Intl.DisplayNames('de', { type: 'currency' }).of('USD')").AsString().Should().Be("US-Dollar");
        engine.Evaluate("new Intl.DisplayNames('de', { type: 'currency' }).of('JPY')").AsString().Should().Be("JPY");
        engine.Evaluate("new Intl.DisplayNames('de', { type: 'currency', fallback: 'none' }).of('JPY')").IsUndefined().Should().BeTrue();
    }

    private static string Of(string locale, string type, string code, string options = "")
        => EveryLanguage.NewEngine().Evaluate($"String(new Intl.DisplayNames('{locale}', {{ type: '{type}', {options} }}).of('{code}'))").AsString();

    private sealed class Credits() : DefaultCldrProvider(EveryLanguage.Provider)
    {
        public override string? GetCurrencyDisplayName(string locale, string code) => code switch
        {
            "EUR" => code + " in " + locale,
            "JPY" => null,
            _ => base.GetCurrencyDisplayName(locale, code)
        };
    }
}
