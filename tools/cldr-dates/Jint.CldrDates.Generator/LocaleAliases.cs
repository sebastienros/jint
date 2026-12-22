using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Jint.CldrDates.Generator;

/// <summary>
/// CLDR's alias rules, cldr-core's <c>supplemental/aliases.json</c>: what https://tc39.es/ecma402/#sec-canonicalizeunicodelocaleid
/// replaces a deprecated or legacy subtag with, as UTS #35 Annex C applies them
/// (https://www.unicode.org/reports/tr35/#LocaleId_Canonicalization). Only the rules a structurally valid tag can match are
/// kept: <c>i-klingon</c>, <c>zh-cmn-Hans</c> and <c>en-GB-oed</c> are not language tags ECMA-402 accepts.
/// </summary>
internal static class LocaleAliases
{
    internal sealed record Tables(
        SortedDictionary<string, string> Languages,
        List<(string Type, string Replacement)> Rules,
        SortedDictionary<string, string> Territories,
        SortedDictionary<string, string> Scripts,
        SortedDictionary<string, string> Variants,
        List<string> Dropped);

    internal static Tables Read(Inputs inputs)
    {
        using var json = inputs.CoreJson("supplemental/aliases.json");
        var alias = json.RootElement.GetProperty("supplemental").GetProperty("metadata").GetProperty("alias");

        var languages = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var rules = new List<(string Type, string Replacement, int Fields)>();
        var dropped = new List<string>();
        foreach (var entry in alias.GetProperty("languageAlias").EnumerateObject())
        {
            var type = entry.Name;
            var replacement = entry.Value.GetProperty("_replacement").GetString()!;
            if (!TryParse(type, out var fields) || !TryParse(replacement, out _))
            {
                dropped.Add(type);
            }
            else if (!type.Contains('-', StringComparison.Ordinal))
            {
                languages.Add(type, replacement);
            }
            else
            {
                rules.Add((type, replacement, fields));
            }
        }

        // UTS #35 tries the rules with the most fields first, so hy-arevmda (to hyw) wins over und-arevmda (to und).
        var ordered = rules.OrderByDescending(r => r.Fields).ThenBy(r => r.Type, StringComparer.Ordinal).Select(r => (r.Type, r.Replacement)).ToList();

        var territories = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in alias.GetProperty("territoryAlias").EnumerateObject())
        {
            // A region subtag is two letters or three digits; ISO 3166's three-letter codes cannot occur in a tag.
            if (IsRegion(entry.Name))
            {
                territories.Add(entry.Name, entry.Value.GetProperty("_replacement").GetString()!);
            }
        }

