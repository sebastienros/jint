using System.Text.Json;

namespace Jint.CldrDates.Generator;

/// <summary>
/// Every locale's currencies, as the slots of <c>CurrencyNames.bin</c>: cldr-json's resolved <c>currencies.json</c>, one slot
/// per currency code, after the patterns of <c>numbers.json</c> that put a currency's name beside a number.
/// </summary>
/// <remarks>
/// A currency's slot is its values in the order of <see cref="Fields"/>, separated by line feeds and without the empty ones
/// at the end; it is empty where the locale knows nothing of the currency. What the runtime reads back without a value is
/// left out: a symbol that is the code, a narrow symbol that is the symbol, and a name, that of a plural category or the one
/// without a number, that is other's. A few currencies have no name without a number, and are read back with other's.
/// </remarks>
internal static class CurrencyNameSlots
{
    internal static readonly string[] Categories = ["zero", "one", "two", "few", "many", "other"];

    /// <summary>
    /// cldr-json's keys, the most common first so that most slots are short. The last three are the pattern and separators an
    /// amount of this one currency has: in Germany's English the euro stands before the number and other currencies after it, and
    /// an escudo of Cape Verde has a <c>$</c> for its decimal separator.
    /// </summary>
    private static readonly string[] Fields =
    [
        "symbol", "symbol-alt-narrow", "displayName-count-other", "displayName", "displayName-count-one", "displayName-count-few",
        "displayName-count-many", "displayName-count-two", "displayName-count-zero", "pattern", "decimal", "group",
    ];

    private const char Separator = '\n';

    internal static SlotTable ExtractAll(Inputs inputs, List<string> ids)
    {
        var problems = new List<string>();
        var byLocale = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        var unitPatterns = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            if (!inputs.NumbersFiles.TryGetValue($"package/main/{id}/currencies.json", out var file))
            {
                throw new InvalidDataException($"cldr-numbers-full has no currencies.json for {id}");
            }

            using var document = JsonDocument.Parse(file);
            var byCode = new Dictionary<string, string>(StringComparer.Ordinal);
            byLocale.Add(id, byCode);
            foreach (var currency in document.RootElement.GetProperty("main").GetProperty(id).GetProperty("numbers").GetProperty("currencies").EnumerateObject())
            {
                byCode.Add(currency.Name, Read(currency.Value, currency.Name, $"{id}, {currency.Name}", problems));
            }

            unitPatterns.Add(id, ReadUnitPatterns(inputs, id, problems));
        }

        if (problems.Count > 0)
        {
            throw new InvalidDataException("the currencies are not what the generator reads:\n  " + string.Join("\n  ", problems));
        }

        var codes = byLocale.Values.SelectMany(static v => v.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        return new SlotTable(
            [.. Categories.Select(static c => "unitPattern/" + c), .. codes],
            byLocale.ToDictionary(static l => l.Key, l => (string[]) [.. unitPatterns[l.Key], .. codes.Select(code => l.Value.GetValueOrDefault(code, ""))], StringComparer.Ordinal));
    }

    private static string Read(JsonElement currency, string code, string where, List<string> problems)
    {
        var values = Fields.Select(field => Text(currency, field)).ToArray();
        var other = values[2];
        if (other.Length == 0 && values[3].Length > 0)
        {
            problems.Add($"{where} has a name but none for the category other");
        }

        if (values[0] == code)
        {
            values[0] = "";
        }

        if (values[1] == (values[0].Length == 0 ? code : values[0]))
        {
            values[1] = "";
        }

        for (var i = 0; i < Fields.Length; i++)
        {
            if (i > 2 && values[i] == other)
            {
                values[i] = "";
            }

            if (values[i].Contains(Separator, StringComparison.Ordinal))
            {
                problems.Add($"{where}: its {Fields[i]} has a line feed");
            }
        }

        if (values[9].Length > 0)
        {
            if (GroupSizes.Of(values[9]) != new GroupSizes(3, 3))
            {
                problems.Add($"{where}: its own pattern {values[9]} does not group by threes");
            }

            values[9] = NumberPatterns.CurrencyPatternOf(values[9], out var problem);
            if (problem is not null)
            {
                problems.Add($"{where}: its own pattern {problem}");
            }
        }

        return string.Join(Separator, values).TrimEnd(Separator);
    }

    /// <summary>
    /// The pattern of a number, <c>{0}</c>, and the name of its currency, <c>{1}</c>, by the number's plural category; empty for a
    /// category that has other's. The locale's <c>latn</c> ones, which it has whatever its numbering system.
    /// </summary>
    private static string[] ReadUnitPatterns(Inputs inputs, string id, List<string> problems)
    {
        // MinimumGroupingDigits reports a locale without a numbers.json
        using var document = JsonDocument.Parse(inputs.NumbersFiles[$"package/main/{id}/numbers.json"]);
        var formats = document.RootElement.GetProperty("main").GetProperty(id).GetProperty("numbers").GetProperty("currencyFormats-numberSystem-latn");
        CheckSpacing(formats, id, problems);
        var patterns = Categories.Select(category => Text(formats, "unitPattern-count-" + category)).ToArray();
        foreach (var pattern in patterns)
        {
            if (pattern.Length > 0 && (pattern.Split("{0}").Length != 2 || pattern.Split("{1}").Length != 2))
            {
                problems.Add($"{id}: its currency unit pattern {pattern} is not one number and one name");
            }
        }

        if (patterns[^1].Length == 0)
        {
            problems.Add($"{id} has no currency unit pattern for other");
        }

        return [.. patterns.Select((pattern, i) => i < patterns.Length - 1 && pattern == patterns[^1] ? "" : pattern)];
    }

    /// <summary>
    /// The runtime has CLDR's spacing between a currency and a digit in its code, since every locale's is the root's: a no-break
    /// space unless the currency's character next to the digit is a symbol or a separator.
    /// </summary>
    private static void CheckSpacing(JsonElement formats, string id, List<string> problems)
    {
        foreach (var side in new[] { "beforeCurrency", "afterCurrency" })
        {
            var spacing = formats.GetProperty("currencySpacing").GetProperty(side);
            if (Text(spacing, "currencyMatch") != "[[:^S:]&[:^Z:]]" || Text(spacing, "surroundingMatch") != "[:digit:]" || Text(spacing, "insertBetween") != "\u00a0")
            {
                problems.Add($"{id}: its {side} spacing is {spacing}, which JsNumberFormat does not write");
            }
        }
    }

    private static string Text(JsonElement values, string name) => values.TryGetProperty(name, out var text) ? text.GetString()! : "";
}
