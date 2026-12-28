using System.Globalization;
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
        return ClrFunction.CreateBuiltIn(Engine, _realm, "", (_, args) =>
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

        var result = ObjectInstance.OrdinaryObjectCreate(Engine, _realm.Intrinsics.Object.PrototypeObject);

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

        numberFormat.DigitOptions.DefineDigits(result);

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
        numberFormat.DigitOptions.DefineRounding(result);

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
        var result = new JsArray(_realm.Intrinsics.Array, (uint) parts.Count);
        for (var i = 0; i < parts.Count; i++)
        {
            var partObj = ObjectInstance.OrdinaryObjectCreate(Engine, _realm.Intrinsics.Object.PrototypeObject);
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

        return numberFormat.FormatRange(ToRangeValue(start), ToRangeValue(end));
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

        var parts = numberFormat.FormatRangeToParts(ToRangeValue(start), ToRangeValue(end));

        var result = new JsArray(_realm.Intrinsics.Array, (uint) parts.Count);
        for (var i = 0; i < parts.Count; i++)
        {
            var partObj = ObjectInstance.OrdinaryObjectCreate(Engine, _realm.Intrinsics.Object.PrototypeObject);
            partObj.CreateDataPropertyOrThrow("type", parts[i].Type);
            partObj.CreateDataPropertyOrThrow("value", parts[i].Value);
            partObj.CreateDataPropertyOrThrow("source", parts[i].Source);
            result.SetIndexValue((uint) i, partObj, updateLength: true);
        }

        return result;
    }
}
