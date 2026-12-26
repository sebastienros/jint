using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using Jint.Native.Object;

namespace Jint.Native.Intl;

/// <summary>
/// Represents a part of a formatted number for formatToParts.
/// </summary>
internal readonly record struct NumberFormatPart(string Type, string Value)
{
    /// <summary>
    /// Whether this is the space CLDR's currencySpacing puts between a currency and a digit, which is no part of the pattern:
    /// a range compares what its ends have around their digits without it.
    /// </summary>
    internal bool IsCurrencySpacing { get; init; }

    /// <summary>
    /// Adds what a CLDR pattern writes on one side of its number: <paramref name="text"/> as a part of
    /// <paramref name="type"/>, and the spaces and bidi controls at its ends as literals, which is how ICU reports them.
    /// </summary>
    internal static void AddAffix(List<NumberFormatPart> parts, string type, string text)
    {
        var start = 0;
        while (start < text.Length && IsSeparator(text[start]))
        {
            start++;
        }

        var end = text.Length;
        while (end > start && IsSeparator(text[end - 1]))
        {
            end--;
        }

        AddLiteral(parts, text.Substring(0, start));
        if (start < end)
        {
            parts.Add(new NumberFormatPart(type, text.Substring(start, end - start)));
        }

        AddLiteral(parts, text.Substring(end));
    }

    /// <summary>Adds <paramref name="text"/> to the literal the parts end with, or as one of its own.</summary>
    internal static void AddLiteral(List<NumberFormatPart> parts, string text)
    {
        if (text.Length == 0)
        {
            return;
        }

        if (parts.Count > 0 && parts[parts.Count - 1].Type is "literal")
        {
            parts[parts.Count - 1] = new NumberFormatPart("literal", parts[parts.Count - 1].Value + text);
        }
        else
        {
            parts.Add(new NumberFormatPart("literal", text));
        }
    }

    private static bool IsSeparator(char c) => char.IsWhiteSpace(c) || Data.NumberSymbols.IsBidiControl(c);
}

/// <summary>
/// https://tc39.es/ecma402/#numberformat-objects
/// Represents an Intl.NumberFormat instance with locale-aware number formatting.
/// </summary>
internal sealed partial class JsNumberFormat : ObjectInstance
{
    /// <summary>
    /// The function the <c>format</c> getter answers ([[BoundFormat]]); created on the first read and the same object on every later one.
    /// </summary>
    internal Jint.Runtime.Interop.ClrFunction? BoundFormat;

    internal JsNumberFormat(
        Engine engine,
        ObjectInstance prototype,
        string locale,
        in Data.ResolvedNumberingSystem numberingSystem,
        in Data.LocaleNumberData localeData,
        string style,
        string? currency,
        CurrencyData? currencyData,
        string? currencyDisplay,
        string? currencySign,
        string? unit,
        string? unitDisplay,
        string notation,
        string compactDisplay,
        string signDisplay,
        string useGrouping,
        in NumberFormatDigitOptions digitOptions) : base(engine)
    {
        _prototype = prototype;
        Locale = locale;
        _numberingSystem = numberingSystem;
        _numberSymbols = localeData.Symbols;
        Style = style;
        Currency = currency;
        CurrencyDisplay = currencyDisplay;
        CurrencySign = currencySign;
        Unit = unit;
        UnitDisplay = unitDisplay;
        Notation = notation;
        CompactDisplay = compactDisplay;
        SignDisplay = signDisplay;
        UseGrouping = useGrouping;
        _minimumGroupingDigits = useGrouping switch
        {
            "auto" => localeData.MinimumGroupingDigits,
            "min2" => System.Math.Max(2, localeData.MinimumGroupingDigits),
            _ => 1,
        };
        _groupSizes = GroupSizesOf(localeData.Patterns);
        _groupSeparator = _numberSymbols.Group;
        _decimalSeparator = _numberSymbols.Decimal;
        _percentPattern = localeData.Patterns.PercentPattern;
        _rangeSeparator = localeData.Patterns.RangeSeparator;
        if (currency is not null)
        {
            var own = LocaleData.CurrencyNames.GetLocale(locale).GetNames(currency);
            _groupSeparator = own?.GroupSeparator ?? _numberSymbols.CurrencyGroup;
            _decimalSeparator = own?.DecimalSeparator ?? _numberSymbols.CurrencyDecimal;
            _currencyData = currencyData;
            _currencySymbol = currencyDisplay switch
            {
                "code" => currency, // "USD"
                "narrowSymbol" => currencyData?.NarrowSymbol ?? currencyData?.Symbol ?? currency, // "$"
                _ => currencyData?.Symbol ?? currency, // "US$", or "$" where the locale's own dollar is meant
            };
            _currencyPattern = own?.Pattern
                               ?? (string.Equals(currencySign, "accounting", StringComparison.Ordinal) ? localeData.Patterns.AccountingPattern : localeData.Patterns.CurrencyPattern);
        }

        _digitOptions = digitOptions;
    }

    private readonly NumberFormatDigitOptions _digitOptions;
    private int MinimumIntegerDigits => _digitOptions.MinimumIntegerDigits;
    private int MinimumFractionDigits => _digitOptions.MinimumFractionDigits.GetValueOrDefault();
    private int MaximumFractionDigits => _digitOptions.MaximumFractionDigits.GetValueOrDefault();
    private int RoundingIncrement => _digitOptions.RoundingIncrement;
    private string RoundingMode => _digitOptions.RoundingMode;

    private readonly Data.ResolvedNumberingSystem _numberingSystem;

    /// <summary>
    /// The ILND strings https://tc39.es/ecma402/#sec-partitionnumberpattern writes for the decimal, group, percent,
    /// plus and minus parts: CLDR's symbols for the data locale and <c>[[NumberingSystem]]</c>, resolved once.
    /// </summary>
    private readonly Data.NumberSymbols _numberSymbols;

    /// <summary>
    /// How many digits the first group separator needs before it, under <c>[[UseGrouping]]</c>: what the locale asks for
    /// (<see cref="Data.LocaleNumberData.MinimumGroupingDigits"/>) for "auto", at least two for "min2", one for "always".
    /// </summary>
    private readonly int _minimumGroupingDigits;

    /// <summary>
    /// The digits between two group separators, CLDR's for the pattern this formatter writes with
    /// (<see cref="Data.LocaleNumberData.Patterns"/>).
    /// </summary>
    private readonly Data.GroupSizes _groupSizes;

    /// <summary>
    /// What stands between groups and before the fraction: for a currency, the ones the currency has in the locale, or else the
    /// monetary ones, CLDR's <c>currencyGroup</c> and <c>currencyDecimal</c>, which are the ordinary ones in most locales.
    /// </summary>
    private readonly string _groupSeparator;
    private readonly string _decimalSeparator;

    /// <summary>CLDR's text around a percentage (<see cref="Data.NumberPatterns.PercentPattern"/>).</summary>
    private readonly string _percentPattern;

    /// <summary>What CLDR writes between the ends of a range (<see cref="Data.NumberPatterns.RangeSeparator"/>).</summary>
    private readonly string _rangeSeparator;

