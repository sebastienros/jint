#nullable enable

using Jint.Native.Intl;

namespace Jint.Tests.Runtime;

/// <summary>
/// The units of a duration are a unit list of the locale: https://tc39.es/ecma402/#sec-listformatparts
/// </summary>
public class IntlDurationFormatListTests
{
    [Theory]
    [InlineData("long", "{ days: 2 }", "2 days")]
    [InlineData("long", "{ days: 2, hours: 1 }", "2 days (long two) 1 hour")]
    [InlineData("long", "{ days: 2, hours: 1, minutes: 3 }", "2 days (long middle) 1 hour (long end) 3 minutes")]
    [InlineData("short", "{ days: 2, hours: 1, minutes: 3 }", "2 days (short middle) 1 hr (short end) 3 min")]
    [InlineData("narrow", "{ days: 2, hours: 1 }", "2d (narrow two) 1h")]
    [InlineData("digital", "{ days: 2, hours: 1 }", "2 days (short two) 1:00:00")]
    public void TheProvidersUnitListJoinsTheUnits(string style, string duration, string expected)
    {
        var engine = new Engine(options => options.Intl.CldrProvider = new UnitListProvider());
        engine.Execute($"var format = new Intl.DurationFormat('en', {{ style: '{style}' }}), duration = {duration};");

        engine.Evaluate("format.format(duration)").AsString().Should().Be(expected);
        engine.Evaluate("format.formatToParts(duration).map(p => p.value).join('')").AsString().Should().Be(expected);
        engine.Evaluate("format.formatToParts(duration).filter(p => p.unit === undefined && p.value !== ':').every(p => p.type === 'literal')").AsBoolean().Should().BeTrue();
    }

    private sealed class UnitListProvider : DelegatingCldrProvider
    {
        public override ListPatterns? GetListPatterns(string locale, string type, string style)
        {
            // The two patterns of three or more units differ from the one of two
            string Pattern(string place) => $"{{0}} ({style} {place}) {{1}}";
            return type == "unit"
                ? new ListPatterns { Start = Pattern("middle"), Middle = Pattern("middle"), End = Pattern("end"), Two = Pattern("two") }
                : base.GetListPatterns(locale, type, style);
        }
    }
}
