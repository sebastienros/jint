#nullable enable

using System.Numerics;
using Jint.Native.Temporal;

namespace Jint.Tests.Runtime;

/// <summary>
/// An <c>Intl.DateTimeFormat</c> given a named <c>timeZone</c> shows the wall clock of that zone on every target, because it
/// takes the zone's offset from the engine's time zone provider, which resolves IANA names on .NET Framework too, and it
/// refuses at construction a zone the provider cannot resolve rather than formatting the UTC wall clock under its name.
/// </summary>
public class IntlDateTimeFormatNamedTimeZoneTests
{
    private const string Clock = "hour: 'numeric', minute: 'numeric', hourCycle: 'h23'";

    [Theory]
    [InlineData("Asia/Tokyo", "0", "09:00")]
    [InlineData("Europe/Helsinki", "0", "02:00")]
    [InlineData("Europe/Helsinki", "Date.UTC(2024, 6, 15, 12)", "15:00")]   // daylight saving time
    [InlineData("America/New_York", "Date.UTC(2024, 0, 15, 12)", "07:00")]
    [InlineData("UTC", "0", "00:00")]
    [InlineData("+05:30", "0", "05:30")]
    public void FormatsTheZonesWallClock(string timeZone, string instant, string expected)
    {
        new Engine().Evaluate($"new Intl.DateTimeFormat('en-US', {{ timeZone: '{timeZone}', {Clock} }}).format({instant})")
            .AsString().Should().Be(expected);
    }

    // Clocks change in Helsinki at 01:00 UTC on 31 March and 27 October 2024, and go back in New York at 06:00 UTC on
    // 3 November. The name is the zone's at the instant: the wall clock read as a UTC time is hours past the change, and
    // in the hour going back repeats the wall clock alone cannot tell the two times apart.
    [Theory]
    [InlineData("Europe/Helsinki", "Date.UTC(2024, 2, 31, 0, 30)", "02:30 Eastern European Standard Time")]
    [InlineData("Europe/Helsinki", "Date.UTC(2024, 2, 31, 1, 30)", "04:30 Eastern European Summer Time")]
    [InlineData("Europe/Helsinki", "Date.UTC(2024, 9, 27, 0, 30)", "03:30 Eastern European Summer Time")]
    [InlineData("Europe/Helsinki", "Date.UTC(2024, 9, 27, 1, 30)", "03:30 Eastern European Standard Time")]
    [InlineData("America/New_York", "Date.UTC(2024, 10, 3, 5, 30)", "01:30 Eastern Daylight Time")]
    [InlineData("America/New_York", "Date.UTC(2024, 10, 3, 6, 30)", "01:30 Eastern Standard Time")]
    public void NamesTheZoneAtTheInstantItFormats(string timeZone, string instant, string expected)
    {
        new Engine().Evaluate($"new Intl.DateTimeFormat('en-US', {{ timeZone: '{timeZone}', {Clock}, timeZoneName: 'long' }}).format({instant})")
            .AsString().Should().Be(expected);
    }

    // A host's provider that writes other offsets than the zone's .NET rules names it by its own offsets and transitions:
    // an instant is summer time when its offset exceeds the offsets on both sides of the transitions around it and those
    // are under a year apart. This one keeps every zone an hour ahead of its rules, with the rules' transitions.
    [Theory]
    [InlineData("Europe/Helsinki", "Date.UTC(2024, 0, 15, 12)", "15:00 Eastern European Standard Time")]
    [InlineData("Europe/Helsinki", "Date.UTC(2024, 6, 15, 12)", "16:00 Eastern European Summer Time")]
    [InlineData("Europe/Helsinki", "Date.UTC(2024, 2, 31, 0, 30)", "03:30 Eastern European Standard Time")]
    [InlineData("Europe/Helsinki", "Date.UTC(2024, 9, 27, 0, 30)", "04:30 Eastern European Summer Time")]
    [InlineData("Europe/Helsinki", "Date.UTC(2024, 9, 27, 1, 30)", "04:30 Eastern European Standard Time")]
    [InlineData("America/New_York", "Date.UTC(2024, 10, 3, 5, 30)", "02:30 Eastern Daylight Time")]
    [InlineData("America/New_York", "Date.UTC(2024, 10, 3, 6, 30)", "02:30 Eastern Standard Time")]
    public void NamesTheZoneFromAHostProvidersOffsetsAndTransitions(string timeZone, string instant, string expected)
    {
        new Engine(options => options.Temporal.TimeZoneProvider = new AnHourAheadWithExactTransitions())
            .Evaluate($"new Intl.DateTimeFormat('en-US', {{ timeZone: '{timeZone}', {Clock}, timeZoneName: 'long' }}).format({instant})")
            .AsString().Should().Be(expected);
    }

#if !NETFRAMEWORK
    // Volgograd moved from UTC+3 to UTC+4 on 28 October 2018 and back on 27 December 2020: a new standard offset for two
    // years, not a summer. Which metazone names it then is CLDR's history, not what this pins. (.NET Framework's default
    // provider does not know the zone.)
    [Fact]
    public void DoesNotNameAStandardOffsetAZoneMovedToSummerTime()
    {
        new Engine(options => options.Temporal.TimeZoneProvider = new AnHourAheadWithExactTransitions())
            .Evaluate($"new Intl.DateTimeFormat('en-US', {{ timeZone: 'Europe/Volgograd', {Clock}, timeZoneName: 'long' }}).format(Date.UTC(2018, 10, 15, 12))")
            .AsString().Should().StartWith("17:00 ").And.EndWith(" Standard Time");
    }
#endif

