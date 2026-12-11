#nullable enable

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
