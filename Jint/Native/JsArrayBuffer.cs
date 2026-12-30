using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Jint.Native.ArrayBuffer;
using Jint.Native.Object;
using Jint.Native.TypedArray;
using Jint.Runtime;

namespace Jint.Native;

/// <summary>
/// https://tc39.es/ecma262/#sec-arraybuffer-objects
/// </summary>
public class JsArrayBuffer : ObjectInstance
{
    // scratch space for byte-order-reversing a big-endian floating point element before decoding it,
    // so the read path doesn't allocate (integer reads/writes go straight through BinaryPrimitives)
    private readonly byte[] _workBuffer = new byte[8];

    internal byte[]? _arrayBufferData;
    internal readonly int? _arrayBufferMaxByteLength;
    internal bool _isImmutable;

    internal readonly JsValue _arrayBufferDetachKey = Undefined;

    internal JsArrayBuffer(
        Engine engine,
        byte[] data,
        uint? arrayBufferMaxByteLength = null) : base(engine)
    {
        // https://tc39.es/ecma262/#sec-allocatearraybuffer step 9.a: a resizable buffer whose maxByteLength is
        // larger than the biggest byte[] the CLR can allocate is a RangeError here, at construction, rather than
        // at the first resize that reaches it.
        if (arrayBufferMaxByteLength > ClrLimits.MaxArrayLength)
        {
            Throw.RangeError(engine.Realm, "Invalid array buffer max length");
        }

        _prototype = engine.Intrinsics.ArrayBuffer.PrototypeObject;
        _arrayBufferData = data;
        _arrayBufferMaxByteLength = (int?) arrayBufferMaxByteLength;
    }

    internal static byte[] CreateByteDataBlock(Realm realm, ulong byteLength)
    {
        // The largest byte[] the CLR can allocate, not int.MaxValue: the lengths in between would escape as an
        // OutOfMemoryException instead of the RangeError the spec asks for when the block cannot be created.
        if (byteLength > ClrLimits.MaxArrayLength)
        {
            Throw.RangeError(realm, "Array buffer allocation failed");
        }

        return new byte[byteLength];
    }

    internal virtual int ArrayBufferByteLength => _arrayBufferData?.Length ?? 0;
    internal byte[]? ArrayBufferData => _arrayBufferData;

    internal bool IsDetachedBuffer => _arrayBufferData is null;

    internal bool IsFixedLengthArrayBuffer => _arrayBufferMaxByteLength is null;

    internal virtual bool IsSharedArrayBuffer => false;

    /// <summary>
    /// https://tc39.es/proposal-immutable-arraybuffer/#sec-isimmutablebuffer
    /// </summary>
    internal bool IsImmutableBuffer => _isImmutable;

