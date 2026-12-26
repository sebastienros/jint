#nullable enable

using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Jint.Native.Intl.Data;

namespace Jint.Tests.Runtime;

/// <summary>
/// Decodes a resource of slots per CLDR locale that <c>tools/cldr-dates</c> writes - <c>TimeZoneNames.bin</c>,
/// <c>RelativeTimePatterns.bin</c>, <c>ListPatterns.bin</c>, <c>UnitPatterns.bin</c>, <c>CompactPatterns.bin</c>,
/// <c>CurrencyNames.bin</c>, <c>DisplayNames.bin</c> - independently of <c>LocaleSlotData</c>, which reads them in the engine.
/// </summary>
internal static class IntlLocaleSlotResource
{
    /// <summary>
    /// The resource's slot names, once its signature, CLDR version, slot and locale counts and the SHA-256 of the inflated
    /// index and blocks are the ones its generated header gives, and its blocks are <c>DateTimePatterns.bin</c>'s languages
    /// with their locales. That holds for the resource with English and for the one with the other languages, which name the same
    /// slots and locales, and each block has its bytes in one of them.
    /// </summary>
    internal static List<string> Verify(string fileName, string magic, string cldrVersion, int slotCount, int localeCount, string englishPayloadSha256, string otherLanguagesPayloadSha256)
    {
        var slotNames = Verify(EveryLanguage.OpenEnglishResource(fileName), magic, cldrVersion, slotCount, localeCount, englishPayloadSha256, english: true);
        Verify(EveryLanguage.OpenResource(fileName), magic, cldrVersion, slotCount, localeCount, otherLanguagesPayloadSha256, english: false).Should().Equal(slotNames);
        return slotNames;
    }

    private static List<string> Verify(Stream resource, string magic, string cldrVersion, int slotCount, int localeCount, string payloadSha256, bool english)
    {
        byte[] file;
        using (var stream = resource)
        using (var buffer = new MemoryStream())
        {
            stream.CopyTo(buffer);
            file = buffer.ToArray();
        }

        Encoding.ASCII.GetString(file, 0, 4).Should().Be(magic);
        file[4].Should().Be(1);
        var position = 5;
        var indexRawLength = ReadVarint(file, ref position);
        var indexCompressedLength = ReadVarint(file, ref position);
        var index = Inflate(file, position, indexCompressedLength, indexRawLength);
        var blockArea = position + indexCompressedLength;

        var indexPosition = 0;
        ReadString(index, ref indexPosition).Should().Be(cldrVersion);
        var slots = ReadVarint(index, ref indexPosition);
        slots.Should().Be(slotCount);
        var slotNames = new List<string>();
        for (var i = 0; i < slots; i++)
        {
            slotNames.Add(ReadString(index, ref indexPosition));
        }

        using var payload = new MemoryStream();
        payload.Write(index, 0, index.Length);
        var patternLocales = EveryLanguage.Data.DateTimePatterns.Locales;
        var blockCount = ReadVarint(index, ref indexPosition);
        var locales = 0;
        var blockEnd = blockArea;
        for (var block = 0; block < blockCount; block++)
        {
            var language = ReadString(index, ref indexPosition);
            var offset = ReadVarint(index, ref indexPosition);
            var compressedLength = ReadVarint(index, ref indexPosition);
            var rawLength = ReadVarint(index, ref indexPosition);
            var raw = Inflate(file, blockArea + offset, compressedLength, rawLength);
            payload.Write(raw, 0, raw.Length);
            blockEnd = Math.Max(blockEnd, blockArea + offset + compressedLength);
            var blockLocales = ReadVarint(index, ref indexPosition);
            for (var i = 0; i < blockLocales; i++)
            {
                patternLocales[locales + i].Split('-')[0].Should().Be(language);
            }

            (rawLength > 0).Should().Be(EveryLanguage.IsEnglish(language) == english, $"{language} has its values in one resource");
            locales += blockLocales;
        }

        indexPosition.Should().Be(index.Length);
        locales.Should().Be(localeCount).And.Be(patternLocales.Count);
        blockEnd.Should().Be(file.Length, "the blocks end where the resource does");
        Sha256(payload.ToArray()).Should().Be(payloadSha256);
        return slotNames;
    }

    private static int ReadVarint(byte[] bytes, ref int position)
    {
        var result = 0;
        for (var shift = 0; ; shift += 7)
        {
            var b = bytes[position++];
            result |= (b & 0x7F) << shift;
            if (b < 0x80)
            {
                return result;
            }
        }
    }

    private static string ReadString(byte[] bytes, ref int position)
    {
        var length = ReadVarint(bytes, ref position);
        var value = Encoding.UTF8.GetString(bytes, position, length);
        position += length;
        return value;
    }

    private static byte[] Inflate(byte[] file, int offset, int compressedLength, int rawLength)
    {
        using var inflate = new DeflateStream(new MemoryStream(file, offset, compressedLength), CompressionMode.Decompress);
        var raw = new byte[rawLength];
        var read = 0;
        while (read < raw.Length)
        {
            var count = inflate.Read(raw, read, raw.Length - read);
            if (count == 0)
            {
                break;
            }

            read += count;
        }

        read.Should().Be(rawLength);
        return raw;
    }

    private static string Sha256(byte[] bytes)
    {
        using var sha = SHA256.Create();
        return string.Concat(sha.ComputeHash(bytes).Select(b => b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture)));
    }
}
