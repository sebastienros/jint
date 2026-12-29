using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;

namespace Jint.Native.Intl;

/// <summary>
/// https://tc39.es/ecma402/#sec-properties-of-intl-pluralrules-prototype-object
/// </summary>
[JsObject(UseShape = true)]
internal sealed partial class PluralRulesPrototype : Prototype
{
    [JsProperty(Name = "constructor", Flags = PropertyFlag.NonEnumerable)]
    private readonly PluralRulesConstructor _constructor;

    [JsSymbol("ToStringTag", Flags = PropertyFlag.Configurable)] private static readonly JsString PluralRulesToStringTag = new("Intl.PluralRules");

    public PluralRulesPrototype(
        Engine engine,
        Realm realm,
        PluralRulesConstructor constructor,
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

    private JsPluralRules ValidatePluralRules(JsValue thisObject)
    {
        if (thisObject is JsPluralRules pluralRules)
        {
            return pluralRules;
        }

        Throw.TypeError(_realm, "Value is not an Intl.PluralRules");
        return null!; // Never reached
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-intl.pluralrules.prototype.select
    /// </summary>
    [JsFunction]
    private JsValue Select(JsValue thisObject, JsValue n)
    {
        var pluralRules = ValidatePluralRules(thisObject);
        return pluralRules.Select(IntlMathematicalValue.From(n));
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-intl.pluralrules.prototype.selectrange
    /// </summary>
    [JsFunction]
    private JsValue SelectRange(JsValue thisObject, JsValue start, JsValue end)
    {
        var pluralRules = ValidatePluralRules(thisObject);

        if (start.IsUndefined())
        {
            Throw.TypeError(_realm, "start is undefined");
        }

        if (end.IsUndefined())
        {
            Throw.TypeError(_realm, "end is undefined");
        }

        var x = IntlMathematicalValue.From(start);
        var y = IntlMathematicalValue.From(end);

        if (x.IsNaN || y.IsNaN)
        {
            Throw.RangeError(_realm, "Invalid number");
        }

        return pluralRules.SelectRange(in x, in y);
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-intl.pluralrules.prototype.resolvedoptions
    /// </summary>
    [JsFunction]
    private JsObject ResolvedOptions(JsValue thisObject)
    {
        var pluralRules = ValidatePluralRules(thisObject);

        var result = OrdinaryObjectCreate(Engine, _realm.Intrinsics.Object.PrototypeObject);

        result.CreateDataPropertyOrThrow("locale", pluralRules.Locale);
        result.CreateDataPropertyOrThrow("type", pluralRules.PluralRuleType);
        result.CreateDataPropertyOrThrow("notation", pluralRules.NumberFormat.Notation);

        // [[CompactDisplay]] is only present (non-undefined) when notation is "compact".
        if (string.Equals(pluralRules.NumberFormat.Notation, "compact", StringComparison.Ordinal))
        {
            result.CreateDataPropertyOrThrow("compactDisplay", pluralRules.NumberFormat.CompactDisplay);
        }

        pluralRules.NumberFormat.DigitOptions.DefineDigits(result);

        // Return plural categories
        var categories = pluralRules.GetPluralCategories();
        var categoriesArray = new JsArray(_realm.Intrinsics.Array, (uint) categories.Length);
        for (var i = 0; i < categories.Length; i++)
        {
            categoriesArray.SetIndexValue((uint) i, categories[i], updateLength: true);
        }
        result.CreateDataPropertyOrThrow("pluralCategories", categoriesArray);
        pluralRules.NumberFormat.DigitOptions.DefineRounding(result);

        return result;
    }
}
