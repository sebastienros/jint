#nullable enable

using System.Numerics;

using Jint.Native.Intl.Data;
using Jint.Native.Temporal;

namespace Jint.Tests.Runtime;

/// <summary>
/// <c>Intl.supportedValuesOf('timeZone')</c> lists the available primary time zone identifiers,
/// https://tc39.es/ecma402/#sec-availableprimarytimezoneidentifiers: every Zone and every zone.tab name
/// (https://tc39.es/ecma402/#sec-use-of-iana-time-zone-database), and only those the engine can use.
/// </summary>
public class IntlSupportedTimeZonesTests
{
    [Fact]
    public void ListsThePrimaryIdentifiersAndNoOthers()
    {
        var engine = new Engine();
        engine.Execute("var zones = Intl.supportedValuesOf('timeZone');");

        foreach (var nonPrimary in new[] { "Asia/Calcutta", "Europe/Kiev", "US/Eastern", "Etc/UTC", "GMT", "EET" })
        {
            engine.Evaluate($"zones.includes('{nonPrimary}')").AsBoolean().Should().BeFalse(nonPrimary + " is not a primary identifier");
        }

        foreach (var primary in new[] { "UTC", "Asia/Tokyo", "Europe/Helsinki", "Europe/Amsterdam" })
        {
            engine.Evaluate($"zones.includes('{primary}')").AsBoolean().Should().BeTrue(primary + " is a primary identifier");
        }

#if NETFRAMEWORK
        // The default provider resolves no IANA name outside its Windows table on .NET Framework, so such a zone is not available.
        engine.Evaluate("zones.includes('Europe/Riga')").AsBoolean().Should().BeFalse();
#else
        // zone.tab names that tzdata's default build links to another country's zone, and Zones the old list missed.
        foreach (var primary in new[] { "Atlantic/Reykjavik", "Europe/Bratislava", "Africa/Accra", "Arctic/Longyearbyen", "Antarctica/Vostok", "CST6CDT", "Europe/Riga" })
        {
            engine.Evaluate($"zones.includes('{primary}')").AsBoolean().Should().BeTrue(primary + " is a primary identifier");
        }
#endif
    }

    [Fact]
    public void LeavesOutAZoneTheTimeZoneProviderNamesByAnother()
    {
        var engine = new Engine(options => options.Temporal.TimeZoneProvider = new TzdataMergingTimeZoneProvider());
        engine.Execute("var zones = Intl.supportedValuesOf('timeZone');");

        engine.Evaluate("zones.includes('Europe/Amsterdam')").AsBoolean().Should().BeFalse("the provider names Europe/Amsterdam by Europe/Brussels");
        engine.Evaluate("zones.includes('Europe/Brussels')").AsBoolean().Should().BeTrue();
    }

    [Fact]
    public void ThePrimaryIdentifiersAreTheZonesAndTheZoneTabLinks()
    {
        // tzdata 2026e's 343 Zones and the 106 Links zone.tab names. With no hand-kept list for the derived one to disagree
        // with, these counts are what notice a name added to the table without its Link row: it would be a 344th Zone.
        var zones = 0;
        var links = 0;
        foreach (var primary in TimeZoneData.GetPrimaryTimeZones())
        {
            if (TimeZoneData.TryGetLinkTarget(primary, out _))
            {
                links++;
            }
            else
            {
                zones++;
            }
        }

        zones.Should().Be(343);
        links.Should().Be(106);
    }

    // tzdata 2025b split America/Coyhaique, Chile's Aysén Region, from America/Santiago; it has been UTC-3 all year since
    // 2025. A primary identifier like any other where the system's time zone data knows it.
    // The table names it whatever the system's data: under a provider that resolves it, it is listed on every target.
    [Fact]
    public void ListsAmericaCoyhaiqueUnderAProviderThatResolvesIt()
    {
        new Engine(options => options.Temporal.TimeZoneProvider = new KnowsCoyhaique())
            .Evaluate("Intl.supportedValuesOf('timeZone').includes('America/Coyhaique')").AsBoolean().Should().BeTrue();
    }

