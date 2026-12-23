using System.Globalization;
using System.Runtime.InteropServices;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;

namespace Jint.Native.Intl;

/// <summary>
/// https://tc39.es/ecma402/#sec-properties-of-intl-numberformat-prototype-object
/// </summary>
[JsObject(UseShape = true)]
internal sealed partial class NumberFormatPrototype : Prototype
{
    [JsProperty(Name = "constructor", Flags = PropertyFlag.NonEnumerable)]
    private readonly NumberFormatConstructor _constructor;

    [JsSymbol("ToStringTag", Flags = PropertyFlag.Configurable)] private static readonly JsString NumberFormatToStringTag = new("Intl.NumberFormat");

    public NumberFormatPrototype(
        Engine engine,
        Realm realm,
        NumberFormatConstructor constructor,
        ObjectPrototype objectPrototype) : base(engine, realm)
    {
        _prototype = objectPrototype;
        _constructor = constructor;
    }

    protected override void Initialize()
    {
        CreateProperties_Generated();
        CreateSymbols_Generated();
    }

    private JsNumberFormat ValidateNumberFormat(JsValue thisObject)
    {
        if (thisObject is JsNumberFormat numberFormat)
        {
            return numberFormat;
        }

        // UnwrapNumberFormat: a legacy-constructed wrapper keeps the real formatter under the
        // per-realm %Intl%.[[FallbackSymbol]] property.
        var unwrapped = IntlUtilities.UnwrapLegacyConstructor(_realm, _realm.Intrinsics.NumberFormat, thisObject);
        if (unwrapped is JsNumberFormat unwrappedNumberFormat)
        {
            return unwrappedNumberFormat;
        }

        Throw.TypeError(_realm, "Value is not an Intl.NumberFormat");
        return null!; // Never reached
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-intl.numberformat.prototype.format
    /// </summary>
    [JsAccessor("format")]
    private ClrFunction GetFormat(JsValue thisObject)
    {
        var numberFormat = ValidateNumberFormat(thisObject);

        // [[BoundFormat]] is created once, by the first read, and every later read answers it.
        return numberFormat.BoundFormat ??= CreateBoundFormat(numberFormat);
    }

    /// <summary>
    /// The bound format function of the getter, https://tc39.es/ecma402/#sec-intl.numberformat.prototype.format: anonymous, length 1,
    /// created in the realm of the getter that made it.
    /// </summary>
    private ClrFunction CreateBoundFormat(JsNumberFormat numberFormat)
    {
        return new ClrFunction(Engine, _realm, "", (_, args) =>
            numberFormat.Format(IntlMathematicalValue.From(args.At(0))), 1, PropertyFlag.Configurable);
    }

    /// <summary>
    /// One end of a range, which https://tc39.es/ecma402/#sec-partitionnumberrangepattern refuses to
    /// partition when it is not-a-number.
    /// </summary>
    private IntlMathematicalValue ToRangeValue(JsValue value)
    {
        var converted = IntlMathematicalValue.From(value);
        if (converted.IsNaN)
        {
            Throw.RangeError(_realm, "Invalid number value");
        }

        return converted;
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-intl.numberformat.prototype.resolvedoptions
    /// </summary>
    [JsFunction]
    private JsObject ResolvedOptions(JsValue thisObject)
    {
        var numberFormat = ValidateNumberFormat(thisObject);

        var result = ObjectInstance.OrdinaryObjectCreate(Engine, Engine.Realm.Intrinsics.Object.PrototypeObject);

        // Use CreateDataPropertyOrThrow to avoid prototype chain setters
        result.CreateDataPropertyOrThrow("locale", numberFormat.Locale);
        result.CreateDataPropertyOrThrow("numberingSystem", numberFormat.NumberingSystem);
        result.CreateDataPropertyOrThrow("style", numberFormat.Style);

        if (string.Equals(numberFormat.Style, "currency", StringComparison.Ordinal))
        {
            result.CreateDataPropertyOrThrow("currency", numberFormat.Currency ?? "");
            result.CreateDataPropertyOrThrow("currencyDisplay", numberFormat.CurrencyDisplay ?? "symbol");
            result.CreateDataPropertyOrThrow("currencySign", numberFormat.CurrencySign ?? "standard");
        }

        if (string.Equals(numberFormat.Style, "unit", StringComparison.Ordinal))
        {
            result.CreateDataPropertyOrThrow("unit", numberFormat.Unit ?? "");
            result.CreateDataPropertyOrThrow("unitDisplay", numberFormat.UnitDisplay ?? "short");
        }

        result.CreateDataPropertyOrThrow("minimumIntegerDigits", numberFormat.MinimumIntegerDigits);
        result.CreateDataPropertyOrThrow("minimumFractionDigits", numberFormat.MinimumFractionDigits);
        result.CreateDataPropertyOrThrow("maximumFractionDigits", numberFormat.MaximumFractionDigits);

        // Include significant digits options if they were specified
        if (numberFormat.MinimumSignificantDigits.HasValue)
        {
            result.CreateDataPropertyOrThrow("minimumSignificantDigits", numberFormat.MinimumSignificantDigits.Value);
        }
        if (numberFormat.MaximumSignificantDigits.HasValue)
        {
            result.CreateDataPropertyOrThrow("maximumSignificantDigits", numberFormat.MaximumSignificantDigits.Value);
        }

        // Per spec, useGrouping can be "auto", "always", "min2", or false (boolean)
        if (string.Equals(numberFormat.UseGrouping, "false", StringComparison.Ordinal))
        {
            result.CreateDataPropertyOrThrow("useGrouping", false);
        }
        else
        {
            result.CreateDataPropertyOrThrow("useGrouping", numberFormat.UseGrouping);
        }
        result.CreateDataPropertyOrThrow("notation", numberFormat.Notation);

        // compactDisplay is only included when notation is "compact"
        if (string.Equals(numberFormat.Notation, "compact", StringComparison.Ordinal))
        {
            result.CreateDataPropertyOrThrow("compactDisplay", numberFormat.CompactDisplay);
        }

        result.CreateDataPropertyOrThrow("signDisplay", numberFormat.SignDisplay);
        result.CreateDataPropertyOrThrow("roundingIncrement", numberFormat.RoundingIncrement);
        result.CreateDataPropertyOrThrow("roundingMode", numberFormat.RoundingMode);
        result.CreateDataPropertyOrThrow("roundingPriority", numberFormat.RoundingPriority);
        result.CreateDataPropertyOrThrow("trailingZeroDisplay", numberFormat.TrailingZeroDisplay);

        return result;
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-intl.numberformat.prototype.formattoparts
    /// </summary>
    [JsFunction]
    private JsArray FormatToParts(JsValue thisObject, JsValue value)
    {
        var numberFormat = ValidateNumberFormat(thisObject);

        var parts = numberFormat.FormatToParts(IntlMathematicalValue.From(value));

        // Convert to JsArray of objects
        var result = new JsArray(Engine, (uint) parts.Count);
        for (var i = 0; i < parts.Count; i++)
        {
            var partObj = ObjectInstance.OrdinaryObjectCreate(Engine, Engine.Realm.Intrinsics.Object.PrototypeObject);
            partObj.Set("type", parts[i].Type);
            partObj.Set("value", parts[i].Value);
            result.SetIndexValue((uint) i, partObj, updateLength: true);
        }

        return result;
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-intl.numberformat.prototype.formatrange
    /// </summary>
    [JsFunction]
    private JsValue FormatRange(JsValue thisObject, JsValue start, JsValue end)
    {
        var numberFormat = ValidateNumberFormat(thisObject);

        // Validate arguments
        if (start.IsUndefined() || end.IsUndefined())
        {
            Throw.TypeError(_realm, "start and end are required");
        }

        var parts = PartitionNumberRangePattern(numberFormat, ToRangeValue(start), ToRangeValue(end));

        var result = new System.Text.StringBuilder();
        foreach (var part in parts)
        {
            result.Append(part.Value);
        }

        return result.ToString();
    }

    /// <summary>One part of a formatted range: what https://tc39.es/ecma402/#sec-formatnumericrangetoparts reports.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct RangePart(string Type, string Value, string Source);

    /// <summary>
    /// https://tc39.es/ecma402/#sec-partitionnumberrangepattern, including its last step,
    /// https://tc39.es/ecma402/#sec-collapsenumberrange.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The collapse being implementation-defined does not make it one lane's post-processing of the other's
    /// output: it is step 8 of the partition both lanes read, so an endpoint whose sign or currency it
    /// elides is elided in the parts as well. This is where <c>formatRangeToParts</c> gets it.
    /// </para>
    /// <para>
    /// <c>formatRange</c> is the concatenation of what this returns, which is what
    /// https://tc39.es/ecma402/#sec-formatnumericrange says it is. It used to collapse a second time, on
    /// its own two already-formatted strings, because this partition took a <see cref="double"/> and could
    /// not carry the 18-digit range test262's <c>formatRange/en-US.js</c> asserts; it takes an
    /// <see cref="IntlMathematicalValue"/> now, so there is one collapse and one place it is decided.
    /// </para>
    /// </remarks>
    private static List<RangePart> PartitionNumberRangePattern(
        JsNumberFormat numberFormat,
        in IntlMathematicalValue x,
        in IntlMathematicalValue y)
    {
        var startParts = numberFormat.FormatToParts(in x);
        var endParts = numberFormat.FormatToParts(in y);

        var result = new List<RangePart>(startParts.Count + endParts.Count + 1);

        // Step 4: when the two ends format alike the range is one approximate value, all of it shared.
        if (string.Equals(JoinParts(startParts), JoinParts(endParts), StringComparison.Ordinal))
        {
            result.Add(new RangePart("approximatelySign", "~", "shared"));
            foreach (var part in startParts)
            {
                result.Add(new RangePart(part.Type, part.Value, "shared"));
            }
            return result;
        }

        var plan = PlanRangeCollapse(numberFormat, startParts, endParts);

        for (var i = 0; i < startParts.Count - plan.DropFromStartTail; i++)
        {
            result.Add(new RangePart(startParts[i].Type, startParts[i].Value, "startRange"));
        }

        result.Add(new RangePart("literal", plan.Separator, "shared"));

        for (var i = plan.DropFromEndHead; i < endParts.Count; i++)
        {
            result.Add(new RangePart(endParts[i].Type, endParts[i].Value, "endRange"));
        }

        return result;
    }

    /// <summary>What <see cref="PlanRangeCollapse"/> decided: how much of each end is redundant, and which separator to write.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct RangeCollapsePlan(int DropFromStartTail, int DropFromEndHead, string Separator);

    /// <summary>
    /// https://tc39.es/ecma402/#sec-collapsenumberrange, expressed as "these endpoint parts are
    /// redundant". Both lanes read it, because both lanes read the partition it is the last step of.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A prefix-currency locale whose two ends share a sign <em>and</em> a symbol writes them once at the
    /// front and tightens the separator — test262's <c>formatRange/en-US.js</c> asserts
    /// <c>"+$2.90–3.10"</c>. A suffix-currency locale whose two ends share a trailing symbol writes it once
    /// at the back — its <c>formatRange/pt-PT.js</c> asserts <c>"3 - 5 €"</c> and
    /// <c>"+2,90 - 3,10 €"</c>. A shared symbol with no shared sign is not collapsed at all, which is
    /// the same file's <c>"$3 – $5"</c>.
    /// </para>
    /// <para>
    /// The scan stops at the first part that carries the number itself, so two ends that happen to end in
    /// the same digits do not have those digits mistaken for a shared affix.
    /// </para>
    /// </remarks>
    private static RangeCollapsePlan PlanRangeCollapse(
        JsNumberFormat numberFormat,
        List<NumberFormatPart> startParts,
        List<NumberFormatPart> endParts)
    {
        GetRangeSeparators(numberFormat.Locale, out var tight, out var loose);

        if (!string.Equals(numberFormat.Style, "currency", StringComparison.Ordinal))
        {
            return new RangeCollapsePlan(0, 0, tight);
        }

        var limit = System.Math.Min(startParts.Count, endParts.Count);

        var prefixLength = 0;
        while (prefixLength < limit && IsSharedAffix(startParts[prefixLength], endParts[prefixLength]))
        {
            prefixLength++;
        }

        var suffixLength = 0;
        while (prefixLength + suffixLength < limit
               && IsSharedAffix(startParts[startParts.Count - 1 - suffixLength], endParts[endParts.Count - 1 - suffixLength]))
        {
            suffixLength++;
        }

        var prefixHasSign = ContainsSignPart(startParts, 0, prefixLength);
        var prefixHasCurrency = ContainsCurrencyPart(startParts, 0, prefixLength);

        if (prefixHasSign && prefixHasCurrency)
        {
            return new RangeCollapsePlan(0, prefixLength, tight);
        }

        if (ContainsCurrencyPart(startParts, startParts.Count - suffixLength, suffixLength))
        {
            return new RangeCollapsePlan(suffixLength, prefixHasSign ? prefixLength : 0, loose);
        }

        return new RangeCollapsePlan(0, 0, loose);
    }

    /// <summary>
    /// True when two parts at matching positions are the same piece of pattern text — the sign, the symbol
    /// or the spacing around them. A part that carries the number is never one, however equal it looks.
    /// </summary>
    private static bool IsSharedAffix(NumberFormatPart a, NumberFormatPart b)
    {
        if (!string.Equals(a.Type, b.Type, StringComparison.Ordinal)
            || !string.Equals(a.Value, b.Value, StringComparison.Ordinal))
        {
            return false;
        }

        return a.Type switch
        {
            "integer" or "fraction" or "group" or "decimal" or "exponentInteger" or "nan" or "infinity" => false,
            _ => true
        };
    }

    private static bool ContainsSignPart(List<NumberFormatPart> parts, int start, int count)
    {
        for (var i = start; i < start + count; i++)
        {
            if (string.Equals(parts[i].Type, "plusSign", StringComparison.Ordinal)
                || string.Equals(parts[i].Type, "minusSign", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsCurrencyPart(List<NumberFormatPart> parts, int start, int count)
    {
        for (var i = start; i < start + count; i++)
        {
            if (string.Equals(parts[i].Type, "currency", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    // TODO: read range patterns from CLDR (e.g. via Options.Intl.CldrProvider) instead of
    // hard-coding language detection here. Other locales (fr, ja, …) have their own pattern
    // shapes and will silently fall through to the en-style default until that data path
    // exists. Tracked in the precision-aware FormatRange work — see
    // Jint/Native/Intl/Data/CompactPatterns.Data.cs for an analogous CLDR-data stash.
    private static void GetRangeSeparators(string locale, out string tight, out string loose)
    {
        // Per CLDR, range patterns vary by locale. Pinned to the cases test262 exercises
        // until a richer locale-data path is wired in.
        if (locale.StartsWith("pt", StringComparison.OrdinalIgnoreCase))
        {
            tight = " - ";
            loose = " - ";
            return;
        }
        // Default to en-style en-dash, with a loose variant for fallback cases.
        tight = "–";
        loose = " – ";
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-intl.numberformat.prototype.formatrangetoparts
    /// </summary>
    [JsFunction]
    private JsArray FormatRangeToParts(JsValue thisObject, JsValue start, JsValue end)
    {
        var numberFormat = ValidateNumberFormat(thisObject);

        // Validate arguments
        if (start.IsUndefined() || end.IsUndefined())
        {
            Throw.TypeError(_realm, "start and end are required");
        }

        // The same mathematical values formatRange reads, so the two lanes cannot disagree about the
        // digits — nor about whether the range collapsed, which is decided by comparing them formatted.
        var parts = PartitionNumberRangePattern(numberFormat, ToRangeValue(start), ToRangeValue(end));

        var result = new JsArray(Engine, (uint) parts.Count);
        for (var i = 0; i < parts.Count; i++)
        {
            var partObj = ObjectInstance.OrdinaryObjectCreate(Engine, Engine.Realm.Intrinsics.Object.PrototypeObject);
            partObj.CreateDataPropertyOrThrow("type", parts[i].Type);
            partObj.CreateDataPropertyOrThrow("value", parts[i].Value);
            partObj.CreateDataPropertyOrThrow("source", parts[i].Source);
            result.SetIndexValue((uint) i, partObj, updateLength: true);
        }

        return result;
    }

    private static string JoinParts(List<NumberFormatPart> parts)
    {
        if (parts.Count == 0)
        {
            return "";
        }

        if (parts.Count == 1)
        {
            return parts[0].Value;
        }

        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < parts.Count; i++)
        {
            sb.Append(parts[i].Value);
        }

        return sb.ToString();
    }
}
