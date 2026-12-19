using System.Globalization;
using System.Text;

namespace Jint.CldrDates.Generator;

/// <summary>
/// CLDR's default-content locales, cldr-core's <c>defaultContent.json</c>: <c>en-US</c>, <c>de-DE</c>, <c>zh-Hant-TW</c>,
/// the locales cldr-json leaves out because their data is their parent's. ICU installs them as locales of their own, so
/// with the locales the data carries they are what <c>Intl</c> negotiates a tag against.
/// </summary>
internal static class DefaultContentLocales
{
    /// <summary>
    /// The default-content locales in ordinal order, once none of them is a locale the data carries and each one's parent
    /// (its last subtag removed) is either one the data carries or itself default content.
    /// </summary>
    internal static List<string> Read(Inputs inputs, List<string> ids)
    {
        using var json = inputs.CoreJson("defaultContent.json");
        var locales = json.RootElement.GetProperty("defaultContent").EnumerateArray().Select(e => e.GetString()!)
            .Order(StringComparer.Ordinal).ToList();

        var carried = ids.ToHashSet(StringComparer.Ordinal);
        var defaultContent = locales.ToHashSet(StringComparer.Ordinal);
        var problems = new List<string>();
        foreach (var locale in locales)
        {
            var dash = locale.LastIndexOf('-');
            var parent = dash < 0 ? null : locale.Substring(0, dash);
            if (carried.Contains(locale))
            {
                problems.Add($"{locale} is default content and also a locale cldr-json carries");
            }
            else if (parent is null || (!carried.Contains(parent) && !defaultContent.Contains(parent)))
            {
                problems.Add($"{locale} is default content of {parent ?? "nothing"}, which is neither carried nor default content");
            }
        }

        if (problems.Count > 0)
        {
            throw new InvalidOperationException("defaultContent.json does not describe the locales cldr-json carries:\n  " + string.Join("\n  ", problems));
        }

        return locales;
    }

    internal static string EmitCode(Pin pin, List<string> locales)
    {
        var core = pin.Package("cldr-core");
        var builder = new StringBuilder();
        builder.Append(CultureInfo.InvariantCulture, $$"""
            // Generated from CLDR {{pin.CldrVersion}} (https://github.com/unicode-org/cldr/releases/tag/{{pin.CldrReleaseTag}}) by tools/cldr-dates;
            // do not edit. From {{core.FileName}} (npm integrity {{core.Integrity}}):
            // defaultContent.json, the {{locales.Count}} default-content locales cldr-json leaves out because their data is their parent's.
            // Unicode License v3 (CREDITS.txt). The data is CLDR's own: update it from a later release, not entry by entry.

            namespace Jint.Native.Intl.Data;

            internal static partial class AvailableLocaleData
            {
                internal const string CldrVersion = "{{pin.CldrVersion}}";

                private static readonly string[] DefaultContent =
                [

            """);
        foreach (var locale in locales)
        {
            builder.Append("        \"").Append(locale).Append("\",\n");
        }

        builder.Append("    ];\n}\n");

        // The raw string above has the line endings this file was checked out with.
        return builder.ToString().ReplaceLineEndings("\n");
    }
}
