using System.Globalization;
using Jint.Native.Function;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;

namespace Jint.Native.Intl;

/// <summary>
/// https://tc39.es/ecma402/#sec-intl-segmenter-constructor
/// </summary>
[JsObject(UseShape = true)]
internal sealed partial class SegmenterConstructor : Constructor
{
    private static readonly JsString _functionName = new("Segmenter");
    private static readonly string[] GranularityValues = ["grapheme", "word", "sentence"];

    public SegmenterConstructor(
        Engine engine,
        Realm realm,
        FunctionPrototype functionPrototype,
        ObjectPrototype objectPrototype) : base(engine, realm, _functionName)
    {
        _prototype = functionPrototype;
        PrototypeObject = new SegmenterPrototype(engine, realm, this, objectPrototype);
        _length = new PropertyDescriptor(JsNumber.PositiveZero, PropertyFlag.Configurable);
        _prototypeDescriptor = new PropertyDescriptor(PrototypeObject, PropertyFlag.AllForbidden);
    }

    protected override void Initialize() => CreateProperties_Generated();

    private SegmenterPrototype PrototypeObject { get; }

    /// <summary>
    /// Called when Intl.Segmenter is invoked without `new`.
    /// </summary>
    protected internal override JsValue Call(JsValue thisObject, JsCallArguments arguments)
    {
        Throw.TypeError(_realm, "Constructor Intl.Segmenter requires 'new'");
        return Undefined;
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-intl.segmenter
    /// </summary>
    public override ObjectInstance Construct(JsCallArguments arguments, JsValue newTarget)
    {
        var locales = arguments.At(0);
        var options = arguments.At(1);

        // https://tc39.es/ecma402/#sec-intl.segmenter: OrdinaryCreateFromConstructor reads newTarget.prototype
        // first, then ResolveOptions canonicalizes locales (step 1) and only then reads options (step 3, strict -
        // throws TypeError for a non-object), so a throwing locales argument is the error the caller sees.
        var proto = GetPrototypeFromConstructor(newTarget, static intrinsics => intrinsics.Segmenter.PrototypeObject);
        var requestedLocales = IntlUtilities.CanonicalizeLocaleList(_engine, locales);
        var optionsObj = IntlUtilities.GetOptionsObject(_engine, options);

        // ResolveOptions step 4: localeMatcher
        var localeMatcher = IntlUtilities.GetLocaleMatcherOption(_realm, optionsObj);

        // Step 11: granularity
        var granularity = IntlUtilities.GetStringOption(_realm, optionsObj, "granularity", GranularityValues, "grapheme");

        // Resolve locale (don't re-read localeMatcher from options)
        var availableLocales = IntlUtilities.GetAllLocales(_engine);
        var resolved = IntlUtilities.ResolveLocale(_engine, availableLocales, requestedLocales, localeMatcher, []);

        // Get CultureInfo for the locale
        var culture = IntlUtilities.GetCultureInfo(resolved.Locale) ?? CultureInfo.InvariantCulture;

        return new JsSegmenter(
            _engine,
            proto,
            resolved.Locale,
            granularity,
            culture);
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-intl.segmenter.supportedlocalesof
    /// </summary>
    [JsFunction(Length = 1)]
    private JsArray SupportedLocalesOf(JsValue thisObject, JsValue locales, JsValue options)
    {
        var requestedLocales = IntlUtilities.CanonicalizeLocaleList(_engine, locales);
        return IntlUtilities.FilterLocales(_engine, _realm, IntlUtilities.GetAllLocales(_engine), requestedLocales, options);
    }
}
