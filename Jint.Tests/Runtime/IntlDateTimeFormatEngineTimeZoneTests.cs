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
        var tokyo = engine.Evaluate($"new Intl.DateTimeFormat('en-US', {{ ...{Options}, timeZone: 'Asia/Tokyo' }}).{call}").AsString();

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

    // Clocks change in Helsinki at 01:00 UTC on 31 March and 27 October 2024, and go back in New York at 06:00 UTC on
    // 3 November, repeating an hour of wall clock.
    [Theory]
    [InlineData("Europe/Helsinki", "FLE Standard Time", "Date.UTC(2024, 2, 31, 0, 30)", "02:30 Eastern European Standard Time")]
    [InlineData("Europe/Helsinki", "FLE Standard Time", "Date.UTC(2024, 9, 27, 0, 30)", "03:30 Eastern European Summer Time")]
    [InlineData("Europe/Helsinki", "FLE Standard Time", "Date.UTC(2024, 9, 27, 1, 30)", "03:30 Eastern European Standard Time")]
    [InlineData("America/New_York", "Eastern Standard Time", "Date.UTC(2024, 10, 3, 5, 30)", "01:30 Eastern Daylight Time")]
    [InlineData("America/New_York", "Eastern Standard Time", "Date.UTC(2024, 10, 3, 6, 30)", "01:30 Eastern Standard Time")]
    public void NamesTheEnginesZoneAtTheInstantItFormats(string ianaId, string windowsId, string instant, string expected)
    {
        var engine = new Engine(options => options.TimeZone = Zone(ianaId, windowsId));

        engine.Evaluate($"new Intl.DateTimeFormat('en-US', {{ hour: 'numeric', minute: 'numeric', hourCycle: 'h23', timeZoneName: 'long' }}).format({instant})")
            .AsString().Should().Be(expected);
    }

#if !NETFRAMEWORK
    // Dublin as tzdata's own data has it: Irish Standard Time (UTC+1) its standard time, its winters' GMT a daylight saving
    // time of minus an hour. tzdata's rule says so for every year; .NET on Linux reads its compiled data as a rule per
    // winter and none for the summer between. CLDR names the summer the daylight time, Irish Standard Time, whichever way
    // the system's rules have it.
    [Theory]
    [InlineData(false, "Date.UTC(2024, 0, 15, 12)", "12:00 Greenwich Mean Time")]
    [InlineData(false, "Date.UTC(2024, 6, 15, 12)", "13:00 Irish Standard Time")]
    [InlineData(true, "Date.UTC(2024, 0, 15, 12)", "12:00 Greenwich Mean Time")]
    [InlineData(true, "Date.UTC(2024, 6, 15, 12)", "13:00 Irish Standard Time")]
    public void NamesANegativeDaylightSavingTimeAsCldrDoes(bool rulePerWinter, string instant, string expected)
    {
        TimeZoneInfo.AdjustmentRule[] rules = rulePerWinter
            ?
            [
                Winter(new DateTime(2023, 10, 29), new DateTime(2024, 3, 31), TransitionOn(10, 29, 2), TransitionOn(3, 31, 1)),
                Winter(new DateTime(2024, 10, 27), new DateTime(2025, 3, 30), TransitionOn(10, 27, 2), TransitionOn(3, 30, 1)),
            ]
            :
            [
                Winter(
                    new DateTime(2000, 1, 1),
                    DateTime.MaxValue.Date,
                    TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 10, 5, DayOfWeek.Sunday),
                    TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 1, 0, 0), 3, 5, DayOfWeek.Sunday)),
            ];
        var dublin = TimeZoneInfo.CreateCustomTimeZone("Europe/Dublin", TimeSpan.FromHours(1), "Dublin", "Irish Standard Time", "Greenwich Mean Time", rules);
        var engine = new Engine(options => options.TimeZone = dublin);

        engine.Evaluate($"new Intl.DateTimeFormat('en-US', {{ hour: 'numeric', minute: 'numeric', hourCycle: 'h23', timeZoneName: 'long' }}).format({instant})")
            .AsString().Should().Be(expected);

        static TimeZoneInfo.AdjustmentRule Winter(DateTime from, DateTime to, TimeZoneInfo.TransitionTime start, TimeZoneInfo.TransitionTime end)
            => TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(from, to, TimeSpan.FromHours(-1), start, end);

        static TimeZoneInfo.TransitionTime TransitionOn(int month, int day, int hour)
            => TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, hour, 0, 0), month, day);
    }
#endif

    [Theory]
    [InlineData("longOffset", "9 AM GMT+09:00")]
    [InlineData("shortOffset", "9 AM GMT+9")]
    public void WritesAnOffsetNameAsTheEnginesZonesOffset(string style, string expected)
    {
        TokyoEngine().Evaluate($"new Intl.DateTimeFormat('en-US', {{ hour: 'numeric', timeZoneName: '{style}' }}).format(0)")
            .AsString().Should().Be(expected);
    }

    // The engine's zone is CLDR's by its IANA identifier or its Windows one (.NET Framework knows only the latter), but a
    // Windows zone spans countries and names no location; a zone CLDR does not know keeps the system's names.
    [Theory]
    [InlineData("Asia/Tokyo", "long", "Japan Standard Time")]
    [InlineData("Asia/Tokyo", "longGeneric", "Japan Standard Time")]
    [InlineData("Asia/Tokyo", "shortGeneric", "Japan Time")]
    [InlineData("Tokyo Standard Time", "long", "Japan Standard Time")]
    [InlineData("Tokyo Standard Time", "shortGeneric", "GMT+9")]
    [InlineData("Mars/Olympus", "long", "Olympus Standard Time")]
    public void NamesTheEnginesZoneByCldrsNamesForIt(string id, string style, string expected)
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone(id, TimeSpan.FromHours(9), id, "Olympus Standard Time");
        new Engine(options => options.TimeZone = zone)
            .Evaluate($"new Intl.DateTimeFormat('en-US', {{ timeZoneName: '{style}' }}).formatToParts(0).find(p => p.type === 'timeZoneName').value")
            .AsString().Should().Be(expected);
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

    private static Engine TokyoEngine() => new(options => options.TimeSystem = new FixedClock(Zone("Asia/Tokyo", "Tokyo Standard Time"), JulyNoonUtc));

    private static TimeZoneInfo Zone(string ianaId, string windowsId)
    {
        foreach (var id in new[] { ianaId, windowsId })
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (TimeZoneNotFoundException)
            {
            }
        }

        throw new TimeZoneNotFoundException($"Neither {ianaId} nor {windowsId} is known to this system.");
    }

    private sealed class FixedClock(TimeZoneInfo zone, DateTimeOffset now) : DefaultTimeSystem(zone, CultureInfo.InvariantCulture)
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
