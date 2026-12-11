#nullable enable

using System.Globalization;
using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// An <c>Intl.DateTimeFormat</c> given no <c>timeZone</c> formats in, and reports, the engine's zone - the one
/// <c>Date</c> and <c>Temporal.Now</c> answer in - not the machine's: https://tc39.es/ecma402/#sec-createdatetimeformat.
/// </summary>
public class IntlDateTimeFormatEngineTimeZoneTests
{
    // Tokyo is nine hours from UTC with no daylight saving time, so no machine zone formats like it.
    private static readonly DateTimeOffset JulyNoonUtc = new(2024, 7, 15, 12, 0, 0, TimeSpan.Zero);

    private const string Options = "{ year: 'numeric', month: 'numeric', day: 'numeric', hour: 'numeric', minute: 'numeric', hourCycle: 'h23' }";

    [Theory]
    [InlineData("format(0)")]
    [InlineData("format(new Date(0))")]
    [InlineData("format()")]
    [InlineData("formatToParts(0).map(p => p.type + ':' + p.value).join()")]
    [InlineData("formatRange(0, 3600000)")]
    [InlineData("formatRangeToParts(0, 3600000).map(p => p.type + ':' + p.value).join()")]
    [InlineData("format(Temporal.Instant.fromEpochMilliseconds(0))")]
    public void FormatsAsAFormatterGivenTheEnginesZoneDoes(string call)
    {
        var engine = TokyoEngine();

        var engineZone = engine.Evaluate($"new Intl.DateTimeFormat('en-US', {Options}).{call}").AsString();
        // '+09:00' rather than 'Asia/Tokyo': it is Tokyo's offset at every instant used here, and it needs no zone lookup,
        // which on .NET Framework does not know IANA names.
        var tokyo = engine.Evaluate($"new Intl.DateTimeFormat('en-US', {{ ...{Options}, timeZone: '+09:00' }}).{call}").AsString();

        engineZone.Should().Be(tokyo);
    }

    [Fact]
    public void FormatsAnInstantAtTheEnginesWallClock()
    {
        var engine = TokyoEngine();
        const string Formatter = "new Intl.DateTimeFormat('en-US', { hour: 'numeric', minute: 'numeric', hourCycle: 'h23' })";

        engine.Evaluate($"{Formatter}.format(0)").AsString().Should().Be("09:00");
        engine.Evaluate($"{Formatter}.format()").AsString().Should().Be("21:00");
        engine.Evaluate("new Date(0).toLocaleTimeString('en-US', { hourCycle: 'h23' })").AsString().Should().Be("09:00:00");
    }

    [Fact]
    public void ReportsTheEnginesZoneAsTemporalNamesIt()
    {
        var engine = TokyoEngine();

        engine.Evaluate("new Intl.DateTimeFormat('en-US').resolvedOptions().timeZone").AsString().Should().Be("Asia/Tokyo");
        engine.Evaluate("new Intl.DateTimeFormat().resolvedOptions().timeZone === Temporal.Now.timeZoneId()")
            .AsBoolean().Should().BeTrue();
    }

    [Fact]
    public void ReportsUtcForAnEngineOnUtc()
    {
        var engine = new Engine(options => options.TimeZone = TimeZoneInfo.Utc);

        engine.Evaluate("new Intl.DateTimeFormat().resolvedOptions().timeZone").AsString().Should().Be("UTC");
    }

    [Fact]
    public void ReportsTheMachinesZoneAsTemporalDoesForAnEngineGivenNone()
    {
        var engine = new Engine();

        engine.Evaluate("new Intl.DateTimeFormat().resolvedOptions().timeZone === Temporal.Now.timeZoneId()")
            .AsBoolean().Should().BeTrue();
    }

    [Fact]
    public void KeepsAnExplicitTimeZoneAsWritten()
    {
        var engine = TokyoEngine();

        engine.Evaluate("new Intl.DateTimeFormat('en-US', { timeZone: 'Asia/Calcutta' }).resolvedOptions().timeZone")
            .AsString().Should().Be("Asia/Calcutta");
    }

    private static Engine TokyoEngine() => new(options => options.TimeSystem = new FixedClock(Tokyo(), JulyNoonUtc));

    private static TimeZoneInfo Tokyo()
    {
        foreach (var id in new[] { "Asia/Tokyo", "Tokyo Standard Time" })
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (TimeZoneNotFoundException)
            {
            }
        }

        throw new TimeZoneNotFoundException("Neither Asia/Tokyo nor Tokyo Standard Time is known to this system.");
    }

    private sealed class FixedClock(TimeZoneInfo zone, DateTimeOffset now) : DefaultTimeSystem(zone, CultureInfo.InvariantCulture)
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
