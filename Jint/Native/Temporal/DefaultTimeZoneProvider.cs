using System.Collections.Concurrent;
using System.Linq;
using System.Numerics;
#if !NET8_0_OR_GREATER && !NETFRAMEWORK
using System.Runtime.InteropServices;
#endif

namespace Jint.Native.Temporal;

/// <summary>
/// The time zone data an engine uses unless the host replaces it, read from .NET's <see cref="TimeZoneInfo"/>.
/// </summary>
/// <remarks>
/// <para>
/// Every member is <c>virtual</c>, so changing one answer — the default zone, one alias, one offset —
/// means deriving from this class and overriding that one member. The other eight are inherited.
/// </para>
/// <para>
/// Install the derived instance on <see cref="Options.TemporalOptions.TimeZoneProvider"/>; leaving that
/// property alone keeps <see cref="Instance"/>, the shared singleton every unconfigured engine reads.
/// </para>
/// <para>
/// Where .NET knows only Windows time zones, as .NET Framework does, an IANA name resolves to the Windows zone CLDR puts it
/// in. That zone's rules are right today, but it keeps one history for every IANA zone in it. The package
/// <c>Jint.Localization</c> has the tz database's own history.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// sealed class FixedZone : DefaultTimeZoneProvider
/// {
///     public override string GetDefaultTimeZone() => "Europe/Helsinki";
/// }
///
/// options.Temporal.TimeZoneProvider = new FixedZone();
/// </code>
/// </example>
public class DefaultTimeZoneProvider : ITimeZoneProvider
{
    private static bool IsWindowsPlatform()
    {
        // Not an API gap but a genuine three-way: OperatingSystem arrived in .NET 5, netstandard has
        // to ask the runtime, and net462 only ever runs on Windows.
#if NET8_0_OR_GREATER
        return OperatingSystem.IsWindows();
#elif NETFRAMEWORK
        return true;
#else
        return RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
#endif
    }

    private const long NanosecondsPerTick = 100;
    private static readonly BigInteger NanosecondsPerMillisecond = 1_000_000;
    private static readonly BigInteger NanosecondsPerSecond = 1_000_000_000;

    // Unix epoch in .NET ticks
    private static readonly long UnixEpochTicks = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;

    // Cache of resolved time zones. The field is instance-scoped, which is right, but the instance that
    // matters is Instance, the singleton every unconfigured engine gets from Options.Temporal.TimeZoneProvider,
    // so in practice it is process-wide and outlives the engine that filled it.
    //
    // Only a resolution that *succeeded* is stored. A rejected identifier is never remembered: the identifier
    // is a string a script chose and there is no bound on how many distinct ones it can invent, so a negative
    // cache is unbounded growth no engine's LimitMemory can see. CreateTimeZone answers an identifier that
    // cannot name a zone from the string alone, which makes recomputing a rejection cheaper than the
    // dictionary write that would remember it.
    //
    // The successes need a bound of their own, because an offset identifier resolves to a zone this provider
    // manufactures rather than to one the system has: getTimeZoneTransition on a ZonedDateTime built with
    // '+HH:MM' reaches here, and there are 1440 of those. Once the cache holds Capacity entries it is cleared
    // and refilled -- the rule RegExpParseCache uses: cheap, thread-safe, nothing on the hit path and
    // self-healing when the working set shifts. A dropped entry costs one re-resolution and never a different
    // answer, since the value is a total function of the identifier and TimeZoneInfo is immutable.
    private const int TimeZoneCacheCapacity = 256;

    private readonly ConcurrentDictionary<string, TimeZoneRules> _timeZoneCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Number of cached time zones. Exists so the growth test can assert on the bound.</summary>
    internal int TimeZoneCacheCount => _timeZoneCache.Count;

    /// <summary>The bound <see cref="TimeZoneCacheCount"/> can never exceed for long.</summary>
    internal static int TimeZoneCacheBound => TimeZoneCacheCapacity;

