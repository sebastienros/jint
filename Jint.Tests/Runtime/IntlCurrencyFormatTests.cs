#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// An amount is written with CLDR's patterns, symbols and names in every locale:
/// https://tc39.es/ecma402/#sec-partitionnumberpattern leaves all three to the implementation. The expected values are Node
/// 26's (ICU 78.3) unless a test says otherwise.
/// </summary>
public class IntlCurrencyFormatTests
{
    private const string Code = "currencyDisplay: 'code'";
    private const string Name = "currencyDisplay: 'name'";
    private const string WholeName = "currencyDisplay: 'name', maximumFractionDigits: 0";
    private const string Narrow = "currencyDisplay: 'narrowSymbol'";
    private const string Accounting = "currencySign: 'accounting'";
    private const string Always = "signDisplay: 'always'";

    /// <summary>A dollar is <c>$</c> where it is the locale's own or the one meant without a country, and prefixed elsewhere.</summary>
    [Theory]
    [InlineData("en", "USD", "", "$5.00")]
    [InlineData("en-CA", "USD", "", "US$5.00")]
    [InlineData("en-CA", "CAD", "", "$5.00")]
    [InlineData("en-AU", "USD", "", "USD\u00a05.00")]
    [InlineData("zh-TW", "USD", "", "US$5.00")]
    [InlineData("ko", "USD", "", "US$5.00")]
    [InlineData("fr", "USD", "", "5,00\u00a0$US")]
    [InlineData("en", "CAD", "", "CA$5.00")]
    [InlineData("en", "CAD", Narrow, "$5.00")]
    [InlineData("fr", "USD", Narrow, "5,00\u00a0$")]
    [InlineData("es", "JPY", "", "5\u00a0JPY")]
    [InlineData("en-GB", "JPY", "", "JP\u00a55")]
    [InlineData("ja", "JPY", "", "\uffe55")]
    [InlineData("sv", "NOK", "", "5,00\u00a0Nkr")]
    [InlineData("da", "DKK", "", "5,00\u00a0kr.")]
    [InlineData("cs", "CZK", "", "5,00\u00a0K\u010d")]
    [InlineData("sr-Latn", "RSD", "", "5,00\u00a0RSD")]
    [InlineData("en", "XXX", "", "\u00a45.00")]
    public void TheSymbolIsTheOneTheLocaleHasForTheCurrency(string locale, string currency, string options, string expected)
        => Format(locale, currency, options, "5").Should().Be(expected);

    /// <summary>A currency CLDR does not know is written as its code, whatever is asked for.</summary>
    [Theory]
    [InlineData("", "QQQ\u00a05.00")]
    [InlineData(Narrow, "QQQ\u00a05.00")]
    [InlineData(Name, "5.00 QQQ")]
    public void AnUnknownCurrencyIsItsCode(string options, string expected)
        => Format("en", "QQQ", options, "5").Should().Be(expected);

    /// <summary>
    /// The sign stands where the locale's negative pattern has it, before the number, the currency or everything, and a plus
    /// sign in the same place.
    /// </summary>
    [Theory]
    [InlineData("en", "USD", "", "-5", "-$5.00")]
    [InlineData("en", "JPY", Code, "-5", "-JPY\u00a05")]
    [InlineData("de", "EUR", "", "-5", "-5,00\u00a0\u20ac")]
    [InlineData("es", "EUR", "", "-1234.5", "-1234,50\u00a0\u20ac")]
    [InlineData("sv", "SEK", "", "-5", "\u22125,00\u00a0kr")]
    [InlineData("nl", "EUR", "", "-5", "\u20ac\u00a0-5,00")]
    [InlineData("nl", "EUR", Always, "5", "\u20ac\u00a0+5,00")]
    [InlineData("nl", "EUR", Always, "-5", "\u20ac\u00a0-5,00")]
    [InlineData("de-CH", "CHF", "", "-5", "CHF-5.00")]
    [InlineData("de-CH", "CHF", "", "5", "CHF\u00a05.00")]
    [InlineData("de-CH", "CHF", Always, "5", "CHF+5.00")]
    [InlineData("fy", "EUR", "", "-5", "\u20ac\u00a05,00-")]
    [InlineData("fy", "EUR", Always, "5", "\u20ac\u00a05,00+")]
    public void TheSignStandsWhereTheLocalePutsIt(string locale, string currency, string options, string value, string expected)
        => Format(locale, currency, options, value).Should().Be(expected);

