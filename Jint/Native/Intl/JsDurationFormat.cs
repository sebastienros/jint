using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Jint.Native.Object;
using Jint.Runtime;

namespace Jint.Native.Intl;

/// <summary>
/// The style and the display of one unit: https://tc39.es/ecma402/#sec-getdurationunitoptions's record, except that a
/// numeric sub-second unit keeps the "numeric" <c>resolvedOptions()</c> reports where the record says "fractional".
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct DurationUnitOptions(string Style, string Display)
{
    internal bool IsNumeric => Style is "numeric" or "2-digit";

    internal bool IsAlwaysDisplayed => Display is "always";
}

/// <summary>
/// https://tc39.es/ecma402/#sec-properties-of-intl-durationformat-instances
/// Represents an Intl.DurationFormat instance for locale-aware duration formatting.
/// </summary>
internal sealed class JsDurationFormat : ObjectInstance
{
    private const int Hours = 4;
    private const int Minutes = 5;
    private const int Seconds = 6;
    private const int Nanoseconds = 9;

    /// <summary>
    /// The units a NumberFormat names, largest first: the rows https://tc39.es/ecma402/#sec-partitiondurationformatpattern
    /// walks. A unit is its index here, in <see cref="UnitOptions"/> and in a <see cref="DurationRecord"/>.
    /// </summary>
    private static readonly string[] _numberFormatUnits =
        ["year", "month", "week", "day", "hour", "minute", "second", "millisecond", "microsecond", "nanosecond"];

    /// <summary>The NumberFormat of each unit, created when a duration first writes that unit.</summary>
    private readonly JsNumberFormat?[] _numberFormats = new JsNumberFormat?[_numberFormatUnits.Length];

    private JsListFormat? _listFormat;

    internal JsDurationFormat(
        Engine engine,
        ObjectInstance prototype,
        string locale,
        string style,
        string numberingSystem,
        DurationUnitOptions[] unitOptions,
        int? fractionalDigits) : base(engine)
    {
        _prototype = prototype;
        Locale = locale;
        Style = style;
        NumberingSystem = numberingSystem;
        UnitOptions = unitOptions;
        FractionalDigits = fractionalDigits;
    }

    internal string Locale { get; }

    /// <summary>
    /// The style: "long", "short", "narrow", or "digital".
    /// </summary>
    internal string Style { get; }

    internal string NumberingSystem { get; }

    /// <summary>The options of the ten units, from years to nanoseconds.</summary>
    internal DurationUnitOptions[] UnitOptions { get; }

    /// <summary>
    /// How many fraction digits the last unit written has, or null for as many as its value needs.
    /// </summary>
    internal int? FractionalDigits { get; }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-Intl.DurationFormat.prototype.format: the concatenation of the parts
    /// <see cref="FormatToParts"/> returns.
    /// </summary>
    internal string Format(in DurationRecord duration) => Concatenate(PartitionDurationFormatPattern(in duration));

