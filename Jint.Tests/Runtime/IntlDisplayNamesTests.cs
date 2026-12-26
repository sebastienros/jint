#nullable enable

using Jint.Native.Intl;

namespace Jint.Tests.Runtime;

/// <summary>
/// <c>Intl.DisplayNames</c> names a language, region, script, currency, calendar or date-time field in the locale's language:
/// https://tc39.es/ecma402/#sec-Intl.DisplayNames.prototype.of leaves the names to the implementation, and Jint's are CLDR's.
/// The expected values are Node 26's (ICU 78.3) unless a test says otherwise.
/// </summary>
public class IntlDisplayNamesTests
{
    private const string Standard = "languageDisplay: 'standard'";
    private const string Short = "style: 'short'";
    private const string Narrow = "style: 'narrow'";
    private const string None = "fallback: 'none'";

    [Theory]
    [InlineData("de", "language", "fr", "Französisch")]
    [InlineData("de", "script", "Cyrl", "Kyrillisch")]
    [InlineData("de", "region", "US", "Vereinigte Staaten")]
    [InlineData("de", "currency", "USD", "US-Dollar")]
    [InlineData("de", "calendar", "buddhist", "Buddhistischer Kalender")]
    [InlineData("de", "dateTimeField", "month", "Monat")]
    [InlineData("ja", "language", "fr", "フランス語")]
    [InlineData("ja", "script", "Cyrl", "キリル文字")]
    [InlineData("ja", "region", "DE", "ドイツ")]
    [InlineData("ja", "currency", "USD", "米ドル")]
    [InlineData("ja", "calendar", "buddhist", "仏暦")]
    [InlineData("ja", "dateTimeField", "month", "月")]
    [InlineData("en", "language", "fr", "French")]
    [InlineData("en", "script", "Kore", "Korean")]
    [InlineData("en", "region", "HK", "Hong Kong SAR China")]
    [InlineData("en", "currency", "XXX", "Unknown Currency")]
    [InlineData("en", "calendar", "islamic-umalqura", "Hijri Calendar (Umm al-Qura)")]
    [InlineData("en", "dateTimeField", "weekday", "day of the week")]
    [InlineData("ru", "currency", "JPY", "японская иена")]
    [InlineData("ru", "dateTimeField", "timeZoneName", "часовой пояс")]
    [InlineData("ar", "currency", "USD", "دولار أمريكي")]
    [InlineData("fr-CA", "currency", "USD", "dollar des États-Unis")]
    [InlineData("zh-TW", "region", "DE", "德國")]
    [InlineData("sr-Latn", "region", "DE", "Nemačka")]
    [InlineData("pt-PT", "language", "de", "alemão")]
    [InlineData("en-AU", "region", "US", "United States")]
    public void ANameIsInTheLocalesLanguage(string locale, string type, string code, string expected)
        => Of(locale, type, code).Should().Be(expected);

    /// <summary>The dialect display has one name for a language and its script or region where CLDR does.</summary>
    [Theory]
    [InlineData("en", "en-GB", "British English")]
    [InlineData("en", "zh-Hans", "Simplified Chinese")]
    [InlineData("en", "nl-BE", "Flemish")]
    [InlineData("en", "es-419", "Latin American Spanish")]
    [InlineData("en", "sr-Latn-RS", "Serbian (Latin, Serbia)")]
    [InlineData("en", "ca-ES-valencia", "Catalan (Spain, Valencian)")]
    [InlineData("de", "de-AT", "Österreichisches Deutsch")]
    [InlineData("de", "zh-Hans", "Chinesisch (vereinfacht)")]
    [InlineData("de", "pt-BR", "Portugiesisch (Brasilien)")]
    [InlineData("fr", "fr-CA", "français canadien")]
    [InlineData("ar", "en-GB", "الإنجليزية (المملكة المتحدة)")]
    [InlineData("ja", "sr-Latn-RS", "セルビア語 (ラテン文字、セルビア)")]
    [InlineData("zh", "sr-Latn-RS", "塞尔维亚语（拉丁文，塞尔维亚）")]
    public void ADialectHasANameOfItsOwn(string locale, string code, string expected)
        => Of(locale, "language", code).Should().Be(expected);

