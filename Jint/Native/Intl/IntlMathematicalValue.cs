using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Jint.Native.String;
using Jint.Runtime;

namespace Jint.Native.Intl;

/// <summary>
/// A value https://tc39.es/ecma402/#sec-tointlmathematicalvalue read, which is a mathematical value and
/// not a <see cref="double"/> - so a BigInt and a decimal string keep every digit they were written with.
/// </summary>
/// <remarks>
/// <c>Intl.NumberFormat</c> and <c>Intl.PluralRules</c> read every number they are given with <see cref="From"/>.
/// Each is rounded and written from its decimal digits, which for a Number are those of its <c>Number::toString</c>.
/// </remarks>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct IntlMathematicalValue
{
    private IntlMathematicalValue(double number, BigInteger mantissa, int fractionDigits, bool isExact)
    {
        Number = number;
        Mantissa = mantissa;
        FractionDigits = fractionDigits;
        IsExact = isExact;
    }

    /// <summary>A Number, which is read exactly as the digits of its <c>Number::toString</c>.</summary>
    internal static IntlMathematicalValue Of(double number) => new(number, BigInteger.Zero, 0, isExact: false);

    /// <summary>A BigInt, which has no bound.</summary>
    internal static IntlMathematicalValue Exact(BigInteger value) => new((double) value, value, 0, isExact: true);

    /// <summary>
    /// The value <paramref name="mantissa"/> x 10^-<paramref name="fractionDigits"/>, which rounds to <paramref name="number"/>.
    /// </summary>
    internal static IntlMathematicalValue Exact(double number, BigInteger mantissa, int fractionDigits) => fractionDigits >= 0
        ? new(number, mantissa, fractionDigits, isExact: true)
        : new(number, mantissa * BigInteger.Pow(10, -fractionDigits), 0, isExact: true);

    /// <summary>
    /// What <c>percent</c> and a notation write for a value held in <see cref="Mantissa"/>: the same digits with the decimal
    /// point moved, so scaling neither adds nor loses one.
    /// </summary>
    internal IntlMathematicalValue TimesPowerOfTen(int exponent)
        => Exact(Number * System.Math.Pow(10, exponent), Mantissa, FractionDigits - exponent);

    /// <summary>https://tc39.es/ecma402/#sec-tointlmathematicalvalue</summary>
    internal static IntlMathematicalValue From(JsValue value)
    {
        var primitive = TypeConverter.ToPrimitive(value, Types.Number);
        if (primitive is JsBigInt bigInt)
        {
            return Exact(bigInt._value);
        }

        // For a string this is the algorithm's RoundMVResult, which decides whether the literal is an infinity
        // or a zero. It is not the value of any other literal, whose digits are all kept.
        var number = TypeConverter.ToNumber(primitive);
        return primitive is JsString text
            && number != 0
            && double.IsFinite(number)
            && TryReadLiteral(StringPrototype.TrimEx(text.ToString()), out var mantissa, out var fractionDigits)
                ? Exact(number, mantissa, fractionDigits)
                : Of(number);
    }

    /// <summary>Whether <see cref="Mantissa"/> and <see cref="FractionDigits"/> hold the value.</summary>
    internal bool IsExact { get; }

    /// <summary>The double this value rounds to.</summary>
    internal double Number { get; }

    /// <summary>The value is <see cref="Mantissa"/> x 10^-<see cref="FractionDigits"/>.</summary>
    internal BigInteger Mantissa { get; }

    internal int FractionDigits { get; }

    /// <summary>The power of ten of the first digit of an exact value other than zero.</summary>
    internal int Magnitude => BigInteger.Abs(Mantissa).ToString("R", CultureInfo.InvariantCulture).Length - 1 - FractionDigits;

    internal bool IsNaN => double.IsNaN(Number);

    /// <summary>
    /// The https://tc39.es/ecma402/#sec-runtime-semantics-stringintlmv of a trimmed literal ToNumber has read as
    /// a finite Number other than zero: valid, and at most a few hundred digits from the decimal point. An exponent can
    /// leave <paramref name="fractionDigits"/> negative.
    /// </summary>
    private static bool TryReadLiteral(string literal, out BigInteger mantissa, out int fractionDigits)
    {
        fractionDigits = 0;
        if (literal.Length > 2 && literal[0] == '0' && (char) (literal[1] | 0x20) is 'x' or 'o' or 'b')
        {
            return TypeConverter.TryStringToBigInt(literal, out mantissa);
        }

        mantissa = default;
        var digits = new ValueStringBuilder(stackalloc char[64]);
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

        mantissa = BigInteger.Parse(digits.ToString(), NumberStyles.None, CultureInfo.InvariantCulture);
        if (literal[0] == '-')
        {
            mantissa = -mantissa;
        }

        fractionDigits -= exponent;
        return true;
    }
}
