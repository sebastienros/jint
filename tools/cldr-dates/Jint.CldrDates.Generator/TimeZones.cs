using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace Jint.CldrDates.Generator;

/// <summary>A change of a zone's metazone, in effect from a Unix time on (null: from the start); a null metazone is a span with none.</summary>
internal sealed record MetaZoneChange(long? FromUnixSeconds, string? MetaZone);

/// <summary>
/// One CLDR zone. <paramref name="Country"/> is its territory, null for a zone of no country (<c>Etc/GMT+5</c>), and
/// <paramref name="NamedByCountry"/> whether its generic location is its country's - the country's only zone, or its
/// primary one - rather than its exemplar city's.
/// </summary>
internal sealed record ZoneEntry(string Iana, string CldrId, string? Country, bool NamedByCountry, List<MetaZoneChange> MetaZones);

/// <summary>
/// What CLDR says a time zone is, in no language: every zone, by its IANA name, with its aliases, its metazone history,
/// its country and whether its country or its city names its location, and the Windows zone identifiers. Read from
/// <c>cldr-common</c>'s XML, which cldr-json splits over packages this generator does not otherwise need.
/// </summary>
internal sealed class ZoneTable
{
    internal const string Bcp47TimeZones = "common/bcp47/timezone.xml";
    internal const string MetaZones = "common/supplemental/metaZones.xml";
    internal const string WindowsZones = "common/supplemental/windowsZones.xml";

    private ZoneTable(List<ZoneEntry> zones, SortedDictionary<string, string> aliases, SortedDictionary<string, string> windowsZoneIds)
    {
        Zones = zones;
        Aliases = aliases;
        WindowsZoneIds = windowsZoneIds;
    }

    /// <summary>Every CLDR zone but <c>Etc/Unknown</c>, ordered by its IANA name.</summary>
    internal List<ZoneEntry> Zones { get; }

    /// <summary>
    /// Every other name CLDR gives a zone - its former names, and its CLDR identifier where that is not its IANA name - by
    /// the zone's IANA name.
    /// </summary>
    internal SortedDictionary<string, string> Aliases { get; }

    /// <summary>Each Windows zone identifier by the IANA name of the zone its territory 001 row names.</summary>
    internal SortedDictionary<string, string> WindowsZoneIds { get; }

    internal static ZoneTable Read(Inputs inputs, IReadOnlySet<string> territories)
    {
        var problems = new List<string>();

        // The zones: each BCP 47 type's first alias is CLDR's identifier, its iana attribute the IANA name it has now.
        var types = inputs.ZoneXml[Bcp47TimeZones].Descendants("key").Single(k => (string?) k.Attribute("name") == "tz").Elements("type").ToList();
        var byName = types.ToDictionary(t => (string) t.Attribute("name")!, StringComparer.Ordinal);
        var cldrToIana = new Dictionary<string, string>(StringComparer.Ordinal);
        var bcp47Country = new Dictionary<string, string>(StringComparer.Ordinal);
        var aliasToCldr = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var type in types)
        {
            var name = (string) type.Attribute("name")!;
            if (string.Equals(name, "unk", StringComparison.Ordinal) || (string?) type.Attribute("alias") is not { } alias)
            {
                continue;
            }

            var names = alias.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if ((string?) type.Attribute("deprecated") == "true")
            {
                if ((string?) type.Attribute("preferred") is { } preferred
                    && byName.TryGetValue(preferred, out var target)
                    && (string?) target.Attribute("alias") is { } targetAlias)
                {
                    var canonical = targetAlias.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
                    foreach (var other in names)
                    {
                        aliasToCldr[other] = canonical;
                    }
                }

                continue;
            }

            cldrToIana[names[0]] = (string?) type.Attribute("iana") ?? names[0];
            bcp47Country[names[0]] = name[..2].ToUpperInvariant();
            foreach (var other in names.Skip(1))
            {
                aliasToCldr[other] = names[0];
            }
        }

