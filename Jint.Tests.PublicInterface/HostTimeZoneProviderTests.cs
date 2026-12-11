#nullable enable

using System.Numerics;
using Jint.Native.Temporal;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// What a host's <see cref="ITimeZoneProvider"/> answers for, against the zone the engine was given.
/// </summary>
public class HostTimeZoneProviderTests
{
    [Fact]
    public void TheProvidersDefaultAnswersForAnEngineOnTheMachinesZone()
    {
        var engine = new Engine(options => options.Temporal.TimeZoneProvider = new FixedDefaultZone());

        engine.Evaluate("Temporal.Now.timeZoneId()").AsString().Should().Be("Pacific/Auckland");
    }

    // https://github.com/sebastienros/jint/issues/4857: Date runs on Options.TimeZone, and Temporal.Now has to
    // agree with it; the provider's default names the machine's zone, so it answers only for an engine left there.
    [Fact]
    public void TheZoneTheHostGivesTheEngineWinsOverTheProvidersDefault()
    {
        var engine = new Engine(options =>
        {
            options.Temporal.TimeZoneProvider = new FixedDefaultZone();
            options.TimeZone = TimeZoneInfo.Utc;
        });

        engine.Evaluate("Temporal.Now.timeZoneId()").AsString().Should().Be("UTC");
        engine.Evaluate("Temporal.Now.zonedDateTimeISO().timeZoneId").AsString().Should().Be("UTC");
    }

    [Fact]
    public void IntlDateTimeFormatTakesAZonesOffsetFromTheTimeZoneProvider()
    {
        var engine = new Engine(options => options.Temporal.TimeZoneProvider = new TokyoAnHourAhead());

        engine.Evaluate("new Intl.DateTimeFormat('en-US', { timeZone: 'Asia/Tokyo', hour: 'numeric', minute: 'numeric', hourCycle: 'h23' }).format(0)")
            .AsString().Should().Be("10:00");
        engine.Evaluate("Temporal.Instant.fromEpochMilliseconds(0).toZonedDateTimeISO('Asia/Tokyo').hour").AsNumber().Should().Be(10);
    }

    [Fact]
    public void IntlDateTimeFormatRefusesAZoneTheTimeZoneProviderRefuses()
    {
        var engine = new Engine(options => options.Temporal.TimeZoneProvider = new NoRiga());

        engine.Evaluate("try { new Intl.DateTimeFormat('en-US', { timeZone: 'Europe/Riga' }); 'accepted' } catch (e) { e.constructor.name }")
            .AsString().Should().Be("RangeError");
        engine.Evaluate("new Intl.DateTimeFormat('en-US', { timeZone: 'Europe/Helsinki' }).resolvedOptions().timeZone")
            .AsString().Should().Be("Europe/Helsinki");
    }

    [Fact]
    public void IntlDateTimeFormatNamesAZoneByTheTimeZoneProvidersRules()
    {
        var engine = new Engine(options => options.Temporal.TimeZoneProvider = new HelsinkiWithoutSummerTime());

        // The machine's rules put Helsinki on summer time in July; the provider's, whose offset the time is written in, do not.
        engine.Evaluate("new Intl.DateTimeFormat('en-US', { timeZone: 'Europe/Helsinki', hour: 'numeric', minute: 'numeric', hourCycle: 'h23', timeZoneName: 'long' }).format(Date.UTC(2024, 6, 15, 12))")
            .AsString().Should().Be("14:00 Eastern European Standard Time");
    }

    // A provider that overrides something else writes the zone's .NET offsets, so .NET's rules name them - summer time
    // and the hour New York's clocks repeat on 3 November 2024 included.
    [Theory]
    [InlineData("Europe/Helsinki", "Date.UTC(2024, 6, 15, 12)", "15:00 Eastern European Summer Time")]
    [InlineData("America/New_York", "Date.UTC(2024, 10, 3, 5, 30)", "01:30 Eastern Daylight Time")]
    [InlineData("America/New_York", "Date.UTC(2024, 10, 3, 6, 30)", "01:30 Eastern Standard Time")]
    public void IntlDateTimeFormatNamesAZoneByItsRulesUnderAProviderThatOverridesSomethingElse(string timeZone, string instant, string expected)
    {
        var engine = new Engine(options => options.Temporal.TimeZoneProvider = new FixedDefaultZone());

        engine.Evaluate($"new Intl.DateTimeFormat('en-US', {{ timeZone: '{timeZone}', hour: 'numeric', minute: 'numeric', hourCycle: 'h23', timeZoneName: 'long' }}).format({instant})")
            .AsString().Should().Be(expected);
    }
}