    /// <summary>
    /// https://tc39.es/ecma402/#sec-Intl.DurationFormat.prototype.formatToParts
    /// </summary>
    internal JsArray FormatToParts(Realm realm, in DurationRecord duration)
    {
        var parts = PartitionDurationFormatPattern(in duration);
        var result = new JsArray(realm.Intrinsics.Array, (uint) parts.Count);
        var objectPrototype = realm.Intrinsics.Object.PrototypeObject;
        for (var i = 0; i < parts.Count; i++)
        {
            var part = OrdinaryObjectCreate(_engine, objectPrototype);
            part.CreateDataPropertyOrThrow("type", parts[i].Type);
            part.CreateDataPropertyOrThrow("value", parts[i].Value);
            if (parts[i].Unit is { } unit)
            {
                part.CreateDataPropertyOrThrow("unit", unit);
            }

            result.SetIndexValue((uint) i, part, updateLength: false);
        }

        result.SetLength((uint) parts.Count);
        return result;
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-partitiondurationformatpattern
    /// </summary>
    private List<DurationPart> PartitionDurationFormatPattern(in DurationRecord duration)
    {
        var result = new List<List<DurationPart>>();
        var signDisplayed = true;
        for (var unit = 0; unit < UnitOptions.Length; unit++)
        {
            if (UnitOptions[unit].IsNumeric)
            {
                var numericParts = FormatNumericUnits(in duration, unit, ref signDisplayed);
                if (numericParts.Count > 0)
                {
                    result.Add(numericParts);
                }

                break;
            }

            if (IsDisplayed(in duration, unit))
            {
                var parts = new List<DurationPart>();
                AppendNumber(parts, in duration, unit, ref signDisplayed);
                result.Add(parts);
            }

            if (NextUnitFractional(unit))
            {
                break;
            }
        }

        return ListFormatParts(result);
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-formatnumericunits: the hours, minutes and seconds from
    /// <paramref name="firstNumericUnit"/> on, with the locale's time separator between them.
    /// </summary>
    private List<DurationPart> FormatNumericUnits(in DurationRecord duration, int firstNumericUnit, ref bool signDisplayed)
    {
        var hoursFormatted = firstNumericUnit == Hours && IsDisplayed(in duration, Hours);
        var secondsFormatted = IsDisplayed(in duration, Seconds);
        var minutesFormatted = firstNumericUnit <= Minutes
            && ((hoursFormatted && secondsFormatted) || IsDisplayed(in duration, Minutes));

        // CLDR has one separator where the specification has [[HourMinuteSeparator]] and [[MinuteSecondSeparator]]
        var separator = new DurationPart("literal", NumberFormatOf(firstNumericUnit).TimeSeparator, Unit: null);
        var parts = new List<DurationPart>();
        if (hoursFormatted)
        {
            AppendNumber(parts, in duration, Hours, ref signDisplayed);
        }

        if (minutesFormatted)
        {
            if (hoursFormatted)
            {
                parts.Add(separator);
            }

            AppendNumber(parts, in duration, Minutes, ref signDisplayed);
        }

        if (secondsFormatted)
        {
            if (minutesFormatted)
            {
                parts.Add(separator);
            }

            AppendNumber(parts, in duration, Seconds, ref signDisplayed);
        }

        return parts;
    }

    /// <summary>
    /// Appends the parts the unit's NumberFormat writes for its value. The first number written carries the sign of the
    /// whole duration, a zero included (<c>-0:01:00</c>), and clears <paramref name="signDisplayed"/> for the others.
    /// </summary>
    private void AppendNumber(List<DurationPart> parts, in DurationRecord duration, int unit, ref bool signDisplayed)
    {
        var isNegative = signDisplayed && duration.IsNegative;
        signDisplayed = false;

        IntlMathematicalValue value;
        if (NextUnitFractional(unit))
        {
            // https://tc39.es/ecma402/#sec-computefractionaldigits: a thousandth for each unit below this one, summed
            // exactly, since a double holds neither the digits of a long duration nor most thousandths
            var mantissa = BigInteger.Zero;
            for (var i = unit; i <= Nanoseconds; i++)
            {
                mantissa = mantissa * 1000 + new BigInteger(System.Math.Abs(duration[i]));
            }

            value = IntlMathematicalValue.Of(isNegative ? -mantissa : mantissa, fractionDigits: 3 * (Nanoseconds - unit));
        }
        else
        {
            var magnitude = System.Math.Abs(duration[unit]);
            value = IntlMathematicalValue.Of(isNegative ? -magnitude : magnitude);
        }

        foreach (var part in NumberFormatOf(unit).FormatToParts(in value))
        {
            parts.Add(new DurationPart(part.Type, part.Value, _numberFormatUnits[unit]));
        }
    }

    /// <summary>
    /// Whether the unit is written: it always is, or its value, with the fraction the units below add to it, is not zero.
    /// </summary>
    private bool IsDisplayed(in DurationRecord duration, int unit)
    {
        if (UnitOptions[unit].IsAlwaysDisplayed)
        {
            return true;
        }

        var last = NextUnitFractional(unit) ? Nanoseconds : unit;
        for (var i = unit; i <= last; i++)
        {
            if (duration[i] != 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-nextunitfractional. When the next unit is fractional so is every unit below it, since
    /// the constructor accepts no other style there.
    /// </summary>
    private bool NextUnitFractional(int unit) => unit is >= Seconds and < Nanoseconds && UnitOptions[unit + 1].IsNumeric;

    /// <summary>
    /// The <c>%Intl.NumberFormat%</c> https://tc39.es/ecma402/#sec-partitiondurationformatpattern,
    /// https://tc39.es/ecma402/#sec-formatnumerichours, https://tc39.es/ecma402/#sec-formatnumericminutes and
    /// https://tc39.es/ecma402/#sec-formatnumericseconds construct for a unit. Its <c>signDisplay</c> stays "auto", because
    /// <see cref="AppendNumber"/> passes only the first number of a duration with its sign.
    /// </summary>
    private JsNumberFormat NumberFormatOf(int unit)
    {
        if (_numberFormats[unit] is { } existing)
        {
            return existing;
        }

        var options = OrdinaryObjectCreate(_engine, null);
        options.CreateDataPropertyOrThrow("numberingSystem", NumberingSystem);

        var style = UnitOptions[unit].Style;
        if (UnitOptions[unit].IsNumeric)
        {
            options.CreateDataPropertyOrThrow("useGrouping", JsBoolean.False);
            if (style is "2-digit")
            {
                options.CreateDataPropertyOrThrow("minimumIntegerDigits", 2);
            }
        }
        else
        {
            options.CreateDataPropertyOrThrow("style", "unit");
            options.CreateDataPropertyOrThrow("unit", _numberFormatUnits[unit]);
            options.CreateDataPropertyOrThrow("unitDisplay", style);
        }

        if (NextUnitFractional(unit))
        {
            options.CreateDataPropertyOrThrow("maximumFractionDigits", FractionalDigits ?? 9);
            options.CreateDataPropertyOrThrow("minimumFractionDigits", FractionalDigits ?? 0);
            options.CreateDataPropertyOrThrow("roundingMode", "trunc");
        }

        var constructor = _engine.Realm.Intrinsics.NumberFormat;
        var numberFormat = (JsNumberFormat) constructor.Construct([new JsString(Locale), options], constructor);
        _numberFormats[unit] = numberFormat;
        return numberFormat;
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-listformatparts
    /// </summary>
    private List<DurationPart> ListFormatParts(List<List<DurationPart>> partitionedParts)
    {
        if (partitionedParts.Count < 2)
        {
            return partitionedParts.Count == 0 ? [] : partitionedParts[0];
        }

        var strings = new string[partitionedParts.Count];
        for (var i = 0; i < strings.Length; i++)
        {
            strings[i] = Concatenate(partitionedParts[i]);
        }

        var flattenedParts = new List<DurationPart>();
        var index = 0;
        foreach (var listPart in ListFormat.CreatePartsFromList(strings))
        {
            if (listPart.IsElement)
            {
                flattenedParts.AddRange(partitionedParts[index++]);
            }
            else
            {
                flattenedParts.Add(new DurationPart("literal", listPart.Value, Unit: null));
            }
        }

        return flattenedParts;
    }

    private JsListFormat ListFormat
    {
        get
        {
            if (_listFormat is null)
            {
                var options = OrdinaryObjectCreate(_engine, null);
                options.CreateDataPropertyOrThrow("type", "unit");
                options.CreateDataPropertyOrThrow("style", Style is "digital" ? "short" : Style);

                var constructor = _engine.Realm.Intrinsics.ListFormat;
                _listFormat = (JsListFormat) constructor.Construct([new JsString(Locale), options], constructor);
            }

            return _listFormat;
        }
    }

    private static string Concatenate(List<DurationPart> parts)
    {
        var builder = new ValueStringBuilder(stackalloc char[128]);
        foreach (var part in parts)
        {
            builder.Append(part.Value);
        }

        return builder.ToString();
    }

    /// <summary>A part of a formatted duration; a separator between units belongs to none.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct DurationPart(string Type, string Value, string? Unit);

    [StructLayout(LayoutKind.Auto)]
    internal readonly struct DurationRecord
    {
        internal double Years { get; init; }
        internal double Months { get; init; }
        internal double Weeks { get; init; }
        internal double Days { get; init; }
        internal double Hours { get; init; }
        internal double Minutes { get; init; }
        internal double Seconds { get; init; }
        internal double Milliseconds { get; init; }
        internal double Microseconds { get; init; }
        internal double Nanoseconds { get; init; }

        /// <summary>The value of a unit, by its index: 0 is the years and 9 the nanoseconds.</summary>
        internal double this[int unit] => unit switch
        {
            0 => Years,
            1 => Months,
            2 => Weeks,
            3 => Days,
            4 => Hours,
            5 => Minutes,
            6 => Seconds,
            7 => Milliseconds,
            8 => Microseconds,
            _ => Nanoseconds,
        };

        /// <summary>
        /// Whether https://tc39.es/ecma402/#sec-durationsign is -1. The units of a valid duration all have one sign.
        /// </summary>
        internal bool IsNegative
            => Years < 0 || Months < 0 || Weeks < 0 || Days < 0 || Hours < 0 || Minutes < 0
               || Seconds < 0 || Milliseconds < 0 || Microseconds < 0 || Nanoseconds < 0;
    }
}
