using System.Buffers;
using System.Runtime.InteropServices;
using Jint.Native.Object;
using Jint.Runtime;

namespace Jint.Native.Intl;

/// <summary>
/// How an <c>Intl.NumberFormat</c> or an <c>Intl.PluralRules</c> rounds a number, whatever its locale: the internal slots
/// https://tc39.es/ecma402/#sec-setnumberformatdigitoptions gives them. The fraction digits are null when only significant
/// digits count, and the significant ones when only fraction digits do.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct NumberFormatDigitOptions(
    int MinimumIntegerDigits,
    int? MinimumFractionDigits,
    int? MaximumFractionDigits,
    int? MinimumSignificantDigits,
    int? MaximumSignificantDigits,
    int RoundingIncrement,
    string RoundingMode,
    string RoundingPriority,
    string TrailingZeroDisplay)
{
    private static readonly StringSearchValues RoundingModeValues = new(["ceil", "floor", "expand", "trunc", "halfCeil", "halfFloor", "halfExpand", "halfTrunc", "halfEven"], StringComparison.Ordinal);
    private static readonly StringSearchValues RoundingPriorityValues = new(["auto", "morePrecision", "lessPrecision"], StringComparison.Ordinal);
    private static readonly StringSearchValues TrailingZeroDisplayValues = new(["auto", "stripIfInteger"], StringComparison.Ordinal);

    /// <summary>
    /// Reads the options and resolves them. The digit options are converted only when they count, so a value out of range
    /// is ignored where significant digits displace the fraction ones.
    /// </summary>
    internal static NumberFormatDigitOptions Read(
        Realm realm,
        ObjectInstance options,
        int minimumFractionDigitsDefault,
        int maximumFractionDigitsDefault,
        string notation)
    {
        var minimumIntegerDigits = ToDigits(realm, options.Get("minimumIntegerDigits"), "minimumIntegerDigits", 1, 21) ?? 1;
        var minimumFraction = options.Get("minimumFractionDigits");
        var maximumFraction = options.Get("maximumFractionDigits");
        var minimumSignificant = options.Get("minimumSignificantDigits");
        var maximumSignificant = options.Get("maximumSignificantDigits");
        var roundingIncrement = ToDigits(realm, options.Get("roundingIncrement"), "roundingIncrement", 1, 5000) ?? 1;
        if (roundingIncrement is not (1 or 2 or 5 or 10 or 20 or 25 or 50 or 100 or 200 or 250 or 500 or 1000 or 2000 or 2500 or 5000))
        {
            Throw.RangeError(realm, $"Invalid roundingIncrement value: {roundingIncrement}");
        }

        var roundingMode = GetStringOption(realm, options, "roundingMode", in RoundingModeValues, "halfExpand");
        var roundingPriority = GetStringOption(realm, options, "roundingPriority", in RoundingPriorityValues, "auto");
        var trailingZeroDisplay = GetStringOption(realm, options, "trailingZeroDisplay", in TrailingZeroDisplayValues, "auto");

        // Nothing below reads from the options any more
        if (roundingIncrement != 1)
        {
            maximumFractionDigitsDefault = minimumFractionDigitsDefault;
        }

        var hasSignificant = !minimumSignificant.IsUndefined() || !maximumSignificant.IsUndefined();
        var hasFraction = !minimumFraction.IsUndefined() || !maximumFraction.IsUndefined();
        var isAuto = string.Equals(roundingPriority, "auto", StringComparison.Ordinal);
        var needsSignificant = !isAuto || hasSignificant;
        var needsFraction = !isAuto || (!hasSignificant && (hasFraction || !string.Equals(notation, "compact", StringComparison.Ordinal)));

        int? minimumSignificantDigits = null;
        int? maximumSignificantDigits = null;
        if (needsSignificant)
        {
            minimumSignificantDigits = ToDigits(realm, minimumSignificant, "minimumSignificantDigits", 1, 21) ?? 1;
            maximumSignificantDigits = ToDigits(realm, maximumSignificant, "maximumSignificantDigits", minimumSignificantDigits.Value, 21) ?? 21;
        }

        int? minimumFractionDigits = null;
        int? maximumFractionDigits = null;
        if (needsFraction)
        {
            minimumFractionDigits = ToDigits(realm, minimumFraction, "minimumFractionDigits", 0, 100);
            maximumFractionDigits = ToDigits(realm, maximumFraction, "maximumFractionDigits", 0, 100);
            if (minimumFractionDigits > maximumFractionDigits)
            {
                Throw.RangeError(realm, $"minimumFractionDigits {minimumFractionDigits} is larger than maximumFractionDigits {maximumFractionDigits}");
            }

            minimumFractionDigits ??= System.Math.Min(minimumFractionDigitsDefault, maximumFractionDigits ?? minimumFractionDigitsDefault);
            maximumFractionDigits ??= System.Math.Max(maximumFractionDigitsDefault, minimumFractionDigits.Value);
        }

        if (!needsSignificant && !needsFraction)
        {
            // Compact notation without a digit option: 1234 is 1.2K and 12345 is 12K
            minimumFractionDigits = 0;
            maximumFractionDigits = 0;
            minimumSignificantDigits = 1;
            maximumSignificantDigits = 2;
            roundingPriority = "morePrecision";
        }

        if (roundingIncrement != 1)
        {
            if (minimumSignificantDigits.HasValue)
            {
                Throw.TypeError(realm, "roundingIncrement cannot be used with significant digits or a roundingPriority other than 'auto'");
            }

            if (minimumFractionDigits != maximumFractionDigits)
            {
                Throw.RangeError(realm, "roundingIncrement requires minimumFractionDigits to equal maximumFractionDigits");
            }
        }

        return new NumberFormatDigitOptions(
            minimumIntegerDigits,
            minimumFractionDigits,
            maximumFractionDigits,
            minimumSignificantDigits,
            maximumSignificantDigits,
            roundingIncrement,
            roundingMode,
            roundingPriority,
            trailingZeroDisplay);
    }

    /// <summary>The digits <c>resolvedOptions()</c> reports, without those that do not count.</summary>
    internal void DefineDigits(ObjectInstance resolvedOptions)
    {
        resolvedOptions.CreateDataPropertyOrThrow("minimumIntegerDigits", MinimumIntegerDigits);
        if (MinimumFractionDigits.HasValue)
        {
            resolvedOptions.CreateDataPropertyOrThrow("minimumFractionDigits", MinimumFractionDigits.Value);
            resolvedOptions.CreateDataPropertyOrThrow("maximumFractionDigits", MaximumFractionDigits!.Value);
        }

        if (MinimumSignificantDigits.HasValue)
        {
            resolvedOptions.CreateDataPropertyOrThrow("minimumSignificantDigits", MinimumSignificantDigits.Value);
            resolvedOptions.CreateDataPropertyOrThrow("maximumSignificantDigits", MaximumSignificantDigits!.Value);
        }
    }

    /// <summary>The rounding options <c>resolvedOptions()</c> reports, which are its last ones.</summary>
    internal void DefineRounding(ObjectInstance resolvedOptions)
    {
        resolvedOptions.CreateDataPropertyOrThrow("roundingIncrement", RoundingIncrement);
        resolvedOptions.CreateDataPropertyOrThrow("roundingMode", RoundingMode);
        resolvedOptions.CreateDataPropertyOrThrow("roundingPriority", RoundingPriority);
        resolvedOptions.CreateDataPropertyOrThrow("trailingZeroDisplay", TrailingZeroDisplay);
    }

    /// <summary>https://tc39.es/ecma402/#sec-defaultnumberoption, answering null for undefined.</summary>
    private static int? ToDigits(Realm realm, JsValue value, string property, int minimum, int maximum)
    {
        if (value.IsUndefined())
        {
            return null;
        }

        var number = TypeConverter.ToNumber(value);
        if (!(number >= minimum && number <= maximum))
        {
            Throw.RangeError(realm, $"Value {TypeConverter.ToString(number)} for option '{property}' is out of range [{minimum}, {maximum}]");
        }

        return (int) System.Math.Floor(number);
    }

    private static string GetStringOption(Realm realm, ObjectInstance options, string property, in StringSearchValues values, string fallback)
    {
        var value = options.Get(property);
        if (value.IsUndefined())
        {
            return fallback;
        }

        var text = TypeConverter.ToString(value);
        if (!values.Contains(text))
        {
            Throw.RangeError(realm, $"Invalid value '{text}' for option '{property}'");
        }

        return text;
    }
}
