using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Jint.Runtime;

namespace Jint.Native.Intl.Data;

/// <summary>
/// Reads an embedded resource of slots per CLDR locale that <c>tools/cldr-dates</c> writes - <c>TimeZoneNames.bin</c>,
/// <c>RelativeTimePatterns.bin</c>, <c>ListPatterns.bin</c>, <c>UnitPatterns.bin</c>, <c>CompactPatterns.bin</c>,
/// <c>CurrencyNames.bin</c> and <c>DisplayNames.bin</c> - and builds each locale's <typeparamref name="TView"/> over its slots,
/// resolved through its CLDR parents. An empty slot is a value the locale does not have.
/// </summary>
/// <remarks>
/// The resource follows <c>DateTimePatterns.bin</c>'s language blocks, locales and parents without repeating them, as
/// <c>DateTimeCalendarPatterns.bin</c> does, and each locale stores only what differs from its CLDR parent. A block is
/// inflated the first time a locale of its language is read. Everything is published as <see cref="DateTimePatternData"/>
/// publishes it: with <see cref="Interlocked.CompareExchange{T}(ref T, T, T)"/>, immutable once published.
/// </remarks>
internal sealed class LocaleSlotData<TView> where TView : class
{
    private const byte FormatVersion = 1;

    private readonly string _description;
    private readonly string _owner;
    private readonly string _magic;
    private readonly Func<Stream> _openResource;
    private readonly DateTimePatternData _patterns;
    private readonly LocaleSlotData<TView>? _english;
    private readonly string _cldrVersion;
    private readonly int _slotCount;
    private readonly int _localeCount;
    private readonly Func<string[], Func<string[], TView>> _createViews;
    private Index? _index;

    /// <param name="description">What the data is, for error messages: <c>time zone name</c>.</param>
    /// <param name="owner">The class whose generated <c>.Data.cs</c> describes the resource.</param>
    /// <param name="magic">The resource's four-character signature.</param>
    /// <param name="openResource">Opens a seekable stream over the resource; called once for the index and once per block inflated.</param>
    /// <param name="patterns">The date and time data whose locales and parents the resource follows.</param>
    /// <param name="english">The data with English and the root, for a resource that holds the other languages.</param>
    /// <param name="cldrVersion">The CLDR version the generated code was written from.</param>
    /// <param name="slotCount">How many slots the generated code says each locale has.</param>
    /// <param name="localeCount">How many locales the generated code says the resource has.</param>
    /// <param name="createViews">
    /// Given the slot names the resource carries, checks them and returns what builds a locale's view over its resolved slots.
    /// </param>
    internal LocaleSlotData(
        string description,
        string owner,
        string magic,
        Func<Stream> openResource,
        DateTimePatternData patterns,
        LocaleSlotData<TView>? english,
        string cldrVersion,
        int slotCount,
        int localeCount,
        Func<string[], Func<string[], TView>> createViews)
    {
        _description = description;
        _owner = owner;
        _magic = magic;
        _openResource = openResource;
        _patterns = patterns;
        _english = english;
        _cldrVersion = cldrVersion;
        _slotCount = slotCount;
        _localeCount = localeCount;
        _createViews = createViews;
    }

    /// <summary>
    /// The view of the CLDR locale that serves the BCP 47 tag <paramref name="locale"/> (<see cref="DateTimePatternData.ResolveDataLocale"/>).
    /// </summary>
    internal TView GetView(string locale)
    {
        var index = GetIndex();
        return GetLevel(index, index.Ordinals[_patterns.ResolveDataLocale(locale)]).View;
    }

    private Level GetLevel(Index index, int ordinal)
    {
        if (_english is not null && index.Blocks[index.LocaleBlocks[ordinal]].RawLength == 0)
        {
            // The resource names every locale, and leaves the block of a language that another one holds empty.
            return _english.GetLevel(_english.GetIndex(), ordinal);
        }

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
            slots = new string[_slotCount];
            for (var i = 0; i < slots.Length; i++)
            {
                slots[i] = "";
            }
        }

        for (var i = 0; i < record.Slots.Length; i++)
        {
            slots[record.Slots[i]] = record.Values[i];
        }

