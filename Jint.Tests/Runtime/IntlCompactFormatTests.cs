#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// Compact notation is CLDR's in every locale: https://tc39.es/ecma402/#sec-computeexponentformagnitude scales by the
/// locale's pattern and https://tc39.es/ecma402/#sec-partitionnotationsubpattern writes its abbreviation. The expected
/// values are Node 26's (ICU 78.3) unless a test says otherwise.
/// </summary>
[Parallelizable(ParallelScope.All)]
public class IntlCompactFormatTests
{
    private const string Short = "notation: 'compact'";
    private const string Long = "notation: 'compact', compactDisplay: 'long'";

    [TestCase("en", "1234567", "1.2M")]
    [TestCase("en-GB", "1234567", "1.2m")]
    [TestCase("sv", "1234567", "1,2\u00a0mn")]
    [TestCase("pl", "1234", "1,2\u00a0tys.")]
    [TestCase("tr", "1234", "1,2\u00a0B")]
    [TestCase("nl", "1234567", "1,2\u00a0mln.")]
    [TestCase("pt", "1234567", "1,2\u00a0mi")]
    [TestCase("de", "1234", "1234")]
    [TestCase("de", "1234567", "1,2\u00a0Mio.")]
    [TestCase("hi", "1234567", "12\u00a0लाख")]
    [TestCase("ko", "12345", "1.2만")]
    [TestCase("zh", "123456789", "1.2亿")]
    [TestCase("ja", "1e15", "1000兆")]
    [TestCase("ja", "1e16", "1京")]
    [TestCase("lo-u-nu-laoo", "1234", "໑,໒ພັນ")]
    public void TheShortFormIsTheLocales(string locale, string value, string expected)
        => Format(locale, Short, value).Should().Be(expected);

    /// <summary>India's lakhs and crores: test262's <c>useGrouping-extended-en-IN.js</c> has a few of them.</summary>
    [TestCase("1234", "1.2K")]
    [TestCase("12345", "12K")]
    [TestCase("123456", "1.2L")]
    [TestCase("1234567", "12L")]
    [TestCase("12345678", "1.2Cr")]
    [TestCase("123456789", "12Cr")]
    public void EnglishInIndiaCountsInLakhsAndCrores(string value, string expected)
        => Format("en-IN", Short, value).Should().Be(expected);

    /// <summary>The long form is a word, which agrees with the number in front of it. That number can be the word itself.</summary>
    [TestCase("de", "1000000", "1 Million")]
    [TestCase("de", "2000000", "2 Millionen")]
    [TestCase("de", "1500000", "1,5 Millionen")]
    [TestCase("ru", "1000", "1 тысяча")]
    [TestCase("ru", "2000", "2 тысячи")]
    [TestCase("ru", "5000", "5 тысяч")]
    [TestCase("ru", "21000", "21 тысяча")]
    [TestCase("ru", "2500", "2,5 тысячи")]
    [TestCase("pl", "2000", "2 tysiące")]
    [TestCase("pl", "5000", "5 tysięcy")]
    [TestCase("cs", "5000000", "5 milionů")]
    [TestCase("es", "1000000", "1 millón")]
    [TestCase("es", "2000000", "2 millones")]
    [TestCase("fr", "1000", "mille")]
    [TestCase("fr", "-1000", "-1 millier")]
    [TestCase("fr", "2000", "2 mille")]
    [TestCase("it", "1000", "mille")]
    [TestCase("it", "-1000", "-mille")]
    [TestCase("it", "2000", "2 mila")]
    public void TheLongFormAgreesWithTheNumber(string locale, string value, string expected)
        => Format(locale, Long, value).Should().Be(expected);

    /// <summary>A number that rounds up to the next pattern is written with that one.</summary>
    [TestCase("en", "999999", "1M")]
    [TestCase("it", "999.5", "1K")]
    [TestCase("en-IN", "99999", "1L")]
    [TestCase("ja", "99999999", "1億")]
    [TestCase("de", "999999", "999.999")]
    [TestCase("de", "999999.5", "1\u00a0Mio.")]
    public void RoundingCarriesIntoTheNextPattern(string locale, string value, string expected)
        => Format(locale, Short, value).Should().Be(expected);