    /// <summary>
    /// The text around an amount with its currency's symbol or code: the currency's own in the locale, or else the locale's for
    /// <c>[[CurrencySign]]</c>. Null without a currency.
    /// </summary>
    private readonly Data.CurrencyPattern? _currencyPattern;

    /// <summary>What <c>[[CurrencyDisplay]]</c> writes for the currency in <see cref="_currencyPattern"/>.</summary>
    private readonly string _currencySymbol = "";

    /// <summary>What the provider says of the currency, null if nothing or if it was not asked.</summary>
    private readonly CurrencyData? _currencyData;

    /// <summary>
    /// The patterns of <c>[[Unit]]</c> in <c>[[UnitDisplay]]</c> or of the currency's name, resolved when the first number is written.
    /// </summary>
    private PluralAffixes? _affixes;

    /// <summary>What compact notation abbreviates with, resolved when the first number is written.</summary>
    private Data.CompactPatterns? _compactPatterns;

    internal string Locale { get; }
    internal string NumberingSystem => _numberingSystem.Name;

    /// <summary>What <c>Intl.DurationFormat</c> writes between numbers of this locale and numbering system (<see cref="Data.NumberSymbols.TimeSeparator"/>).</summary>
    internal string TimeSeparator => _numberSymbols.TimeSeparator;

    internal string Style { get; }
    internal string? Currency { get; }
    internal string? CurrencyDisplay { get; }
    internal string? CurrencySign { get; }
    internal string? Unit { get; }
    internal string? UnitDisplay { get; }
    internal string Notation { get; }
    internal string CompactDisplay { get; }
    internal string SignDisplay { get; }
    internal string UseGrouping { get; }
    internal ref readonly NumberFormatDigitOptions DigitOptions => ref _digitOptions;

    /// <summary>
    /// Gets the CLDR provider from engine options.
    /// </summary>
    private ICldrProvider CldrProvider => _engine.Options.Intl.CldrProvider;
    private Data.CldrDataSet LocaleData => _engine.Options.Intl.LocaleData;

    /// <summary>
    /// Formats a number according to the formatter's locale and options.
    /// </summary>
    /// <remarks>
    /// https://tc39.es/ecma402/#sec-formatnumber is the concatenation of exactly the parts
    /// https://tc39.es/ecma402/#sec-formatnumbertoparts returns, so this reads that list rather than
    /// assembling a second one. Every lane that assembled a second one disagreed with the parts somewhere:
    /// the decimal lane handed its value to <c>double.ToString</c>, which rounds a custom format string at
    /// fifteen significant digits where https://tc39.es/ecma402/#sec-tointlmathematicalvalue reads
    /// seventeen, so <c>format(12345678901234567890)</c> wrote <c>…234,600,000</c> against the parts'
    /// <c>…567,000</c>.
    /// </remarks>
    internal string Format(double value) => Format(IntlMathematicalValue.Of(value));

    private static string ConcatenateParts(List<NumberFormatPart> parts)
    {
        if (parts.Count == 1)
        {
            return parts[0].Value;
        }

        var builder = new System.Text.StringBuilder();
        foreach (var part in parts)
        {
            builder.Append(part.Value);
        }

        return builder.ToString();
    }

    /// <summary>Distinguishes -0 from +0, which format differently but compare equal.</summary>
    private static bool IsNegativeZero(double value) => value == 0 && double.IsNegativeInfinity(1 / value);

    /// <summary>
    /// https://tc39.es/ecma402/#sec-formatnumber, for a value read as a mathematical value rather than a
    /// double: the concatenation of exactly the parts <see cref="FormatToParts(in IntlMathematicalValue)"/>
    /// returns.
    /// </summary>
    internal string Format(in IntlMathematicalValue value) => ConcatenateParts(FormatToParts(in value));

    /// <summary>
    /// https://tc39.es/ecma402/#sec-formatnumbertoparts, for a value read as a mathematical value rather
    /// than a double.
    /// </summary>
    /// <remarks>
    /// The value's digits are the only thing that depends on how it is held. Everything written around them — the currency
    /// pattern https://tc39.es/ecma402/#sec-getnumberformatpattern selects, its accounting form, the unit's
    /// two affixes, the percent sign and the sign itself — is one pattern walk, so a value read exactly cannot be dressed
    /// differently from the value a Number of the same size is dressed in.
    /// </remarks>
    internal List<NumberFormatPart> FormatToParts(in IntlMathematicalValue value)
    {
        var body = BodyOf(in value, out var sign);
        return FinishParts(WritePattern(in body, sign));
    }

    /// <summary>
    /// The digits https://tc39.es/ecma402/#sec-torawfixed writes for a non-negative
    /// <paramref name="absMantissa"/> × 10^-<paramref name="fractionDigits"/> already rounded at
    /// <see cref="MaximumFractionDigits"/>, trimmed of up to
    /// <c>maximumFractionDigits - minimumFractionDigits</c> trailing zeros.
    /// </summary>
    private NumberBody ExactBody(BigInteger absMantissa, int fractionDigits)
    {
        var digits = absMantissa.ToString("R", CultureInfo.InvariantCulture);

        string integerStr;
        string fractionStr;
        if (fractionDigits == 0)
        {
            integerStr = digits;
            fractionStr = string.Empty;
        }
        else if (digits.Length <= fractionDigits)
        {
            integerStr = "0";
            fractionStr = digits.PadLeft(fractionDigits, '0');
        }
        else
        {
            integerStr = digits.Substring(0, digits.Length - fractionDigits);
            fractionStr = digits.Substring(digits.Length - fractionDigits);
        }

        var minFrac = MinimumFractionDigits;
        if (fractionStr.Length > minFrac)
        {
            var keep = fractionStr.Length;
            while (keep > minFrac && fractionStr[keep - 1] == '0')
            {
                keep--;
            }

            fractionStr = fractionStr.Substring(0, keep);
        }
        else if (fractionStr.Length < minFrac)
        {
            fractionStr = fractionStr.PadRight(minFrac, '0');
        }

        return NumberBody.Finite(integerStr, fractionStr);
    }

    /// <summary>
    /// Formats a BigInteger according to the formatter's locale and options.
    /// </summary>
    internal string Format(BigInteger value) => Format(IntlMathematicalValue.Exact(value));

    /// <summary>
    /// Formats a number and returns an array of parts.
    /// https://tc39.es/ecma402/#sec-partitionnumberpattern
    /// </summary>
    /// <remarks>
    /// <para>
    /// https://tc39.es/ecma402/#sec-formatnumber is defined as the concatenation of exactly the parts
    /// https://tc39.es/ecma402/#sec-formatnumbertoparts returns, and <see cref="Format(double)"/> is now
    /// that concatenation, so <c>[[NumberingSystem]]</c>'s digits — and every other character — reach both
    /// lanes or neither. <c>IntlNumberFormatPartsTests.PartsConcatenateToFormat</c> still walks its grid of
    /// locales, numbering systems and styles: what it asserts is no longer that two assemblies agree but
    /// that this one assembly never throws or drops a part anywhere in the grid.
    /// </para>
    /// </remarks>
    internal List<NumberFormatPart> FormatToParts(double value) => FormatToParts(IntlMathematicalValue.Of(value));

