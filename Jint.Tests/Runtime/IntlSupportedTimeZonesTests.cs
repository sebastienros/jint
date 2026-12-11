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
        // 342 Zones and the 106 Links zone.tab names. With no hand-kept list for the derived one to disagree with, these
        // counts are what notice a name added to the table without its Link row: it would be a 343rd Zone.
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

        zones.Should().Be(342);
        links.Should().Be(106);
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
