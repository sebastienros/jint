#nullable enable

using System.Globalization;
using System.Numerics;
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

    public static MatrixTheoryData<string, string> ZonesAndInstants => new(
        ["America/New_York", "Australia/Sydney", "Europe/Helsinki", "Europe/London"],
        ["1968-11-26T00:00:00Z", "1969-12-31T00:00:00Z", "1972-01-01T00:00:00Z", "2024-07-01T00:00:00Z"]);

    // The offset changes at the transition and not before it, however close the instant is: .NET reads it in ticks of 100
    // nanoseconds, and before 1970, where an instant is negative, the last 99 of them took the tick of the transition. The
    // transitions are whichever the platform has, as Windows' data and the tz database differ.
    [Theory]
    [MemberData(nameof(ZonesAndInstants))]
    public void TheOffsetBeforeATransitionHoldsToTheLastNanosecond(string timeZone, string instant)
    {
        var transition = Transition(instant, timeZone, "previous");
        var offsetAfter = Offset($"Temporal.Instant.from('{transition}')", timeZone);
        var offsetBefore = Offset($"Temporal.Instant.from('{transition}').subtract({{ seconds: 1 }})", timeZone);
        offsetBefore.Should().NotBe(offsetAfter);

        foreach (var nanoseconds in new[] { 1, 99, 100, 101 })
        {
            Offset($"Temporal.Instant.from('{transition}').subtract({{ nanoseconds: {nanoseconds} }})", timeZone)
                .Should().Be(offsetBefore, "{0} ns before {1} is before it", nanoseconds, transition);
            Offset($"Temporal.Instant.from('{transition}').add({{ nanoseconds: {nanoseconds} }})", timeZone)
                .Should().Be(offsetAfter, "{0} ns after {1} is after it", nanoseconds, transition);
        }
    }

    // .NET has no dates before the year 1, and the provider gives an instant there the offset of the first ones. So the next
    // transition is the one found from inside the year 1 - whichever it is, as Windows' data and the tz database differ.
    // .NET itself has the offset of America/Cuiaba or America/Sao_Paulo change in the first hours of that year, as its version goes.
    [Theory]
    [InlineData("America/New_York")]
    [InlineData("America/Cuiaba")]
    [InlineData("America/Sao_Paulo")]
    [InlineData("Australia/Sydney")]
    [InlineData("Europe/Helsinki")]
    public void TheNextTransitionFromBeforeYearOneIsTheFirstOne(string timeZone)
    {
        SkipUnlessKnown(timeZone);

        var first = Transition("0001-01-03T00:00:00Z", timeZone, "next");
        first.Should().NotBe("null");
        var offsetBefore = Offset($"Temporal.Instant.from('{first}').subtract({{ microseconds: 1 }})", timeZone);

        foreach (var instant in new[] { "-271821-04-20T00:00:00Z", "-000001-01-01T00:00:00Z", "0000-12-31T23:59:59.999999999Z", "0001-01-01T00:00:00Z", "0001-01-01T12:00:00Z" })
        {
            Transition(instant, timeZone, "next").Should().Be(first, "{0} is before the first transition", instant);
            Transition(instant, timeZone, "previous").Should().Be("null", "nothing is known before {0}", instant);
            Offset($"Temporal.Instant.from('{instant}')", timeZone).Should().Be(offsetBefore, "nothing changes between {0} and the first transition", instant);
        }

        Transition(first, timeZone, "previous").Should().Be("null");
        Offset($"Temporal.Instant.from('{first}')", timeZone).Should().NotBe(offsetBefore);
    }

    // The other end: the provider gives every instant after 9999 the offset of the last ones .NET has, so the last transition
    // is the one that led to that offset, also in a zone whose rules would go on. .NET 11 has the offsets of Australia/Sydney
    // and Pacific/Chatham change in the last hours of 9999, where it is the year 10000 in them.
    [Theory]
    [InlineData("America/New_York")]
    [InlineData("Australia/Sydney")]
    [InlineData("Europe/Helsinki")]
    [InlineData("Pacific/Chatham")]
    public void ThePreviousTransitionFromAfterYear9999IsTheLastOne(string timeZone)
    {
        SkipUnlessKnown(timeZone);

        var last = Transition("9999-12-29T00:00:00Z", timeZone, "previous");
        last.Should().StartWith("9999-");
        var offsetAfter = Offset($"Temporal.Instant.from('{last}')", timeZone);

        foreach (var instant in new[] { "9999-12-31T14:00:00Z", "9999-12-31T23:59:59.999999999Z", "+010000-01-01T00:00:00Z", "+010000-06-01T00:00:00Z", "+275760-09-13T00:00:00Z" })
        {
            Transition(instant, timeZone, "previous").Should().Be(last, "{0} is after the last transition", instant);
            Transition(instant, timeZone, "next").Should().Be("null", "nothing is known after {0}", instant);
            Offset($"Temporal.Instant.from('{instant}')", timeZone).Should().Be(offsetAfter, "nothing changes between the last transition and {0}", instant);
        }

        Transition(last, timeZone, "next").Should().Be("null");
    }

    [Fact]
    public void NoZoneOfTheSystemChangesAtTheEndsOfTheRange()
    {
        var provider = DefaultTimeZoneProvider.Instance;
        var firstTick = EpochNanoseconds(DateTime.MinValue);
        var lastTick = EpochNanoseconds(DateTime.MaxValue);
        var twoDays = (BigInteger) TimeSpan.FromDays(2).Ticks * 100;

        // The list has Windows zones no IANA name leads to, which the provider does not take.
        foreach (var id in provider.GetAvailableTimeZones().Where(provider.IsValidTimeZone))
        {
            foreach (var instant in new[] { firstTick - twoDays, firstTick })
            {
                provider.GetNextTransition(id, instant).Should().Be(provider.GetNextTransition(id, firstTick + twoDays), "{0} has one first transition", id);
                provider.GetOffsetNanosecondsFor(id, instant).Should().Be(provider.GetOffsetNanosecondsFor(id, firstTick + twoDays), "{0} has one offset before it", id);
            }

            foreach (var instant in new[] { lastTick, lastTick + twoDays })
            {
                provider.GetPreviousTransition(id, instant).Should().Be(provider.GetPreviousTransition(id, lastTick - twoDays), "{0} has one last transition", id);
                provider.GetOffsetNanosecondsFor(id, instant).Should().Be(provider.GetOffsetNanosecondsFor(id, lastTick - twoDays), "{0} has one offset after it", id);
            }
        }
    }

    // Japan's last change was in 1951, which Windows' data does not have: from any later instant the answer is the same.
    [Theory]
    [InlineData("+010000-06-01T00:00:00Z")]
    [InlineData("+275760-09-13T00:00:00Z")]
    public void AZoneThatNoLongerChangesKeepsItsLastTransition(string instant)
    {
        Transition(instant, "Asia/Tokyo", "previous").Should().Be(Transition("2024-07-01T00:00:00Z", "Asia/Tokyo", "previous"));
        Transition(instant, "Asia/Tokyo", "next").Should().Be("null");
    }

    public static MatrixTheoryData<string, string> ZonesThatNeverChangeAtTheEnds => new(
        ["UTC", "Etc/UTC", "Etc/GMT+5", "+05:30", "-12:00"],
        ["-271821-04-20T12:00:00Z", "-000001-01-01T00:00:00Z", "0001-01-01T00:00:00Z", "9999-12-31T23:59:59.999999999Z", "+010000-06-01T00:00:00Z", "+275760-09-12T12:00:00Z"]);

    [Theory]
    [MemberData(nameof(ZonesThatNeverChangeAtTheEnds))]
    public void AZoneThatNeverChangesHasNoTransitionAtEitherEnd(string timeZone, string instant)
    {
        Transition(instant, timeZone, "next").Should().Be("null");
        Transition(instant, timeZone, "previous").Should().Be("null");
    }

    // The ends of .NET's range with dates every platform agrees on: a zone built here, an hour ahead of UTC and one more in
    // its summer, which in the south is on at both ends. The clocks change at 02:00 of the offset before the change.
    [Theory]
    [InlineData(4, 10, "0001-04-01T01:00:00", "0001-10-01T00:00:00", "9999-04-01T01:00:00", "9999-10-01T00:00:00")]
    [InlineData(10, 4, "0001-04-01T00:00:00", "0001-10-01T01:00:00", "9999-04-01T00:00:00", "9999-10-01T01:00:00")]
    public void TheEndsOfTheRangeAreNoTransitions(int startMonth, int endMonth, string first, string second, string lastButOne, string last)
    {
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            DateTime.MinValue.Date,
            DateTime.MaxValue.Date,
            TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 2, 0, 0), startMonth, 1),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 2, 0, 0), endMonth, 1));
        var zone = TimeZoneInfo.CreateCustomTimeZone("Test/Zone", TimeSpan.FromHours(1), "Test", "Test", "Test", [rule]);

        var firstTick = EpochNanoseconds(DateTime.MinValue);
        var lastTick = EpochNanoseconds(DateTime.MaxValue);
        var farAway = (BigInteger) TimeSpan.FromDays(200_000).Ticks * 100;

        foreach (var instant in new[] { firstTick - farAway, firstTick - 1, firstTick, firstTick + 1, EpochNanoseconds(first) - 1 })
        {
            DefaultTimeZoneProvider.FindTransition(zone, instant, next: true).Should().Be(EpochNanoseconds(first));
            DefaultTimeZoneProvider.FindTransition(zone, instant, next: false).Should().BeNull();
        }

        DefaultTimeZoneProvider.FindTransition(zone, EpochNanoseconds(first), next: true).Should().Be(EpochNanoseconds(second));
        DefaultTimeZoneProvider.FindTransition(zone, EpochNanoseconds(first), next: false).Should().BeNull();
        DefaultTimeZoneProvider.FindTransition(zone, EpochNanoseconds(first) + 1, next: false).Should().Be(EpochNanoseconds(first));

        // The last tick is 100 nanoseconds long.
        foreach (var instant in new[] { lastTick + farAway, lastTick + 100, lastTick + 99, lastTick, EpochNanoseconds(last) + 1 })
        {
            DefaultTimeZoneProvider.FindTransition(zone, instant, next: false).Should().Be(EpochNanoseconds(last));
            DefaultTimeZoneProvider.FindTransition(zone, instant, next: true).Should().BeNull();
        }

        DefaultTimeZoneProvider.FindTransition(zone, EpochNanoseconds(last), next: false).Should().Be(EpochNanoseconds(lastButOne));
        DefaultTimeZoneProvider.FindTransition(zone, EpochNanoseconds(last), next: true).Should().BeNull();
        DefaultTimeZoneProvider.FindTransition(zone, EpochNanoseconds(last) - 1, next: true).Should().Be(EpochNanoseconds(last));
    }

    // .NET has no offsets outside the years 1 to 9999. An instant out there has the offset of the nearest one inside, which in
    // Kolkata and Dublin was not the standard one in the year 1, nor is it in Sydney's summer of 9999. Reading a wall-clock time
    // has to take the same offset, or the ZonedDateTime made from it has another wall-clock time.
    [Theory]
    [InlineData("-000100-07-01T00:00:00", "Asia/Kolkata")]
    [InlineData("-000100-07-01T00:00:00", "Europe/Dublin")]
    [InlineData("0000-12-31T23:59:59", "Europe/Dublin")]
    [InlineData("0001-01-01T00:00:00", "Europe/Dublin")]
    [InlineData("9999-12-31T23:59:59", "Australia/Sydney")]
    [InlineData("+010000-01-01T00:00:00", "Australia/Sydney")]
    [InlineData("+020000-07-01T00:00:00", "Australia/Sydney")]
    [InlineData("+020000-07-01T00:00:00", "America/New_York")]
    public void AWallClockTimeOutsideTheYearsOfDotNetIsKept(string dateTime, string timeZone)
    {
        new Engine().Evaluate($"Temporal.PlainDateTime.from('{dateTime}').toZonedDateTime('{timeZone}').toPlainDateTime().toString()")
            .AsString().Should().Be(dateTime);
    }

    // .NET Framework's default provider knows neither America/Cuiaba nor Pacific/Chatham.
    private static void SkipUnlessKnown(string timeZone)
    {
        if (!DefaultTimeZoneProvider.Instance.IsValidTimeZone(timeZone))
        {
            Assert.Skip($"The default provider does not know {timeZone} on this runtime.");
        }
    }

    private static BigInteger EpochNanoseconds(string utc) => EpochNanoseconds(DateTime.ParseExact(utc, "s", CultureInfo.InvariantCulture));

    private static BigInteger EpochNanoseconds(DateTime utc) => ((BigInteger) utc.Ticks - new DateTime(1970, 1, 1).Ticks) * 100;

    /// <summary>The transition as an instant, or "null".</summary>
    private static string Transition(string instant, string timeZone, string direction)
        => new Engine().Evaluate($"String(Temporal.Instant.from('{instant}').toZonedDateTimeISO('{timeZone}').getTimeZoneTransition('{direction}')?.toInstant() ?? null)").AsString();

    private static string Offset(string instant, string timeZone)
        => new Engine().Evaluate($"{instant}.toZonedDateTimeISO('{timeZone}').offset").AsString();
}
