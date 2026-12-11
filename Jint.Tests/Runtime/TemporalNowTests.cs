using System.Globalization;
using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// The <c>Temporal.Now</c> namespace object — https://tc39.es/proposal-temporal/#sec-temporal-now-object.
/// The June 2024 removals took the calendar-taking <c>plainDate</c>, <c>plainDateTime</c> and
/// <c>zonedDateTime</c> out; only the <c>*ISO</c> forms plus <c>instant</c> and <c>timeZoneId</c> remain.
/// test262 asserts their absence in <c>staging/Temporal/removed-methods.js</c>, which Jint's harness does not
/// generate, so the property list is pinned here instead.
/// </summary>
public class TemporalNowTests
{
    [Fact]
    public void ExposesExactlyTheMembersTheProposalDefines()
    {
        new Engine().Evaluate("Object.getOwnPropertyNames(Temporal.Now).sort().join()")
            .AsString().Should().Be("instant,plainDateISO,plainDateTimeISO,plainTimeISO,timeZoneId,zonedDateTimeISO");
    }

    [Theory]
    [InlineData("plainDate")]
    [InlineData("plainDateTime")]
    [InlineData("zonedDateTime")]
    public void DoesNotExposeTheRemovedCalendarTakingForms(string removed)
    {
        var engine = new Engine();

        engine.Evaluate($"'{removed}' in Temporal.Now").AsBoolean().Should().BeFalse();
        engine.Evaluate($"Temporal.Now.{removed} === undefined").AsBoolean().Should().BeTrue();
    }

    [Fact]
    public void StillAnswersThroughTheIsoForms()
    {
        new Engine().Evaluate("""
            [
                Temporal.Now.instant() instanceof Temporal.Instant,
                Temporal.Now.plainDateISO() instanceof Temporal.PlainDate,
                Temporal.Now.plainDateTimeISO() instanceof Temporal.PlainDateTime,
                Temporal.Now.plainTimeISO() instanceof Temporal.PlainTime,
                Temporal.Now.zonedDateTimeISO() instanceof Temporal.ZonedDateTime,
                typeof Temporal.Now.timeZoneId() === 'string',
                Temporal.Now.plainDateISO().calendarId === 'iso8601',
            ].join();
            """).AsString().Should().Be("true,true,true,true,true,true,true");
    }

    [Fact]
    public void CarriesTheNamespaceToStringTag()
    {
        new Engine().Evaluate("Temporal.Now[Symbol.toStringTag] + '/' + Object.prototype.toString.call(Temporal.Now)")
            .AsString().Should().Be("Temporal.Now/[object Temporal.Now]");
    }

    // https://github.com/sebastienros/jint/issues/4857: Temporal.Now answered in the machine's zone while Date
    // answered in the one the host gave the engine. Tokyo is nine hours from UTC with no daylight saving, so
    // the clock below reads 21:00 there and no machine zone can pass for it.
    [Theory]
    [InlineData("Asia/Tokyo")]
    [InlineData("Tokyo Standard Time")]
    public void AnswersInTheZoneTheHostGaveTheEngine(string zoneId)
    {
        var engine = new Engine(options => options.TimeSystem = new FixedClock(FindZone(zoneId), JulyNoonUtc));

        engine.Evaluate("Temporal.Now.timeZoneId()").AsString().Should().Be("Asia/Tokyo");
        engine.Evaluate("Temporal.Now.zonedDateTimeISO().toString()").AsString()
            .Should().Be("2024-07-15T21:00:00+09:00[Asia/Tokyo]");
        engine.Evaluate("Temporal.Now.plainDateTimeISO().toString()").AsString().Should().Be("2024-07-15T21:00:00");
        engine.Evaluate("Temporal.Now.plainDateISO().toString()").AsString().Should().Be("2024-07-15");
        engine.Evaluate("Temporal.Now.plainTimeISO().toString()").AsString().Should().Be("21:00:00");

        // the same wall clock Date reads
        engine.Evaluate("new Date().getHours() === Temporal.Now.plainTimeISO().hour").AsBoolean().Should().BeTrue();
    }

    [Fact]
    public void AnswersInUtcWhenTheHostGaveTheEngineUtc()
    {
        var engine = new Engine(options => options.TimeZone = TimeZoneInfo.Utc);

        engine.Evaluate("Temporal.Now.timeZoneId()").AsString().Should().Be("UTC");
        engine.Evaluate("Temporal.Now.zonedDateTimeISO().timeZoneId").AsString().Should().Be("UTC");
        engine.Evaluate("Temporal.Now.zonedDateTimeISO().offset").AsString().Should().Be("+00:00");
    }

    // Every alias of UTC has "UTC" as its primary identifier, and any other Link a zone of its own country.
    // Europe/Amsterdam is a tz database Link to Europe/Brussels, across a border no primary identifier crosses,
    // so it keeps its own name.
    [Theory]
    [InlineData("Etc/UTC", "UTC")]
    [InlineData("Etc/GMT", "UTC")]
    [InlineData("GMT", "UTC")]
    [InlineData("Asia/Calcutta", "Asia/Kolkata")]
    [InlineData("Atlantic/Jan_Mayen", "Arctic/Longyearbyen")]
    [InlineData("Europe/Amsterdam", "Europe/Amsterdam")]
    public void NamesTheZoneByItsPrimaryIdentifier(string zoneId, string expected)
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone(zoneId, TimeSpan.Zero, zoneId, zoneId);
        var engine = new Engine(options => options.TimeZone = zone);

        engine.Evaluate("Temporal.Now.timeZoneId()").AsString().Should().Be(expected);
    }

    [Fact]
    public void NamesAZoneWithNoIanaNameByItsOffset()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("Host Zone", TimeSpan.FromMinutes(5 * 60 + 30), "Host Zone", "Host Zone");
        var engine = new Engine(options => options.TimeSystem = new FixedClock(zone, JulyNoonUtc));

        engine.Evaluate("Temporal.Now.timeZoneId()").AsString().Should().Be("+05:30");
        engine.Evaluate("Temporal.Now.zonedDateTimeISO().toString()").AsString()
            .Should().Be("2024-07-15T17:30:00+05:30[+05:30]");
        engine.Evaluate("new Date().getHours() === Temporal.Now.plainTimeISO().hour").AsBoolean().Should().BeTrue();
    }

    private static readonly DateTimeOffset JulyNoonUtc = new(2024, 7, 15, 12, 0, 0, TimeSpan.Zero);

    private static TimeZoneInfo FindZone(string id)
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(id);
        }
        catch (TimeZoneNotFoundException)
        {
            Assert.Skip($"{id} is not a time zone this system knows.");
            return null;
        }
    }

    private sealed class FixedClock(TimeZoneInfo zone, DateTimeOffset now) : DefaultTimeSystem(zone, CultureInfo.InvariantCulture)
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