    /// <summary>The standard display names every subtag by itself.</summary>
    [Theory]
    [InlineData("en", "en-GB", "English (United Kingdom)")]
    [InlineData("en", "zh-Hans", "Chinese (Simplified)")]
    [InlineData("de", "de-CH", "Deutsch (Schweiz)")]
    [InlineData("de", "zh-Hans", "Chinesisch (Vereinfacht)")]
    [InlineData("ja", "zh-Hans-CN", "中国語 (簡体字、中国)")]
    [InlineData("zh", "zh-Hant-HK", "中文（繁体，中国香港特别行政区）")]
    public void TheStandardDisplayNamesEachSubtag(string locale, string code, string expected)
        => Of(locale, "language", code, Standard).Should().Be(expected);

    /// <summary>
    /// The dialect of a language and a script leaves the region to name:
    /// https://www.unicode.org/reports/tr35/tr35-general.html#locale_display_name_algorithm. ICU 78 answers
    /// <c>Chinese (Traditional, Taiwan)</c>, since its second lookup still has the first one's text.
    /// </summary>
    [Fact]
    public void TheDialectIsTheLongestThatHasAName()
        => Of("en", "language", "zh-Hant-TW").Should().Be("Traditional Chinese (Taiwan)");

    /// <summary>Parentheses in a name become brackets where the name stands in parentheses, in the pattern's width.</summary>
    [Theory]
    [InlineData("en", "my-MM", "Burmese (Myanmar [Burma])")]
    [InlineData("ja", "my-MM", "ミャンマー語 (ミャンマー [ビルマ])")]
    [InlineData("zh", "es-CC", "西班牙语（科科斯［基林］群岛）")]
    public void ParenthesesDoNotNest(string locale, string code, string expected)
        => Of(locale, "language", code).Should().Be(expected);

    /// <summary>
    /// A script by itself has CLDR's stand-alone name, which says more than the one that stands beside a language. ICU gives the
    /// latter for both (ICU-9301), <c>Simplified</c> and <c>Vereinfacht</c>.
    /// </summary>
    [Theory]
    [InlineData("en", "Hans", "Simplified Han")]
    [InlineData("en", "Hant", "Traditional Han")]
    [InlineData("de", "Hans", "Vereinfachtes Chinesisch")]
    public void AScriptByItselfHasItsStandAloneName(string locale, string code, string expected)
    {
        Of(locale, "script", code).Should().Be(expected);
        Of(locale, "script", code, Short).Should().Be(expected);
    }

