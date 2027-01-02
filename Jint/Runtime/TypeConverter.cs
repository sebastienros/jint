using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using Jint.Native;
using Jint.Native.Number;
using Jint.Native.Object;
using Jint.Native.String;
using Jint.Native.Symbol;
using Jint.Runtime.Interop;
using Jint.Extensions;

namespace Jint.Runtime;

public static class TypeConverter
{
    private static readonly string[] intToString = new string[1024];
    private static readonly string[] charToString = new string[256];

    private static readonly BigInteger s_bigInt2Pow64 = BigInteger.Pow(2, 64);
    private static readonly BigInteger s_bigInt2Pow63 = BigInteger.Pow(2, 63);

    static TypeConverter()
    {
        for (var i = 0; i < intToString.Length; ++i)
        {
            intToString[i] = i.ToString(CultureInfo.InvariantCulture);
        }

        for (var i = 0; i < charToString.Length; ++i)
        {
            var c = (char) i;
            charToString[i] = c.ToString();
        }
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-toprimitive
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue ToPrimitive(JsValue input, Types preferredType = Types.Empty)
    {
        return input is not ObjectInstance oi
            ? input
            : ToPrimitiveObjectInstance(oi, preferredType);
    }

    private static JsValue ToPrimitiveObjectInstance(ObjectInstance oi, Types preferredType)
    {
        // The third leaf-lane assertion point, and the only one a *well-behaved* user conversion
        // reaches: JintCallStack.Push and the JavaScriptException constructor both need the
        // valueOf/toString to nest a call or throw, so a trivial one slipped past the audit
        // entirely. Converting an object to a primitive always means asking script-supplied code,
        // which is precisely what a frameless built-in must not do — every shipped Leaf shape
        // guards its receiver and arguments to Number/String/Date, none of which land here.
        Native.Function.LeafCallGuard.AssertNotInLeafCall("an object-to-primitive conversion (TypeConverter.ToPrimitive)");

        var exoticToPrim = oi.GetMethod(GlobalSymbolRegistry.ToPrimitive);
        if (exoticToPrim is not null)
        {
            var hint = preferredType switch
            {
                Types.String => JsString.StringString,
                Types.Number => JsString.NumberString,
                _ => JsString.DefaultString
            };

            // see CallConversion
            var engine = oi.Engine;
            var node = engine._lastSyntaxElement;
            var str = exoticToPrim.Call(oi, hint);
            engine._lastSyntaxElement = node;
            if (str.IsPrimitive())
            {
                return str;
            }

            if (str.IsObject())
            {
                Throw.TypeError(engine.Realm, "Cannot convert object to primitive value");
            }
        }

        return OrdinaryToPrimitive(oi, preferredType == Types.Empty ? Types.Number : preferredType);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-ordinarytoprimitive
    /// </summary>
    internal static JsValue OrdinaryToPrimitive(ObjectInstance input, Types hint = Types.Empty)
    {
        JsString property1;
        JsString property2;

        if (hint == Types.String)
        {
            property1 = (JsString) "toString";
            property2 = (JsString) "valueOf";
        }
        else if (hint == Types.Number)
        {
            property1 = (JsString) "valueOf";
            property2 = (JsString) "toString";
        }
        else
        {
            Throw.TypeError(input.Engine.Realm);
            return null;
        }

        var result = CallConversion(input, property1) ?? CallConversion(input, property2);
        if (result is null)
        {
            Throw.TypeError(input.Engine.Realm);
        }

        return result;
    }

    /// <summary>
    /// Calls <c>valueOf</c> or <c>toString</c>: a primitive, or null when there is no such method or it gives an object.
    /// Both the getter and the method may be script, which moves the node errors are reported at. What fails after
    /// either belongs to whoever asked for the conversion, so the node is put back after each.
    /// </summary>
    private static JsValue? CallConversion(ObjectInstance input, JsString property)
    {
        var engine = input.Engine;
        var node = engine._lastSyntaxElement;

        var method = input.Get(property) as ICallable;
        engine._lastSyntaxElement = node;
        if (method is null)
        {
            return null;
        }

        var value = method.Call(input, Arguments.Empty);
        engine._lastSyntaxElement = node;
        return value.IsPrimitive() ? value : null;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-toboolean
    /// </summary>
    public static bool ToBoolean(JsValue o) => o.ToBoolean();

    /// <summary>
    /// https://tc39.es/ecma262/#sec-tonumeric
    /// </summary>
    public static JsValue ToNumeric(JsValue value)
    {
        if (value.IsNumber() || value.IsBigInt())
        {
            return value;
        }

        // fast path for Date objects - avoid expensive ToPrimitive chain
        // (Symbol.toPrimitive lookup → exotic call → OrdinaryToPrimitive → valueOf)
        if (value is JsDate jsDate)
        {
            return jsDate._dateValue.ToJsValue();
        }

        var primValue = ToPrimitive(value, Types.Number);
        if (primValue.IsBigInt())
        {
            return primValue;
        }

        return ToNumber(primValue);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-tonumber
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double ToNumber(JsValue o)
    {
        return o.IsNumber()
            ? ((JsNumber) o)._value
            : ToNumberUnlikely(o);
    }

    /// <summary>
    /// <see cref="ToNumber(JsValue)"/> for a caller that knows its engine: it fails with a <see cref="JavaScriptException"/>,
    /// also where a host is the caller.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static double ToNumber(JsValue o, Engine engine)
    {
        return o.IsNumber()
            ? ((JsNumber) o)._value
            : ToNumberUnlikely(o, engine);
    }

    private static double ToNumberUnlikely(JsValue o, Engine engine)
    {
        var primitive = ToPrimitive(o, Types.Number);
        if (primitive.IsSymbol() || primitive.IsBigInt())
        {
            Throw.TypeError(engine.Realm, NotANumber(primitive._type & ~InternalTypes.InternalFlags));
        }

        return ToNumber(primitive);
    }

    private static string NotANumber(InternalTypes type) => "Cannot convert a " + type + " value to a number";

    private static double ToNumberUnlikely(JsValue o)
    {
        var type = o._type & ~InternalTypes.InternalFlags;

        switch (type)
        {
            case InternalTypes.Undefined:
                return double.NaN;
            case InternalTypes.Null:
                return 0;
            case InternalTypes.Boolean:
                return ((JsBoolean) o)._value ? 1 : 0;
            case InternalTypes.String:
                return ToNumber(o.ToString());
            case InternalTypes.Symbol:
            case InternalTypes.BigInt:
            case InternalTypes.Empty:
                // TODO proper TypeError would require Engine instance and a lot of API changes
                Throw.TypeErrorNoEngine(NotANumber(type));
                return 0;
            default:
                return ToNumber(ToPrimitive(o, Types.Number));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsNumber ToJsNumber(JsValue o)
    {
        return o.IsNumber() ? (JsNumber) o : ToJsNumberUnlikely(o);
    }

    private static JsNumber ToJsNumberUnlikely(JsValue o)
    {
        var type = o._type & ~InternalTypes.InternalFlags;

        switch (type)
        {
            case InternalTypes.Undefined:
                return JsNumber.DoubleNaN;
            case InternalTypes.Null:
                return JsNumber.PositiveZero;
            case InternalTypes.Boolean:
                return ((JsBoolean) o)._value ? JsNumber.PositiveOne : JsNumber.PositiveZero;
            case InternalTypes.String:
                return new JsNumber(ToNumber(o.ToString()));
            case InternalTypes.Symbol:
            case InternalTypes.BigInt:
            case InternalTypes.Empty:
                // TODO proper TypeError would require Engine instance and a lot of API changes
                Throw.TypeErrorNoEngine(NotANumber(type));
                return JsNumber.PositiveZero;
            default:
                return new JsNumber(ToNumber(ToPrimitive(o, Types.Number)));
        }
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-stringtonumber
    /// </summary>
    private static double ToNumber(string input)
    {
        if (input.Length == 0)
        {
            return 0;
        }

        var firstChar = input[0];
        if (input.Length == 1)
        {
            // StrWhiteSpace is what a one-character string may be made entirely of, so the answer for a
            // lone space is the empty string's 0. Asking char.IsWhiteSpace here instead read a lone U+FEFF
            // as NaN and a lone U+0085 as 0, which is both directions of the same mistake.
            if (firstChar is >= '0' and <= '9')
            {
                return firstChar - '0';
            }

            return firstChar.IsJsWhiteSpace() ? 0 : double.NaN;
        }

        input = StringPrototype.TrimEx(input);
        if (input.Length == 0)
        {
            return 0;
        }
        firstChar = input[0];

        // No AllowLeadingWhite or AllowTrailingWhite. TrimEx has already removed every character the spec
        // lets pad a StringNumericLiteral, and the framework's own white space is a subset of that set, so
        // the two styles can no longer admit anything: all they did was apply a second, differently spelled
        // padding policy behind the one this lane had already settled.
        const NumberStyles NumberStyles = NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign |
                                          NumberStyles.AllowExponent;

        // The last character has to be a decimal digit before long.TryParse sees the string. The framework's
        // integer parser ends a number at a U+0000 and accepts however many follow it, the way a C string
        // terminates, and no NumberStyles flag turns that off - while U+0000 is category Cc and in neither
        // WhiteSpace nor LineTerminator, so it pads a StringNumericLiteral under no reading of the grammar.
        // Everything this fast path may legally read ends in a digit bar the "12." spelling with an empty
        // fraction, which the general lane below reads to the same value.
        if (input[input.Length - 1] is >= '0' and <= '9'
            && long.TryParse(input, NumberStyles, CultureInfo.InvariantCulture, out var longValue))
        {
            return longValue == 0 && firstChar == '-' ? -0.0 : longValue;
        }

        if (input.Length is 8 or 9)
        {
            switch (input)
            {
                case "+Infinity":
                case "Infinity":
                    return double.PositiveInfinity;
                case "-Infinity":
                    return double.NegativeInfinity;
            }

            if (input.EndsWith("infinity", StringComparison.OrdinalIgnoreCase))
            {
                // we don't accept other that case-sensitive
                return double.NaN;
            }
        }

        double n;
        char ch;

        if (input.Length > 2 && firstChar == '0' && (ch = (char) (input[1] | 0x20)).IsInRange('b', 'x'))
        {
            var fromBase = ch switch
            {
                'x' => 16,
                'o' => 8,
                'b' => 2,
                _ => 0
            };

            if (fromBase > 0)
            {
                return NumberParser.TryParseRadixInteger(input.AsSpan(2), fromBase, exact: true, out n)
                    ? n
                    : double.NaN;
            }
        }

        // Not double.TryParse: .NET Framework's is not IEEE correctly-rounded, fails rather than
        // saturating on overflow, and loses the sign of a negative zero, so Number('...') would answer
        // three different questions depending on which target framework an embedder loaded.
        return NumberParser.TryParseDouble(input.AsSpan(), out n) ? n : double.NaN;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-tolength
    /// </summary>
    public static ulong ToLength(JsValue o)
    {
        var len = ToInteger(o);
        if (len <= 0)
        {
            return 0;
        }

        return (ulong) Math.Min(len, NumberConstructor.MaxSafeInteger);
    }


    /// <summary>
    /// https://tc39.es/ecma262/#sec-tointegerorinfinity
    /// </summary>
    public static double ToIntegerOrInfinity(JsValue argument)
    {
        var number = ToNumber(argument);
        if (double.IsNaN(number) || number == 0)
        {
            return 0;
        }

        if (double.IsInfinity(number))
        {
            return number;
        }

        // Step 4 is truncate(ℝ(number)) over the reals, so the result must stay a double the whole way.
        // Routing it through `long` silently corrupted every magnitude past 2^63: an out-of-range
        // double-to-integer conversion saturates to long.MaxValue on .NET Core and is *unspecified* on
        // .NET Framework, where it yields long.MinValue — so `[1,2,3].includes(1, 1e20)` came back with
        // a large negative index there and a positive one here, from the same source. Math.Truncate is
        // exact at any magnitude and is the same round-toward-zero this open-coded abs/floor/negate was
        // spelling out for the in-range case.
        // The zero of the reals has no sign, but Math.Truncate(-0.5) is -0.0; adding +0.0 makes that +0.0 and changes
        // no other value.
        return Math.Truncate(number) + 0.0;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-toabsoluteindex
    /// </summary>
    /// <remarks>
    /// The answer can be out of range, or infinite, so compare it before casting it. A length is at most 2^53 - 1, which
    /// makes every answer that is in range exact.
    /// </remarks>
    internal static double ToAbsoluteIndex(JsValue value, ulong length)
    {
        var integer = ToIntegerOrInfinity(value);
        return integer < 0 ? (long) length + integer : integer;
    }

    /// <summary>
    /// The result of clamping an integer or an infinity between 0 and <paramref name="length"/>.
    /// </summary>
    internal static ulong ClampIndex(double index, ulong length)
    {
        // Compared before the cast: a number outside the range of an integer type has no defined value in it. The cast goes
        // through long because the direct one to ulong costs enough to show in indexOf of a short string.
        return index <= 0 ? 0 : index >= (long) length ? length : (ulong) (long) index;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-toclampedindex
    /// </summary>
    internal static ulong ToClampedIndex(JsValue value, ulong length) => ClampIndex(ToAbsoluteIndex(value, length), length);

    /// <summary>
    /// The start and the end of a range, as <c>slice</c> and <c>fill</c> read them: an undefined end is the length.
    /// </summary>
    internal static void ToClampedRange(JsValue start, JsValue end, ulong length, out ulong from, out ulong to)
    {
        from = ToClampedIndex(start, length);
        to = end.IsUndefined() ? length : ToClampedIndex(end, length);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-tointeger
    /// </summary>
    public static double ToInteger(JsValue o)
    {
        return ToInteger(ToNumber(o));
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-tointeger
    /// </summary>
    internal static double ToInteger(double number)
    {
        if (double.IsNaN(number))
        {
            return 0;
        }

        if (number == 0 || double.IsInfinity(number))
        {
            return number;
        }

        if (number is >= long.MinValue and <= long.MaxValue)
        {
            return (long) number;
        }

        var integer = Math.Floor(Math.Abs(number));
        if (number < 0)
        {
            integer *= -1;
        }

        return integer;
    }

    internal static int DoubleToInt32Slow(double o)
    {
        // Computes the integral value of the number mod 2^32.

        var doubleBits = BitConverter.DoubleToInt64Bits(o);
        var sign = (int) (doubleBits >> 63); // 0 if positive, -1 if negative
        var exponent = (int) ((doubleBits >> 52) & 0x7FF) - 1023;

        if ((uint) exponent >= 84)
        {
            // Anything with an exponent that is negative or >= 84 will convert to zero.
            // This includes infinities and NaNs, which have exponent = 1024
            // The 84 comes from 52 (bits in double mantissa) + 32 (bits in integer)
            return 0;
        }

        var mantissa = (doubleBits & 0xFFFFFFFFFFFFFL) | 0x10000000000000L;
        var int32Value = exponent >= 52 ? (int) (mantissa << (exponent - 52)) : (int) (mantissa >> (52 - exponent));

        return (int32Value + sign) ^ sign;
    }

    /// <summary>
    /// http://www.ecma-international.org/ecma-262/5.1/#sec-9.5
    /// </summary>
    internal static int ToInt32(double value)
    {
        if (value is >= int.MinValue and <= int.MaxValue)
        {
            // Double-to-int cast truncates toward zero, matching the spec in this range
            return (int) value;
        }

        return DoubleToInt32Slow(value);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-touint32
    /// </summary>
    internal static uint ToUint32(double value)
    {
        if (value is >= 0.0 and <= uint.MaxValue)
        {
            // Double-to-uint cast is correct in this range
            return (uint) value;
        }

        return (uint) DoubleToInt32Slow(value);
    }

    /// <summary>
    /// http://www.ecma-international.org/ecma-262/5.1/#sec-9.5
    /// </summary>
    public static int ToInt32(JsValue o)
    {
        if (o._type == InternalTypes.Integer)
        {
            return o.AsInteger();
        }

        return ToInt32(ToNumber(o));
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-touint32
    /// </summary>
    public static uint ToUint32(JsValue o)
    {
        if (o._type == InternalTypes.Integer)
        {
            return (uint) o.AsInteger();
        }

        var doubleVal = ToNumber(o);
        if (doubleVal is >= 0.0 and <= uint.MaxValue)
        {
            // Double-to-uint cast is correct in this range
            return (uint) doubleVal;
        }

        return (uint) DoubleToInt32Slow(doubleVal);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-touint16
    /// </summary>
    public static ushort ToUint16(JsValue o)
    {
        if (o._type == InternalTypes.Integer)
        {
            var integer = o.AsInteger();
            if (integer is >= 0 and <= ushort.MaxValue)
            {
                return (ushort) integer;
            }
        }

        // The low 16 bits of ToInt32 (the value modulo 2^32) are the value modulo 2^16. A CLR (ushort) cast of
        // the double itself is not: from .NET 11 it saturates, so -1 became 0 rather than 65535.
        return (ushort) ToInt32(ToNumber(o));
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-toint16
    /// </summary>
    internal static double ToInt16(JsValue o)
    {
        return o._type == InternalTypes.Integer
            ? (short) o.AsInteger()
            : (short) ToInt32(ToNumber(o));
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-toint8
    /// </summary>
    internal static double ToInt8(JsValue o)
    {
        return o._type == InternalTypes.Integer
            ? (sbyte) o.AsInteger()
            : (sbyte) ToInt32(ToNumber(o));
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-touint8
    /// </summary>
    internal static double ToUint8(JsValue o)
    {
        return o._type == InternalTypes.Integer
            ? (byte) o.AsInteger()
            : (byte) ToInt32(ToNumber(o));
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-touint8clamp
    /// </summary>
    internal static byte ToUint8Clamp(JsValue o)
    {
        if (o._type == InternalTypes.Integer)
        {
            var intValue = o.AsInteger();
            if (intValue is > -1 and < 256)
            {
                return (byte) intValue;
            }
        }

        return ToUint8ClampUnlikely(o);
    }

    private static byte ToUint8ClampUnlikely(JsValue o)
    {
        var number = ToNumber(o);
        if (double.IsNaN(number))
        {
            return 0;
        }

        if (number <= 0)
        {
            return 0;
        }

        if (number >= 255)
        {
            return 255;
        }

        var f = Math.Floor(number);
        if (f + 0.5 < number)
        {
            return (byte) (f + 1);
        }

        if (number < f + 0.5)
        {
            return (byte) f;
        }

        if (f % 2 != 0)
        {
            return (byte) (f + 1);
        }

        return (byte) f;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-tobigint
    /// </summary>
    public static BigInteger ToBigInt(JsValue value)
    {
        return value is JsBigInt bigInt
            ? bigInt._value
            : ToBigIntUnlikely(value, engine: null);
    }

    /// <summary>
    /// <see cref="ToBigInt(JsValue)"/> for a caller that knows its engine: it fails with a <see cref="JavaScriptException"/>,
    /// also where a host is the caller.
    /// </summary>
    internal static BigInteger ToBigInt(JsValue value, Engine engine)
    {
        return value is JsBigInt bigInt
            ? bigInt._value
            : ToBigIntUnlikely(value, engine);
    }

    private static BigInteger ToBigIntUnlikely(JsValue value, Engine? engine)
    {
        var prim = ToPrimitive(value, Types.Number);
        switch (prim.Type)
        {
            case Types.BigInt:
                return ((JsBigInt) prim)._value;
            case Types.Boolean:
                return ((JsBoolean) prim)._value ? BigInteger.One : BigInteger.Zero;
            case Types.String:
                return StringToBigInt(prim.ToString(), engine);
            default:
                ThrowNotABigInt(prim.Type, engine);
                return BigInteger.One;
        }
    }

    public static JsBigInt ToJsBigInt(JsValue value)
    {
        return value as JsBigInt ?? ToJsBigIntUnlikely(value);
    }

    private static JsBigInt ToJsBigIntUnlikely(JsValue value)
    {
        var prim = ToPrimitive(value, Types.Number);
        switch (prim.Type)
        {
            case Types.BigInt:
                return (JsBigInt) prim;
            case Types.Boolean:
                return ((JsBoolean) prim)._value ? JsBigInt.One : JsBigInt.Zero;
            case Types.String:
                return new JsBigInt(StringToBigInt(prim.ToString(), engine: null));
            default:
                ThrowNotABigInt(prim.Type, engine: null);
                return JsBigInt.One;
        }
    }

    private static void ThrowNotABigInt(Types type, Engine? engine)
    {
        var message = "Cannot convert a " + type + " to a BigInt";
        if (engine is null)
        {
            Throw.TypeErrorNoEngine(message);
        }

        Throw.TypeError(engine.Realm, message);
    }

    private static BigInteger StringToBigInt(string str, Engine? engine)
    {
        if (!TryStringToBigInt(str, out var result))
        {
            var message = "Cannot convert " + str + " to a BigInt";
            if (engine is null)
            {
                Throw.SyntaxErrorNoEngine(message);
            }

            Throw.SyntaxError(engine.Realm, message, engine.GetLastSyntaxElement()?.Location ?? default);
        }

        return result;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-stringtobigint
    /// </summary>
    internal static bool TryStringToBigInt(string str, out BigInteger result)
    {
        // StringIntegerLiteral is StrWhiteSpace-padded, which is JavaScript's white space and not the
        // framework's: string.Trim() left a leading U+FEFF in place and took a U+0085 out.
        str = StringPrototype.TrimEx(str);

        if (str.Length == 0)
        {
            result = BigInteger.Zero;
            return true;
        }

        for (var i = 0; i < str.Length; i++)
        {
            var c = str[i];
            if (!char.IsDigit(c))
            {
                // StrIntegerLiteral ::: SignedInteger | NonDecimalIntegerLiteral, and SignedInteger takes
                // either sign: "+12" is as much a literal as "-12". The sign belongs to the decimal
                // spelling alone, and a signed non-decimal one needs no rule of its own: the 0x, 0o and
                // 0b lanes below all match at index 0, which the sign occupies.
                if (i == 0 && c is '-' or '+')
                {
                    continue;
                }

                if (i != 1 && Character.IsHexDigit(c))
                {
                    // ok
                    continue;
                }

                if (i == 1 && (Character.IsDecimalDigit(c) || c is 'x' or 'X' or 'b' or 'B' or 'o' or 'O'))
                {
                    // allowed, can be probably parsed
                    continue;
                }

                result = default;
                return false;
            }
        }

        // check if we can get by using plain parsing
        if (BigInteger.TryParse(str, NumberStyles.Integer, CultureInfo.InvariantCulture, out result))
        {
            return true;
        }

        if (str.Length > 2)
        {
            if (str.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                // we get better precision if we don't hit floating point parsing that is performed by Esprima
                var source = str.AsSpan(2);

                var c = source[0];
                if (c > 7 && Character.IsHexDigit(c))
                {
                    // ensure we get positive number
                    source = "0" + source.ToString();
                }

                if (BigInteger.TryParse(source, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out result))
                {
                    return true;
                }
            }
            else if (str.StartsWith("0o", StringComparison.OrdinalIgnoreCase) && Character.IsOctalDigit(str[2]))
            {
                // try parse large octal
                var bigInteger = new BigInteger();
                for (var i = 2; i < str.Length; i++)
                {
                    var c = str[i];
                    if (!Character.IsHexDigit(c))
                    {
                        return false;
                    }

                    bigInteger = bigInteger * 8 + c - '0';
                }

                result = bigInteger;
                return true;
            }
            else if (str.StartsWith("0b", StringComparison.OrdinalIgnoreCase) && Character.IsDecimalDigit(str[2]))
            {
                // try parse large binary
                var bigInteger = new BigInteger();
                for (var i = 2; i < str.Length; i++)
                {
                    var c = str[i];

                    if (c != '0' && c != '1')
                    {
                        // not good
                        return false;
                    }

                    bigInteger <<= 1;
                    bigInteger += c == '1' ? 1 : 0;
                }

                result = bigInteger;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-tobigint64
    /// </summary>
    internal static long ToBigInt64(BigInteger value)
    {
        var int64bit = BigIntegerModulo(value, s_bigInt2Pow64);
        if (int64bit >= s_bigInt2Pow63)
        {
            return (long) (int64bit - s_bigInt2Pow64);
        }

        return (long) int64bit;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-tobiguint64
    /// </summary>
    internal static ulong ToBigUint64(BigInteger value)
    {
        return (ulong) BigIntegerModulo(value, s_bigInt2Pow64);
    }

    /// <summary>
    /// Implements the JS spec modulo operation as expected.
    /// </summary>
    internal static BigInteger BigIntegerModulo(BigInteger a, BigInteger n)
    {
        return (a %= n) < 0 && n > 0 || a > 0 && n < 0 ? a + n : a;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-canonicalnumericindexstring
    /// </summary>
    internal static double? CanonicalNumericIndexString(JsValue value)
    {
        if (value is JsNumber jsNumber)
        {
            // A Number key stands for the String ToPropertyKey makes of it, and ToString(-0) is "0": only the
            // String "-0" is the canonical numeric string for -0. Adding +0 maps -0 to +0 and leaves every
            // other value, NaN included, as it is, without a branch.
            return jsNumber._value + 0d;
        }

        if (value is JsString jsString)
        {
            if (string.Equals(jsString.ToString(), "-0", StringComparison.Ordinal))
            {
                return JsNumber.NegativeZero._value;
            }

            var n = ToNumber(value);
            if (!JsValue.SameValue(ToString(n), value))
            {
                return null;
            }

            return n;
        }

        return null;
    }

    /// <summary>
    /// <see href="https://tc39.es/ecma262/#sec-toindex">ToIndex</see> — coerces <paramref name="value"/> to
    /// an integer index, raising a <c>RangeError</c> for a negative or non-integral one. Absent
    /// (<c>undefined</c>) is 0, and anything above <see cref="uint.MaxValue"/> saturates there.
    /// </summary>
    /// <param name="engine">The engine whose running realm raises the <c>RangeError</c>.</param>
    /// <param name="value">The value to coerce.</param>
    public static uint ToIndex(Engine engine, JsValue value) => ToIndex(engine.Realm, value);

    /// <summary>
    /// https://tc39.es/ecma262/#sec-toindex
    /// </summary>
    internal static uint ToIndex(Realm realm, JsValue value)
    {
        // Clamped rather than range-checked: every caller of this overload goes on to reject anything
        // larger than the buffer or view it indexes, so a saturated value produces the same RangeError
        // the real one would. A caller that instead computes with the result - the TypedArray-from-
        // ArrayBuffer constructor does - must call ToIndexLong, or the saturation silently becomes a
        // different, in-range offset.
        return (uint) Math.Min(uint.MaxValue, ToIndexLong(realm, value));
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-toindex
    /// </summary>
    /// <remarks>
    /// Returns the whole spec range, 0 to 2^53-1. Callers storing the result in a narrower field are
    /// responsible for rejecting what does not fit.
    /// </remarks>
    internal static long ToIndexLong(Realm realm, JsValue value)
    {
        if (value.IsUndefined())
        {
            return 0;
        }

        var integerIndex = ToIntegerOrInfinity(value);
        if (integerIndex < 0)
        {
            Throw.RangeError(realm, "Invalid index");
        }

        var index = ToLength(integerIndex);
        if (integerIndex != index)
        {
            Throw.RangeError(realm, "Invalid index");
        }

        return (long) index;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static string ToString(long i)
    {
        var temp = intToString;
        return (ulong) i < (ulong) temp.Length
            ? temp[i]
            : i.ToString(CultureInfo.InvariantCulture);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static string ToString(int i)
    {
        var temp = intToString;
        return (uint) i < (uint) temp.Length
            ? temp[i]
            : i.ToString(CultureInfo.InvariantCulture);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static string ToString(uint i)
    {
        var temp = intToString;
        return i < (uint) temp.Length
            ? temp[i]
            : i.ToString(CultureInfo.InvariantCulture);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static string ToString(char c)
    {
        var temp = charToString;
        return (uint) c < (uint) temp.Length
            ? temp[c]
            : c.ToString();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static string ToString(ulong i)
    {
        var temp = intToString;
        return i < (ulong) temp.Length
            ? temp[i]
            : i.ToString(CultureInfo.InvariantCulture);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static string ToString(double d)
    {
        if (CanBeStringifiedAsLong(d))
        {
            // we are dealing with integer that can be cached
            return ToString((long) d);
        }

        return NumberPrototype.ToNumberString(d);
    }

    /// <summary>The text of a small non-negative integer, which is made once; null for every other number.</summary>
    internal static string? CachedText(double d)
    {
        var integer = (int) d;
        var temp = intToString;
        return integer == d && (uint) integer < (uint) temp.Length ? temp[integer] : null;
    }

    /// <summary>
    /// Appends the text that <see cref="ToString(double)"/> gives for <paramref name="d"/>, without a string of its own.
    /// </summary>
    internal static void AppendNumber(ref ValueStringBuilder builder, double d)
    {
        if (CachedText(d) is { } cached)
        {
            builder.Append(cached);
            return;
        }

        AppendUncachedNumber(ref builder, d);
    }

    /// <summary><see cref="AppendNumber"/> for a number that <see cref="CachedText"/> has no text for.</summary>
    internal static void AppendUncachedNumber(ref ValueStringBuilder builder, double d)
    {
        if (!CanBeStringifiedAsLong(d))
        {
            NumberPrototype.AppendNumberString(ref builder, d);
            return;
        }

        // Room for a sign and the 16 digits of a safe integer: the builder formats in place only where the text fits.
        builder.EnsureCapacity(builder.Length + 20);
        builder.Append((long) d);
    }

    /// <summary>
    /// Returns true if <see cref="ToString(long)"/> can be used for the
    /// provided value <paramref name="d"/>, otherwise false.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool CanBeStringifiedAsLong(double d)
    {
        // `d % 1` is exact for every finite double, so comparing it against zero *is* the integrality
        // test — there is no rounding error for a tolerance to absorb. Comparing against one
        // (double.Epsilon * 100, i.e. ~4.94e-322) instead classified every subnormal below it as the
        // integer zero, so String(Number.MIN_VALUE) answered "0" while (5e-324).toString(), which does
        // not come through here, answered "5e-324". JSON.stringify had the same hole.
        // The range is the safe integers, not the long range: above 2^53 an integral double's exact
        // value is not its shortest round-tripping spelling, which is what Number::toString produces
        // (https://tc39.es/ecma262/#sec-numeric-types-number-tostring) - 2 ** 60 is "1152921504606847000",
        // not the "1152921504606846976" a long prints.
        return d >= -NumberConstructor.MaxSafeInteger && d <= NumberConstructor.MaxSafeInteger && d % 1 == 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static string ToString(BigInteger bigInteger)
    {
        return bigInteger.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// http://www.ecma-international.org/ecma-262/6.0/#sec-topropertykey
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue ToPropertyKey(JsValue o)
    {
        const InternalTypes PropertyKeys = InternalTypes.String | InternalTypes.Symbol | InternalTypes.PrivateName;
        return (o._type & PropertyKeys) != InternalTypes.Empty
            ? o
            : ToPropertyKeyNonString(o);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static JsValue ToPropertyKeyNonString(JsValue o)
    {
        const InternalTypes PropertyKeys = InternalTypes.String | InternalTypes.Symbol | InternalTypes.PrivateName;
        var primitive = ToPrimitive(o, Types.String);
        return (primitive._type & PropertyKeys) != InternalTypes.Empty
            ? primitive
            : ToStringNonString(primitive);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-tostring
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static string ToString(JsValue o)
    {
        return o.IsString() ? o.ToString() : ToStringNonString(o);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static JsString ToJsString(JsValue o)
    {
        if (o is JsString s)
        {
            return s;
        }

        return JsString.Create(ToStringNonString(o));
    }

    /// <summary>
    /// The text half of <see cref="ToJsString"/>, for a value that is not already a <see cref="JsString"/>.
    /// A caller that only needs characters — a concatenation that is about to copy them — calls this so it
    /// does not allocate the <see cref="JsString"/> wrapper <see cref="ToJsString"/> would put around them
    /// and immediately unwrap.
    /// </summary>
    internal static string ToStringNonString(JsValue o)
    {
        var type = o._type & ~InternalTypes.InternalFlags;
        switch (type)
        {
            case InternalTypes.Boolean:
                return ((JsBoolean) o)._value ? "true" : "false";
            case InternalTypes.Integer:
                return ToString((int) ((JsNumber) o)._value);
            case InternalTypes.Number:
                return ToString(((JsNumber) o)._value);
            case InternalTypes.BigInt:
                return ToString(((JsBigInt) o)._value);
            case InternalTypes.Symbol:
                Throw.TypeErrorNoEngine("Cannot convert a Symbol value to a string");
                return null;
            case InternalTypes.Undefined:
                return "undefined";
            case InternalTypes.Null:
                return "null";
            case InternalTypes.PrivateName:
                return o.ToString();
            case InternalTypes.Object when o is IObjectWrapper p:
                return p.Target?.ToString()!;
            default:
                return ToString(ToPrimitive(o, Types.String));
        }
    }

    /// <summary>
    /// <see href="https://tc39.es/ecma262/#sec-toobject">ToObject</see> — the object an ordinary property
    /// access sees for <paramref name="value"/>: the value itself when it already is an object, and the
    /// wrapper its primitive type has otherwise. <c>null</c> and <c>undefined</c> raise a <c>TypeError</c>.
    /// </summary>
    /// <param name="engine">The engine whose running realm supplies the wrapper's intrinsics and the
    /// <c>TypeError</c>.</param>
    /// <param name="value">The value to coerce.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ObjectInstance ToObject(Engine engine, JsValue value) => ToObject(engine.Realm, value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ObjectInstance ToObject(Realm realm, JsValue value)
    {
        if (value is ObjectInstance oi)
        {
            return oi;
        }

        return ToObjectNonObject(realm, value);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-isintegralnumber
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsIntegralNumber(double value)
    {
        // Math.Floor(value) == value instead of value % 1 == 0: the remainder operator on doubles
        // compiles to a native fmod call, Math.Floor is a JIT intrinsic (a single vroundsd). The
        // finiteness guard still short-circuits, and for every finite value the two tests are
        // equivalent - value % 1 is value - trunc(value), which is +-0 exactly when value has no
        // fractional part, which is exactly when Math.Floor(value) == value (-0.0 and magnitudes
        // >= 2^52, which are necessarily integral, are accepted by both).
        return double.IsFinite(value) && Math.Floor(value) == value;
    }

    private static ObjectInstance ToObjectNonObject(Realm realm, JsValue value)
    {
        var type = value._type & ~InternalTypes.InternalFlags;
        var intrinsics = realm.Intrinsics;
        switch (type)
        {
            case InternalTypes.Boolean:
                return intrinsics.Boolean.Construct((JsBoolean) value);
            case InternalTypes.Number:
            case InternalTypes.Integer:
                return intrinsics.Number.Construct((JsNumber) value);
            case InternalTypes.BigInt:
                return intrinsics.BigInt.Construct((JsBigInt) value);
            case InternalTypes.String:
                return intrinsics.String.Construct(value as JsString ?? JsString.Create(value.ToString()));
            case InternalTypes.Symbol:
                return intrinsics.Symbol.Construct((JsSymbol) value);
            case InternalTypes.Null:
            case InternalTypes.Undefined:
                Throw.TypeError(realm, "Cannot convert undefined or null to object");
                return null;
            default:
                Throw.TypeError(realm, "Cannot convert given item to object");
                return null;
        }
    }

    /// <summary>
    /// For a Number, Boolean, or BigInt primitive, returns the intrinsic prototype object that a
    /// wrapper produced by <see cref="ToObject(Realm, JsValue)"/> would delegate every property lookup to. These
    /// wrapper types add no own properties (unlike a String wrapper, which owns <c>length</c> and the
    /// indexed characters), so resolving a member against the intrinsic prototype with the primitive
    /// itself as the receiver is observationally identical to boxing — same descriptor, same getter
    /// receiver, same prototype-chain / Proxy traversal — but allocates no wrapper. Returns
    /// <see langword="null"/> for every other value, leaving the caller to box via
    /// <see cref="ToObject(Realm, JsValue)"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ObjectInstance? PrimitiveLookupPrototypeOrNull(Realm realm, JsValue value)
    {
        switch (value._type & ~InternalTypes.InternalFlags)
        {
            case InternalTypes.Number:
            case InternalTypes.Integer:
                return realm.Intrinsics.Number.PrototypeObject;
            case InternalTypes.Boolean:
                return realm.Intrinsics.Boolean.PrototypeObject;
            case InternalTypes.BigInt:
                return realm.Intrinsics.BigInt.PrototypeObject;
            default:
                return null;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void CheckObjectCoercible(
        Engine engine,
        JsValue o,
        Node sourceNode,
        string? referenceName)
    {
        // An engine serving null propagation inline must never throw here: both of this method's callers
        // complete such a read by returning the nullish base, and a throw in between would pre-empt them.
        // Today both callers already skip the call in that configuration, so this is the standing guarantee
        // for any future one rather than a live branch.
        if (engine._nullishPropagatesInline)
        {
            return;
        }

        // Only a resolver that subscribed to null/undefined bases gets a say here; otherwise the
        // interface call is skipped entirely and the read throws as it would with no resolver at all.
        if (!engine._resolverWatchesNullishBase || !engine._referenceResolver.CheckCoercible(o))
        {
            ThrowMemberNullOrUndefinedError(engine, o, sourceNode, referenceName);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowMemberNullOrUndefinedError(
        Engine engine,
        JsValue o,
        Node sourceNode,
        string? referencedName)
    {
        referencedName ??= "unknown";
        var message = $"Cannot read properties of {o} (reading '{referencedName}')";
        throw new JavaScriptException(engine.Realm.Intrinsics.TypeError, message)
            .SetJavaScriptCallstack(engine, sourceNode.Location, overwriteExisting: true);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-requireobjectcoercible
    /// </summary>
    public static void RequireObjectCoercible(Engine engine, JsValue o)
    {
        if (o._type < InternalTypes.Boolean)
        {
            Throw.TypeError(engine.Realm, $"Cannot call method on {o}");
        }
    }
}
