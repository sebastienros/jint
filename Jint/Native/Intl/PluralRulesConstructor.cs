using System.Buffers;
using Jint.Native.Function;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;

namespace Jint.Native.Intl;

/// <summary>
/// https://tc39.es/ecma402/#sec-intl-pluralrules-constructor
/// </summary>
[JsObject(UseShape = true)]
internal sealed partial class PluralRulesConstructor : Constructor
{
    private static readonly JsString _functionName = new("PluralRules");
    private static readonly StringSearchValues LocaleMatcherValues = new(["lookup", "best fit"], StringComparison.Ordinal);
    private static readonly StringSearchValues TypeValues = new(["cardinal", "ordinal"], StringComparison.Ordinal);
    private static readonly StringSearchValues NotationValues = new(["standard", "scientific", "engineering", "compact"], StringComparison.Ordinal);
    private static readonly StringSearchValues CompactDisplayValues = new(["short", "long"], StringComparison.Ordinal);

    public PluralRulesConstructor(
        Engine engine,
        Realm realm,
        FunctionPrototype functionPrototype,
        ObjectPrototype objectPrototype) : base(engine, realm, _functionName)
    {
        _prototype = functionPrototype;
        PrototypeObject = new PluralRulesPrototype(engine, realm, this, objectPrototype);
        _length = new PropertyDescriptor(JsNumber.PositiveZero, PropertyFlag.Configurable);
        _prototypeDescriptor = new PropertyDescriptor(PrototypeObject, PropertyFlag.AllForbidden);
    }

    protected override void Initialize() => CreateProperties_Generated();

    public PluralRulesPrototype PrototypeObject { get; }

    /// <summary>
    /// Called when Intl.PluralRules is invoked without `new`.
    /// PluralRules must throw TypeError when called without new.
    /// </summary>
    protected internal override JsValue Call(JsValue thisObject, JsCallArguments arguments)
    {
        Throw.TypeError(_realm, "Intl.PluralRules must be called with 'new'");
        return JsValue.Undefined;
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-intl.pluralrules
    /// </summary>
    public override ObjectInstance Construct(JsCallArguments arguments, JsValue newTarget)
    {
        var locales = arguments.At(0);
        var options = arguments.At(1);

        // https://tc39.es/ecma402/#sec-initializepluralrules: OrdinaryCreateFromConstructor reads
        // newTarget.prototype first, then ResolveOptions canonicalizes locales (step 1) and only then coerces
        // options (step 3), so a throwing locales argument is the error the caller sees, not an options one.
        var proto = GetPrototypeFromConstructor(newTarget, static intrinsics => intrinsics.PluralRules.PrototypeObject);
        var requestedLocales = IntlUtilities.CanonicalizeLocaleList(_engine, locales);
        var optionsObj = IntlUtilities.CoerceOptionsToObject(_engine, options);

        // https://tc39.es/ecma402/#sec-resolveoptions step 4: the localeMatcher option is read - and
        // validated against « "lookup", "best fit" » - before any of the options below it. Reading it
        // through ResolveLocale instead skipped the validation entirely, so a bad value was silently
        // accepted rather than raising a RangeError.
        var localeMatcher = GetStringOption(optionsObj, "localeMatcher", in LocaleMatcherValues, "best fit");

        // Resolve locale
        var availableLocales = Data.PluralRulesData.AvailableLocales;
        var resolvedLocale = ResolvePluralRulesLocale(_engine, availableLocales, requestedLocales, localeMatcher);

        // Get type option
        var type = GetStringOption(optionsObj, "type", in TypeValues, "cardinal");

        // Read notation option
        var notation = GetStringOption(optionsObj, "notation", in NotationValues, "standard");

        // Read compactDisplay option (always read for option-validation/observable-getter order, but
        // only retained as [[CompactDisplay]] when notation is "compact").
        var compactDisplay = GetStringOption(optionsObj, "compactDisplay", in CompactDisplayValues, "short");

        var digitOptions = NumberFormatDigitOptions.Read(_realm, optionsObj, minimumFractionDigitsDefault: 0, maximumFractionDigitsDefault: 3, notation);

        var numberFormatConstructor = (NumberFormatConstructor) _realm.Intrinsics.NumberFormat;
        var numberFormat = numberFormatConstructor.ConstructForPluralRules(resolvedLocale, notation, compactDisplay, in digitOptions);

        return new JsPluralRules(_engine, proto, resolvedLocale, type, numberFormat);
    }

    private string GetStringOption(ObjectInstance options, string property, in StringSearchValues values, string fallback)
    {
        var value = options.Get(property);
        if (value.IsUndefined())
        {
            return fallback;
        }

        var stringValue = TypeConverter.ToString(value);

        if (!values.Contains(stringValue))
        {
            Throw.RangeError(_realm, $"Invalid value '{stringValue}' for option '{property}'");
        }

        return stringValue;
    }

    private static string ResolvePluralRulesLocale(Engine engine, HashSet<string> availableLocales, List<string> requestedLocales, string localeMatcher)
    {
        var resolved = IntlUtilities.ResolveLocale(engine, availableLocales, requestedLocales, localeMatcher, []);
        return resolved.Locale;
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-intl.pluralrules.supportedlocalesof
    /// </summary>
    [JsFunction(Length = 1)]
    private JsArray SupportedLocalesOf(JsValue thisObject, JsValue locales, JsValue options)
    {
        var requestedLocales = IntlUtilities.CanonicalizeLocaleList(_engine, locales);
        var availableLocales = Data.PluralRulesData.AvailableLocales;

        // Validate localeMatcher option
        var optionsObj = IntlUtilities.CoerceOptionsToObject(_engine, options);
        GetStringOption(optionsObj, "localeMatcher", in LocaleMatcherValues, "best fit");

        List<JsValue> supported = [];
        foreach (var locale in requestedLocales)
        {
            var bestAvailable = IntlUtilities.BestAvailableLocale(availableLocales, locale);
            if (bestAvailable != null)
            {
                supported.Add(locale);
            }
        }

        return new JsArray(_realm.Intrinsics.Array, supported.ToArray());
    }
}