    // The names this provider gives the common Windows zones (BuildWindowsToIanaDict), and the zones it resolves otherwise
    // than CLDR, whose mapping resolves every zone without a row. A name here must be one Intl.Data.TimeZoneData lists: the
    // row makes it a time zone on Windows, and only that list gives it its spelling and makes it one for Intl.
    internal static readonly Dictionary<string, string> IanaToWindows = new(StringComparer.OrdinalIgnoreCase)
    {
        ["America/New_York"] = "Eastern Standard Time",
        ["America/Chicago"] = "Central Standard Time",
        ["America/Denver"] = "Mountain Standard Time",
        ["America/Los_Angeles"] = "Pacific Standard Time",
        ["America/Anchorage"] = "Alaskan Standard Time",
        ["Pacific/Honolulu"] = "Hawaiian Standard Time",
        ["America/Phoenix"] = "US Mountain Standard Time",
        ["America/Toronto"] = "Eastern Standard Time",
        ["America/Vancouver"] = "Pacific Standard Time",
        ["America/Mexico_City"] = "Central Standard Time (Mexico)",
        ["America/Sao_Paulo"] = "E. South America Standard Time",
        ["America/Buenos_Aires"] = "Argentina Standard Time",
        ["America/Argentina/Buenos_Aires"] = "Argentina Standard Time",
        ["Europe/London"] = "GMT Standard Time",
        ["Europe/Dublin"] = "GMT Standard Time",
        ["Europe/Paris"] = "Romance Standard Time",
        ["CET"] = "Romance Standard Time", // IANA backward compatibility link
        ["EET"] = "FLE Standard Time", // Eastern European Time (UTC+2)
        ["MET"] = "Romance Standard Time", // Middle European Time (UTC+1)
        ["WET"] = "GMT Standard Time", // Western European Time (UTC+0)
        ["Antarctica/Troll"] = "W. Europe Standard Time", // UTC+0/+2 (approximation)
        ["Antarctica/Vostok"] = "Qyzylorda Standard Time", // UTC+5 (since Dec 2023)
        ["Asia/Urumqi"] = "Central Asia Standard Time", // UTC+6
        ["Asia/Kashgar"] = "Central Asia Standard Time", // Link to Asia/Urumqi
        ["Europe/Berlin"] = "W. Europe Standard Time",
        ["Europe/Rome"] = "W. Europe Standard Time",
        ["Europe/Madrid"] = "Romance Standard Time",
        ["Europe/Amsterdam"] = "W. Europe Standard Time",
        ["Europe/Brussels"] = "Romance Standard Time",
        ["Europe/Vienna"] = "W. Europe Standard Time",
        ["Europe/Stockholm"] = "W. Europe Standard Time",
        ["Europe/Oslo"] = "W. Europe Standard Time",
        ["Europe/Copenhagen"] = "Romance Standard Time",
        ["Europe/Helsinki"] = "FLE Standard Time",
        ["Europe/Warsaw"] = "Central European Standard Time",
        ["Europe/Prague"] = "Central Europe Standard Time",
        ["Europe/Budapest"] = "Central Europe Standard Time",
        ["Europe/Athens"] = "GTB Standard Time",
        ["Europe/Bucharest"] = "GTB Standard Time",
        ["Europe/Moscow"] = "Russian Standard Time",
        ["Europe/Kiev"] = "FLE Standard Time",
        ["Europe/Kyiv"] = "FLE Standard Time",
        ["Europe/Istanbul"] = "Turkey Standard Time",
        ["Asia/Tokyo"] = "Tokyo Standard Time",
        ["Asia/Seoul"] = "Korea Standard Time",
        ["Asia/Shanghai"] = "China Standard Time",
        ["Asia/Hong_Kong"] = "China Standard Time",
        ["Asia/Taipei"] = "Taipei Standard Time",
        ["Asia/Singapore"] = "Singapore Standard Time",
        ["Asia/Kolkata"] = "India Standard Time",
        ["Asia/Calcutta"] = "India Standard Time",
        ["Asia/Dubai"] = "Arabian Standard Time",
        ["Asia/Bangkok"] = "SE Asia Standard Time",
        ["Asia/Jakarta"] = "SE Asia Standard Time",
        ["Asia/Manila"] = "Singapore Standard Time",
        ["Asia/Kuala_Lumpur"] = "Singapore Standard Time",
        ["Asia/Jerusalem"] = "Israel Standard Time",
        ["Asia/Tel_Aviv"] = "Israel Standard Time",
        ["Australia/Sydney"] = "AUS Eastern Standard Time",
        ["Australia/Melbourne"] = "AUS Eastern Standard Time",
        ["Australia/Brisbane"] = "E. Australia Standard Time",
        ["Australia/Perth"] = "W. Australia Standard Time",
        ["Australia/Adelaide"] = "Cen. Australia Standard Time",
        ["Australia/Darwin"] = "AUS Central Standard Time",
        ["Pacific/Auckland"] = "New Zealand Standard Time",
        ["Pacific/Fiji"] = "Fiji Standard Time",
        ["Africa/Cairo"] = "Egypt Standard Time",
        ["Africa/Johannesburg"] = "South Africa Standard Time",
        ["Africa/Lagos"] = "W. Central Africa Standard Time",
        ["Africa/Nairobi"] = "E. Africa Standard Time",
        ["Etc/UTC"] = "UTC",
        ["UTC"] = "UTC",
        ["Etc/GMT"] = "UTC",
        ["GMT"] = "UTC",
    };

    // Rows above that map a zone to a Windows zone it is not in, only because the system has nothing closer. They
    // resolve through it, but never name it: W. Europe Standard Time is Europe/Berlin, not Antarctica/Troll.
    private static readonly HashSet<string> ApproximatedByWindowsZone = new(StringComparer.OrdinalIgnoreCase)
    {
        "Antarctica/Troll", "Antarctica/Vostok", "Asia/Urumqi", "Asia/Kashgar",
    };

    // Reverse lookup: Windows timezone ID → first IANA name. Avoids O(n) scans of IanaToWindows.
    private static readonly Dictionary<string, string> WindowsToIana = BuildWindowsToIanaDict();

    // Cached result of GetAvailableTimeZones() since timezone list doesn't change during process lifetime.
    private static readonly Lazy<IReadOnlyCollection<string>> CachedAvailableTimeZones = new(BuildAvailableTimeZones);

    /// <summary>
    /// Singleton instance of the default provider.
    /// </summary>
    public static DefaultTimeZoneProvider Instance { get; } = new();

    // The first and the last instant an offset is read at: .NET's dates, the years 1 to 9999, but for a day at each end. An
    // instant outside has the offset of the nearest one inside, so no offset changes out there. The day is for the hours in
    // which the zone's own time is outside those years, at most the 14 hours an offset may have, where .NET 11 can take the
    // offset of the other half of the year: Australia/Sydney's +11:00 falls to +10:00 at 9999-12-31T13:00Z, in its summer. .NET 10
    // and .NET Framework can end a summer from before the year 1 there, as America/Cuiaba's at 0001-01-01T03:00Z.
    private static readonly long FirstOffsetTicks = DateTime.MinValue.Ticks + TimeSpan.TicksPerDay;
    private static readonly long LastOffsetTicks = DateTime.MaxValue.Ticks - TimeSpan.TicksPerDay;