    [Fact]
    public void ListsAndAcceptsAmericaCoyhaiqueWhereTheSystemKnowsIt()
    {
        if (!DefaultTimeZoneProvider.Instance.IsValidTimeZone("America/Coyhaique"))
        {
            Assert.Skip("This system's time zone data predates tzdata 2025b, which added America/Coyhaique.");
        }

        var engine = new Engine();
        engine.Evaluate("Intl.supportedValuesOf('timeZone').includes('America/Coyhaique')").AsBoolean().Should().BeTrue();
        engine.Evaluate("new Temporal.ZonedDateTime(0n, 'America/Coyhaique').timeZoneId").AsString().Should().Be("America/Coyhaique");
        engine.Evaluate("new Intl.DateTimeFormat('en-US', { timeZone: 'America/Coyhaique', hour: 'numeric', minute: 'numeric', hourCycle: 'h23' }).format(Date.UTC(2025, 6, 15, 12))")
            .AsString().Should().Be("09:00");
    }

    [Fact]
    public void IsSortedWithoutDuplicates()
    {
        new Engine().Evaluate("""
            const zones = Intl.supportedValuesOf('timeZone');
            zones.every((zone, i) => i === 0 || zones[i - 1] < zone);
            """).AsBoolean().Should().BeTrue();
    }

    [Fact]
    public void EveryListedZoneIsAcceptedUnderItsOwnName()
    {
        new Engine().Evaluate("""
            const refused = [];
            for (const zone of Intl.supportedValuesOf('timeZone')) {
                try {
                    if (new Intl.DateTimeFormat('en', { timeZone: zone }).resolvedOptions().timeZone !== zone) refused.push(zone + ' (DateTimeFormat)');
                    if (new Temporal.ZonedDateTime(0n, zone).timeZoneId !== zone) refused.push(zone + ' (ZonedDateTime)');
                } catch (e) {
                    refused.push(zone + ': ' + e.message);
                }
            }
            refused.join('; ');
            """).AsString().Should().BeEmpty();
    }

    /// <summary>
    /// Resolves <c>America/Coyhaique</c> whether or not the system's time zone data has it. Every other answer is the shipped
    /// provider's: <see cref="DefaultTimeZoneProvider"/> is sealed on 4.x, so this delegates to it rather than deriving from it.
    /// </summary>
    private sealed class KnowsCoyhaique : ITimeZoneProvider
    {
        private static readonly DefaultTimeZoneProvider Inner = DefaultTimeZoneProvider.Instance;

        public string? GetPrimaryTimeZoneIdentifier(string timeZoneId) => Inner.GetPrimaryTimeZoneIdentifier(timeZoneId);

        public string GetDefaultTimeZone() => Inner.GetDefaultTimeZone();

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

        public bool IsValidTimeZone(string timeZoneId)
            => string.Equals(timeZoneId, "America/Coyhaique", StringComparison.Ordinal) || Inner.IsValidTimeZone(timeZoneId);

        public string? CanonicalizeTimeZone(string timeZoneId) => Inner.CanonicalizeTimeZone(timeZoneId);

        public IReadOnlyCollection<string> GetAvailableTimeZones() => Inner.GetAvailableTimeZones();
    }

    /// <summary>
    /// Names <c>Europe/Amsterdam</c> by <c>Europe/Brussels</c>, as a provider that follows tzdata's merges (NodaTime's) does;
    /// both zones resolve on every target, .NET Framework included. Every other answer is the shipped provider's:
    /// <see cref="DefaultTimeZoneProvider"/> is sealed on 4.x, so this delegates to it rather than deriving from it.
    /// </summary>
    private sealed class TzdataMergingTimeZoneProvider : ITimeZoneProvider
    {
        private static readonly DefaultTimeZoneProvider Inner = DefaultTimeZoneProvider.Instance;

        public string? GetPrimaryTimeZoneIdentifier(string timeZoneId)
            => string.Equals(timeZoneId, "Europe/Amsterdam", StringComparison.OrdinalIgnoreCase) ? "Europe/Brussels" : Inner.GetPrimaryTimeZoneIdentifier(timeZoneId);

        public string GetDefaultTimeZone() => Inner.GetDefaultTimeZone();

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
    }
}
