#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// Compact notation is CLDR's in every locale: https://tc39.es/ecma402/#sec-computeexponentformagnitude scales by the
/// locale's pattern and https://tc39.es/ecma402/#sec-partitionnotationsubpattern writes its abbreviation. The expected
/// values are Node 26's (ICU 78.3) unless a test says otherwise.
/// </summary>
public class IntlCompactFormatTests
{
    private const string Short = "notation: 'compact'";
    private const string Long = "notation: 'compact', compactDisplay: 'long'";

    [Theory]
    [InlineData("en", "1234567", "1.2M")]
    [InlineData("en-GB", "1234567", "1.2m")]
    [InlineData("sv", "1234567", "1,2\u00a0mn")]
    [InlineData("pl", "1234", "1,2\u00a0tys.")]
    [InlineData("tr", "1234", "1,2\u00a0B")]
    [InlineData("nl", "1234567", "1,2\u00a0mln.")]
    [InlineData("pt", "1234567", "1,2\u00a0mi")]
    [InlineData("de", "1234", "1234")]
    [InlineData("de", "1234567", "1,2\u00a0Mio.")]
    [InlineData("hi", "1234567", "12\u00a0लाख")]
    [InlineData("ko", "12345", "1.2만")]
    [InlineData("zh", "123456789", "1.2亿")]
    [InlineData("ja", "1e15", "1000兆")]
    [InlineData("ja", "1e16", "1京")]
    [InlineData("lo-u-nu-laoo", "1234", "໑,໒ພັນ")]
    public void TheShortFormIsTheLocales(string locale, string value, string expected)
        => Format(locale, Short, value).Should().Be(expected);

    /// <summary>India's lakhs and crores: test262's <c>useGrouping-extended-en-IN.js</c> has a few of them.</summary>
    [Theory]
    [InlineData("1234", "1.2K")]
    [InlineData("12345", "12K")]
    [InlineData("123456", "1.2L")]
    [InlineData("1234567", "12L")]
    [InlineData("12345678", "1.2Cr")]
    [InlineData("123456789", "12Cr")]
    public void EnglishInIndiaCountsInLakhsAndCrores(string value, string expected)
        => Format("en-IN", Short, value).Should().Be(expected);

    /// <summary>The long form is a word, which agrees with the number in front of it. That number can be the word itself.</summary>
    [Theory]
    [InlineData("de", "1000000", "1 Million")]
    [InlineData("de", "2000000", "2 Millionen")]
    [InlineData("de", "1500000", "1,5 Millionen")]
    [InlineData("ru", "1000", "1 тысяча")]
    [InlineData("ru", "2000", "2 тысячи")]
    [InlineData("ru", "5000", "5 тысяч")]
    [InlineData("ru", "21000", "21 тысяча")]
    [InlineData("ru", "2500", "2,5 тысячи")]
    [InlineData("pl", "2000", "2 tysiące")]
    [InlineData("pl", "5000", "5 tysięcy")]
    [InlineData("cs", "5000000", "5 milionů")]
    [InlineData("es", "1000000", "1 millón")]
    [InlineData("es", "2000000", "2 millones")]
    [InlineData("fr", "1000", "mille")]
    [InlineData("fr", "-1000", "-1 millier")]
    [InlineData("fr", "2000", "2 mille")]
    [InlineData("it", "1000", "mille")]
    [InlineData("it", "-1000", "-mille")]
    [InlineData("it", "2000", "2 mila")]
    public void TheLongFormAgreesWithTheNumber(string locale, string value, string expected)
        => Format(locale, Long, value).Should().Be(expected);

    /// <summary>A number that rounds up to the next pattern is written with that one.</summary>
    [Theory]
    [InlineData("en", "999999", "1M")]
    [InlineData("it", "999.5", "1K")]
    [InlineData("en-IN", "99999", "1L")]
    [InlineData("ja", "99999999", "1億")]
    [InlineData("de", "999999", "999.999")]
    [InlineData("de", "999999.5", "1\u00a0Mio.")]
    public void RoundingCarriesIntoTheNextPattern(string locale, string value, string expected)
        => Format(locale, Short, value).Should().Be(expected);

    /// <summary>
    /// CLDR has <c>0</c> for one thousand in Venetian and <c>0 mila</c> for more, so 1000 is written out. Node writes
    /// <c>1</c>, since ICU scales by the pattern of the other thousands before it finds this one.
    /// </summary>
    [Theory]
    [InlineData("1000", "1000")]
    [InlineData("-1000", "-1000")]
    [InlineData("2000", "2\u00a0mila")]
    public void ANumberWhoseOwnPatternHasNoAbbreviationIsWrittenOut(string value, string expected)
        => Format("vec", Short, value).Should().Be(expected);

