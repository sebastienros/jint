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
    [TestCase("{}", "0,3,-,-,auto")]
    [TestCase("{ maximumFractionDigits: 1 }", "0,1,-,-,auto")]
    [TestCase("{ minimumFractionDigits: 5 }", "5,5,-,-,auto")]
    [TestCase("{ maximumSignificantDigits: 3 }", "-,-,1,3,auto")]
    [TestCase("{ minimumSignificantDigits: 3 }", "-,-,3,21,auto")]
    [TestCase("{ minimumFractionDigits: 2, maximumSignificantDigits: 3 }", "-,-,1,3,auto")]
    [TestCase("{ minimumFractionDigits: 200, maximumSignificantDigits: 3 }", "-,-,1,3,auto")]
    [TestCase("{ notation: 'compact', minimumFractionDigits: 2 }", "2,3,-,-,auto")]
    [TestCase("{ notation: 'compact', maximumFractionDigits: 0 }", "0,0,-,-,auto")]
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
    [TestCase("{ notation: 'compact' }", "0,0,1,2,morePrecision")]
    [TestCase("{ roundingPriority: 'morePrecision' }", "0,3,1,21,morePrecision")]
    [TestCase("{ maximumSignificantDigits: 3, roundingPriority: 'lessPrecision' }", "0,3,1,3,lessPrecision")]
    public void ResolvesBothKindsOfDigitsWhenBothCount(string options, string expected)
    {
        var engine = new Engine();
        engine.Execute(Digits);

        engine.Evaluate($"digits(new Intl.NumberFormat('en', {options}))").AsString().Should().Be(expected);
        engine.Evaluate($"digits(new Intl.PluralRules('en', {options}))").AsString().Should().Be(expected);
    }

    [Test]
    public void PluralRulesResolvesEveryOptionInOrder()
    {
        new Engine().Evaluate("Object.entries(new Intl.PluralRules('en', { roundingMode: 'floor', trailingZeroDisplay: 'stripIfInteger' }).resolvedOptions()).map(e => e.join('=')).join(' ')")
            .AsString().Should().Be("locale=en type=cardinal notation=standard minimumIntegerDigits=1 minimumFractionDigits=0 maximumFractionDigits=3 "
                + "pluralCategories=one,other roundingIncrement=1 roundingMode=floor roundingPriority=auto trailingZeroDisplay=stripIfInteger");
    }

    [TestCase("{ minimumIntegerDigits: 0 }", "RangeError")]
    [TestCase("{ minimumIntegerDigits: 22 }", "RangeError")]
    [TestCase("{ minimumIntegerDigits: NaN }", "RangeError")]
    [TestCase("{ minimumFractionDigits: 2, maximumFractionDigits: 1 }", "RangeError")]
    [TestCase("{ minimumSignificantDigits: 0 }", "RangeError")]
    [TestCase("{ minimumSignificantDigits: 3, maximumSignificantDigits: 2 }", "RangeError")]
    [TestCase("{ maximumSignificantDigits: 22 }", "RangeError")]
    [TestCase("{ roundingIncrement: 3 }", "RangeError")]
    [TestCase("{ roundingIncrement: 5001 }", "RangeError")]
    [TestCase("{ roundingIncrement: 5, maximumFractionDigits: 2 }", "RangeError")]
    [TestCase("{ roundingIncrement: 5, maximumSignificantDigits: 2 }", "TypeError")]
    [TestCase("{ roundingIncrement: 5, roundingPriority: 'morePrecision' }", "TypeError")]
    [TestCase("{ roundingIncrement: 5, notation: 'compact' }", "TypeError")]
    [TestCase("{ roundingMode: 'up' }", "RangeError")]
    [TestCase("{ roundingPriority: 'none' }", "RangeError")]
    [TestCase("{ trailingZeroDisplay: 'never' }", "RangeError")]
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
    [TestCase("{ roundingIncrement: 5 }", "10")]
    [TestCase("{ roundingIncrement: 50, minimumFractionDigits: 2 }", "8.00")]
    public void ARoundingIncrementNeedsNoFractionDigits(string options, string expected)
    {
        new Engine().Evaluate($"new Intl.NumberFormat('en', {options}).format(7.8)").AsString().Should().Be(expected);
    }

    /// <summary>The number as it is rounded decides whether it is an integer.</summary>
    [TestCase("{ minimumFractionDigits: 2 }", "3", "3")]
    [TestCase("{ minimumFractionDigits: 2 }", "'3.000'", "3")]
    [TestCase("{ minimumFractionDigits: 2 }", "3n", "3")]
    [TestCase("{ minimumFractionDigits: 2 }", "3.1", "3.10")]
    [TestCase("{ minimumSignificantDigits: 4 }", "3", "3")]
    [TestCase("{ style: 'currency', currency: 'USD' }", "3", "$3")]
    [TestCase("{ style: 'currency', currency: 'USD' }", "3.5", "$3.50")]
    [TestCase("{ style: 'currency', currency: 'USD' }", "2.999", "$3")]
    [TestCase("{ notation: 'compact', minimumFractionDigits: 1 }", "3000", "3K")]
    public void StripsTheFractionZerosOfAnInteger(string options, string value, string expected)
    {
        var engine = new Engine();
        engine.Execute($"const format = new Intl.NumberFormat('en', {{ ...{options}, trailingZeroDisplay: 'stripIfInteger' }})");

        engine.Evaluate($"format.format({value})").AsString().Should().Be(expected);
        engine.Evaluate($"format.formatToParts({value}).map(p => p.value).join('')").AsString().Should().Be(expected);
    }

    [Test]
    public void CompactNotationWithAMinimumOfFractionDigitsKeepsTheDefaultMaximum()
    {
        new Engine().Evaluate("new Intl.NumberFormat('en', { notation: 'compact', minimumFractionDigits: 2 }).format(1234567)")
            .AsString().Should().Be("1.235M");
    }
}