        // Metazone history, as half-open spans from one change to the next, a null metazone where none applies.
        var meta = inputs.ZoneXml[MetaZones].Root!;
        var history = new Dictionary<string, List<MetaZoneChange>>(StringComparer.Ordinal);
        foreach (var zone in meta.Element("metaZones")!.Element("metazoneInfo")!.Elements("timezone"))
        {
            var spans = new List<(long? Start, string? MetaZone, long? End)>();
            foreach (var use in zone.Elements("usesMetazone"))
            {
                long? start = (string?) use.Attribute("from") is { } from ? EpochSeconds(from) : null;
                if (spans.Count > 0 && start != spans[^1].End)
                {
                    spans.Add((spans[^1].End, null, start));
                }
                else if (spans.Count == 0 && start is not null)
                {
                    spans.Add((null, null, start));
                }

                spans.Add((start, (string) use.Attribute("mzone")!, (string?) use.Attribute("to") is { } to ? EpochSeconds(to) : null));
            }

            if (spans[^1].End is not null)
            {
                spans.Add((spans[^1].End, null, null));
            }

            var id = (string) zone.Attribute("type")!;
            if (!cldrToIana.ContainsKey(id))
            {
                problems.Add($"metaZones.xml names {id}, which timezone.xml does not have as a zone");
            }

            history[id] = spans.Select(s => new MetaZoneChange(s.Start, s.MetaZone)).ToList();
        }

        var primaryZones = meta.Element("primaryZones")!.Elements("primaryZone").ToDictionary(p => (string) p.Attribute("iso3166")!, p => p.Value, StringComparer.Ordinal);

