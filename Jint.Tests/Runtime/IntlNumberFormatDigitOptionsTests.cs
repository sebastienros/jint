#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// <c>Intl.NumberFormat</c> and <c>Intl.PluralRules</c> read the options that round a number with one algorithm,
/// https://tc39.es/ecma402/#sec-setnumberformatdigitoptions. Every expected value is what Node 26 answers, unless the test
/// says otherwise.
/// </summary>
public class IntlNumberFormatDigitOptionsTests
{
    private const string Digits =
        """
        function digits(formatter) {
            const resolved = formatter.resolvedOptions();
            return ['minimumFractionDigits', 'maximumFractionDigits', 'minimumSignificantDigits', 'maximumSignificantDigits', 'roundingPriority']
                .map(key => key in resolved ? resolved[key] : '-').join();
        }
        """;

    /// <summary>The digits that do not count are not there.</summary>
    [Theory]
    [InlineData("{}", "0,3,-,-,auto")]
    [InlineData("{ maximumFractionDigits: 1 }", "0,1,-,-,auto")]
    [InlineData("{ minimumFractionDigits: 5 }", "5,5,-,-,auto")]
    [InlineData("{ maximumSignificantDigits: 3 }", "-,-,1,3,auto")]
    [InlineData("{ minimumSignificantDigits: 3 }", "-,-,3,21,auto")]
    [InlineData("{ minimumFractionDigits: 2, maximumSignificantDigits: 3 }", "-,-,1,3,auto")]
    [InlineData("{ minimumFractionDigits: 200, maximumSignificantDigits: 3 }", "-,-,1,3,auto")]
    [InlineData("{ notation: 'compact', minimumFractionDigits: 2 }", "2,3,-,-,auto")]
    [InlineData("{ notation: 'compact', maximumFractionDigits: 0 }", "0,0,-,-,auto")]
    public void ResolvesTheDigitsThatCount(string options, string expected)
    {
        var engine = new Engine();
        engine.Execute(Digits);

        engine.Evaluate($"digits(new Intl.NumberFormat('en', {options}))").AsString().Should().Be(expected);
        engine.Evaluate($"digits(new Intl.PluralRules('en', {options}))").AsString().Should().Be(expected);
    }

    /// <summary>
    /// When both kinds of digits count, both are there. Node 26 leaves the fraction digits out for <c>Intl.PluralRules</c>
    /// alone, although https://tc39.es/ecma402/#sec-intl.pluralrules.prototype.resolvedoptions lists them.
    /// </summary>
    [Theory]
    [InlineData("{ notation: 'compact' }", "0,0,1,2,morePrecision")]
    [InlineData("{ roundingPriority: 'morePrecision' }", "0,3,1,21,morePrecision")]
    [InlineData("{ maximumSignificantDigits: 3, roundingPriority: 'lessPrecision' }", "0,3,1,3,lessPrecision")]
    public void ResolvesBothKindsOfDigitsWhenBothCount(string options, string expected)
    {
        var engine = new Engine();
        engine.Execute(Digits);

        engine.Evaluate($"digits(new Intl.NumberFormat('en', {options}))").AsString().Should().Be(expected);
        engine.Evaluate($"digits(new Intl.PluralRules('en', {options}))").AsString().Should().Be(expected);
    }

    [Fact]
    public void PluralRulesResolvesEveryOptionInOrder()
    {
        new Engine().Evaluate("Object.entries(new Intl.PluralRules('en', { roundingMode: 'floor', trailingZeroDisplay: 'stripIfInteger' }).resolvedOptions()).map(e => e.join('=')).join(' ')")
            .AsString().Should().Be("locale=en type=cardinal notation=standard minimumIntegerDigits=1 minimumFractionDigits=0 maximumFractionDigits=3 "
                + "pluralCategories=one,other roundingIncrement=1 roundingMode=floor roundingPriority=auto trailingZeroDisplay=stripIfInteger");
    }

