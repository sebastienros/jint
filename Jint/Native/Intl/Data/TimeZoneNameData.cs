using Jint.Runtime;

namespace Jint.Native.Intl.Data;

/// <summary>
/// CLDR's time zone names for every locale <see cref="DateTimePatternData"/> carries, read from the embedded
/// <c>TimeZoneNames.bin</c>: the offset and region formats and each metazone's and each named zone's long and short names,
/// and English's exemplar cities and countries a zone's generic location name names - what an <c>Intl.DateTimeFormat</c>
/// writes a <c>timeZoneName</c> with in its locale (<see cref="MetaZoneData"/> says which of them names a zone). The
/// resource is read by <see cref="LocaleSlotData{TView}"/>; a block is inflated the first time a zone is named in its language.
/// </summary>
internal sealed partial class TimeZoneNameData
{
    private const string ResourceName = "Jint.Native.Intl.Data.TimeZoneNames.bin";

    internal static readonly TimeZoneNameData Shared = new(OpenEmbeddedResource, DateTimePatternData.Shared);

    private readonly LocaleSlotData<TimeZoneNames> _data;

    /// <param name="openResource">Opens a seekable stream over the resource; called once for the index and once per block inflated.</param>
    /// <param name="patterns">The date and time data whose locales and parents this data follows.</param>
    internal TimeZoneNameData(Func<Stream> openResource, DateTimePatternData patterns)
    {
        _data = new LocaleSlotData<TimeZoneNames>("time zone name", nameof(TimeZoneNameData), "JTZN", openResource, patterns, CldrVersion, SlotCount, LocaleCount, static slotNames =>
        {
            var layout = new Layout(slotNames);
            return slots => new TimeZoneNames(layout, slots);
        });
    }

    /// <summary>
    /// The names of the CLDR locale that serves the BCP 47 tag <paramref name="locale"/> (<see cref="DateTimePatternData.ResolveLocale"/>).
    /// </summary>
    internal TimeZoneNames GetNames(string locale) => _data.GetView(locale);

    private static Stream OpenEmbeddedResource()
    {
        // As DateTimePatternData's: a constant name on the declaring type's own assembly, which trimming and Native AOT keep.
        return typeof(TimeZoneNameData).Assembly.GetManifestResourceStream(ResourceName)
               ?? throw new InvalidOperationException("Could not load the embedded Intl time zone name data.");
    }

    /// <summary>
    /// Where each name lives among a locale's slots, from the slot names the index carries: the three formats first, then
    /// <c>metazone/&lt;id&gt;/&lt;width&gt;/&lt;kind&gt;</c> and <c>zone/&lt;id&gt;/&lt;width&gt;/&lt;kind&gt;</c> in
    /// <see cref="TimeZoneNames"/>' field order, <c>zone/&lt;id&gt;/exemplarCity</c> and <c>territory/&lt;code&gt;</c>.
    /// </summary>
    internal sealed class Layout
    {
        private static readonly string[] Fields = ["long/standard", "long/daylight", "long/generic", "short/standard", "short/daylight", "short/generic"];

        internal Layout(string[] slotNames)
        {
            SlotCount = slotNames.Length;
            var ok = slotNames.Length >= 3
                     && string.Equals(slotNames[0], "hourFormat", StringComparison.Ordinal)
                     && string.Equals(slotNames[1], "gmtFormat", StringComparison.Ordinal)
                     && string.Equals(slotNames[2], "regionFormat", StringComparison.Ordinal);
            var i = 3;
            while (ok && i < slotNames.Length)
            {
                var name = slotNames[i];
                if (name.StartsWith("territory/", StringComparison.Ordinal))
                {
                    Territories.Add(name.Substring("territory/".Length), i++);
                }
                else if (name.StartsWith("zone/", StringComparison.Ordinal) && name.EndsWith("/exemplarCity", StringComparison.Ordinal))
                {
                    Cities.Add(name.Substring("zone/".Length, name.Length - "zone/".Length - "/exemplarCity".Length), i++);
                }
                else if (TryReadNames(slotNames, i, "metazone/", out var id))
                {
                    MetaZones.Add(id, i);
                    i += Fields.Length;
                }
                else if (TryReadNames(slotNames, i, "zone/", out id))
                {
                    Zones.Add(id, i);
                    i += Fields.Length;
                }
                else
                {
                    ok = false;
                }
            }

            if (!ok)
            {
                Throw.InvalidOperationException("The embedded time zone name data has a layout TimeZoneNameData does not read; update both together.");
            }
        }

