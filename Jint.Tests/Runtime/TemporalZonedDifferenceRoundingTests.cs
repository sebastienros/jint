#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// The time of a difference between zoned dates, which is rounded apart from its days:
/// https://tc39.es/proposal-temporal/#sec-temporal-nudgetozonedtime
/// </summary>
public class TemporalZonedDifferenceRoundingTests
{
    // Below, at and above the half of a minute.
    [TestCase("halfCeil", "-P1DT20S", "-P1D")]
    [TestCase("halfCeil", "-P1DT30S", "-P1D")]
    [TestCase("halfCeil", "-P1DT40S", "-P1DT1M")]
    [TestCase("halfCeil", "P1DT30S", "P1DT1M")]
    [TestCase("halfFloor", "-P1DT20S", "-P1D")]
    [TestCase("halfFloor", "-P1DT30S", "-P1DT1M")]
    [TestCase("halfFloor", "-P1DT40S", "-P1DT1M")]
    [TestCase("halfFloor", "P1DT30S", "P1D")]
    [TestCase("halfExpand", "-P1DT30S", "-P1DT1M")]
    [TestCase("halfTrunc", "-P1DT30S", "-P1D")]
    [TestCase("halfEven", "-P1DT30S", "-P1D")]
    [TestCase("halfEven", "-P1DT1M30S", "-P1DT2M")]
    public void AMinuteIsRoundedToTheNearest(string roundingMode, string duration, string expected)
        => AssertRounded(duration, $"smallestUnit: 'minute', roundingMode: '{roundingMode}'", expected);

    // Half of 5 is 2.5: 2 is less than that, and 3 is more.
    [TestCase("halfCeil", "P1DT0.000000002S", "P1D")]
    [TestCase("halfCeil", "-P1DT0.000000003S", "-P1DT0.000000005S")]
    [TestCase("halfFloor", "P1DT0.000000003S", "P1DT0.000000005S")]
    [TestCase("halfFloor", "-P1DT0.000000002S", "-P1D")]
    [TestCase("halfExpand", "P1DT0.000000002S", "P1D")]
    [TestCase("halfExpand", "-P1DT0.000000002S", "-P1D")]
    [TestCase("halfTrunc", "P1DT0.000000003S", "P1DT0.000000005S")]
    [TestCase("halfEven", "P1DT0.000000007S", "P1DT0.000000005S")]
    public void TheHalfOfAnOddIncrementIsNotAWholeNumber(string roundingMode, string duration, string expected)
        => AssertRounded(duration, $"smallestUnit: 'nanosecond', roundingIncrement: 5, roundingMode: '{roundingMode}'", expected);

    private static void AssertRounded(string duration, string options, string expected)
    {
        var engine = new Engine();
        engine.Execute($"var start = Temporal.ZonedDateTime.from('2024-01-01[UTC]'), end = start.add('{duration}'), options = {{ largestUnit: 'day', {options} }};");

        engine.Evaluate("start.until(end, options).toString()").AsString().Should().Be(expected);
        engine.Evaluate("end.since(start, options).toString()").AsString().Should().Be(expected);
        engine.Evaluate($"Temporal.Duration.from('{duration}').round({{ ...options, relativeTo: start }}).toString()").AsString().Should().Be(expected);
    }
}
