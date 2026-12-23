using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace Jint.CldrDates.Generator;

/// <summary>
/// The symbols a number is written with in one locale and one numbering system: CLDR's
/// <c>symbols[@numberSystem]</c> elements, the ones ICU's <c>DecimalFormatSymbols</c> reads.
/// </summary>
internal sealed record SymbolSet(
    string Decimal,
    string Group,
    string PercentSign,
    string PlusSign,
    string MinusSign,
    string CurrencyDecimal,
    string CurrencyGroup);

/// <summary>
/// How many digits each locale wants before the first group separator: <c>numbers.json</c>'s
/// <c>minimumGroupingDigits</c>, which cldr-json resolves through the locale's CLDR parents and ICU's <c>Grouper</c> reads
/// for "auto" grouping. It is the locale's alone, whatever the numbering system.
/// </summary>
internal static class MinimumGroupingDigits
{
    /// <summary>The locales whose number differs from what their parent locale gives, the root giving 1.</summary>
    internal static SortedDictionary<string, int> Entries(Inputs inputs, List<string> ids, ParentLocales parents)
    {
        var problems = new List<string>();
        var resolved = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            if (!inputs.NumbersFiles.TryGetValue($"package/main/{id}/numbers.json", out var file))
            {
                problems.Add($"cldr-numbers-full has no numbers.json for {id}");
                continue;
            }

            using var document = JsonDocument.Parse(file);
            var text = document.RootElement.GetProperty("main").GetProperty(id).GetProperty("numbers").GetProperty("minimumGroupingDigits").GetString();
            if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var digits) || digits < 1)
            {
                problems.Add($"{id}: its minimumGroupingDigits {text} is not a positive number");
            }

            resolved.Add(id, digits);
        }

        if (problems.Count == 0 && resolved[ParentLocales.Root] != 1)
        {
            problems.Add($"the root's minimumGroupingDigits is {resolved[ParentLocales.Root]}, and the runtime's lookup ends with 1");
        }

        if (problems.Count > 0)
        {
            throw new InvalidDataException("the minimum grouping digits are not what the generator reads:\n  " + string.Join("\n  ", problems));
        }

        var entries = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var (id, digits) in resolved)
        {
            if (parents.ParentOf(id) is { } parent && resolved[parent] != digits)
            {
                entries.Add(id, digits);
            }
        }

        return entries;
    }
}

/// <summary>
/// Each locale's number symbols for each numbering system, resolved from CLDR's unresolved XML the way ICU's
/// <c>DecimalFormatSymbols</c> resolves its own data, and checked against cldr-json's resolved <c>numbers.json</c>.
/// </summary>
/// <remarks>
/// <para>
/// ICU looks each symbol up in the numbering system's own <c>symbols</c> through the locale's parents, then in the
/// <c>latn</c> ones the same way, and a monetary separator nobody defines is the ordinary one. The root defines the
/// symbols of <c>latn</c>, <c>arab</c> and <c>arabext</c> and aliases every other system to the locale's <c>latn</c>
/// ones, so <c>en-u-nu-arab</c> writes the root's Arabic separators and <c>de-u-nu-thai</c> German's Latin ones.
/// </para>
/// <para>
/// cldr-json carries a locale's own systems only (its default and native ones), so it cannot say what
/// <c>fr-u-nu-arab</c> writes: French defines Arabic symbols of its own, and ICU uses them. The XML can, and
/// cldr-json is the check: every symbol it carries must be the one resolved here.
/// </para>
/// </remarks>
internal static class NumberSymbols
{
    private const string InheritanceMarker = "↑↑↑";

    private static readonly string[] Keys = ["decimal", "group", "percentSign", "plusSign", "minusSign", "currencyDecimal", "currencyGroup"];

    /// <summary>What every locale resolves, and the entries that reproduce it.</summary>
    internal sealed record Result(
        Dictionary<string, Dictionary<string, SymbolSet>> Resolved,
        SortedDictionary<string, SymbolSet> Entries,
        List<SymbolSet> Sets,
        string[] NumericSystems);

