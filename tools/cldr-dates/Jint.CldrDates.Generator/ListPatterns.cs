using System.Text.Json;

namespace Jint.CldrDates.Generator;

/// <summary>
/// Every locale's list patterns, as the slots of <c>ListPatterns.bin</c>: cldr-misc-full's resolved <c>listPatterns.json</c>,
/// for each type <c>Intl.ListFormat</c> formats in each style, the start, middle, end and two-element patterns.
/// </summary>
internal static class ListPatternSlots
{
    /// <summary>CLDR's name of each ECMA-402 type, in ECMA-402's order: conjunction, disjunction, unit.</summary>
    internal static readonly string[] Types = ["standard", "or", "unit"];

    /// <summary>CLDR's suffix of each style, in ECMA-402's order: long, short, narrow.</summary>
    internal static readonly string[] Styles = ["", "-short", "-narrow"];

    /// <summary>CLDR's name of each pattern, in the order ECMA-402's templates list them: start, middle, end, pair.</summary>
    internal static readonly string[] Parts = ["start", "middle", "end", "2"];

    internal static SlotTable ExtractAll(Inputs inputs, List<string> ids)
    {
        var slotNames = new List<string>();
        foreach (var type in Types)
        {
            foreach (var style in Styles)
            {
                slotNames.AddRange(Parts.Select(part => $"{type}{style}/{part}"));
            }
        }

        var problems = new List<string>();
        var values = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            if (!inputs.MiscFiles.TryGetValue($"package/main/{id}/listPatterns.json", out var file))
            {
                problems.Add($"cldr-misc-full has no listPatterns.json for {id}");
                continue;
            }

            using var document = JsonDocument.Parse(file);
            var patterns = document.RootElement.GetProperty("main").GetProperty(id).GetProperty("listPatterns");
            var slots = new string[slotNames.Count];
            var slot = 0;
            foreach (var type in Types)
            {
                foreach (var style in Styles)
                {
                    var hasSet = patterns.TryGetProperty($"listPattern-type-{type}{style}", out var set);
                    foreach (var part in Parts)
                    {
                        var pattern = hasSet && set.TryGetProperty(part, out var value) ? value.GetString() ?? "" : "";
                        if (!IsPattern(pattern))
                        {
                            problems.Add($"{id} listPattern-type-{type}{style}/{part} is {JsonSerializer.Serialize(pattern)}, not a pattern with {{0}} before {{1}}, each once");
                        }

                        slots[slot++] = pattern;
                    }
                }
            }

            values.Add(id, slots);
        }

        if (problems.Count > 0)
        {
            throw new InvalidDataException("list patterns:\n  " + string.Join("\n  ", problems));
        }

        return new SlotTable([.. slotNames], values);
    }

    /// <summary>
    /// Whether <paramref name="pattern"/> places <c>{0}</c> and then <c>{1}</c>, each once, with no other brace: what the
    /// formatter composes.
    /// </summary>
    private static bool IsPattern(string pattern)
    {
        var first = pattern.IndexOf("{0}", StringComparison.Ordinal);
        var second = pattern.IndexOf("{1}", StringComparison.Ordinal);
        return first >= 0
               && second > first
               && pattern.Count(c => c is '{' or '}') == 4;
    }
}
