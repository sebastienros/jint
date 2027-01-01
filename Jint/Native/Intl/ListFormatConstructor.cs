using System.Buffers;
using System.Globalization;
using Jint.Native.Function;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;

namespace Jint.Native.Intl;

/// <summary>
/// https://tc39.es/ecma402/#sec-intl-listformat-constructor
/// </summary>
[JsObject(UseShape = true)]
internal sealed partial class ListFormatConstructor : Constructor
{
    private static readonly JsString _functionName = new("ListFormat");
    private static readonly StringSearchValues TypeValues = new(["conjunction", "disjunction", "unit"], StringComparison.Ordinal);
    private static readonly StringSearchValues StyleValues = new(["long", "short", "narrow"], StringComparison.Ordinal);

    public ListFormatConstructor(
        Engine engine,
        Realm realm,
        FunctionPrototype functionPrototype,
        ObjectPrototype objectPrototype) : base(engine, realm, _functionName)
    {
        _prototype = functionPrototype;
        PrototypeObject = new ListFormatPrototype(engine, realm, this, objectPrototype);
        _length = new PropertyDescriptor(JsNumber.PositiveZero, PropertyFlag.Configurable);
        _prototypeDescriptor = new PropertyDescriptor(PrototypeObject, PropertyFlag.AllForbidden);
    }

    protected override void Initialize() => CreateProperties_Generated();

    public ListFormatPrototype PrototypeObject { get; }

    /// <summary>
    /// Called when Intl.ListFormat is invoked without `new`.
    /// </summary>
    protected internal override JsValue Call(JsValue thisObject, JsCallArguments arguments)
    {
        Throw.TypeError(_realm, "Constructor Intl.ListFormat requires 'new'");
        return Undefined;
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-Intl.ListFormat
    /// </summary>
    public override ObjectInstance Construct(JsCallArguments arguments, JsValue newTarget)
    {
        var locales = arguments.At(0);
        var options = arguments.At(1);

        // https://tc39.es/ecma402/#sec-Intl.ListFormat: OrdinaryCreateFromConstructor reads newTarget.prototype
        // first, then ResolveOptions canonicalizes locales (step 1) and only then reads options (step 3, strict -
        // throws TypeError for a non-object), so a throwing locales argument is the error the caller sees.
        var proto = GetPrototypeFromConstructor(newTarget, static intrinsics => intrinsics.ListFormat.PrototypeObject);
        var requestedLocales = IntlUtilities.CanonicalizeLocaleList(_engine, locales);
        var optionsObj = IntlUtilities.GetOptionsObject(_engine, options);

        // ResolveOptions step 4: localeMatcher
        var localeMatcher = IntlUtilities.GetLocaleMatcherOption(_realm, optionsObj);

        // Step 10: type
        var type = IntlUtilities.GetStringOption(_realm, optionsObj, "type", in TypeValues, "conjunction");

        // Step 12: style
        var style = IntlUtilities.GetStringOption(_realm, optionsObj, "style", in StyleValues, "long");

        // Resolve locale (don't re-read localeMatcher from options)
        var availableLocales = IntlUtilities.GetAvailableLocales(_engine);
        var resolvedLocale = ResolveListFormatLocale(_engine, availableLocales, requestedLocales, localeMatcher);

        // Get CultureInfo for the locale
        var culture = IntlUtilities.GetCultureInfo(resolvedLocale) ?? CultureInfo.InvariantCulture;

        return new JsListFormat(
            _engine,
            proto,
            resolvedLocale,
            type,
            style,
            culture);
    }

    private static string ResolveListFormatLocale(Engine engine, HashSet<string> availableLocales, List<string> requestedLocales, string localeMatcher)
    {
        var resolved = IntlUtilities.ResolveLocale(engine, availableLocales, requestedLocales, localeMatcher, []);
        return resolved.Locale;
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-Intl.ListFormat.supportedLocalesOf
    /// </summary>
    [JsFunction(Length = 1)]
    private JsArray SupportedLocalesOf(JsValue thisObject, JsValue locales, JsValue options)
    {
        var requestedLocales = IntlUtilities.CanonicalizeLocaleList(_engine, locales);
        return IntlUtilities.FilterLocales(_engine, _realm, IntlUtilities.GetAvailableLocales(_engine), requestedLocales, options);
    }
}