    [Theory]
    [InlineData("{ minimumIntegerDigits: 0 }", "RangeError")]
    [InlineData("{ minimumIntegerDigits: 22 }", "RangeError")]
    [InlineData("{ minimumIntegerDigits: NaN }", "RangeError")]
    [InlineData("{ minimumFractionDigits: 2, maximumFractionDigits: 1 }", "RangeError")]
    [InlineData("{ minimumSignificantDigits: 0 }", "RangeError")]
    [InlineData("{ minimumSignificantDigits: 3, maximumSignificantDigits: 2 }", "RangeError")]
    [InlineData("{ maximumSignificantDigits: 22 }", "RangeError")]
    [InlineData("{ roundingIncrement: 3 }", "RangeError")]
    [InlineData("{ roundingIncrement: 5001 }", "RangeError")]
    [InlineData("{ roundingIncrement: 5, maximumFractionDigits: 2 }", "RangeError")]
    [InlineData("{ roundingIncrement: 5, maximumSignificantDigits: 2 }", "TypeError")]
    [InlineData("{ roundingIncrement: 5, roundingPriority: 'morePrecision' }", "TypeError")]
    [InlineData("{ roundingIncrement: 5, notation: 'compact' }", "TypeError")]
    [InlineData("{ roundingMode: 'up' }", "RangeError")]
    [InlineData("{ roundingPriority: 'none' }", "RangeError")]
    [InlineData("{ trailingZeroDisplay: 'never' }", "RangeError")]
    public void RefusesOptionsThatAreOutOfRangeOrDoNotGoTogether(string options, string expected)
    {
        var engine = new Engine();
        foreach (var constructor in new[] { "NumberFormat", "PluralRules" })
        {
            engine.Evaluate($"(function () {{ try {{ new Intl.{constructor}('en', {options}); return 'none'; }} catch (e) {{ return e.name; }} }})()")
                .AsString().Should().Be(expected, constructor);
        }
    }

    /// <summary>
    /// With an increment the maximum of the fraction digits is their minimum by default, so the increment alone counts in
    /// ones. Node 26 throws a RangeError here.
    /// </summary>
    [Theory]
    [InlineData("{ roundingIncrement: 5 }", "10")]
    [InlineData("{ roundingIncrement: 50, minimumFractionDigits: 2 }", "8.00")]
    public void ARoundingIncrementNeedsNoFractionDigits(string options, string expected)
    {
        new Engine().Evaluate($"new Intl.NumberFormat('en', {options}).format(7.8)").AsString().Should().Be(expected);
    }

    /// <summary>The number as it is rounded decides whether it is an integer.</summary>
    [Theory]
    [InlineData("{ minimumFractionDigits: 2 }", "3", "3")]
    [InlineData("{ minimumFractionDigits: 2 }", "'3.000'", "3")]
    [InlineData("{ minimumFractionDigits: 2 }", "3n", "3")]
    [InlineData("{ minimumFractionDigits: 2 }", "3.1", "3.10")]
    [InlineData("{ minimumSignificantDigits: 4 }", "3", "3")]
    [InlineData("{ style: 'currency', currency: 'USD' }", "3", "$3")]
    [InlineData("{ style: 'currency', currency: 'USD' }", "3.5", "$3.50")]
    [InlineData("{ style: 'currency', currency: 'USD' }", "2.999", "$3")]
    [InlineData("{ notation: 'compact', minimumFractionDigits: 1 }", "3000", "3K")]
    public void StripsTheFractionZerosOfAnInteger(string options, string value, string expected)
    {
        var engine = new Engine();
        engine.Execute($"const format = new Intl.NumberFormat('en', {{ ...{options}, trailingZeroDisplay: 'stripIfInteger' }})");

        engine.Evaluate($"format.format({value})").AsString().Should().Be(expected);
        engine.Evaluate($"format.formatToParts({value}).map(p => p.value).join('')").AsString().Should().Be(expected);
    }