        return new Tables(languages, ordered, territories, Simple(alias, "scriptAlias"), Simple(alias, "variantAlias"), dropped);
    }

    private static SortedDictionary<string, string> Simple(JsonElement alias, string name)
    {
        var table = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in alias.GetProperty(name).EnumerateObject())
        {
            table.Add(entry.Name, entry.Value.GetProperty("_replacement").GetString()!);
        }

        return table;
    }

    /// <summary>
    /// Whether <paramref name="tag"/> is a unicode_language_id ECMA-402 accepts (a language, then an optional script and
    /// region, then variants), with how many fields a rule of that type matches: the language unless it is <c>und</c>,
    /// the script, the region and each variant.
    /// </summary>
    private static bool TryParse(string tag, out int fields)
    {
        fields = 0;
        var parts = tag.Split('-');
        var i = 0;
        if (!IsLanguage(parts[i]))
        {
            return false;
        }

        if (!string.Equals(parts[i++], "und", StringComparison.Ordinal))
        {
            fields++;
        }

        if (i < parts.Length && parts[i].Length == 4 && parts[i].All(char.IsAsciiLetter))
        {
            i++;
            fields++;
        }

        if (i < parts.Length && IsRegion(parts[i]))
        {
            i++;
            fields++;
        }

        for (; i < parts.Length; i++)
        {
            if (!IsVariant(parts[i]))
            {
                return false;
            }

            fields++;
        }

        return true;
    }

    private static bool IsLanguage(string s) => s.Length is 2 or 3 or (>= 5 and <= 8) && s.All(char.IsAsciiLetter);

    private static bool IsRegion(string s) => (s.Length == 2 && s.All(char.IsAsciiLetter)) || (s.Length == 3 && s.All(char.IsAsciiDigit));

    private static bool IsVariant(string s)
        => (s.Length is >= 5 and <= 8 && s.All(char.IsAsciiLetterOrDigit)) || (s.Length == 4 && char.IsAsciiDigit(s[0]) && s.All(char.IsAsciiLetterOrDigit));

    internal static string EmitCode(Pin pin, Tables tables)
    {
        var core = pin.Package("cldr-core");
        var builder = new StringBuilder();
        builder.Append(CultureInfo.InvariantCulture, $$"""
            // Generated from CLDR {{pin.CldrVersion}} (https://github.com/unicode-org/cldr/releases/tag/{{pin.CldrReleaseTag}}) by tools/cldr-dates;
            // do not edit. From {{core.FileName}} (npm integrity {{core.Integrity}}):
            // supplemental/aliases.json, the alias rules a structurally valid tag can match: {{tables.Languages.Count}} language aliases, {{tables.Rules.Count}} rules
            // of more fields, {{tables.Territories.Count}} territory, {{tables.Scripts.Count}} script and {{tables.Variants.Count}} variant aliases.
            // Unicode License v3 (CREDITS.txt). The data is CLDR's own: update it from a later release, not entry by entry.

            namespace Jint.Native.Intl.Data;

            internal static partial class LocaleAliasData
            {
                internal const string CldrVersion = "{{pin.CldrVersion}}";

                // Each language alias whose type is a language subtag alone, by that subtag: the replacement, which may add a script
                // or a region.
                private static readonly Dictionary<string, string> LanguageAliases = new({{tables.Languages.Count}}, StringComparer.OrdinalIgnoreCase)
                {

            """);
        foreach (var (type, replacement) in tables.Languages)
        {
            builder.Append("        [\"").Append(type).Append("\"] = \"").Append(replacement).Append("\",\n");
        }

        builder.Append("""
                };

                // The language aliases whose type has more fields, as type and replacement, with the most fields first, as UTS #35
                // tries them. A type whose language is und matches any language.
                private static readonly string[] RuleTypesAndReplacements =
                [

            """);
        foreach (var (type, replacement) in tables.Rules)
        {
            builder.Append("        \"").Append(type).Append("\", \"").Append(replacement).Append("\",\n");
        }

        builder.Append("    ];\n");
        AppendTable(builder, "TerritoryAliases", "Each territory alias by its region subtag: one region, or several separated by spaces.", tables.Territories);
        AppendTable(builder, "ScriptAliases", "Each script alias by its script subtag.", tables.Scripts);
        AppendTable(builder, "VariantAliases", "Each variant alias by its variant subtag.", tables.Variants);
        builder.Append("}\n");

        // The raw strings above have the line endings this file was checked out with.
        return builder.ToString().ReplaceLineEndings("\n");
    }

    private static void AppendTable(StringBuilder builder, string name, string comment, SortedDictionary<string, string> table)
    {
        builder.Append(CultureInfo.InvariantCulture, $"\n    // {comment}\n");
        builder.Append(CultureInfo.InvariantCulture, $"    private static readonly Dictionary<string, string> {name} = new({table.Count}, StringComparer.OrdinalIgnoreCase)\n    {{\n");
        foreach (var (type, replacement) in table)
        {
            builder.Append("        [\"").Append(type).Append("\"] = \"").Append(replacement).Append("\",\n");
        }

        builder.Append("    };\n");
    }
}
