using System.Numerics;
using Jint.Native.Temporal;
using NodaTime;

namespace Jint.Localization;

/// <summary>
/// The time zones of the tz database, as NodaTime has them. The names of a zone, UTC and the zones that are an offset stay with
/// <see cref="DefaultTimeZoneProvider"/>.
/// </summary>
internal sealed class NodaTimeZoneProvider : DefaultTimeZoneProvider
{
    // NodaTime looks an identifier up in its exact case, and script may write it in any.
    private readonly Dictionary<string, string> _zoneIds = DateTimeZoneProviders.Tzdb.Ids.ToDictionary(static id => id, StringComparer.OrdinalIgnoreCase);

    private NodaTimeZoneProvider()
    {
    }

    internal static new NodaTimeZoneProvider Instance { get; } = new();

    public override IReadOnlyCollection<string> GetAvailableTimeZones() => DateTimeZoneProviders.Tzdb.Ids;

    internal override TimeZoneRules? CreateRules(string timeZoneId)
        => _zoneIds.TryGetValue(timeZoneId, out var id) ? new NodaTimeZoneRules(DateTimeZoneProviders.Tzdb[id]) : base.CreateRules(timeZoneId);

    /// <summary>
    /// The rules of the zone <paramref name="zone"/> is on this system, or <see langword="null"/> for one that a host made.
    /// </summary>
    internal NodaTimeZoneRules? FindRules(TimeZoneInfo zone)
        => IsSystemTimeZone(zone) ? ResolveTimeZone(TemporalHelpers.TimeZoneIdentifierOf(zone, this)) as NodaTimeZoneRules : null;
}

internal sealed class NodaTimeZoneRules(DateTimeZone zone) : TimeZoneRules
{
    private const long NanosecondsPerSecond = 1_000_000_000;

    // NodaTime has the years -9998 to 9999, and a zone's last rule goes on after them. The Gregorian calendar repeats every 400
    // years, weekdays included, so a year from 9600 on has the changes of the one so many cycles before.
    private const long SecondsPerCycle = 146_097L * 86_400;
    private static readonly long _firstSecond = Instant.FromUtc(-9997, 1, 1, 0, 0).ToUnixTimeSeconds();
    private static readonly long _firstRepeatedSecond = Instant.FromUtc(9600, 1, 1, 0, 0).ToUnixTimeSeconds();

    internal override string Name => zone.Id;

    internal TimeSpan GetUtcOffset(long epochMilliseconds)
    {
        // Rounded down, as an instant before 1970 is negative.
        var seconds = epochMilliseconds / 1000;
        return GetUtcOffset(ToInstant(epochMilliseconds % 1000 < 0 ? seconds - 1 : seconds, out _)).ToTimeSpan();
    }

    internal override long GetOffsetNanoseconds(BigInteger epochNanoseconds)
        => GetUtcOffset(ToInstant(ToSeconds(epochNanoseconds), out _)).Nanoseconds;

    internal override BigInteger[] GetPossibleInstants(BigInteger localNanoseconds)
    {
        var mapping = zone.MapLocal(ToInstant(ToSeconds(localNanoseconds), out _).InUtc().LocalDateTime);
        var early = localNanoseconds - mapping.EarlyInterval.WallOffset.Nanoseconds;
        return mapping.Count switch
        {
            0 => [],
            1 => [early],
            _ => [early, localNanoseconds - mapping.LateInterval.WallOffset.Nanoseconds],
        };
    }

    internal override BigInteger? FindTransition(BigInteger epochNanoseconds, bool next)
    {
        // An interval starts with its transition, so the one before an instant is asked for a moment earlier.
        var instant = ToInstant(ToSeconds(next ? epochNanoseconds : epochNanoseconds - 1), out var skippedSeconds);
        var interval = zone.GetZoneInterval(instant);
        while (next ? interval.HasEnd : interval.HasStart)
        {
            var transition = next ? interval.End : interval.Start;
            var neighbor = zone.GetZoneInterval(next ? transition : transition - Duration.Epsilon);
            if (neighbor.WallOffset != interval.WallOffset)
            {
                // Where clocks still change, the last change is less than a year away. One long before is the last there was, and
                // not one that is repeated.
                var seconds = transition.ToUnixTimeSeconds();
                var nanoseconds = (BigInteger) (seconds < _firstRepeatedSecond - 2 * SecondsPerCycle ? seconds : seconds + skippedSeconds) * NanosecondsPerSecond;
                return InstantConstructor.IsValidEpochNanoseconds(nanoseconds) ? nanoseconds : null;
            }

            // Only the name or the share of daylight saving time changed.
            interval = neighbor;
        }

        return null;
    }

    private Offset GetUtcOffset(Instant instant) => zone.GetUtcOffset(instant);

    private static long ToSeconds(BigInteger nanoseconds) => (long) TemporalHelpers.FloorDivide(nanoseconds, NanosecondsPerSecond);

    /// <summary>
    /// The instant that has the offset of the given second: itself, or one in the years NodaTime has.
    /// </summary>
    private static Instant ToInstant(long epochSeconds, out long skippedSeconds)
    {
        skippedSeconds = epochSeconds < _firstRepeatedSecond
            ? 0
            : ((epochSeconds - _firstRepeatedSecond) / SecondsPerCycle + 1) * SecondsPerCycle;
        return Instant.FromUnixTimeSeconds(Math.Max(epochSeconds - skippedSeconds, _firstSecond));
    }
}