        level = new Level(slots, index.CreateView(slots));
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
            var read = ReadRecords(Inflate(entry.Offset, entry.CompressedLength, entry.RawLength), entry.LocaleCount);
            records = Interlocked.CompareExchange(ref recordsSlot, read, null) ?? read;
        }

        return records[ordinal - index.Blocks[block].FirstLocale];
    }

    private Record[] ReadRecords(byte[] bytes, int localeCount)
    {
        var reader = new ByteReader(bytes, this);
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
                if (slot >= _slotCount)
                {
                    ThrowCorrupt();
                }

                slots[j] = slot;
                values[j] = reader.ReadString();
            }

            records[locale] = new Record(slots, values);
        }

        if (!reader.AtEnd)
        {
            ThrowCorrupt();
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
            for (var i = 0; i < _magic.Length; i++)
            {
                if (stream.ReadByte() != _magic[i])
                {
                    ThrowMismatch();
                }
            }

            if (stream.ReadByte() != FormatVersion)
            {
                ThrowMismatch();
            }

            rawLength = ReadVarint(stream);
            compressedLength = ReadVarint(stream);
            indexStart = stream.Position;
        }

        var reader = new ByteReader(Inflate(indexStart, compressedLength, rawLength), this);
        if (!string.Equals(reader.ReadString(), _cldrVersion, StringComparison.Ordinal)
            || !string.Equals(_cldrVersion, DateTimePatternData.CldrVersion, StringComparison.Ordinal))
        {
            ThrowMismatch();
        }

        var slotNames = new string[reader.ReadVarint()];
        if (slotNames.Length != _slotCount)
        {
            ThrowMismatch();
        }

        for (var i = 0; i < slotNames.Length; i++)
        {
            slotNames[i] = reader.ReadString();
        }

        var createView = _createViews(slotNames);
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
            if (first + localeCount > localeIds.Count || !string.Equals(DateTimePatternData.LanguageOf(localeIds[first]), language, StringComparison.Ordinal))
            {
                ThrowMismatch();
            }

            blocks[block] = new BlockEntry(offset, blockCompressedLength, blockRawLength, first, localeCount);
            for (var i = 0; i < localeCount; i++)
            {
                localeBlocks[first + i] = block;
            }

            first += localeCount;
        }

        if (!reader.AtEnd || first != localeIds.Count || first != _localeCount)
        {
            ThrowMismatch();
        }

        return new Index(createView, blocks, localeIds, localeBlocks);
    }

    private byte[] Inflate(long offset, int compressedLength, int rawLength)
    {
        using var stream = _openResource();
        if (offset + compressedLength > stream.Length)
        {
            ThrowTruncated();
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
                ThrowTruncated();
            }

            read += count;
        }

        return raw;
    }

    private int ReadVarint(Stream stream)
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

        ThrowCorrupt();
        return 0;
    }

    private void ThrowCorrupt() => Throw.InvalidOperationException($"The embedded {_description} data is corrupt.");

    private void ThrowTruncated() => Throw.InvalidOperationException($"The embedded {_description} data is truncated.");

    private void ThrowMismatch()
        => CldrDataSet.ThrowMismatch(_description, _owner);

    /// <summary>A locale's resolved slots and the view built over them.</summary>
    private sealed class Level
    {
        internal Level(string[] slots, TView view)
        {
            Slots = slots;
            View = view;
        }

        internal string[] Slots { get; }

        internal TView View { get; }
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
        internal Index(Func<string[], TView> createView, BlockEntry[] blocks, IReadOnlyList<string> localeIds, int[] localeBlocks)
        {
            CreateView = createView;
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
            Levels = new Level?[localeIds.Count];
        }

        internal Func<string[], TView> CreateView { get; }

        internal BlockEntry[] Blocks { get; }

        internal string[] LocaleIds { get; }

        internal Dictionary<string, int> Ordinals { get; }

        internal int[] LocaleBlocks { get; }

        /// <summary>Each block's records, once inflated and read.</summary>
        internal readonly Record[]?[] Records;

        /// <summary>Each locale's slots and view, once built.</summary>
        internal readonly Level?[] Levels;
    }

    private struct ByteReader
    {
        private readonly byte[] _bytes;
        private readonly LocaleSlotData<TView> _owner;
        private int _position;

        internal ByteReader(byte[] bytes, LocaleSlotData<TView> owner)
        {
            _bytes = bytes;
            _owner = owner;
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

            _owner.ThrowCorrupt();
            return 0;
        }

        internal string ReadString()
        {
            var length = ReadVarint();
            if (length > _bytes.Length - _position)
            {
                _owner.ThrowCorrupt();
            }

            var value = Encoding.UTF8.GetString(_bytes, _position, length);
            _position += length;
            return value;
        }
    }
}
