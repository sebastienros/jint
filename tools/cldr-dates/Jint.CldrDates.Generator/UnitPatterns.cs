using System.Text.Json;

namespace Jint.CldrDates.Generator;

/// <summary>
/// Every locale's unit patterns, as the slots of <c>UnitPatterns.bin</c>: cldr-json's resolved <c>units.json</c>, for each
/// unit <c>Intl.NumberFormat</c> formats in each style, the pattern of each plural category and the pattern the unit gives
/// a number "per" it; and for each style the pattern of any other "per" compound.
/// </summary>
internal static class UnitPatternSlots
{
    /// <summary>
    /// The simple units of https://tc39.es/ecma402/#table-sanctioned-single-unit-identifiers, then the "per" compounds of them
    /// CLDR has patterns of their own for, checked in <see cref="ExtractAll"/>.
    /// </summary>
    internal static readonly string[] Units =
    [
        "acre", "bit", "byte", "celsius", "centimeter", "day", "degree", "fahrenheit", "fluid-ounce", "foot", "gallon", "gigabit",
        "gigabyte", "gram", "hectare", "hour", "inch", "kilobit", "kilobyte", "kilogram", "kilometer", "liter", "megabit",
        "megabyte", "meter", "microsecond", "mile", "mile-scandinavian", "milliliter", "millimeter", "millisecond", "minute",
        "month", "nanosecond", "ounce", "percent", "petabyte", "pound", "second", "stone", "terabit", "terabyte", "week", "yard",
        "year",
        "kilometer-per-hour", "liter-per-kilometer", "meter-per-second", "mile-per-gallon", "mile-per-hour",
    ];

    /// <summary>The styles, in ECMA-402's order; CLDR names them the same.</summary>
    internal static readonly string[] Styles = ["long", "short", "narrow"];

    internal static readonly string[] Categories = ["zero", "one", "two", "few", "many", "other"];

    private const string CategoryPrefix = "unitPattern-count-";

    internal static SlotTable ExtractAll(Inputs inputs, List<string> ids)
    {
        var slotNames = new List<string>();
        foreach (var style in Styles)
        {
            foreach (var unit in Units)
            {
                slotNames.AddRange(Categories.Select(category => $"{style}/{unit}/{category}"));
                slotNames.Add($"{style}/{unit}/per");
            }

            slotNames.Add($"{style}/per");
        }

        var values = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            if (!inputs.UnitsFiles.TryGetValue($"package/main/{id}/units.json", out var file))
            {
                throw new InvalidDataException($"cldr-units-full has no units.json for {id}");
            }

            using var document = JsonDocument.Parse(file);
            var units = document.RootElement.GetProperty("main").GetProperty(id).GetProperty("units");
            var slots = new List<string>(slotNames.Count);
            foreach (var style in Styles)
            {
                var byUnit = ByUnit(units.GetProperty(style));
                CheckCompounds(byUnit.Keys);
                foreach (var unit in Units)
                {
                    if (!byUnit.TryGetValue(unit, out var patterns) || !patterns.TryGetProperty(CategoryPrefix + "other", out _))
                    {
                        throw new InvalidDataException($"{id}: units.json has no {style} pattern of {unit} for other");
                    }

                    slots.AddRange(Categories.Select(category => Text(patterns, CategoryPrefix + category)));
                    slots.Add(Text(patterns, "perUnitPattern"));
                }

                slots.Add(byUnit["per"].GetProperty("compoundUnitPattern").GetString()!);
            }

            values.Add(id, [.. slots]);
        }

        return new SlotTable([.. slotNames], values);
    }

    private static string Text(JsonElement patterns, string name) => patterns.TryGetProperty(name, out var text) ? text.GetString()! : "";

    /// <summary>The patterns by CLDR's unit identifier, which cldr-json writes after the unit's type: <c>duration-year</c>.</summary>
    private static Dictionary<string, JsonElement> ByUnit(JsonElement units)
    {
        var byUnit = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var unit in units.EnumerateObject())
        {
            byUnit.Add(unit.Name[(unit.Name.IndexOf('-', StringComparison.Ordinal) + 1)..], unit.Value);
        }

        return byUnit;
    }

    /// <summary>Every "per" compound of two sanctioned units CLDR has must be one of <see cref="Units"/>.</summary>
    private static void CheckCompounds(IEnumerable<string> cldrUnits)
    {
        foreach (var unit in cldrUnits)
        {
            var per = unit.IndexOf("-per-", StringComparison.Ordinal);
            if (per >= 0 && !Units.Contains(unit) && Units.Contains(unit[..per]) && Units.Contains(unit[(per + "-per-".Length)..]))
            {
                throw new InvalidDataException($"CLDR has patterns for {unit}, which UnitPatternSlots.Units does not list; add it there and in UnitPatternData");
            }
        }
    }
}
