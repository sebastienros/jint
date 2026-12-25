using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Jint.CldrDates.Generator;

/// <summary>
/// Each locale's default and native numbering systems: cldr-json's <c>numbers.json</c> <c>defaultNumberingSystem</c> and
/// <c>otherNumberingSystems.native</c>, resolved through the locale's CLDR parents by cldr-json itself. The default is the
/// <c>nu</c> value https://tc39.es/ecma402/#sec-resolvelocale starts from (<c>keyLocaleData[0]</c>), which ICU reads from
/// the same data.
/// </summary>
/// <param name="Defaults">The locales whose default is not <c>latn</c>, with that default.</param>
/// <param name="Natives">The locales whose native system is not <c>latn</c>, with that system.</param>
internal sealed record LocaleNumberingSystems(SortedDictionary<string, string> Defaults, SortedDictionary<string, string> Natives)
{
    internal static LocaleNumberingSystems Read(Inputs inputs, List<string> ids)
    {
        using var systems = inputs.CoreJson("supplemental/numberingSystems.json");
        var numeric = systems.RootElement.GetProperty("supplemental").GetProperty("numberingSystems").EnumerateObject()
            .Where(s => s.Value.GetProperty("_type").GetString() == "numeric")
            .Select(s => s.Name)
            .ToHashSet(StringComparer.Ordinal);

        var problems = new List<string>();
        var defaults = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var natives = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            if (!inputs.NumbersFiles.TryGetValue($"package/main/{id}/numbers.json", out var file))
            {
                problems.Add($"cldr-numbers-full has no numbers.json for {id}");
                continue;
            }

            using var document = JsonDocument.Parse(file);
            var numbers = document.RootElement.GetProperty("main").GetProperty(id).GetProperty("numbers");
            AddNonLatin(defaults, "default", numbers.GetProperty("defaultNumberingSystem").GetString()!);
            AddNonLatin(natives, "native", numbers.GetProperty("otherNumberingSystems").GetProperty("native").GetString()!);

            void AddNonLatin(SortedDictionary<string, string> systems, string kind, string system)
            {
                if (!numeric.Contains(system))
                {
                    // A system nothing can write ten digits in is not one the formatters could adopt.
                    problems.Add($"{id}: its {kind} numbering system {system} is not a numeric one");
                }
                else if (!string.Equals(system, "latn", StringComparison.Ordinal))
                {
                    systems.Add(id, system);
                }
            }
        }

        if (problems.Count > 0)
        {
            throw new InvalidDataException("the numbering systems are not what the generator reads:\n  " + string.Join("\n  ", problems));
        }

        return new LocaleNumberingSystems(defaults, natives);
    }

    /// <summary><c>DefaultNumberingSystemData.Data.cs</c>: the locales whose default or native system is not Latin.</summary>
    internal string EmitCode(Pin pin, int localeCount)
    {
        var numbers = pin.Package("cldr-numbers-full");
        var builder = new StringBuilder();
        builder.Append(CultureInfo.InvariantCulture, $$"""
            // Generated from CLDR {{pin.CldrVersion}} (https://github.com/unicode-org/cldr/releases/tag/{{pin.CldrReleaseTag}}) by tools/cldr-dates;
            // do not edit. From {{numbers.FileName}} (npm integrity {{numbers.Integrity}}):
            // each locale's defaultNumberingSystem and otherNumberingSystems.native, as main/<locale>/numbers.json has them resolved
            // through the locale's CLDR parents, for the {{Defaults.Count}} of the {{localeCount}} locales whose default is not latn and the
            // {{Natives.Count}} whose native system is not.
            // Unicode License v3 (CREDITS.txt). The data is CLDR's own: update it from a later release, not entry by entry.

            namespace Jint.Native.Intl.Data;

            internal static partial class DefaultNumberingSystemData
            {
                internal const string CldrVersion = "{{pin.CldrVersion}}";


            """);
        AppendTable("NonLatinDefaults", Defaults);
        builder.Append('\n');
        AppendTable("NonLatinNatives", Natives);
        builder.Append("}\n");

        void AppendTable(string name, SortedDictionary<string, string> systems)
        {
            builder.Append(CultureInfo.InvariantCulture, $"    private static readonly Dictionary<string, string> {name} = new({systems.Count}, StringComparer.Ordinal)\n    {{\n");
            foreach (var (locale, system) in systems)
            {
                builder.Append("        [\"").Append(locale).Append("\"] = \"").Append(system).Append("\",\n");
            }

            builder.Append("    };\n");
        }

        // The raw string above has the line endings this file was checked out with.
        return builder.ToString().ReplaceLineEndings("\n");
    }
}
