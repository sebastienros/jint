using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Jint.Runtime;

namespace Jint.Native.Intl.Data;

/// <summary>
/// CLDR's time zone names for every locale <see cref="DateTimePatternData"/> carries, read from the embedded
/// <c>TimeZoneNames.bin</c>: the offset and region formats and each metazone's and each named zone's long and short names,
/// and English's exemplar cities and countries a zone's generic location name names - what an <c>Intl.DateTimeFormat</c>
/// writes a <c>timeZoneName</c> with in its locale (<see cref="MetaZoneData"/> says which of them names a zone).
/// </summary>
/// <remarks>
/// The resource follows <c>DateTimePatterns.bin</c>'s language blocks, locales and parents without repeating them, as
/// <c>DateTimeCalendarPatterns.bin</c> does, and each locale stores only what differs from its CLDR parent. A block is
/// inflated the first time a zone is named in its language. Everything is published as <see cref="DateTimePatternData"/>
/// publishes it: with <see cref="Interlocked.CompareExchange{T}(ref T, T, T)"/>, immutable once published.
/// </remarks>
internal sealed partial class TimeZoneNameData
{
    private const string ResourceName = "Jint.Native.Intl.Data.TimeZoneNames.bin";
    private const byte FormatVersion = 1;

    internal static readonly TimeZoneNameData Shared = new(OpenEmbeddedResource, DateTimePatternData.Shared);

    private readonly Func<Stream> _openResource;
    private readonly DateTimePatternData _patterns;
    private Index? _index;

    /// <param name="openResource">Opens a seekable stream over the resource; called once for the index and once per block inflated.</param>
    /// <param name="patterns">The date and time data whose locales and parents this data follows.</param>
    internal TimeZoneNameData(Func<Stream> openResource, DateTimePatternData patterns)
    {
        _openResource = openResource;
        _patterns = patterns;
    }

    /// <summary>
    /// The names of the CLDR locale that serves the BCP 47 tag <paramref name="locale"/> (<see cref="DateTimePatternData.ResolveLocale"/>).
    /// </summary>
    internal TimeZoneNames GetNames(string locale)
    {
        var index = GetIndex();
        return GetLevel(index, index.Ordinals[_patterns.ResolveLocale(locale)]);
    }

    private TimeZoneNames GetLevel(Index index, int ordinal)
    {
        ref var slot = ref index.Levels[ordinal];
        var level = Volatile.Read(ref slot);
        if (level is not null)
        {
            return level;
        }

        var record = GetRecord(index, ordinal);
        string[] slots;
        if (_patterns.GetParentLocale(index.LocaleIds[ordinal]) is { } parent)
        {
            slots = (string[]) GetLevel(index, index.Ordinals[parent]).Slots.Clone();
        }
        else
        {
            slots = new string[index.Layout.SlotCount];
            for (var i = 0; i < slots.Length; i++)
            {
                slots[i] = "";
            }
        }

        for (var i = 0; i < record.Slots.Length; i++)
        {
            slots[record.Slots[i]] = record.Values[i];
        }

        level = new TimeZoneNames(index.Layout, slots);
        return Interlocked.CompareExchange(ref slot, level, null) ?? level;
    }

    private Record GetRecord(Index index, int ordinal)
    {
        var block = index.LocaleBlocks[ordinal];
        ref var recordsSlot = ref index.Records[block];
        var records = Volatile.Read(ref recordsSlot);
        if (records is null)
        {
            ref readonly var entry = ref index.Blocks[block];
            var read = ReadRecords(Inflate(entry.Offset, entry.CompressedLength, entry.RawLength), entry.LocaleCount, index.Layout.SlotCount);
            records = Interlocked.CompareExchange(ref recordsSlot, read, null) ?? read;
        }

        return records[ordinal - index.Blocks[block].FirstLocale];
    }

