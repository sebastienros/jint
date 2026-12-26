using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Jint.Native.Number;
using Jint.Native.Number.Dtoa;
using Jint.Native.String;
using Jint.Runtime;

namespace Jint.Native.Intl;

/// <summary>
/// A value https://tc39.es/ecma402/#sec-tointlmathematicalvalue read, which is a mathematical value and
/// not a <see cref="double"/> - so a BigInt and a decimal string keep every digit they were written with.
/// </summary>
/// <remarks>
/// <para>
/// <c>Intl.NumberFormat</c> and <c>Intl.PluralRules</c> read every number they are given with <see cref="From"/>, and round and
/// write it from its decimal digits: the value is 0.<see cref="Digits"/> x 10^<see cref="Point"/>.
/// </para>
/// <para>
/// The digits of a Number are those of its <c>Number::toString</c>, the shortest decimal that reads back as this double, because
/// the specification reads it that way. Reading the double's own binary expansion instead is what made
/// <c>minimumSignificantDigits: 3</c> write <c>"0.400000000000000022204"</c> for <c>0.4</c>.
/// </para>
/// </remarks>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct IntlMathematicalValue
{
    /// <summary>The significant digits, with no zero at either end; empty for zero and for a value that is not finite.</summary>
    internal string Digits { get; init; }

    /// <summary>How many of the digits stand before the decimal point, zero or less where zeros follow it first; 0 for zero.</summary>
    internal int Point { get; init; }

    /// <summary>Whether the sign is negative, which it is for the Number -0 too.</summary>
    internal bool IsNegative { get; private init; }

    internal bool IsFinite { get; private init; }

    internal bool IsNaN { get; private init; }

    internal bool IsZero => IsFinite && Digits.Length == 0;

    /// <summary>A Number, which is read exactly as the digits of its <c>Number::toString</c>.</summary>
    internal static IntlMathematicalValue Of(double number)
    {
        if (!double.IsFinite(number))
        {
            return new IntlMathematicalValue { Digits = "", IsNaN = double.IsNaN(number), IsNegative = number < 0 };
        }

        var isNegative = number < 0 || NumberInstance.IsNegativeZero(number);
        var digits = new DtoaBuilder(stackalloc char[NumberPrototype.SmallDtoaLength]);
        DtoaNumberFormatter.DoubleToAscii(ref digits, number, DtoaMode.Shortest, 0, out _, out var point);
        return Of(digits.Slice(0, digits.Length), point, isNegative);
    }

    /// <summary>A BigInt, which has no bound.</summary>
    internal static IntlMathematicalValue Of(BigInteger value) => Of(value, fractionDigits: 0);

    /// <summary>The value <paramref name="mantissa"/> x 10^-<paramref name="fractionDigits"/>.</summary>
    internal static IntlMathematicalValue Of(BigInteger mantissa, int fractionDigits)
    {
        var text = BigInteger.Abs(mantissa).ToString("R", CultureInfo.InvariantCulture);
        return Of(text.AsSpan(), text.Length - fractionDigits, mantissa.Sign < 0);
    }

    /// <summary>The finite value 0.<paramref name="digits"/> x 10^<paramref name="point"/>, which can have zeros at both ends.</summary>
    private static IntlMathematicalValue Of(ReadOnlySpan<char> digits, int point, bool isNegative)
    {
        var significant = digits.TrimStart('0');
        point -= digits.Length - significant.Length;
        significant = significant.TrimEnd('0');
        return new IntlMathematicalValue
        {
            Digits = significant.ToString(),
            Point = significant.IsEmpty ? 0 : point,
            IsNegative = isNegative,
            IsFinite = true,
        };
    }

    /// <summary>
    /// What <c>percent</c> and a notation write for a finite value: the same digits with the decimal point moved, so scaling
    /// neither adds nor loses one.
    /// </summary>
    internal IntlMathematicalValue TimesPowerOfTen(int exponent) => IsZero ? this : this with { Point = Point + exponent };

    /// <summary>https://tc39.es/ecma402/#sec-tointlmathematicalvalue</summary>
    internal static IntlMathematicalValue From(JsValue value)
    {
        var primitive = TypeConverter.ToPrimitive(value, Types.Number);
        if (primitive is JsBigInt bigInt)
        {
            return Of(bigInt._value);
        }

        // For a string this is the algorithm's RoundMVResult, which decides whether the literal is an infinity
        // or a zero. It is not the value of any other literal, whose digits are all kept.
        var number = TypeConverter.ToNumber(primitive);
        return primitive is JsString text
            && number != 0
            && double.IsFinite(number)
            && TryReadLiteral(StringPrototype.TrimEx(text.ToString()), out var literal)
                ? literal
                : Of(number);
    }

    /// <summary>
    /// The https://tc39.es/ecma402/#sec-runtime-semantics-stringintlmv of a trimmed literal ToNumber has read as
    /// a finite Number other than zero: valid, and at most a few hundred digits from the decimal point.
    /// </summary>
    private static bool TryReadLiteral(string literal, out IntlMathematicalValue value)
    {
        value = default;
        if (literal.Length > 2 && literal[0] == '0' && (char) (literal[1] | 0x20) is 'x' or 'o' or 'b')
        {
            if (!TypeConverter.TryStringToBigInt(literal, out var integer))
            {
                return false;
            }

            value = Of(integer);
            return true;
        }

        var digits = new ValueStringBuilder(stackalloc char[64]);
        var fractionDigits = 0;
        var seenPoint = false;
        var exponent = 0;
        for (var i = literal[0] is '+' or '-' ? 1 : 0; i < literal.Length; i++)
        {
            var c = literal[i];
            if (c == '.')
            {
                seenPoint = true;
            }
            else if (c is 'e' or 'E')
            {
                if (!int.TryParse(literal.AsSpan(i + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out exponent))
                {
                    digits.Dispose();
                    return false;
                }

                break;
            }
            else
            {
                digits.Append(c);
                if (seenPoint)
                {
                    fractionDigits++;
                }
            }
        }

        value = Of(digits.AsSpan(), digits.Length - fractionDigits + exponent, literal[0] == '-');
        digits.Dispose();
        return true;
    }
}
