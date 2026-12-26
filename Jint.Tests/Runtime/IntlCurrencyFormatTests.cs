#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// An amount is written with CLDR's patterns, symbols and names in every locale:
/// https://tc39.es/ecma402/#sec-partitionnumberpattern leaves all three to the implementation. The expected values are Node
/// 26's (ICU 78.3) unless a test says otherwise.
/// </summary>
[Parallelizable(ParallelScope.All)]
public class IntlCurrencyFormatTests
{
    private const string Code = "currencyDisplay: 'code'";
    private const string Name = "currencyDisplay: 'name'";
    private const string WholeName = "currencyDisplay: 'name', maximumFractionDigits: 0";
    private const string Narrow = "currencyDisplay: 'narrowSymbol'";
    private const string Accounting = "currencySign: 'accounting'";
    private const string Always = "signDisplay: 'always'";

    /// <summary>A dollar is <c>$</c> where it is the locale's own or the one meant without a country, and prefixed elsewhere.</summary>
    [TestCase("en", "USD", "", "$5.00")]
    [TestCase("en-CA", "USD", "", "US$5.00")]
    [TestCase("en-CA", "CAD", "", "$5.00")]
    [TestCase("en-AU", "USD", "", "USD\u00a05.00")]
    [TestCase("zh-TW", "USD", "", "US$5.00")]
    [TestCase("ko", "USD", "", "US$5.00")]
    [TestCase("fr", "USD", "", "5,00\u00a0$US")]
    [TestCase("en", "CAD", "", "CA$5.00")]
    [TestCase("en", "CAD", Narrow, "$5.00")]
    [TestCase("fr", "USD", Narrow, "5,00\u00a0$")]
    [TestCase("es", "JPY", "", "5\u00a0JPY")]
    [TestCase("en-GB", "JPY", "", "JP\u00a55")]
    [TestCase("ja", "JPY", "", "\uffe55")]
    [TestCase("sv", "NOK", "", "5,00\u00a0Nkr")]
    [TestCase("da", "DKK", "", "5,00\u00a0kr.")]
    [TestCase("cs", "CZK", "", "5,00\u00a0K\u010d")]
    [TestCase("sr-Latn", "RSD", "", "5,00\u00a0RSD")]
    [TestCase("en", "XXX", "", "\u00a45.00")]
    public void TheSymbolIsTheOneTheLocaleHasForTheCurrency(string locale, string currency, string options, string expected)
        => Format(locale, currency, options, "5").Should().Be(expected);

    /// <summary>A currency CLDR does not know is written as its code, whatever is asked for.</summary>
    [TestCase("", "QQQ\u00a05.00")]
    [TestCase(Narrow, "QQQ\u00a05.00")]
    [TestCase(Name, "5.00 QQQ")]
    public void AnUnknownCurrencyIsItsCode(string options, string expected)
        => Format("en", "QQQ", options, "5").Should().Be(expected);

    /// <summary>
    /// The sign stands where the locale's negative pattern has it, before the number, the currency or everything, and a plus
    /// sign in the same place.
    /// </summary>
    [TestCase("en", "USD", "", "-5", "-$5.00")]
    [TestCase("en", "JPY", Code, "-5", "-JPY\u00a05")]
    [TestCase("de", "EUR", "", "-5", "-5,00\u00a0\u20ac")]
    [TestCase("es", "EUR", "", "-1234.5", "-1234,50\u00a0\u20ac")]
    [TestCase("sv", "SEK", "", "-5", "\u22125,00\u00a0kr")]
    [TestCase("nl", "EUR", "", "-5", "\u20ac\u00a0-5,00")]
    [TestCase("nl", "EUR", Always, "5", "\u20ac\u00a0+5,00")]
    [TestCase("nl", "EUR", Always, "-5", "\u20ac\u00a0-5,00")]
    [TestCase("de-CH", "CHF", "", "-5", "CHF-5.00")]
    [TestCase("de-CH", "CHF", "", "5", "CHF\u00a05.00")]
    [TestCase("de-CH", "CHF", Always, "5", "CHF+5.00")]
    [TestCase("fy", "EUR", "", "-5", "\u20ac\u00a05,00-")]
    [TestCase("fy", "EUR", Always, "5", "\u20ac\u00a05,00+")]
    public void TheSignStandsWhereTheLocalePutsIt(string locale, string currency, string options, string value, string expected)
        => Format(locale, currency, options, value).Should().Be(expected);

