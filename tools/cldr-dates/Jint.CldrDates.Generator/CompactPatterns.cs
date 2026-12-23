using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Jint.CldrDates.Generator;

/// <summary>
/// Every locale's compact number patterns, as the slots of <c>CompactPatterns.bin</c>: cldr-json's resolved
/// <c>numbers.json</c>, for each form <c>Intl.NumberFormat</c> writes compact notation in and each power of ten CLDR
/// abbreviates, the pattern of each plural category.
/// </summary>
/// <remarks>
/// A slot is there only if some locale has a value for it, so CLDR's own range of powers and numbering systems decides the
/// layout, and its name says what it is: <c>&lt;form&gt;/&lt;power of ten&gt;/&lt;category&gt;</c>, with the numbering system
/// after it for the patterns of a system other than <c>latn</c>.
/// </remarks>
internal static class CompactPatternSlots
{
    /// <summary>
    /// The forms and where cldr-json has them. CLDR has no long currency patterns: ICU writes the short ones for
    /// <c>compactDisplay: "long"</c>, and the long decimal ones beside a currency's name.
    /// </summary>
    private static readonly (string Name, string Formats, string Length, string Format)[] Forms =
    [
        ("short", "decimalFormats", "short", "decimalFormat"),
        ("long", "decimalFormats", "long", "decimalFormat"),
        ("currency", "currencyFormats", "short", "standard"),
    ];

    /// <summary>CLDR's explicit pattern for exactly 1, then its plural categories.</summary>
    private static readonly string[] Categories = ["1", "zero", "one", "two", "few", "many", "other"];

    private const string Latin = "latn";

    /// <summary>The least power of ten a compact pattern is for: a thousand.</summary>
    private const int FirstMagnitude = 3;

    internal static SlotTable ExtractAll(Inputs inputs, List<string> ids)
    {
        var problems = new List<string>();
        var byLocale = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            if (!inputs.NumbersFiles.TryGetValue($"package/main/{id}/numbers.json", out var file))
            {
                throw new InvalidDataException($"cldr-numbers-full has no numbers.json for {id}");
            }

            using var document = JsonDocument.Parse(file);
            var numbers = document.RootElement.GetProperty("main").GetProperty(id).GetProperty("numbers");
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            byLocale.Add(id, values);
            foreach (var form in Forms)
            {
                var latin = Read(numbers, id, form, Latin, problems) ?? throw new InvalidDataException($"{id}: numbers.json has no compact {form.Name} patterns");
                Add(latin, "");

                // A system without patterns of its own, or with the Latin ones again, writes the Latin ones, as in ICU.
                var prefix = form.Formats + "-numberSystem-";
                foreach (var system in numbers.EnumerateObject().Where(p => p.Name.StartsWith(prefix, StringComparison.Ordinal)).Select(p => p.Name[prefix.Length..]))
                {
                    if (system != Latin && Read(numbers, id, form, system, problems) is { } own && !own.SequenceEqual(latin))
                    {
                        Add(own, "/" + system);
                    }
                }
            }

            void Add(SortedDictionary<string, string> patterns, string suffix)
            {
                foreach (var (name, pattern) in patterns)
                {
                    values.Add(name + suffix, pattern);
                }
            }
        }

        if (problems.Count > 0)
        {
            throw new InvalidDataException("the compact patterns are not what the generator reads:\n  " + string.Join("\n  ", problems));
        }

