#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// The group separators of the numbers <c>Intl.DurationFormat</c> writes. Main keeps these in
/// <c>IntlDurationFormatTests</c>, which 4.x does not have.
/// </summary>
public class IntlDurationFormatGroupingTests
{
    private readonly Engine _engine = new();

    /// <summary>
    /// https://tc39.es/ecma402/#sec-partitiondurationformatpattern formats a unit that is not numeric with a NumberFormat
    /// that keeps its default grouping, so the number is written as <c>Intl.NumberFormat</c> writes it, in both lanes.
    /// </summary>
    [Theory]
    [InlineData("en", "{ style: 'long' }", "{ days: 1234567 }", "1,234,567 days")]
    [InlineData("en", "{}", "{ hours: 12345 }", "12,345 hr")]
    [InlineData("en", "{ style: 'narrow' }", "{ hours: 12345 }", "12,345h")]
    [InlineData("en", "{ style: 'long' }", "{ days: -1234567 }", "-1,234,567 days")]
    [InlineData("en", "{ style: 'long' }", "{ days: 999, milliseconds: 1000 }", "999 days, 1,000 milliseconds")]
    [InlineData("en-IN", "{ style: 'long' }", "{ days: 1234567 }", "12,34,567 days")]
    public void AUnitWithANameGroupsItsDigits(string locale, string options, string duration, string expected)
    {
        FormatBothWays(locale, options, duration).Should().Be($"{expected}|{expected}");
    }

    /// <summary>
    /// A locale whose "auto" grouping needs two digits before the first separator gets that rule from
    /// <c>Intl.NumberFormat</c>, in every style.
    /// </summary>
    [Theory]
    [InlineData("{ style: 'long' }", 1234)]
    [InlineData("{ style: 'long' }", 12345)]
    [InlineData("{ style: 'digital' }", 1234)]
    [InlineData("{ style: 'digital' }", 12345)]
    public void PolishGroupsAsItsNumberFormatDoes(string options, int days)
    {
        var number = _engine.Evaluate($"new Intl.NumberFormat('pl').format({days})").AsString();

        var both = FormatBothWays("pl", options, $"{{ days: {days} }}").Split('|');

        both[0].Should().StartWith(number + " ");
        both[1].Should().Be(both[0]);
    }

    /// <summary>The number a unit shares with the fractional unit after it is grouped before its decimal separator only.</summary>
    [Theory]
    [InlineData("en", "{ microseconds: 'numeric' }", "{ milliseconds: 12345, microseconds: 678, nanoseconds: 901 }", "12,345.678901 ms")]
    [InlineData("en", "{ nanoseconds: 'numeric' }", "{ microseconds: 12345, nanoseconds: 6 }", "12,345.006 \u03bcs")]
    [InlineData("de", "{ microseconds: 'numeric' }", "{ milliseconds: 12345, microseconds: 6 }", "12.345,006 ")]
    [InlineData("en", "{ microseconds: 'numeric' }", "{ milliseconds: 12345 }", "12,345 ms")]
    public void AUnitWithAFractionGroupsItsIntegerDigits(string locale, string options, string duration, string expected)
    {
        _engine.Evaluate($"new Intl.DurationFormat('{locale}', {options}).format({duration})").AsString().Should().StartWith(expected);
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-formatnumerichours, https://tc39.es/ecma402/#sec-formatnumericminutes and
    /// https://tc39.es/ecma402/#sec-formatnumericseconds turn grouping off.
    /// </summary>
    [Theory]
    [InlineData("{ style: 'digital' }", "{ hours: 12345 }", "12345:00:00")]
    [InlineData("{ hours: 'numeric' }", "{ hours: 12345 }", "12345:00:00")]
    [InlineData("{ minutes: 'numeric' }", "{ minutes: 12345 }", "12345:00")]
    [InlineData("{ seconds: 'numeric' }", "{ seconds: 12345, milliseconds: 500 }", "12345.5")]
    public void ANumericUnitIsNotGrouped(string options, string duration, string expected)
    {
        _engine.Evaluate($"new Intl.DurationFormat('en', {options}).format({duration})").AsString().Should().Be(expected);
    }

    /// <summary>The separators are parts of their own, with the unit of the number they belong to.</summary>
    [Fact]
    public void FormatToPartsReportsTheGroupSeparators()
    {
        _engine.Evaluate(
            """
            new Intl.DurationFormat('en', { style: 'long' }).formatToParts({ days: 1234567 })
                .map(function (p) { return p.type + ':' + p.value + ':' + p.unit; }).join('|')
            """).AsString().Should().Be("integer:1:day|group:,:day|integer:234:day|group:,:day|integer:567:day|literal: :day|unit:days:day");
    }

    private string FormatBothWays(string locale, string options, string duration) => _engine.Evaluate(
        $$"""
        (function () {
            var df = new Intl.DurationFormat('{{locale}}', {{options}});
            var d = {{duration}};
            return df.format(d) + '|' + df.formatToParts(d).map(function (p) { return p.value; }).join('');
        })()
        """).AsString();
}