    /// <summary>
    /// A Number is rounded by the digits of its <c>Number::toString</c>, as a string of the same digits is, and not by a product
    /// that a <see cref="double"/> can hold only in part or not at all.
    /// </summary>
    [Theory]
    [InlineData("{ style: 'currency', currency: 'USD' }", "1100000.005", "$1,100,000.01")]
    [InlineData("{ maximumFractionDigits: 2 }", "1.00499999999999", "1")]
    [InlineData("{ roundingMode: 'trunc', maximumFractionDigits: 0 }", "999.9999999999999", "999")]
    [InlineData("{ roundingMode: 'floor', maximumFractionDigits: 2 }", "0.9999999999999999", "0.99")]
    [InlineData("{ roundingMode: 'ceil', maximumFractionDigits: 0 }", "1.0000000000000002", "2")]
    [InlineData("{ roundingMode: 'expand', maximumFractionDigits: 2 }", "-1.0000000000001", "-1.01")]
    [InlineData("{ roundingMode: 'ceil' }", "5e-324", "0.001")]
    [InlineData("{ roundingMode: 'floor' }", "-5e-324", "-0.001")]
    [InlineData("{ roundingMode: 'ceil' }", "-5e-324", "-0")]
    [InlineData("{ roundingMode: 'ceil', maximumSignificantDigits: 2 }", "1.0000000000001", "1.1")]
    [InlineData("{ maximumSignificantDigits: 3 }", "999.5", "1,000")]
    [InlineData("{ maximumSignificantDigits: 3 }", "0.0099951", "0.01")]
    [InlineData("{ roundingMode: 'halfEven', maximumSignificantDigits: 2 }", "1.25", "1.2")]
    [InlineData("{ roundingMode: 'halfEven', maximumSignificantDigits: 2 }", "1.35", "1.4")]
    [InlineData("{ roundingMode: 'halfEven', maximumSignificantDigits: 2 }", "1.2500001", "1.3")]
    [InlineData("{ roundingMode: 'halfTrunc', maximumSignificantDigits: 2 }", "-1.25", "-1.2")]
    [InlineData("{ roundingMode: 'halfFloor', maximumSignificantDigits: 2 }", "-1.25", "-1.3")]
    [InlineData("{ roundingMode: 'halfCeil', maximumSignificantDigits: 2 }", "-1.25", "-1.2")]
    [InlineData("{ roundingMode: 'trunc', maximumSignificantDigits: 1 }", "999", "900")]
    [InlineData("{ maximumSignificantDigits: 2 }", "1.04", "1")]
    [InlineData("{ minimumSignificantDigits: 2, maximumSignificantDigits: 2 }", "1.04", "1.0")]
    [InlineData("{ minimumIntegerDigits: 6 }", "12.5", "000,012.5")]
    // a number that is smaller than the last place, or that starts in the one after it
    [InlineData("{ maximumFractionDigits: 2 }", "0.005", "0.01")]
    [InlineData("{ maximumFractionDigits: 2 }", "0.0049999", "0")]
    [InlineData("{ maximumFractionDigits: 2 }", "0.00009", "0")]
    [InlineData("{ roundingMode: 'expand', maximumFractionDigits: 2 }", "0.00001", "0.01")]
    [InlineData("{ roundingMode: 'halfEven', maximumFractionDigits: 0 }", "0.5", "0")]
    [InlineData("{ roundingMode: 'halfEven', maximumFractionDigits: 0 }", "1.5", "2")]
    [InlineData("{ roundingMode: 'halfTrunc', maximumFractionDigits: 0 }", "0.51", "1")]
    // a carry through every digit
    [InlineData("{ maximumFractionDigits: 2 }", "999.995", "1,000")]
    [InlineData("{ minimumFractionDigits: 2, maximumFractionDigits: 2 }", "-0.999", "-1.00")]
    public void RoundsANumberByItsDecimalDigits(string options, string value, string expected)
    {
        var engine = new Engine();
        engine.Execute($"const format = new Intl.NumberFormat('en', {options})");

        engine.Evaluate($"format.format({value})").AsString().Should().Be(expected);
        if (!value.Contains("e-"))
        {
            engine.Evaluate($"format.format('{value}')").AsString().Should().Be(expected);
        }
    }

    [Theory]
    [InlineData("maximumSignificantDigits: 3", 180)]
    [InlineData("maximumSignificantDigits: 3, roundingMode: 'floor'", 179)]
    [InlineData("maximumSignificantDigits: 1, roundingMode: 'ceil'", 200)]
    public void RoundsTheLargestNumber(string options, int firstGroup)
    {
        new Engine().Evaluate($"new Intl.NumberFormat('en', {{ {options} }}).format(Number.MAX_VALUE)")
            .AsString().Should().Be(firstGroup + string.Concat(Enumerable.Repeat(",000", 102)));
    }

    [Fact]
    public void CompactNotationWithAMinimumOfFractionDigitsKeepsTheDefaultMaximum()
    {
        new Engine().Evaluate("new Intl.NumberFormat('en', { notation: 'compact', minimumFractionDigits: 2 }).format(1234567)")
            .AsString().Should().Be("1.235M");
    }
}