        internal int SlotCount { get; }

        /// <summary>The first of each metazone's six name slots.</summary>
        internal Dictionary<string, int> MetaZones { get; } = new(StringComparer.Ordinal);

        /// <summary>The first of each named zone's six name slots, by its IANA name.</summary>
        internal Dictionary<string, int> Zones { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The exemplar city slot of each zone its city names, by its IANA name.</summary>
        internal Dictionary<string, int> Cities { get; } = new(StringComparer.OrdinalIgnoreCase);

        internal Dictionary<string, int> Territories { get; } = new(StringComparer.Ordinal);

        /// <summary>Whether the six slots from <paramref name="start"/> are one metazone's or zone's names, in field order.</summary>
        private static bool TryReadNames(string[] slotNames, int start, string prefix, out string id)
        {
            id = "";
            var first = slotNames[start];
            if (!first.StartsWith(prefix, StringComparison.Ordinal) || !first.EndsWith("/" + Fields[0], StringComparison.Ordinal) || start + Fields.Length > slotNames.Length)
            {
                return false;
            }

            id = first.Substring(prefix.Length, first.Length - prefix.Length - Fields[0].Length - 1);
            for (var f = 1; f < Fields.Length; f++)
            {
                if (!string.Equals(slotNames[start + f], prefix + id + "/" + Fields[f], StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }
    }
}

/// <summary>
/// One locale's time zone names, resolved through its CLDR parents: what <see cref="MetaZoneData"/> names a zone with in it.
/// An empty slot is a name the locale does not have.
/// </summary>
internal sealed class TimeZoneNames
{
    private readonly TimeZoneNameData.Layout _layout;

    internal TimeZoneNames(TimeZoneNameData.Layout layout, string[] slots)
    {
        _layout = layout;
        Slots = slots;
    }

    private string[] Slots { get; }

    /// <summary>The offset format, a positive and a negative pattern separated by <c>;</c>: <c>+HH:mm;-HH:mm</c>.</summary>
    internal string HourFormat => Slots[0];

    /// <summary>The localized GMT format around an offset: <c>GMT{0}</c>, <c>UTC{0}</c>.</summary>
    internal string GmtFormat => Slots[1];

    /// <summary>The generic location format around a country or a city: <c>{0} Time</c>, <c>{0} (Ortszeit)</c>.</summary>
    internal string RegionFormat => Slots[2];

    /// <summary>
    /// A metazone's name: <paramref name="field"/> is 0, 1 and 2 for the long standard, daylight and generic names, and 3,
    /// 4 and 5 for the short ones.
    /// </summary>
    internal string? MetaZoneName(string metaZone, int field) => Name(_layout.MetaZones, metaZone, field);

    /// <summary>A zone's own name, which wins over its metazone's; <paramref name="field"/> as <see cref="MetaZoneName"/>'s.</summary>
    internal string? ZoneName(string zone, int field) => Name(_layout.Zones, zone, field);

    /// <summary>
    /// The exemplar city of a zone its city names, in English (ICU's default included); null in every other locale, which the
    /// resource carries no cities for.
    /// </summary>
    internal string? ExemplarCity(string zone) => _layout.Cities.TryGetValue(zone, out var slot) && Slots[slot].Length > 0 ? Slots[slot] : null;

    /// <summary>A country's name in English; null in every other locale, which the resource carries no countries for.</summary>
    internal string? Territory(string code) => _layout.Territories.TryGetValue(code, out var slot) && Slots[slot].Length > 0 ? Slots[slot] : null;

    private string? Name(Dictionary<string, int> table, string id, int field)
        => table.TryGetValue(id, out var first) && Slots[first + field].Length > 0 ? Slots[first + field] : null;
}
