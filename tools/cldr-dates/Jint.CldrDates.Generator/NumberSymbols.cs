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
    string ApproximatelySign,
    string CurrencyDecimal,
    string CurrencyGroup,
    string TimeSeparator,
    string Exponential,
    string Nan,
    string Infinity);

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
/// What is stored of a value every locale has for every numbering system: the entries that differ from what the runtime's
/// lookup, <c>NumberSymbolData.Of</c>, gives without them.
/// </summary>
internal static class SystemEntries
{
    internal static SortedDictionary<string, T> Build<T>(List<string> ids, ParentLocales parents, string[] systems, Dictionary<string, Dictionary<string, T>> resolved)
        where T : class
    {
        // Every locale after its parents, so that an entry is stored only where what its parents' entries give differs.
        var entries = new SortedDictionary<string, T>(StringComparer.Ordinal);
        foreach (var id in ids.OrderBy(id => Chain(id, parents).Count).ThenBy(id => id, StringComparer.Ordinal))
        {
            foreach (var system in systems.OrderBy(s => string.Equals(s, "latn", StringComparison.Ordinal) ? 0 : 1).ThenBy(s => s, StringComparer.Ordinal))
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
            foreach (var system in systems)
            {
                if (!Equals(Lookup(entries, parents, id, system), resolved[id][system]))
                {
                    throw new InvalidDataException($"{id}, {system}: the entries do not reproduce the resolved {typeof(T).Name}");
                }
            }
        }

        return entries;
    }

    /// <summary>
    /// The runtime's lookup: the nearest entry for the system through the locale's parents, or else the nearest one for
    /// <c>latn</c>.
    /// </summary>
    private static T? Lookup<T>(SortedDictionary<string, T> entries, ParentLocales parents, string id, string system)
        where T : class
    {
        if (!string.Equals(system, "latn", StringComparison.Ordinal))
        {
            for (string? locale = id; locale is not null; locale = parents.ParentOf(locale))
            {
                if (entries.TryGetValue(Key(locale, system), out var value))
                {
                    return value;
                }
            }
        }

        for (string? locale = id; locale is not null; locale = parents.ParentOf(locale))
        {
            if (entries.TryGetValue(locale, out var value))
            {
                return value;
            }
        }

        return null;
    }

    /// <summary>The entry's key: the locale for <c>latn</c>, the locale with a <c>-u-nu-</c> extension for any other system.</summary>
    private static string Key(string id, string system)
        => string.Equals(system, "latn", StringComparison.Ordinal) ? id : id + "-u-nu-" + system;

    /// <summary>The locale and its parents, up to the root.</summary>
    internal static List<string> Chain(string id, ParentLocales parents)
    {
        var chain = new List<string>();
        for (string? locale = id; locale is not null; locale = parents.ParentOf(locale))
        {
            chain.Add(locale);
        }

        return chain;
    }

    /// <summary>The nearest value the chain's own XML defines for <paramref name="key"/> in <paramref name="system"/>.</summary>
    internal static string? Find(Dictionary<string, Dictionary<string, Dictionary<string, string>>> explicitValues, List<string> chain, string system, string key)
    {
        foreach (var locale in chain)
        {
            if (explicitValues[locale].TryGetValue(system, out var values) && values.TryGetValue(key, out var value))
            {
                return value;
            }
        }

        return null;
    }
}

/// <summary>
/// How many digits stand in the group before the decimal separator and in each group before that one, in one pattern:
/// 3 and 2 in <c>#,##,##0.###</c>, 3 and 3 in <c>#,##0.###</c>, and 0 and 0 in a pattern without a separator, which groups
/// nothing.
/// </summary>
internal sealed record GroupSizes(int Primary, int Secondary)
{
    /// <summary>The sizes the commas between <paramref name="pattern"/>'s integer digits give.</summary>
    internal static GroupSizes Of(string pattern)
    {
        var digits = pattern.AsSpan(pattern.AsSpan().IndexOfAny("#0"));
        var end = digits.IndexOfAnyExcept("#0,");
        var groups = (end < 0 ? digits : digits[..end]).ToString().Split(',');
        return groups.Length == 1 ? new GroupSizes(0, 0) : new GroupSizes(groups[^1].Length, groups.Length == 2 ? groups[^1].Length : groups[^2].Length);
    }
}

