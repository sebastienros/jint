using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;
using Jint.Native.Number.Dtoa;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;

namespace Jint.Native.Number;

/// <summary>
/// https://tc39.es/ecma262/#sec-properties-of-the-number-prototype-object
/// </summary>
[JsObject(UseShape = true)]
internal sealed partial class NumberPrototype : NumberInstance
{
    internal const int SmallDtoaLength = FastDtoa.KFastDtoaMaximalLength + 8;
    private const int LargeDtoaLength = 101;

    private readonly Realm _realm;

    [JsProperty(Name = "constructor", Flags = PropertyFlag.NonEnumerable)]
    private readonly NumberConstructor _constructor;

    internal NumberPrototype(
        Engine engine,
        Realm realm,
        NumberConstructor constructor,
        ObjectPrototype objectPrototype)
        : base(engine, InternalTypes.Object | InternalTypes.PlainObject)
    {
        _prototype = objectPrototype;
        _realm = realm;
        _constructor = constructor;
    }

    protected override void Initialize() => CreateProperties_Generated();

    /// <summary>
    /// https://tc39.es/ecma262/#sec-thisnumbervalue
    /// </summary>
    /// <remarks>
    /// Deliberately not <c>TypeConverter.ToNumber(thisObject)</c>: [[NumberData]] is read out of the
    /// wrapper directly, so a <c>valueOf</c> installed on a Number object cannot hijack the built-in
    /// (<c>new Number()</c> with <c>valueOf = () =&gt; 17</c> still stringifies as "0"), and a receiver
    /// that is neither a Number nor a Number object is a TypeError rather than a silent NaN.
    /// </remarks>
    private double ThisNumberValue(JsValue value, string errorMessage)
    {
        if (value is JsNumber number)
        {
            return number._value;
        }

        if (value is NumberInstance instance)
        {
            return instance.NumberData._value;
        }

        Throw.TypeError(_realm, errorMessage);
        return 0;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-number.prototype.tolocalestring
    /// https://tc39.es/ecma402/#sup-number.prototype.tolocalestring
    /// </summary>
    [JsFunction]
    private JsValue ToLocaleString(JsValue thisObject, JsCallArguments arguments)
    {
        var x = ThisNumberValue(thisObject, "Number.prototype.toLocaleString requires that 'this' be a Number");

        // Use Intl.NumberFormat if available
        var locales = arguments.At(0);
        var options = arguments.At(1);

        var numberFormat = (Intl.JsNumberFormat) Engine.Realm.Intrinsics.NumberFormat.Construct([locales, options], Engine.Realm.Intrinsics.NumberFormat);
        return numberFormat.Format(x);
    }

    [JsFunction]
    private JsValue ValueOf(JsValue thisObject)
    {
        if (thisObject is NumberInstance ni)
        {
            return ni.NumberData;
        }

        if (thisObject is JsNumber)
        {
            return thisObject;
        }

        Throw.TypeError(_realm, "Number.prototype.valueOf requires that 'this' be a Number");
        return null;
    }

    private const double Ten21 = 1e21;

    /// <summary>
    /// https://tc39.es/ecma262/#sec-number.prototype.tofixed
    /// </summary>
    // FastCall only: the body raises TypeError/RangeError and coerces the argument through
    // ToIntegerOrInfinity, so the frame has to stay — matching toExponential/toPrecision.
    [JsFunction(Length = 1, FastCall = true)]
    private JsValue ToFixed(JsValue thisObject, JsValue arg0)
    {
        // Step 1 is ThisNumberValue, so `toFixed.call("Hello")` is a TypeError — and stays one even
        // when the fractionDigits argument is itself out of range, which the old ordering reported as
        // a RangeError instead.
        var x = ThisNumberValue(thisObject, "Number.prototype.toFixed requires that 'this' be a Number");

        // Steps 2-4.
        var fAsDouble = TypeConverter.ToIntegerOrInfinity(arg0);
        if (!double.IsFinite(fAsDouble) || fAsDouble < 0 || fAsDouble > 100)
        {
            Throw.RangeError(_realm, "toFixed() digits argument must be between 0 and 100");
        }

        var f = (int) fAsDouble;

        // Step 5, and step 9: at 10^21 and above the fixed form is the ordinary Number::toString.
        if (!double.IsFinite(x) || x >= Ten21 || x <= -Ten21)
        {
            return ToNumberString(x);
        }

        return ToFixedString(x, f);
    }

    /// <summary>
    /// Steps 8-11 of https://tc39.es/ecma262/#sec-number.prototype.tofixed: the integer n for which
    /// n / 10^f - x is closest to zero (ties taking the larger n), rendered with the decimal point put
    /// back in.
    /// </summary>
    /// <remarks>
    /// The digits come from exact integer arithmetic (<see cref="TryFormatFixed"/>) or from the exact-value bignum generator,
    /// rather than from a BCL <c>"F"</c> format.
    /// The spec is written over the *exact* mathematical value of the double, and no target framework
    /// formats that on request: .NET Framework's <c>"F"</c> carries 15 significant digits and pads the
    /// rest with zeros (so <c>(3.141592653589793).toFixed(50)</c> lost everything past
    /// <c>...58979</c>), and caps the precision specifier at 99, which is why <c>f == 100</c> already
    /// had to detour through here. The old integer shortcut also cast through <c>long</c>, which
    /// saturates at 2^63: <c>(1e20).toFixed(0)</c> answered "9223372036854775807" on .NET and
    /// "-9223372036854775808" on .NET Framework.
    /// </remarks>
    private static string ToFixedString(double x, int fractionDigits)
    {
        // Both shortcuts below need the value to fit a long exactly — 2^63 is the smallest double
        // above long.MaxValue — so anything larger goes to the digit generator, which is exactly the
        // guard the old integer shortcut was missing when it answered long.MaxValue for (1e20).toFixed(0).
        if (x > -9223372036854775808.0 && x < 9223372036854775808.0)
        {
            // An integral double has no fractional part to round, so n is exactly x * 10^f and the
            // answer is the integer's own digits followed by f zeros — no digit generation needed.
            // -0 casts to 0, which is the sign step 8 wants for it.
            if (x % 1 == 0)
            {
                var integral = ((long) x).ToString(CultureInfo.InvariantCulture);
                if (fractionDigits == 0)
                {
                    return integral;
                }

                var integralResult = new ValueStringBuilder(stackalloc char[128]);
                integralResult.Append(integral);
                integralResult.Append('.');
                integralResult.Append('0', fractionDigits);
                return integralResult.ToString();
            }

            // Reaching here x has a fractional part, so |x| < 2^52 and rounding cannot leave the
            // range of long. Round-half-away-from-zero on the magnitude is exactly step 10a's "as
            // close to zero as possible, ties taking the larger n" applied to the negated value, and
            // the sign is carried separately so a value rounding to zero still reports "-0".
            // TryFormatFixed gives the same text, but formats an integer more slowly than the base library does.
            if (fractionDigits == 0)
            {
                var rounded = ((long) System.Math.Round(System.Math.Abs(x), MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture);
                return x < 0 ? "-" + rounded : rounded;
            }

            if (TryFormatFixed(x, fractionDigits) is { } formatted)
            {
                return formatted;
            }
        }

        return GenerateFixedString(x, fractionDigits);
    }

    private static ReadOnlySpan<ulong> PowersOfTen =>
    [
        1, 10, 100, 1_000, 10_000, 100_000, 1_000_000, 10_000_000, 100_000_000, 1_000_000_000, 10_000_000_000,
        100_000_000_000, 1_000_000_000_000, 10_000_000_000_000, 100_000_000_000_000, 1_000_000_000_000_000,
        10_000_000_000_000_000, 100_000_000_000_000_000, 1_000_000_000_000_000_000, 10_000_000_000_000_000_000,
    ];

    /// <summary>
    /// The text of <see cref="GenerateFixedString"/> without the digit generator, or <see langword="null"/> for a value
    /// that does not fit. <paramref name="x"/> has a fractional part.
    /// </summary>
    /// <remarks>
    /// It is exact. |x| is m / 2^e with integers m &lt; 2^53 and e &gt; 0, so the n of step 10a is
    /// floor((m * 10^f + 2^(e-1)) / 2^e): adding the half takes the larger n for a tie. With f &lt;= 19 the product is below
    /// 2^117 and with e &lt;= 120 the half is at most 2^119, so the sum fits into 128 bits and the division is a shift.
    /// </remarks>
    internal static string? TryFormatFixed(double x, int fractionDigits)
    {
        const int MaxShift = 120;

        if ((uint) fractionDigits >= (uint) PowersOfTen.Length)
        {
            return null;
        }

        var bits = (ulong) BitConverter.DoubleToInt64Bits(x);
        var shift = -DoubleHelper.Exponent(bits);
        if (shift is <= 0 or > MaxShift)
        {
            return null;
        }

        var high = System.Math.BigMul(DoubleHelper.Significand(bits), PowersOfTen[fractionDigits], out var low);
        ulong n;
        if (shift > 64)
        {
            // The half lies in the upper part, and the lower part cannot carry into it.
            n = (high + (1UL << (shift - 65))) >> (shift - 64);
        }
        else
        {
            var half = 1UL << (shift - 1);
            low = unchecked(low + half);
            if (low < half)
            {
                high++;
            }

            if (shift == 64)
            {
                n = high;
            }
            else if (high >> shift != 0)
            {
                // n has more than 64 bits
                return null;
            }
            else
            {
                n = (high << (64 - shift)) | (low >> shift);
            }
        }

        // 20 digits, the point and the sign
        Span<char> text = stackalloc char[22];
        var start = text.Length;
        for (var digits = 0; n != 0 || digits <= fractionDigits; digits++)
        {
            if (digits == fractionDigits && digits != 0)
            {
                text[--start] = '.';
            }

            var quotient = n / 10;
            text[--start] = (char) ('0' + (int) (n - quotient * 10));
            n = quotient;
        }

        if (x < 0)
        {
            text[--start] = '-';
        }

        return text.Slice(start).ToString();
    }

    /// <summary>
    /// <see cref="ToFixedString"/> for every finite value below 10^21, with the digits of the exact-value generator.
    /// </summary>
    internal static string GenerateFixedString(double x, int fractionDigits)
    {
        // |x| < 10^21, so the integer part is at most 21 digits (22 if rounding carries out of the
        // leading digit) and the fraction contributes at most 100.
        var builder = new DtoaBuilder(stackalloc char[128]);
        DtoaNumberFormatter.DoubleToAscii(
            ref builder,
            x,
            DtoaMode.Fixed,
            fractionDigits,
            out var negative,
            out var decimalPoint);

        var result = new ValueStringBuilder(stackalloc char[128]);
        if (negative)
        {
            // Step 8 works on ℝ(x) and takes the sign before rounding, which is why a value that
            // rounds away to zero still reports one: (-Number.MIN_VALUE).toFixed(0) is "-0".
            result.Append('-');
        }

        var digits = builder._chars.Slice(0, builder.Length);
        if (decimalPoint <= 0)
        {
            // 0.000ddd — the value rounds to something below 1.
            result.Append('0');
            if (fractionDigits > 0)
            {
                result.Append('.');
                result.Append('0', -decimalPoint);
                result.Append(digits);
                AppendZeros(ref result, fractionDigits + decimalPoint - digits.Length);
            }
        }
        else if (decimalPoint >= digits.Length)
        {
            // ddd000.000 — every generated digit belongs to the integer part.
            result.Append(digits);
            result.Append('0', decimalPoint - digits.Length);
            if (fractionDigits > 0)
            {
                result.Append('.');
                result.Append('0', fractionDigits);
            }
        }
        else
        {
            // dd.ddd — the digits straddle the point.
            result.Append(digits.Slice(0, decimalPoint));
            result.Append('.');
            result.Append(digits.Slice(decimalPoint));
            AppendZeros(ref result, fractionDigits - (digits.Length - decimalPoint));
        }

        return result.ToString();
    }

    private static void AppendZeros(ref ValueStringBuilder builder, int count)
    {
        // The generator never hands back more digits than the requested fraction can hold, so a
        // negative count would mean a broken generator rather than a reachable input.
        Debug.Assert(count >= 0);
        builder.Append('0', System.Math.Max(0, count));
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-number.prototype.toexponential
    /// </summary>
    [JsFunction(Length = 1, FastCall = true)]
    private JsValue ToExponential(JsValue thisObject, JsValue arg0)
    {
        var x = ThisNumberValue(thisObject, "Number.prototype.toExponential requires that 'this' be a Number");

        var fractionDigits = arg0;
        if (fractionDigits.IsUndefined())
        {
            fractionDigits = JsNumber.PositiveZero;
        }

        var f = (int) TypeConverter.ToInteger(fractionDigits);

        if (!double.IsFinite(x))
        {
            return ToNumberString(x);
        }

        if (f < 0 || f > 100)
        {
            Throw.RangeError(_realm, "toExponential() argument must be between 0 and 100");
        }

        if (arg0.IsUndefined())
        {
            f = -1;
        }

        bool negative = false;
        if (x < 0)
        {
            x = -x;
            negative = true;
        }

        int decimalPoint;
        var dtoaBuilder = new DtoaBuilder(stackalloc char[f == -1 ? SmallDtoaLength : LargeDtoaLength]);

        if (f == -1)
        {
            DtoaNumberFormatter.DoubleToAscii(
                ref dtoaBuilder,
                x,
                DtoaMode.Shortest,
                requested_digits: 0,
                out _,
                out decimalPoint);
            f = dtoaBuilder.Length - 1;
        }
        else
        {
            DtoaNumberFormatter.DoubleToAscii(
                ref dtoaBuilder,
                x,
                DtoaMode.Precision,
                requested_digits: f + 1,
                out _,
                out decimalPoint);
        }

        Debug.Assert(dtoaBuilder.Length > 0);
        Debug.Assert(dtoaBuilder.Length <= f + 1);

        int exponent = decimalPoint - 1;
        var result = CreateExponentialRepresentation(ref dtoaBuilder, exponent, negative, f + 1);
        return result;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-number.prototype.toprecision
    /// </summary>
    [JsFunction(Length = 1, FastCall = true)]
    private JsValue ToPrecision(JsValue thisObject, JsValue arg0)
    {
        var x = ThisNumberValue(thisObject, "Number.prototype.toPrecision requires that 'this' be a Number");

        var precisionArgument = arg0;

        if (precisionArgument.IsUndefined())
        {
            return TypeConverter.ToString(x);
        }

        var p = (int) TypeConverter.ToInteger(precisionArgument);

        if (!double.IsFinite(x))
        {
            return ToNumberString(x);
        }

        if (p < 1 || p > 100)
        {
            Throw.RangeError(_realm, "toPrecision() argument must be between 1 and 100");
        }

        var dtoaBuilder = new DtoaBuilder(stackalloc char[LargeDtoaLength]);
        DtoaNumberFormatter.DoubleToAscii(
            ref dtoaBuilder,
            x,
            DtoaMode.Precision,
            p,
            out var negative,
            out var decimalPoint);


        int exponent = decimalPoint - 1;
        if (exponent < -6 || exponent >= p)
        {
            return CreateExponentialRepresentation(ref dtoaBuilder, exponent, negative, p);
        }

        var sb = new ValueStringBuilder(stackalloc char[128]);

        // Use fixed notation.
        if (negative)
        {
            sb.Append('-');
        }

        if (decimalPoint <= 0)
        {
            sb.Append("0.");
            sb.Append('0', -decimalPoint);
            sb.Append(dtoaBuilder._chars.Slice(0, dtoaBuilder.Length));
            sb.Append('0', p - dtoaBuilder.Length);
        }
        else
        {
            int m = System.Math.Min(dtoaBuilder.Length, decimalPoint);
            sb.Append(dtoaBuilder._chars.Slice(0, m));
            sb.Append('0', System.Math.Max(0, decimalPoint - dtoaBuilder.Length));
            if (decimalPoint < p)
            {
                sb.Append('.');
                var extra = negative ? 2 : 1;
                if (dtoaBuilder.Length > decimalPoint)
                {
                    int len = dtoaBuilder.Length - decimalPoint;
                    int n = System.Math.Min(len, p - (sb.Length - extra));
                    sb.Append(dtoaBuilder._chars.Slice(decimalPoint, n));
                }

                sb.Append('0', System.Math.Max(0, extra + (p - sb.Length)));
            }
        }

        return sb.ToString();
    }

    private static string CreateExponentialRepresentation(
        ref DtoaBuilder buffer,
        int exponent,
        bool negative,
        int significantDigits)
    {
        bool negativeExponent = false;
        if (exponent < 0)
        {
            negativeExponent = true;
            exponent = -exponent;
        }

        var sb = new ValueStringBuilder(stackalloc char[128]);
        if (negative)
        {
            sb.Append('-');
        }
        sb.Append(buffer[0]);
        if (significantDigits != 1)
        {
            sb.Append('.');
            sb.Append(buffer.Slice(1, buffer.Length - 1));
            int length = buffer.Length;
            sb.Append('0', significantDigits - length);
        }

        sb.Append('e');
        sb.Append(negativeExponent ? '-' : '+');
        sb.Append(exponent);

        return sb.ToString();
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-number.prototype.tostring
    /// </summary>
    [JsFunction(Length = 1, Name = "toString", FastCall = true)]
    private JsValue ToNumberString(JsValue thisObject, JsValue arg0)
    {
        // Step 1 is ThisNumberValue, and steps 2-3 convert the radix exactly once — the negative case
        // used to recurse into this method with the original argument and so ran a user-supplied
        // `valueOf` on it a second time.
        var x = ThisNumberValue(thisObject, "Number.prototype.toString requires that 'this' be a Number");

        var radix = arg0.IsUndefined()
            ? 10
            : (int) TypeConverter.ToInteger(arg0);

        if (radix < 2 || radix > 36)
        {
            Throw.RangeError(_realm, "toString() radix argument must be between 2 and 36");
        }

        if (radix == 10)
        {
            // Not ToNumberString: a whole number needs no digit generation, and a small one has its text already.
            return TypeConverter.ToString(x);
        }

        return ToRadixString(x, radix);
    }

    /// <summary>
    /// Number::toString(x, radix) for a radix other than 10.
    /// https://tc39.es/ecma262/#sec-numeric-types-number-tostring
    /// </summary>
    private static string ToRadixString(double x, int radix)
    {
        if (double.IsNaN(x))
        {
            return "NaN";
        }

        if (x == 0)
        {
            return "0";
        }

        if (double.IsInfinity(x))
        {
            // The guard here used to be `x >= double.MaxValue`, which made the largest finite double
            // report itself as Infinity: (Number.MAX_VALUE).toString() answered "Infinity" and
            // (Number.MAX_VALUE).toString(16) answered "Infinity" instead of 257 hex digits.
            return double.IsNegativeInfinity(x) ? "-Infinity" : "Infinity";
        }

        if (x < 0)
        {
            return "-" + ToRadixString(-x, radix);
        }

        var truncated = System.Math.Truncate(x);
        var fraction = x - truncated;

        string result;
        // (double) long.MaxValue rounds up to 2^63, so the comparison must be strict
        // against 2^63 (the smallest double above long.MaxValue) to keep the cast safe.
        if (truncated < 9223372036854775808.0)
        {
            result = ToBase((long) truncated, radix);
        }
        else
        {
            // For values that don't fit in long, use BigInteger to preserve the exact
            // integer represented by the double. Doubles above 2^53 have no fractional
            // part, but the integer can be up to ~2^1024.
            result = ToBase(new BigInteger(truncated), radix);
        }

        if (fraction != 0)
        {
            result += "." + ToFractionBase(x, radix);
        }

        return result;
    }

    internal static string ToBase(long n, int radix)
    {
        if (n == 0)
        {
            return "0";
        }

        // Cache hex strings for small integers (covers common byte range)
        if (radix == 16 && n is > 0 and <= 0xFF)
        {
            return s_hexCache[n] ??= ToBaseCore(n, radix);
        }

        return ToBaseCore(n, radix);
    }

    private static readonly string?[] s_hexCache = new string?[256];

    private static string ToBaseCore(long n, int radix)
    {
        const string Digits = "0123456789abcdefghijklmnopqrstuvwxyz";
        var sb = new ValueStringBuilder(stackalloc char[64]);
        while (n > 0)
        {
            var digit = (int) (n % radix);
            n /= radix;
            sb.Append(Digits[digit]);
        }
        sb.Reverse();
        return sb.ToString();
    }

    internal static string ToBase(BigInteger n, int radix)
    {
        if (n.IsZero)
        {
            return "0";
        }

        const string Digits = "0123456789abcdefghijklmnopqrstuvwxyz";
        // Doubles can represent integers up to ~2^1024, which is ~1024 binary digits.
        var sb = new ValueStringBuilder(stackalloc char[1100]);
        var radixBig = new BigInteger(radix);
        while (n > 0)
        {
            n = BigInteger.DivRem(n, radixBig, out var remainder);
            sb.Append(Digits[(int) remainder]);
        }
        sb.Reverse();
        return sb.ToString();
    }

    /// <summary>
    /// The fraction digits of a positive, non-integral <paramref name="x"/>: no more than it takes to tell it from the
    /// neighbouring doubles, as Number::toString does for radix 10. This is the algorithm V8 uses.
    /// </summary>
    internal static string ToFractionBase(double x, int radix)
    {
        const string Digits = "0123456789abcdefghijklmnopqrstuvwxyz";

        var n = x - System.Math.Truncate(x);

        // Half the distance to the next double: a remainder below it does not change which double the digits mean.
        var next = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(x) + 1);
        var delta = System.Math.Max(0.5 * (next - x), double.Epsilon);

        var result = new ValueStringBuilder(stackalloc char[64]);
        do
        {
            n *= radix;
            delta *= radix;
            var digit = (int) n;
            n -= digit;

            if ((n > 0.5 || (n == 0.5 && (digit & 1) != 0)) && n + delta > 1)
            {
                // Round up and drop the digits that carry. The carry ends before the radix point, because the next
                // integer is at least one double away from x and delta is only half of that.
                while (digit == radix - 1)
                {
                    digit = Digits.IndexOf(result[result.Length - 1]);
                    result.Length--;
                }

                result.Append(Digits[digit + 1]);
                break;
            }

            result.Append(Digits[digit]);
        } while (n >= delta);

        return result.ToString();
    }

    internal static string ToNumberString(double m)
    {
        if (double.IsNaN(m))
        {
            return "NaN";
        }

        if (m == 0)
        {
            return "0";
        }

        if (double.IsInfinity(m))
        {
            return double.IsNegativeInfinity(m) ? "-Infinity" : "Infinity";
        }

        var stringBuilder = new ValueStringBuilder(stackalloc char[64]);
        AppendFiniteNumber(ref stringBuilder, m);
        return stringBuilder.ToString();
    }

    /// <summary>Appends the text that <see cref="ToNumberString(double)"/> gives for <paramref name="m"/>.</summary>
    internal static void AppendNumberString(ref ValueStringBuilder stringBuilder, double m)
    {
        if (m == 0 || double.IsNaN(m) || double.IsInfinity(m))
        {
            stringBuilder.Append(ToNumberString(m));
            return;
        }

        AppendFiniteNumber(ref stringBuilder, m);
    }

    private static void AppendFiniteNumber(ref ValueStringBuilder stringBuilder, double m)
    {
        var builder = new DtoaBuilder(stackalloc char[SmallDtoaLength]);

        DtoaNumberFormatter.DoubleToAscii(
            ref builder,
            m,
            DtoaMode.Shortest,
            0,
            out var negative,
            out var decimal_point);

        if (negative)
        {
            stringBuilder.Append('-');
        }

        if (builder.Length <= decimal_point && decimal_point <= 21)
        {
            // ECMA-262 section 9.8.1 step 6.
            stringBuilder.Append(builder._chars.Slice(0, builder.Length));
            stringBuilder.Append('0', decimal_point - builder.Length);
        }
        else if (0 < decimal_point && decimal_point <= 21)
        {
            // ECMA-262 section 9.8.1 step 7.
            stringBuilder.Append(builder._chars.Slice(0, decimal_point));
            stringBuilder.Append('.');
            stringBuilder.Append(builder._chars.Slice(decimal_point, builder.Length - decimal_point));
        }
        else if (decimal_point <= 0 && decimal_point > -6)
        {
            // ECMA-262 section 9.8.1 step 8.
            stringBuilder.Append("0.");
            stringBuilder.Append('0', -decimal_point);
            stringBuilder.Append(builder._chars.Slice(0, builder.Length));
        }
        else
        {
            // ECMA-262 section 9.8.1 step 9 and 10 combined.
            stringBuilder.Append(builder._chars[0]);
            if (builder.Length != 1)
            {
                stringBuilder.Append('.');
                stringBuilder.Append(builder._chars.Slice(1, builder.Length - 1));
            }

            stringBuilder.Append('e');
            stringBuilder.Append((decimal_point >= 0) ? '+' : '-');
            int exponent = decimal_point - 1;
            if (exponent < 0)
            {
                exponent = -exponent;
            }

            stringBuilder.Append(exponent);
        }
    }
}