    /// <summary>
    /// The accounting pattern is one of its own, with parentheses in most locales and none in German. They stand for a minus
    /// sign alone.
    /// </summary>
    [TestCase("en", "USD", Accounting, "-5", "($5.00)")]
    [TestCase("en", "USD", Accounting, "5", "$5.00")]
    [TestCase("en", "USD", Accounting + ", " + Always, "5", "+$5.00")]
    [TestCase("en", "USD", Accounting + ", " + Code, "-5", "(USD\u00a05.00)")]
    [TestCase("en", "USD", Accounting + ", signDisplay: 'never'", "-5", "$5.00")]
    [TestCase("ja", "JPY", Accounting, "-5", "(\uffe55)")]
    [TestCase("nl", "EUR", Accounting, "-5", "(\u20ac\u00a05,00)")]
    [TestCase("de", "EUR", Accounting, "-5", "-5,00\u00a0\u20ac")]
    public void TheAccountingFormIsTheLocales(string locale, string currency, string options, string value, string expected)
        => Format(locale, currency, options, value).Should().Be(expected);

    /// <summary>
    /// CLDR's <c>currencySpacing</c>: a no-break space keeps a letter from a decimal digit beside it, and nothing else. The
    /// digits of <c>hanidec</c> are letters.
    /// </summary>
    [TestCase("en", "USD", Code, "1234.5", "USD\u00a01,234.50")]
    [TestCase("en", "CHF", "", "5", "CHF\u00a05.00")]
    [TestCase("ja", "USD", Code, "5", "USD\u00a05.00")]
    [TestCase("en", "USD", Code + ", numberingSystem: 'thai'", "5", "USD\u00a0\u0e55.\u0e50\u0e50")]
    [TestCase("en", "USD", Code + ", numberingSystem: 'hanidec'", "5", "USD\u4e94.\u3007\u3007")]
    [TestCase("en", "USD", Code, "NaN", "USDNaN")]
    [TestCase("en", "USD", Code, "Infinity", "USD\u221e")]
    [TestCase("kok", "USD", Code + ", numberingSystem: 'deva'", "NaN", "USD\u00a00/0")]
    [TestCase("en", "USD", Code + ", notation: 'compact'", "1234", "USD\u00a01.2K")]
    [TestCase("en", "CHF", "notation: 'compact'", "-1234", "-CHF\u00a01.2K")]
    [TestCase("en", "USD", Code + ", notation: 'scientific'", "1234", "USD\u00a01.234E3")]
    public void ASpaceSeparatesALetterFromADigit(string locale, string currency, string options, string value, string expected)
        => Format(locale, currency, options, value).Should().Be(expected);

    /// <summary>
    /// The name stands beside the number as a unit does and agrees with the number as it is written: 1 US dollar, but 1.00 US
    /// dollars. The accounting form does not reach it.
    /// </summary>
    [TestCase("en", "USD", Name, "1234.5", "1,234.50 US dollars")]
    [TestCase("en", "USD", WholeName, "1", "1 US dollar")]
    [TestCase("en", "USD", Name, "1", "1.00 US dollars")]
    [TestCase("en", "USD", Name, "-5", "-5.00 US dollars")]
    [TestCase("en", "USD", Name + ", " + Accounting, "-5", "-5.00 US dollars")]
    [TestCase("en", "USD", Name, "NaN", "NaN US dollars")]
    [TestCase("en", "USD", Name + ", notation: 'compact', compactDisplay: 'long'", "1234567", "1.2 million US dollars")]
    [TestCase("de", "EUR", Name, "2", "2,00 Euro")]
    [TestCase("fr", "EUR", Name, "1234.5", "1\u202f234,50 euros")]
    [TestCase("ru", "USD", WholeName, "1", "1 доллар США")]
    [TestCase("ru", "USD", WholeName, "2", "2 доллара США")]
    [TestCase("ru", "USD", WholeName, "5", "5 долларов США")]
    [TestCase("ru", "USD", Name, "5", "5,00 доллара США")]
    [TestCase("pl", "PLN", WholeName, "2", "2 złote polskie")]
    [TestCase("pl", "PLN", WholeName, "5", "5 złotych polskich")]
    [TestCase("ro", "USD", WholeName, "2", "2 dolari americani")]
    [TestCase("ro", "USD", WholeName, "20", "20 de dolari americani")]
    [TestCase("sw", "USD", Name, "5", "dola za Marekani 5.00")]
    [TestCase("ja", "JPY", Name, "5", "5円")]
    [TestCase("zh", "CNY", Name, "5", "5.00人民币")]
    public void TheNameStandsBesideTheNumberAndAgreesWithIt(string locale, string currency, string options, string value, string expected)
        => Format(locale, currency, options, value).Should().Be(expected);

    /// <summary>
    /// A currency can have a pattern and separators of its own in a locale. Cape Verde's escudo is written between the units and
    /// the cents, and its symbol is a zero width space.
    /// </summary>
    [TestCase("tr", "TRY", "", "5", "\u20ba5,00")]
    [TestCase("pt-CV", "CVE", "", "1234.5", "1234$50\u00a0\u200b")]
    [TestCase("pt-PT", "PTE", "", "1234.5", "1234$50\u00a0\u200b")]
    [TestCase("en-AT", "EUR", Accounting, "-5", "-\u20ac\u00a05,00")]
    public void ACurrencyCanHaveAPatternOfItsOwn(string locale, string currency, string options, string value, string expected)
        => Format(locale, currency, options, value).Should().Be(expected);