    // CLDR names Europe/London's and Europe/Dublin's summers themselves; their metazone, GMT, has no daylight names, so a
    // short summer name is CLDR's GMT format - as Node writes them all.
    [Theory]
    [InlineData("Europe/London", "Date.UTC(2024, 0, 15, 12)", "long", "12:00 Greenwich Mean Time")]
    [InlineData("Europe/London", "Date.UTC(2024, 6, 15, 12)", "long", "13:00 British Summer Time")]
    [InlineData("Europe/London", "Date.UTC(2024, 0, 15, 12)", "short", "12:00 GMT")]
    [InlineData("Europe/London", "Date.UTC(2024, 6, 15, 12)", "short", "13:00 GMT+1")]
    [InlineData("Europe/Dublin", "Date.UTC(2024, 0, 15, 12)", "long", "12:00 Greenwich Mean Time")]
    [InlineData("Europe/Dublin", "Date.UTC(2024, 6, 15, 12)", "long", "13:00 Irish Standard Time")]
    [InlineData("Europe/Dublin", "Date.UTC(2024, 0, 15, 12)", "short", "12:00 GMT")]
    [InlineData("Europe/Dublin", "Date.UTC(2024, 6, 15, 12)", "short", "13:00 GMT+1")]
    public void NamesAZoneByItsOwnNameBeforeItsMetazones(string timeZone, string instant, string style, string expected)
    {
        new Engine().Evaluate($"new Intl.DateTimeFormat('en-US', {{ timeZone: '{timeZone}', {Clock}, timeZoneName: '{style}' }}).format({instant})")
            .AsString().Should().Be(expected);
    }

    // longOffset and shortOffset are the zone's offset at the instant in CLDR's GMT format, not the machine's: short drops
    // a leading zero and zero minutes, and a zero offset is GMT+00:00 and GMT+0 - as Node (ICU 78) writes them.
    [Theory]
    [InlineData("America/New_York", "longOffset", "8 AM GMT-04:00")]
    [InlineData("America/New_York", "shortOffset", "8 AM GMT-4")]
    [InlineData("Asia/Kolkata", "longOffset", "5 PM GMT+05:30")]
    [InlineData("Asia/Kolkata", "shortOffset", "5 PM GMT+5:30")]
#if !NETFRAMEWORK
    // (.NET Framework's default provider knows neither Newfoundland's zone nor Abidjan's.)
    [InlineData("America/St_Johns", "longOffset", "9 AM GMT-02:30")]
    [InlineData("America/St_Johns", "shortOffset", "9 AM GMT-2:30")]
    [InlineData("Africa/Abidjan", "longOffset", "12 PM GMT+00:00")]
    [InlineData("Africa/Abidjan", "shortOffset", "12 PM GMT+0")]
#endif
    [InlineData("UTC", "longOffset", "12 PM GMT+00:00")]
    [InlineData("UTC", "shortOffset", "12 PM GMT+0")]
    [InlineData("Europe/London", "longOffset", "1 PM GMT+01:00")]
    public void WritesAnOffsetNameAsTheZonesOffset(string timeZone, string style, string expected)
    {
        new Engine().Evaluate($"new Intl.DateTimeFormat('en-US', {{ timeZone: '{timeZone}', hour: 'numeric', timeZoneName: '{style}' }}).format(Date.UTC(2024, 6, 15, 12))")
            .AsString().Should().Be(expected);
    }

    [Fact]
    public void EveryFormattingEntryShowsTheZonesWallClock()
    {
        var engine = new Engine();
        engine.Execute($"var tokyo = new Intl.DateTimeFormat('en-US', {{ timeZone: 'Asia/Tokyo', {Clock} }});");

        engine.Evaluate("tokyo.format(new Date(0))").AsString().Should().Be("09:00");
        engine.Evaluate("tokyo.formatToParts(0).filter(p => p.type === 'hour')[0].value").AsString().Should().Be("09");
        // 4.x writes a range's dash between plain spaces; main's thin spaces came with its CLDR interval patterns (#4261).
        engine.Evaluate("tokyo.formatRange(0, 3600000)").AsString().Should().Be("09:00 – 10:00");
        engine.Evaluate("tokyo.format(Temporal.Instant.fromEpochMilliseconds(0))").AsString().Should().Be("09:00");
        engine.Evaluate("new Date(0).toLocaleTimeString('en-US', { timeZone: 'Asia/Tokyo', hourCycle: 'h23' })")
            .AsString().Should().Be("09:00:00");
    }

