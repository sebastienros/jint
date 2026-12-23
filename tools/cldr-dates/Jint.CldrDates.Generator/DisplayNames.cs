using System.Text.Json;
using System.Text.RegularExpressions;

namespace Jint.CldrDates.Generator;

/// <summary>
/// Every locale's names of languages, regions, scripts, language variants, calendars and date-time fields, as the slots of
/// <c>DisplayNames.bin</c>: what <c>Intl.DisplayNames</c> answers for each type but currency, whose names are
/// <see cref="CurrencyNameSlots"/>'s. They are cldr-json's resolved <c>languages.json</c>, <c>territories.json</c>,
/// <c>scripts.json</c>, <c>variants.json</c>, <c>localeDisplayNames.json</c> and <c>dateFields.json</c>.
/// </summary>
/// <remarks>
/// A slot is named <c>&lt;type&gt;/&lt;code&gt;</c>, with the code as ECMA-402 canonicalizes it, and the slots are in ordinal
/// order. Its value is the name in each form, separated by line feeds, with a form that is the first one left empty and
/// without the empty ones at the end. The forms are long, short and narrow for a field, long and short for a language and a
/// region, those two beside a language's name and then by itself for a script, and one for a calendar and a variant.
/// </remarks>
internal static partial class DisplayNameSlots
{
    private const char Separator = '\n';

    /// <summary>ECMA-402's fields (https://tc39.es/ecma402/#sec-canonicalcodefordisplaynames) and CLDR's name of each.</summary>
    private static readonly (string Code, string Cldr)[] Fields =
    [
        ("era", "era"), ("year", "year"), ("quarter", "quarter"), ("month", "month"), ("weekOfYear", "week"), ("weekday", "weekday"),
        ("day", "day"), ("dayPeriod", "dayperiod"), ("hour", "hour"), ("minute", "minute"), ("second", "second"), ("timeZoneName", "zone"),
    ];

    /// <summary>The calendars CLDR names otherwise than <c>common/bcp47/calendar.xml</c>.</summary>
    private static readonly Dictionary<string, string> Calendars = new(StringComparer.Ordinal)
    {
        ["gregorian"] = "gregory",
        ["ethiopic-amete-alem"] = "ethioaa",
    };

