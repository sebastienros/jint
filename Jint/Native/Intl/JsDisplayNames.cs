using Jint.Native.Intl.Data;
using Jint.Native.Object;

namespace Jint.Native.Intl;

/// <summary>
/// https://tc39.es/ecma402/#intl-displaynames-objects
/// Represents an Intl.DisplayNames instance for locale-aware display name resolution.
/// </summary>
internal sealed class JsDisplayNames : ObjectInstance
{
    internal JsDisplayNames(
        Engine engine,
        ObjectInstance prototype,
        string locale,
        string type,
        string style,
        string fallback,
        string? languageDisplay) : base(engine)
    {
        _prototype = prototype;
        Locale = locale;
        DisplayType = type;
        Style = style;
        Fallback = fallback;
        LanguageDisplay = languageDisplay;
    }

    /// <summary>
    /// The locale used for display names.
    /// </summary>
    internal string Locale { get; }

    /// <summary>
    /// The type of display names: "language", "region", "script", "currency", "calendar", "dateTimeField".
    /// </summary>
    internal string DisplayType { get; }

    /// <summary>
    /// The style: "long", "short", or "narrow".
    /// </summary>
    internal string Style { get; }

    /// <summary>
    /// The fallback behavior: "code" or "none".
    /// </summary>
    internal string Fallback { get; }

    /// <summary>
    /// For language display names: "dialect" or "standard".
    /// </summary>
    internal string? LanguageDisplay { get; }

    /// <summary>
    /// Returns the display name for the given code, which is spelled as
    /// https://tc39.es/ecma402/#sec-canonicalcodefordisplaynames returns it.
    /// </summary>
    internal string? Of(string code)
    {
        return GetName(code) ?? (string.Equals(Fallback, "code", StringComparison.Ordinal) ? code : null);
    }

    private string? GetName(string code)
    {
        if (string.Equals(DisplayType, "currency", StringComparison.Ordinal))
        {
            return _engine.Options.Intl.CldrProvider.GetCurrencyDisplayName(Locale, code);
        }

        // CLDR has one form for both short and narrow, except of a field's name
        var abbreviated = !string.Equals(Style, "long", StringComparison.Ordinal);
        var names = _engine.Options.Intl.LocaleData.DisplayNames.GetLocale(Locale);
        return DisplayType switch
        {
            "language" => GetLanguageName(names, code, abbreviated),
            "region" => GetRegionName(names, code, abbreviated),
            "script" => names.GetStandAloneScript(code, abbreviated),
            "calendar" => names.GetCalendar(IntlUtilities.CanonicalizeUValue("ca", code)),
            _ => names.GetField(code, Style),
        };
    }

    private static string? GetRegionName(DisplayNameLocale names, string region, bool abbreviated)
    {
        return names.GetRegion(region, abbreviated)
               ?? (LocaleAliasData.GetReplacementRegion(region) is { } replacement ? names.GetRegion(replacement, abbreviated) : null);
    }

    /// <summary>
    /// The locale display name algorithm, https://www.unicode.org/reports/tr35/tr35-general.html#locale_display_name_algorithm:
    /// the name of the language, or in the dialect display that of the most subtags the locale has one name for, and then the
    /// names of the others in parentheses. A tag with a subtag the locale has no name for has none itself.
    /// </summary>
    private string? GetLanguageName(DisplayNameLocale names, string tag, bool abbreviated)
    {
        LikelySubtags.ParseBaseName(tag, out var language, out var script, out var region, out var variants);

        string? name = null;
        if (string.Equals(LanguageDisplay, "dialect", StringComparison.Ordinal))
        {
            if (script is not null && region is not null)
            {
                name = names.GetLanguage(language + "-" + script + "-" + region, abbreviated);
                if (name is not null)
                {
                    script = null;
                    region = null;
                }
            }

            if (name is null && script is not null)
            {
                name = names.GetLanguage(language + "-" + script, abbreviated);
                if (name is not null)
                {
                    script = null;
                }
            }

            if (name is null && region is not null)
            {
                name = names.GetLanguage(language + "-" + region, abbreviated);
                if (name is not null)
                {
                    region = null;
                }
            }
        }

        name ??= names.GetLanguage(language!, abbreviated);
        if (name is null)
        {
            return null;
        }

        string? qualifiers = null;
        if ((script is not null && !Append(names.GetScript(script, abbreviated)))
            || (region is not null && !Append(names.GetRegion(region, abbreviated))))
        {
            return null;
        }

        foreach (var variant in variants)
        {
            if (!Append(names.GetVariant(variant)))
            {
                return null;
            }
        }

        if (qualifiers is null)
        {
            return name;
        }

        // Parentheses within the pattern's parentheses are brackets: Burmese (Myanmar [Burma])
        var pattern = names.LocalePattern;
        qualifiers = pattern.Contains('\uFF08')
            ? qualifiers.Replace('\uFF08', '\uFF3B').Replace('\uFF09', '\uFF3D')
            : qualifiers.Replace('(', '[').Replace(')', ']');
        return pattern.Replace("{0}", name).Replace("{1}", qualifiers);

        bool Append(string? qualifier)
        {
            if (qualifier is null)
            {
                return false;
            }

            qualifiers = qualifiers is null ? qualifier : names.LocaleSeparator.Replace("{0}", qualifiers).Replace("{1}", qualifier);
            return true;
        }
    }
}
