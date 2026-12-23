#nullable enable

using Jint.Native.Temporal;

namespace Jint.Tests.Runtime;

/// <summary>
/// A zone's transitions under the default time zone provider, which finds them from .NET's offsets:
/// https://tc39.es/proposal-temporal/#sec-temporal-getnamedtimezonenexttransition and its previous-transition sibling,
/// read by <c>ZonedDateTime.prototype.getTimeZoneTransition</c> and by the start of a day whose midnight a change skips.
/// </summary>
public class TemporalTimeZoneTransitionTests
{
    // A change of clocks is at a wall-clock time in the offset before it: New York's at 02:00 local (07:00Z in March,
    // 06:00Z in November), Helsinki's at 01:00Z, Sydney's at 02:00 or 03:00 local the previous day in UTC.
    [Theory]
    [InlineData("America/New_York", "next", "2024-11-03T06:00:00Z")]
    [InlineData("America/New_York", "previous", "2024-03-10T07:00:00Z")]
    [InlineData("Europe/Helsinki", "next", "2024-10-27T01:00:00Z")]
    [InlineData("Europe/Helsinki", "previous", "2024-03-31T01:00:00Z")]
    [InlineData("Australia/Sydney", "next", "2024-10-05T16:00:00Z")]
    [InlineData("Australia/Sydney", "previous", "2024-04-06T16:00:00Z")]
    public void FindsTheTransitionsAroundJuly2024(string timeZone, string direction, string expected)
    {
        new Engine().Evaluate($"Temporal.ZonedDateTime.from('2024-07-01T00:00[{timeZone}]').getTimeZoneTransition('{direction}').toInstant().toString()")
            .AsString().Should().Be(expected);
    }

    [Fact]
    public void ATransitionIsStrictlyAfterOrStrictlyBeforeTheInstant()
    {
        var engine = new Engine();

        engine.Evaluate(Transition("2024-03-10T07:00:00Z", "next")).AsString().Should().Be("2024-11-03T06:00:00Z");
        engine.Evaluate(Transition("2024-11-03T06:00:00Z", "previous")).AsString().Should().Be("2024-03-10T07:00:00Z");
        engine.Evaluate(Transition("2024-11-03T05:59:59.999999999Z", "next")).AsString().Should().Be("2024-11-03T06:00:00Z");
        engine.Evaluate(Transition("2024-11-03T06:00:00.000000001Z", "previous")).AsString().Should().Be("2024-11-03T06:00:00Z");

        static string Transition(string instant, string direction)
            => $"Temporal.Instant.from('{instant}').toZonedDateTimeISO('America/New_York').getTimeZoneTransition('{direction}').toInstant().toString()";
    }

    [Fact]
    public void AZoneWithNoChangeAheadHasNoNextTransition()
    {
        new Engine().Evaluate("Temporal.ZonedDateTime.from('2024-07-01T00:00[Asia/Tokyo]').getTimeZoneTransition('next')")
            .IsNull().Should().BeTrue();
    }

    // Chile's clocks go forward at 24:00 on 7 September 2024, so 8 September has no midnight and starts at the change
    // (GetStartOfDay step 6). Windows' data puts that change a millisecond before the hour, so only the day and its
    // offset are pinned: before the transitions were found from the offsets, the start fell on 7 September.
    [Fact]
    public void ADayWhoseMidnightIsSkippedStartsAtTheChange()
    {
        if (!DefaultTimeZoneProvider.Instance.IsValidTimeZone("America/Santiago"))
        {
            Assert.Skip("The default provider does not know America/Santiago on this runtime.");
        }

        var engine = new Engine();
        engine.Execute("var start = Temporal.ZonedDateTime.from('2024-09-08T12:00[America/Santiago]').startOfDay();");

        engine.Evaluate("start.toPlainDate().toString()").AsString().Should().Be("2024-09-08");
        engine.Evaluate("start.offset").AsString().Should().Be("-03:00");
    }

#if !NETFRAMEWORK
    // Volgograd moved from UTC+3 to UTC+4 on 28 October 2018 and back on 27 December 2020: a change of base offset with no
    // daylight saving time is a transition too. Pinned by its days and the offsets either side, from outside 2020, which
    // .NET reads from Windows' data as UTC+5 until late December. (.NET Framework's default provider does not know the zone.)
    [Theory]
    [InlineData("2018-06-01", "next", "2018-10-2", "+03:00", "+04:00")]
    [InlineData("2021-06-01", "previous", "2020-12-", "+04:00", "+03:00")]
    public void AChangeOfBaseOffsetIsATransition(string from, string direction, string datePrefix, string offsetBefore, string offsetAfter)
    {
        var engine = new Engine();
        engine.Execute($"var t = Temporal.ZonedDateTime.from('{from}T00:00[Europe/Volgograd]').getTimeZoneTransition('{direction}');");

        engine.Evaluate("t.toInstant().toString()").AsString().Should().StartWith(datePrefix);
        engine.Evaluate("t.offset").AsString().Should().Be(offsetAfter);
        engine.Evaluate("t.subtract({ nanoseconds: 1 }).offset").AsString().Should().Be(offsetBefore);
    }
#endif

    // Ciudad Juárez has kept the clocks of El Paso, across the border, since the tz database made it a zone of its own (2022).
    // Windows' data can be older than that, and the default provider then maps the name to a Windows zone itself.
    [Fact]
    public void CiudadJuarezHasASummerTime()
    {
        var engine = new Engine();
        engine.Execute("const offsetOn = date => Temporal.ZonedDateTime.from(`${date}T12:00[America/Ciudad_Juarez]`).offset;");

        engine.Evaluate("offsetOn('2026-01-15')").AsString().Should().Be("-07:00");
        engine.Evaluate("offsetOn('2026-07-15')").AsString().Should().Be("-06:00");

        engine.Evaluate("new Intl.DateTimeFormat('en-US', { timeZone: 'America/Ciudad_Juarez', hour: 'numeric', hourCycle: 'h23' }).format(Date.UTC(2026, 6, 15, 12))")
            .AsString().Should().Be("06");
    }
}
