using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Jint.CldrDates.Generator;

/// <summary>
/// CLDR's plural rules - cldr-core's <c>supplemental/plurals.json</c> (cardinal), <c>ordinals.json</c> and
/// <c>pluralRanges.json</c> - compiled into C#: each distinct rule set a method over the plural operands, as
/// https://www.unicode.org/reports/tr35/tr35-numbers.html#Language_Plural_Rules defines them, which ICU evaluates for
/// <c>Intl.PluralRules</c> and for the plural forms of <c>Intl.RelativeTimeFormat</c>.
/// </summary>
internal static class PluralRules
{
    /// <summary>The categories in the order CLDR, ICU and ECMA-402's <c>pluralCategories</c> list them.</summary>
    private static readonly string[] Categories = ["zero", "one", "two", "few", "many", "other"];

    internal static string EmitCode(Pin pin, Inputs inputs)
    {
        using var cardinalDocument = inputs.CoreJson("supplemental/plurals.json");
        using var ordinalDocument = inputs.CoreJson("supplemental/ordinals.json");
        using var rangesDocument = inputs.CoreJson("supplemental/pluralRanges.json");
        var cardinal = Read(cardinalDocument.RootElement.GetProperty("supplemental").GetProperty("plurals-type-cardinal"));
        var ordinal = Read(ordinalDocument.RootElement.GetProperty("supplemental").GetProperty("plurals-type-ordinal"));

        // A rule set is its categories' conditions in CLDR's order; cardinal and ordinal sets share one numbering.
        var sets = new List<(string Category, string Condition)[]>();
        var setIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        int IndexOf((string Category, string Condition)[] set)
        {
            var key = string.Join("|", set.Select(r => r.Category + ":" + r.Condition));
            if (!setIndex.TryGetValue(key, out var index))
            {
                index = sets.Count;
                sets.Add(set);
                setIndex.Add(key, index);
            }

            return index;
        }

        var cardinalSets = cardinal.ToDictionary(p => p.Key, p => IndexOf(p.Value), StringComparer.Ordinal);
        var ordinalSets = ordinal.ToDictionary(p => p.Key, p => IndexOf(p.Value), StringComparer.Ordinal);

        var ranges = new SortedDictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var locale in rangesDocument.RootElement.GetProperty("supplemental").GetProperty("plurals").EnumerateObject())
        {
            var triples = new List<string>();
            foreach (var range in locale.Value.EnumerateObject())
            {
                // pluralRange-start-<category>-end-<category>
                var parts = range.Name.Split('-');
                if (parts.Length != 5 || parts[0] != "pluralRange" || parts[1] != "start" || parts[3] != "end")
                {
                    throw new InvalidDataException($"pluralRanges.json: {locale.Name} has a range named {range.Name}");
                }

                triples.Add($"{parts[2]} {parts[4]} {range.Value.GetString()}");
            }

            ranges.Add(locale.Name, [.. triples.Order(StringComparer.Ordinal)]);
        }

        var rangeTables = ranges.Values.Select(t => string.Join(";", t)).Distinct(StringComparer.Ordinal).ToList();

        var builder = new StringBuilder();
        builder.Append(CultureInfo.InvariantCulture, $$"""
            // Generated from CLDR {{pin.CldrVersion}} (https://github.com/unicode-org/cldr/releases/tag/{{pin.CldrReleaseTag}}) by tools/cldr-dates;
            // do not edit. From {{pin.Package("cldr-core").FileName}} (npm integrity {{pin.Package("cldr-core").Integrity}}): supplemental/plurals.json,
            // ordinals.json and pluralRanges.json, each rule set compiled to a method over the plural operands.
            // Unicode License v3 (CREDITS.txt). The data is CLDR's own: update it from a later release, not entry by entry.

            namespace Jint.Native.Intl.Data;

            internal static partial class PluralRulesData
            {
                internal const string CldrVersion = "{{pin.CldrVersion}}";

                // Each locale CLDR gives cardinal rules, by the rule set Select evaluates.
                private static readonly Dictionary<string, int> CardinalRuleSets = new({{cardinalSets.Count}}, StringComparer.OrdinalIgnoreCase)
                {

            """);
        foreach (var (locale, index) in cardinalSets.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            builder.Append(CultureInfo.InvariantCulture, $"        [\"{locale}\"] = {index},\n");
        }

        builder.Append(CultureInfo.InvariantCulture, $$"""
                };

                // Each locale CLDR gives ordinal rules, by the rule set Select evaluates.
                private static readonly Dictionary<string, int> OrdinalRuleSets = new({{ordinalSets.Count}}, StringComparer.OrdinalIgnoreCase)
                {

            """);
        foreach (var (locale, index) in ordinalSets.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            builder.Append(CultureInfo.InvariantCulture, $"        [\"{locale}\"] = {index},\n");
        }

        builder.Append("""
                };

                // Each rule set's categories, in CLDR's order.
                private static readonly string[][] RuleSetCategories =
                [

            """);
        foreach (var set in sets)
        {
            builder.Append("        [").AppendJoin(", ", set.Select(r => "\"" + r.Category + "\"")).Append("],\n");
        }