    /// <summary>
    /// That pattern is the one currency's. ICU writes every currency of en-DE as it does the euro, <c>US$1,234.50</c>, which CLDR
    /// says of the euro alone and of its separators not at all.
    /// </summary>
    [TestCase("en-DE", "EUR", "\u20ac1.234,50")]
    [TestCase("en-DE", "USD", "1.234,50\u00a0US$")]
    public void ThePatternOfOneCurrencyIsNotTheLocales(string locale, string currency, string expected)
        => Format(locale, currency, "", "1234.5").Should().Be(expected);

    /// <summary>
    /// The bidi controls and the spaces of a pattern are literals, and what a name's pattern writes beside the number is the
    /// currency.
    /// </summary>
    [TestCase("nl", "EUR", "maximumFractionDigits: 0", "-5", "currency:\u20ac|literal:\u00a0|minusSign:-|integer:5")]
    [TestCase("en", "USD", Accounting + ", maximumFractionDigits: 0", "-5", "literal:(|currency:$|integer:5|literal:)")]
    [TestCase("en", "USD", Code + ", maximumFractionDigits: 0", "5", "currency:USD|literal:\u00a0|integer:5")]
    [TestCase("en", "USD", WholeName, "1", "integer:1|literal: |currency:US dollar")]
    [TestCase("ro", "USD", WholeName, "20", "integer:20|literal: |currency:de dolari americani")]
    [TestCase("sw", "USD", WholeName, "5", "currency:dola za Marekani|literal: |integer:5")]
    [TestCase("ar", "USD", "maximumFractionDigits: 0", "-5", "literal:\u200f\u200e|minusSign:-|integer:5|literal:\u00a0|currency:US$")]
    [TestCase("ar-EG", "EGP", "maximumFractionDigits: 0", "-5", "literal:\u061c|minusSign:-|literal:\u200f|integer:\u0665|literal:\u00a0|currency:\u062c.\u0645.|literal:\u200f")]
    [TestCase("he", "ILS", "maximumFractionDigits: 0", "-5", "literal:\u200f\u200e|minusSign:-|integer:5|literal:\u00a0\u200f|currency:\u20aa")]
    [TestCase("fa", "IRR", "maximumFractionDigits: 0", "-5", "literal:\u200e|minusSign:\u2212|literal:\u200e|currency:\u0631\u06cc\u0627\u0644|literal:\u00a0|integer:\u06f5")]
    [TestCase("ur", "PKR", "maximumFractionDigits: 0", "-5", "literal:\u200e|minusSign:-|currency:Rs|literal:\u00a0|integer:5")]
    public void FormatToPartsNamesWhatThePatternWrites(string locale, string currency, string options, string value, string expected)
    {
        var parts = EveryLanguage.NewEngine().Evaluate(
            $"{Constructor(locale, currency, options)}.formatToParts({value}).map(function (p) {{ return p.type + ':' + p.value; }}).join('|')").AsString();
        parts.Should().Be(expected);

        // format() is the concatenation of the parts
        Format(locale, currency, options, value).Should().Be(string.Concat(parts.Split('|').Select(static p => p.Substring(p.IndexOf(':') + 1))));
    }

    /// <summary>
    /// ECMA-402's SetNumberFormatUnitOptions reads and checks the currency for every style and keeps it for the
    /// currency style alone: the others have neither its name nor its separators.
    /// </summary>
    [TestCase("", "12\u00a0345,5")]
    [TestCase("style: 'percent'", "1\u00a0234\u00a0550\u00a0%")]
    [TestCase("style: 'unit', unit: 'meter', unitDisplay: 'long'", "12\u00a0345,5 Meter")]
    [TestCase("style: 'currency', currencyDisplay: 'symbol'", "\u20ac\u00a012.345,50")]
    public void AnotherStyleDoesNotUseTheCurrency(string options, string expected)
    {
        EveryLanguage.NewEngine().Evaluate($"new Intl.NumberFormat('de-AT', {{ currency: 'EUR', currencyDisplay: 'name', {options} }}).format(12345.5)")
            .AsString().Should().Be(expected);
    }

    private static string Format(string locale, string currency, string options, string value)
        => EveryLanguage.NewEngine().Evaluate($"{Constructor(locale, currency, options)}.format({value})").AsString();

    private static string Constructor(string locale, string currency, string options)
        => $"new Intl.NumberFormat('{locale}', {{ style: 'currency', currency: '{currency}', {options} }})";
}
