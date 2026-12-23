using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;

namespace Jint.Native.Intl;

/// <summary>
/// https://tc39.es/ecma402/#sec-properties-of-intl-displaynames-prototype-object
/// </summary>
[JsObject(UseShape = true)]
internal sealed partial class DisplayNamesPrototype : Prototype
{
    [JsProperty(Name = "constructor", Flags = PropertyFlag.NonEnumerable)]
    private readonly DisplayNamesConstructor _constructor;

    [JsSymbol("ToStringTag", Flags = PropertyFlag.Configurable)] private static readonly JsString DisplayNamesToStringTag = new("Intl.DisplayNames");

    public DisplayNamesPrototype(
        Engine engine,
        Realm realm,
        DisplayNamesConstructor constructor,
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

    private JsDisplayNames ValidateDisplayNames(JsValue thisObject)
    {
        if (thisObject is JsDisplayNames displayNames)
        {
            return displayNames;
        }

        Throw.TypeError(_realm, "Value is not an Intl.DisplayNames");
        return null!; // Never reached
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-Intl.DisplayNames.prototype.of
    /// </summary>
    [JsFunction]
    private JsValue Of(JsValue thisObject, JsValue code)
    {
        var displayNames = ValidateDisplayNames(thisObject);

        var codeString = TypeConverter.ToString(code);

        if (!IsValidCode(displayNames.DisplayType, codeString))
        {
            Throw.RangeError(_realm, $"Invalid code '{codeString}' for type '{displayNames.DisplayType}'");
        }

        var result = displayNames.Of(CanonicalizeCode(displayNames.DisplayType, codeString));

        return result != null ? new JsString(result) : JsValue.Undefined;
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-canonicalcodefordisplaynames
    /// The case-regularized form of a code <see cref="IsValidCode"/> accepts; a language tag has its aliases replaced too.
    /// </summary>
    private static string CanonicalizeCode(string type, string code)
    {
        return type switch
        {
            "language" => IntlUtilities.CanonicalizeUnicodeLocaleId(code),
            "region" or "currency" => code.ToUpperInvariant(),
            "script" => char.ToUpperInvariant(code[0]) + code.Substring(1).ToLowerInvariant(),
            "calendar" => code.ToLowerInvariant(),
            _ => code
        };
    }

    private static bool IsValidCode(string type, string code)
    {
        if (string.IsNullOrEmpty(code))
        {
            return false;
        }

        return type switch
        {
            "language" => IsValidLanguageCode(code),
            "region" => IsValidRegionCode(code),
            "script" => IsValidScriptCode(code),
            "currency" => IsValidCurrencyCode(code),
            "calendar" => IsValidCalendarCode(code),
            "dateTimeField" => IsValidDateTimeFieldCode(code),
            _ => false
        };
    }

    private static bool IsValidLanguageCode(string code)
    {
        // Language codes must be valid unicode_language_id per ECMA-402
        // unicode_language_id = unicode_language_subtag (("-" unicode_script_subtag)? ("-" unicode_region_subtag)? | ("-" unicode_region_subtag)) ("-" unicode_variant_subtag)*
        // https://tc39.es/ecma402/#sec-isstructurallyvalidlanguagetag

        if (string.IsNullOrEmpty(code))
        {
            return false;
        }

        // Reject CLDR-specific syntax not valid in BCP 47
        if (string.Equals(code, "root", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Reject underscores (BCP 47 uses hyphens only)
        if (code.Contains('_'))
        {
            return false;
        }

        // Cannot start or end with separator
        if (code[0] == '-' || code[code.Length - 1] == '-')
        {
            return false;
        }

        // Check for empty subtags (consecutive hyphens)
        if (code.Contains("--", StringComparison.Ordinal))
        {
            return false;
        }

        // Must contain only valid characters
        foreach (var c in code)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c != '-')
            {
                return false;
            }
        }

        var parts = code.Split('-');
        if (parts.Length == 0)
        {
            return false;
        }

        var firstPart = parts[0];

        // First part must be language subtag: 2-3 or 5-8 letters (4 letters is script, not valid as first)
        if (firstPart.Length == 1 || firstPart.Length == 4 || firstPart.Length > 8)
        {
            return false;
        }

        // First part must start with letter and be all letters
        foreach (var c in firstPart)
        {
            if (!char.IsLetter(c))
            {
                return false;
            }
        }

        // No extensions or private use allowed for unicode_language_id
        var hasScript = false;
        var hasRegion = false;
        var seenVariants = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 1; i < parts.Length; i++)
        {
            var part = parts[i];

            if (part.Length == 0)
            {
                return false; // Empty subtag
            }

            // Check for singleton (extension marker) - not allowed
            if (part.Length == 1)
            {
                return false;
            }

            // 2-character subtag starting with letter: region
            if (part.Length == 2 && char.IsLetter(part[0]))
            {
                if (hasRegion || seenVariants.Count > 0)
                {
                    return false; // Duplicate region or region after variant
                }
                if (!char.IsLetter(part[1]))
                {
                    return false;
                }
                hasRegion = true;
            }
            // 3-digit subtag: UN M.49 region code
            else if (part.Length == 3 && char.IsDigit(part[0]) && char.IsDigit(part[1]) && char.IsDigit(part[2]))
            {
                if (hasRegion || seenVariants.Count > 0)
                {
                    return false;
                }
                hasRegion = true;
            }
            // 3-character subtag starting with digit: invalid for region (must be all digits)
            else if (part.Length == 3 && char.IsDigit(part[0]))
            {
                // Must be all digits for region, otherwise invalid
                if (!char.IsDigit(part[1]) || !char.IsDigit(part[2]))
                {
                    return false;
                }
            }
            // 4-character subtag all letters: script
            else if (part.Length == 4)
            {
                var allLetters = true;
                foreach (var c in part)
                {
                    if (!char.IsLetter(c))
                    {
                        allLetters = false;
                        break;
                    }
                }

                if (allLetters)
                {
                    if (hasScript || hasRegion || seenVariants.Count > 0)
                    {
                        return false; // Duplicate script or script after region/variant
                    }
                    hasScript = true;
                }
                else if (char.IsDigit(part[0]))
                {
                    // 4-char variant starting with digit
                    if (seenVariants.Contains(part))
                    {
                        return false; // Duplicate variant
                    }
                    seenVariants.Add(part);
                }
                else
                {
                    return false; // Invalid 4-char subtag
                }
            }
            // 5-8 character subtag: variant
            else if (part.Length >= 5 && part.Length <= 8)
            {
                // Variant subtags are alphanumeric
                foreach (var c in part)
                {
                    if (!char.IsLetterOrDigit(c))
                    {
                        return false;
                    }
                }
                if (seenVariants.Contains(part))
                {
                    return false; // Duplicate variant
                }
                seenVariants.Add(part);
            }
            else
            {
                return false; // Invalid subtag length
            }
        }

        return true;
    }

    private static bool IsValidRegionCode(string code)
    {
        // Region codes: 2 letter codes (US) or 3 digit codes (001)
        if (code.Length == 2)
        {
            return char.IsAsciiLetter(code[0]) && char.IsAsciiLetter(code[1]);
        }

        if (code.Length == 3)
        {
            return char.IsAsciiDigit(code[0]) && char.IsAsciiDigit(code[1]) && char.IsAsciiDigit(code[2]);
        }

        return false;
    }

    private static bool IsValidScriptCode(string code)
    {
        // Script codes: 4 letter codes (Latn, Cyrl)
        if (code.Length != 4)
        {
            return false;
        }

        foreach (var c in code)
        {
            if (!char.IsAsciiLetter(c))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsValidCurrencyCode(string code)
    {
        // Currency codes: 3 letter codes (USD, EUR)
        if (code.Length != 3)
        {
            return false;
        }

        foreach (var c in code)
        {
            if (!char.IsAsciiLetter(c))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsValidCalendarCode(string code)
    {
        // Calendar codes must follow Unicode calendar identifier format:
        // unicode_calendar_identifier = unicode_alpha (3*8alphanum) *("-" (3*8alphanum))
        // Each segment must be 3-8 alphanumeric characters (ASCII only)
        // Segments are separated by hyphens (not underscores)
        // https://unicode.org/reports/tr35/#Unicode_calendar_identifier

        if (string.IsNullOrEmpty(code))
        {
            return false;
        }

        // Cannot start or end with separator
        if (code[0] == '-' || code[0] == '_' || code[code.Length - 1] == '-' || code[code.Length - 1] == '_')
        {
            return false;
        }

        // Cannot contain spaces or underscores
        foreach (var c in code)
        {
            if (char.IsWhiteSpace(c) || c == '_')
            {
                return false;
            }
        }

        var segments = code.Split('-');

        foreach (var segment in segments)
        {
            // Each segment must be 3-8 characters
            if (segment.Length < 3 || segment.Length > 8)
            {
                return false;
            }

            // Each segment must be ASCII alphanumeric only
            foreach (var c in segment)
            {
                if (!char.IsAsciiLetterOrDigit(c))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool IsValidDateTimeFieldCode(string code)
    {
        // DateTime field codes
        return code switch
        {
            "era" or "year" or "quarter" or "month" or "weekOfYear" or
            "weekday" or "day" or "dayPeriod" or "hour" or "minute" or
            "second" or "timeZoneName" => true,
            _ => false
        };
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-Intl.DisplayNames.prototype.resolvedOptions
    /// </summary>
    [JsFunction]
    private JsObject ResolvedOptions(JsValue thisObject)
    {
        var displayNames = ValidateDisplayNames(thisObject);

        var result = OrdinaryObjectCreate(Engine, Engine.Realm.Intrinsics.Object.PrototypeObject);

        result.CreateDataPropertyOrThrow("locale", displayNames.Locale);
        result.CreateDataPropertyOrThrow("style", displayNames.Style);
        result.CreateDataPropertyOrThrow("type", displayNames.DisplayType);
        result.CreateDataPropertyOrThrow("fallback", displayNames.Fallback);

        if (displayNames.LanguageDisplay != null)
        {
            result.CreateDataPropertyOrThrow("languageDisplay", displayNames.LanguageDisplay);
        }

        return result;
    }
}