    /// <summary>
    /// The abbreviation can stand before the number, with the sign between them, and in right-to-left text a bidi control can
    /// follow it, which is a literal of its own and joins the one after it.
    /// </summary>
    [Theory]
    [InlineData("sw", Short, "1234", "compact:elfu|literal:\u00a0|integer:1|decimal:.|fraction:2")]
    [InlineData("sw", Short, "-1234", "compact:elfu|literal:\u00a0|minusSign:-|integer:1|decimal:.|fraction:2")]
    [InlineData("sw", Long, "1234567", "compact:milioni|literal: |integer:1|decimal:.|fraction:2")]
    [InlineData("sw", Short + ", signDisplay: 'always'", "1234", "compact:elfu|literal:\u00a0|plusSign:+|integer:1|decimal:.|fraction:2")]
    [InlineData("he", Short, "1234", "integer:1|decimal:.|fraction:2|compact:K|literal:\u200f")]
    [InlineData("he", Short + ", style: 'unit', unit: 'meter'", "1234", "integer:1|decimal:.|fraction:2|compact:K|literal:\u200f |unit:מ׳")]
    [InlineData("it", Long, "-1000", "minusSign:-|compact:mille")]
    public void ThePartsStandWhereThePatternHasThem(string locale, string options, string value, string expected)
        => Parts(locale, options, value).Should().Be(expected);

    /// <summary>
    /// A currency has patterns of its own, which place its symbol. A code beside a digit is kept off it, as
    /// https://www.unicode.org/reports/tr35/tr35-numbers.html#Currencies asks for.
    /// </summary>
    [Theory]
    [InlineData("en", "currency: 'USD'", "1234", "currency:$|integer:1|decimal:.|fraction:2|compact:K")]
    [InlineData("en", "currency: 'USD', currencyDisplay: 'code'", "1234", "currency:USD|literal:\u00a0|integer:1|decimal:.|fraction:2|compact:K")]
    [InlineData("en-IN", "currency: 'INR'", "1234567", "currency:₹|integer:12|compact:L")]
    [InlineData("ja", "currency: 'USD'", "1000000", "currency:$|integer:100|compact:万")]
    [InlineData("de", "currency: 'EUR'", "1234567", "integer:1|decimal:,|fraction:2|literal:\u00a0|compact:Mio.|literal:\u00a0|currency:€")]
    [InlineData("de", "currency: 'USD', currencyDisplay: 'code'", "1234567", "integer:1|decimal:,|fraction:2|literal:\u00a0|compact:Mio.|literal:\u00a0|currency:USD")]
    [InlineData("sw", "currency: 'EUR'", "-1234", "currency:€|literal:\u00a0|compact:elfu|literal:\u00a0|minusSign:-|integer:1|decimal:.|fraction:2")]
    public void ACurrencysPatternPlacesItsSymbol(string locale, string options, string value, string expected)
        => Parts(locale, $"{Short}, style: 'currency', {options}", value).Should().Be(expected);

    /// <summary>Everything that writes a number through a NumberFormat follows.</summary>
    [Theory]
    [InlineData("(1234567).toLocaleString('sv', { notation: 'compact' })", "1,2\u00a0mn")]
    [InlineData("(1234567n).toLocaleString('en-IN', { notation: 'compact' })", "12L")]
    [InlineData("[1234, 1234567].toLocaleString('pl', { notation: 'compact' })", "1,2\u00a0tys.,1,2\u00a0mln")]
    public void EveryNumberOfTheLocaleIsAbbreviatedAlike(string expression, string expected)
        => EveryLanguage.NewEngine().Evaluate(expression).AsString().Should().Be(expected);

    private static string Format(string locale, string options, string value)
    {
        var formatted = EveryLanguage.NewEngine().Evaluate($"new Intl.NumberFormat('{locale}', {{ {options} }}).format({value})").AsString();
        string.Concat(Parts(locale, options, value).Split('|').Select(static p => p.Substring(p.IndexOf(':') + 1))).Should().Be(formatted);
        return formatted;
    }

    private static string Parts(string locale, string options, string value)
        => EveryLanguage.NewEngine().Evaluate(
            $"new Intl.NumberFormat('{locale}', {{ {options} }}).formatToParts({value}).map(function (p) {{ return p.type + ':' + p.value; }}).join('|')").AsString();
}
