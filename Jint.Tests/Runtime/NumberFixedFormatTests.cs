#nullable enable

using Jint.Native.Number;
using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// <c>toFixed</c> formats usual values with 128-bit integers (<c>NumberPrototype.TryFormatFixed</c>) and every other value with
/// the digits of the exact generator. Both have to give the same text for every value that the first one takes.
/// https://tc39.es/ecma262/#sec-number.prototype.tofixed
/// </summary>
public class NumberFixedFormatTests
{
    private static int Compare(double x, int fractionDigits)
    {
        // The caller of TryFormatFixed has dealt with whole numbers.
        if (x % 1 == 0 || NumberPrototype.TryFormatFixed(x, fractionDigits) is not { } text)
        {
            return 0;
        }

        var expected = NumberPrototype.GenerateFixedString(x, fractionDigits);
        if (!string.Equals(text, expected, StringComparison.Ordinal))
        {
            Assert.Fail($"({x:R}).toFixed({fractionDigits}) is {expected} and not {text}");
        }

        return 1;
    }

    [Test]
    public void EveryDecimalWithThreeDigitsIsTheSame()
    {
        var compared = 0;
        for (var i = 0; i < 100_000; i++)
        {
            for (var digits = 0; digits <= 4; digits++)
            {
                compared += Compare(i / 1000d, digits);
                compared += Compare(-i / 100d, digits);
            }
        }

        compared.Should().Be(5 * (100_000 - 100) + 5 * (100_000 - 1_000));
    }

    [Test]
    public void EveryTieIsTheSame()
    {
        // k / 2^j is exactly between two texts when it has one binary digit more than the text has decimal ones.
        var compared = 0;
        for (var power = 1; power <= 20; power++)
        {
            for (var i = 1; i < 2_000; i += 2)
            {
                for (var digits = 0; digits <= 19; digits++)
                {
                    compared += Compare(i / (double) (1L << power), digits);
                    compared += Compare(1_000_000 + i / (double) (1L << power), digits);
                }
            }
        }

        compared.Should().BeGreaterThan(600_000);
    }

    [Test]
    public void RandomBitsAreTheSame()
    {
        var random = new Random(5365);
        var compared = 0;
        for (var i = 0; i < 400_000; i++)
        {
            // every exponent from 2^-75 to 2^53, so that both ends of what is taken are in it
            var mantissa = 1 + random.NextDouble();
            var x = mantissa * Math.Pow(2, random.Next(-75, 54));
            compared += Compare(random.Next(2) == 0 ? x : -x, random.Next(0, 22));
        }

        compared.Should().BeGreaterThan(200_000);
    }

    [TestCase(0.5, 0, "1")]
    [TestCase(1.005, 2, "1.00")]
    [TestCase(-1e-7, 2, "-0.00")]
    [TestCase(9.995, 2, "9.99")]
    [TestCase(99.995, 2, "100.00")]
    [TestCase(0.000001, 7, "0.0000010")]
    [TestCase(4503599627370495.5, 1, "4503599627370495.5")]
    [TestCase(4503599627370495.5, 3, "4503599627370495.500")]
    [TestCase(0.1, 19, "0.1000000000000000056")]
    [TestCase(1.5, 19, "1.5000000000000000000")]
    public void TheShortPathTakesUsualValues(double x, int fractionDigits, string expected)
        => NumberPrototype.TryFormatFixed(x, fractionDigits).Should().Be(expected);

    [TestCase(0.5, "1")]
    [TestCase(1.5, "2")]
    [TestCase(2.5, "3")]
    [TestCase(-2.5, "-3")]
    [TestCase(0.49999999999999994, "0")]
    [TestCase(-0.49999999999999994, "-0")]
    [TestCase(1e-30, "0")]
    [TestCase(-double.Epsilon, "-0")]
    [TestCase(4503599627370495.5, "4503599627370496")]
    [TestCase(-0d, "0")]
    public void ToFixedWithoutDigitsRoundsTiesAwayFromZero(double x, string expected)
    {
        var engine = new Engine();

        engine.Invoke(engine.Evaluate("x => x.toFixed(0)"), x).AsString().Should().Be(expected);
    }

    [TestCase(0.5, 20)]
    [TestCase(1e-30, 2)]
    [TestCase(double.Epsilon, 2)]
    [TestCase(4503599627370495.5, 19)]
    public void OtherValuesAreLeftToTheGenerator(double x, int fractionDigits)
        => NumberPrototype.TryFormatFixed(x, fractionDigits).Should().BeNull();

    [Test]
    public void ToStringGivesTheShortestTextOfWholeNumbers()
    {
        var engine = new Engine();
        var toText = engine.Evaluate("x => x.toString()");
        double[] values = [0, -0d, 1, -1, 1023, 1024, 1025, 123000, -123000, 4294967296, 9007199254740991, -9007199254740991, 9007199254740992, 1e20, 1e21, 1152921504606846976, 1.5, -1e-7, double.NaN, double.NegativeInfinity];

        foreach (var value in values)
        {
            engine.Invoke(toText, value).AsString().Should().Be(NumberPrototype.ToNumberString(value));
        }
    }
}