    internal static Result Build(Inputs inputs, List<string> ids, ParentLocales parents)
    {
        var problems = new List<string>();
        var numeric = NumericSystems(inputs);
        var explicitSymbols = ReadXml(inputs, ids, problems);

        // Resolved symbols for every locale and every numeric system, as ICU's DecimalFormatSymbols resolves them.
        var resolved = new Dictionary<string, Dictionary<string, SymbolSet>>(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            var chain = Chain(id, parents);
            var bySystem = new Dictionary<string, SymbolSet>(StringComparer.Ordinal);
            foreach (var system in numeric)
            {
                var values = new string?[Keys.Length];
                for (var k = 0; k < Keys.Length; k++)
                {
                    values[k] = Find(explicitSymbols, chain, system, Keys[k]) ?? Find(explicitSymbols, chain, "latn", Keys[k]);
                }

                for (var k = 0; k < 5; k++)
                {
                    if (values[k] is null)
                    {
                        problems.Add($"{id}: nothing in its chain defines {Keys[k]}, not even for latn");
                        values[k] = "";
                    }
                }

                bySystem[system] = new SymbolSet(values[0]!, values[1]!, values[2]!, values[3]!, values[4]!, values[5] ?? values[0]!, values[6] ?? values[1]!);
            }

            resolved.Add(id, bySystem);
        }

        CheckAgainstJson(inputs, ids, resolved, problems);
        if (problems.Count > 0)
        {
            throw new InvalidDataException("the number symbols are not what the generator reads:\n  " + string.Join("\n  ", problems));
        }

        // Every locale after its parents, so that an entry is stored only where what its parents' entries give differs.
        var entries = new SortedDictionary<string, SymbolSet>(StringComparer.Ordinal);
        foreach (var id in ids.OrderBy(id => Chain(id, parents).Count).ThenBy(id => id, StringComparer.Ordinal))
        {
            foreach (var system in numeric.OrderBy(s => string.Equals(s, "latn", StringComparison.Ordinal) ? 0 : 1).ThenBy(s => s, StringComparer.Ordinal))
            {
                var expected = resolved[id][system];
                if (!Equals(Lookup(entries, parents, id, system), expected))
                {
                    entries.Add(Key(id, system), expected);
                }
            }
        }

        // What the runtime's lookup answers is what ICU resolves, for every locale and every numeric system.
        foreach (var id in ids)
        {
            foreach (var system in numeric)
            {
                if (!Equals(Lookup(entries, parents, id, system), resolved[id][system]))
                {
                    throw new InvalidDataException($"{id}, {system}: the entries do not reproduce the resolved symbols");
                }
            }
        }

        var sets = entries.Values.Distinct().OrderByDescending(s => entries.Values.Count(e => e == s)).ThenBy(s => s.ToString(), StringComparer.Ordinal).ToList();
        return new Result(resolved, entries, sets, numeric);
    }

    /// <summary>
    /// The runtime's lookup, <c>NumberSymbolData.Of</c>: the nearest entry for the system through the locale's parents,
    /// or else the nearest one for <c>latn</c>.
    /// </summary>
    private static SymbolSet? Lookup(SortedDictionary<string, SymbolSet> entries, ParentLocales parents, string id, string system)
    {
        if (!string.Equals(system, "latn", StringComparison.Ordinal))
        {
            for (string? locale = id; locale is not null; locale = parents.ParentOf(locale))
            {
                if (entries.TryGetValue(Key(locale, system), out var symbols))
                {
                    return symbols;
                }
            }
        }

        for (string? locale = id; locale is not null; locale = parents.ParentOf(locale))
        {
            if (entries.TryGetValue(locale, out var symbols))
            {
                return symbols;
            }
        }

        return null;
    }

    /// <summary>The entry's key: the locale for <c>latn</c>, the locale with a <c>-u-nu-</c> extension for any other system.</summary>
    private static string Key(string id, string system)
        => string.Equals(system, "latn", StringComparison.Ordinal) ? id : id + "-u-nu-" + system;

    private static List<string> Chain(string id, ParentLocales parents)
    {
        var chain = new List<string>();
        for (string? locale = id; locale is not null; locale = parents.ParentOf(locale))
        {
            chain.Add(locale);
        }

        return chain;
    }

    private static string? Find(Dictionary<string, Dictionary<string, Dictionary<string, string>>> explicitSymbols, List<string> chain, string system, string key)
    {
        foreach (var locale in chain)
        {
            if (explicitSymbols[locale].TryGetValue(system, out var symbols) && symbols.TryGetValue(key, out var value))
            {
                return value;
            }
        }

        return null;
    }

