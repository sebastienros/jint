using System.Globalization;
using System.Runtime.CompilerServices;
using Jint.Native.ArrayBuffer;
using Jint.Native.Number;
using Jint.Native.Object;
using Jint.Native.TypedArray;
using Jint.Runtime;
using Jint.Runtime.Descriptors;

namespace Jint.Native;

public sealed class JsTypedArray : ObjectInstance
{
    internal const uint LengthAuto = uint.MaxValue;

    internal readonly TypedArrayContentType _contentType;
    internal readonly TypedArrayElementType _arrayElementType;
    internal JsArrayBuffer _viewedArrayBuffer;
    internal uint _byteLength;
    internal int _byteOffset;
    private readonly Intrinsics _intrinsics;
    internal uint _arrayLength;

    internal JsTypedArray(
        Engine engine,
        Intrinsics intrinsics,
        TypedArrayElementType type,
        uint length) : base(engine)
    {
        _type |= InternalTypes.ExoticGet;
        _intrinsics = intrinsics;
        _viewedArrayBuffer = new JsArrayBuffer(engine, []);

        _arrayElementType = type;
        _contentType = type != TypedArrayElementType.BigInt64 && type != TypedArrayElementType.BigUint64
            ? TypedArrayContentType.Number
            : TypedArrayContentType.BigInt;

        _arrayLength = length;
    }

    public JsValue this[int index]
    {
        get => IntegerIndexedElementGet(index);
        set => IntegerIndexedElementSet(index, value);
    }

    public JsValue this[uint index]
    {
        get => IntegerIndexedElementGet(index);
        set => IntegerIndexedElementSet(index, value);
    }

    public uint Length => GetLength();

    internal uint GetLength(ArrayBufferOrder order = ArrayBufferOrder.Unordered)
    {
        var record = IntrinsicTypedArrayPrototype.MakeTypedArrayWithBufferWitnessRecord(this, order);
        return record.IsTypedArrayOutOfBounds ? 0 : record.TypedArrayLength;
    }

    /// <summary>
    /// What <c>[[Get]]("length")</c> answers, without a call of the getter, while that getter is the original one:
    /// https://tc39.es/ecma262/#sec-get-%typedarray%.prototype.length. Declines, having done nothing, when this array or
    /// its prototype has a <c>length</c> of its own, when the getter was replaced, and for an instance of a subclass.
    /// </summary>
    internal bool TryReadLength(out uint length)
    {
        if (_prototype is ConcreteTypedArrayPrototype { InheritsOriginalLength: true }
            && (_properties is null || ProbeOwnPropertyChecked(CommonProperties.Length) == OwnPropertyProbe.Missing))
        {
            length = GetLength(ArrayBufferOrder.SeqCst);
            return true;
        }

        length = 0;
        return false;
    }

    /// <summary>
    /// The bytes of the buffer that this view covers now, from its own byte offset. There are none once the buffer is detached
    /// or ends before the view does. The span is a window onto the buffer, so a caller that keeps the bytes copies them.
    /// </summary>
    internal Span<byte> GetViewedBytes()
    {
        var record = IntrinsicTypedArrayPrototype.MakeTypedArrayWithBufferWitnessRecord(this, ArrayBufferOrder.Unordered);
        return record.IsTypedArrayOutOfBounds
            ? default
            : _viewedArrayBuffer._arrayBufferData.AsSpan(_byteOffset, (int) record.TypedArrayByteLength);
    }

