using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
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

    /// <summary>Formats a Number according to the formatter's locale and options.</summary>
    internal string Format(double value) => Format(IntlMathematicalValue.Of(value));

    /// <summary>Formats a BigInt according to the formatter's locale and options.</summary>
    internal string Format(BigInteger value) => Format(IntlMathematicalValue.Of(value));

    /// <summary>
    /// https://tc39.es/ecma402/#sec-formatnumber: the text of exactly the parts
    /// <see cref="FormatToParts(in IntlMathematicalValue)"/> returns.
    /// </summary>
    /// <remarks>
    /// Both are one pattern walk, <see cref="WritePattern"/>, which writes to a <see cref="PatternWriter"/>, and the writer alone
    /// knows whether text or parts are wanted. Every lane that assembled the text by itself disagreed with the parts somewhere:
    /// the one that handed its value to <c>double.ToString</c> rounded at fifteen significant digits where
    /// https://tc39.es/ecma402/#sec-tointlmathematicalvalue reads seventeen, so <c>format(12345678901234567890)</c> wrote
    /// <c>…234,600,000</c> against the parts' <c>…567,000</c>.
    /// </remarks>
    internal string Format(in IntlMathematicalValue value)
    {
        var body = BodyOf(in value, out var sign);
        var writer = new PatternWriter(stackalloc char[64], _numberingSystem.Digits);
        WritePattern(ref writer, in body, sign);
        return writer.ToString();
    }

    /// <summary>Formats a Number and returns its parts.</summary>
    internal List<NumberFormatPart> FormatToParts(double value) => FormatToParts(IntlMathematicalValue.Of(value));

    /// <summary>
    /// https://tc39.es/ecma402/#sec-formatnumbertoparts, whose parts are those of
    /// https://tc39.es/ecma402/#sec-partitionnumberpattern.
    /// </summary>
    internal List<NumberFormatPart> FormatToParts(in IntlMathematicalValue value)
    {
        var body = BodyOf(in value, out var sign);
        return FinishParts(PartsOf(in body, sign));
    }

    /// <summary>The parts of the pattern around <paramref name="body"/>, before <see cref="FinishParts"/>.</summary>
    /// <param name="body">The number.</param>
    /// <param name="sign">Its sign.</param>
    /// <param name="withName">See <see cref="WritePattern"/>.</param>
    private List<NumberFormatPart> PartsOf(in NumberBody body, SignDecision sign, bool withName = true)
    {
        var parts = new List<NumberFormatPart>();
        var writer = new PatternWriter(stackalloc char[64], _numberingSystem.Digits, parts);
        WritePattern(ref writer, in body, sign, withName);
        writer.Dispose();
        return parts;
    }

    /// <summary>
    /// The last step every part list takes: the bidi controls of its signs reported as literals. A formatter whose symbols
    /// carry none does not take it.
    /// </summary>
    private List<NumberFormatPart> FinishParts(List<NumberFormatPart> parts)
        => _numberSymbols.HasBidiControls ? SplitBidiControls(parts) : parts;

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
    /// What a pattern walk writes to: the text alone for <c>format</c>, or the parts for <c>formatToParts</c>. Where text and
    /// parts are made differently, the difference is in here, so that the walk is the same for both.
    /// </summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private ref struct PatternWriter
    {
        /// <summary>The whole text, or with <see cref="_parts"/> that of the digits being written.</summary>
        private ValueStringBuilder _text;
        private readonly string? _numberingSystemDigits;
        private readonly List<NumberFormatPart>? _parts;

        /// <param name="buffer">Where the text starts out.</param>
        /// <param name="numberingSystemDigits">The digits of <c>[[NumberingSystem]]</c>, null for Latin ones.</param>
        /// <param name="parts">The list to add the parts to, or null for the text alone.</param>
        internal PatternWriter(Span<char> buffer, string? numberingSystemDigits, List<NumberFormatPart>? parts = null)
        {
            _text = new ValueStringBuilder(buffer);
            _numberingSystemDigits = numberingSystemDigits;
            _parts = parts;
        }

        internal void Add(string type, string value) => Add(new NumberFormatPart(type, value));

        internal void Add(in NumberFormatPart part)
        {
            if (_parts is null)
            {
                _text.Append(part.Value);
            }
            else
            {
                _parts.Add(part);
            }
        }

        internal void AddRange(NumberFormatPart[] parts)
        {
            foreach (var part in parts)
            {
                Add(in part);
            }
        }

        /// <summary>Writes a character of the pattern, which joins the literal before it (<see cref="NumberFormatPart.AddLiteral"/>).</summary>
        internal void AddLiteral(char c)
        {
            if (_parts is null)
            {
                _text.Append(c);
            }
            else
            {
                NumberFormatPart.AddLiteral(_parts, c.ToString());
            }
        }

        /// <summary>Writes what is on one side of the number (<see cref="NumberFormatPart.AddAffix"/>).</summary>
        internal void AddAffix(string type, string text)
        {
            if (_parts is null)
            {
                _text.Append(text);
            }
            else
            {
                NumberFormatPart.AddAffix(_parts, type, text);
            }
        }

        /// <summary>Writes the space of <see cref="NumberFormatPart.IsCurrencySpacing"/>, or adds it to the literal before it.</summary>
        internal void AddCurrencySpacing()
        {
            if (_parts is null || _parts[_parts.Count - 1].Type is "literal")
            {
                AddLiteral('\u00a0');
            }
            else
            {
                _parts.Add(new NumberFormatPart("literal", "\u00a0") { IsCurrencySpacing = true });
            }
        }

        /// <summary>
        /// Writes <paramref name="length"/> digits of the number in <c>[[NumberingSystem]]</c>. The parts
        /// https://tc39.es/ecma402/#sec-partitionnumberpattern fills from the number's own digits are the only ones that are:
        /// a separator is the numbering system's own already, and a symbol, a name and a literal are text of the pattern.
        /// </summary>
        internal void AddDigits(string type, in NumberBody body, int start, int length)
        {
            if (_numberingSystemDigits is null)
            {
                body.CopyDigits(start, _text.AppendSpan(length));
            }
            else
            {
                for (var i = start; i < start + length; i++)
                {
                    Data.NumberingSystemData.AppendDigit(ref _text, _numberingSystemDigits, body.DigitAt(i));
                }
            }

            FinishDigits(type);
        }

        internal void AddExponent(int value)
        {
            foreach (var digit in value.ToString(CultureInfo.InvariantCulture))
            {
                if (_numberingSystemDigits is null)
                {
                    _text.Append(digit);
                }
                else
                {
                    Data.NumberingSystemData.AppendDigit(ref _text, _numberingSystemDigits, digit);
                }
            }

            FinishDigits("exponentInteger");
        }

        private void FinishDigits(string type)
        {
            if (_parts is not null)
            {
                _parts.Add(new NumberFormatPart(type, _text.AsSpan().ToString()));
                _text.Length = 0;
            }
        }

        /// <summary>
        /// Joins the literals two patterns wrote side by side: Hebrew's <c>1.2K</c> ends with a bidi control, and a space
        /// separates it from its unit.
        /// </summary>
        internal readonly void MergeLiterals()
        {
            for (var i = _parts?.Count - 1 ?? 0; i > 0; i--)
            {
                if (_parts![i].Type is "literal" && _parts[i - 1].Type is "literal")
                {
                    _parts[i - 1] = new NumberFormatPart("literal", _parts[i - 1].Value + _parts[i].Value);
                    _parts.RemoveAt(i);
                }
            }
        }

        /// <summary>The text, which ends the use of this writer.</summary>
        public override string ToString() => _text.ToString();

        internal void Dispose() => _text.Dispose();
    }

    /// <summary>
    /// What a pattern walk writes where https://tc39.es/ecma402/#sec-partitionnumberpattern puts its
    /// <c>number</c> part: the digits https://tc39.es/ecma402/#sec-formatnumberstring produced, or the
    /// single part https://tc39.es/ecma402/#sec-partitionnotationsubpattern makes of NaN and infinity.
    /// </summary>
    /// <param name="Digits">The digits that are not zeros at either end (<see cref="IntlMathematicalValue.Digits"/>).</param>
    /// <param name="Point">How many of them stand before the decimal separator (<see cref="IntlMathematicalValue.Point"/>).</param>
    /// <param name="IntegerLength">How many digits are written before the separator, at least one.</param>
    /// <param name="FractionLength">
    /// How many are written after it. Zero when no fraction digit is left, which is what decides whether a separator is written.
    /// </param>
    /// <param name="NonFinite">The part of NaN or an infinity, which has no digits.</param>
    /// <remarks>
    /// Under a notation the digits are the scaled number's, and <see cref="Exponent"/> and <see cref="Compact"/> say what was
    /// scaled away.
    /// </remarks>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly record struct NumberBody(string Digits, int Point, int IntegerLength, int FractionLength, NumberFormatPart? NonFinite)
    {
        internal static NumberBody Of(NumberFormatPart nonFinite) => new("", 0, 0, 0, nonFinite);

        /// <summary>The power of ten the digits are scaled down by, https://tc39.es/ecma402/#sec-computeexponent's.</summary>
        internal int Exponent { get; init; }

        /// <summary>The pattern compact notation abbreviates the number with, or null where it is written out.</summary>
        internal Data.CompactPattern? Compact { get; init; }

        /// <summary>The sign, if it is <see cref="Compact"/>'s to write (<see cref="Data.CompactPattern.HasSign"/>).</summary>
        internal SignDecision CompactSign { get; init; }

        /// <summary>Whether every digit written is a zero, which is what <c>signDisplay</c> reads.</summary>
        internal bool IsZero => Digits.Length == 0;

        /// <summary>Whether the fraction digits, if there are any, are all zeros.</summary>
        internal bool HasIntegerValue => Digits.Length <= Point;

        /// <summary>The power of ten of the first digit that is not a zero.</summary>
        internal int Magnitude => IsZero ? 0 : Point - 1;

        internal string IntegerDigits => Written(0, IntegerLength);

        internal string FractionDigits => Written(IntegerLength, FractionLength);

        /// <summary>The operands plural rules read from the digits and the exponent.</summary>
        internal Data.PluralOperands PluralOperands => Data.PluralOperands.OfScaled(IntegerDigits, FractionDigits, Exponent);

        /// <summary>The digit at <paramref name="index"/> of those written before and after the separator.</summary>
        internal char DigitAt(int index)
        {
            index += Point - IntegerLength;
            return (uint) index < (uint) Digits.Length ? Digits[index] : '0';
        }

        internal void CopyDigits(int start, Span<char> destination)
        {
            for (var i = 0; i < destination.Length; i++)
            {
                destination[i] = DigitAt(start + i);
            }
        }

        private string Written(int start, int length)
        {
            var text = new ValueStringBuilder(stackalloc char[64]);
            CopyDigits(start, text.AppendSpan(length));
            return text.ToString();
        }
    }

    /// <summary>
    /// The operands plural rules read from a finite value as https://tc39.es/ecma402/#sec-formatnumberstring writes it, in this
    /// notation and before a separator, sign or pattern goes around the digits.
    /// </summary>
    internal Data.PluralOperands PluralOperandsOf(in IntlMathematicalValue value)
    {
        return FormatFinite(in value).PluralOperands;
    }

    /// <summary>The digits of a finite value, scaled first where the style or the notation asks for it.</summary>
    private NumberBody FormatFinite(in IntlMathematicalValue value)
        => IsScaled ? FormatScaledToString(in value) : FormatNumericToString(in value);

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
            ? body with { FractionLength = 0 }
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
    /// https://tc39.es/ecma402/#sec-torawfixed over a finite value: rounded at <see cref="MaximumFractionDigits"/>, with zeros up
    /// to <see cref="MinimumFractionDigits"/>.
    /// </summary>
    private NumberBody RawFixedBody(in IntlMathematicalValue value)
    {
        var rounded = RoundingIncrement == 1 ? RoundToDigits(in value, value.Point + MaximumFractionDigits) : RoundToIncrement(in value);
        return BodyOf(in rounded, MinimumFractionDigits);
    }

    /// <summary>
    /// The body of a finite value that is rounded: all its digits, and zeros after them for <paramref name="minimumFractionLength"/>.
    /// </summary>
    private NumberBody BodyOf(in IntlMathematicalValue rounded, int minimumFractionLength) => new(
        rounded.Digits,
        rounded.Point,
        IntegerLength: System.Math.Max(rounded.Point, MinimumIntegerDigits),
        FractionLength: System.Math.Max(rounded.Digits.Length - rounded.Point, System.Math.Max(minimumFractionLength, 0)),
        NonFinite: null);

    /// <summary>
    /// A finite value rounded to its first <paramref name="keep"/> digits, which are none where the value is smaller than the last
    /// place, by https://tc39.es/ecma402/#sec-applyunsignedroundingmode of the mode
    /// https://tc39.es/ecma402/#sec-getunsignedroundingmode gives <see cref="RoundingMode"/> and the value's sign.
    /// </summary>
    private IntlMathematicalValue RoundToDigits(in IntlMathematicalValue value, int keep)
    {
        var digits = value.Digits;
        if (value.IsZero || digits.Length <= keep)
        {
            return value;
        }

        var last = keep - 1;
        if (RoundsUp(ToHalf(digits, keep), isEven: last < 0 || (digits[last] - '0') % 2 == 0, value.IsNegative))
        {
            while (last >= 0 && digits[last] == '9')
            {
                last--;
            }

            if (last < 0)
            {
                // a one in the place before the first digit, or in the last place of a value smaller than that
                return value with { Digits = "1", Point = value.Point + 1 - System.Math.Min(keep, 0) };
            }

            ReadOnlySpan<char> raised = [(char) (digits[last] + 1)];
            return value with { Digits = string.Concat(digits.AsSpan(0, last), raised) };
        }

        while (last >= 0 && digits[last] == '0')
        {
            last--;
        }

        return last < 0 ? value with { Digits = "", Point = 0 } : value with { Digits = digits.Substring(0, last + 1) };
    }

    /// <summary>
    /// The sign of how far the <paramref name="digits"/> after the first <paramref name="keep"/> are from the middle between the
    /// two candidates. The last digit is not a zero.
    /// </summary>
    private static int ToHalf(string digits, int keep)
    {
        if (keep < 0)
        {
            return -1;
        }

        return digits[keep] == '5' ? digits.Length - keep - 1 : digits[keep] - '5';
    }

    /// <summary>
    /// A finite value rounded to a multiple of <see cref="RoundingIncrement"/> in the last of <see cref="MaximumFractionDigits"/>
    /// places, as <see cref="RoundToDigits"/> rounds to one.
    /// </summary>
    private IntlMathematicalValue RoundToIncrement(in IntlMathematicalValue value)
    {
        if (value.IsZero)
        {
            return value;
        }

        // how many times the increment is in the value, as a fraction of two whole numbers
        var dividend = BigInteger.Parse(value.Digits, CultureInfo.InvariantCulture);
        BigInteger divisor = RoundingIncrement;
        var exponent = value.Point - value.Digits.Length + MaximumFractionDigits;
        if (exponent >= 0)
        {
            dividend *= BigInteger.Pow(10, exponent);
        }
        else
        {
            divisor *= BigInteger.Pow(10, -exponent);
        }

        var quotient = BigInteger.DivRem(dividend, divisor, out var remainder);
        if (!remainder.IsZero && RoundsUp((remainder * 2).CompareTo(divisor), quotient.IsEven, value.IsNegative))
        {
            quotient += BigInteger.One;
        }

        return IntlMathematicalValue.Of(quotient * RoundingIncrement, MaximumFractionDigits);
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
    /// https://tc39.es/ecma402/#sec-torawprecision over a finite value, with zeros up to <c>minimumSignificantDigits</c>,
    /// reporting the <c>[[RoundingMagnitude]]</c> the priority comparison reads.
    /// </summary>
    private NumberBody RawPrecisionBody(in IntlMathematicalValue value, out int roundingMagnitude)
    {
        var maxSig = _digitOptions.MaximumSignificantDigits.GetValueOrDefault();
        var rounded = RoundToDigits(in value, maxSig);
        var exponent = rounded.IsZero ? 0 : rounded.Point - 1;
        roundingMagnitude = exponent - maxSig + 1;
        return BodyOf(in rounded, _digitOptions.MinimumSignificantDigits.GetValueOrDefault() - 1 - exponent);
    }

    /// <summary>What a pattern goes around for a value, and the sign that selects the pattern.</summary>
    private NumberBody BodyOf(in IntlMathematicalValue value, out SignDecision sign)
    {
        if (!value.IsFinite)
        {
            return NonFiniteBody(in value, out sign);
        }

        var body = FormatFinite(in value);

        // negative zero takes the negative pattern too, per https://tc39.es/ecma402/#sec-getnumberformatpattern
        sign = SignFor(value.IsNegative, body.IsZero);
        return body;
    }

    /// <summary>
    /// Walks the pattern https://tc39.es/ecma402/#sec-getnumberformatpattern selects for this style around
    /// <paramref name="number"/>, whatever it is: an ordinary one, one under a notation, NaN or an infinity.
    /// </summary>
    /// <param name="writer">What the text or the parts are written to.</param>
    /// <param name="number">The number.</param>
    /// <param name="sign">Its sign.</param>
    /// <param name="withName">False to leave out the name of the unit or the currency, which a range writes once.</param>
    private void WritePattern(ref PatternWriter writer, in NumberBody number, SignDecision sign, bool withName = true)
    {
        var body = number;
        if (body.Compact is { HasSign: true })
        {
            body = body with { CompactSign = sign };
            sign = default;
        }

        switch (Style)
        {
            case "currency" when !IsCurrencyName:
                AppendCurrencyParts(ref writer, in body, sign);
                break;
            case "percent":
                AppendPercentParts(ref writer, in body, sign);
                break;
            case "currency" or "unit":
                AppendNamedParts(ref writer, in body, sign, withName);
                break;
            default:
                AppendSignPart(ref writer, sign);
                AddNumberParts(ref writer, in body);
                break;
        }

        if (body.Compact is not null)
        {
            writer.MergeLiterals();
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
    private NumberBody NonFiniteBody(in IntlMathematicalValue value, out SignDecision sign)
    {
        var isNaN = value.IsNaN;
        var isNegative = value.IsNegative;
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
    private void AppendSignPart(ref PatternWriter writer, SignDecision sign)
    {
        if (sign.ShowApproximately)
        {
            writer.Add("approximatelySign", _numberSymbols.ApproximatelySign);
        }

        if (sign.ShowNegative)
        {
            writer.Add("minusSign", _numberSymbols.MinusSign);
        }
        else if (sign.ShowPositive)
        {
            writer.Add("plusSign", _numberSymbols.PlusSign);
        }
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-partitionnotationsubpattern: the number and, under a notation, its abbreviation or
    /// exponent, which stand together wherever the style's pattern has its number.
    /// </summary>
    private void AddNumberParts(ref PatternWriter writer, in NumberBody body)
    {
        if (body.NonFinite is { } nonFinite)
        {
            writer.Add(in nonFinite);
        }
        else if (body.Compact is { } compact)
        {
            AddCompactParts(ref writer, compact, in body);
        }
        else
        {
            AddDigitParts(ref writer, in body);
            if (Notation is "scientific" or "engineering")
            {
                writer.Add("exponentSeparator", _numberSymbols.ExponentSeparator);
                if (body.Exponent < 0)
                {
                    writer.Add("exponentMinusSign", _numberSymbols.MinusSign);
                }

                writer.AddExponent(System.Math.Abs(body.Exponent));
            }
        }
    }

    private void AddDigitParts(ref PatternWriter writer, in NumberBody body)
    {
        AddIntegerParts(ref writer, in body);

        if (body.FractionLength > 0)
        {
            writer.Add("decimal", _decimalSeparator);
            writer.AddDigits("fraction", in body, body.IntegerLength, body.FractionLength);
        }
    }

    /// <summary>
    /// Walks CLDR's compact pattern around the scaled number, writing the <c>compactSymbol</c> or <c>compactName</c> of
    /// https://tc39.es/ecma402/#sec-partitionnotationsubpattern, which can stand on either side of it or for it, and the
    /// currency where the pattern has one.
    /// </summary>
    private void AddCompactParts(ref PatternWriter writer, Data.CompactPattern compact, in NumberBody body)
    {
        var patternParts = compact.Parts;
        for (var i = 0; i < patternParts.Length; i++)
        {
            switch (patternParts[i].Type)
            {
                case Data.CompactPattern.Number:
                    AddDigitParts(ref writer, in body);
                    break;
                case Data.CompactPattern.Sign:
                    AppendSignPart(ref writer, body.CompactSign);
                    break;
                case Data.CompactPattern.Currency:
                    AppendCurrencySymbol(
                        ref writer,
                        followsDigit: i > 0 && patternParts[i - 1].Type is Data.CompactPattern.Number,
                        precedesDigit: i + 1 < patternParts.Length && patternParts[i + 1].Type is Data.CompactPattern.Number);
                    break;
                default:
                    writer.Add(in patternParts[i]);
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
        if (value.IsZero)
        {
            return FormatNumericToString(in value);
        }

        var exact = string.Equals(Style, "percent", StringComparison.Ordinal) ? value.TimesPowerOfTen(2) : value;
        var magnitude = exact.Point - 1;
        var exponent = ComputeExponentForMagnitude(magnitude);
        var body = FormatNumericToString(exact.TimesPowerOfTen(-exponent));
        if (!body.IsZero && body.Magnitude != magnitude - exponent)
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

        var compact = CompactPatterns.PatternOf(magnitude, Locale, isNegative: value.IsNegative, body.IntegerDigits, body.FractionDigits);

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
    private void AddIntegerParts(ref PatternWriter writer, in NumberBody body)
    {
        var (primary, secondary) = _groupSizes;
        var beforePrimary = body.IntegerLength - primary;
        var start = 0;
        if (primary != 0 && beforePrimary >= _minimumGroupingDigits && !string.Equals(UseGrouping, "false", StringComparison.Ordinal))
        {
            // the leftmost group has the digits the full ones after it leave over
            for (var end = (beforePrimary - 1) % secondary + 1; end <= beforePrimary; end += secondary)
            {
                writer.AddDigits("integer", in body, start, end - start);
                writer.Add("group", _groupSeparator);
                start = end;
            }
        }

        writer.AddDigits("integer", in body, start, body.IntegerLength - start);
    }

    /// <summary>
    /// Walks CLDR's currency or accounting pattern around whatever number stands in it, the one
    /// https://tc39.es/ecma402/#sec-getnumberformatpattern selects by the number's sign.
    /// </summary>
    private void AppendCurrencyParts(ref PatternWriter writer, in NumberBody body, SignDecision sign)
    {
        if (body.Compact is not null)
        {
            // CLDR's compact patterns have the currency in them and no accounting form, so an abbreviated amount has the sign, as in ICU
            AppendSignPart(ref writer, sign);
            AddNumberParts(ref writer, in body);
            return;
        }

        var pattern = sign.ShowNegative ? _currencyPattern!.Negative
            : sign.ShowPositive || sign.ShowApproximately ? _currencyPattern!.Positive
            : _currencyPattern!.Unsigned;
        AppendPatternParts(ref writer, pattern, in body, sign);
    }

    /// <summary>
    /// Writes the currency's symbol or code and the no-break space every locale's
    /// <see href="https://www.unicode.org/reports/tr35/tr35-numbers.html#Currencies">currencySpacing</see> puts between it and a
    /// digit next to it, unless its character there is a symbol or a separator: <c>US$1</c>, but <c>USD 1</c>.
    /// </summary>
    private void AppendCurrencySymbol(ref PatternWriter writer, bool followsDigit, bool precedesDigit)
    {
        var symbol = _currencySymbol;
        if (symbol.Length == 0)
        {
            return;
        }

        if (followsDigit && NeedsSpace(symbol[0]))
        {
            writer.AddCurrencySpacing();
        }

        writer.AddAffix("currency", symbol);
        if (precedesDigit && NeedsSpace(symbol[symbol.Length - 1]))
        {
            writer.AddCurrencySpacing();
        }

        bool NeedsSpace(char c) => !char.IsSymbol(c) && !char.IsSeparator(c) && _numberingSystem.HasDecimalDigits;
    }

    /// <summary>
    /// Walks CLDR's percent pattern around whatever number stands in it, so the percent sign is written for a non-finite value
    /// as it is for a finite one.
    /// </summary>
    private void AppendPercentParts(ref PatternWriter writer, in NumberBody body, SignDecision sign, string percentSignType = "percentSign")
        => AppendPatternParts(ref writer, _percentPattern, in body, sign, percentSignType);

    /// <summary>
    /// Walks <paramref name="pattern"/> around a number: <c>0</c> is where the number goes, <c>-</c> its sign, <c>%</c> the percent
    /// sign and <c>¤</c> the currency, and anything else is a literal.
    /// </summary>
    private void AppendPatternParts(ref PatternWriter writer, string pattern, in NumberBody body, SignDecision sign, string percentSignType = "percentSign")
    {
        for (var i = 0; i < pattern.Length; i++)
        {
            switch (pattern[i])
            {
                case '-':
                    AppendSignPart(ref writer, sign);
                    break;
                case '0':
                    AddNumberParts(ref writer, in body);
                    break;
                case '%':
                    writer.Add(percentSignType, _numberSymbols.PercentSign);
                    break;
                case '\u00a4':
                    // a text for NaN can have digits too: Konkani's in Devanagari is 0/0
                    var number = body.NonFinite?.Value ?? "0";
                    AppendCurrencySymbol(
                        ref writer,
                        followsDigit: i > 0 && pattern[i - 1] == '0' && char.IsDigit(number[number.Length - 1]),
                        precedesDigit: i + 1 < pattern.Length && pattern[i + 1] == '0' && char.IsDigit(number[0]));
                    break;
                default:
                    writer.AddLiteral(pattern[i]);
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
    private void AppendNamedParts(ref PatternWriter writer, in NumberBody body, SignDecision sign, bool withName)
    {
        var names = NameAffixes;
        if (names.IsPercentSign)
        {
            AppendPercentParts(ref writer, in body, sign, percentSignType: "unit");
            return;
        }

        var affixes = withName ? names.Of(names.CategoryOf(Locale, in body)) : Affixes.None;
        writer.AddRange(affixes.BeforeNumber);
        if (affixes.HasNumber)
        {
            AppendSignPart(ref writer, sign);
            AddNumberParts(ref writer, in body);
            writer.AddRange(affixes.AfterNumber);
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
                : Data.PluralRulesData.Select(locale, ordinal: false, body.PluralOperands);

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