    /// <summary>
    /// CLDR has <c>0</c> for one thousand in Venetian and <c>0 mila</c> for more, so 1000 is written out. Node writes
    /// <c>1</c>, since ICU scales by the pattern of the other thousands before it finds this one.
    /// </summary>
    [TestCase("1000", "1000")]
    [TestCase("-1000", "-1000")]
    [TestCase("2000", "2\u00a0mila")]
    public void ANumberWhoseOwnPatternHasNoAbbreviationIsWrittenOut(string value, string expected)
        => Format("vec", Short, value).Should().Be(expected);

    /// <summary>
    /// The abbreviation can stand before the number, with the sign between them, and in right-to-left text a bidi control can
    /// follow it, which is a literal of its own and joins the one after it.
    /// </summary>
    [TestCase("sw", Short, "1234", "compact:elfu|literal:\u00a0|integer:1|decimal:.|fraction:2")]
    [TestCase("sw", Short, "-1234", "compact:elfu|literal:\u00a0|minusSign:-|integer:1|decimal:.|fraction:2")]
    [TestCase("sw", Long, "1234567", "compact:milioni|literal: |integer:1|decimal:.|fraction:2")]
    [TestCase("sw", Short + ", signDisplay: 'always'", "1234", "compact:elfu|literal:\u00a0|plusSign:+|integer:1|decimal:.|fraction:2")]
    [TestCase("he", Short, "1234", "integer:1|decimal:.|fraction:2|compact:K|literal:\u200f")]
    [TestCase("he", Short + ", style: 'unit', unit: 'meter'", "1234", "integer:1|decimal:.|fraction:2|compact:K|literal:\u200f |unit:מ׳")]
    [TestCase("it", Long, "-1000", "minusSign:-|compact:mille")]
    public void ThePartsStandWhereThePatternHasThem(string locale, string options, string value, string expected)
        => Parts(locale, options, value).Should().Be(expected);

    /// <summary>
    /// A currency has patterns of its own, which place its symbol. A code beside a digit is kept off it, as
    /// https://www.unicode.org/reports/tr35/tr35-numbers.html#Currencies asks for.
    /// </summary>
    [TestCase("en", "currency: 'USD'", "1234", "currency:$|integer:1|decimal:.|fraction:2|compact:K")]
    [TestCase("en", "currency: 'USD', currencyDisplay: 'code'", "1234", "currency:USD|literal:\u00a0|integer:1|decimal:.|fraction:2|compact:K")]
    [TestCase("en-IN", "currency: 'INR'", "1234567", "currency:₹|integer:12|compact:L")]
    [TestCase("ja", "currency: 'USD'", "1000000", "currency:$|integer:100|compact:万")]
    [TestCase("de", "currency: 'EUR'", "1234567", "integer:1|decimal:,|fraction:2|literal:\u00a0|compact:Mio.|literal:\u00a0|currency:€")]
    [TestCase("de", "currency: 'USD', currencyDisplay: 'code'", "1234567", "integer:1|decimal:,|fraction:2|literal:\u00a0|compact:Mio.|literal:\u00a0|currency:USD")]
    [TestCase("sw", "currency: 'EUR'", "-1234", "currency:€|literal:\u00a0|compact:elfu|literal:\u00a0|minusSign:-|integer:1|decimal:.|fraction:2")]
    public void ACurrencysPatternPlacesItsSymbol(string locale, string options, string value, string expected)
        => Parts(locale, $"{Short}, style: 'currency', {options}", value).Should().Be(expected);

    /// <summary>Everything that writes a number through a NumberFormat follows.</summary>
    [TestCase("(1234567).toLocaleString('sv', { notation: 'compact' })", "1,2\u00a0mn")]
    [TestCase("(1234567n).toLocaleString('en-IN', { notation: 'compact' })", "12L")]
    [TestCase("[1234, 1234567].toLocaleString('pl', { notation: 'compact' })", "1,2\u00a0tys.,1,2\u00a0mln")]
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