    private static Record[] ReadRecords(byte[] bytes, int localeCount, int slotCount)
    {
        var reader = new ByteReader(bytes);
        var records = new Record[localeCount];
        for (var locale = 0; locale < records.Length; locale++)
        {
            var count = reader.ReadVarint();
            var slots = new int[count];
            var values = new string[count];
            var slot = -1;
            for (var j = 0; j < count; j++)
            {
                slot += reader.ReadVarint() + 1;
                if (slot >= slotCount)
                {
                    Throw.InvalidOperationException("The embedded time zone name data is corrupt.");
                }

                slots[j] = slot;
                values[j] = reader.ReadString();
            }

            records[locale] = new Record(slots, values);
        }

        if (!reader.AtEnd)
        {
            Throw.InvalidOperationException("The embedded time zone name data is corrupt.");
        }

        return records;
    }

    private Index GetIndex()
    {
        var index = Volatile.Read(ref _index);
        if (index is not null)
        {
            return index;
        }

        var read = ReadIndex();
        return Interlocked.CompareExchange(ref _index, read, null) ?? read;
    }

    private Index ReadIndex()
    {
        int rawLength;
        int compressedLength;
        long indexStart;
        using (var stream = _openResource())
        {
            if (stream.ReadByte() != 'J' || stream.ReadByte() != 'T' || stream.ReadByte() != 'Z' || stream.ReadByte() != 'N' || stream.ReadByte() != FormatVersion)
            {
                Throw.InvalidOperationException("The embedded time zone name data has an unknown format.");
            }

            rawLength = ReadVarint(stream);
            compressedLength = ReadVarint(stream);
            indexStart = stream.Position;
        }

        var reader = new ByteReader(Inflate(indexStart, compressedLength, rawLength));
        if (!string.Equals(reader.ReadString(), CldrVersion, StringComparison.Ordinal)
            || !string.Equals(CldrVersion, DateTimePatternData.CldrVersion, StringComparison.Ordinal))
        {
            Throw.InvalidOperationException("The embedded time zone name data does not match TimeZoneNameData.Data.cs; regenerate both with tools/cldr-dates.");
        }

        var slotNames = new string[reader.ReadVarint()];
        if (slotNames.Length != SlotCount)
        {
            Throw.InvalidOperationException("The embedded time zone name data does not match TimeZoneNameData.Data.cs; regenerate both with tools/cldr-dates.");
        }

        for (var i = 0; i < slotNames.Length; i++)
        {
            slotNames[i] = reader.ReadString();
        }

        var layout = new Layout(slotNames);
        var localeIds = _patterns.Locales;
        var blockAreaStart = indexStart + compressedLength;
        var blocks = new BlockEntry[reader.ReadVarint()];
        var localeBlocks = new int[localeIds.Count];
        var first = 0;
        for (var block = 0; block < blocks.Length; block++)
        {
            var language = reader.ReadString();
            var offset = blockAreaStart + reader.ReadVarint();
            var blockCompressedLength = reader.ReadVarint();
            var blockRawLength = reader.ReadVarint();
            var localeCount = reader.ReadVarint();
            if (first + localeCount > localeIds.Count || !string.Equals(LanguageOf(localeIds[first]), language, StringComparison.Ordinal))
            {
                Throw.InvalidOperationException("The embedded time zone name data does not follow DateTimePatterns.bin's locales; regenerate both with tools/cldr-dates.");
            }

            blocks[block] = new BlockEntry(offset, blockCompressedLength, blockRawLength, first, localeCount);
            for (var i = 0; i < localeCount; i++)
            {
                localeBlocks[first + i] = block;
            }

            first += localeCount;
        }

        if (!reader.AtEnd || first != localeIds.Count || first != LocaleCount)
        {
            Throw.InvalidOperationException("The embedded time zone name data does not match TimeZoneNameData.Data.cs; regenerate both with tools/cldr-dates.");
        }

        return new Index(layout, blocks, localeIds, localeBlocks);
    }

    private static string LanguageOf(string locale)
    {
        var dash = locale.IndexOf('-');
        return dash < 0 ? locale : locale.Substring(0, dash);
    }

