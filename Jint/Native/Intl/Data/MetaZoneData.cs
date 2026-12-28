using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace Jint.Native.Intl.Data;

/// <summary>
/// Which of a locale's time zone names (<see cref="TimeZoneNames"/>) names a zone, looked up as ICU looks it up for
/// <c>Intl.DateTimeFormat</c>'s <c>timeZoneName</c>. The data, <c>MetaZoneData.Data.cs</c>, is CLDR's account of each
/// zone in no language - its metazone history, its country and whether its country or its city names its location, the
/// Windows zone it is in, and the aliases and Windows identifiers it is known by - generated with <c>TimeZoneNames.bin</c>
/// by <c>tools/cldr-dates</c>. The countries also answer <c>Intl.Locale.prototype.getTimeZones</c>.
/// </summary>
internal static partial class MetaZoneData
{
    // A name's place among a metazone's or zone's six: long standard, daylight and generic, then the short ones.
    private const int Daylight = 1;
    private const int Generic = 2;
    private const int Short = 3;

    /// <summary>A change of a zone's metazone, in effect from a Unix time on; a null metazone is a span with none.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct MetaZoneChange(long FromUnixSeconds, string? MetaZone);

    private sealed class Zone(string? country, bool namedByCountry, string? windowsZone, string? metaZone, MetaZoneChange[]? changes = null)
    {
        /// <summary>The zone's country, null for a zone of no country (<c>Etc/GMT+5</c>).</summary>
        public string? Country { get; } = country;

        /// <summary>
        /// Whether its generic location is its country's - the country's only zone or its primary one, "France Time" - rather
        /// than its exemplar city's, "Chihuahua Time".
        /// </summary>
        public bool NamedByCountry { get; } = namedByCountry;

        /// <summary>The Windows zone the zone is in, null for one CLDR puts in none (<c>Antarctica/Troll</c>).</summary>
        public string? WindowsZone { get; } = windowsZone;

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

    /// <summary>Every zone CLDR has, by its IANA name. Exists so a test can hold them against <see cref="TimeZoneData"/>.</summary>
    internal static IReadOnlyCollection<string> ZoneNames => Zones.Keys;

    /// <summary>
    /// The IANA names of the zones in <paramref name="country"/>, an uppercase region subtag, in no order. An alias is not
    /// listed: CLDR's for the United States include <c>EST5EDT</c>.
    /// </summary>
    internal static IEnumerable<string> GetZonesOfCountry(string country)
    {
        foreach (var zone in Zones)
        {
            if (string.Equals(zone.Value.Country, country, StringComparison.Ordinal))
            {
                yield return zone.Key;
            }
        }
    }

    /// <summary>
    /// The Windows zone CLDR puts the zone <paramref name="ianaName"/> in, for a system that has only those. Its rules are the
    /// zone's today; a Windows zone keeps one history for all its zones, so an old instant can have another offset. An alias
    /// is not looked up: CLDR lists names the tz database has dropped.
    /// </summary>
    internal static bool TryGetWindowsZone(string ianaName, [NotNullWhen(true)] out string? windowsId)
    {
        windowsId = Zones.TryGetValue(ianaName, out var zone) ? zone.WindowsZone : null;
        return windowsId is not null;
    }

    /// <summary>The IANA name CLDR gives the Windows zone <paramref name="windowsId"/>, whatever the country.</summary>
    internal static bool TryGetNameOfWindowsZone(string windowsId, [NotNullWhen(true)] out string? ianaName)
        => WindowsZones.TryGetValue(windowsId, out ianaName);

    /// <summary>
    /// The name of <paramref name="zoneId"/> at <paramref name="instant"/> (UTC) for <c>long</c> or <c>short</c>, in
    /// <paramref name="names"/>' locale: the zone's own, else its metazone's at the instant (ICU's
    /// <c>TimeZoneNames::getDisplayName</c>); null where the locale has none.
    /// </summary>
    internal static string? GetSpecificName(TimeZoneNames names, string zoneId, DateTime instant, bool daylight, bool longName)
        => Resolve(zoneId) is { } zone ? GetSpecificName(names, zone, Zones[zone].MetaZoneAt(instant), daylight, longName) : null;

    /// <summary>
    /// The name of <paramref name="zoneId"/> at <paramref name="instant"/> (UTC) for <c>longGeneric</c> or <c>shortGeneric</c>,
    /// in <paramref name="names"/>' locale, as ICU's <c>TimeZoneGenericNames</c> writes it: the zone's own generic name; else,
    /// for a zone with no daylight saving time around the instant, its standard name (Arizona's Mountain Standard Time); else
    /// its metazone's generic name; else, in English, its generic location name, the region format around its country or its
    /// city ("France Time", "Chihuahua Time"). Null where it has none of these.
    /// </summary>
    internal static string? GetGenericName(TimeZoneNames names, string zoneId, DateTime instant, bool longName, bool observesDaylightSavingTime)
    {
        if (Resolve(zoneId) is not { } zone)
        {
            return null;
        }

        var field = (longName ? 0 : Short) + Generic;
        if (names.ZoneName(zone, field) is { } own)
        {
            return own;
        }

        var entry = Zones[zone];
        if (entry.MetaZoneAt(instant) is { } metaZone)
        {
            // ICU discards a standard name equal to the generic one only to write the generic one.
            if (!observesDaylightSavingTime && GetSpecificName(names, zone, metaZone, daylight: false, longName) is { } standard)
            {
                return standard;
            }

            if (names.MetaZoneName(metaZone, field) is { } generic)
            {
                return generic;
            }
        }

        // A Windows zone spans countries, and so names no location. Only English carries the countries and cities
        // (TimeZoneNameData), so another locale writes the offset, ICU's last resort, where ICU writes the location.
        if (entry.Country is not { } country || WindowsZones.ContainsKey(zoneId))
        {
            return null;
        }

        var place = entry.NamedByCountry ? names.Territory(country) : names.ExemplarCity(zone);
        return place is null ? null : names.RegionFormat.Replace("{0}", place);
    }

    private static string? GetSpecificName(TimeZoneNames names, string zone, string? metaZone, bool daylight, bool longName)
    {
        var field = (longName ? 0 : Short) + (daylight ? Daylight : 0);
        return names.ZoneName(zone, field) ?? (metaZone is null ? null : names.MetaZoneName(metaZone, field));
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
}