/// <summary>
/// What is read of a locale's number patterns in one numbering system: the group sizes of each, which ICU's <c>Grouper</c>
/// takes from the pattern it writes with, so Marathi groups <c>12,34,567</c> and <c>1,234,567%</c>; where the percent
/// sign (<see cref="PercentPatternOf"/>) and the currency (<see cref="CurrencyPatternOf"/>) stand; and what stands between
/// the ends of a range (<see cref="RangeSeparatorOf"/>).
/// </summary>
internal sealed record NumberPatterns(
    GroupSizes Decimal,
    GroupSizes Percent,
    GroupSizes Currency,
    GroupSizes Accounting,
    string PercentPattern,
    string CurrencyPattern,
    string AccountingPattern,
    string RangeSeparator)
{
    private static readonly string[] Keys = ["decimal", "percent", "standard", "accounting"];

    private const string Range = "range";

    /// <summary>
    /// The entries that give each locale's patterns in each numeric system. ICU's <c>getPatternForStyle</c> looks a pattern up
    /// as its symbols are: the numbering system's own through the locale's parents, then the <c>latn</c> one. The root
    /// defines percent and currency patterns for <c>arab</c>, and so <c>hi-u-nu-arab</c> groups them by threes.
    /// </summary>
    internal static SortedDictionary<string, NumberPatterns> Entries(Inputs inputs, List<string> ids, ParentLocales parents, string[] numericSystems)
    {
        var problems = new List<string>();
        var explicitPatterns = ReadXml(inputs, ids, problems, out var accountingIsStandard);
        var resolved = new Dictionary<string, Dictionary<string, NumberPatterns>>(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            var chain = SystemEntries.Chain(id, parents);
            var bySystem = new Dictionary<string, NumberPatterns>(StringComparer.Ordinal);
            foreach (var system in numericSystems)
            {
                var sizes = new GroupSizes[Keys.Length];
                var affixes = new string[Keys.Length];
                for (var k = 0; k < Keys.Length; k++)
                {
                    var pattern = Resolve(system, Keys[k]) ?? Resolve("latn", Keys[k]);
                    if (pattern is null || !pattern.Contains('0', StringComparison.Ordinal))
                    {
                        problems.Add($"{id}, {system}: its {Keys[k]} pattern is {pattern ?? "not defined"}, which has no digits");
                        pattern = "0";
                    }

                    sizes[k] = GroupSizes.Of(pattern);
                    switch (Keys[k])
                    {
                        case "percent":
                            affixes[k] = PercentPatternOf(pattern);
                            if (affixes[k].Any(c => c is not ('-' or '0' or '%') && !char.IsWhiteSpace(c)) || affixes[k].Split('0', '%').Length != 3)
                            {
                                problems.Add($"{id}, {system}: its percent pattern {pattern} is not the number, its sign, a percent sign and spaces");
                            }

                            break;
                        case "standard" or "accounting":
                            affixes[k] = CurrencyPatternOf(pattern, out var problem);
                            if (problem is not null)
                            {
                                problems.Add($"{id}, {system}: its {Keys[k]} currency pattern {pattern} {problem}");
                            }

                            break;
                    }
                }

                var rangePattern = Resolve(system, Range) ?? Resolve("latn", Range) ?? "";
                var separator = RangeSeparatorOf(rangePattern);
                if (separator is null)
                {
                    problems.Add($"{id}, {system}: its range pattern {rangePattern} is not its two ends and a separator");
                }

                bySystem.Add(system, new NumberPatterns(sizes[0], sizes[1], sizes[2], sizes[3], affixes[1], affixes[2], affixes[3], separator ?? ""));
            }

            resolved.Add(id, bySystem);

            string? Resolve(string system, string key)
                => SystemEntries.Find(explicitPatterns, chain, system, key)
                   ?? (key == "accounting" && accountingIsStandard.Contains(system) ? SystemEntries.Find(explicitPatterns, chain, system, "standard") : null);
        }

        CheckAgainstJson(inputs, ids, resolved, problems);
        if (problems.Count > 0)
        {
            throw new InvalidDataException("the number patterns are not what the generator reads:\n  " + string.Join("\n  ", problems));
        }

        return SystemEntries.Build(ids, parents, numericSystems, resolved);
    }

    /// <summary>
    /// The pattern of a negative percentage with <c>0</c> for its digits: <c>-0%</c> of <c>#,##0%</c>, since
    /// <see href="https://www.unicode.org/reports/tr35/tr35-numbers.html#Number_Patterns">a pattern without a negative
    /// subpattern</see> puts the sign first, and <c>% -0</c> of Anii's <c>% #,##0;% -#,##0</c>. ICU writes any other number
    /// with it too, with a plus or nothing for the sign.
    /// </summary>
    private static string PercentPatternOf(string pattern)
    {
        var subpatterns = Subpatterns(pattern);
        if (subpatterns.Length == 1)
        {
            return "-" + subpatterns[0];
        }

        return string.Equals(subpatterns[1].Replace("-", "", StringComparison.Ordinal), subpatterns[0], StringComparison.Ordinal)
            ? subpatterns[1]
            : throw new InvalidDataException($"the percent pattern {pattern} writes a negative number with more than a sign");
    }

    /// <summary>
    /// The pattern of a currency amount with <c>0</c> for its digits, and its negative subpattern where it has one:
    /// <c>¤0</c> of <c>¤#,##0.00</c>, and <c>¤0;(¤0)</c> of <c>¤#,##0.00;(¤#,##0.00)</c>. The runtime reads <c>¤</c>, <c>0</c>,
    /// <c>-</c> and <c>;</c>, and anything else is text.
    /// </summary>
    internal static string CurrencyPatternOf(string pattern, out string? problem)
    {
        var subpatterns = Subpatterns(pattern);
        problem = null;
        if (subpatterns.Length > 2 || subpatterns.Any(static p => p.Count(static c => c == '0') != 1 || p.Count(static c => c == '¤') != 1))
        {
            problem = "does not write one number and one currency";
        }
        else if (subpatterns.Any(static p => p.Any(static c => c is '\'' or '%' or '‰' or '+' or '*' or '@' or '#' or (>= '1' and <= '9'))))
        {
            problem = "has a character the runtime would write as text";
        }
        else if (subpatterns[0].Contains('-', StringComparison.Ordinal) || (subpatterns.Length == 2 && subpatterns[1].Count(static c => c == '-') > 1))
        {
            problem = "has a sign more than the runtime reads";
        }

        return string.Join(';', subpatterns);
    }

    /// <summary>The text between the ends of a range, of a pattern that has nothing else: <c>–</c> of <c>{0}–{1}</c>.</summary>
    private static string? RangeSeparatorOf(string pattern)
        => pattern.Length > 6 && pattern.StartsWith("{0}", StringComparison.Ordinal) && pattern.EndsWith("{1}", StringComparison.Ordinal) ? pattern[3..^3] : null;

    /// <summary>The positive subpattern and the negative one, if any, with <c>0</c> for the digits.</summary>
    private static string[] Subpatterns(string pattern) => pattern.Split(';').Select(static p =>
    {
        var start = p.AsSpan().IndexOfAny("#0");
        var end = p.AsSpan(start).IndexOfAnyExcept("#0,.");
        return string.Concat(p.AsSpan(0, start), "0", end < 0 ? "" : p.AsSpan(start + end));
    }).ToArray();

    /// <summary>
    /// For each cldr-json locale, the patterns of ordinary length its own XML defines, by numbering system and key, a value
    /// counting as it does for the symbols. <paramref name="accountingIsStandard"/> is the systems whose accounting pattern
    /// the root aliases to the standard one.
    /// </summary>
    private static Dictionary<string, Dictionary<string, Dictionary<string, string>>> ReadXml(Inputs inputs, List<string> ids, List<string> problems, out HashSet<string> accountingIsStandard)
    {
        accountingIsStandard = new HashSet<string>(StringComparer.Ordinal);
        var result = new Dictionary<string, Dictionary<string, Dictionary<string, string>>>(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            var bySystem = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            result.Add(id, bySystem);

            var isRoot = string.Equals(id, ParentLocales.Root, StringComparison.Ordinal);
            var file = isRoot ? "root" : id.Replace('-', '_');
            if (!inputs.MainXmlFiles.TryGetValue(file, out var bytes))
            {
                problems.Add($"{id}: cldr-common has no common/main/{file}.xml");
                continue;
            }

            using var stream = new MemoryStream(bytes);
            var numbers = XDocument.Load(stream).Root?.Element("numbers");
            foreach (var kind in new[] { "decimal", "percent", "currency" })
            {
                foreach (var formats in numbers?.Elements(kind + "Formats") ?? [])
                {
                    var system = (string?) formats.Attribute("numberSystem") ?? "latn";
                    foreach (var format in formats.Elements(kind + "FormatLength").Where(l => l.Attribute("type") is null).Elements(kind + "Format"))
                    {
                        var key = (string?) format.Attribute("type") ?? kind;
                        if (format.Element("alias") is { } alias)
                        {
                            if (!isRoot || key != "accounting" || (string?) alias.Attribute("path") != "../currencyFormat[@type='standard']")
                            {
                                problems.Add($"{id}, {system}: an alias of the {key} pattern the generator does not follow");
                            }

                            accountingIsStandard.Add(system);
                            continue;
                        }

                        foreach (var pattern in format.Elements("pattern").Where(NumberSymbols.Counts))
                        {
                            Add(system, key, pattern.Value);
                        }
                    }
                }
            }

            // a system the root aliases to latn has no pattern here, which is where the lookup ends too
            foreach (var misc in numbers?.Elements("miscPatterns") ?? [])
            {
                foreach (var pattern in misc.Elements("pattern").Where(static p => (string?) p.Attribute("type") == Range && NumberSymbols.Counts(p)))
                {
                    Add((string?) misc.Attribute("numberSystem") ?? "latn", Range, pattern.Value);
                }
            }

            void Add(string system, string key, string pattern)
            {
                if (!bySystem.TryGetValue(system, out var patterns))
                {
                    patterns = new Dictionary<string, string>(StringComparer.Ordinal);
                    bySystem.Add(system, patterns);
                }

                patterns[key] = pattern;
            }
        }

        return result;
    }

    /// <summary>
    /// The sizes of every pattern cldr-json resolved must be the ones resolved here, and so must its currency patterns and its
    /// range separator.
    /// </summary>
    private static void CheckAgainstJson(Inputs inputs, List<string> ids, Dictionary<string, Dictionary<string, NumberPatterns>> resolved, List<string> problems)
    {
        foreach (var id in ids)
        {
            // NumberSymbols reports a locale without a numbers.json
            using var document = JsonDocument.Parse(inputs.NumbersFiles[$"package/main/{id}/numbers.json"]);
            foreach (var property in document.RootElement.GetProperty("main").GetProperty(id).GetProperty("numbers").EnumerateObject())
            {
                const string MiscPatterns = "miscPatterns-numberSystem-";
                if (property.Name.StartsWith(MiscPatterns, StringComparison.Ordinal) && resolved[id].TryGetValue(property.Name[MiscPatterns.Length..], out var own))
                {
                    var range = property.Value.GetProperty(Range).GetString()!;
                    if (RangeSeparatorOf(range) != own.RangeSeparator)
                    {
                        problems.Add($"{id}, {property.Name}: cldr-json's range pattern is {range}, the XML's separator {own.RangeSeparator}");
                    }

                    continue;
                }

                const string Infix = "Formats-numberSystem-";
                var at = property.Name.IndexOf(Infix, StringComparison.Ordinal);
                if (at < 0 || property.Name[..at] is not ("decimal" or "percent" or "currency") || !resolved[id].TryGetValue(property.Name[(at + Infix.Length)..], out var ours))
                {
                    continue;
                }

                switch (property.Name[..at])
                {
                    case "decimal":
                        Check(ours.Decimal, "standard");
                        break;
                    case "percent":
                        Check(ours.Percent, "standard");
                        break;
                    default:
                        Check(ours.Currency, "standard", ours.CurrencyPattern);
                        Check(ours.Accounting, "accounting", ours.AccountingPattern);
                        break;
                }

                void Check(GroupSizes sizes, string key, string? currencyPattern = null)
                {
                    var pattern = property.Value.GetProperty(key).GetString()!;
                    if (GroupSizes.Of(pattern) != sizes || (currencyPattern is not null && CurrencyPatternOf(pattern, out _) != currencyPattern))
                    {
                        problems.Add($"{id}, {property.Name}: cldr-json's {key} pattern is {pattern}, the XML's {currencyPattern} with the sizes {sizes}");
                    }
                }
            }
        }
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
/// The time separator alone is looked up otherwise (<see cref="TimeSeparatorOf"/>).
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

    private const string TimeSeparator = "timeSeparator";

    private static readonly string[] Keys = ["decimal", "group", "percentSign", "plusSign", "minusSign", "currencyDecimal", "currencyGroup", TimeSeparator, "exponential", "nan", "infinity", "approximatelySign"];

    /// <summary>What every locale resolves, and the entries that reproduce it.</summary>
    internal sealed record Result(
        Dictionary<string, Dictionary<string, SymbolSet>> Resolved,
        SortedDictionary<string, SymbolSet> Entries,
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
            var chain = SystemEntries.Chain(id, parents);
            var bySystem = new Dictionary<string, SymbolSet>(StringComparer.Ordinal);
            foreach (var system in numeric)
            {
                var values = new string?[Keys.Length];
                for (var k = 0; k < Keys.Length; k++)
                {
                    values[k] = SystemEntries.Find(explicitSymbols, chain, system, Keys[k]) ?? SystemEntries.Find(explicitSymbols, chain, "latn", Keys[k]);
                }

                for (var k = 0; k < Keys.Length; k++)
                {
                    if (values[k] is null && Keys[k] is not ("currencyDecimal" or "currencyGroup" or TimeSeparator))
                    {
                        problems.Add($"{id}: nothing in its chain defines {Keys[k]}, not even for latn");
                        values[k] = "";
                    }
                }

                bySystem[system] = new SymbolSet(values[0]!, values[1]!, values[2]!, values[3]!, values[4]!, values[11]!, values[5] ?? values[0]!, values[6] ?? values[1]!, TimeSeparatorOf(explicitSymbols, chain, system), values[8]!, values[9]!, values[10]!);
            }

            resolved.Add(id, bySystem);
        }

        CheckAgainstJson(inputs, ids, resolved, problems);
        if (problems.Count > 0)
        {
            throw new InvalidDataException("the number symbols are not what the generator reads:\n  " + string.Join("\n  ", problems));
        }

        var entries = SystemEntries.Build(ids, parents, numeric, resolved);
        return new Result(resolved, entries, numeric);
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
    /// <c>draft="unconfirmed"</c> or <c>"provisional"</c>. A system none of whose symbols counts is left out, and one with
    /// none of <see cref="Keys"/> is there without values.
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
                if (symbols.Attribute("alt") is not null || symbols.Element("alias") is not null || !symbols.Elements().Any(Counts))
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
                    foreach (var element in symbols.Elements(key).Where(Counts))
                    {
                        values[key] = element.Value;
                    }
                }
            }
        }

        return result;
    }

    internal static bool Counts(XElement element)
        => element.Attribute("alt") is null
           && (string?) element.Attribute("draft") is not ("unconfirmed" or "provisional")
           && !string.Equals(element.Value, InheritanceMarker, StringComparison.Ordinal);

    /// <summary>
    /// The time separator of the nearest locale that defines any symbol of the system, or of <c>latn</c> where none does; a
    /// colon if that locale has no time separator. That is where ICU's lookup ends, short of the root's: Urdu defines
    /// <c>arabext</c> symbols without one, so <c>ur-IN</c> writes a colon and <c>en-u-nu-arabext</c> the root's U+066B.
    /// </summary>
    private static string TimeSeparatorOf(Dictionary<string, Dictionary<string, Dictionary<string, string>>> explicitSymbols, List<string> chain, string system)
    {
        var symbols = Nearest(system) ?? Nearest("latn");
        return symbols?.GetValueOrDefault(TimeSeparator) ?? ":";

        Dictionary<string, string>? Nearest(string numberingSystem)
            => chain.Select(locale => explicitSymbols[locale].GetValueOrDefault(numberingSystem)).FirstOrDefault(values => values is not null);
    }

    /// <summary>
    /// Every <c>symbols-numberSystem-&lt;nu&gt;</c> cldr-json resolved must be the one resolved here, but for the time separator,
    /// which cldr-json inherits as it does any other symbol.
    /// </summary>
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
                var theirs = new SymbolSet(decimalSeparator, group, Json("percentSign", ""), Json("plusSign", ""), Json("minusSign", ""), Json("approximatelySign", ""),
                    Json("currencyDecimal", decimalSeparator), Json("currencyGroup", group), ours.TimeSeparator, Json("exponential", ""), Json("nan", ""), Json("infinity", ""));
                if (theirs != ours)
                {
                    problems.Add($"{id}, {system}: cldr-json resolves {theirs}, the XML {ours}");
                }
            }
        }
    }

    /// <summary>
    /// The distinct symbol sets and the entries that differ from their parent's, and the minimum grouping digits and the number
    /// patterns that do: those of English in <c>NumberSymbolData.Data.cs</c>, which <c>Jint</c> has, or those of the other
    /// languages in <c>OtherLanguagesNumberSymbols.cs</c>, which <c>Jint.Localization</c> has.
    /// </summary>
    internal static string EmitCode(
        Pin pin,
        int localeCount,
        Result result,
        SortedDictionary<string, int> allMinimumGroupingDigits,
        SortedDictionary<string, NumberPatterns> allPatterns,
        bool english)
    {
        var numbers = pin.Package("cldr-numbers-full");
        var entries = Rows(result.Entries);
        var minimumGroupingDigits = Rows(allMinimumGroupingDigits);
        var patterns = Rows(allPatterns);
        var names = Names(entries, "S");
        var patternSets = Names(patterns, "P");

        List<KeyValuePair<string, T>> Rows<T>(SortedDictionary<string, T> all)
            => all.Where(row => LanguageFiles.IsEnglish(row.Key.Split('-')[0]) == english).ToList();

        // The distinct values of the rows, the most used first.
        static Dictionary<T, string> Names<T>(List<KeyValuePair<string, T>> rows, string prefix) where T : notnull
            => rows.GroupBy(static row => row.Value).OrderByDescending(static set => set.Count()).ThenBy(static set => set.Key.ToString(), StringComparer.Ordinal)
                .Select((set, i) => (Set: set.Key, Name: prefix + i.ToString(CultureInfo.InvariantCulture)))
                .ToDictionary(static set => set.Set, static set => set.Name);

        var builder = new StringBuilder();
        builder.Append(CultureInfo.InvariantCulture, $$"""
            // Generated from CLDR {{pin.CldrVersion}} (https://github.com/unicode-org/cldr/releases/tag/{{pin.CldrReleaseTag}}) by tools/cldr-dates;
            // do not edit. From {{pin.CldrCommon.FileName}}'s common/main/*.xml, checked against {{numbers.FileName}}:
            // the decimal, group, percent, plus, minus, approximately, monetary, time, exponent, NaN and infinity symbols of each locale's
            // symbols[@numberSystem], resolved as ICU's DecimalFormatSymbols resolves them. Of the {{localeCount}} locales' {{localeCount * result.NumericSystems.Length}} pairs of locale and numeric system,
            // {{result.Entries.Count}} differ from what their parent locale gives, and the {{entries.Count}} below are those of {{(english ? "English and the root" : "the languages other than English")}}; a key is the
            // locale for latn and the locale with a -u-nu- extension for any other system. The {{names.Count}} distinct sets come first, the
            // most used first.
            // Then the minimumGroupingDigits of {{numbers.FileName}}'s main/<locale>/numbers.json, for the {{minimumGroupingDigits.Count}}
            // locales where it differs from what the parent locale gives, the root giving 1.
            // Last, the primary and secondary group sizes of the decimal, percent, currency and accounting patterns, the pattern of a
            // negative percentage, the currency and accounting patterns and the separator of a range where it is no en dash, from the
            // same XML with the same keys and lookup as the symbols: the {{patterns.Count}} pairs that differ, over {{patternSets.Count}} distinct sets.
            // Unicode License v3 (CREDITS.txt). The data is CLDR's own: update it from a later release, not entry by entry.

            {{(english ? "namespace Jint.Native.Intl.Data;" : "using Jint.Native.Intl.Data;\n\nnamespace Jint.Localization;")}}

            internal {{(english ? "sealed partial class NumberSymbolData" : "static class OtherLanguagesNumberSymbols")}}
            {

            """);
        foreach (var (set, name) in names)
        {
            builder.Append("    private static readonly NumberSymbols ").Append(name).Append(" = new(")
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

            if (set.TimeSeparator is not ":")
            {
                builder.Append(", timeSeparator: ").Append(Literal(set.TimeSeparator));
            }

            if (set.Exponential is not "E")
            {
                builder.Append(", exponentSeparator: ").Append(Literal(set.Exponential));
            }

            if (set.Nan is not "NaN")
            {
                builder.Append(", nan: ").Append(Literal(set.Nan));
            }

            if (set.Infinity is not "\u221e")
            {
                builder.Append(", infinity: ").Append(Literal(set.Infinity));
            }

            if (set.ApproximatelySign is not "~")
            {
                builder.Append(", approximatelySign: ").Append(Literal(set.ApproximatelySign));
            }

            builder.Append(");\n");
        }

        builder.Append('\n');
        foreach (var (pattern, name) in patternSets)
        {
            builder.Append("    private static readonly NumberPatterns ").Append(name).Append(" = new(")
                .AppendJoin(", ", new[] { pattern.Decimal, pattern.Percent, pattern.Currency, pattern.Accounting }.Select(s => $"new({s.Primary}, {s.Secondary})"))
                .Append(", ").Append(Literal(pattern.PercentPattern))
                .Append(", new(").Append(Literal(pattern.CurrencyPattern))
                .Append("), new(").Append(Literal(pattern.AccountingPattern)).Append(')');
            if (pattern.RangeSeparator is not "\u2013")
            {
                builder.Append(", RangeSeparator: ").Append(Literal(pattern.RangeSeparator));
            }

            builder.Append(");\n");
        }

        builder.Append(CultureInfo.InvariantCulture, $$"""

                private static readonly Dictionary<string, NumberSymbols> Entries = new({{entries.Count}}, StringComparer.Ordinal)
                {

            """);
        foreach (var (key, set) in entries)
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

        builder.Append(CultureInfo.InvariantCulture, $$"""
                };

                private static readonly Dictionary<string, NumberPatterns> Patterns = new({{patterns.Count}}, StringComparer.Ordinal)
                {

            """);
        foreach (var (key, pattern) in patterns)
        {
            builder.Append("        [\"").Append(key).Append("\"] = ").Append(patternSets[pattern]).Append(",\n");
        }

        builder.Append("    };\n\n    internal static readonly NumberSymbolRows ").Append(english ? "EnglishRows" : "Rows").Append(" = new(Entries, MinimumGroupingDigits, Patterns);\n}\n");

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