    private static string[] NumericSystems(Inputs inputs)
    {
        using var systems = inputs.CoreJson("supplemental/numberingSystems.json");
        return systems.RootElement.GetProperty("supplemental").GetProperty("numberingSystems").EnumerateObject()
            .Where(s => s.Value.GetProperty("_type").GetString() == "numeric")
            .Select(s => s.Name)
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>
    /// For each cldr-json locale, the symbols its own XML defines, by numbering system and key. A value counts as
    /// ICU's data build counts it: not an alias, not CLDR's inheritance marker, not an <c>alt</c> variant, and not
    /// <c>draft="unconfirmed"</c> or <c>"provisional"</c>.
    /// </summary>
    private static Dictionary<string, Dictionary<string, Dictionary<string, string>>> ReadXml(Inputs inputs, List<string> ids, List<string> problems)
    {
        var result = new Dictionary<string, Dictionary<string, Dictionary<string, string>>>(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            var bySystem = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            result.Add(id, bySystem);

            var file = string.Equals(id, ParentLocales.Root, StringComparison.Ordinal) ? "root" : id.Replace('-', '_');
            if (!inputs.MainXmlFiles.TryGetValue(file, out var bytes))
            {
                problems.Add($"{id}: cldr-common has no common/main/{file}.xml");
                continue;
            }

            using var stream = new MemoryStream(bytes);
            var document = XDocument.Load(stream);
            foreach (var symbols in document.Root?.Element("numbers")?.Elements("symbols") ?? [])
            {
                if (symbols.Attribute("alt") is not null || symbols.Element("alias") is not null)
                {
                    continue;
                }

                var system = (string?) symbols.Attribute("numberSystem") ?? "latn";
                if (!bySystem.TryGetValue(system, out var values))
                {
                    values = new Dictionary<string, string>(StringComparer.Ordinal);
                    bySystem.Add(system, values);
                }

                foreach (var key in Keys)
                {
                    foreach (var element in symbols.Elements(key))
                    {
                        if (element.Attribute("alt") is null && IsConfirmed(element)
                            && !string.Equals(element.Value, InheritanceMarker, StringComparison.Ordinal))
                        {
                            values[key] = element.Value;
                        }
                    }
                }
            }
        }

        return result;
    }

    private static bool IsConfirmed(XElement element)
    {
        var draft = (string?) element.Attribute("draft");
        return !string.Equals(draft, "unconfirmed", StringComparison.Ordinal) && !string.Equals(draft, "provisional", StringComparison.Ordinal);
    }

    /// <summary>Every <c>symbols-numberSystem-&lt;nu&gt;</c> cldr-json resolved must be the one resolved here.</summary>
    private static void CheckAgainstJson(Inputs inputs, List<string> ids, Dictionary<string, Dictionary<string, SymbolSet>> resolved, List<string> problems)
    {
        foreach (var id in ids)
        {
            if (!inputs.NumbersFiles.TryGetValue($"package/main/{id}/numbers.json", out var file))
            {
                problems.Add($"cldr-numbers-full has no numbers.json for {id}");
                continue;
            }

            using var document = JsonDocument.Parse(file);
            foreach (var property in document.RootElement.GetProperty("main").GetProperty(id).GetProperty("numbers").EnumerateObject())
            {
                const string Prefix = "symbols-numberSystem-";
                if (!property.Name.StartsWith(Prefix, StringComparison.Ordinal))
                {
                    continue;
                }

                var system = property.Name[Prefix.Length..];
                if (!resolved[id].TryGetValue(system, out var ours))
                {
                    problems.Add($"{id}: cldr-json has symbols for {system}, which is not a numeric system");
                    continue;
                }

                string Json(string key, string fallback) => property.Value.TryGetProperty(key, out var value) ? value.GetString()! : fallback;
                var decimalSeparator = Json("decimal", "");
                var group = Json("group", "");
                var theirs = new SymbolSet(decimalSeparator, group, Json("percentSign", ""), Json("plusSign", ""), Json("minusSign", ""),
                    Json("currencyDecimal", decimalSeparator), Json("currencyGroup", group));
                if (theirs != ours)
                {
                    problems.Add($"{id}, {system}: cldr-json resolves {theirs}, the XML {ours}");
                }
            }
        }
    }

    /// <summary>
    /// <c>NumberSymbolData.Data.cs</c>: the distinct symbol sets, the entries that differ from their parent's, and the
    /// minimum grouping digits that do.
    /// </summary>
    internal static string EmitCode(Pin pin, int localeCount, Result result, SortedDictionary<string, int> minimumGroupingDigits)
    {
        var numbers = pin.Package("cldr-numbers-full");
        var names = new Dictionary<SymbolSet, string>();
        for (var i = 0; i < result.Sets.Count; i++)
        {
            names.Add(result.Sets[i], "S" + i.ToString(CultureInfo.InvariantCulture));
        }

        var builder = new StringBuilder();
        builder.Append(CultureInfo.InvariantCulture, $$"""
            // Generated from CLDR {{pin.CldrVersion}} (https://github.com/unicode-org/cldr/releases/tag/{{pin.CldrReleaseTag}}) by tools/cldr-dates;
            // do not edit. From {{pin.CldrCommon.FileName}}'s common/main/*.xml, checked against {{numbers.FileName}}:
            // the decimal, group, percent, plus, minus and monetary separators of each locale's symbols[@numberSystem],
            // resolved as ICU's DecimalFormatSymbols resolves them. Of the {{localeCount}} locales' {{localeCount * result.NumericSystems.Length}} pairs of locale and numeric system,
            // the {{result.Entries.Count}} below differ from what their parent locale gives; a key is the locale for latn and the locale with a
            // -u-nu- extension for any other system. The {{result.Sets.Count}} distinct sets come first, the most used first.
            // Last, the minimumGroupingDigits of {{numbers.FileName}}'s main/<locale>/numbers.json, for the {{minimumGroupingDigits.Count}}
            // locales where it differs from what the parent locale gives, the root giving 1.
            // Unicode License v3 (CREDITS.txt). The data is CLDR's own: update it from a later release, not entry by entry.

            namespace Jint.Native.Intl.Data;

            internal static partial class NumberSymbolData
            {
                internal const string CldrVersion = "{{pin.CldrVersion}}";


            """);
        foreach (var set in result.Sets)
        {
            builder.Append("    private static readonly NumberSymbols ").Append(names[set]).Append(" = new(")
                .Append(Literal(set.Decimal)).Append(", ").Append(Literal(set.Group)).Append(", ")
                .Append(Literal(set.PercentSign)).Append(", ").Append(Literal(set.PlusSign)).Append(", ").Append(Literal(set.MinusSign));
            if (!string.Equals(set.CurrencyDecimal, set.Decimal, StringComparison.Ordinal))
            {
                builder.Append(", currencyDecimal: ").Append(Literal(set.CurrencyDecimal));
            }

            if (!string.Equals(set.CurrencyGroup, set.Group, StringComparison.Ordinal))
            {
                builder.Append(", currencyGroup: ").Append(Literal(set.CurrencyGroup));
            }

            builder.Append(");\n");
        }

        builder.Append(CultureInfo.InvariantCulture, $$"""

                private static readonly Dictionary<string, NumberSymbols> Entries = new({{result.Entries.Count}}, StringComparer.Ordinal)
                {

            """);
        foreach (var (key, set) in result.Entries)
        {
            builder.Append("        [\"").Append(key).Append("\"] = ").Append(names[set]).Append(",\n");
        }

        builder.Append(CultureInfo.InvariantCulture, $$"""
                };

                private static readonly Dictionary<string, int> MinimumGroupingDigits = new({{minimumGroupingDigits.Count}}, StringComparer.Ordinal)
                {

            """);
        foreach (var (locale, digits) in minimumGroupingDigits)
        {
            builder.Append(CultureInfo.InvariantCulture, $"        [\"{locale}\"] = {digits},\n");
        }

        builder.Append("    };\n}\n");

        // The raw strings above have the line endings of this file's checkout, which are CRLF under core.autocrlf.
        return builder.ToString().ReplaceLineEndings("\n");
    }

    /// <summary>A C# string literal, every character outside printable ASCII escaped so the file says which one it is.</summary>
    private static string Literal(string value)
    {
        var builder = new StringBuilder("\"");
        foreach (var c in value)
        {
            if (c is '"' or '\\')
            {
                builder.Append('\\').Append(c);
            }
            else if (c is < ' ' or > '~')
            {
                builder.Append(CultureInfo.InvariantCulture, $"\\u{(int) c:x4}");
            }
            else
            {
                builder.Append(c);
            }
        }

        return builder.Append('"').ToString();
    }
}