        // Countries: windowsZones.xml's territory, else the BCP 47 identifier's region.
        var country = new Dictionary<string, string>(StringComparer.Ordinal);
        var windowsZoneIds = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in inputs.ZoneXml[WindowsZones].Descendants("mapZone"))
        {
            var zones = ((string) row.Attribute("type")!).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var territory = (string) row.Attribute("territory")!;
            if (string.Equals(territory, "001", StringComparison.Ordinal))
            {
                windowsZoneIds[(string) row.Attribute("other")!] = zones[0];
            }
            else if (!string.Equals(territory, "ZZ", StringComparison.Ordinal))
            {
                foreach (var zone in zones)
                {
                    country[zone] = territory;
                }
            }
        }

        foreach (var zone in cldrToIana.Keys)
        {
            if (!country.ContainsKey(zone) && !zone.StartsWith("Etc/", StringComparison.Ordinal) && territories.Contains(bcp47Country[zone]))
            {
                country[zone] = bcp47Country[zone];
            }
        }

        foreach (var (zone, region) in country)
        {
            if (!cldrToIana.ContainsKey(zone))
            {
                problems.Add($"windowsZones.xml names {zone}, which timezone.xml does not have as a zone");
            }
            else if (!territories.Contains(region))
            {
                problems.Add($"{zone}: en has no name for its territory {region}");
            }
        }

        foreach (var (windowsId, zone) in windowsZoneIds.ToList())
        {
            if (!cldrToIana.TryGetValue(zone, out var iana))
            {
                problems.Add($"Windows zone {windowsId} maps to {zone}, which timezone.xml does not have as a zone");
                continue;
            }

            windowsZoneIds[windowsId] = iana;
        }

        if (problems.Count > 0)
        {
            throw new InvalidDataException("the time zone data is not what the generator reads:\n  " + string.Join("\n  ", problems));
        }

        var zonesIn = country.Values.CountBy(r => r).ToDictionary(StringComparer.Ordinal);
        var entries = cldrToIana
            .Select(pair => new ZoneEntry(
                pair.Value,
                pair.Key,
                country.GetValueOrDefault(pair.Key),
                country.TryGetValue(pair.Key, out var region) && (zonesIn[region] == 1 || string.Equals(primaryZones.GetValueOrDefault(region), pair.Key, StringComparison.Ordinal)),
                history.GetValueOrDefault(pair.Key) ?? [new MetaZoneChange(null, null)]))
            .OrderBy(e => e.Iana, StringComparer.Ordinal)
            .ToList();

        var aliases = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, target) in aliasToCldr)
        {
            var iana = cldrToIana[target];
            if (!string.Equals(name, iana, StringComparison.OrdinalIgnoreCase))
            {
                aliases[name] = iana;
            }
        }

        foreach (var (cldrId, iana) in cldrToIana)
        {
            if (!string.Equals(cldrId, iana, StringComparison.Ordinal))
            {
                aliases[cldrId] = iana;
            }
        }

        return new ZoneTable(entries, aliases, windowsZoneIds);
    }

    private static long EpochSeconds(string text)
    {
        var moment = DateTime.ParseExact(text, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
        return (long) (moment - DateTime.UnixEpoch).TotalSeconds;
    }

    /// <summary>
    /// <c>MetaZoneData.Data.cs</c>: the zones, their aliases and the Windows zone identifiers, which no locale changes.
    /// </summary>
    internal string EmitCode(Pin pin)
    {
        var builder = new StringBuilder();
        builder.Append(CultureInfo.InvariantCulture, $$"""
            // Generated from CLDR {{pin.CldrVersion}} (https://github.com/unicode-org/cldr/releases/tag/{{pin.CldrReleaseTag}}) by tools/cldr-dates;
            // do not edit. From {{pin.CldrCommon.FileName}} (SHA-256 {{pin.CldrCommon.Sha256}}): {{Bcp47TimeZones}},
            // {{MetaZones}} and {{WindowsZones}}. tools/cldr-dates/README.md says what is read from each.
            // Unicode License v3 (CREDITS.txt). The data is CLDR's own: update it from a later release, not entry by entry.

            namespace Jint.Native.Intl.Data;

            internal static partial class MetaZoneData
            {
                internal const string CldrVersion = "{{pin.CldrVersion}}";

                // Each CLDR zone by its IANA name: its country, whether its country or its city names its location, then its metazone
                // history - the metazone in use until the first change, and each change as the Unix time it takes effect from (null:
                // no metazone).
                private static readonly Dictionary<string, Zone> Zones = new({{Zones.Count}}, StringComparer.OrdinalIgnoreCase)
                {

            """);
        foreach (var zone in Zones)
        {
            builder.Append("        [").Append(Literal(zone.Iana)).Append("] = new(").Append(Literal(zone.Country)).Append(", ")
                .Append(zone.NamedByCountry ? "true" : "false").Append(", ").Append(Literal(zone.MetaZones[0].MetaZone));
            if (zone.MetaZones.Count > 1)
            {
                builder.Append(", [").AppendJoin(", ", zone.MetaZones.Skip(1).Select(c => $"new({c.FromUnixSeconds!.Value.ToString(CultureInfo.InvariantCulture)}, {Literal(c.MetaZone)})")).Append(']');
            }

            builder.Append("),\n");
        }

        builder.Append(CultureInfo.InvariantCulture, $$"""
                };

                // Every other name CLDR gives a zone - its former names, and its CLDR identifier where that is not its IANA name - by
                // that zone's IANA name.
                private static readonly Dictionary<string, string> Aliases = new({{Aliases.Count}}, StringComparer.OrdinalIgnoreCase)
                {

            """);
        foreach (var (name, iana) in Aliases)
        {
            builder.Append("        [").Append(Literal(name)).Append("] = ").Append(Literal(iana)).Append(",\n");
        }

        builder.Append(CultureInfo.InvariantCulture, $$"""
                };

                // Each Windows zone identifier by the IANA name of the zone its territory 001 row names.
                private static readonly Dictionary<string, string> WindowsZones = new({{WindowsZoneIds.Count}}, StringComparer.OrdinalIgnoreCase)
                {

            """);
        foreach (var (name, iana) in WindowsZoneIds)
        {
            builder.Append("        [").Append(Literal(name)).Append("] = ").Append(Literal(iana)).Append(",\n");
        }

        builder.Append("    };\n}\n");

        // The raw strings above have the line endings this file was checked out with.
        return builder.ToString().ReplaceLineEndings("\n");
    }

    private static string Literal(string? value)
        => value is null ? "null" : "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
}