        var slotNames = byLocale.Values.SelectMany(static v => v.Keys).Distinct(StringComparer.Ordinal).OrderBy(static name => name, StringComparer.Ordinal).ToArray();
        return new SlotTable(slotNames, byLocale.ToDictionary(static l => l.Key, l => slotNames.Select(name => l.Value.GetValueOrDefault(name, "")).ToArray(), StringComparer.Ordinal));
    }

    /// <summary>
    /// The locale's patterns of one form in one numbering system by slot name, null if it has none. What the runtime reads
    /// back without them is left out: a category whose pattern is other's, and a power whose pattern is <c>0</c>, CLDR's way
    /// to say that the locale writes the number out. Venetian's thousand is <c>0</c> for one and <c>0 mila</c> for other, and
    /// that <c>0</c> is kept.
    /// </summary>
    private static SortedDictionary<string, string>? Read(JsonElement numbers, string id, (string Name, string Formats, string Length, string Format) form, string system, List<string> problems)
    {
        if (!numbers.TryGetProperty($"{form.Formats}-numberSystem-{system}", out var formats)
            || !formats.TryGetProperty(form.Length, out var length)
            || !length.TryGetProperty(form.Format, out var patterns))
        {
            return null;
        }

        var byMagnitude = new SortedDictionary<int, Dictionary<string, string>>();
        foreach (var entry in patterns.EnumerateObject())
        {
            // 1000-count-one, or 1000-count-one-alt-alphaNextToNumber, whose space the currency spacing gives as well
            var key = entry.Name.Split('-');
            if (key.Length > 3 && key[3] == "alt")
            {
                continue;
            }

            var magnitude = key[0].Length - 1;
            if (key.Length != 3 || key[1] != "count" || key[0] != "1".PadRight(magnitude + 1, '0') || !Categories.Contains(key[2]))
            {
                problems.Add($"{id}, {system}: {form.Name} has the key {entry.Name}");
                continue;
            }

            if (!byMagnitude.TryGetValue(magnitude, out var byCategory))
            {
                byCategory = new Dictionary<string, string>(StringComparer.Ordinal);
                byMagnitude.Add(magnitude, byCategory);
            }

            byCategory.Add(key[2], Normalize(entry.Value.GetString()!, form.Name == "currency", out var problem));
            if (problem is not null)
            {
                problems.Add($"{id}, {system}: {form.Name} {entry.Name} is {entry.Value.GetString()}, which {problem}");
            }
        }

        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var expected = FirstMagnitude;
        foreach (var (magnitude, byCategory) in byMagnitude)
        {
            var where = $"{id}, {system}: {form.Name} at 10^{magnitude}";
            if (magnitude != expected++)
            {
                problems.Add($"{where} does not follow the power before it");
            }

            var other = byCategory.GetValueOrDefault("other", "");
            var digits = Digits(other);
            if (digits is 0 || digits > magnitude + 1)
            {
                problems.Add($"{where} has no pattern for other that says how many digits are written");
            }

            // The runtime scales by other's digits before it knows the category, so every pattern with digits has as many.
            if (byCategory.Values.Any(p => Digits(p) != 0 && Digits(p) != digits) || (other == "0" && byCategory.Values.Any(static p => p != "0")))
            {
                problems.Add($"{where} scales by the plural category: {string.Join(", ", byCategory)}");
            }

            if (other == "0")
            {
                if (magnitude == byMagnitude.Keys.Last())
                {
                    problems.Add($"{where}, its largest, is written out");
                }

                continue;
            }

            foreach (var (category, pattern) in byCategory)
            {
                if (category == "other" || pattern != other)
                {
                    result.Add(string.Create(CultureInfo.InvariantCulture, $"{form.Name}/{magnitude:00}/{category}"), pattern);
                }
            }
        }

        return result;
    }

    private static int Digits(string pattern) => pattern.Count(static c => c == '0');

    /// <summary>
    /// The pattern without its quotes, a character being text wherever it is not one of the three the runtime reads: the
    /// zeros where the number stands, <c>¤</c> where the currency does, and the first <c>-</c> before the number, where its
    /// sign does if that is not in front of it all. Only Swahili's have one, from <c>elfu 0;elfu -0</c>: the sign's place is
    /// all a negative subpattern may add, and ICU writes a plus there too.
    /// </summary>
    private static string Normalize(string pattern, bool isCurrency, out string? problem)
    {
        problem = null;
        var subpatterns = new List<StringBuilder> { new() };
        var quoted = false;
        foreach (var c in pattern)
        {
            if (c == '\'')
            {
                quoted = !quoted;
            }
            else if (c == ';' && !quoted)
            {
                subpatterns.Add(new StringBuilder());
            }
            else
            {
                if (quoted ? c is '0' or '¤' or '-' : c is '#' or ',' or '.' or '%' or '‰' or '+' or '*' or '@' or (>= '1' and <= '9'))
                {
                    problem = $"has a {c} that would be read as something else";
                }

                subpatterns[^1].Append(c);
            }
        }

        var positive = subpatterns[0].ToString();
        var start = positive.IndexOf('0', StringComparison.Ordinal);
        var beforeNumber = start < 0 ? positive : positive[..start];
        if (positive.TrimEnd('0').Length != 0 && positive.Contains('¤', StringComparison.Ordinal) != isCurrency)
        {
            problem = isCurrency ? "has no currency" : "has a currency";
        }

        if (beforeNumber.Contains('-', StringComparison.Ordinal) || (start >= 0 && positive[start..].Trim('0').Contains('0', StringComparison.Ordinal)))
        {
            problem = "has a sign or two numbers";
        }

        if (subpatterns.Count == 1)
        {
            return positive;
        }

        var negative = subpatterns[1].ToString();
        var sign = negative.IndexOf('-', StringComparison.Ordinal);
        if (subpatterns.Count > 2 || sign < 0 || sign > start || negative.Remove(sign, 1) != positive)
        {
            problem = "writes a negative number with more than a sign";
        }

        // a sign in front of it all is where any pattern has it
        return sign == 0 ? positive : negative;
    }
}