    /// <summary>
    /// The accounting pattern is one of its own, with parentheses in most locales and none in German. They stand for a minus
    /// sign alone.
    /// </summary>
    [Theory]
    [InlineData("en", "USD", Accounting, "-5", "($5.00)")]
    [InlineData("en", "USD", Accounting, "5", "$5.00")]
    [InlineData("en", "USD", Accounting + ", " + Always, "5", "+$5.00")]
    [InlineData("en", "USD", Accounting + ", " + Code, "-5", "(USD\u00a05.00)")]
    [InlineData("en", "USD", Accounting + ", signDisplay: 'never'", "-5", "$5.00")]
    [InlineData("ja", "JPY", Accounting, "-5", "(\uffe55)")]
    [InlineData("nl", "EUR", Accounting, "-5", "(\u20ac\u00a05,00)")]
    [InlineData("de", "EUR", Accounting, "-5", "-5,00\u00a0\u20ac")]
    public void TheAccountingFormIsTheLocales(string locale, string currency, string options, string value, string expected)
        => Format(locale, currency, options, value).Should().Be(expected);

    /// <summary>
    /// CLDR's <c>currencySpacing</c>: a no-break space keeps a letter from a decimal digit beside it, and nothing else. The
    /// digits of <c>hanidec</c> are letters.
    /// </summary>
    [Theory]
    [InlineData("en", "USD", Code, "1234.5", "USD\u00a01,234.50")]
    [InlineData("en", "CHF", "", "5", "CHF\u00a05.00")]
    [InlineData("ja", "USD", Code, "5", "USD\u00a05.00")]
    [InlineData("en", "USD", Code + ", numberingSystem: 'thai'", "5", "USD\u00a0\u0e55.\u0e50\u0e50")]
    [InlineData("en", "USD", Code + ", numberingSystem: 'hanidec'", "5", "USD\u4e94.\u3007\u3007")]
    [InlineData("en", "USD", Code, "NaN", "USDNaN")]
    [InlineData("en", "USD", Code, "Infinity", "USD\u221e")]
    [InlineData("kok", "USD", Code + ", numberingSystem: 'deva'", "NaN", "USD\u00a00/0")]
    [InlineData("en", "USD", Code + ", notation: 'compact'", "1234", "USD\u00a01.2K")]
    [InlineData("en", "CHF", "notation: 'compact'", "-1234", "-CHF\u00a01.2K")]
    [InlineData("en", "USD", Code + ", notation: 'scientific'", "1234", "USD\u00a01.234E3")]
    public void ASpaceSeparatesALetterFromADigit(string locale, string currency, string options, string value, string expected)
        => Format(locale, currency, options, value).Should().Be(expected);

    /// <summary>
    /// The name stands beside the number as a unit does and agrees with the number as it is written: 1 US dollar, but 1.00 US
    /// dollars. The accounting form does not reach it.
    /// </summary>
    [Theory]
    [InlineData("en", "USD", Name, "1234.5", "1,234.50 US dollars")]
    [InlineData("en", "USD", WholeName, "1", "1 US dollar")]
    [InlineData("en", "USD", Name, "1", "1.00 US dollars")]
    [InlineData("en", "USD", Name, "-5", "-5.00 US dollars")]
    [InlineData("en", "USD", Name + ", " + Accounting, "-5", "-5.00 US dollars")]
    [InlineData("en", "USD", Name, "NaN", "NaN US dollars")]
    [InlineData("en", "USD", Name + ", notation: 'compact', compactDisplay: 'long'", "1234567", "1.2 million US dollars")]
    [InlineData("de", "EUR", Name, "2", "2,00 Euro")]
    [InlineData("fr", "EUR", Name, "1234.5", "1\u202f234,50 euros")]
    [InlineData("ru", "USD", WholeName, "1", "1 доллар США")]
    [InlineData("ru", "USD", WholeName, "2", "2 доллара США")]
    [InlineData("ru", "USD", WholeName, "5", "5 долларов США")]
    [InlineData("ru", "USD", Name, "5", "5,00 доллара США")]
    [InlineData("pl", "PLN", WholeName, "2", "2 złote polskie")]
    [InlineData("pl", "PLN", WholeName, "5", "5 złotych polskich")]
    [InlineData("ro", "USD", WholeName, "2", "2 dolari americani")]
    [InlineData("ro", "USD", WholeName, "20", "20 de dolari americani")]
    [InlineData("sw", "USD", Name, "5", "dola za Marekani 5.00")]
    [InlineData("ja", "JPY", Name, "5", "5円")]
    [InlineData("zh", "CNY", Name, "5", "5.00人民币")]
    public void TheNameStandsBesideTheNumberAndAgreesWithIt(string locale, string currency, string options, string value, string expected)
        => Format(locale, currency, options, value).Should().Be(expected);