/// <summary>
/// Every locale's time zone names, as the slots of <c>TimeZoneNames.bin</c>: what an <c>Intl.DateTimeFormat</c> names a
/// zone with in its locale, read from cldr-json's resolved <c>timeZoneNames.json</c> and <c>territories.json</c>.
/// </summary>
internal sealed class TimeZoneNameSlots
{
    /// <summary>A name's six forms, in the order of each metazone's and zone's slots.</summary>
    internal static readonly (string Width, string Kind)[] NameFields =
    [
        ("long", "standard"), ("long", "daylight"), ("long", "generic"),
        ("short", "standard"), ("short", "daylight"), ("short", "generic"),
    ];

    internal static readonly string[] Formats = ["hourFormat", "gmtFormat", "regionFormat"];

    private TimeZoneNameSlots(string[] slotNames, Dictionary<string, string[]> values)
    {
        SlotNames = slotNames;
        Values = values;
    }

    /// <summary>
    /// The slots: the three formats; each metazone's six names; the six names of each zone CLDR names itself; the exemplar
    /// city of each zone its city names; the name of each country that names a zone's location.
    /// </summary>
    internal string[] SlotNames { get; }

    /// <summary>Each locale's value of each slot, resolved through its parents; empty where the locale has none.</summary>
    internal Dictionary<string, string[]> Values { get; }

    internal static TimeZoneNameSlots ExtractAll(Inputs inputs, List<string> ids, ZoneTable zones)
    {
        var problems = new List<string>();
        var byCldrId = zones.Zones.ToDictionary(z => z.CldrId, StringComparer.Ordinal);
        var byIana = zones.Zones.ToDictionary(z => z.Iana, StringComparer.Ordinal);
        var cityZones = zones.Zones.Where(z => z.Country is not null && !z.NamedByCountry).Select(z => z.Iana).ToList();
        var cityZoneSet = cityZones.ToHashSet(StringComparer.Ordinal);
        var countries = zones.Zones.Where(z => z.Country is not null && z.NamedByCountry).Select(z => z.Country!).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

        var raw = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            var own = new Dictionary<string, string>(StringComparer.Ordinal);
            using (var document = JsonDocument.Parse(inputs.DatesFiles[$"package/main/{id}/timeZoneNames.json"]))
            {
                var names = document.RootElement.GetProperty("main").GetProperty(id).GetProperty("dates").GetProperty("timeZoneNames");
                foreach (var format in Formats)
                {
                    own[format] = names.GetProperty(format).GetString()!;
                }

                if (names.TryGetProperty("metazone", out var metazones))
                {
                    foreach (var metazone in metazones.EnumerateObject())
                    {
                        AddNames(own, "metazone/" + metazone.Name, metazone.Value);
                    }
                }

                if (names.TryGetProperty("zone", out var zoneTree))
                {
                    WalkZones(zoneTree, "", (cldrId, zone) =>
                    {
                        if (string.Equals(cldrId, "Etc/Unknown", StringComparison.Ordinal))
                        {
                            return;
                        }

                        if (!byCldrId.TryGetValue(cldrId, out var entry) && !(zones.Aliases.TryGetValue(cldrId, out var iana) && byIana.TryGetValue(iana, out entry)))
                        {
                            problems.Add($"{id}: timeZoneNames.json names {cldrId}, which is no CLDR zone");
                            return;
                        }

                        AddNames(own, "zone/" + entry.Iana, zone);
                        if (cityZoneSet.Contains(entry.Iana) && zone.TryGetProperty("exemplarCity", out var city))
                        {
                            own["zone/" + entry.Iana + "/exemplarCity"] = city.GetString()!;
                        }
                    });
                }
            }

            if (inputs.LocaleNameFiles.TryGetValue($"package/main/{id}/territories.json", out var territoriesFile))
            {
                using var document = JsonDocument.Parse(territoriesFile);
                var territories = document.RootElement.GetProperty("main").GetProperty(id).GetProperty("localeDisplayNames").GetProperty("territories");
                foreach (var code in countries)
                {
                    if (territories.TryGetProperty(code, out var name))
                    {
                        own["territory/" + code] = name.GetString()!;
                    }
                }
            }

            raw.Add(id, own);
        }