    // Europe/Riga is outside DefaultTimeZoneProvider's IANA-to-Windows table, so only a runtime with IANA data knows it.
    [Fact]
    public void AZoneTheProviderCannotResolveIsRefusedAtConstruction()
    {
        var engine = new Engine();
        const string Riga = "new Intl.DateTimeFormat('en-US', { timeZone: 'Europe/Riga', hour: 'numeric', minute: 'numeric', hourCycle: 'h23' })";

#if NETFRAMEWORK
        engine.Evaluate($"try {{ {Riga}; 'accepted' }} catch (e) {{ e.constructor.name }}").AsString().Should().Be("RangeError");
        engine.Evaluate("try { new Temporal.ZonedDateTime(0n, 'Europe/Riga'); 'accepted' } catch (e) { e.constructor.name }")
            .AsString().Should().Be("RangeError");
#else
        engine.Evaluate($"{Riga}.format(Date.UTC(2024, 0, 15, 12))").AsString().Should().Be("14:00");
#endif
    }
}

/// <summary>
/// A host provider whose offsets are an hour ahead of each zone's .NET rules - so a formatter cannot take those rules' word
/// for summer time - and whose transitions are exact, found from its offsets as a provider over a time zone database
/// answers them (<see cref="DefaultTimeZoneProvider"/>'s own read a rule's local time as UTC). Every other member is the
/// shipped provider's; <see cref="DefaultTimeZoneProvider"/> is sealed on 4.x.
/// </summary>
file sealed class AnHourAheadWithExactTransitions : ITimeZoneProvider
{
    private static readonly DefaultTimeZoneProvider Inner = DefaultTimeZoneProvider.Instance;
    private static readonly BigInteger Day = 86_400L * 1_000_000_000L;
    private const long Hour = 3_600L * 1_000_000_000L;
    private const int MaxDays = 800;

    public long GetOffsetNanosecondsFor(string timeZoneId, BigInteger epochNanoseconds)
        => Inner.GetOffsetNanosecondsFor(timeZoneId, epochNanoseconds) + Hour;

    public BigInteger? GetNextTransition(string timeZoneId, BigInteger epochNanoseconds)
    {
        var offset = GetOffsetNanosecondsFor(timeZoneId, epochNanoseconds);
        var before = epochNanoseconds;
        for (var day = 1; day <= MaxDays; day++)
        {
            var after = epochNanoseconds + day * Day;
            if (GetOffsetNanosecondsFor(timeZoneId, after) != offset)
            {
                return FirstWithNewOffset(timeZoneId, offset, before, after);
            }

            before = after;
        }

        return null;
    }

    public BigInteger? GetPreviousTransition(string timeZoneId, BigInteger epochNanoseconds)
    {
        var after = epochNanoseconds - 1;
        var offset = GetOffsetNanosecondsFor(timeZoneId, after);
        for (var day = 1; day <= MaxDays; day++)
        {
            var before = epochNanoseconds - 1 - day * Day;
            var earlier = GetOffsetNanosecondsFor(timeZoneId, before);
            if (earlier != offset)
            {
                return FirstWithNewOffset(timeZoneId, earlier, before, after);
            }

            after = before;
        }

        return null;
    }

    // The first instant in (before, after] whose offset is no longer the one at before.
    private BigInteger FirstWithNewOffset(string timeZoneId, long offsetAtBefore, BigInteger before, BigInteger after)
    {
        while (after - before > 1)
        {
            var middle = (before + after) / 2;
            if (GetOffsetNanosecondsFor(timeZoneId, middle) == offsetAtBefore)
            {
                before = middle;
            }
            else
            {
                after = middle;
            }
        }

        return after;
    }

    public string GetDefaultTimeZone() => Inner.GetDefaultTimeZone();

    public BigInteger[] GetPossibleInstantsFor(
        string timeZoneId,
        int year, int month, int day,
        int hour, int minute, int second,
        int millisecond, int microsecond, int nanosecond)
        => Inner.GetPossibleInstantsFor(timeZoneId, year, month, day, hour, minute, second, millisecond, microsecond, nanosecond);

    public bool IsValidTimeZone(string timeZoneId) => Inner.IsValidTimeZone(timeZoneId);

    public string? CanonicalizeTimeZone(string timeZoneId) => Inner.CanonicalizeTimeZone(timeZoneId);

    public IReadOnlyCollection<string> GetAvailableTimeZones() => Inner.GetAvailableTimeZones();

    public string? GetPrimaryTimeZoneIdentifier(string timeZoneId) => Inner.GetPrimaryTimeZoneIdentifier(timeZoneId);
}