        builder.Append("""
                ];

                // Each locale CLDR gives plural ranges, by its table in RangeTables.
                private static readonly Dictionary<string, int> RangeTableOf = new(
            """);
        builder.Append(CultureInfo.InvariantCulture, $"{ranges.Count}, StringComparer.OrdinalIgnoreCase)\n    {{\n");
        foreach (var (locale, triples) in ranges)
        {
            builder.Append(CultureInfo.InvariantCulture, $"        [\"{locale}\"] = {rangeTables.IndexOf(string.Join(";", triples))},\n");
        }

        builder.Append("""
                };

                // Each table's ranges: the start category, the end category and the category of the range, a space between.
                private static readonly string[][] RangeTables =
                [

            """);
        foreach (var table in rangeTables)
        {
            builder.Append("        [").AppendJoin(", ", table.Split(';').Select(t => "\"" + t + "\"")).Append("],\n");
        }

        builder.Append("""
                ];

                private static string Select(int ruleSet, in PluralOperands o)
                {
                    switch (ruleSet)
                    {

            """);
        for (var i = 0; i < sets.Count; i++)
        {
            builder.Append(CultureInfo.InvariantCulture, $"            case {i}:\n");
            foreach (var (category, condition) in sets[i])
            {
                if (category == "other")
                {
                    continue;
                }

                builder.Append(CultureInfo.InvariantCulture, $"                if ({Compile(condition)})\n                {{\n                    return \"{category}\";\n                }}\n\n");
            }

            builder.Append("                return \"other\";\n");
        }

        builder.Append("""
                        default:
                            return "other";
                    }
                }
            }

            """);

        // The raw strings above have the line endings this file was checked out with.
        return builder.ToString().ReplaceLineEndings("\n");
    }

    /// <summary>Each locale's conditions, in <see cref="Categories"/>' order, without the samples after <c>@</c>.</summary>
    private static Dictionary<string, (string Category, string Condition)[]> Read(JsonElement locales)
    {
        var result = new Dictionary<string, (string, string)[]>(StringComparer.Ordinal);
        foreach (var locale in locales.EnumerateObject())
        {
            var rules = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var rule in locale.Value.EnumerateObject())
            {
                const string Prefix = "pluralRule-count-";
                if (!rule.Name.StartsWith(Prefix, StringComparison.Ordinal) || !Categories.Contains(rule.Name[Prefix.Length..]))
                {
                    throw new InvalidDataException($"{locale.Name} has a plural rule named {rule.Name}");
                }

                var text = rule.Value.GetString()!;
                var at = text.IndexOf('@', StringComparison.Ordinal);
                rules.Add(rule.Name[Prefix.Length..], (at < 0 ? text : text[..at]).Trim());
            }

            if (!rules.TryGetValue("other", out var other) || other.Length != 0)
            {
                throw new InvalidDataException($"{locale.Name}'s other is not the empty rule");
            }

            result.Add(locale.Name, Categories.Where(rules.ContainsKey).Select(c => (c, rules[c])).ToArray());
        }

        return result;
    }

    /// <summary>
    /// A condition as a C# expression over <c>o</c>, a <c>PluralOperands</c>: <c>or</c> of <c>and</c> of relations, each
    /// an operand, optionally <c>%</c> a value, then <c>=</c> or <c>!=</c> a list of values and <c>a..b</c> ranges.
    /// </summary>
    private static string Compile(string condition)
    {
        var groups = condition.Split(" or ", StringSplitOptions.None)
            .Select(and => and.Split(" and ", StringSplitOptions.None).Select(Relation).ToList())
            .ToList();
        return string.Join(" || ", groups.Select(g => g.Count > 1 && groups.Count > 1 ? "(" + string.Join(" && ", g) + ")" : string.Join(" && ", g)));

        static string Relation(string relation)
        {
            var negated = relation.Contains("!=", StringComparison.Ordinal);
            var parts = relation.Split(negated ? "!=" : "=", 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2)
            {
                throw new InvalidDataException($"a plural relation without = or !=: {relation}");
            }

            var expression = Operand(parts[0]);
            var alternatives = parts[1].Split(',', StringSplitOptions.TrimEntries).Select(item =>
            {
                var range = item.Split("..", StringSplitOptions.None);
                return range.Length == 2
                    ? $"PluralOperands.InRange({expression}, {Value(range[0])}, {Value(range[1])})"
                    : $"{expression} == {Value(item)}";
            }).ToList();

            var any = alternatives.Count == 1 ? alternatives[0] : "(" + string.Join(" || ", alternatives) + ")";
            return negated ? "!" + (alternatives.Count == 1 ? "(" + any + ")" : any) : any;
        }

        static string Operand(string expression)
        {
            var parts = expression.Split('%', StringSplitOptions.TrimEntries);
            var operand = parts[0] switch
            {
                "n" => "o.N",
                "i" => "o.I",
                "v" => "o.V",
                "w" => "o.W",
                "f" => "o.F",
                "t" => "o.T",
                "c" or "e" => "o.E",
                _ => throw new InvalidDataException($"an unknown plural operand: {expression}"),
            };
            return parts.Length == 2 ? $"{operand} % {Value(parts[1])}" : operand;
        }

        static string Value(string value)
            => long.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
    }
}
