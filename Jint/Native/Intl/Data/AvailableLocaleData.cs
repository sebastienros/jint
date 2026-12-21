namespace Jint.Native.Intl.Data;

/// <summary>
/// The locales a service whose data is CLDR's negotiates a tag against, its
/// <see href="https://tc39.es/ecma402/#sec-internal-slots">[[AvailableLocales]]</see>: every locale the embedded CLDR data
/// carries (<see cref="DateTimePatternData.Locales"/>, cldr-json's), the default-content locales cldr-json leaves out
/// because their data is their parent's (<c>en-US</c>, <c>zh-Hant-TW</c>, generated into <c>AvailableLocaleData.Data.cs</c>
/// by <c>tools/cldr-dates</c>), and each language-script-region locale with its script left out (<c>zh-TW</c>,
/// <c>sr-RS</c>, <c>pa-PK</c>), which V8 adds to ICU's locales the same way. The root is not one of them.
/// </summary>
/// <remarks>
/// A locale is available when the data serves it, not when the host's .NET has a culture of that name: <c>en-CZ</c>,
/// <c>kk-Arab</c>, <c>ku</c> and <c>yue</c> are CLDR's whatever the platform's ICU or NLS knows. A script-less name is
/// served through its likely subtags (<see cref="DateTimePatternData.ResolveLocale"/>): <c>zh-TW</c> is
/// <c>zh-Hant-TW</c>, <c>sr-RS</c> Cyrillic.
/// </remarks>
internal static partial class AvailableLocaleData
{
    private static readonly Lazy<HashSet<string>> _locales = new(Build);

    /// <summary>The set, compared ordinal-ignore-case as BCP 47 tags are; read-only by convention.</summary>
    internal static HashSet<string> Locales => _locales.Value;

    private static HashSet<string> Build()
    {
        var carried = DateTimePatternData.Shared.Locales;
        var locales = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var locale in carried)
        {
            if (!string.Equals(locale, DateTimePatternData.Root, StringComparison.Ordinal))
            {
                locales.Add(locale);
            }
        }

        foreach (var locale in DefaultContent)
        {
            locales.Add(locale);
        }

        AddScriptlessForms(locales);
        return locales;
    }

    /// <summary>
    /// Adds each language-script-region name's form without its script (<c>zh-Hant-TW</c> gives <c>zh-TW</c>), as V8 builds
    /// its available locales from ICU's: a tag that names a region and not a script then resolves as itself, through its
    /// likely subtags, rather than truncating to the language (<c>zh</c>, which is Simplified).
    /// </summary>
    internal static void AddScriptlessForms(HashSet<string> locales)
    {
        var scriptless = new List<string>();
        foreach (var locale in locales)
        {
            LikelySubtags.ParseBaseName(locale, out var language, out var script, out var region, out var variants);
            if (language is not null && script is not null && region is not null && variants.Count == 0)
            {
                scriptless.Add(LikelySubtags.BuildBaseTag(language, null, region));
            }
        }

        locales.UnionWith(scriptless);
    }
}
