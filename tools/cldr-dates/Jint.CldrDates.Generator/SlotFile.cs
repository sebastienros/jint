using System.Security.Cryptography;

namespace Jint.CldrDates.Generator;

/// <summary>A resource's slots and each locale's value of each, resolved through its parents; empty where it has none.</summary>
internal sealed record SlotTable(string[] SlotNames, Dictionary<string, string[]> Values);

/// <summary>
/// Writes and reads a resource of slots per locale - <c>TimeZoneNames.bin</c>, <c>RelativeTimePatterns.bin</c>,
/// <c>ListPatterns.bin</c>, <c>UnitPatterns.bin</c>, <c>CompactPatterns.bin</c>, <c>CurrencyNames.bin</c> and
/// <c>DisplayNames.bin</c>. The layout is described in <c>tools/cldr-dates/README.md</c>.
/// </summary>
/// <remarks>
/// Like <c>DateTimeCalendarPatterns.bin</c>, it follows <c>DateTimePatterns.bin</c>'s language blocks, locales and parents
/// without repeating them, so a process inflates a language's block only when it first reads that language.
/// </remarks>
internal static class SlotFile
{
    internal const byte FormatVersion = 1;

    internal static PatternFileResult Write(string magic, string cldrVersion, SlotTable data, ParentLocales parents, Func<string, bool> holds)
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

            blocks.Add(PatternFile.WriteBlock(group.Key, ids, raw.ToArray(), holds, blockArea, payload));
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
        file.Write(System.Text.Encoding.ASCII.GetBytes(magic));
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
    /// Decodes the two files the way the loader does, independently of the writer, resolving every locale through
    /// <paramref name="parents"/>, and requires each to be in one of them and to come back exactly as it went in.
    /// </summary>
    internal static void VerifyRoundTrip(byte[][] files, string magic, SlotTable expected, ParentLocales parents)
    {
        var records = new Dictionary<string, List<(int Slot, string Value)>>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            Decode(file, magic, expected, records);
        }

        var resolved = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var id in expected.Values.Keys)
        {
            if (!Resolve(id).SequenceEqual(expected.Values[id], StringComparer.Ordinal))
            {
                throw new InvalidDataException($"{magic} round trip: {id} does not decode to what was written");
            }
        }

        string[] Resolve(string id)
        {
            if (resolved.TryGetValue(id, out var values))
            {
                return values;
            }

            values = parents.ParentOf(id) is { } parent ? (string[]) Resolve(parent).Clone() : Enumerable.Repeat("", expected.SlotNames.Length).ToArray();
            foreach (var (slot, value) in records[id])
            {
                values[slot] = value;
            }

            resolved.Add(id, values);
            return values;
        }
    }

    private static void Decode(byte[] file, string magic, SlotTable expected, Dictionary<string, List<(int Slot, string Value)>> records)
    {
        var reader = new PatternFile.Reader(file);
        if (!reader.ReadBytes(4).SequenceEqual(System.Text.Encoding.ASCII.GetBytes(magic)) || reader.ReadByte() != FormatVersion)
        {
            throw new InvalidDataException($"{magic} round trip: bad header");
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
            throw new InvalidDataException($"{magic} round trip: the slots differ");
        }

        var languages = expected.Values.Keys.GroupBy(PatternFile.LanguageOf).OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
        var blockCount = index.ReadVarint();
        if (blockCount != languages.Count)
        {
            throw new InvalidDataException($"{magic} round trip: block count differs");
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
                throw new InvalidDataException($"{magic} round trip: the blocks differ");
            }

            if (rawLength == 0)
            {
                continue;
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
                throw new InvalidDataException($"{magic} round trip: block {language} has bytes after its records");
            }
        }

        if (!index.AtEnd)
        {
            throw new InvalidDataException($"{magic} round trip: the index has bytes after its blocks");
        }
    }
}