    /// <inheritdoc />
    public virtual long GetOffsetNanosecondsFor(string timeZoneId, BigInteger epochNanoseconds)
    {
        if (string.Equals(timeZoneId, "UTC", StringComparison.Ordinal) ||
            string.Equals(timeZoneId, "Etc/UTC", StringComparison.Ordinal))
        {
            return 0;
        }

        // For offset-based time zones (e.g., +01:00, -05:30), return the parsed offset directly
        // This handles sub-minute precision that .NET TimeZoneInfo doesn't support
        var parsedOffset = ParseOffsetString(timeZoneId);
        if (parsedOffset.HasValue)
        {
            return (long) parsedOffset.Value.TotalMilliseconds * 1_000_000L;
        }

        return GetRules(timeZoneId).GetOffsetNanoseconds(epochNanoseconds);
    }

    private TimeZoneRules GetRules(string timeZoneId)
        => ResolveTimeZone(timeZoneId) ?? throw new ArgumentException($"Unknown time zone: {timeZoneId}", nameof(timeZoneId));

    /// <summary>
    /// The tick the offset of an instant is read at: the one the instant falls in, or the nearest one .NET's offsets are good
    /// at. It is rounded down, as an instant before 1970 is negative and would be given the tick after it otherwise, which can
    /// be the one a transition is on.
    /// </summary>
    private static long OffsetTicks(BigInteger epochNanoseconds)
    {
        var ticks = TemporalHelpers.FloorDivide(epochNanoseconds, NanosecondsPerTick) + UnixEpochTicks;
        return ticks < FirstOffsetTicks ? FirstOffsetTicks : ticks > LastOffsetTicks ? LastOffsetTicks : (long) ticks;
    }

    /// <inheritdoc />
    public virtual BigInteger[] GetPossibleInstantsFor(
        string timeZoneId,
        int year, int month, int day,
        int hour, int minute, int second,
        int millisecond, int microsecond, int nanosecond)
    {
        var local = DateTimeToEpochNanoseconds(year, month, day, hour, minute, second, millisecond, microsecond, nanosecond);
        if (string.Equals(timeZoneId, "UTC", StringComparison.Ordinal) ||
            string.Equals(timeZoneId, "Etc/UTC", StringComparison.Ordinal))
        {
            return [local];
        }

        // Handle offset-based time zones (e.g., +01:00, -05:30)
        // Per spec, GetPossibleEpochNanoseconds for offset timezones returns a single instant
        if (ParseOffsetString(timeZoneId) is { } parsedOffset)
        {
            return [local - Nanoseconds(parsedOffset)];
        }

        var rules = GetRules(timeZoneId);
        if (month is < 1 or > 12 || day < 1 || day > IsoDate.IsoDateInMonth(year, month)
            || hour is < 0 or > 23 || minute is < 0 or > 59 || second is < 0 or > 59 || millisecond is < 0 or > 999)
        {
            // Invalid date components
            return [];
        }

        return rules.GetPossibleInstants(local);
    }

    /// <inheritdoc />
    /// <remarks>
    /// https://tc39.es/proposal-temporal/#sec-temporal-getnamedtimezonenexttransition for a .NET zone, which keeps no list
    /// of its transitions: its adjustment rules say on which days one may fall - where daylight
    /// saving time starts or ends, or a rule starts or ends and with it, perhaps, the base offset - but a
    /// <see cref="TimeZoneInfo.TransitionTime"/> is a wall-clock time in the offset in force before it, and a rule's base
    /// offset can differ from the zone's. So each candidate day is searched, by halving, for the instant
    /// <see cref="TimeZoneInfo.GetUtcOffset(DateTime)"/> changes; a day on which it does not is no transition. Nothing
    /// past the last rule changes, and nothing before the first one is known. .NET has no dates outside the years 1 to 9999,
    /// so no transition falls there, although a rule that never ends would go on having them.
    /// </remarks>
    public virtual BigInteger? GetNextTransition(string timeZoneId, BigInteger epochNanoseconds)
        => FindTransition(timeZoneId, epochNanoseconds, next: true);

    /// <inheritdoc />
    /// <remarks>Found as <see cref="GetNextTransition"/> finds the next one.</remarks>
    public virtual BigInteger? GetPreviousTransition(string timeZoneId, BigInteger epochNanoseconds)
        => FindTransition(timeZoneId, epochNanoseconds, next: false);

    private BigInteger? FindTransition(string timeZoneId, BigInteger epochNanoseconds, bool next)
    {
        if (string.Equals(timeZoneId, "UTC", StringComparison.Ordinal) ||
            string.Equals(timeZoneId, "Etc/UTC", StringComparison.Ordinal))
        {
            return null;
        }

        return ResolveTimeZone(timeZoneId)?.FindTransition(epochNanoseconds, next);
    }

