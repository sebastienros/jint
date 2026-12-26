#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// What <c>Intl.NumberFormat.prototype.formatRange</c> writes once for both ends and what stands between them:
/// https://tc39.es/ecma402/#sec-partitionnumberrangepattern takes the separator from the locale, and
/// https://tc39.es/ecma402/#sec-collapsenumberrange leaves the rest to the implementation. Every expected value is Node
/// 26's (ICU 78.3).
/// </summary>
public class IntlNumberRangeTests
{
    private const string Compact = "notation: 'compact'";
    private const string CompactLong = "notation: 'compact', compactDisplay: 'long'";
    private const string Usd = "style: 'currency', currency: 'USD', maximumFractionDigits: 0";
    private const string UsdName = "style: 'currency', currency: 'USD', currencyDisplay: 'name', maximumFractionDigits: 0";
    private const string Eur = "style: 'currency', currency: 'EUR', maximumFractionDigits: 0";

    /// <summary>One character around the digits is repeated, with spaces around the separator; more is written once.</summary>
    [Theory]
    [InlineData("en", "", "1, 2", "1\u20132")]
    [InlineData("en", "", "-2, -1", "-2 \u2013 -1")]
    [InlineData("en", "", "-1, 1", "-1 \u2013 1")]
    [InlineData("en", "style: 'percent'", "1, 2", "100% \u2013 200%")]
    [InlineData("de", "style: 'percent'", "1, 2", "100\u2013200\u00a0%")]
    [InlineData("en", Usd, "3, 5", "$3 \u2013 $5")]
    [InlineData("en", Usd, "-5, -3", "-$5\u20133")]
    [InlineData("en", Usd + ", currencyDisplay: 'code'", "3, 5", "USD\u00a03\u20135")]
    [InlineData("en-CA", Usd, "3, 5", "US$3\u20135")]
    [InlineData("de", Eur, "3, 5", "3\u20135\u00a0\u20ac")]
    [InlineData("nl", Eur, "-5, -3", "\u20ac\u00a0-5-3")]
    [InlineData("en", Usd + ", currencySign: 'accounting'", "-5, -3", "($5\u20133)")]
    [InlineData("en-ZA", "style: 'currency', currency: 'ZAR', maximumFractionDigits: 0", "3, 5", "R\u00a03 \u2013 R\u00a05")]
    public void WritesOnceWhatIsLongerThanOneCharacter(string locale, string options, string ends, string expected)
        => Check(locale, options, ends, expected);

    /// <summary>
    /// An abbreviation is part of what is around the digits, with the currency or the sign. Only the first end decides about the
    /// spaces, as in ICU.
    /// </summary>
    [Theory]
    [InlineData("en", Compact, "1000, 2000", "1K \u2013 2K")]
    [InlineData("en", CompactLong, "1000, 2000", "1\u20132 thousand")]
    [InlineData("en", CompactLong, "1000, 2000000", "1 thousand \u2013 2 million")]
    [InlineData("de", Compact, "1000000, 2000000", "1\u20132\u00a0Mio.")]
    [InlineData("en", Compact + ", " + Usd, "1000, 2000", "$1\u20132K")]
    [InlineData("en", Compact, "900, 2000", "900\u20132K")]
    [InlineData("en", Compact, "1000, 2000000", "1K \u2013 2M")]
    [InlineData("es", CompactLong, "1000000, 2000000", "1 mill\u00f3n - 2 millones")]
    [InlineData("fr", CompactLong, "1000, 2000", "mille \u2013 2 mille")]
    public void WritesACommonAbbreviationOnce(string locale, string options, string ends, string expected)
        => Check(locale, options, ends, expected);

    /// <summary>An exponent stays with its digits, whatever else is written once.</summary>
    [Theory]
    [InlineData("en", "notation: 'scientific'", "1000, 2000", "1E3 \u2013 2E3")]
    [InlineData("en", "notation: 'engineering'", "1000, 2000000", "1E3 \u2013 2E6")]
    [InlineData("en-CA", "notation: 'scientific', " + Usd, "1000, 2000", "US$1E3 \u2013 2E3")]
    [InlineData("en", "notation: 'scientific', style: 'unit', unit: 'meter'", "1000, 2000", "1E3 \u2013 2E3 m")]
    public void WritesAnExponentWithEachEnd(string locale, string options, string ends, string expected)
        => Check(locale, options, ends, expected);

    /// <summary>A name is written once, in the plural category CLDR gives the range.</summary>
    [Theory]
    [InlineData("en", "style: 'unit', unit: 'meter'", "1, 2", "1\u20132 m")]
    [InlineData("en", "style: 'unit', unit: 'meter', unitDisplay: 'long'", "0, 1", "0\u20131 meters")]
    [InlineData("en", "style: 'unit', unit: 'meter'", "-2, -1", "-2 \u2013 -1 m")]
    [InlineData("en", "style: 'unit', unit: 'meter', " + Compact, "1000, 2000", "1K \u2013 2K m")]
    [InlineData("ru", "style: 'unit', unit: 'day', unitDisplay: 'long'", "5, 22", "5\u201322 \u0434\u043d\u044f")]
    [InlineData("ja", "style: 'unit', unit: 'kilometer-per-hour', unitDisplay: 'long'", "1, 2", "\u6642\u901f 1\uff5e2 \u30ad\u30ed\u30e1\u30fc\u30c8\u30eb")]
    [InlineData("en", UsdName, "1, 2", "1\u20132 US dollars")]
    [InlineData("en", UsdName + ", " + CompactLong, "1000, 2000", "1\u20132 thousand US dollars")]
    [InlineData("en", "style: 'unit', unit: 'percent'", "1, 2", "1% \u2013 2%")]
    [InlineData("en", "style: 'unit', unit: 'percent', unitDisplay: 'long'", "1, 2", "1\u20132 percent")]
    public void WritesANameOnce(string locale, string options, string ends, string expected)
        => Check(locale, options, ends, expected);

