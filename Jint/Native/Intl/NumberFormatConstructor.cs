using System.Buffers;
using System.Globalization;
using System.Text;
using Jint.Native.Function;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;

namespace Jint.Native.Intl;

/// <summary>
/// https://tc39.es/ecma402/#sec-intl-numberformat-constructor
/// </summary>
[JsObject(UseShape = true)]
internal sealed partial class NumberFormatConstructor : Constructor
{
    private static readonly JsString _functionName = new("NumberFormat");
    private static readonly string[] LocaleMatcherValues = ["lookup", "best fit"];
    private static readonly string[] StyleValues = ["decimal", "percent", "currency", "unit"];
    private static readonly string[] CurrencyDisplayValues = ["code", "symbol", "narrowSymbol", "name"];
    private static readonly string[] CurrencySignValues = ["standard", "accounting"];
    private static readonly string[] UnitDisplayValues = ["short", "narrow", "long"];
    private static readonly string[] NotationValues = ["standard", "scientific", "engineering", "compact"];
    private static readonly string[] CompactDisplayValues = ["short", "long"];
    private static readonly string[] SignDisplayValues = ["auto", "never", "always", "exceptZero", "negative"];

    public NumberFormatConstructor(
        Engine engine,
        Realm realm,
        FunctionPrototype functionPrototype,
        ObjectPrototype objectPrototype) : base(engine, realm, _functionName)
    {
        _prototype = functionPrototype;
        PrototypeObject = new NumberFormatPrototype(engine, realm, this, objectPrototype);
        _length = new PropertyDescriptor(JsNumber.PositiveZero, PropertyFlag.Configurable);
        _prototypeDescriptor = new PropertyDescriptor(PrototypeObject, PropertyFlag.AllForbidden);
    }

    protected override void Initialize() => CreateProperties_Generated();