    /// <summary>
    /// The last two steps every part list takes: its digits in <c>[[NumberingSystem]]</c>, and the bidi controls of
    /// its signs reported as literals. A Latin formatter whose symbols carry no bidi control takes neither.
    /// </summary>
    private List<NumberFormatPart> FinishParts(List<NumberFormatPart> parts)
    {
        parts = TransliterateParts(parts);
        return _numberSymbols.HasBidiControls ? SplitBidiControls(parts) : parts;
    }

    /// <summary>
    /// Reports the bidi controls a sign, the percent sign or a unit carries as literal parts around it, as ICU does: its
    /// formatted value trims U+200E, U+200F and U+061C off the ends of a field, so Arabic's minus <c>"\u061C-"</c> is a
    /// <c>literal</c> followed by a <c>minusSign</c> of <c>"-"</c>. A control lands in the literal next to it, if any.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<NumberFormatPart> SplitBidiControls(List<NumberFormatPart> parts)
    {
        var result = new List<NumberFormatPart>(parts.Count + 2);
        var lastIsSplitLiteral = false;
        foreach (var part in parts)
        {
            if (part.Type is not ("minusSign" or "plusSign" or "percentSign" or "exponentMinusSign" or "unit"))
            {
                if (lastIsSplitLiteral && string.Equals(part.Type, "literal", StringComparison.Ordinal))
                {
                    NumberFormatPart.AddLiteral(result, part.Value);
                }
                else
                {
                    result.Add(part);
                }

                lastIsSplitLiteral = false;
                continue;
            }

            Data.NumberSymbols.SplitBidiControls(part.Value, out var leading, out var core, out var trailing);
            NumberFormatPart.AddLiteral(result, leading);
            if (core.Length > 0)
            {
                result.Add(ReferenceEquals(core, part.Value) ? part : new NumberFormatPart(part.Type, core));
            }

            lastIsSplitLiteral = trailing.Length > 0;
            NumberFormatPart.AddLiteral(result, trailing);
        }

        return result;
    }

    /// <summary>
    /// Rewrites every part that carries the number itself in <c>[[NumberingSystem]]</c>, leaving the
    /// pattern text alone.
    /// </summary>
    private List<NumberFormatPart> TransliterateParts(List<NumberFormatPart> parts)
    {
        if (!_numberingSystem.RewritesDigits)
        {
            return parts;
        }

        for (var i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            var transliterated = TransliterateNumericPart(part.Type, part.Value);
            if (!ReferenceEquals(transliterated, part.Value))
            {
                parts[i] = new NumberFormatPart(part.Type, transliterated);
            }
        }

        return parts;
    }

    /// <summary>
    /// Rewrites one part's value in this formatter's numbering system, for the part types
    /// https://tc39.es/ecma402/#sec-partitionnumberpattern fills from the number's own digits. A currency
    /// symbol, a unit name and a literal are pattern text, not a number, and keep the characters the pattern
    /// gave them.
    /// </summary>
    /// <remarks>
    /// A separator is not here: the decimal and the group parts were written with <see cref="_numberSymbols"/>, which are
    /// already the numbering system's — <c>arab</c>'s U+066B and U+066C.
    /// </remarks>
    private string TransliterateNumericPart(string type, string value)
    {
        return type switch
        {
            "integer" or "fraction" or "exponentInteger" => _numberingSystem.TransliterateDigitsOnly(value),
            _ => value
        };
    }