    /// <summary>CLDR's range pattern of the locale, whose separator has its own spaces in some.</summary>
    [Theory]
    [InlineData("ja", "1, 2", "1\uff5e2")]
    [InlineData("ko", "1, 2", "1~2")]
    [InlineData("es", "1, 2", "1-2")]
    [InlineData("da", "1, 2", "1-2")]
    [InlineData("et", "1, 2", "1\u20122")]
    [InlineData("bg", "1, 2", "1 \u2013 2")]
    [InlineData("bg", "-2, -1", "-2 \u2013 -1")]
    [InlineData("pt-PT", "1, 2", "1 - 2")]
    [InlineData("pt", "1, 2", "1\u20132")]
    [InlineData("my", "1, 2", "\u1041 - \u1042")]
    public void WritesTheSeparatorOfTheLocale(string locale, string ends, string expected)
        => Check(locale, "", ends, expected);

    /// <summary>
    /// Two ends that are written alike are one value with the locale's approximately sign, which stands before a sign or where
    /// one would.
    /// </summary>
    [Theory]
    [InlineData("en", Usd, "2.9, 3.1", "~$3")]
    [InlineData("en", Usd, "-3.1, -2.9", "~-$3")]
    [InlineData("en", Usd + ", signDisplay: 'always'", "2.9, 3.1", "~+$3")]
    [InlineData("en", Usd + ", currencySign: 'accounting'", "2.9, 3.1", "~$3")]
    [InlineData("de", Eur, "2.9, 3.1", "\u22483\u00a0\u20ac")]
    [InlineData("fr", "", "1, 1", "\u22431")]
    [InlineData("ja", "", "1, 1", "\u7d041")]
    [InlineData("nl", Eur, "2.9, 3.1", "\u20ac\u00a0~3")]
    [InlineData("tr", "style: 'percent'", "1, 1", "~%100")]
    [InlineData("en", "style: 'unit', unit: 'meter', unitDisplay: 'long'", "1, 1", "~1 meter")]
    [InlineData("ja", "style: 'unit', unit: 'kilometer-per-hour', unitDisplay: 'long'", "1, 1", "\u6642\u901f \u7d041 \u30ad\u30ed\u30e1\u30fc\u30c8\u30eb")]
    [InlineData("en", Compact, "1001, 1002", "~1K")]
    public void WritesOneApproximateValue(string locale, string options, string ends, string expected)
        => Check(locale, options, ends, expected);

    /// <summary>What is written once belongs to both ends, and so does a literal that joins the separator.</summary>
    [Theory]
    [InlineData("en", Usd, "3, 5", "currency:startRange:$|integer:startRange:3|literal:shared: \u2013 |currency:endRange:$|integer:endRange:5")]
    [InlineData("en-CA", Usd, "3, 5", "currency:shared:US$|integer:startRange:3|literal:shared:\u2013|integer:endRange:5")]
    [InlineData("de", Eur, "3, 5", "integer:startRange:3|literal:shared:\u2013|integer:endRange:5|literal:shared:\u00a0|currency:shared:\u20ac")]
    [InlineData("en", "style: 'unit', unit: 'meter', " + Compact, "1000, 2000", "integer:startRange:1|compact:startRange:K|literal:shared: \u2013 |integer:endRange:2|compact:endRange:K|literal:shared: |unit:shared:m")]
    [InlineData("en", "notation: 'scientific'", "1000, 2000", "integer:startRange:1|exponentSeparator:startRange:E|exponentInteger:startRange:3|literal:shared: \u2013 |integer:endRange:2|exponentSeparator:endRange:E|exponentInteger:endRange:3")]
    [InlineData("en", Usd, "-3.1, -2.9", "approximatelySign:shared:~|minusSign:shared:-|currency:shared:$|integer:shared:3")]
    public void ReportsTheSourceOfEachPart(string locale, string options, string ends, string expected)
        => EveryLanguage.NewEngine().Evaluate($"new Intl.NumberFormat('{locale}', {{ {options} }}).formatRangeToParts({ends}).map(p => [p.type, p.source, p.value].join(':')).join('|')")
            .AsString().Should().Be(expected);

    private static void Check(string locale, string options, string ends, string expected)
    {
        var engine = EveryLanguage.NewEngine();
        engine.Evaluate($"var format = new Intl.NumberFormat('{locale}', {{ {options} }})");
        engine.Evaluate($"format.formatRange({ends})").AsString().Should().Be(expected);
        engine.Evaluate($"format.formatRangeToParts({ends}).map(p => p.value).join('')").AsString().Should().Be(expected, "the parts are the same text");
    }
}