    /// <summary>
    /// https://tc39.es/ecma262/#sec-detacharraybuffer
    /// </summary>
    internal void DetachArrayBuffer(JsValue? key = null)
    {
        key ??= Undefined;

        if (!SameValue(_arrayBufferDetachKey, key))
        {
            Throw.TypeError(_engine.Realm);
        }

        _arrayBufferData = null;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-clonearraybuffer
    /// </summary>
    internal JsArrayBuffer CloneArrayBuffer(
        ArrayBufferConstructor constructor,
        int srcByteOffset,
        uint srcLength)
    {
        var targetBuffer = constructor.AllocateArrayBuffer(constructor, srcLength);
        AssertNotDetached();

        var srcBlock = _arrayBufferData!;
        var targetBlock = targetBuffer.ArrayBufferData!;

        // TODO SharedArrayBuffer would use this
        //CopyDataBlockBytes(targetBlock, 0, srcBlock, srcByteOffset, srcLength).

        System.Array.Copy(srcBlock, srcByteOffset, targetBlock, 0, srcLength);

        return targetBuffer;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-getvaluefrombuffer
    /// </summary>
    internal TypedArrayValue GetValueFromBuffer(
        int byteIndex,
        TypedArrayElementType type,
        bool isTypedArray,
        ArrayBufferOrder order,
        bool? isLittleEndian = null)
    {
        return RawBytesToNumeric(type, byteIndex, isLittleEndian ?? BitConverter.IsLittleEndian);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-rawbytestonumeric
    /// </summary>
    internal TypedArrayValue RawBytesToNumeric(TypedArrayElementType type, int byteIndex, bool isLittleEndian)
    {
        switch (type)
        {
            case TypedArrayElementType.BigInt64:
                {
                    var src = _arrayBufferData.AsSpan(byteIndex);
                    return isLittleEndian ? BinaryPrimitives.ReadInt64LittleEndian(src) : BinaryPrimitives.ReadInt64BigEndian(src);
                }
            case TypedArrayElementType.BigUint64:
                {
                    var src = _arrayBufferData.AsSpan(byteIndex);
                    return isLittleEndian ? BinaryPrimitives.ReadUInt64LittleEndian(src) : BinaryPrimitives.ReadUInt64BigEndian(src);
                }
            default:
                return RawBytesToNumber(type, byteIndex, isLittleEndian);
        }
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-rawbytestonumeric for the element types whose content type is Number.
    /// </summary>
    internal double RawBytesToNumber(TypedArrayElementType type, int byteIndex, bool isLittleEndian)
    {
        var block = _arrayBufferData!;

        // Integer element types read straight from the buffer via BinaryPrimitives: no scratch buffer,
        // no manual bit assembly, and endianness-correct regardless of the host's byte order.
        switch (type)
        {
            case TypedArrayElementType.Uint8:
            case TypedArrayElementType.Uint8C:
                return block[byteIndex];
            case TypedArrayElementType.Int8:
                return (sbyte) block[byteIndex];
        }

        var src = block.AsSpan(byteIndex);
        switch (type)
        {
            case TypedArrayElementType.Int16:
                return isLittleEndian ? BinaryPrimitives.ReadInt16LittleEndian(src) : BinaryPrimitives.ReadInt16BigEndian(src);
            case TypedArrayElementType.Uint16:
                return isLittleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(src) : BinaryPrimitives.ReadUInt16BigEndian(src);
            case TypedArrayElementType.Int32:
                return isLittleEndian ? BinaryPrimitives.ReadInt32LittleEndian(src) : BinaryPrimitives.ReadInt32BigEndian(src);
            case TypedArrayElementType.Uint32:
                return isLittleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(src) : BinaryPrimitives.ReadUInt32BigEndian(src);
        }

        // Floating point: BitConverter interprets in host-endian order, so reverse into the scratch
        // buffer when the requested order differs. A NaN read canonicalizes to the NaN Number value.
        var elementSize = type.GetElementSize();
        var rawBytes = block;
        if (!isLittleEndian && elementSize > 1)
        {
            System.Array.Copy(block, byteIndex, _workBuffer, 0, elementSize);
            byteIndex = 0;
            System.Array.Reverse(_workBuffer, 0, elementSize);
            rawBytes = _workBuffer;
        }

        switch (type)
        {
            case TypedArrayElementType.Float16:
                return ReadFloat16(rawBytes, byteIndex);
            case TypedArrayElementType.Float32:
                // A NaN read canonicalizes to the NaN Number value.
                var single = BitConverter.ToSingle(rawBytes, byteIndex);
                return float.IsNaN(single) ? double.NaN : single;
            case TypedArrayElementType.Float64:
                return BitConverter.ToDouble(rawBytes, byteIndex);
            default:
                Throw.ArgumentOutOfRangeException(nameof(type), type.ToString());
                return default;
        }
    }

    private static double ReadFloat16(byte[] rawBytes, int byteIndex)
    {
#if SUPPORTS_HALF
        // A NaN read canonicalizes to the NaN Number value.
        var value = BitConverter.ToHalf(rawBytes, byteIndex);
        if (Half.IsNaN(value))
        {
            return double.NaN;
        }
        return (double) value;
#else
        Throw.NotImplementedException("Float16/Half type is not supported in this build");
        return default;
#endif
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-setvalueinbuffer
    /// </summary>
    internal void SetValueInBuffer(
        int byteIndex,
        TypedArrayElementType type,
        TypedArrayValue value,
        bool isTypedArray,
        ArrayBufferOrder order,
        bool? isLittleEndian = null)
    {
        // If isLittleEndian is not present, use the [[LittleEndian]] field of the surrounding agent's Agent Record.
        var littleEndian = isLittleEndian ?? BitConverter.IsLittleEndian;

        switch (type)
        {
            case TypedArrayElementType.BigInt64:
                WriteInt64(_arrayBufferData!, byteIndex, TypeConverter.ToBigInt64(value.BigInteger), littleEndian);
                return;
            case TypedArrayElementType.BigUint64:
                WriteInt64(_arrayBufferData!, byteIndex, (long) TypeConverter.ToBigUint64(value.BigInteger), littleEndian);
                return;
            default:
                SetNumberInBuffer(byteIndex, type, value.DoubleValue, littleEndian);
                return;
        }
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-setvalueinbuffer for the element types whose content type is Number.
    /// </summary>
    internal void SetNumberInBuffer(int byteIndex, TypedArrayElementType type, double value, bool littleEndian)
    {
        var block = _arrayBufferData!;

        // Integer element types write straight into the buffer via BinaryPrimitives: no per-element
        // byte[] allocation, no manual endian reversal. (short)/(ushort) and (int)/(uint) share the
        // same bit pattern, so the signed overload serves the unsigned type too.
        //
        // NumericToRawBytes (https://tc39.es/ecma262/#sec-numerictorawbytes) converts with ToInt8, ToUint8,
        // ToInt16, ToUint16, ToInt32 or ToUint32, each of them the truncated value modulo 2^N. The low N bits
        // of ToInt32's result (the value modulo 2^32) are that value modulo 2^N, so one conversion serves every
        // width up to 32; a CLR (long) cast would saturate at +-2^63 instead of wrapping.
        switch (type)
        {
            case TypedArrayElementType.Int8:
            case TypedArrayElementType.Uint8:
                block[byteIndex] = (byte) TypeConverter.ToInt32(value);
                return;
            case TypedArrayElementType.Uint8C:
                block[byteIndex] = TypeConverter.ToUint8Clamp(value);
                return;
            case TypedArrayElementType.Int16:
            case TypedArrayElementType.Uint16:
                WriteInt16(block, byteIndex, (short) TypeConverter.ToInt32(value), littleEndian);
                return;
            case TypedArrayElementType.Int32:
                WriteInt32(block, byteIndex, TypeConverter.ToInt32(value), littleEndian);
                return;
            case TypedArrayElementType.Uint32:
                // ToUint32's in-range lane spares a value in [2^31, 2^32) the bit-level slow path of ToInt32.
                WriteInt32(block, byteIndex, (int) TypeConverter.ToUint32(value), littleEndian);
                return;
            // Floating point: NaN encoding is implementation-defined per spec.
            case TypedArrayElementType.Float16:
#if SUPPORTS_HALF
                WriteInt16(block, byteIndex, BitConverter.HalfToInt16Bits((Half) value), littleEndian);
#else
                Throw.NotImplementedException("Float16/Half type is not supported in this build");
#endif
                return;
            case TypedArrayElementType.Float32:
                WriteInt32(block, byteIndex, BitConverter.SingleToInt32Bits((float) value), littleEndian);
                return;
            case TypedArrayElementType.Float64:
                WriteInt64(block, byteIndex, BitConverter.DoubleToInt64Bits(value), littleEndian);
                return;
            default:
                Throw.ArgumentOutOfRangeException(nameof(type), type.ToString());
                return;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteInt16(byte[] block, int byteIndex, short value, bool littleEndian)
    {
        var dest = block.AsSpan(byteIndex);
        if (littleEndian)
        {
            BinaryPrimitives.WriteInt16LittleEndian(dest, value);
        }
        else
        {
            BinaryPrimitives.WriteInt16BigEndian(dest, value);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteInt64(byte[] block, int byteIndex, long value, bool littleEndian)
    {
        var dest = block.AsSpan(byteIndex);
        if (littleEndian)
        {
            BinaryPrimitives.WriteInt64LittleEndian(dest, value);
        }
        else
        {
            BinaryPrimitives.WriteInt64BigEndian(dest, value);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteInt32(byte[] block, int byteIndex, int value, bool littleEndian)
    {
        var dest = block.AsSpan(byteIndex);
        if (littleEndian)
        {
            BinaryPrimitives.WriteInt32LittleEndian(dest, value);
        }
        else
        {
            BinaryPrimitives.WriteInt32BigEndian(dest, value);
        }
    }

    internal void Resize(uint newByteLength)
    {
        if (_arrayBufferMaxByteLength is null)
        {
            Throw.TypeError(_engine.Realm);
        }

        if (newByteLength > _arrayBufferMaxByteLength)
        {
            Throw.RangeError(_engine.Realm);
        }

        var oldBlock = _arrayBufferData ?? [];
        var newBlock = CreateByteDataBlock(_engine.Realm, newByteLength);
        var copyLength = System.Math.Min(newByteLength, ArrayBufferByteLength);

        System.Array.Copy(oldBlock, newBlock, copyLength);
        _arrayBufferData = newBlock;
    }

    internal void AssertNotDetached()
    {
        if (IsDetachedBuffer)
        {
            Throw.TypeError(_engine.Realm, "ArrayBuffer has been detached");
        }
    }

    /// <summary>
    /// https://tc39.es/proposal-immutable-arraybuffer/#sec-isimmutablebuffer
    /// </summary>
    internal void AssertNotImmutable()
    {
        if (IsImmutableBuffer)
        {
            Throw.TypeError(_engine.Realm, "Cannot modify an immutable ArrayBuffer");
        }
    }
}
