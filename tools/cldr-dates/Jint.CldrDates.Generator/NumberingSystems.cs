using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Jint.CldrDates.Generator;

/// <summary>
/// Each locale's default numbering system: cldr-json's <c>numbers.json</c> <c>defaultNumberingSystem</c>, resolved through
/// the locale's CLDR parents by cldr-json itself. It is the <c>nu</c> value https://tc39.es/ecma402/#sec-resolvelocale
/// starts from (<c>keyLocaleData[0]</c>), which ICU reads from the same data.
/// </summary>
internal static class DefaultNumberingSystems
{
    /// <summary>The locales whose default is not <c>latn</c>, with that default.</summary>
    internal static SortedDictionary<string, string> NonLatin(Inputs inputs, List<string> ids)
    {
        using var systems = inputs.CoreJson("supplemental/numberingSystems.json");
        var numeric = systems.RootElement.GetProperty("supplemental").GetProperty("numberingSystems").EnumerateObject()
            .Where(s => s.Value.GetProperty("_type").GetString() == "numeric")
            .Select(s => s.Name)
            .ToHashSet(StringComparer.Ordinal);

        var problems = new List<string>();
        var nonLatin = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            if (!inputs.NumbersFiles.TryGetValue($"package/main/{id}/numbers.json", out var file))
            {
                problems.Add($"cldr-numbers-full has no numbers.json for {id}");
                continue;
            }

            using var document = JsonDocument.Parse(file);
            var system = document.RootElement.GetProperty("main").GetProperty(id).GetProperty("numbers").GetProperty("defaultNumberingSystem").GetString()!;
            if (!numeric.Contains(system))
            {
                // A default nothing can write ten digits in is not one the formatters could adopt.
                problems.Add($"{id}: its default numbering system {system} is not a numeric one");
            }
            else if (!string.Equals(system, "latn", StringComparison.Ordinal))
            {
                nonLatin.Add(id, system);
            }
        }

        if (problems.Count > 0)
        {
            throw new InvalidDataException("the default numbering systems are not what the generator reads:\n  " + string.Join("\n  ", problems));
        }

        return nonLatin;
    }

    /// <summary><c>DefaultNumberingSystemData.Data.cs</c>: the locales whose default is not Latin.</summary>
    internal static string EmitCode(Pin pin, int localeCount, SortedDictionary<string, string> nonLatin)
    {
        var numbers = pin.Package("cldr-numbers-full");
        var builder = new StringBuilder();
        builder.Append(CultureInfo.InvariantCulture, $$"""
            // Generated from CLDR {{pin.CldrVersion}} (https://github.com/unicode-org/cldr/releases/tag/{{pin.CldrReleaseTag}}) by tools/cldr-dates;
            // do not edit. From {{numbers.FileName}} (npm integrity {{numbers.Integrity}}):
            // each locale's defaultNumberingSystem, as main/<locale>/numbers.json has it resolved through the locale's CLDR parents,
            // for the {{nonLatin.Count}} of the {{localeCount}} locales whose default is not latn.
            // Unicode License v3 (CREDITS.txt). The data is CLDR's own: update it from a later release, not entry by entry.

            namespace Jint.Native.Intl.Data;

            internal static partial class DefaultNumberingSystemData
            {
                internal const string CldrVersion = "{{pin.CldrVersion}}";

                private static readonly Dictionary<string, string> NonLatinDefaults = new({{nonLatin.Count}}, StringComparer.Ordinal)
                {

            """);
        foreach (var (locale, system) in nonLatin)
        {
            builder.Append("        [\"").Append(locale).Append("\"] = \"").Append(system).Append("\",\n");
        }

        builder.Append("    };\n}\n");

        // The raw string above has the line endings this file was checked out with.
        return builder.ToString().ReplaceLineEndings("\n");
    }
}