    internal static BigInteger? FindTransition(TimeZoneInfo tz, BigInteger epochNanoseconds, bool next)
    {
        var rules = tz.GetAdjustmentRules();
        if (rules.Length == 0)
        {
            return null;
        }

        // No offset changes outside the bounds this keeps to, so from an instant out there the search starts at the nearest one.
        // A transition is on a whole tick, so comparing it with the instant in nanoseconds, below, decides "strictly after" and
        // "strictly before" exactly.
        var instant = OffsetTicks(epochNanoseconds);
        foreach (var day in CandidateTransitionDays(rules, new DateTime(instant), next))
        {
            // A candidate day is a local or a UTC date; the instant a change falls on is within a day of it either way.
            var from = System.Math.Max(day.Ticks - TimeSpan.TicksPerDay, FirstOffsetTicks);
            var to = System.Math.Min(day.Ticks + 2 * TimeSpan.TicksPerDay, LastOffsetTicks);
            if (next)
            {
                from = System.Math.Max(from, instant);
            }
            else
            {
                to = System.Math.Min(to, instant);
            }

            if (from < to && FirstOffsetChange(tz, from, to) is { } change)
            {
                var transition = ((BigInteger) change - UnixEpochTicks) * NanosecondsPerTick;
                if (next ? transition > epochNanoseconds : transition < epochNanoseconds)
                {
                    return transition;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The days of <paramref name="rules"/> on which a zone's offset may change, nearest to <paramref name="instant"/> first,
    /// after it or before it: each rule's start and end, and its daylight saving time's start and end in the years around
    /// the instant - two years of a rule with daylight saving time hold at least one change.
    /// </summary>
    private static List<DateTime> CandidateTransitionDays(TimeZoneInfo.AdjustmentRule[] rules, DateTime instant, bool next)
    {
        var days = new List<DateTime>();
        foreach (var rule in rules)
        {
            var start = rule.DateStart.Date;
            var end = rule.DateEnd.Date;
            if (next ? end.Ticks < instant.Ticks - TimeSpan.TicksPerDay : start.Ticks > instant.Ticks + TimeSpan.TicksPerDay)
            {
                continue;
            }

            days.Add(start);
            days.Add(end < DateTime.MaxValue.Date ? end.AddDays(1) : end);

            var first = next ? System.Math.Max(start.Year, instant.Year - 1) : System.Math.Max(start.Year, System.Math.Min(end.Year, instant.Year + 1) - 2);
            var last = next ? System.Math.Min(end.Year, first + 2) : System.Math.Min(end.Year, instant.Year + 1);
            for (var year = first; year <= last; year++)
            {
                if (TransitionDay(rule.DaylightTransitionStart, year) is { } daylightStart)
                {
                    days.Add(daylightStart);
                }

                if (TransitionDay(rule.DaylightTransitionEnd, year) is { } daylightEnd)
                {
                    days.Add(daylightEnd);
                }
            }
        }

        days.Sort();
        if (!next)
        {
            days.Reverse();
        }

        return days;
    }

    /// <summary>
    /// The tick in (<paramref name="from"/>, <paramref name="to"/>] at which <paramref name="tz"/>'s offset first differs
    /// from its offset at <paramref name="from"/>, or <see langword="null"/> when the two ends have one offset. A window is
    /// three days, which no zone has changed its offset twice in.
    /// </summary>
    private static long? FirstOffsetChange(TimeZoneInfo tz, long from, long to)
    {
        var before = OffsetAt(tz, from);
        if (OffsetAt(tz, to) == before)
        {
            return null;
        }

        while (to - from > 1)
        {
            var middle = from + (to - from) / 2;
            if (OffsetAt(tz, middle) == before)
            {
                from = middle;
            }
            else
            {
                to = middle;
            }
        }

        return to;
    }

    private static TimeSpan OffsetAt(TimeZoneInfo tz, long utcTicks) => tz.GetUtcOffset(new DateTime(utcTicks, DateTimeKind.Utc));

    /// <inheritdoc />
    public virtual bool IsValidTimeZone(string timeZoneId)
    {
        if (string.IsNullOrEmpty(timeZoneId))
            return false;

        // Check for offset strings
        // Valid formats: +HH (3 chars), +HH:MM (6 chars), or +HHMM (5 chars) - no seconds allowed
        if (timeZoneId.Length >= 3 && (timeZoneId[0] == '+' || timeZoneId[0] == '-'))
        {
            // Check if it's a valid HH, HH:MM, or HHMM format (no seconds allowed)
            if (timeZoneId.Length == 3 && char.IsDigit(timeZoneId[1]) && char.IsDigit(timeZoneId[2]))
            {
                // +HH format (hour only)
                var parsedOffset = ParseOffsetString(timeZoneId);
                if (parsedOffset.HasValue)
                {
                    var totalMinutes = System.Math.Abs(parsedOffset.Value.TotalMinutes);
                    return totalMinutes <= 23 * 60 + 59;
                }
            }
            else if (timeZoneId.Length == 6 && timeZoneId[3] == ':')
            {
                // +HH:MM format
                var parsedOffset = ParseOffsetString(timeZoneId);
                if (parsedOffset.HasValue)
                {
                    var totalMinutes = System.Math.Abs(parsedOffset.Value.TotalMinutes);
                    return totalMinutes <= 23 * 60 + 59;
                }
            }
            else if (timeZoneId.Length == 5 && char.IsDigit(timeZoneId[3]))
            {
                // +HHMM format
                var parsedOffset = ParseOffsetString(timeZoneId);
                if (parsedOffset.HasValue)
                {
                    var totalMinutes = System.Math.Abs(parsedOffset.Value.TotalMinutes);
                    return totalMinutes <= 23 * 60 + 59;
                }
            }

            // Any other format starting with +/- is an offset with invalid precision
            return false;
        }

        return ResolveTimeZone(timeZoneId) is not null;
    }

    /// <inheritdoc />
    public virtual string? CanonicalizeTimeZone(string timeZoneId)
    {
        if (string.IsNullOrEmpty(timeZoneId))
            return null;

        // Handle UTC variants - preserve the original identifier per spec
        // TimeZoneEquals handles comparing different UTC names
        if (timeZoneId.Equals("UTC", StringComparison.OrdinalIgnoreCase))
        {
            return "UTC";
        }

        if (timeZoneId.Equals("Etc/UTC", StringComparison.OrdinalIgnoreCase))
        {
            return "Etc/UTC";
        }

        if (timeZoneId.Equals("Etc/GMT", StringComparison.OrdinalIgnoreCase))
        {
            return "Etc/GMT";
        }

        if (timeZoneId.Equals("GMT", StringComparison.OrdinalIgnoreCase))
        {
            return "GMT";
        }

        // Handle Etc/GMT+N and Etc/GMT-N timezone identifiers (case-insensitive)
        // These are IANA names, not offset strings. Valid: Etc/GMT-0..Etc/GMT-14, Etc/GMT+0..Etc/GMT+12
        // Handle Etc/GMT0 (IANA Link name, no sign)
        if (timeZoneId.Equals("Etc/GMT0", StringComparison.OrdinalIgnoreCase))
        {
            return "Etc/GMT0";
        }

        // Invalid: zero-padded like Etc/GMT-01, Etc/GMT+00, out of range like Etc/GMT-24
        if (timeZoneId.StartsWith("Etc/GMT", StringComparison.OrdinalIgnoreCase) && timeZoneId.Length > 7)
        {
            var suffix = timeZoneId.Substring(7);
            if ((suffix[0] == '+' || suffix[0] == '-') && suffix.Length >= 2 && suffix.Length <= 3)
            {
                // Reject zero-padded: if 2 digits and first is 0 (e.g., +01, -09, +00)
                if (suffix.Length == 3 && suffix[1] == '0')
                {
                    return null;
                }

                if (int.TryParse(suffix.AsSpan(1), System.Globalization.NumberStyles.Integer,
                        System.Globalization.CultureInfo.InvariantCulture, out var offset))
                {
                    var maxOffset = suffix[0] == '-' ? 14 : 12;
                    if (offset >= 0 && offset <= maxOffset)
                    {
                        return $"Etc/GMT{suffix}";
                    }
                }
            }

            return null;
        }

        // Handle offset strings
        // Valid formats: +HH (3 chars), +HH:MM (6 chars), or +HHMM (5 chars) - no seconds allowed
        if (timeZoneId.Length >= 3 && (timeZoneId[0] == '+' || timeZoneId[0] == '-'))
        {
            // Check if it's a valid HH, HH:MM, or HHMM format (no seconds allowed)
            if (timeZoneId.Length == 3 && char.IsDigit(timeZoneId[1]) && char.IsDigit(timeZoneId[2]))
            {
                // +HH format - canonicalize to +HH:00
                var parsedOffset = ParseOffsetString(timeZoneId);
                if (parsedOffset.HasValue)
                {
                    var totalMinutes = System.Math.Abs(parsedOffset.Value.TotalMinutes);
                    if (totalMinutes <= 23 * 60 + 59)
                        return $"{timeZoneId}:00";
                }
            }
            else if (timeZoneId.Length == 6 && timeZoneId[3] == ':')
            {
                // +HH:MM format
                var parsedOffset = ParseOffsetString(timeZoneId);
                if (parsedOffset.HasValue)
                {
                    var totalMinutes = System.Math.Abs(parsedOffset.Value.TotalMinutes);
                    if (totalMinutes <= 23 * 60 + 59)
                        return timeZoneId;
                }
            }
            else if (timeZoneId.Length == 5 && char.IsDigit(timeZoneId[3]))
            {
                // +HHMM format - canonicalize to +HH:MM
                var parsedOffset = ParseOffsetString(timeZoneId);
                if (parsedOffset.HasValue)
                {
                    var totalMinutes = System.Math.Abs(parsedOffset.Value.TotalMinutes);
                    if (totalMinutes <= 23 * 60 + 59)
                    {
                        // Insert colon between hours and minutes
                        return $"{timeZoneId.Substring(0, 3)}:{timeZoneId.Substring(3)}";
                    }
                }
            }

            // Any other format starting with +/- is an offset with invalid precision
            return null;
        }

        var tz = ResolveTimeZone(timeZoneId);
        if (tz is null)
            return null;

        // An IANA name keeps its own spelling, a Link name included: Europe/Kiev stays Europe/Kiev even when the
        // system had only Europe/Kyiv to resolve it with, so the identifier never becomes the zone it points to.
        if (Intl.Data.TimeZoneData.FindCanonical(timeZoneId) is { } listed)
        {
            return listed;
        }

        return tz.Name;
    }

    /// <inheritdoc />
    public virtual IReadOnlyCollection<string> GetAvailableTimeZones()
    {
        return CachedAvailableTimeZones.Value;
    }

    /// <inheritdoc />
    public virtual string GetDefaultTimeZone()
    {
        var local = TimeZoneInfo.Local;

        if (!IsWindowsPlatform())
        {
            return local.Id;
        }

        return TryGetIanaIdForWindowsId(local.Id, out var ianaId) ? ianaId : local.Id;
    }

    /// <summary>
    /// The IANA name of a Windows time zone Id: this provider's own table first, so a zone keeps the name it
    /// has always had here, then CLDR's for every other zone - .NET's copy of it on .NET 8 and later, else Jint's.
    /// </summary>
    internal static bool TryGetIanaIdForWindowsId(string windowsId, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? ianaId)
    {
        if (WindowsToIana.TryGetValue(windowsId, out ianaId))
        {
            return true;
        }

#if NET8_0_OR_GREATER
        // False for every zone where .NET runs without ICU (invariant globalization, or NLS on Windows).
        if (TimeZoneInfo.TryConvertWindowsIdToIanaId(windowsId, out ianaId))
        {
            return true;
        }
#endif

        return Intl.Data.MetaZoneData.TryGetNameOfWindowsZone(windowsId, out ianaId);
    }

    /// <summary>
    /// Gets the primary identifier of a time zone: a Link resolves to a zone in its own country, and every alias of UTC to "UTC".
    /// </summary>
    /// <remarks>
    /// <c>Asia/Calcutta</c> answers <c>Asia/Kolkata</c>, while <c>Europe/Amsterdam</c> stays itself although the tz database
    /// links it to <c>Europe/Brussels</c>. A name only the system knows is its own primary.
    /// </remarks>
    public virtual string? GetPrimaryTimeZoneIdentifier(string timeZoneId)
    {
        if (string.IsNullOrEmpty(timeZoneId))
        {
            return null;
        }

        // Offset strings are their own primary identifier
        if (timeZoneId.Length >= 3 && (timeZoneId[0] == '+' || timeZoneId[0] == '-'))
        {
            return CanonicalizeTimeZone(timeZoneId);
        }

        if (Intl.Data.TimeZoneData.TryGetPrimaryIdentifier(timeZoneId, out var primary))
        {
            return primary;
        }

        return CanonicalizeTimeZone(timeZoneId);
    }

    /// <summary>
    /// The .NET zone <see cref="Instance"/> resolves an identifier to, the IANA-to-Windows mapping and Link targets
    /// included: what <c>Intl.DateTimeFormat</c> reads a zone's daylight saving time from on an engine with this provider,
    /// and its .NET names from where CLDR has none.
    /// </summary>
    internal static bool TryFindTimeZone(string timeZoneId, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out TimeZoneInfo? timeZone)
    {
        timeZone = (Instance.ResolveTimeZone(timeZoneId) as SystemTimeZoneRules)?.Zone;
        return timeZone is not null;
    }

    /// <summary>
    /// Whether <paramref name="zone"/> is the one the system has by its Id, and not one a host gave rules of its own.
    /// </summary>
    internal static bool IsSystemTimeZone(TimeZoneInfo zone)
        => TimeZoneInfo.TryFindSystemTimeZoneById(zone.Id, out var system) && system.HasSameRules(zone);

    /// <summary>
    /// The rules of the zone an identifier names, or <see langword="null"/> for one that names none. An answer is kept, so this is
    /// asked once for an identifier.
    /// </summary>
    internal virtual TimeZoneRules? CreateRules(string timeZoneId)
        => CreateTimeZone(timeZoneId) is { } zone ? new SystemTimeZoneRules(zone) : null;

    /// <summary><see cref="CreateRules"/>'s answer, from the cache where it has one.</summary>
    internal TimeZoneRules? ResolveTimeZone(string timeZoneId)
    {
        if (_timeZoneCache.TryGetValue(timeZoneId, out var cached))
        {
            return cached;
        }

        var resolved = CreateRules(timeZoneId);
        if (resolved is null)
        {
            // Deliberately not remembered -- see the note on _timeZoneCache. IsValidTimeZone ends here, so a
            // negative entry would be one per rejected identifier, and a script chooses those.
            return null;
        }

        if (_timeZoneCache.Count >= TimeZoneCacheCapacity)
        {
            _timeZoneCache.Clear();
        }

        // GetOrAdd rather than the indexer: another thread may already have published an instance for this
        // identifier, and a caller holding that one has to keep matching what the next lookup returns.
        return _timeZoneCache.GetOrAdd(timeZoneId, resolved);
    }

    private static TimeZoneInfo? CreateTimeZone(string id)
    {
        // Handle UTC
        if (id.Equals("UTC", StringComparison.OrdinalIgnoreCase) ||
            id.Equals("Etc/UTC", StringComparison.OrdinalIgnoreCase))
        {
            return TimeZoneInfo.Utc;
        }

        // Handle offset strings (e.g., +01:00, -05:30, +01:30:00)
        var offset = ParseOffsetString(id);
        if (offset.HasValue)
        {
            // .NET TimeZoneInfo only supports whole minute offsets, but we need to allow
            // seconds precision for Temporal. We'll create a custom TimeZoneInfo with
            // the offset rounded to minutes, but GetOffsetNanosecondsFor will return the exact offset.
            //
            // IMPORTANT: TimeZoneInfo.CreateCustomTimeZone only accepts offsets within ±14 hours,
            // but ISO 8601/Temporal allows ±23:59. We clamp to ±14 hours for the TimeZoneInfo,
            // but GetOffsetNanosecondsFor will still return the actual parsed offset.
            var totalMinutes = (int) offset.Value.TotalMinutes;
            const int MaxOffsetMinutes = 14 * 60; // ±14 hours
            if (totalMinutes > MaxOffsetMinutes)
                totalMinutes = MaxOffsetMinutes;
            else if (totalMinutes < -MaxOffsetMinutes)
                totalMinutes = -MaxOffsetMinutes;

            var roundedOffset = TimeSpan.FromMinutes(totalMinutes);
            return TimeZoneInfo.CreateCustomTimeZone(id, roundedOffset, id, id);
        }

        // On Windows, .NET resolves non-IANA identifiers (Java abbreviations like ACT, BST, etc.)
        // Reject identifiers that don't follow IANA naming conventions. This is the screen that answers an
        // identifier a script invented -- 'A/0', 'A/1', ... -- from the string alone: no system lookup, no
        // exception, nothing retained.
        if (!IsValidIanaIdentifier(id))
        {
            return null;
        }

        // Try direct lookup first. TryFindSystemTimeZoneById rather than FindSystemTimeZoneById in a catch:
        // on net8 and net10 an identifier the system does not have is answered without a throw at all, and
        // below that the polyfill is the same catch written once.
        if (TimeZoneInfo.TryFindSystemTimeZoneById(id, out var direct))
        {
            return direct;
        }

        // Try IANA to Windows mapping (case-insensitive via dictionary comparer): .NET has CLDR's only on .NET 8 and
        // later with ICU.
        if (IsWindowsPlatform() &&
            (IanaToWindows.TryGetValue(id, out var windowsId) || Intl.Data.MetaZoneData.TryGetWindowsZone(id, out windowsId)) &&
            TimeZoneInfo.TryFindSystemTimeZoneById(windowsId, out var mapped))
        {
            return mapped;
        }

#if NET8_0_OR_GREATER
        // Case-insensitive fallback over the system's zones, answered from a dictionary built once rather
        // than by re-scanning every zone the machine has on each unresolved identifier.
        if (SystemTimeZonesByIdIgnoreCase.Value.TryGetValue(id, out var systemTz))
        {
            return systemTz;
        }
#endif

        // A missing Link name resolves to its target; four legacy POSIX IDs have documented US-zone
        // approximations for systems that do not install tzdata-legacy.
        return Intl.Data.TimeZoneData.TryGetFallbackTarget(id, out var zone) ? CreateTimeZone(zone) : null;
    }

#if NET8_0_OR_GREATER
    // Built once from the same TimeZoneInfo.GetSystemTimeZones() the linear scan used to walk, in the same
    // order, so first-wins here is the first match that scan returned.
    private static readonly Lazy<Dictionary<string, TimeZoneInfo>> SystemTimeZonesByIdIgnoreCase = new(static () =>
    {
        var zones = TimeZoneInfo.GetSystemTimeZones();
        var map = new Dictionary<string, TimeZoneInfo>(zones.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var zone in zones)
        {
            map.TryAdd(zone.Id, zone);
        }

        return map;
    });
#endif

    /// <summary>
    /// Parses an offset string like "+01:00" or "-05:30" to a TimeSpan.
    /// </summary>
    private static TimeSpan? ParseOffsetString(string input)
    {
        if (string.IsNullOrEmpty(input) || input.Length < 3)
            return null;

        // Check for +/- prefix
        var sign = input[0];
        if (sign != '+' && sign != '-')
            return null;

        var isNegative = sign == '-';

        // Parse HH, HH:MM, or HHMM format
        int hours, minutes = 0, seconds = 0;

        if (input.Length == 3)
        {
            // +HH format (hour only)
            if (!int.TryParse(input.AsSpan(1, 2), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out hours))
            {
                return null;
            }
        }
        else if (input.Length >= 6 && input[3] == ':')
        {
            // +HH:MM format
            if (!int.TryParse(input.AsSpan(1, 2), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out hours) ||
                !int.TryParse(input.AsSpan(4, 2), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out minutes))
            {
                return null;
            }

            // Check for optional seconds +HH:MM:SS
            if (input.Length >= 9 && input[6] == ':')
            {
                if (!int.TryParse(input.AsSpan(7, 2), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out seconds))
                {
                    return null;
                }
            }
        }
        else if (input.Length >= 5)
        {
            // +HHMM format
            if (!int.TryParse(input.AsSpan(1, 2), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out hours) ||
                !int.TryParse(input.AsSpan(3, 2), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out minutes))
            {
                return null;
            }
        }
        else
        {
            return null;
        }

        // Validate range
        if (hours < 0 || hours > 23 || minutes < 0 || minutes > 59 || seconds < 0 || seconds > 59)
            return null;

        var offset = new TimeSpan(hours, minutes, seconds);
        return isNegative ? -offset : offset;
    }

    private static BigInteger DateTimeToEpochNanoseconds(
        int year, int month, int day,
        int hour, int minute, int second,
        int millisecond, int microsecond, int nanosecond)
    {
        // Calculate days since Unix epoch
        var daysSinceEpoch = DaysSinceEpoch(year, month, day);

        // Calculate total nanoseconds
        BigInteger totalNs = daysSinceEpoch;
        totalNs *= 24L * 60 * 60 * NanosecondsPerSecond; // days to ns
        totalNs += (BigInteger) hour * 60 * 60 * NanosecondsPerSecond;
        totalNs += (BigInteger) minute * 60 * NanosecondsPerSecond;
        totalNs += (BigInteger) second * NanosecondsPerSecond;
        totalNs += (BigInteger) millisecond * NanosecondsPerMillisecond;
        totalNs += (BigInteger) microsecond * 1000;
        totalNs += nanosecond;

        return totalNs;
    }

    private static long Nanoseconds(TimeSpan offset) => offset.Ticks * NanosecondsPerTick;

    private static Dictionary<string, string> BuildWindowsToIanaDict()
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kvp in IanaToWindows)
        {
            if (ApproximatedByWindowsZone.Contains(kvp.Key))
            {
                continue;
            }

            // The first Area/Location name wins for each Windows ID, and a bare legacy name only where no city
            // follows it: FLE Standard Time is Europe/Helsinki, not EET, which tzdata 2024b made a Link to
            // Europe/Athens.
            if (!dict.TryGetValue(kvp.Value, out var named) || (!IsAreaLocation(named) && IsAreaLocation(kvp.Key)))
            {
                dict[kvp.Value] = kvp.Key;
            }
        }

        return dict;
    }

    private static bool IsAreaLocation(string ianaId) => ianaId.Contains('/');

    private static List<string> BuildAvailableTimeZones()
    {
        var zones = TimeZoneInfo.GetSystemTimeZones();
        var result = new HashSet<string>(StringComparer.Ordinal);

        foreach (var zone in zones)
        {
            if (!IsWindowsPlatform())
            {
                result.Add(zone.Id);
            }
            else
            {
                result.Add(TryGetIanaIdForWindowsId(zone.Id, out var iana) ? iana : zone.Id);
            }
        }

        result.Add("UTC");
        return result.OrderBy(x => x, StringComparer.Ordinal).ToList();
    }

    private static long DaysSinceEpoch(int year, int month, int day)
    {
        // Use the same algorithm as TemporalHelpers.IsoDateToDays for consistency
        return TemporalHelpers.IsoDateToDays(year, month, day);
    }

    /// <summary>
    /// Validates that a timezone identifier follows IANA naming conventions.
    /// Rejects Java/ICU-specific abbreviations like ACT, BST, JST that .NET may resolve.
    /// </summary>
    private static bool IsValidIanaIdentifier(string id)
    {
        // IDs containing '/' are Area/Location format, valid IANA as long as every component could be a TZDB
        // name at all. That second half is what keeps an identifier a script invented from reaching a system
        // lookup: it is answered from the string, and it only ever declines what the lookup would decline.
        if (id.Contains('/'))
        {
            return IsPlausibleIanaName(id);
        }

        // IDs containing digits with letters (like EST5EDT, CST6CDT) are IANA compound TZ names
        // Known single-word IANA identifiers (Zone and Link names from TZDB)
        return s_validSingleWordIanaIds.Contains(id);
    }

    // No TZDB name comes close; the longest the database has is America/Argentina/ComodRivadavia at 32, and
    // the posix/ and right/ prefixes .NET exposes on Unix add six. The bound exists so that hashing a
    // megabyte of script-supplied text is not the cost of asking whether it names a time zone.
    private const int MaxIanaIdentifierLength = 128;

    /// <summary>
    /// Whether <paramref name="id"/> has the shape of a TZDB Zone or Link name: '/'-separated components,
    /// each beginning with an ASCII letter and continuing with letters, digits, '.', '_', '+' or '-'.
    /// </summary>
    /// <remarks>
    /// Every name in the database fits -- <c>Etc/GMT+5</c>, <c>America/Port-au-Prince</c>,
    /// <c>America/Argentina/Buenos_Aires</c>, and the <c>posix/</c> and <c>right/</c> prefixes .NET exposes
    /// on Unix -- so declining anything else costs no identifier a system lookup could have resolved. That
    /// is what <c>EverySystemTimeZoneIdentifierSurvivesTheSyntacticScreen</c> pins, against whatever zones
    /// the machine running the tests happens to have.
    /// </remarks>
    internal static bool IsPlausibleIanaName(string id)
    {
        if (id.Length == 0 || id.Length > MaxIanaIdentifierLength)
        {
            return false;
        }

        var atComponentStart = true;
        for (var i = 0; i < id.Length; i++)
        {
            var c = id[i];

            if (atComponentStart)
            {
                if (!char.IsAsciiLetter(c))
                {
                    return false;
                }

                atComponentStart = false;
                continue;
            }

            if (c == '/')
            {
                atComponentStart = true;
                continue;
            }

            if (!char.IsAsciiLetterOrDigit(c) && c != '.' && c != '_' && c != '+' && c != '-')
            {
                return false;
            }
        }

        // a trailing '/' leaves an empty component
        return !atComponentStart;
    }

    private static readonly HashSet<string> s_validSingleWordIanaIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "CET", "CST6CDT", "EET", "EST", "EST5EDT", "HST",
        "MET", "MST", "MST7MDT", "PST8PDT", "WET",
        "GMT", "GMT0", "GMT+0", "GMT-0", "UTC", "UCT",
        "Universal", "Greenwich", "Zulu", "W-SU",
        "Cuba", "Egypt", "Eire", "GB", "GB-Eire",
        "Hongkong", "Iceland", "Iran", "Israel", "Jamaica",
        "Japan", "Kwajalein", "Libya", "NZ", "NZ-CHAT",
        "Navajo", "PRC", "Poland", "Portugal", "ROC", "ROK",
        "Singapore", "Turkey",
    };

    /// <summary>
    /// The date a rule's transition falls on in <paramref name="year"/> - its time of day is in the rule's offset - or
    /// <see langword="null"/> for a rule without daylight saving time, whose transitions may be left unset.
    /// </summary>
    private static DateTime? TransitionDay(TimeZoneInfo.TransitionTime transition, int year)
    {
        if (transition.Month is < 1 or > 12)
        {
            return null;
        }

        if (transition.IsFixedDateRule)
        {
            return new DateTime(year, transition.Month, System.Math.Min(transition.Day, DateTime.DaysInMonth(year, transition.Month)));
        }

        // Floating rule (e.g., "second Sunday of March"), week 5 being the last one in the month
        var firstDayOfMonth = new DateTime(year, transition.Month, 1);
        var day = 1 + ((int) transition.DayOfWeek - (int) firstDayOfMonth.DayOfWeek + 7) % 7 + (transition.Week - 1) * 7;
        while (day > DateTime.DaysInMonth(year, transition.Month))
        {
            day -= 7;
        }

        return new DateTime(year, transition.Month, day);
    }

    /// <summary>A zone as .NET has it.</summary>
    private sealed class SystemTimeZoneRules(TimeZoneInfo zone) : TimeZoneRules
    {
        internal TimeZoneInfo Zone { get; } = zone;

        internal override string Name
        {
            get
            {
                // On Windows, try to find IANA ID by reverse lookup via cached dictionary, and fall back to the Windows ID. Elsewhere
                // TimeZoneInfo.Id is already IANA.
                return IsWindowsPlatform() && WindowsToIana.TryGetValue(Zone.Id, out var ianaId) ? ianaId : Zone.Id;
            }
        }

        internal override long GetOffsetNanoseconds(BigInteger epochNanoseconds)
            => Nanoseconds(OffsetAt(Zone, OffsetTicks(epochNanoseconds)));

        internal override BigInteger[] GetPossibleInstants(BigInteger localNanoseconds)
        {
            var ticks = TemporalHelpers.FloorDivide(localNanoseconds, NanosecondsPerTick) + UnixEpochTicks;
            if (ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks)
            {
                // For years outside .NET's DateTime range, assume standard offset (no DST)
                return [localNanoseconds - Nanoseconds(Zone.BaseUtcOffset)];
            }

            var localDateTime = new DateTime((long) ticks, DateTimeKind.Unspecified);
            if (Zone.IsInvalidTime(localDateTime))
            {
                // During spring forward - gap, no valid instants
                return [];
            }

            if (!Zone.IsAmbiguousTime(localDateTime))
            {
                return [localNanoseconds - Nanoseconds(Zone.GetUtcOffset(localDateTime))];
            }

            // During fall back - ambiguous, two valid instants
            var offsets = Zone.GetAmbiguousTimeOffsets(localDateTime);
            var results = new BigInteger[offsets.Length];
            for (var i = 0; i < offsets.Length; i++)
            {
                results[i] = localNanoseconds - Nanoseconds(offsets[i]);
            }

            // Sort ascending (earliest epoch nanosecond first) per spec
            System.Array.Sort(results);
            return results;
        }

        internal override BigInteger? FindTransition(BigInteger epochNanoseconds, bool next)
            => DefaultTimeZoneProvider.FindTransition(Zone, epochNanoseconds, next);
    }
}
