using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using Jint.Runtime;

namespace Jint.Native.Intl.Data;

/// <summary>
/// Reads an inflated part of an embedded CLDR resource. The resources share how they write a number (a varint), a string
/// (its length in bytes and its UTF-8) and a deflated block.
/// </summary>
/// <remarks>
/// A mutable struct: pass it by reference.
/// </remarks>
[StructLayout(LayoutKind.Auto)]
internal struct CldrDataReader
{
    private readonly byte[] _bytes;
    private readonly string _description;
    private int _position;

    /// <param name="bytes">What is read, inflated.</param>
    /// <param name="description">The kind of data, as the message of a failure names it.</param>
    internal CldrDataReader(byte[] bytes, string description)
    {
        _bytes = bytes;
        _description = description;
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

        ThrowCorrupt();
        return 0;
    }

    /// <summary>An interval pattern's field: one of <c>G y M d a h m</c>.</summary>
    internal char ReadField()
    {
        if ((uint) _position >= (uint) _bytes.Length || "GyMdahm".IndexOf((char) _bytes[_position]) < 0)
        {
            ThrowCorrupt();
        }

        return (char) _bytes[_position++];
    }

    internal string ReadString()
    {
        var length = ReadLength();
        var value = Encoding.UTF8.GetString(_bytes, _position, length);
        _position += length;
        return value;
    }

    internal void SkipString()
    {
        // Not one statement: the position has to be read after the length has moved it.
        var length = ReadLength();
        _position += length;
    }

    internal readonly void ThrowCorrupt() => ThrowCorrupt(_description);

    private int ReadLength()
    {
        var length = ReadVarint();
        if (length > _bytes.Length - _position)
        {
            ThrowCorrupt();
        }

        return length;
    }

    /// <summary>
    /// Reads a varint of a resource's header, which is not deflated.
    /// </summary>
    internal static int ReadVarint(Stream stream, string description)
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

        ThrowCorrupt(description);
        return 0;
    }

    /// <summary>
    /// Inflates the block of a resource that starts at <paramref name="offset"/>.
    /// </summary>
    internal static byte[] Inflate(Stream stream, long offset, int compressedLength, int rawLength, string description)
    {
        if (offset + compressedLength > stream.Length)
        {
            ThrowTruncated(description);
        }

        stream.Position = offset;
        using var inflate = new DeflateStream(stream, CompressionMode.Decompress, leaveOpen: true);
        var raw = new byte[rawLength];
        var read = 0;
        while (read < raw.Length)
        {
            var count = inflate.Read(raw, read, raw.Length - read);
            if (count == 0)
            {
                ThrowTruncated(description);
            }

            read += count;
        }

        return raw;
    }

    private static void ThrowCorrupt(string description) => Throw.InvalidOperationException($"The embedded {description} data is corrupt.");

    private static void ThrowTruncated(string description) => Throw.InvalidOperationException($"The embedded {description} data is truncated.");
}
