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