    internal static SlotTable ExtractAll(Inputs inputs, List<string> ids)
    {
        var problems = new List<string>();
        var byLocale = ids.ToDictionary(static id => id, id => Read(inputs, id, problems), StringComparer.Ordinal);
        if (problems.Count > 0)
        {
            throw new InvalidDataException("the display names are not what the generator reads:\n  " + string.Join("\n  ", problems));
        }

        var slotNames = byLocale.Values.SelectMany(static v => v.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        return new SlotTable(
            slotNames,
            byLocale.ToDictionary(static l => l.Key, l => slotNames.Select(name => l.Value.GetValueOrDefault(name, "")).ToArray(), StringComparer.Ordinal));
    }

    private static Dictionary<string, string> Read(Inputs inputs, string id, List<string> problems)
    {
        var slots = new Dictionary<string, string>(StringComparer.Ordinal);

        ReadNames("languages", "language", LanguageCode(), static alt => [alt("short")]);
        ReadNames("territories", "region", RegionCode(), static alt => [alt("short")]);
        ReadNames("scripts", "script", ScriptCode(), static alt => [alt("short"), alt("stand-alone"), alt("short") is { Length: > 0 } name ? name : alt("stand-alone")]);
        ReadNames("variants", "variant", VariantCode(), static _ => []);

        if (DisplayNames(inputs, id, "localeDisplayNames") is { } names)
        {
            var pattern = names.GetProperty("localeDisplayPattern");
            foreach (var (slot, key) in new[] { ("pattern/locale", "localePattern"), ("pattern/separator", "localeSeparator") })
            {
                var text = pattern.GetProperty(key).GetString()!;
                if (text.Split("{0}").Length != 2 || text.Split("{1}").Length != 2)
                {
                    problems.Add($"{id}: its {key} {text} is not one name and one more");
                }

                slots.Add(slot, text);
            }

            if (names.TryGetProperty("types", out var types) && types.TryGetProperty("calendar", out var calendars))
            {
                foreach (var calendar in calendars.EnumerateObject())
                {
                    // "core" names the calendar where the word "calendar" stands beside it already
                    if (calendar.Name != "core" && !calendar.Name.Contains("-alt-", StringComparison.Ordinal))
                    {
                        Add("calendar", Calendars.GetValueOrDefault(calendar.Name, calendar.Name), [calendar.Value.GetString()!]);
                    }
                }
            }
        }
        else
        {
            problems.Add($"cldr-localenames-full has no localeDisplayNames.json for {id}");
        }

        using (var document = JsonDocument.Parse(inputs.DatesFiles[$"package/main/{id}/dateFields.json"]))
        {
            var fields = document.RootElement.GetProperty("main").GetProperty(id).GetProperty("dates").GetProperty("fields");
            foreach (var (code, cldr) in Fields)
            {
                Add("field", code, [FieldName(""), FieldName("-short"), FieldName("-narrow")]);

                string FieldName(string width) => Text(fields.GetProperty(cldr + width), "displayName");
            }
        }

        return slots;

        void ReadNames(string file, string type, Regex code, Func<Func<string, string>, string[]> otherForms)
        {
            // CLDR's smallest locales have no names of a kind, and cldr-json then has no file of it
            if (DisplayNames(inputs, id, file) is not { } all || !all.TryGetProperty(file, out var names))
            {
                return;
            }

            // "menu" splits a name for a list to pick a language from. A short name can be the only one: Arabic's of en-GB is
            foreach (var name in names.EnumerateObject()
                .Where(static n => !n.Name.Contains("-menu-", StringComparison.Ordinal))
                .Select(static n => n.Name.Split("-alt-")[0])
                .Distinct(StringComparer.Ordinal))
            {
                if (!code.IsMatch(name))
                {
                    problems.Add($"{id}: {file}.json names {name}, which is no {type}");
                }

                // CLDR has a variant in upper case, a canonical tag in lower
                Add(type, type == "variant" ? name.ToLowerInvariant() : name, [Text(names, name), .. otherForms(alt => Text(names, $"{name}-alt-{alt}"))]);
            }
        }

        void Add(string type, string code, string[] forms)
        {
            if (forms.Any(static form => form.Contains(Separator, StringComparison.Ordinal)))
            {
                problems.Add($"{id}: its name of the {type} {code} has a line feed");
            }

            slots.Add(type + "/" + code, string.Join(Separator, forms.Select((name, i) => i > 0 && name == forms[0] ? "" : name)).TrimEnd(Separator));
        }
    }

    private static JsonElement? DisplayNames(Inputs inputs, string id, string file)
    {
        if (!inputs.LocaleNameFiles.TryGetValue($"package/main/{id}/{file}.json", out var bytes))
        {
            return null;
        }

        using var document = JsonDocument.Parse(bytes);
        return document.RootElement.GetProperty("main").GetProperty(id).GetProperty("localeDisplayNames").Clone();
    }

    private static string Text(JsonElement values, string name) => values.TryGetProperty(name, out var text) ? text.GetString()! : "";

    [GeneratedRegex("^[a-z]{2,8}(-[A-Z][a-z]{3})?(-([A-Z]{2}|[0-9]{3}))?$", RegexOptions.CultureInvariant)]
    private static partial Regex LanguageCode();

    [GeneratedRegex("^([A-Z]{2}|[0-9]{3})$", RegexOptions.CultureInvariant)]
    private static partial Regex RegionCode();

    [GeneratedRegex("^[A-Z][a-z]{3}$", RegexOptions.CultureInvariant)]
    private static partial Regex ScriptCode();

    [GeneratedRegex("^([0-9][0-9A-Z]{3}|[0-9A-Z]{5,8})$", RegexOptions.CultureInvariant)]
    private static partial Regex VariantCode();
}