    public override bool PreventExtensions()
    {
        if (!IsTypedArrayFixedLength)
        {
            return false;
        }

        return base.PreventExtensions();
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-istypedarrayfixedlength
    /// </summary>
    private bool IsTypedArrayFixedLength
    {
        get
        {
            if (_arrayLength == LengthAuto)
            {
                return false;
            }

            var buffer = _viewedArrayBuffer;
            if (!buffer.IsFixedLengthArrayBuffer && !buffer.IsSharedArrayBuffer)
            {
                return false;
            }

            return true;
        }
    }

    internal override bool IsIntegerIndexedArray => true;

    /// <summary>
    /// https://tc39.es/ecma262/#sec-allocatetypedarraybuffer
    /// </summary>
    internal void AllocateTypedArrayBuffer(ulong len)
    {
        var elementSize = _arrayElementType.GetElementSize();
        var byteLength = elementSize * len;

        var data = _intrinsics.ArrayBuffer.AllocateArrayBuffer(_intrinsics.ArrayBuffer, byteLength);

        _byteLength = (uint) byteLength;
        _arrayLength = (uint) len;
        _viewedArrayBuffer = data;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool HasProperty(long numericIndex)
    {
        return IsValidIntegerIndex(numericIndex);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-integer-indexed-exotic-objects-hasproperty-p
    /// </summary>
    public override bool HasProperty(JsValue property)
    {
        var numericIndex = TypeConverter.CanonicalNumericIndexString(property);
        if (numericIndex is not null)
        {
            return IsValidIntegerIndex(numericIndex.Value);
        }

        return base.HasProperty(property);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-integer-indexed-exotic-objects-getownproperty-p
    /// </summary>
    public override PropertyDescriptor GetOwnProperty(JsValue property)
    {
        var numericIndex = TypeConverter.CanonicalNumericIndexString(property);
        if (numericIndex is not null)
        {
            var value = IntegerIndexedElementGet(numericIndex.Value);
            if (value.IsUndefined())
            {
                return PropertyDescriptor.Undefined;
            }

            // https://tc39.es/proposal-immutable-arraybuffer/#sec-typedarray-getownproperty
            var flags = _viewedArrayBuffer.IsImmutableBuffer
                ? PropertyFlag.OnlyEnumerable
                : PropertyFlag.ConfigurableEnumerableWritable;
            return new PropertyDescriptor(value, flags);
        }

        return base.GetOwnProperty(property);
    }

    /// <summary>
    /// Integer-index existence and enumerability straight from the buffer witness, without the element
    /// read and the <see cref="PropertyDescriptor"/> that
    /// <see cref="GetOwnProperty(JsValue)"/> allocates per key. Enumerating a typed array
    /// (for-in, Object.keys/values/entries, Object.assign, spread, JSON.stringify) previously built one
    /// CEW descriptor and decoded one element per index purely to test it.
    /// </summary>
    /// <remarks>
    /// Agreement with <see cref="GetOwnProperty(JsValue)"/> is exact: for a canonical numeric index that
    /// method reports the property absent exactly when <c>IntegerIndexedElementGet</c> yields
    /// <c>undefined</c>, which it does exactly when <see cref="IsValidIntegerIndex(double)"/> is false (a
    /// valid index always decodes to a number or a BigInt, never <c>undefined</c>), and otherwise builds
    /// an enumerable descriptor, immutable buffer or not. Detached, out-of-bounds and
    /// length-tracking buffers are all covered because <c>IsValidIntegerIndex</c> is the same witness the
    /// element read consults. Non-index keys keep the ordinary lookup.
    /// </remarks>
    protected internal override OwnPropertyProbe ProbeOwnProperty(JsValue property)
    {
        var numericIndex = TypeConverter.CanonicalNumericIndexString(property);
        if (numericIndex is not null)
        {
            return IsValidIntegerIndex(numericIndex.Value)
                ? OwnPropertyProbe.Enumerable
                : OwnPropertyProbe.Missing;
        }

        return base.ProbeOwnProperty(property);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-integer-indexed-exotic-objects-get-p-receiver
    /// </summary>
    public override JsValue Get(JsValue property, JsValue receiver)
    {
        var numericIndex = TypeConverter.CanonicalNumericIndexString(property);
        if (numericIndex is not null)
        {
            return IntegerIndexedElementGet(numericIndex.Value);
        }

        return base.Get(property, receiver);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-integer-indexed-exotic-objects-set-p-v-receiver
    /// </summary>
    public override bool Set(JsValue property, JsValue value, JsValue receiver)
    {
        var numericIndex = TypeConverter.CanonicalNumericIndexString(property);
        if (numericIndex is not null)
        {
            // https://tc39.es/proposal-immutable-arraybuffer/#sec-typedarray-set
            // Refused before the value is converted, whatever the receiver and even out of bounds.
            if (_viewedArrayBuffer.IsImmutableBuffer)
            {
                return false;
            }

            if (ReferenceEquals(this, receiver))
            {
                IntegerIndexedElementSet(numericIndex.Value, value);
                return true;
            }

            if (!IsValidIntegerIndex(numericIndex.Value))
            {
                return true;
            }
        }

        return base.Set(property, value, receiver);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-typedarray-defineownproperty
    /// </summary>
    public override bool DefineOwnProperty(JsValue property, PropertyDescriptor desc)
    {
        var numericIndex = TypeConverter.CanonicalNumericIndexString(property);
        if (numericIndex is not null)
        {
            if (!IsValidIntegerIndex(numericIndex.Value))
            {
                return false;
            }

            // https://tc39.es/proposal-immutable-arraybuffer/#sec-typedarray-defineownproperty
            // The current descriptor is neither configurable nor writable, so validation accepts only a
            // restatement of it, and refuses a new value even when it would convert to the current one.
            if (_viewedArrayBuffer.IsImmutableBuffer)
            {
                return ValidateAndApplyPropertyDescriptor(this, property, extensible: false, desc, GetOwnProperty(property));
            }

            if (desc is { ConfigurableSet: true, Configurable: false })
            {
                return false;
            }

            if (desc is { EnumerableSet: true, Enumerable: false })
            {
                return false;
            }

            if (desc.IsAccessorDescriptor())
            {
                return false;
            }

            if (desc is { WritableSet: true, Writable: false })
            {
                return false;
            }

            // Writing the element is conditional on the descriptor actually having a [[Value]] field.
            // A descriptor that only restates the attributes an integer index already has -
            // Object.defineProperty(ta, 0, {}) or { configurable: true } - validates and succeeds
            // without touching the buffer.
            var descValue = desc.Value;
            if (descValue is not null)
            {
                IntegerIndexedElementSet(numericIndex.Value, descValue);
            }

            return true;
        }

        return base.DefineOwnProperty(property, desc);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-integer-indexed-exotic-objects-ownpropertykeys
    /// </summary>
    public override List<JsValue> GetOwnPropertyKeys(Types types = Types.Empty | Types.String | Types.Symbol)
    {
        var keys = new List<JsValue>();
        if ((types & Types.String) != Types.Empty)
        {
            var taRecord = IntrinsicTypedArrayPrototype.MakeTypedArrayWithBufferWitnessRecord(this, ArrayBufferOrder.SeqCst);
            if (!taRecord.IsTypedArrayOutOfBounds)
            {
                var length = GetLength();
                for (uint i = 0; i < length; ++i)
                {
                    keys.Add(JsString.Create(i));
                }
            }

            if (_properties is not null)
            {
                foreach (var pair in _properties)
                {
                    keys.Add(pair.Key.Name);
                }
            }
        }

        // https://tc39.es/ecma262/#sec-getownpropertykeys keeps only the keys of the requested type
        if ((types & Types.Symbol) != Types.Empty && _symbols is not null)
        {
            foreach (var pair in _symbols)
            {
                keys.Add(pair.Key);
            }
        }

        return keys;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-integer-indexed-exotic-objects-delete-p
    /// </summary>
    public override bool Delete(JsValue property)
    {
        var numericIndex = TypeConverter.CanonicalNumericIndexString(property);
        if (numericIndex is not null)
        {
            return !IsValidIntegerIndex(numericIndex.Value);
        }

        return base.Delete(property);
    }

    // helper to prevent floating points
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private JsValue IntegerIndexedElementGet(int index)
    {
        if (!IsValidIntegerIndex(index))
        {
            return Undefined;
        }

        return DoIntegerIndexedElementGet(index);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-integerindexedelementget
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private JsValue IntegerIndexedElementGet(double index)
    {
        if (!IsValidIntegerIndex(index))
        {
            return Undefined;
        }

        return DoIntegerIndexedElementGet((int) index);
    }

    private JsValue DoIntegerIndexedElementGet(int index)
    {
        var offset = _byteOffset;
        var elementType = _arrayElementType;
        var elementSize = elementType.GetElementSize();
        var indexedPosition = index * elementSize + offset;
        var value = _viewedArrayBuffer.GetValueFromBuffer(indexedPosition, elementType, isTypedArray: true, ArrayBufferOrder.Unordered);
        if (value.Type == Types.Number)
        {
            return _arrayElementType.FitsInt32()
                ? JsNumber.Create((int) value.DoubleValue)
                : JsNumber.Create(value.DoubleValue);
        }

        return JsBigInt.Create(value.BigInteger);
    }

    // helper tot prevent floating point
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void IntegerIndexedElementSet(int index, JsValue value)
    {
        TypedArrayValue numValue = _contentType != TypedArrayContentType.BigInt
            ? TypeConverter.ToNumber(value, _engine)
            : TypeConverter.ToBigInt(value, _engine);

        if (IsValidIntegerIndex(index))
        {
            DoIntegerIndexedElementSet(index, numValue);
        }
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-integerindexedelementset
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void IntegerIndexedElementSet(double index, JsValue value)
    {
        if (_contentType != TypedArrayContentType.BigInt)
        {
            var numValue = TypeConverter.ToNumber(value, _engine);
            if (IsValidIntegerIndex(index))
            {
                DoIntegerIndexedElementSet((int) index, numValue);
            }
        }
        else
        {
            var numValue = TypeConverter.ToBigInt(value, _engine);
            if (IsValidIntegerIndex(index))
            {
                DoIntegerIndexedElementSet((int) index, numValue);
            }
        }
    }

    internal void DoIntegerIndexedElementSet(int index, TypedArrayValue numValue)
    {
        var offset = _byteOffset;
        var elementType = _arrayElementType;
        var elementSize = elementType.GetElementSize();
        var indexedPosition = index * elementSize + offset;

        // https://tc39.es/proposal-immutable-arraybuffer/#sec-integerindexedelementset
        _viewedArrayBuffer.AssertNotImmutable();

        _viewedArrayBuffer.SetValueInBuffer(indexedPosition, elementType, numValue, true, ArrayBufferOrder.Unordered);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-isvalidintegerindex
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool IsValidIntegerIndex(double index)
    {
        if (_viewedArrayBuffer.IsDetachedBuffer)
        {
            return false;
        }

        if (!TypeConverter.IsIntegralNumber(index))
        {
            return false;
        }

        if (NumberInstance.IsNegativeZero(index))
        {
            return false;
        }

        return IsValidIntegerIndex((int) index);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-isvalidintegerindex
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool IsValidIntegerIndex(int index)
    {
        var buffer = _viewedArrayBuffer;
        if (buffer.IsDetachedBuffer)
        {
            return false;
        }

        // A view of fixed length was checked against its buffer when it was created, and a buffer of fixed length that
        // is not detached is as long as it was then, so the view cannot be out of bounds.
        if (_arrayLength != LengthAuto && buffer.IsFixedLengthArrayBuffer)
        {
            return (uint) index < _arrayLength;
        }

        var taRecord = IntrinsicTypedArrayPrototype.MakeTypedArrayWithBufferWitnessRecord(this, ArrayBufferOrder.Unordered);
        if (taRecord.IsTypedArrayOutOfBounds)
        {
            return false;
        }

        var length = taRecord.TypedArrayLength;
        if (index < 0 || index >= length)
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-typedarraygetelement for a Number key that is a valid index of an array whose
    /// content type is Number. Declines everything else, having done nothing, for the ordinary [[Get]].
    /// </summary>
    internal bool TryReadNumber(double index, out double value)
    {
        if (!TryGetNumberPosition(index, out var position))
        {
            value = 0;
            return false;
        }

        value = _viewedArrayBuffer.RawBytesToNumber(_arrayElementType, position, BitConverter.IsLittleEndian);
        if (double.IsNaN(value))
        {
            // The one NaN that a JsNumber holds, so that no payload travels on in an unboxed number.
            value = double.NaN;
        }

        return true;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-typedarraysetelement for a Number key that is a valid index of an array whose
    /// content type is Number, and a value that is a Number already, so that nothing is converted. Declines everything
    /// else, having done nothing, for the ordinary [[Set]], which also refuses an immutable buffer.
    /// </summary>
    internal bool TryWriteNumber(double index, double value)
    {
        if (_viewedArrayBuffer.IsImmutableBuffer || !TryGetNumberPosition(index, out var position))
        {
            return false;
        }

        _viewedArrayBuffer.SetNumberInBuffer(position, _arrayElementType, value, BitConverter.IsLittleEndian);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryGetNumberPosition(double index, out int position)
    {
        // The key -0 stands for the string "0", and compares equal to it here.
        var integer = (int) index;
        if (integer != index || _contentType != TypedArrayContentType.Number || !IsValidIntegerIndex(integer))
        {
            position = 0;
            return false;
        }

        position = integer * _arrayElementType.GetElementSize() + _byteOffset;
        return true;
    }

    internal T[] ToNativeArray<T>()
    {
        if (typeof(T) == typeof(byte) && _arrayElementType == TypedArrayElementType.Uint8)
        {
            var result = GetViewedBytes().ToArray() as T[];
            if (result != null)
            {
                return result;
            }
        }

        var conversionType = typeof(T);
        var elementSize = _arrayElementType.GetElementSize();
        var byteOffset = _byteOffset;
        var buffer = _viewedArrayBuffer;

        var array = new T[GetLength()];
        for (var i = 0; i < array.Length; ++i)
        {
            var indexedPosition = i * elementSize + byteOffset;
            var value = buffer.RawBytesToNumeric(_arrayElementType, indexedPosition, BitConverter.IsLittleEndian);
            array[i] = (T) Convert.ChangeType(value, conversionType, CultureInfo.InvariantCulture);
        }

        return array;
    }
}