    /// <summary>
    /// What a pattern walk writes where https://tc39.es/ecma402/#sec-partitionnumberpattern puts its
    /// <c>number</c> part: the digits https://tc39.es/ecma402/#sec-formatnumberstring produced, or the
    /// single part https://tc39.es/ecma402/#sec-partitionnotationsubpattern makes of NaN and infinity.
    /// </summary>
    /// <remarks>
    /// The digits are carried as the two strings ToRawFixed wrote and not as a <c>long</c> plus a
    /// <c>double</c>, because the same pattern walk has to serve a value read exactly — a BigInt, a long
    /// decimal string — as well as one read as a <see cref="double"/>, and an exact value's digits are
    /// not a <c>long</c>. <see cref="FractionDigits"/> is empty when ToRawFixed's last two steps removed
    /// every one of them, which is what decides whether a decimal separator is written at all: neither
    /// lane writes a separator with nothing after it. Under a notation the digits are the scaled number's, and
    /// <see cref="Exponent"/> and <see cref="Compact"/> say what was scaled away.
    /// </remarks>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly record struct NumberBody(string IntegerDigits, string FractionDigits, NumberFormatPart? NonFinite)
    {
        internal static NumberBody Finite(string integerDigits, string fractionDigits) => new(integerDigits, fractionDigits, null);

        internal static NumberBody Of(NumberFormatPart nonFinite) => new("", "", nonFinite);

        /// <summary>The power of ten the digits are scaled down by, https://tc39.es/ecma402/#sec-computeexponent's.</summary>
        internal int Exponent { get; init; }

        /// <summary>The pattern compact notation abbreviates the number with, or null where it is written out.</summary>
        internal Data.CompactPattern? Compact { get; init; }

        /// <summary>The sign, if it is <see cref="Compact"/>'s to write (<see cref="Data.CompactPattern.HasSign"/>).</summary>
        internal SignDecision CompactSign { get; init; }

        /// <summary>Whether every digit written is a zero, which is what <c>signDisplay</c> reads.</summary>
        internal bool IsZero => IsAllZeros(IntegerDigits) && IsAllZeros(FractionDigits);

        /// <summary>Whether the fraction digits, if there are any, are all zeros.</summary>
        internal bool HasIntegerValue => IsAllZeros(FractionDigits);

        private static bool IsAllZeros(string digits)
        {
            foreach (var c in digits)
            {
                if (c != '0')
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>
    /// The operands plural rules read from a finite value as https://tc39.es/ecma402/#sec-formatnumberstring writes it, in this
    /// notation and before a separator, sign or pattern goes around the digits.
    /// </summary>
    internal Data.PluralOperands PluralOperandsOf(in IntlMathematicalValue value)
    {
        var body = FormatFinite(in value);
        return Data.PluralOperands.OfScaled(body.IntegerDigits, body.FractionDigits, body.Exponent);
    }

    /// <summary>The digits of a finite value, scaled first where the style or the notation asks for it.</summary>
    private NumberBody FormatFinite(in IntlMathematicalValue value)
    {
        var exact = value.IsExact ? value : ExactlyAsWritten(value.Number);
        return IsScaled ? FormatScaledToString(in exact) : FormatNumericToString(in exact);
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-formatnumberstring over a finite value: the digits, before any pattern
    /// is written around them.
    /// </summary>
    /// <remarks>
    /// The specification computes these once, for every style and every carrier — the style decides only what
    /// is written around them. The value keeps its sign here even though only its digits come back, because
    /// <c>GetUnsignedRoundingMode</c> reads it: <c>ceil</c> rounds a positive value's magnitude up and a
    /// negative one's down.
    /// </remarks>
    private NumberBody FormatNumericToString(in IntlMathematicalValue value)
    {
        var body = RoundedBody(in value);

        // The rounded number decides: 1.999 as $2.00 is an integer too
        return string.Equals(_digitOptions.TrailingZeroDisplay, "stripIfInteger", StringComparison.Ordinal) && body.HasIntegerValue
            ? body with { FractionDigits = "" }
            : body;
    }

    private NumberBody RoundedBody(in IntlMathematicalValue value)
    {
        if (string.Equals(_digitOptions.RoundingPriority, "auto", StringComparison.Ordinal))
        {
            return _digitOptions.MinimumSignificantDigits.HasValue
                ? RawPrecisionBody(in value, out _)
                : RawFixedBody(in value);
        }

        // more-precision and less-precision compute both and keep one, chosen by which rounded further:
        // ToRawFixed's magnitude is -maximumFractionDigits and ToRawPrecision's is e - p + 1.
        var significant = RawPrecisionBody(in value, out var significantMagnitude);
        var fixedIsMorePrecise = -MaximumFractionDigits < significantMagnitude;
        var takeFixed = string.Equals(_digitOptions.RoundingPriority, "morePrecision", StringComparison.Ordinal)
            ? fixedIsMorePrecise
            : !fixedIsMorePrecise;

        return takeFixed ? RawFixedBody(in value) : significant;
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-torawfixed over a finite value.
    /// </summary>
    private NumberBody RawFixedBody(in IntlMathematicalValue value)
    {
        var fractionDigits = value.FractionDigits;
        var absMantissa = BigInteger.Abs(value.Mantissa);
        if (fractionDigits <= MaximumFractionDigits && RoundingIncrement == 1)
        {
            return ExactBody(absMantissa, fractionDigits);
        }

        if (fractionDigits < MaximumFractionDigits)
        {
            absMantissa *= BigInteger.Pow(10, MaximumFractionDigits - fractionDigits);
            fractionDigits = MaximumFractionDigits;
        }

        var unit = BigInteger.Pow(10, fractionDigits - MaximumFractionDigits) * RoundingIncrement;
        return ExactBody(DivideRounded(absMantissa, unit, value.Mantissa.Sign < 0) * RoundingIncrement, MaximumFractionDigits);
    }

    /// <summary>
    /// <paramref name="absValue"/> / <paramref name="unit"/> to a whole number, by
    /// https://tc39.es/ecma402/#sec-applyunsignedroundingmode of the mode
    /// https://tc39.es/ecma402/#sec-getunsignedroundingmode gives <see cref="RoundingMode"/> and the value's sign.
    /// </summary>
    private BigInteger DivideRounded(BigInteger absValue, BigInteger unit, bool isNegative)
    {
        var quotient = BigInteger.DivRem(absValue, unit, out var remainder);
        if (remainder.IsZero)
        {
            return quotient;
        }

        return RoundsUp((remainder * 2).CompareTo(unit), quotient.IsEven, isNegative) ? quotient + BigInteger.One : quotient;
    }

    /// <summary>
    /// The first <paramref name="keep"/> of more <paramref name="digits"/>, rounded as <see cref="DivideRounded"/> does. A
    /// carry out of the first digit raises <paramref name="exponent"/>, and leaves the zeros it makes to the caller.
    /// </summary>
    private string RoundDigits(string digits, int keep, bool isNegative, ref int exponent)
    {
        var dropped = digits.AsSpan(keep).TrimEnd('0');
        if (dropped.IsEmpty)
        {
            return digits.Substring(0, keep);
        }

        var toHalf = dropped[0] == '5' ? dropped.Length - 1 : dropped[0] - '5';
        var isEven = (digits[keep - 1] - '0') % 2 == 0;
        if (!RoundsUp(toHalf, isEven, isNegative))
        {
            return digits.Substring(0, keep);
        }

        var last = keep - 1;
        while (last >= 0 && digits[last] == '9')
        {
            last--;
        }

        if (last < 0)
        {
            exponent++;
            return "1";
        }

        return digits.Substring(0, last) + (char) (digits[last] + 1);
    }

    /// <summary>
    /// Whether the magnitude of a number between two candidates becomes the larger one. <paramref name="toHalf"/> has the sign
    /// of its distance from the middle, and <paramref name="isEven"/> is about the smaller candidate.
    /// </summary>
    private bool RoundsUp(int toHalf, bool isEven, bool isNegative) => RoundingMode switch
    {
        "ceil" => !isNegative,
        "floor" => isNegative,
        "expand" => true,
        "trunc" => false,
        _ when toHalf != 0 => toHalf > 0,
        "halfCeil" => !isNegative,
        "halfFloor" => isNegative,
        "halfTrunc" => false,
        "halfEven" => !isEven,
        _ => true // halfExpand
    };

    /// <summary>
    /// https://tc39.es/ecma402/#sec-torawprecision over a finite value, reporting the
    /// <c>[[RoundingMagnitude]]</c> the priority comparison reads.
    /// </summary>
    private NumberBody RawPrecisionBody(in IntlMathematicalValue value, out int roundingMagnitude)
    {
        var minSig = _digitOptions.MinimumSignificantDigits.GetValueOrDefault();
        var maxSig = _digitOptions.MaximumSignificantDigits.GetValueOrDefault();
        if (value.Mantissa.IsZero)
        {
            roundingMagnitude = 1 - maxSig;
            return RawPrecision("0", 0, minSig, maxSig);
        }

        var digits = BigInteger.Abs(value.Mantissa).ToString("R", CultureInfo.InvariantCulture);
        var exponent = digits.Length - 1 - value.FractionDigits;
        if (digits.Length > maxSig)
        {
            digits = RoundDigits(digits, maxSig, value.Mantissa.Sign < 0, ref exponent);
        }

        roundingMagnitude = exponent - maxSig + 1;
        return RawPrecision(digits, exponent, minSig, maxSig);
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-torawprecision's last steps: <paramref name="significand"/> × 10^
    /// <paramref name="exponent"/> written out to <paramref name="maxSig"/> digits, split at the decimal
    /// point, and stripped of up to <c>maxSig - minSig</c> trailing zeros.
    /// </summary>
    /// <remarks>
    /// The trim is the step the parts lane never had, which is why <c>maximumSignificantDigits: 2</c> wrote
    /// <c>"0.40"</c> where the string lane wrote <c>"0.4"</c>.
    /// </remarks>
    private static NumberBody RawPrecision(string significand, int exponent, int minSig, int maxSig)
    {
        var m = significand.PadRight(maxSig, '0');

        string integerStr;
        string fractionStr;
        if (exponent >= maxSig - 1)
        {
            integerStr = m + new string('0', exponent - maxSig + 1);
            fractionStr = string.Empty;
        }
        else if (exponent >= 0)
        {
            integerStr = m.Substring(0, exponent + 1);
            fractionStr = m.Substring(exponent + 1);
        }
        else
        {
            integerStr = "0";
            fractionStr = new string('0', -(exponent + 1)) + m;
        }

        var cut = maxSig - minSig;
        var keep = fractionStr.Length;
        while (cut > 0 && keep > 0 && fractionStr[keep - 1] == '0')
        {
            keep--;
            cut--;
        }

        return NumberBody.Finite(integerStr, keep == fractionStr.Length ? fractionStr : fractionStr.Substring(0, keep));
    }

    /// <summary>
    /// A non-negative finite <see cref="double"/> as significant digits and the exponent of the first of
    /// them, which is how https://tc39.es/ecma402/#sec-tointlmathematicalvalue reads a Number: the digits
    /// of <c>Number::toString</c>, the shortest decimal that reads back as this double.
    /// </summary>
    /// <remarks>
    /// Reading the double's own binary expansion instead is what made <c>minimumSignificantDigits: 3</c>
    /// write <c>"0.400000000000000022204"</c> for <c>0.4</c>: the Intl mathematical value of the Number
    /// <c>0.4</c> is exactly four tenths, because the specification reads it through
    /// <c>Number::toString</c> before it reads it as a mathematical value at all.
    /// </remarks>
    private static void DecimalDigitsOf(double absValue, out string significand, out int exponent)
    {
        var text = Number.NumberPrototype.ToNumberString(absValue);

        var exponentIndex = text.IndexOf('e');
        var written = 0;
        if (exponentIndex >= 0)
        {
            written = int.Parse(text.AsSpan(exponentIndex + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            text = text.Substring(0, exponentIndex);
        }

        var point = text.IndexOf('.');
        var digits = point < 0 ? text : text.Remove(point, 1);
        var integerLength = point < 0 ? text.Length : point;

        var first = 0;
        while (first < digits.Length - 1 && digits[first] == '0')
        {
            first++;
        }

        var last = digits.Length;
        while (last > first + 1 && digits[last - 1] == '0')
        {
            last--;
        }

        significand = digits.Substring(first, last - first);
        exponent = integerLength - 1 - first + written;
    }

    /// <summary>The digits of <c>Number::toString</c> of a finite <paramref name="value"/>, held exactly.</summary>
    private static IntlMathematicalValue ExactlyAsWritten(double value)
    {
        DecimalDigitsOf(System.Math.Abs(value), out var significand, out var exponent);
        var mantissa = BigInteger.Parse(significand, CultureInfo.InvariantCulture);
        return IntlMathematicalValue.Exact(value, value < 0 ? -mantissa : mantissa, significand.Length - 1 - exponent);
    }

    /// <summary>What a pattern goes around for a value, and the sign that selects the pattern.</summary>
    private NumberBody BodyOf(in IntlMathematicalValue value, out SignDecision sign)
    {
        if (!value.IsExact && !double.IsFinite(value.Number))
        {
            return NonFiniteBody(value.Number, out sign);
        }

        var body = FormatFinite(in value);

        // negative zero takes the negative pattern too, per https://tc39.es/ecma402/#sec-getnumberformatpattern
        var isNegative = value.IsExact ? value.Mantissa.Sign < 0 : value.Number < 0 || IsNegativeZero(value.Number);
        sign = SignFor(isNegative, body.IsZero);
        return body;
    }

    /// <summary>
    /// Walks the pattern https://tc39.es/ecma402/#sec-getnumberformatpattern selects for this style around
    /// <paramref name="number"/>, whatever it is: an ordinary one, one under a notation, NaN or an infinity.
    /// </summary>
    /// <param name="number">The number.</param>
    /// <param name="sign">Its sign.</param>
    /// <param name="withName">False to leave out the name of the unit or the currency, which a range writes once.</param>
    private List<NumberFormatPart> WritePattern(in NumberBody number, SignDecision sign, bool withName = true)
    {
        var parts = new List<NumberFormatPart>();
        var body = number;
        if (body.Compact is { HasSign: true })
        {
            body = body with { CompactSign = sign };
            sign = default;
        }

        switch (Style)
        {
            case "currency" when !IsCurrencyName:
                AppendCurrencyParts(parts, in body, sign);
                break;
            case "percent":
                AppendPercentParts(parts, in body, sign);
                break;
            case "currency" or "unit":
                AppendNamedParts(parts, in body, sign, withName);
                break;
            default:
                AppendSignPart(parts, sign);
                AddNumberParts(parts, in body);
                break;
        }

        if (body.Compact is not null)
        {
            MergeLiterals(parts);
        }

        return parts;
    }

    /// <summary>
    /// Joins the literals two patterns wrote side by side: Hebrew's <c>1.2K</c> ends with a bidi control, and a space separates
    /// it from its unit.
    /// </summary>
    private static void MergeLiterals(List<NumberFormatPart> parts)
    {
        for (var i = parts.Count - 1; i > 0; i--)
        {
            if (parts[i].Type is "literal" && parts[i - 1].Type is "literal")
            {
                parts[i - 1] = new NumberFormatPart("literal", parts[i - 1].Value + parts[i].Value);
                parts.RemoveAt(i);
            }
        }
    }

    /// <summary>
    /// NaN or an infinity, which chooses only the number's own text.
    /// </summary>
    /// <remarks>
    /// https://tc39.es/ecma402/#sec-partitionnumberpattern's non-finite branches set nothing but
    /// <c>formattedString</c>: the pattern https://tc39.es/ecma402/#sec-getnumberformatpattern selects is
    /// still selected and still walked, so the currency symbol, the unit and the percent sign are written
    /// around it exactly as they are around a finite value. That algorithm reads NaN as
    /// <c>positive-zero</c> and each infinity as the non-zero category of its own sign, which is what
    /// decides the sign below. https://tc39.es/ecma402/#sec-partitionnotationsubpattern then makes the
    /// number one part and never a notation sub-pattern, so no exponent is written for it either.
    /// </remarks>
    private NumberBody NonFiniteBody(double value, out SignDecision sign)
    {
        var isNaN = double.IsNaN(value);
        var isNegative = double.IsNegativeInfinity(value);
        var showNegativeSign = isNegative && !string.Equals(SignDisplay, "never", StringComparison.Ordinal);
        var showPositiveSign = !isNegative && SignDisplay switch
        {
            "always" => true,
            // NaN is the zero category, so "exceptZero" leaves it unsigned while +∞ takes a plus
            "exceptZero" => !isNaN,
            _ => false
        };

        sign = new SignDecision(showNegativeSign, showPositiveSign);
        return NumberBody.Of(isNaN
            ? new NumberFormatPart("nan", _numberSymbols.NaN)
            : new NumberFormatPart("infinity", _numberSymbols.Infinity));
    }

    /// <summary>Which of the two signs a pattern writes.</summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly record struct SignDecision(bool ShowNegative, bool ShowPositive)
    {
        /// <summary>
        /// Whether the locale's approximately sign stands before it, or where a sign would: <c>~$3</c>, <c>~-$3</c>.
        /// </summary>
        internal bool ShowApproximately { get; init; }
    }

    /// <summary>
    /// Which sign https://tc39.es/ecma402/#sec-getnumberformatpattern selects a pattern for, read from
    /// <c>[[SignDisplay]]</c> and from whether the digits that were produced are all zeros.
    /// </summary>
    /// <remarks>
    /// One decision for every style and every notation, because the algorithm makes it once: the pattern
    /// is chosen before it is walked, and what is walked around is the only thing a style changes.
    /// </remarks>
    private SignDecision SignFor(bool isNegative, bool displaysAsZero) => SignDisplay switch
    {
        "always" => new SignDecision(isNegative, !isNegative),
        "exceptZero" => new SignDecision(isNegative && !displaysAsZero, !isNegative && !displaysAsZero),
        "negative" => new SignDecision(isNegative && !displaysAsZero, false),
        "never" => new SignDecision(false, false),
        _ => new SignDecision(isNegative, false)
    };

    /// <remarks>
    /// ECMA-402 calls the sign "the ILND String representing the minus sign", so it is the locale's own
    /// datum in every lane, and its numbering system's: <c>ar</c>'s Latin minus is U+200E LEFT-TO-RIGHT MARK
    /// followed by <c>-</c>, its Arabic-Indic one U+061C ARABIC LETTER MARK followed by <c>-</c>.
    /// </remarks>
    private void AppendSignPart(List<NumberFormatPart> parts, SignDecision sign)
    {
        if (sign.ShowApproximately)
        {
            parts.Add(new NumberFormatPart("approximatelySign", _numberSymbols.ApproximatelySign));
        }

        if (sign.ShowNegative)
        {
            parts.Add(new NumberFormatPart("minusSign", _numberSymbols.MinusSign));
        }
        else if (sign.ShowPositive)
        {
            parts.Add(new NumberFormatPart("plusSign", _numberSymbols.PlusSign));
        }
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-partitionnotationsubpattern: the number and, under a notation, its abbreviation or
    /// exponent, which stand together wherever the style's pattern has its number.
    /// </summary>
    private void AddNumberParts(List<NumberFormatPart> parts, in NumberBody body)
    {
        if (body.NonFinite is { } nonFinite)
        {
            parts.Add(nonFinite);
        }
        else if (body.Compact is { } compact)
        {
            AddCompactParts(parts, compact, in body);
        }
        else
        {
            AddDigitParts(parts, in body);
            if (Notation is "scientific" or "engineering")
            {
                parts.Add(new NumberFormatPart("exponentSeparator", _numberSymbols.ExponentSeparator));
                if (body.Exponent < 0)
                {
                    parts.Add(new NumberFormatPart("exponentMinusSign", _numberSymbols.MinusSign));
                }

                parts.Add(new NumberFormatPart("exponentInteger", System.Math.Abs(body.Exponent).ToString(CultureInfo.InvariantCulture)));
            }
        }
    }

    private void AddDigitParts(List<NumberFormatPart> parts, in NumberBody body)
    {
        FormatIntegerToParts(parts, body.IntegerDigits);

        if (body.FractionDigits.Length > 0)
        {
            parts.Add(new NumberFormatPart("decimal", _decimalSeparator));
            parts.Add(new NumberFormatPart("fraction", body.FractionDigits));
        }
    }

    /// <summary>
    /// Walks CLDR's compact pattern around the scaled number, writing the <c>compactSymbol</c> or <c>compactName</c> of
    /// https://tc39.es/ecma402/#sec-partitionnotationsubpattern, which can stand on either side of it or for it, and the
    /// currency where the pattern has one.
    /// </summary>
    private void AddCompactParts(List<NumberFormatPart> parts, Data.CompactPattern compact, in NumberBody body)
    {
        var patternParts = compact.Parts;
        for (var i = 0; i < patternParts.Length; i++)
        {
            switch (patternParts[i].Type)
            {
                case Data.CompactPattern.Number:
                    AddDigitParts(parts, in body);
                    break;
                case Data.CompactPattern.Sign:
                    AppendSignPart(parts, body.CompactSign);
                    break;
                case Data.CompactPattern.Currency:
                    AppendCurrencySymbol(
                        parts,
                        followsDigit: i > 0 && patternParts[i - 1].Type is Data.CompactPattern.Number,
                        precedesDigit: i + 1 < patternParts.Length && patternParts[i + 1].Type is Data.CompactPattern.Number);
                    break;
                default:
                    parts.Add(patternParts[i]);
                    break;
            }
        }
    }

    /// <summary>
    /// Whether the digits written are not the value's own, but those of the value <see cref="FormatScaledToString"/> scales it to.
    /// </summary>
    private bool IsScaled
        => string.Equals(Style, "percent", StringComparison.Ordinal) || !string.Equals(Notation, "standard", StringComparison.Ordinal);

    /// <summary>
    /// The digits https://tc39.es/ecma402/#sec-partitionnumberpattern writes for an exact value it scales first: a percentage by
    /// a hundred, and a number under a notation by the exponent https://tc39.es/ecma402/#sec-computeexponent picks.
    /// </summary>
    /// <remarks>
    /// Scaling moves the decimal point in the digits of the value, which for a Number are those of <c>Number::toString</c>.
    /// Multiplying and dividing the <see cref="double"/> would add digits the value does not have, which a rounding mode such as
    /// <c>ceil</c> then rounds up, and would overflow near <see cref="double.MaxValue"/>. The value's sign takes part in the
    /// rounding that can carry into the next magnitude, as in ICU: under <c>ceil</c>, compact notation writes 999999 as
    /// <c>1M</c> and -999999 as <c>-999K</c>.
    /// </remarks>
    private NumberBody FormatScaledToString(in IntlMathematicalValue value)
    {
        if (value.Mantissa.IsZero)
        {
            return FormatNumericToString(in value);
        }

        var exact = string.Equals(Style, "percent", StringComparison.Ordinal) ? value.TimesPowerOfTen(2) : value;
        var magnitude = exact.Magnitude;
        var exponent = ComputeExponentForMagnitude(magnitude);
        var body = FormatNumericToString(exact.TimesPowerOfTen(-exponent));
        if (!body.IsZero && MagnitudeOf(in body) != magnitude - exponent)
        {
            // rounding carried into the next magnitude, which can have an exponent of its own: 999999 is 1M, not 1000K
            magnitude++;
            var carriedExponent = ComputeExponentForMagnitude(magnitude);
            if (carriedExponent != exponent)
            {
                exponent = carriedExponent;
                body = FormatNumericToString(exact.TimesPowerOfTen(-exponent));
            }
        }

        if (exponent == 0 || !string.Equals(Notation, "compact", StringComparison.Ordinal))
        {
            return body with { Exponent = exponent };
        }

        var compact = CompactPatterns.PatternOf(magnitude, Locale, isNegative: value.Mantissa.Sign < 0, body.IntegerDigits, body.FractionDigits);

        // Venetian writes 2000 as "2 mila" but has 1000 written out, which only its plural category tells
        return compact is null ? FormatNumericToString(in exact) : body with { Exponent = exponent, Compact = compact };
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-computeexponentformagnitude, whose compact branch is the locale's own datum.
    /// </summary>
    private int ComputeExponentForMagnitude(int magnitude) => Notation switch
    {
        "scientific" => magnitude,
        "engineering" => (int) (System.Math.Floor(magnitude / 3.0) * 3),
        "compact" => CompactPatterns.ExponentOf(magnitude),
        _ => 0,
    };

    /// <summary>
    /// CLDR's compact patterns for this formatter. They have the currency in them beside its symbol or code, where CLDR has
    /// no long form, so the short one is written, as in ICU: <c>$1.2K</c>, but <c>1.2 thousand US dollars</c>.
    /// </summary>
    private Data.CompactPatterns CompactPatterns => _compactPatterns ??= LocaleData.CompactPatterns.GetPatterns(
        Locale,
        NumberingSystem,
        string.Equals(Style, "currency", StringComparison.Ordinal) && !IsCurrencyName ? Data.CompactForm.Currency
            : string.Equals(CompactDisplay, "long", StringComparison.Ordinal) ? Data.CompactForm.Long
            : Data.CompactForm.Short);

    /// <summary>The power of ten of the first digit these digits carry.</summary>
    private static int MagnitudeOf(in NumberBody body)
    {
        var integerDigits = body.IntegerDigits;
        if (integerDigits.Length > 0 && integerDigits[0] != '0')
        {
            return integerDigits.Length - 1;
        }

        var fractionDigits = body.FractionDigits;
        for (var i = 0; i < fractionDigits.Length; i++)
        {
            if (fractionDigits[i] != '0')
            {
                return -(i + 1);
            }
        }

        return 0;
    }

    /// <summary>
    /// The sizes of the pattern ICU's <c>getPatternForStyle</c> picks for this style: a currency amount beside the currency's
    /// name and a percent unit written out stand in the decimal pattern. Under "always" a pattern without separators groups
    /// by threes, as in ICU's <c>Grouper</c>.
    /// </summary>
    private Data.GroupSizes GroupSizesOf(Data.NumberPatterns patterns)
    {
        var sizes = Style switch
        {
            "percent" => patterns.Percent,
            "unit" when IsPercentUnitSign => patterns.Percent,
            "currency" when !IsCurrencyName
                => string.Equals(CurrencySign, "accounting", StringComparison.Ordinal) ? patterns.Accounting : patterns.Currency,
            _ => patterns.Decimal,
        };

        return sizes.Primary == 0 && string.Equals(UseGrouping, "always", StringComparison.Ordinal) ? new Data.GroupSizes(3, 3) : sizes;
    }

    /// <summary>
    /// The digits of an integer and the separators between its groups. Nothing is grouped when fewer than
    /// <see cref="_minimumGroupingDigits"/> digits would stand before the rightmost separator, as in ICU's <c>Grouper</c>.
    /// </summary>
    private void FormatIntegerToParts(List<NumberFormatPart> parts, string intStr)
    {
        // Pad with zeros if needed
        if (intStr.Length < MinimumIntegerDigits)
        {
            intStr = intStr.PadLeft(MinimumIntegerDigits, '0');
        }

        var (primary, secondary) = _groupSizes;
        var beforePrimary = intStr.Length - primary;
        if (primary == 0 || beforePrimary < _minimumGroupingDigits || string.Equals(UseGrouping, "false", StringComparison.Ordinal))
        {
            parts.Add(new NumberFormatPart("integer", intStr));
            return;
        }

        // the leftmost group has the digits the full ones after it leave over
        var start = 0;
        for (var end = (beforePrimary - 1) % secondary + 1; end <= beforePrimary; end += secondary)
        {
            parts.Add(new NumberFormatPart("integer", intStr.Substring(start, end - start)));
            parts.Add(new NumberFormatPart("group", _groupSeparator));
            start = end;
        }

        parts.Add(new NumberFormatPart("integer", intStr.Substring(start)));
    }

    /// <summary>
    /// Walks CLDR's currency or accounting pattern around whatever number stands in it, the one
    /// https://tc39.es/ecma402/#sec-getnumberformatpattern selects by the number's sign.
    /// </summary>
    private void AppendCurrencyParts(List<NumberFormatPart> parts, in NumberBody body, SignDecision sign)
    {
        if (body.Compact is not null)
        {
            // CLDR's compact patterns have the currency in them and no accounting form, so an abbreviated amount has the sign, as in ICU
            AppendSignPart(parts, sign);
            AddNumberParts(parts, in body);
            return;
        }

        var pattern = sign.ShowNegative ? _currencyPattern!.Negative
            : sign.ShowPositive || sign.ShowApproximately ? _currencyPattern!.Positive
            : _currencyPattern!.Unsigned;
        AppendPatternParts(parts, pattern, in body, sign);
    }

    /// <summary>
    /// Writes the currency's symbol or code and the no-break space every locale's
    /// <see href="https://www.unicode.org/reports/tr35/tr35-numbers.html#Currencies">currencySpacing</see> puts between it and a
    /// digit next to it, unless its character there is a symbol or a separator: <c>US$1</c>, but <c>USD 1</c>.
    /// </summary>
    private void AppendCurrencySymbol(List<NumberFormatPart> parts, bool followsDigit, bool precedesDigit)
    {
        var symbol = _currencySymbol;
        if (symbol.Length == 0)
        {
            return;
        }

        if (followsDigit && NeedsSpace(symbol[0]))
        {
            AddSpacing();
        }

        NumberFormatPart.AddAffix(parts, "currency", symbol);
        if (precedesDigit && NeedsSpace(symbol[symbol.Length - 1]))
        {
            AddSpacing();
        }

        void AddSpacing()
        {
            if (parts[parts.Count - 1].Type is "literal")
            {
                NumberFormatPart.AddLiteral(parts, "\u00a0");
            }
            else
            {
                parts.Add(new NumberFormatPart("literal", "\u00a0") { IsCurrencySpacing = true });
            }
        }

        bool NeedsSpace(char c) => !char.IsSymbol(c) && !char.IsSeparator(c) && _numberingSystem.HasDecimalDigits;
    }

    /// <summary>
    /// Walks CLDR's percent pattern around whatever number stands in it, so the percent sign is written for a non-finite value
    /// as it is for a finite one.
    /// </summary>
    private void AppendPercentParts(List<NumberFormatPart> parts, in NumberBody body, SignDecision sign, string percentSignType = "percentSign")
        => AppendPatternParts(parts, _percentPattern, in body, sign, percentSignType);

    /// <summary>
    /// Walks <paramref name="pattern"/> around a number: <c>0</c> is where the number goes, <c>-</c> its sign, <c>%</c> the percent
    /// sign and <c>¤</c> the currency, and anything else is a literal.
    /// </summary>
    private void AppendPatternParts(List<NumberFormatPart> parts, string pattern, in NumberBody body, SignDecision sign, string percentSignType = "percentSign")
    {
        for (var i = 0; i < pattern.Length; i++)
        {
            switch (pattern[i])
            {
                case '-':
                    AppendSignPart(parts, sign);
                    break;
                case '0':
                    AddNumberParts(parts, in body);
                    break;
                case '%':
                    parts.Add(new NumberFormatPart(percentSignType, _numberSymbols.PercentSign));
                    break;
                case '\u00a4':
                    // a text for NaN can have digits too: Konkani's in Devanagari is 0/0
                    var number = body.NonFinite?.Value ?? "0";
                    AppendCurrencySymbol(
                        parts,
                        followsDigit: i > 0 && pattern[i - 1] == '0' && char.IsDigit(number[number.Length - 1]),
                        precedesDigit: i + 1 < pattern.Length && pattern[i + 1] == '0' && char.IsDigit(number[0]));
                    break;
                default:
                    NumberFormatPart.AddLiteral(parts, pattern[i].ToString());
                    break;
            }
        }
    }

    /// <summary>
    /// Whether <c>[[Unit]]</c> is the percent sign rather than the word: ICU writes it with the percent style's pattern then,
    /// so the locale's percent sign stands where that style puts it.
    /// </summary>
    private bool IsPercentUnitSign
        => string.Equals(Unit, "percent", StringComparison.Ordinal) && !string.Equals(UnitDisplay, "long", StringComparison.Ordinal);

    /// <summary>
    /// Whether an amount has its currency's name beside it. ICU writes it as it does a number with a unit then, with the decimal
    /// style's pattern, whatever <c>[[CurrencySign]]</c> says.
    /// </summary>
    private bool IsCurrencyName => string.Equals(CurrencyDisplay, "name", StringComparison.Ordinal);

    /// <summary>
    /// Walks the pattern of the unit's or the currency's name for the number's plural category around it, both of the pattern's
    /// sides included.
    /// </summary>
    /// <remarks>
    /// A pattern can put text on either side — <c>ja-JP</c>'s long kilometre-per-hour is
    /// <c>"時速 {0} キロメートル"</c> — and https://tc39.es/ecma402/#sec-partitionnumberpattern appends a
    /// <c>unit</c> part for each, the leading one before the sign. A pattern can also stand for the number: Arabic's long
    /// year is <c>سنة</c> for one and <c>سنتان</c> for two, and then neither the digits nor the sign is written, as in ICU.
    /// </remarks>
    private void AppendNamedParts(List<NumberFormatPart> parts, in NumberBody body, SignDecision sign, bool withName)
    {
        var names = NameAffixes;
        if (names.IsPercentSign)
        {
            AppendPercentParts(parts, in body, sign, percentSignType: "unit");
            return;
        }

        var affixes = withName ? names.Of(names.CategoryOf(Locale, in body)) : Affixes.None;
        parts.AddRange(affixes.BeforeNumber);
        if (affixes.HasNumber)
        {
            AppendSignPart(parts, sign);
            AddNumberParts(parts, in body);
            parts.AddRange(affixes.AfterNumber);
        }
    }

    /// <summary>The patterns of the unit's or the currency's name, for a style that writes one.</summary>
    private PluralAffixes NameAffixes => _affixes ??= Currency is not null ? ResolveCurrencyAffixes(Currency) : ResolveUnitAffixes();

    /// <summary>
    /// The provider's names, or the code where it has none, in CLDR's patterns of a number and a currency's name. What such a
    /// pattern writes beside the number is the currency, as in ICU: Romanian's <c>de euro</c> after 20.
    /// </summary>
    private PluralAffixes ResolveCurrencyAffixes(string currency)
    {
        var data = _currencyData;
        var other = data?.DisplayName ?? currency;
        var pattern = LocaleData.CurrencyNames.GetLocale(Locale).NamePattern;
        return new PluralAffixes(
            "currency",
            new UnitPatterns
            {
                DisplayName = other,
                Zero = Of(pattern.Zero, data?.DisplayNameZero),
                One = Of(pattern.One, data?.DisplayNameOne),
                Two = Of(pattern.Two, data?.DisplayNameTwo),
                Few = Of(pattern.Few, data?.DisplayNameFew),
                Many = Of(pattern.Many, data?.DisplayNameMany),
                Other = Of(pattern.Other, other),
            });

        string Of(string? categoryPattern, string? name) => (categoryPattern ?? pattern.Other).Replace("{1}", name ?? other);
    }

    /// <summary>The provider's patterns, or CLDR's where it has none.</summary>
    private PluralAffixes ResolveUnitAffixes()
    {
        var unit = Unit ?? "";
        var unitDisplay = UnitDisplay ?? "short";
        var patterns = CldrProvider.GetUnitPatterns(Locale, unit, unitDisplay);
        if (patterns is not null && !IsPercentUnitSign)
        {
            return new PluralAffixes("unit", patterns);
        }

        var cldrPatterns = LocaleData.UnitPatterns.GetLocale(Locale).GetPatterns(unit, unitDisplay)!;
        patterns ??= cldrPatterns;
        return new PluralAffixes("unit", patterns, isPercentSign: IsPercentUnitSign && string.Equals(patterns.Other, cldrPatterns.Other, StringComparison.Ordinal));
    }

    /// <summary>A pattern as the parts it is written with, before its number and after it.</summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly record struct Affixes(NumberFormatPart[] BeforeNumber, NumberFormatPart[] AfterNumber, bool HasNumber)
    {
        /// <summary>The number alone.</summary>
        internal static Affixes None => new([], [], HasNumber: true);

        internal static Affixes Of(string type, string pattern)
        {
            var number = pattern.IndexOf("{0}", StringComparison.Ordinal);
            return number < 0
                ? new Affixes(PartsOf(type, pattern), [], HasNumber: false)
                : new Affixes(PartsOf(type, pattern.Substring(0, number)), PartsOf(type, pattern.Substring(number + 3)), HasNumber: true);
        }

        private static NumberFormatPart[] PartsOf(string type, string text)
        {
            var parts = new List<NumberFormatPart>(3);
            NumberFormatPart.AddAffix(parts, type, text);
            return parts.ToArray();
        }
    }

    /// <summary>The patterns of a unit or a currency's name by the plural category of the number they are written around.</summary>
    private sealed class PluralAffixes
    {
        private readonly Affixes _zero;
        private readonly Affixes _one;
        private readonly Affixes _two;
        private readonly Affixes _few;
        private readonly Affixes _many;
        private readonly Affixes _other;

        /// <summary>Whether every number has the same pattern, as <c>{0} km</c> is in most languages.</summary>
        private readonly bool _isInvariant;

        /// <param name="type">The part the patterns' text is: <c>unit</c> or <c>currency</c>.</param>
        /// <param name="patterns">The patterns, a category without one having the other one.</param>
        /// <param name="isPercentSign">See <see cref="IsPercentSign"/>.</param>
        internal PluralAffixes(string type, UnitPatterns patterns, bool isPercentSign = false)
        {
            IsPercentSign = isPercentSign;
            string?[] categories = [patterns.Zero, patterns.One, patterns.Two, patterns.Few, patterns.Many];
            _isInvariant = System.Array.TrueForAll(categories, IsOther);
            _other = Affixes.Of(type, patterns.Other);
            _zero = Of(patterns.Zero);
            _one = Of(patterns.One);
            _two = Of(patterns.Two);
            _few = Of(patterns.Few);
            _many = Of(patterns.Many);

            bool IsOther(string? pattern) => pattern is null || string.Equals(pattern, patterns.Other, StringComparison.Ordinal);

            Affixes Of(string? pattern) => IsOther(pattern) ? _other : Affixes.Of(type, pattern!);
        }

        /// <summary>
        /// Whether the percent style's pattern is written instead (<see cref="IsPercentUnitSign"/>), which a provider with a
        /// pattern of its own for the unit displaces.
        /// </summary>
        internal bool IsPercentSign { get; }

        /// <summary>
        /// The plural category of the number as it is written: English has 1 second and 1.0 seconds, and 1K seconds because that
        /// is 1000. It is not asked for where it does not matter.
        /// </summary>
        internal string CategoryOf(string locale, in NumberBody body)
            => _isInvariant || body.NonFinite is not null
                ? "other"
                : Data.PluralRulesData.Select(locale, ordinal: false, Data.PluralOperands.OfScaled(body.IntegerDigits, body.FractionDigits, body.Exponent));

        /// <summary>The pattern of a plural category.</summary>
        internal Affixes Of(string category) => category switch
        {
            "zero" => _zero,
            "one" => _one,
            "two" => _two,
            "few" => _few,
            "many" => _many,
            _ => _other,
        };
    }
}