    private byte[] Inflate(long offset, int compressedLength, int rawLength)
    {
        using var stream = _openResource();
        if (offset + compressedLength > stream.Length)
        {
            Throw.InvalidOperationException("The embedded time zone name data is truncated.");
        }

        stream.Position = offset;
        using var inflate = new DeflateStream(stream, CompressionMode.Decompress);
        var raw = new byte[rawLength];
        var read = 0;
        while (read < raw.Length)
        {
            var count = inflate.Read(raw, read, raw.Length - read);
            if (count == 0)
            {
                Throw.InvalidOperationException("The embedded time zone name data is truncated.");
            }

            read += count;
        }

        return raw;
    }

    private static int ReadVarint(Stream stream)
    {
        var result = 0;
        for (var shift = 0; shift < 32; shift += 7)
        {
            var b = stream.ReadByte();
            if (b < 0)
            {
                break;
            }

            result |= (b & 0x7F) << shift;
            if (b < 0x80)
            {
                return result;
            }
        }

        Throw.InvalidOperationException("The embedded time zone name data is corrupt.");
        return 0;
    }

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

    /// <summary>A locale's slots that differ from its parent's.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly struct Record
    {
        internal Record(int[] slots, string[] values)
        {
            Slots = slots;
            Values = values;
        }

        internal int[] Slots { get; }

        internal string[] Values { get; }
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly struct BlockEntry
    {
        internal BlockEntry(long offset, int compressedLength, int rawLength, int firstLocale, int localeCount)
        {
            Offset = offset;
            CompressedLength = compressedLength;
            RawLength = rawLength;
            FirstLocale = firstLocale;
            LocaleCount = localeCount;
        }

        internal long Offset { get; }

        internal int CompressedLength { get; }

        internal int RawLength { get; }

        internal int FirstLocale { get; }

        internal int LocaleCount { get; }
    }

    private sealed class Index
    {
        internal Index(Layout layout, BlockEntry[] blocks, IReadOnlyList<string> localeIds, int[] localeBlocks)
        {
            Layout = layout;
            Blocks = blocks;
            LocaleIds = new string[localeIds.Count];
            Ordinals = new Dictionary<string, int>(localeIds.Count, StringComparer.Ordinal);
            for (var i = 0; i < localeIds.Count; i++)
            {
                LocaleIds[i] = localeIds[i];
                Ordinals.Add(localeIds[i], i);
            }

            LocaleBlocks = localeBlocks;
            Records = new Record[]?[blocks.Length];
            Levels = new TimeZoneNames?[localeIds.Count];
        }

        internal Layout Layout { get; }

        internal BlockEntry[] Blocks { get; }

        internal string[] LocaleIds { get; }

        internal Dictionary<string, int> Ordinals { get; }

        internal int[] LocaleBlocks { get; }

        /// <summary>Each block's records, once inflated and read.</summary>
        internal readonly Record[]?[] Records;

        /// <summary>Each locale's names, once built.</summary>
        internal readonly TimeZoneNames?[] Levels;
    }

    private struct ByteReader
    {
        private readonly byte[] _bytes;
        private int _position;

        internal ByteReader(byte[] bytes)
        {
            _bytes = bytes;
            _position = 0;
        }

        internal readonly bool AtEnd => _position == _bytes.Length;

        internal int ReadVarint()
        {
            var result = 0;
            for (var shift = 0; shift < 32; shift += 7)
            {
                if ((uint) _position >= (uint) _bytes.Length)
                {
                    break;
                }

                var b = _bytes[_position++];
                result |= (b & 0x7F) << shift;
                if (b < 0x80)
                {
                    return result;
                }
            }

            Throw.InvalidOperationException("The embedded time zone name data is corrupt.");
            return 0;
        }

        internal string ReadString()
        {
            var length = ReadVarint();
            if (length > _bytes.Length - _position)
            {
                Throw.InvalidOperationException("The embedded time zone name data is corrupt.");
            }

            var value = Encoding.UTF8.GetString(_bytes, _position, length);
            _position += length;
            return value;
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

    internal string[] Slots { get; }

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
