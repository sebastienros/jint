using System.Text.Json;

namespace Jint.CldrDates.Generator;

/// <summary>
/// Every locale's relative-time patterns, as the slots of <c>RelativeTimePatterns.bin</c>: cldr-json's resolved
/// <c>dateFields.json</c>, for each unit <c>Intl.RelativeTimeFormat</c> formats in each style, the future and past
/// pattern of each plural category and the phrases <c>numeric: "auto"</c> writes for -2 to 2 ("yesterday", "übermorgen").
/// </summary>
internal static class RelativeTimeSlots
{
    internal static readonly string[] Units = ["year", "quarter", "month", "week", "day", "hour", "minute", "second"];

    /// <summary>CLDR's field suffix of each style, in ECMA-402's order: long, short, narrow.</summary>
    internal static readonly string[] Styles = ["", "-short", "-narrow"];

    internal static readonly string[] Categories = ["zero", "one", "two", "few", "many", "other"];

    internal static SlotTable ExtractAll(Inputs inputs, List<string> ids)
    {
        var slotNames = new List<string>();
        foreach (var unit in Units)
        {
            foreach (var style in Styles)
            {
                foreach (var direction in (string[]) ["future", "past"])
                {
                    slotNames.AddRange(Categories.Select(category => $"{unit}{style}/{direction}/{category}"));
                }

                for (var offset = -2; offset <= 2; offset++)
                {
                    slotNames.Add($"{unit}{style}/relative/{offset}");
                }
            }
        }

        var values = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            using var document = JsonDocument.Parse(inputs.DatesFiles[$"package/main/{id}/dateFields.json"]);
            var fields = document.RootElement.GetProperty("main").GetProperty(id).GetProperty("dates").GetProperty("fields");
            var slots = new string[slotNames.Count];
            var slot = 0;
            foreach (var unit in Units)
            {
                foreach (var style in Styles)
                {
                    var hasField = fields.TryGetProperty(unit + style, out var field);
                    foreach (var direction in (string[]) ["future", "past"])
                    {
                        var patterns = default(JsonElement);
                        var hasPatterns = hasField && field.TryGetProperty("relativeTime-type-" + direction, out patterns);
                        foreach (var category in Categories)
                        {
                            slots[slot++] = hasPatterns && patterns.TryGetProperty("relativeTimePattern-count-" + category, out var pattern) ? pattern.GetString()! : "";
                        }
                    }

                    for (var offset = -2; offset <= 2; offset++)
                    {
                        slots[slot++] = hasField && field.TryGetProperty("relative-type-" + offset, out var phrase) ? phrase.GetString()! : "";
                    }
                }
            }

            values.Add(id, slots);
        }

        return new SlotTable([.. slotNames], values);
    }
}
