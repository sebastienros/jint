using System.Runtime.InteropServices;

namespace Jint.Native.Intl.Data;

/// <summary>
/// CLDR's English time zone names - en's, which en-US is - looked up as ICU looks them up for <c>Intl.DateTimeFormat</c>'s
/// <c>timeZoneName</c>. The data is <c>MetaZoneData.Data.cs</c>, generated from CLDR by
/// <c>tools/cldr-metazones/generate.py</c> (run from the repository root; <c>--check</c> verifies the committed file
/// instead): every CLDR zone with its metazone history and generic location name, the names of each metazone and of the
/// zones CLDR names themselves, and the aliases and Windows identifiers each zone is known by.
/// </summary>
internal static partial class MetaZoneData
{
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct MetaZoneNames(
        string? LongStandard,
        string? LongDaylight,
        string? LongGeneric,
        string? ShortStandard,
        string? ShortDaylight,
        string? ShortGeneric);

    /// <summary>A change of a zone's metazone, in effect from a Unix time on; a null metazone is a span with none.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct MetaZoneChange(long FromUnixSeconds, string? MetaZone);

    private sealed class Zone(string? location, string? metaZone, MetaZoneChange[]? changes = null)
    {
        /// <summary>The generic location name: "France Time", "Almaty Time"; null for a zone of no country.</summary>
        public string? Location { get; } = location;

        /// <summary>
        /// The metazone in use at <paramref name="instant"/> (UTC), which names it: America/Chihuahua was Mexican Pacific
        /// Time until 30 October 2022 (ICU's <c>TimeZoneNames::getMetaZoneID</c>).
        /// </summary>
        public string? MetaZoneAt(DateTime instant)
        {
            if (changes is null)
            {
                return metaZone;
            }

            var unixSeconds = (instant.Ticks - Date.DateConstructor.Epoch.Ticks) / TimeSpan.TicksPerSecond;
            var current = metaZone;
            foreach (var change in changes)
            {
                if (unixSeconds < change.FromUnixSeconds)
                {
                    break;
                }

                current = change.MetaZone;
            }

            return current;
        }
    }

    /// <summary>
    /// Whether CLDR knows <paramref name="zoneId"/> - a zone, a name CLDR or IANA gives one, or a Windows zone identifier - so a
    /// name it lacks is written in CLDR's GMT format, as ICU writes it, rather than taken from the system.
    /// </summary>
    internal static bool IsKnown(string zoneId) => Resolve(zoneId) is not null;

    /// <summary>
    /// The name of <paramref name="zoneId"/> at <paramref name="instant"/> (UTC) for <c>long</c> or <c>short</c>: the zone's
    /// own, else its metazone's at the instant (ICU's <c>TimeZoneNames::getDisplayName</c>); null where CLDR has none.
    /// </summary>
    internal static string? GetSpecificName(string zoneId, DateTime instant, bool daylight, bool longName)
        => Resolve(zoneId) is { } zone ? GetSpecificName(zone, Zones[zone].MetaZoneAt(instant), daylight, longName) : null;

    /// <summary>
    /// The name of <paramref name="zoneId"/> at <paramref name="instant"/> (UTC) for <c>longGeneric</c> or <c>shortGeneric</c>,
    /// as ICU's <c>TimeZoneGenericNames</c> writes it: the zone's own generic name; else, for a zone with no daylight saving
    /// time around the instant, its standard name (Arizona's Mountain Standard Time); else its metazone's generic name; else
    /// its generic location name ("France Time"). Null where CLDR has none of these.
    /// </summary>
    internal static string? GetGenericName(string zoneId, DateTime instant, bool longName, bool observesDaylightSavingTime)
    {
        if (Resolve(zoneId) is not { } zone)
        {
            return null;
        }

        if (ZoneNames.TryGetValue(zone, out var own) && (longName ? own.LongGeneric : own.ShortGeneric) is { } ownName)
        {
            return ownName;
        }

        var entry = Zones[zone];
        if (entry.MetaZoneAt(instant) is { } metaZone)
        {
            // ICU discards a standard name equal to the generic one only to write the generic one.
            if (!observesDaylightSavingTime && GetSpecificName(zone, metaZone, daylight: false, longName) is { } standard)
            {
                return standard;
            }

            if (MetaZoneNamesById.TryGetValue(metaZone, out var names) && (longName ? names.LongGeneric : names.ShortGeneric) is { } generic)
            {
                return generic;
            }
        }

        // A Windows zone spans countries, and so names no location.
        return WindowsZones.ContainsKey(zoneId) ? null : entry.Location;
    }

    private static string? GetSpecificName(string zone, string? metaZone, bool daylight, bool longName)
    {
        if (ZoneNames.TryGetValue(zone, out var own) && Pick(in own, daylight, longName) is { } ownName)
        {
            return ownName;
        }

        return metaZone is not null && MetaZoneNamesById.TryGetValue(metaZone, out var names) ? Pick(in names, daylight, longName) : null;
    }

    /// <summary>
    /// The zone <paramref name="zoneId"/> names, by its key in <see cref="Zones"/>: itself, an alias CLDR lists, a Windows
    /// identifier, or an IANA Link to a zone CLDR has (one newer than CLDR's data). A name CLDR lists is its own zone's, so
    /// Europe/Zagreb is Croatia's, not Belgrade's, as ECMA-402 formats in the zone named.
    /// </summary>
    private static string? Resolve(string zoneId)
    {
        if (Zones.ContainsKey(zoneId))
        {
            return zoneId;
        }

        if (Aliases.TryGetValue(zoneId, out var zone) || WindowsZones.TryGetValue(zoneId, out zone))
        {
            return zone;
        }

        return TimeZoneData.TryGetLinkTarget(zoneId, out zone) && Zones.ContainsKey(zone) ? zone : null;
    }

    private static string? Pick(in MetaZoneNames names, bool daylight, bool longName)
    {
        if (daylight)
        {
            return longName ? names.LongDaylight : names.ShortDaylight;
        }

        return longName ? names.LongStandard : names.ShortStandard;
    }
}