        if (problems.Count > 0)
        {
            throw new InvalidDataException("the time zone names are not what the generator reads:\n  " + string.Join("\n  ", problems));
        }

        var slotNames = new List<string>(Formats);
        foreach (var metazone in raw.Values.SelectMany(v => v.Keys).Where(k => k.StartsWith("metazone/", StringComparison.Ordinal)).Select(k => k.Split('/')[1]).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            slotNames.AddRange(NameFields.Select(f => $"metazone/{metazone}/{f.Width}/{f.Kind}"));
        }

        foreach (var zone in raw.Values.SelectMany(v => v.Keys).Where(k => k.StartsWith("zone/", StringComparison.Ordinal) && !k.EndsWith("/exemplarCity", StringComparison.Ordinal)).Select(ZoneOf).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            slotNames.AddRange(NameFields.Select(f => $"zone/{zone}/{f.Width}/{f.Kind}"));
        }

        slotNames.AddRange(cityZones.Select(z => $"zone/{z}/exemplarCity"));
        slotNames.AddRange(countries.Select(c => "territory/" + c));

        // A zone a locale gives no exemplar city is named by the last part of its CLDR identifier, as ICU names it
        // (TimeZoneNamesImpl::getDefaultExemplarLocationName).
        var defaultCities = zones.Zones.Where(z => cityZoneSet.Contains(z.Iana)).ToDictionary(z => $"zone/{z.Iana}/exemplarCity", z => z.CldrId[(z.CldrId.LastIndexOf('/') + 1)..].Replace('_', ' '), StringComparer.Ordinal);
        var values = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var (id, own) in raw)
        {
            // The countries and cities a generic location names are English's alone: every locale's would be half the
            // resource (tools/cldr-dates/README.md), for the generic styles' last resort.
            var english = string.Equals(PatternFile.LanguageOf(id), "en", StringComparison.Ordinal);
            var slots = new string[slotNames.Count];
            for (var i = 0; i < slots.Length; i++)
            {
                slots[i] = IsLocation(slotNames[i]) && !english
                    ? ""
                    : own.GetValueOrDefault(slotNames[i]) ?? defaultCities.GetValueOrDefault(slotNames[i]) ?? "";
            }

            values.Add(id, slots);
        }

        return new TimeZoneNameSlots([.. slotNames], values);

        static string ZoneOf(string key) => key["zone/".Length..key.LastIndexOf('/', key.LastIndexOf('/') - 1)];

        static bool IsLocation(string slot) => slot.StartsWith("territory/", StringComparison.Ordinal) || slot.EndsWith("/exemplarCity", StringComparison.Ordinal);
    }

    private static void AddNames(Dictionary<string, string> own, string prefix, JsonElement node)
    {
        foreach (var (width, kind) in NameFields)
        {
            if (node.TryGetProperty(width, out var forms) && forms.TryGetProperty(kind, out var name))
            {
                own[$"{prefix}/{width}/{kind}"] = name.GetString()!;
            }
        }
    }

    private static void WalkZones(JsonElement node, string path, Action<string, JsonElement> zone)
    {
        foreach (var property in node.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var id = path + property.Name;
            if (property.Value.TryGetProperty("exemplarCity", out _) || property.Value.TryGetProperty("long", out _) || property.Value.TryGetProperty("short", out _) || property.Value.TryGetProperty("_type", out _))
            {
                zone(id, property.Value);
            }
            else
            {
                WalkZones(property.Value, id + "/", zone);
            }
        }
    }
}

