using System.Buffers;
using Jint.Native.Function;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;

namespace Jint.Native.Intl;

/// <summary>
/// https://tc39.es/ecma402/#sec-intl-displaynames-constructor
/// </summary>
[JsObject(UseShape = true)]
internal sealed partial class DisplayNamesConstructor : Constructor
{
    private static readonly JsString _functionName = new("DisplayNames");
    private static readonly StringSearchValues TypeValues = new(["language", "region", "script", "currency", "calendar", "dateTimeField"], StringComparison.Ordinal);
    private static readonly StringSearchValues StyleValues = new(["long", "short", "narrow"], StringComparison.Ordinal);
    private static readonly StringSearchValues FallbackValues = new(["code", "none"], StringComparison.Ordinal);
    private static readonly StringSearchValues LanguageDisplayValues = new(["dialect", "standard"], StringComparison.Ordinal);

    public DisplayNamesConstructor(
        Engine engine,
        Realm realm,
        FunctionPrototype functionPrototype,
        ObjectPrototype objectPrototype) : base(engine, realm, _functionName)
    {
        _prototype = functionPrototype;
        PrototypeObject = new DisplayNamesPrototype(engine, realm, this, objectPrototype);
        _length = new PropertyDescriptor(2, PropertyFlag.Configurable);
        _prototypeDescriptor = new PropertyDescriptor(PrototypeObject, PropertyFlag.AllForbidden);
    }

    protected override void Initialize() => CreateProperties_Generated();

    public DisplayNamesPrototype PrototypeObject { get; }

    /// <summary>
    /// Called when Intl.DisplayNames is invoked without `new`.
    /// </summary>
    protected internal override JsValue Call(JsValue thisObject, JsCallArguments arguments)
    {
        Throw.TypeError(_realm, "Constructor Intl.DisplayNames requires 'new'");
        return Undefined;
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-Intl.DisplayNames
    /// </summary>
    public override ObjectInstance Construct(JsCallArguments arguments, JsValue newTarget)
    {
        var locales = arguments.At(0);
        var options = arguments.At(1);

        // Step 2: Get prototype from newTarget FIRST (per spec order)
        var proto = GetPrototypeFromConstructor(newTarget, static intrinsics => intrinsics.DisplayNames.PrototypeObject);

        // Step 3: Resolve locales
        var requestedLocales = IntlUtilities.CanonicalizeLocaleList(_engine, locales);

        // Step 4: options is required (GetOptionsObject throws for undefined)
        if (options.IsUndefined())
        {
            Throw.TypeError(_realm, "Options argument is required");
        }

        // ResolveOptions with « require-options » and no coerce-options goes through GetOptionsObject, so a
        // primitive is a TypeError before any option is read (a coercing wrapper would run a getter on
        // Number.prototype or String.prototype).
        var optionsObj = IntlUtilities.GetOptionsObject(_engine, options);

        // Per spec: Get options in the correct order
        // Step 8: localeMatcher
        var localeMatcher = IntlUtilities.GetLocaleMatcherOption(_realm, optionsObj);

        // Step 11: style (comes before type per spec)
        var style = IntlUtilities.GetStringOption(_realm, optionsObj, "style", in StyleValues, "long");

        // Step 13: type (required)
        // GetStringOption reads the property once: reading it for the undefined check and again to validate it ran a
        // getter twice.
        var typeValue = optionsObj.Get("type");
        if (typeValue.IsUndefined())
        {
            Throw.TypeError(_realm, "Required option 'type' is undefined");
        }
        var type = IntlUtilities.ToAllowedString(_realm, typeValue, "type", in TypeValues);

        // Step 15: fallback
        var fallback = IntlUtilities.GetStringOption(_realm, optionsObj, "fallback", in FallbackValues, "code");

        // Step 17: languageDisplay is always read and validated, and kept only for type "language"
        var languageDisplayOption = IntlUtilities.GetStringOption(_realm, optionsObj, "languageDisplay", in LanguageDisplayValues, "dialect");
        var languageDisplay = string.Equals(type, "language", StringComparison.Ordinal) ? languageDisplayOption : null;

        // Resolve locale
        var availableLocales = IntlUtilities.GetAvailableLocales(_engine);
        var resolvedLocale = ResolveDisplayNamesLocale(_engine, availableLocales, requestedLocales, localeMatcher);

        return new JsDisplayNames(
            _engine,
            proto,
            resolvedLocale,
            type,
            style,
            fallback,
            languageDisplay);
    }

    private static string ResolveDisplayNamesLocale(Engine engine, HashSet<string> availableLocales, List<string> requestedLocales, string localeMatcher)
    {
        var resolved = IntlUtilities.ResolveLocale(engine, availableLocales, requestedLocales, localeMatcher, []);
        return resolved.Locale;
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-Intl.DisplayNames.supportedLocalesOf
    /// </summary>
    [JsFunction(Length = 1)]
    private JsArray SupportedLocalesOf(JsValue thisObject, JsValue locales, JsValue options)
    {
        var requestedLocales = IntlUtilities.CanonicalizeLocaleList(_engine, locales);
        return IntlUtilities.FilterLocales(_engine, _realm, IntlUtilities.GetAvailableLocales(_engine), requestedLocales, options);
    }
}
