#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// The difference of two dates without a time zone, in a unit it has more than 2^53 of. The fields of a duration are
/// Numbers, but rounding and totals work on the exact time: https://tc39.es/proposal-temporal/#sec-temporal-totaltimeduration
/// </summary>
public class TemporalLongDifferenceTests
{
    // 120,000 days are 10,368,000,000,000,000 microseconds, where only even ones are Numbers. The exact total is 1.014 more.
    private const string Long = "Temporal.Duration.from({ days: 120000, microseconds: 1, nanoseconds: 14 })";

    [Theory]
    [InlineData("{ unit: 'microseconds' }")]
    [InlineData("{ unit: 'microseconds', relativeTo: Temporal.PlainDate.from('1700-01-01') }")]
    [InlineData("{ unit: 'microseconds', relativeTo: Temporal.ZonedDateTime.from('1700-01-01[UTC]') }")]
    public void ATotalIsTheNumberNearestToTheExactOne(string options)
    {
        new Engine().Evaluate($"{Long}.total({options})").AsNumber().Should().Be(10_368_000_000_000_002);
        new Engine().Evaluate($"{Long}.negated().total({options.Replace("1700", "2300")})").AsNumber().Should().Be(-10_368_000_000_000_002);
    }

    // 104 days are close to 2^53 nanoseconds, and 200 days are past it: their total has to be rounded, not cut off.
    [Theory]
    [InlineData(1, 17_280_000_000_000_000)]
    [InlineData(2, 17_280_000_000_000_002)]
    [InlineData(3, 17_280_000_000_000_004)]
    public void ATotalOfNanosecondsIsRoundedToTheNearestNumber(int nanoseconds, double expected)
    {
        new Engine().Evaluate($"Temporal.Duration.from({{ days: 200, nanoseconds: {nanoseconds} }}).total({{ unit: 'nanoseconds', relativeTo: Temporal.PlainDate.from('2024-01-01') }})")
            .AsNumber().Should().Be(expected);
    }

    [Theory]
    [InlineData("ceil", 1, 10_368_000_000_000_002)]
    [InlineData("floor", 2, 10_368_000_000_000_000)]
    [InlineData("halfExpand", 2, 10_368_000_000_000_002)]
    public void ADifferenceIsRoundedFromTheExactTime(string roundingMode, int increment, double expected)
    {
        var engine = new Engine();
        var options = $"largestUnit: 'microseconds', smallestUnit: 'microseconds', roundingMode: '{roundingMode}', roundingIncrement: {increment}";

        engine.Execute("var start = Temporal.PlainDateTime.from('1700-01-01');");
        engine.Evaluate($"start.until(start.add({Long}), {{ {options} }}).microseconds").AsNumber().Should().Be(expected);
        engine.Evaluate($"start.add({Long}).since(start, {{ {options} }}).microseconds").AsNumber().Should().Be(expected);
        engine.Evaluate($"{Long}.round({{ {options}, relativeTo: start }}).microseconds").AsNumber().Should().Be(expected);
        engine.Evaluate($"{Long}.round({{ {options} }}).microseconds").AsNumber().Should().Be(expected);
    }
}