    /// <summary>Few names have a short form, and CLDR has no narrower one but for a field.</summary>
    [Theory]
    [InlineData("en", "region", "US", "US", "US")]
    [InlineData("en", "region", "HK", "Hong Kong", "Hong Kong")]
    [InlineData("en", "region", "DE", "Germany", "Germany")]
    [InlineData("en", "language", "en-GB", "UK English", "UK English")]
    [InlineData("de", "language", "en-US", "Englisch (USA)", "Englisch (USA)")]
    [InlineData("ar", "language", "en-GB", "الإنجليزية المملكة المتحدة", "الإنجليزية المملكة المتحدة")]
    [InlineData("en", "script", "Cans", "UCAS", "UCAS")]
    [InlineData("en", "currency", "USD", "US Dollar", "US Dollar")]
    [InlineData("en", "calendar", "gregory", "Gregorian Calendar", "Gregorian Calendar")]
    [InlineData("en", "dateTimeField", "year", "yr.", "yr")]
    [InlineData("en", "dateTimeField", "weekday", "day of wk.", "day of wk.")]
    [InlineData("de", "dateTimeField", "era", "Ep.", "E")]
    [InlineData("ru", "dateTimeField", "minute", "мин.", "мин")]
    public void AStyleChoosesTheShorterName(string locale, string type, string code, string expectedShort, string expectedNarrow)
    {
        Of(locale, type, code, Short).Should().Be(expectedShort);
        Of(locale, type, code, Narrow).Should().Be(expectedNarrow);
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-canonicalcodefordisplaynames: a code is canonicalized before it is looked up, and it is the
    /// canonical one that comes back where there is no name. Node looks up and returns some of these as they were written.
    /// </summary>
    [Theory]
    [InlineData("language", "ZH-hans", "Simplified Chinese")]
    [InlineData("language", "iw", "Hebrew")]
    [InlineData("language", "XX", "xx")]
    [InlineData("region", "us", "United States")]
    [InlineData("region", "xy", "XY")]
    [InlineData("script", "cYRL", "Cyrillic")]
    [InlineData("script", "xxxx", "Xxxx")]
    [InlineData("currency", "usd", "US Dollar")]
    [InlineData("currency", "qqq", "QQQ")]
    [InlineData("calendar", "BUDDHIST", "Buddhist Calendar")]
    [InlineData("calendar", "Mayan", "mayan")]
    public void ACodeIsCanonicalized(string type, string code, string expected)
        => Of("en", type, code).Should().Be(expected);

    /// <summary>A code that another took the place of has that one's name.</summary>
    [Theory]
    [InlineData("region", "BU", "Myanmar (Burma)")]
    [InlineData("region", "UK", "United Kingdom")]
    [InlineData("region", "276", "Germany")]
    [InlineData("calendar", "islamicc", "Hijri Calendar (tabular, civil epoch)")]
    [InlineData("calendar", "ethiopic-amete-alem", "Ethiopic Amete Alem Calendar")]
    public void AReplacedCodeHasTheNameOfItsReplacement(string type, string code, string expected)
        => Of("en", type, code).Should().Be(expected);

    /// <summary>
    /// A few currencies have only the names that stand beside a number. The one of the category other then answers, where ICU
    /// gives the code.
    /// </summary>
    [Theory]
    [InlineData("ca", "CNX", "dòlars del Banc Popular Xinès")]
    [InlineData("tok", "AFN", "mani Akan")]
    public void ACurrencyWithoutANameOfItsOwnHasTheOneBesideANumber(string locale, string code, string expected)
        => Of(locale, "currency", code).Should().Be(expected);

    /// <summary>
    /// A tag has a name if all of its subtags do, whatever the fallback. With <c>fallback: "code"</c> ICU puts a code into the
    /// name instead, <c>English (XY)</c>, but answers undefined for it with <c>"none"</c>.
    /// </summary>
    [Theory]
    [InlineData("language", "xx")]
    [InlineData("language", "en-XY")]
    [InlineData("language", "en-Xxxx")]
    [InlineData("language", "de-abcde")]
    [InlineData("region", "XY")]
    [InlineData("script", "Xxxx")]
    [InlineData("currency", "QQQ")]
    [InlineData("calendar", "mayan")]
    public void TheFallbackAnswersForWhatHasNoName(string type, string code)
    {
        Of("en", type, code).Should().Be(code);
        Of("en", type, code, None).Should().Be("undefined");
    }

    [Theory]
    [InlineData("language", "'zh-cmn'")]
    [InlineData("language", "'root'")]
    [InlineData("region", "'\u00df\u00df'")]
    [InlineData("region", "'\u0661\u0662\u0663'")]
    [InlineData("script", "'\u00df\u00df\u00df\u00df'")]
    [InlineData("currency", "'\u00e9\u00e9\u00e9'")]
    [InlineData("calendar", "'gregorian'")]
    [InlineData("dateTimeField", "'Month'")]
    [InlineData("language", "")]
    [InlineData("region", "")]
    [InlineData("dateTimeField", "")]
    public void ACodeOfTheWrongFormIsARangeError(string type, string argument)
        => EveryLanguage.NewEngine().Evaluate($"try {{ new Intl.DisplayNames('en', {{ type: '{type}' }}).of({argument}) }} catch (e) {{ e.name }}").AsString()
            .Should().Be("RangeError");

    /// <summary>A provider's name takes the place of CLDR's in every locale, and null is no name.</summary>
    [Fact]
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
