#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// The time of a difference between zoned dates is rounded apart from its days:
/// https://tc39.es/proposal-temporal/#sec-temporal-nudgetozonedtime. When that fills a day, it can fill a week, a month or a
/// year too: https://tc39.es/proposal-temporal/#sec-temporal-bubblerelativeduration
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

    // Rounded up to the hour, each of these is a whole week, month or year. Its end is a midnight of the zone, not one of UTC.
    [Test]
    public void AFullUnitIsCarriedInEveryTimeZone(
        [Values("UTC", "Europe/Helsinki", "Asia/Kolkata", "America/New_York")] string timeZone,
        [Values("", "-")] string sign,
        [Values("week P6DT23H50M P1W", "month P30DT23H50M P1M", "year P11M30DT23H50M P1Y")] string difference)
    {
        var parts = difference.Split(' ');
        var engine = new Engine();
        engine.Execute($"var start = Temporal.ZonedDateTime.from('2024-01-01[{timeZone}]'), duration = Temporal.Duration.from('{sign}{parts[1]}'), end = start.add(duration);");
        engine.Execute($"var options = {{ largestUnit: '{parts[0]}', smallestUnit: 'hour', roundingMode: 'expand' }};");

        engine.Evaluate("start.until(end, options).toString()").AsString().Should().Be(sign + parts[2]);
        engine.Evaluate("start.since(end, options).negated().toString()").AsString().Should().Be(sign + parts[2]);
        engine.Evaluate("duration.round({ ...options, relativeTo: start }).toString()").AsString().Should().Be(sign + parts[2]);
    }

    // The clocks change on the last day of the week, which has 23 or 25 hours, and the week is full when they are over.
    [TestCase("2024-03-25[Europe/Helsinki]", "2024-03-31T21:50[Europe/Helsinki]", "P6DT21H")]
    [TestCase("2024-03-25[Europe/Helsinki]", "2024-03-31T23:50[Europe/Helsinki]", "P1W")]
    [TestCase("2024-10-21[Europe/Helsinki]", "2024-10-27T22:50[Europe/Helsinki]", "P6DT24H")]
    [TestCase("2024-10-21[Europe/Helsinki]", "2024-10-27T23:50[Europe/Helsinki]", "P1W")]
    [TestCase("2024-03-17[America/New_York]", "2024-03-10T00:10[America/New_York]", "-P1W")]
    [TestCase("2024-11-10[America/New_York]", "2024-11-03T00:10[America/New_York]", "-P1W")]
    public void AWeekThatEndsWithAChangeOfClocksIsCarriedWhenItIsFull(string start, string end, string expected)
    {
        new Engine().Evaluate($"Temporal.ZonedDateTime.from('{start}').until('{end}', {{ largestUnit: 'week', smallestUnit: 'hour', roundingMode: 'expand' }}).toString()")
            .AsString().Should().Be(expected);
    }

    private static void AssertRounded(string duration, string options, string expected)
    {
        var engine = new Engine();
        engine.Execute($"var start = Temporal.ZonedDateTime.from('2024-01-01[UTC]'), end = start.add('{duration}'), options = {{ largestUnit: 'day', {options} }};");

        engine.Evaluate("start.until(end, options).toString()").AsString().Should().Be(expected);
        engine.Evaluate("end.since(start, options).toString()").AsString().Should().Be(expected);
        engine.Evaluate($"Temporal.Duration.from('{duration}').round({{ ...options, relativeTo: start }}).toString()").AsString().Should().Be(expected);
    }
}