/// <summary>
/// Writes and reads <c>TimeZoneNames.bin</c>, every locale's time zone names. The layout is described in
/// <c>tools/cldr-dates/README.md</c>.
/// </summary>
/// <remarks>
/// Like <c>DateTimeCalendarPatterns.bin</c>, it follows <c>DateTimePatterns.bin</c>'s language blocks, locales and parents
/// without repeating them, so a process inflates a language's names only when it first names a zone in it.
/// </remarks>
internal static class TimeZoneNameFile
{
    internal const byte FormatVersion = 1;

    internal static ReadOnlySpan<byte> Magic => "JTZN"u8;

    internal static PatternFileResult Write(string cldrVersion, TimeZoneNameSlots data, ParentLocales parents)
    {
        using var payload = new MemoryStream();
        using var blockArea = new MemoryStream();
        var blocks = new List<PatternBlock>();
        foreach (var group in data.Values.Keys.GroupBy(PatternFile.LanguageOf).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            using var raw = new MemoryStream();
            var ids = group.Order(StringComparer.Ordinal).ToList();
            foreach (var id in ids)
            {
                WriteRecord(raw, data.Values[id], parents.ParentOf(id) is { } parent ? data.Values[parent] : null);
            }

            var rawBytes = raw.ToArray();
            var compressed = PatternFile.Deflate(rawBytes);
            blocks.Add(new PatternBlock(group.Key, (int) blockArea.Length, compressed.Length, rawBytes.Length, ids));
            blockArea.Write(compressed);
            payload.Write(rawBytes);
        }

        using var index = new MemoryStream();
        PatternFile.WriteString(index, cldrVersion);
        PatternFile.WriteVarint(index, data.SlotNames.Length);
        foreach (var name in data.SlotNames)
        {
            PatternFile.WriteString(index, name);
        }

        PatternFile.WriteVarint(index, blocks.Count);
        foreach (var block in blocks)
        {
            PatternFile.WriteString(index, block.Language);
            PatternFile.WriteVarint(index, block.Offset);
            PatternFile.WriteVarint(index, block.CompressedLength);
            PatternFile.WriteVarint(index, block.RawLength);
            PatternFile.WriteVarint(index, block.Locales.Count);
        }

        var indexRaw = index.ToArray();
        var indexCompressed = PatternFile.Deflate(indexRaw);

        using var file = new MemoryStream();
        file.Write(Magic);
        file.WriteByte(FormatVersion);
        PatternFile.WriteVarint(file, indexRaw.Length);
        PatternFile.WriteVarint(file, indexCompressed.Length);
        file.Write(indexCompressed);
        blockArea.Position = 0;
        blockArea.CopyTo(file);

        var hashed = new MemoryStream();
        hashed.Write(indexRaw);
        payload.Position = 0;
        payload.CopyTo(hashed);
        return new PatternFileResult(file.ToArray(), indexRaw.Length, indexCompressed.Length, blocks, 0, Convert.ToHexStringLower(SHA256.HashData(hashed.ToArray())));
    }

    /// <summary>The slots whose value differs from the parent's (from empty, for the root), as gap-coded indexes and values.</summary>
    private static void WriteRecord(Stream stream, string[] values, string[]? parent)
    {
        var changed = Enumerable.Range(0, values.Length).Where(i => !string.Equals(values[i], parent?[i] ?? "", StringComparison.Ordinal)).ToList();
        PatternFile.WriteVarint(stream, changed.Count);
        var previous = -1;
        foreach (var slot in changed)
        {
            PatternFile.WriteVarint(stream, slot - previous - 1);
            PatternFile.WriteString(stream, values[slot]);
            previous = slot;
        }
    }