    public NumberFormatPrototype PrototypeObject { get; }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-intl.numberformat
    /// Called when Intl.NumberFormat is invoked without `new`.
    /// </summary>
    protected internal override JsValue Call(JsValue thisObject, JsCallArguments arguments)
    {
        // Per spec: If NewTarget is undefined, let newTarget be the active function object
        var numberFormat = Construct(arguments, this);

        // Normative-optional ChainNumberFormat: when called as a plain function on a NumberFormat
        // receiver, stash the formatter under %Intl%.[[FallbackSymbol]] and return the receiver.
        return IntlUtilities.ChainLegacyConstructor(_realm, this, thisObject, numberFormat);
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-intl.numberformat
    /// </summary>
    public override ObjectInstance Construct(JsCallArguments arguments, JsValue newTarget)
    {
        var locales = arguments.At(0);
        var options = arguments.At(1);

        // https://tc39.es/ecma402/#sec-initializenumberformat: OrdinaryCreateFromConstructor reads
        // newTarget.prototype first, then ResolveOptions canonicalizes locales (step 1) and only then coerces
        // options (step 3), so a throwing locales argument is the error the caller sees, not an options one.
        var proto = GetPrototypeFromConstructor(newTarget, static intrinsics => intrinsics.NumberFormat.PrototypeObject);
        var requestedLocales = IntlUtilities.CanonicalizeLocaleList(_engine, locales);
        var optionsObj = IntlUtilities.CoerceOptionsToObject(_engine, options);

        // ResolveOptions step 4 reads localeMatcher, then the resolution option descriptors (numberingSystem)
        var localeMatcher = GetStringOption(optionsObj, "localeMatcher", LocaleMatcherValues, "best fit");

        // Read numberingSystem option (and validate it)
        var numberingSystemValue = optionsObj.Get("numberingSystem");
        string? numberingSystem = null;
        if (!numberingSystemValue.IsUndefined())
        {
            numberingSystem = TypeConverter.ToString(numberingSystemValue);

            // https://tc39.es/ecma402/#sec-resolveoptions (9.2.8) step 6.d.ii: the check is the "type"
            // Unicode locale nonterminal, alphanum{3,8} (sep alphanum{3,8})*, and nothing narrower.
            // The hand-rolled check this replaces was narrower in two ways that both misreported:
            // char.IsAsciiLetterLower made 'LATN' a RangeError where the nonterminal matches it, and no
            // hyphen was admitted at all, so a well-formed multi-subtag value threw where it should
            // simply have matched no numbering system and left the default in place.
            if (!IntlUtilities.IsValidUnicodeExtensionValue(numberingSystem))
            {
                Throw.RangeError(_realm, $"Invalid numberingSystem: {numberingSystem}");
            }

            // 9.2.7 step 10, immediately before the keyLocaleData lookup below.
            numberingSystem = IntlUtilities.CanonicalizeUValue("nu", numberingSystem);
        }

        // Resolve locale using already-read localeMatcher
        var availableLocales = IntlUtilities.GetAvailableLocales();
        var resolvedLocale = ResolveNumberFormatLocale(_engine, availableLocales, requestedLocales, localeMatcher);

        // SetNumberFormatUnitOptions - read style, currency, currencyDisplay, currencySign, unit, unitDisplay
        var style = GetStringOption(optionsObj, "style", StyleValues, "decimal");

        // Read currency option (always read, validate if style is currency)
        var currencyValue = optionsObj.Get("currency");
        string? currency = null;
        if (!currencyValue.IsUndefined())
        {
            currency = TypeConverter.ToString(currencyValue).ToUpperInvariant();
            if (!IsWellFormedCurrencyCode(currency))
            {
                Throw.RangeError(_realm, $"Invalid currency code: {currency}");
            }
        }
        else if (string.Equals(style, "currency", StringComparison.Ordinal))
        {
            Throw.TypeError(_realm, "Currency code is required with currency style");
        }

        // Read currencyDisplay option (always read)
        var currencyDisplay = GetStringOption(optionsObj, "currencyDisplay", CurrencyDisplayValues, "symbol");

        // Read currencySign option (always read)
        var currencySign = GetStringOption(optionsObj, "currencySign", CurrencySignValues, "standard");

        // Read unit option (always read, validate if style is unit)
        var unitValue = optionsObj.Get("unit");
        string? unit = null;
        if (!unitValue.IsUndefined())
        {
            unit = TypeConverter.ToString(unitValue);
            if (!IsWellFormedUnitIdentifier(unit))
            {
                Throw.RangeError(_realm, $"Invalid unit: {unit}");
            }
        }
        else if (string.Equals(style, "unit", StringComparison.Ordinal))
        {
            Throw.TypeError(_realm, "Unit is required with unit style");
        }

        // Read unitDisplay option (always read)
        var unitDisplay = GetStringOption(optionsObj, "unitDisplay", UnitDisplayValues, "short");

        // Read notation option
        var notation = GetStringOption(optionsObj, "notation", NotationValues, "standard");

        // The digits of the currency only apply when notation is "standard"
        int minimumFractionDigitsDefault, maximumFractionDigitsDefault;
        if (string.Equals(style, "currency", StringComparison.Ordinal) && string.Equals(notation, "standard", StringComparison.Ordinal))
        {
            minimumFractionDigitsDefault = maximumFractionDigitsDefault = GetCurrencyDigits(currency!);
        }
        else
        {
            minimumFractionDigitsDefault = 0;
            maximumFractionDigitsDefault = string.Equals(style, "percent", StringComparison.Ordinal) ? 0 : 3;
        }

        var digitOptions = NumberFormatDigitOptions.Read(_realm, optionsObj, minimumFractionDigitsDefault, maximumFractionDigitsDefault, notation);

        // Remaining options in spec order
        var compactDisplay = GetStringOption(optionsObj, "compactDisplay", CompactDisplayValues, "short");
        var useGrouping = GetUseGroupingOption(optionsObj, notation);
        var signDisplay = GetStringOption(optionsObj, "signDisplay", SignDisplayValues, "auto");

        // Get NumberFormatInfo for the locale
        // Try the first requested locale first (e.g., "zh-TW") before falling back to resolved locale (e.g., "zh")
        // This ensures we get locale-specific data like NaN symbols from the exact requested locale
        CultureInfo culture;
        if (requestedLocales.Count > 0)
        {
            culture = IntlUtilities.GetCultureInfo(requestedLocales[0])
                      ?? IntlUtilities.GetCultureInfo(resolvedLocale)
                      ?? CultureInfo.InvariantCulture;
        }
        else
        {
            culture = IntlUtilities.GetCultureInfo(resolvedLocale) ?? CultureInfo.InvariantCulture;
        }
        var numberFormatInfo = (NumberFormatInfo) culture.NumberFormat.Clone();

        // Apply currency symbol based on currencyDisplay option. "code" is the currency code by
        // specification, so it is the one display the provider is not asked about.
        if (currency != null)
        {
            var currencyData = currencyDisplay is "code"
                ? null
                : _engine.Options.Intl.CldrProvider.GetCurrencyData(resolvedLocale, currency);

            numberFormatInfo.CurrencySymbol = currencyDisplay switch
            {
                "code" => currency, // e.g., "USD"
                "narrowSymbol" => currencyData?.NarrowSymbol ?? currencyData?.Symbol ?? currency, // e.g., "$"
                "name" => currencyData?.DisplayName ?? currency, // e.g., "US dollars"
                _ => currencyData?.Symbol ?? currency // "symbol": "$", or "US$" depending on locale
            };
        }

        // Resolve numbering system per https://tc39.es/ecma402/#sec-resolvelocale (9.2.7) step 13 for the
        // relevant extension key "nu":
        // 1. If options.numberingSystem is a supported system, use it
        // 2. Otherwise, fall back to locale extension if supported
        // 3. Otherwise, use the locale's own default, and Latin only when that has no opinion either
        string? localeNumberingSystem = null;
        foreach (var loc in requestedLocales)
        {
            localeNumberingSystem = UnicodeExtension.GetKeywordValue(loc, "nu");
            if (localeNumberingSystem != null)
            {
                break;
            }
        }

        string resolvedNumberingSystem;
        bool numberingSystemFromOptions = false;

        if (numberingSystem != null && IsSupportedNumberingSystem(numberingSystem))
        {
            // Options value is valid and supported - use it
            resolvedNumberingSystem = numberingSystem;
            numberingSystemFromOptions = true;
        }
        else if (localeNumberingSystem != null && IsSupportedNumberingSystem(localeNumberingSystem))
        {
            // Fall back to locale extension value
            resolvedNumberingSystem = localeNumberingSystem;
        }
        else
        {
            // keyLocaleData[0] — the locale's own default, which is Latin only when the provider says so
            resolvedNumberingSystem = IntlUtilities.GetLocaleDefaultNumberingSystem(_engine, resolvedLocale) ?? "latn";
        }

        // Adjust the resolved locale based on numbering system source
        var finalResolvedLocale = resolvedLocale;
        if (localeNumberingSystem != null)
        {
            if (numberingSystemFromOptions && !string.Equals(numberingSystem, localeNumberingSystem, StringComparison.OrdinalIgnoreCase))
            {
                // Options overrode locale extension - remove nu from resolved locale
                finalResolvedLocale = UnicodeExtension.WithKeyword(resolvedLocale, "nu", null);
            }
            else if (!IsSupportedNumberingSystem(localeNumberingSystem))
            {
                // Locale extension was invalid - remove it
                finalResolvedLocale = UnicodeExtension.WithKeyword(resolvedLocale, "nu", null);
            }
            else
            {
                // Locale extension is used - ensure it's in the resolved locale
                finalResolvedLocale = UnicodeExtension.WithKeyword(resolvedLocale, "nu", resolvedNumberingSystem);
            }
        }

        return new JsNumberFormat(
            _engine,
            proto,
            finalResolvedLocale,
            Data.ResolvedNumberingSystem.Resolve(_engine, resolvedNumberingSystem),
            Data.NumberSymbolData.Of(resolvedLocale, resolvedNumberingSystem),
            style,
            currency,
            currencyDisplay,
            currencySign,
            unit,
            unitDisplay,
            notation,
            compactDisplay,
            signDisplay,
            useGrouping,
            in digitOptions,
            numberFormatInfo,
            culture);
    }

    /// <summary>
    /// The formatter <c>Intl.PluralRules</c> rounds its numbers with. It is not shown and writes no text, so everything that is
    /// not about digits has its default.
    /// </summary>
    internal JsNumberFormat ConstructForPluralRules(string locale, string notation, string compactDisplay, in NumberFormatDigitOptions digitOptions)
    {
        return new JsNumberFormat(
            _engine,
            PrototypeObject,
            locale,
            Data.ResolvedNumberingSystem.Resolve(_engine, "latn"),
            Data.NumberSymbolData.Of(locale, "latn"),
            style: "decimal",
            currency: null,
            currencyDisplay: null,
            currencySign: null,
            unit: null,
            unitDisplay: null,
            notation,
            compactDisplay,
            signDisplay: "auto",
            useGrouping: "false",
            in digitOptions,
            NumberFormatInfo.InvariantInfo,
            CultureInfo.InvariantCulture);
    }

    private bool IsSupportedNumberingSystem(string numberingSystem)
    {
        // A system is supported when the provider can supply its digits — the embedded table is the
        // default provider's answer, not the engine's own, so a host that adds a system is honoured here.
        return IntlUtilities.IsSupportedNumberingSystem(_engine, numberingSystem);
    }

    private string GetStringOption(ObjectInstance options, string property, string[]? values, string fallback)
    {
        var value = options.Get(property);
        if (value.IsUndefined())
        {
            return fallback;
        }

        var stringValue = TypeConverter.ToString(value);

        if (values != null && values.Length > 0)
        {
            var found = false;
            foreach (var allowed in values)
            {
                if (string.Equals(stringValue, allowed, StringComparison.Ordinal))
                {
                    found = true;
                    break;
                }
            }

            if (!found)
            {
                Throw.RangeError(_realm, $"Invalid value '{stringValue}' for option '{property}'");
            }
        }

        return stringValue;
    }

    private string GetUseGroupingOption(ObjectInstance options, string notation)
    {
        var value = options.Get("useGrouping");
        if (value.IsUndefined())
        {
            // Default depends on notation: compact => "min2", otherwise => "auto"
            return string.Equals(notation, "compact", StringComparison.Ordinal) ? "min2" : "auto";
        }

        // Handle boolean values
        if (value.IsBoolean())
        {
            return TypeConverter.ToBoolean(value) ? "always" : "false";
        }

        // Handle string values
        var stringValue = TypeConverter.ToString(value);

        // Per spec: strings "true" and "false" should return default ("auto")
        if (string.Equals(stringValue, "true", StringComparison.Ordinal) ||
            string.Equals(stringValue, "false", StringComparison.Ordinal))
        {
            return "auto";
        }

        // Handle falsy values (0, null, "") - they all convert to "false"
        if (value.IsNull() || (value.IsNumber() && TypeConverter.ToNumber(value) == 0) ||
            (value.IsString() && stringValue.Length == 0))
        {
            return "false";
        }

        // Validate against allowed string values (auto, always, min2)
        if (string.Equals(stringValue, "auto", StringComparison.Ordinal) ||
            string.Equals(stringValue, "always", StringComparison.Ordinal) ||
            string.Equals(stringValue, "min2", StringComparison.Ordinal))
        {
            return stringValue;
        }

        Throw.RangeError(_realm, $"Invalid value '{stringValue}' for option 'useGrouping'");
        return "auto"; // Never reached
    }

    private static int GetCurrencyDigits(string currency)
    {
        // Most currencies use 2 decimal places
        // Some exceptions:
        return currency switch
        {
            "BHD" or "IQD" or "JOD" or "KWD" or "LYD" or "OMR" or "TND" => 3, // 3 decimal places
            "BIF" or "CLP" or "DJF" or "GNF" or "ISK" or "JPY" or "KMF" or
            "KRW" or "PYG" or "RWF" or "UGX" or "UYI" or "VND" or "VUV" or
            "XAF" or "XOF" or "XPF" => 0, // 0 decimal places
            _ => 2 // Default 2 decimal places
        };
    }

    private static bool IsWellFormedCurrencyCode(string currency)
    {
        // Per spec: currency code must be exactly 3 ASCII letters (A-Z, a-z)
        return currency.Length == 3 &&
               char.IsAsciiLetter(currency[0]) &&
               char.IsAsciiLetter(currency[1]) &&
               char.IsAsciiLetter(currency[2]);
    }

    private static readonly StringSearchValues SanctionedUnits = new(
    [
        "acre", "bit", "byte", "celsius", "centimeter", "day", "degree",
        "fahrenheit", "fluid-ounce", "foot", "gallon", "gigabit", "gigabyte",
        "gram", "hectare", "hour", "inch", "kilobit", "kilobyte", "kilogram",
        "kilometer", "liter", "megabit", "megabyte", "meter", "microsecond",
        "mile", "mile-scandinavian", "milliliter", "millimeter", "millisecond",
        "minute", "month", "nanosecond", "ounce", "percent", "petabyte",
        "pound", "second", "stone", "terabit", "terabyte", "week", "yard", "year"
    ], StringComparison.Ordinal);

    private static bool IsWellFormedUnitIdentifier(string unit)
    {
        if (SanctionedUnits.Contains(unit))
        {
            return true;
        }

        // Check for compound unit (e.g., "mile-per-hour")
        var perIndex = unit.IndexOf("-per-", StringComparison.Ordinal);
        if (perIndex > 0)
        {
            var numerator = unit.Substring(0, perIndex);
            var denominator = unit.Substring(perIndex + 5);
            return SanctionedUnits.Contains(numerator) && SanctionedUnits.Contains(denominator);
        }

        return false;
    }

    private static string ResolveNumberFormatLocale(Engine engine, HashSet<string> availableLocales, List<string> requestedLocales, string localeMatcher)
    {
        var resolved = IntlUtilities.ResolveLocale(engine, availableLocales, requestedLocales, localeMatcher, []);
        return resolved.Locale;
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-intl.numberformat.supportedlocalesof
    /// </summary>
    [JsFunction(Length = 1)]
    private JsArray SupportedLocalesOf(JsValue thisObject, JsValue locales, JsValue options)
    {

        var requestedLocales = IntlUtilities.CanonicalizeLocaleList(_engine, locales);
        var availableLocales = IntlUtilities.GetAvailableLocales();

        // Validate localeMatcher option
        var optionsObj = IntlUtilities.CoerceOptionsToObject(_engine, options);
        GetStringOption(optionsObj, "localeMatcher", LocaleMatcherValues, "best fit");

        List<JsValue> supported = [];
        foreach (var locale in requestedLocales)
        {
            var bestAvailable = IntlUtilities.BestAvailableLocale(availableLocales, locale);
            if (bestAvailable != null)
            {
                supported.Add(locale);
            }
        }

        return new JsArray(_engine, supported.ToArray());
    }
}