    /// <summary>
    /// A currency can have a pattern and separators of its own in a locale. Cape Verde's escudo is written between the units and
    /// the cents, and its symbol is a zero width space.
    /// </summary>
    [Theory]
    [InlineData("tr", "TRY", "", "5", "\u20ba5,00")]
    [InlineData("pt-CV", "CVE", "", "1234.5", "1234$50\u00a0\u200b")]
    [InlineData("pt-PT", "PTE", "", "1234.5", "1234$50\u00a0\u200b")]
    [InlineData("en-AT", "EUR", Accounting, "-5", "-\u20ac\u00a05,00")]
    public void ACurrencyCanHaveAPatternOfItsOwn(string locale, string currency, string options, string value, string expected)
        => Format(locale, currency, options, value).Should().Be(expected);

    /// <summary>
    /// That pattern is the one currency's. ICU writes every currency of en-DE as it does the euro, <c>US$1,234.50</c>, which CLDR
    /// says of the euro alone and of its separators not at all.
    /// </summary>
    [Theory]
    [InlineData("en-DE", "EUR", "\u20ac1.234,50")]
    [InlineData("en-DE", "USD", "1.234,50\u00a0US$")]
    public void ThePatternOfOneCurrencyIsNotTheLocales(string locale, string currency, string expected)
        => Format(locale, currency, "", "1234.5").Should().Be(expected);

    /// <summary>
    /// The bidi controls and the spaces of a pattern are literals, and what a name's pattern writes beside the number is the
    /// currency.
    /// </summary>
    [Theory]
    [InlineData("nl", "EUR", "maximumFractionDigits: 0", "-5", "currency:\u20ac|literal:\u00a0|minusSign:-|integer:5")]
    [InlineData("en", "USD", Accounting + ", maximumFractionDigits: 0", "-5", "literal:(|currency:$|integer:5|literal:)")]
    [InlineData("en", "USD", Code + ", maximumFractionDigits: 0", "5", "currency:USD|literal:\u00a0|integer:5")]
    [InlineData("en", "USD", WholeName, "1", "integer:1|literal: |currency:US dollar")]
    [InlineData("ro", "USD", WholeName, "20", "integer:20|literal: |currency:de dolari americani")]
    [InlineData("sw", "USD", WholeName, "5", "currency:dola za Marekani|literal: |integer:5")]
    [InlineData("ar", "USD", "maximumFractionDigits: 0", "-5", "literal:\u200f\u200e|minusSign:-|integer:5|literal:\u00a0|currency:US$")]
    [InlineData("ar-EG", "EGP", "maximumFractionDigits: 0", "-5", "literal:\u061c|minusSign:-|literal:\u200f|integer:\u0665|literal:\u00a0|currency:\u062c.\u0645.|literal:\u200f")]
    [InlineData("he", "ILS", "maximumFractionDigits: 0", "-5", "literal:\u200f\u200e|minusSign:-|integer:5|literal:\u00a0\u200f|currency:\u20aa")]
    [InlineData("fa", "IRR", "maximumFractionDigits: 0", "-5", "literal:\u200e|minusSign:\u2212|literal:\u200e|currency:\u0631\u06cc\u0627\u0644|literal:\u00a0|integer:\u06f5")]
    [InlineData("ur", "PKR", "maximumFractionDigits: 0", "-5", "literal:\u200e|minusSign:-|currency:Rs|literal:\u00a0|integer:5")]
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
    [Theory]
    [InlineData("", "12\u00a0345,5")]
    [InlineData("style: 'percent'", "1\u00a0234\u00a0550\u00a0%")]
    [InlineData("style: 'unit', unit: 'meter', unitDisplay: 'long'", "12\u00a0345,5 Meter")]
    [InlineData("style: 'currency', currencyDisplay: 'symbol'", "\u20ac\u00a012.345,50")]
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