    /// <summary>
    /// Decodes <paramref name="file"/> the way the loader does, independently of the writer, resolving every locale through
    /// <paramref name="parents"/>, and requires each to come back exactly as it went in.
    /// </summary>
    internal static void VerifyRoundTrip(byte[] file, TimeZoneNameSlots expected, ParentLocales parents)
    {
        var reader = new PatternFile.Reader(file);
        if (!reader.ReadBytes(4).SequenceEqual(Magic.ToArray()) || reader.ReadByte() != FormatVersion)
        {
            throw new InvalidDataException("time zone name round trip: bad header");
        }

        var indexRawLength = reader.ReadVarint();
        var indexCompressedLength = reader.ReadVarint();
        var index = new PatternFile.Reader(PatternFile.Inflate(reader.ReadBytes(indexCompressedLength), indexRawLength));
        var blockArea = reader.Position;
        index.ReadString();
        var slotNames = new string[index.ReadVarint()];
        for (var i = 0; i < slotNames.Length; i++)
        {
            slotNames[i] = index.ReadString();
        }

        if (!slotNames.SequenceEqual(expected.SlotNames, StringComparer.Ordinal))
        {
            throw new InvalidDataException("time zone name round trip: the slots differ");
        }

        var records = new Dictionary<string, List<(int Slot, string Value)>>(StringComparer.Ordinal);
        var languages = expected.Values.Keys.GroupBy(PatternFile.LanguageOf).OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
        var blockCount = index.ReadVarint();
        if (blockCount != languages.Count)
        {
            throw new InvalidDataException("time zone name round trip: block count differs");
        }

        for (var b = 0; b < blockCount; b++)
        {
            var language = index.ReadString();
            var offset = index.ReadVarint();
            var compressedLength = index.ReadVarint();
            var rawLength = index.ReadVarint();
            var ids = languages[b].Order(StringComparer.Ordinal).ToList();
            if (!string.Equals(language, languages[b].Key, StringComparison.Ordinal) || index.ReadVarint() != ids.Count)
            {
                throw new InvalidDataException("time zone name round trip: the blocks differ");
            }

            var block = new PatternFile.Reader(PatternFile.Inflate(file.AsSpan(blockArea + offset, compressedLength).ToArray(), rawLength));
            foreach (var id in ids)
            {
                var record = new List<(int, string)>();
                var slot = -1;
                for (var count = block.ReadVarint(); count > 0; count--)
                {
                    slot += block.ReadVarint() + 1;
                    record.Add((slot, block.ReadString()));
                }

                records.Add(id, record);
            }

            if (!block.AtEnd)
            {
                throw new InvalidDataException($"time zone name round trip: block {language} has bytes after its records");
            }
        }

        if (!index.AtEnd)
        {
            throw new InvalidDataException("time zone name round trip: the index has bytes after its blocks");
        }

        var resolved = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var id in expected.Values.Keys)
        {
            var values = Resolve(id);
            if (!values.SequenceEqual(expected.Values[id], StringComparer.Ordinal))
            {
                throw new InvalidDataException($"time zone name round trip: {id} does not decode to what was written");
            }
        }

        string[] Resolve(string id)
        {
            if (resolved.TryGetValue(id, out var values))
            {
                return values;
            }

            values = parents.ParentOf(id) is { } parent ? (string[]) Resolve(parent).Clone() : Enumerable.Repeat("", slotNames.Length).ToArray();
            foreach (var (slot, value) in records[id])
            {
                values[slot] = value;
            }

            resolved.Add(id, values);
            return values;
        }
    }
}