/// <summary>One time zone datum, the default zone; every other member is the shipped provider's.</summary>
file sealed class FixedDefaultZone : ITimeZoneProvider
{
    private static readonly DefaultTimeZoneProvider Inner = DefaultTimeZoneProvider.Instance;

    public string GetDefaultTimeZone() => "Pacific/Auckland";

    public long GetOffsetNanosecondsFor(string timeZoneId, BigInteger epochNanoseconds)
        => Inner.GetOffsetNanosecondsFor(timeZoneId, epochNanoseconds);

    public BigInteger[] GetPossibleInstantsFor(
        string timeZoneId,
        int year, int month, int day,
        int hour, int minute, int second,
        int millisecond, int microsecond, int nanosecond)
        => Inner.GetPossibleInstantsFor(timeZoneId, year, month, day, hour, minute, second, millisecond, microsecond, nanosecond);

    public BigInteger? GetNextTransition(string timeZoneId, BigInteger epochNanoseconds)
        => Inner.GetNextTransition(timeZoneId, epochNanoseconds);

    public BigInteger? GetPreviousTransition(string timeZoneId, BigInteger epochNanoseconds)
        => Inner.GetPreviousTransition(timeZoneId, epochNanoseconds);

    public bool IsValidTimeZone(string timeZoneId) => Inner.IsValidTimeZone(timeZoneId);

    public string? CanonicalizeTimeZone(string timeZoneId) => Inner.CanonicalizeTimeZone(timeZoneId);

    public IReadOnlyCollection<string> GetAvailableTimeZones() => Inner.GetAvailableTimeZones();

    public string? GetPrimaryTimeZoneIdentifier(string timeZoneId) => Inner.GetPrimaryTimeZoneIdentifier(timeZoneId);
}

/// <summary>
/// The shipped provider's answers, each one a host can replace; <see cref="DefaultTimeZoneProvider"/> is sealed on 4.x.
/// </summary>
file abstract class InheritedTimeZoneProvider : ITimeZoneProvider
{
    private static readonly DefaultTimeZoneProvider Inner = DefaultTimeZoneProvider.Instance;

    public virtual string GetDefaultTimeZone() => Inner.GetDefaultTimeZone();

    public virtual long GetOffsetNanosecondsFor(string timeZoneId, BigInteger epochNanoseconds)
        => Inner.GetOffsetNanosecondsFor(timeZoneId, epochNanoseconds);

    public virtual BigInteger[] GetPossibleInstantsFor(
        string timeZoneId,
        int year, int month, int day,
        int hour, int minute, int second,
        int millisecond, int microsecond, int nanosecond)
        => Inner.GetPossibleInstantsFor(timeZoneId, year, month, day, hour, minute, second, millisecond, microsecond, nanosecond);

    public virtual BigInteger? GetNextTransition(string timeZoneId, BigInteger epochNanoseconds)
        => Inner.GetNextTransition(timeZoneId, epochNanoseconds);

    public virtual BigInteger? GetPreviousTransition(string timeZoneId, BigInteger epochNanoseconds)
        => Inner.GetPreviousTransition(timeZoneId, epochNanoseconds);

    public virtual bool IsValidTimeZone(string timeZoneId) => Inner.IsValidTimeZone(timeZoneId);

    public virtual string? CanonicalizeTimeZone(string timeZoneId) => Inner.CanonicalizeTimeZone(timeZoneId);

    public virtual IReadOnlyCollection<string> GetAvailableTimeZones() => Inner.GetAvailableTimeZones();

    public virtual string? GetPrimaryTimeZoneIdentifier(string timeZoneId) => Inner.GetPrimaryTimeZoneIdentifier(timeZoneId);
}

/// <summary>One time zone datum — Tokyo's offset, an hour more than its own; the other eight members are inherited.</summary>
file sealed class TokyoAnHourAhead : InheritedTimeZoneProvider
{
    public override long GetOffsetNanosecondsFor(string timeZoneId, BigInteger epochNanoseconds)
        => timeZoneId == "Asia/Tokyo" ? 10L * 3_600_000_000_000L : base.GetOffsetNanosecondsFor(timeZoneId, epochNanoseconds);
}

/// <summary>One time zone datum — Helsinki's offset, two hours all year as if Finland had stopped changing its clocks; the other eight members are inherited.</summary>
file sealed class HelsinkiWithoutSummerTime : InheritedTimeZoneProvider
{
    public override long GetOffsetNanosecondsFor(string timeZoneId, BigInteger epochNanoseconds)
        => timeZoneId == "Europe/Helsinki" ? 2L * 3_600_000_000_000L : base.GetOffsetNanosecondsFor(timeZoneId, epochNanoseconds);
}

/// <summary>One time zone datum — which zones are valid, all but Riga; the other eight members are inherited.</summary>
file sealed class NoRiga : InheritedTimeZoneProvider
{
    public override bool IsValidTimeZone(string timeZoneId)
        => timeZoneId != "Europe/Riga" && base.IsValidTimeZone(timeZoneId);
}
