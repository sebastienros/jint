using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Jint.CldrDates.Generator;

// Regenerates DateTimePatterns.bin, DateTimeCalendarPatterns.bin, TimeZoneNames.bin, RelativeTimePatterns.bin,
// ListPatterns.bin, UnitPatterns.bin, CompactPatterns.bin, CurrencyNames.bin and DisplayNames.bin, each once with English in
// Jint/Native/Intl/Data/English and once with the other languages in Jint.Localization/Data, their headers, and
// MetaZoneData.Data.cs, DefaultNumberingSystemData.Data.cs, PluralRulesData.Data.cs, NumberSymbolData.Data.cs (with English;
// Jint.Localization/Data/OtherLanguagesNumberSymbols.cs has the other languages),
// AvailableLocaleData.Data.cs and LocaleAliasData.Data.cs from the CLDR release pinned in tools/cldr-dates/pin.json. See
// tools/cldr-dates/README.md. The build never runs this.

string? cacheDirectory = null;
string? repository = null;
var check = false;
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--cache" when i + 1 < args.Length:
            cacheDirectory = args[++i];
            break;
        case "--repository" when i + 1 < args.Length:
            repository = args[++i];
            break;
        case "--check":
            check = true;
            break;
        default:
            Console.Error.WriteLine("usage: Jint.CldrDates.Generator [--cache <directory>] [--repository <directory>] [--check]");
            return 2;
    }
}

repository ??= FindRepository(Directory.GetCurrentDirectory());
cacheDirectory ??= Path.Combine(Path.GetTempPath(), "jint-cldr-dates");
var toolDirectory = Path.Combine(repository, "tools", "cldr-dates");
var dataDirectory = Path.Combine(repository, "Jint", "Native", "Intl", "Data");
var englishDirectory = Path.Combine(dataDirectory, "English");
var packageDirectory = Path.Combine(repository, "Jint.Localization", "Data");
var codePath = Path.Combine(dataDirectory, "DateTimePatternData.Data.cs");
var calendarCodePath = Path.Combine(dataDirectory, "DateTimeCalendarPatternData.Data.cs");
var zoneNameCodePath = Path.Combine(dataDirectory, "TimeZoneNameData.Data.cs");
var relativeTimeCodePath = Path.Combine(dataDirectory, "RelativeTimePatternData.Data.cs");
var listCodePath = Path.Combine(dataDirectory, "ListPatternData.Data.cs");
var unitCodePath = Path.Combine(dataDirectory, "UnitPatternData.Data.cs");
var compactCodePath = Path.Combine(dataDirectory, "CompactPatternData.Data.cs");
var currencyCodePath = Path.Combine(dataDirectory, "CurrencyNameData.Data.cs");
var displayNameCodePath = Path.Combine(dataDirectory, "DisplayNameData.Data.cs");
var metaZoneCodePath = Path.Combine(dataDirectory, "MetaZoneData.Data.cs");
var numberingCodePath = Path.Combine(dataDirectory, "DefaultNumberingSystemData.Data.cs");
var pluralCodePath = Path.Combine(dataDirectory, "PluralRulesData.Data.cs");
var symbolsCodePath = Path.Combine(dataDirectory, "NumberSymbolData.Data.cs");
var otherSymbolsCodePath = Path.Combine(packageDirectory, "OtherLanguagesNumberSymbols.cs");
var availableCodePath = Path.Combine(dataDirectory, "AvailableLocaleData.Data.cs");
var aliasCodePath = Path.Combine(dataDirectory, "LocaleAliasData.Data.cs");

var pin = Pin.Load(Path.Combine(toolDirectory, "pin.json"));
Console.WriteLine($"CLDR {pin.CldrVersion} ({pin.CldrReleaseTag}) via cldr-json {pin.CldrJsonVersion}; inputs cached in {cacheDirectory}");
var inputs = await Inputs.LoadAsync(pin, cacheDirectory).ConfigureAwait(false);
var ids = CldrExtraction.LocaleIds(inputs);
var parents = ParentLocales.Read(inputs, ids);
var locales = CldrExtraction.ExtractAll(inputs, ids);
IntervalResolution.Resolve(locales, parents);
Console.WriteLine($"  {locales.Count} locales, {SlotLayout.Names.Length} slots each, {locales.Sum(l => l.Formats.Count)} availableFormats entries kept, {locales.Sum(l => l.Intervals.Count)} interval patterns");

var result = LanguageFiles.Write(
    holds => PatternFile.Write(pin.CldrVersion, locales, parents, holds),
    files => PatternFile.VerifyRoundTrip(files, locales));
Console.WriteLine("  round trip: every locale decodes to what was written");
PrintStatistics(result.OtherLanguages);
PrintEnglish("DateTimePatterns.bin", result.English);

var code = EmitCode(pin, locales.Count, result);

var calendars = CalendarExtraction.ExtractAll(inputs, ids, parents);
Console.WriteLine($"  {calendars.Count} other calendars: {string.Join(", ", calendars.Select(c => c.Spec.CldrName))}");
var calendarResult = LanguageFiles.Write(
    holds => CalendarPatternFile.Write(pin.CldrVersion, calendars, parents, holds),
    files => CalendarPatternFile.VerifyRoundTrip(files, calendars, parents));
Console.WriteLine("  calendar round trip: every locale of every calendar decodes to what was written");
PrintCalendarStatistics(calendarResult.OtherLanguages);
PrintEnglish("DateTimeCalendarPatterns.bin", calendarResult.English);
var calendarCode = EmitCalendarCode(pin, locales.Count, calendars, calendarResult);

ZoneTable zoneTable;
using (var englishTerritories = System.Text.Json.JsonDocument.Parse(inputs.LocaleNameFiles["package/main/en/territories.json"]))
{
    var territoryCodes = englishTerritories.RootElement.GetProperty("main").GetProperty("en").GetProperty("localeDisplayNames").GetProperty("territories")
        .EnumerateObject().Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
    zoneTable = ZoneTable.Read(inputs, territoryCodes);
}

var zoneNames = TimeZoneNameSlots.ExtractAll(inputs, ids, zoneTable);
var zoneNameResult = WriteSlots("JTZN", zoneNames);
Console.WriteLine($"  time zone names: {zoneTable.Zones.Count} zones, {zoneNames.SlotNames.Length} slots; round trip: every locale decodes to what was written");
PrintSlotStatistics("TimeZoneNames.bin", zoneNameResult.OtherLanguages);
PrintEnglish("TimeZoneNames.bin", zoneNameResult.English);
var zoneNameCode = EmitSlotHeaderCode(
    pin,
    "TimeZoneNameData",
    "TimeZoneNames.bin",
    [
        $"{pin.Package("cldr-dates-full").FileName} (timeZoneNames.json), npm integrity {pin.Package("cldr-dates-full").Integrity}",
        $"{pin.Package("cldr-localenames-full").FileName} (territories.json), npm integrity {pin.Package("cldr-localenames-full").Integrity}",
    ],
    "the offset and region formats and each metazone's and each named zone's long and short names, and English's exemplar cities and countries a zone's generic location names. Which zones and countries are named is MetaZoneData.Data.cs's.",
    locales.Count,
    zoneNames,
    zoneNameResult);

var relativeTimes = RelativeTimeSlots.ExtractAll(inputs, ids);
var relativeTimeResult = WriteSlots("JRTP", relativeTimes);
Console.WriteLine($"  relative time patterns: {relativeTimes.SlotNames.Length} slots; round trip: every locale decodes to what was written");
PrintSlotStatistics("RelativeTimePatterns.bin", relativeTimeResult.OtherLanguages);
PrintEnglish("RelativeTimePatterns.bin", relativeTimeResult.English);
var relativeTimeCode = EmitSlotHeaderCode(
    pin,
    "RelativeTimePatternData",
    "RelativeTimePatterns.bin",
    [$"{pin.Package("cldr-dates-full").FileName} (dateFields.json), npm integrity {pin.Package("cldr-dates-full").Integrity}"],
    "each unit's future and past pattern of each plural category in each style, and the phrases numeric: \"auto\" writes for -2 to 2.",
    locales.Count,
    relativeTimes,
    relativeTimeResult);

var lists = ListPatternSlots.ExtractAll(inputs, ids);
var listResult = WriteSlots("JLPT", lists);
Console.WriteLine($"  list patterns: {lists.SlotNames.Length} slots; round trip: every locale decodes to what was written");
PrintSlotStatistics("ListPatterns.bin", listResult.OtherLanguages);
PrintEnglish("ListPatterns.bin", listResult.English);
var listCode = EmitSlotHeaderCode(
    pin,
    "ListPatternData",
    "ListPatterns.bin",
    [$"{pin.Package("cldr-misc-full").FileName} (listPatterns.json), npm integrity {pin.Package("cldr-misc-full").Integrity}"],
    "the start, middle, end and two-element patterns of each type (standard, or, unit) in each style.",
    locales.Count,
    lists,
    listResult);

var units = UnitPatternSlots.ExtractAll(inputs, ids);
var unitResult = WriteSlots("JUPT", units);
Console.WriteLine($"  unit patterns: {units.SlotNames.Length} slots; round trip: every locale decodes to what was written");
PrintSlotStatistics("UnitPatterns.bin", unitResult.OtherLanguages);
PrintEnglish("UnitPatterns.bin", unitResult.English);
var unitCode = EmitSlotHeaderCode(
    pin,
    "UnitPatternData",
    "UnitPatterns.bin",
    [$"{pin.Package("cldr-units-full").FileName} (units.json), npm integrity {pin.Package("cldr-units-full").Integrity}"],
    "for each style, each sanctioned unit's pattern of each plural category and its pattern for a number per unit, and the pattern of any other compound of two units.",
    locales.Count,
    units,
    unitResult);

var compacts = CompactPatternSlots.ExtractAll(inputs, ids);
var compactResult = WriteSlots("JCPT", compacts);
Console.WriteLine($"  compact patterns: {compacts.SlotNames.Length} slots; round trip: every locale decodes to what was written");
PrintSlotStatistics("CompactPatterns.bin", compactResult.OtherLanguages);
PrintEnglish("CompactPatterns.bin", compactResult.English);
var compactCode = EmitSlotHeaderCode(
    pin,
    "CompactPatternData",
    "CompactPatterns.bin",
    [$"{pin.Package("cldr-numbers-full").FileName} (numbers.json), npm integrity {pin.Package("cldr-numbers-full").Integrity}"],
    "the short and long decimal and the short currency pattern of each power of ten and plural category, those of a numbering system other than latn only where they differ from latn's.",
    locales.Count,
    compacts,
    compactResult);

var currencies = CurrencyNameSlots.ExtractAll(inputs, ids);
var currencyResult = WriteSlots("JCUR", currencies);
Console.WriteLine($"  currency names: {currencies.SlotNames.Length} slots; round trip: every locale decodes to what was written");
PrintSlotStatistics("CurrencyNames.bin", currencyResult.OtherLanguages);
PrintEnglish("CurrencyNames.bin", currencyResult.English);
var currencyCode = EmitSlotHeaderCode(
    pin,
    "CurrencyNameData",
    "CurrencyNames.bin",
    [$"{pin.Package("cldr-numbers-full").FileName} (currencies.json, numbers.json), npm integrity {pin.Package("cldr-numbers-full").Integrity}"],
    "the pattern of a number and a currency's name for each plural category, and each currency's symbol, narrow symbol, name alone and for each plural category, and own pattern and separators.",
    locales.Count,
    currencies,
    currencyResult);

var displayNames = DisplayNameSlots.ExtractAll(inputs, ids);
var displayNameResult = WriteSlots("JDSP", displayNames);
Console.WriteLine($"  display names: {displayNames.SlotNames.Length} slots; round trip: every locale decodes to what was written");
PrintSlotStatistics("DisplayNames.bin", displayNameResult.OtherLanguages);
PrintEnglish("DisplayNames.bin", displayNameResult.English);
var displayNameCode = EmitSlotHeaderCode(
    pin,
    "DisplayNameData",
    "DisplayNames.bin",
    [
        $"{pin.Package("cldr-localenames-full").FileName} (languages.json, territories.json, scripts.json, variants.json, localeDisplayNames.json), npm integrity {pin.Package("cldr-localenames-full").Integrity}",
        $"{pin.Package("cldr-dates-full").FileName} (dateFields.json), npm integrity {pin.Package("cldr-dates-full").Integrity}",
    ],
    "the long and short names of languages, regions and scripts, the names of language variants and calendars, the long, short and narrow names of the date-time fields, and the patterns that put a language's script, region and variants after its name.",
    locales.Count,
    displayNames,
    displayNameResult);

var metaZoneCode = zoneTable.EmitCode(pin);

var numberingSystems = LocaleNumberingSystems.Read(inputs, ids);
Console.WriteLine($"  numbering systems: {numberingSystems.Defaults.Count} of {ids.Count} locales default to one that is not latn, {numberingSystems.Natives.Count} have a native one that is not");
var numberingCode = numberingSystems.EmitCode(pin, ids.Count);
var pluralCode = PluralRules.EmitCode(pin, inputs);

var numberSymbols = NumberSymbols.Build(inputs, ids, parents);
Console.WriteLine($"  number symbols: {numberSymbols.Entries.Count} entries over {numberSymbols.Entries.Values.Distinct().Count()} distinct sets give all {ids.Count} locales in all {numberSymbols.NumericSystems.Length} numeric systems");
var minimumGroupingDigits = MinimumGroupingDigits.Entries(inputs, ids, parents);
Console.WriteLine($"  minimum grouping digits: {minimumGroupingDigits.Count} locales differ from their parent");
var numberPatterns = NumberPatterns.Entries(inputs, ids, parents, numberSymbols.NumericSystems);
Console.WriteLine($"  number patterns: {numberPatterns.Count} entries give every pattern of all {ids.Count} locales in all {numberSymbols.NumericSystems.Length} numeric systems");
var symbolsCode = NumberSymbols.EmitCode(pin, ids.Count, numberSymbols, minimumGroupingDigits, numberPatterns, english: true);
var otherSymbolsCode = NumberSymbols.EmitCode(pin, ids.Count, numberSymbols, minimumGroupingDigits, numberPatterns, english: false);

var defaultContent = DefaultContentLocales.Read(inputs, ids);
Console.WriteLine($"  default content: {defaultContent.Count} locales cldr-json leaves out, each under a locale it carries");
var availableCode = DefaultContentLocales.EmitCode(pin, defaultContent);

var aliases = LocaleAliases.Read(inputs);
Console.WriteLine($"  aliases: {aliases.Languages.Count} language aliases, {aliases.Rules.Count} rules of more fields, {aliases.Territories.Count} territory aliases; {aliases.Dropped.Count} types no valid tag matches ({string.Join(", ", aliases.Dropped)})");
var aliasCode = LocaleAliases.EmitCode(pin, aliases);

var failed = false;
foreach (var (name, path, files, text) in new[]
         {
             ("DateTimePatterns.bin", codePath, result, code),
             ("DateTimeCalendarPatterns.bin", calendarCodePath, calendarResult, calendarCode),
             ("TimeZoneNames.bin", zoneNameCodePath, zoneNameResult, zoneNameCode),
             ("RelativeTimePatterns.bin", relativeTimeCodePath, relativeTimeResult, relativeTimeCode),
             ("ListPatterns.bin", listCodePath, listResult, listCode),
             ("UnitPatterns.bin", unitCodePath, unitResult, unitCode),
             ("CompactPatterns.bin", compactCodePath, compactResult, compactCode),
             ("CurrencyNames.bin", currencyCodePath, currencyResult, currencyCode),
             ("DisplayNames.bin", displayNameCodePath, displayNameResult, displayNameCode),
         })
{
    var committed = File.Exists(path) ? File.ReadAllText(path) : "";
    var sameHeader = true;
    foreach (var (bytesPath, constant, file) in new[]
             {
                 (Path.Combine(englishDirectory, name), "EnglishPayloadSha256", files.English),
                 (Path.Combine(packageDirectory, name), "OtherLanguagesPayloadSha256", files.OtherLanguages),
             })
    {
        var match = Regex.Match(committed, $" {constant} = \"([0-9a-f]{{64}})\"", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        var sameContent = match.Success && string.Equals(match.Groups[1].Value, file.PayloadSha256, StringComparison.Ordinal);
        sameHeader &= sameContent;
        var resource = Path.GetRelativePath(repository, bytesPath).Replace('\\', '/');
        if (check)
        {
            if (!sameContent)
            {
                Console.Error.WriteLine($"--check: {resource}'s regenerated content (payload SHA-256 {file.PayloadSha256}) differs from the committed one ({(match.Success ? match.Groups[1].Value : "none")})");
                failed = true;
                continue;
            }

            var sameBytes = File.Exists(bytesPath) && File.ReadAllBytes(bytesPath).AsSpan().SequenceEqual(file.Bytes);
            Console.WriteLine(sameBytes
                ? $"--check: {resource} is identical to the committed resource, byte for byte"
                : $"--check: {resource} has the same content as the committed resource; the deflate output differs, which a different runtime's zlib can cause");
        }
        else if (sameContent)
        {
            // Rewriting it would change nothing but, under another runtime's zlib, the deflated bytes.
            Console.WriteLine($"  {resource}: the content is the committed one; left as it is");
        }
        else
        {
            await File.WriteAllBytesAsync(bytesPath, file.Bytes).ConfigureAwait(false);
            Console.WriteLine($"  wrote {bytesPath}");
        }
    }

    if (!check && !sameHeader)
    {
        await File.WriteAllTextAsync(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)).ConfigureAwait(false);
        Console.WriteLine($"  wrote {path}");
    }
}

failed |= !await WriteCodeAsync(metaZoneCodePath, metaZoneCode, check).ConfigureAwait(false);
failed |= !await WriteCodeAsync(numberingCodePath, numberingCode, check).ConfigureAwait(false);
failed |= !await WriteCodeAsync(pluralCodePath, pluralCode, check).ConfigureAwait(false);
failed |= !await WriteCodeAsync(symbolsCodePath, symbolsCode, check).ConfigureAwait(false);
failed |= !await WriteCodeAsync(otherSymbolsCodePath, otherSymbolsCode, check).ConfigureAwait(false);
failed |= !await WriteCodeAsync(availableCodePath, availableCode, check).ConfigureAwait(false);
failed |= !await WriteCodeAsync(aliasCodePath, aliasCode, check).ConfigureAwait(false);

return failed ? 1 : 0;

LanguageFiles WriteSlots(string magic, SlotTable data) => LanguageFiles.Write(
    holds => SlotFile.Write(magic, pin.CldrVersion, data, parents, holds),
    files => SlotFile.VerifyRoundTrip(files, magic, data, parents));

// A generated file that is code alone is compared as text, so a checkout's line endings are not a difference. Answers
// whether the committed file is, or now is, what the pinned data generates.
static async Task<bool> WriteCodeAsync(string path, string code, bool check)
{
    var name = Path.GetFileName(path);
    var committed = File.Exists(path) ? File.ReadAllText(path).ReplaceLineEndings("\n") : "";
    if (string.Equals(committed, code, StringComparison.Ordinal))
    {
        Console.WriteLine(check ? $"--check: {name} is what the pinned data generates" : $"  {name}: the content is the committed one; left as it is");
        return true;
    }

    if (check)
    {
        Console.Error.WriteLine($"--check: {name} differs from what the pinned data generates");
        return false;
    }

    await File.WriteAllTextAsync(path, code, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)).ConfigureAwait(false);
    Console.WriteLine($"  wrote {path}");
    return true;
}

static string FindRepository(string start)
{
    for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
    {
        if (File.Exists(Path.Combine(directory.FullName, "Jint.slnx")))
        {
            return directory.FullName;
        }
    }

    throw new InvalidOperationException("Run this from inside the Jint repository, or pass --repository.");
}

static string EmitCode(Pin pin, int localeCount, LanguageFiles result)
{
    var dates = pin.Package("cldr-dates-full");
    var core = pin.Package("cldr-core");
    var invariant = CultureInfo.InvariantCulture;
    var builder = new StringBuilder();
    builder.Append(invariant, $$"""
        // Generated from CLDR {{pin.CldrVersion}} (https://github.com/unicode-org/cldr/releases/tag/{{pin.CldrReleaseTag}}) by tools/cldr-dates;
        // do not edit. The locale data is cldr-json {{pin.CldrJsonVersion}}'s, which resolves each locale's inheritance itself:
        //   {{dates.FileName}}, npm integrity {{dates.Integrity}}
        //   {{core.FileName}}, npm integrity {{core.Integrity}}
        // and the parent locales are {{pin.SupplementalData.Path}} at {{pin.CldrReleaseTag}}, SHA-256 {{pin.SupplementalData.Sha256}}.
        // DateTimePatterns.bin carries, for each of the {{localeCount}} locales cldr-json has, the Gregorian calendar's availableFormats
        // (without the skeletons with a quarter or week field and the -count- and -alt- variants), dateTimeFormats and their atTime
        // variants, dateFormats, timeFormats, appendItems with the field display names they use, the month, weekday, era,
        // am/pm and flexible day-period names, the intervalFormats with their fallback, and the day period rules of
        // cldr-core's supplemental/dayPeriods.json as ICU looks them up for the locale. Every locale but the root stores only
        // what differs from its CLDR parent, and the records are deflated one block per language ({{result.English.Blocks.Count}} blocks).
        // tools/cldr-dates/README.md describes the layout.
        {{EmitFiles("DateTimePatterns.bin", result)}}
        // Unicode License v3 (CREDITS.txt). The data is CLDR's own: update it from a later release, not entry by entry.

        namespace Jint.Native.Intl.Data;

        internal sealed partial class DateTimePatternData
        {
            internal const string CldrVersion = "{{pin.CldrVersion}}";
            internal const int LocaleCount = {{localeCount}};
            internal const int SlotCount = {{SlotLayout.Names.Length}};

            /// <summary>
            /// The SHA-256 of the inflated index followed by every inflated block in order, which does not depend on the
            /// deflate encoder that wrote the resource. This is the one with English, in Jint.
            /// </summary>
            internal const string EnglishPayloadSha256 = "{{result.English.PayloadSha256}}";

            /// <summary>
            /// The same for the resource with the other languages, in Jint.Localization.
            /// </summary>
            internal const string OtherLanguagesPayloadSha256 = "{{result.OtherLanguages.PayloadSha256}}";
        }

        """);
    return builder.ToString().ReplaceLineEndings("\n");
}

static string EmitCalendarCode(Pin pin, int localeCount, List<CalendarData> calendars, LanguageFiles result)
{
    var dates = pin.Package("cldr-dates-full");
    var invariant = CultureInfo.InvariantCulture;
    var packages = new StringBuilder();
    foreach (var name in calendars.Select(c => c.Spec.Package).Distinct(StringComparer.Ordinal))
    {
        var package = pin.Package(name);
        packages.Append(invariant, $"//   {package.FileName}, npm integrity {package.Integrity}").Append('\n');
    }

    var builder = new StringBuilder();
    builder.Append(invariant, $$"""
        // Generated from CLDR {{pin.CldrVersion}} (https://github.com/unicode-org/cldr/releases/tag/{{pin.CldrReleaseTag}}) by tools/cldr-dates;
        // do not edit. The calendar data is cldr-json {{pin.CldrJsonVersion}}'s, which resolves each locale's inheritance itself:
        {{packages.ToString().TrimEnd('\n')}}
        // and the generic calendar's availableFormats, from {{dates.FileName}}, which DateTimePatternData.Data.cs pins.
        // DateTimeCalendarPatterns.bin carries, for each of the {{localeCount}} locales and each of {{calendars.Count}} calendars
        // ({{string.Join(", ", calendars.Select(c => c.Spec.CldrName))}}),
        // the calendar's availableFormats, dateFormats, the time formats and atTime patterns ICU reads for it, appendItems, the
        // month names of a calendar with months of its own, the era names, the leap-month patterns, year names and day numerals
        // of the Chinese and Dangi calendars, and the intervalFormats with their fallback. Every locale but the root stores
        // only what differs from its CLDR parent's, in DateTimePatterns.bin's language blocks ({{result.English.Blocks.Count}}). tools/cldr-dates/README.md describes
        // the layout.
        {{EmitFiles("DateTimeCalendarPatterns.bin", result)}}
        // Unicode License v3 (CREDITS.txt). The data is CLDR's own: update it from a later release, not entry by entry.

        namespace Jint.Native.Intl.Data;

        internal sealed partial class DateTimeCalendarPatternData
        {
            internal const string CldrVersion = "{{pin.CldrVersion}}";
            internal const int LocaleCount = {{localeCount}};
            internal const int CalendarCount = {{calendars.Count}};

            /// <summary>
            /// The SHA-256 of the inflated index followed by every inflated block in order, which does not depend on the
            /// deflate encoder that wrote the resource. This is the one with English, in Jint.
            /// </summary>
            internal const string EnglishPayloadSha256 = "{{result.English.PayloadSha256}}";

            /// <summary>
            /// The same for the resource with the other languages, in Jint.Localization.
            /// </summary>
            internal const string OtherLanguagesPayloadSha256 = "{{result.OtherLanguages.PayloadSha256}}";
        }

        """);
    return builder.ToString().ReplaceLineEndings("\n");
}

// The two files of a resource, their sizes and hashes, as comment lines of its header.
static string EmitFiles(string name, LanguageFiles files)
{
    return Describe($"Jint/Native/Intl/Data/English/{name}, English and the root", files.English) + "\n"
        + Describe($"Jint.Localization/Data/{name}, the other languages", files.OtherLanguages);

    static string Describe(string file, PatternFileResult result) => string.Create(CultureInfo.InvariantCulture, $"""
        //   {file}: {result.Bytes.Length} bytes, SHA-256 {Inputs.Sha256(result.Bytes)}
        //   inflated content: {result.IndexRawLength + result.Blocks.Sum(b => b.RawLength)} bytes, SHA-256 {result.PayloadSha256}
        """).ReplaceLineEndings("\n");
}

static void PrintEnglish(string resourceName, PatternFileResult result)
    => Console.WriteLine($"  {resourceName} with English: {result.Bytes.Length:N0} bytes, index {result.IndexCompressedLength:N0}, en {result.Blocks.Single(b => b.Language == "en").CompressedLength:N0}, root {result.Blocks.Single(b => b.Language == ParentLocales.Root).CompressedLength:N0}");

static void PrintCalendarStatistics(PatternFileResult result)
{
    var payload = result.Blocks.Sum(b => b.RawLength);
    Console.WriteLine($"DateTimeCalendarPatterns.bin: {result.Bytes.Length:N0} bytes");
    Console.WriteLine($"  index: {result.IndexRawLength:N0} bytes inflated, {result.IndexCompressedLength:N0} deflated");
    Console.WriteLine($"  {result.Blocks.Count} language blocks: {payload:N0} bytes inflated, {result.Blocks.Sum(b => b.CompressedLength):N0} deflated");
    foreach (var language in new[] { "de", "ja" })
    {
        var block = result.Blocks.Single(b => b.Language == language);
        Console.WriteLine($"  {language}: {block.Locales.Count} locales, {block.RawLength:N0} bytes inflated, {block.CompressedLength:N0} deflated");
    }

    foreach (var block in result.Blocks.OrderByDescending(b => b.RawLength).Take(5))
    {
        Console.WriteLine($"  largest: {block.Language} {block.RawLength:N0} / {block.CompressedLength:N0} ({block.Locales.Count} locales)");
    }
}

// The header of a resource of slots per locale (SlotFile): where it came from, what it holds and the hashes that tie the two.
static string EmitSlotHeaderCode(Pin pin, string className, string resourceName, string[] inputs, string contents, int localeCount, SlotTable slots, LanguageFiles result)
{
    var builder = new StringBuilder();
    builder.Append(CultureInfo.InvariantCulture, $$"""
        // Generated from CLDR {{pin.CldrVersion}} (https://github.com/unicode-org/cldr/releases/tag/{{pin.CldrReleaseTag}}) by tools/cldr-dates;
        // do not edit. The data is cldr-json {{pin.CldrJsonVersion}}'s, which resolves each locale's inheritance itself:
        {{string.Join("\n", inputs.Select(i => "//   " + i))}}
        {{Wrap($"{resourceName} carries, for each of the {localeCount} locales cldr-json has, {slots.SlotNames.Length} slots: {contents}")}}
        // Every locale but the root stores only what differs from its CLDR parent, in DateTimePatterns.bin's language blocks
        // ({{result.English.Blocks.Count}}). tools/cldr-dates/README.md describes the layout.
        {{EmitFiles(resourceName, result)}}
        // Unicode License v3 (CREDITS.txt). The data is CLDR's own: update it from a later release, not entry by entry.

        namespace Jint.Native.Intl.Data;

        internal sealed partial class {{className}}
        {
            internal const string CldrVersion = "{{pin.CldrVersion}}";
            internal const int LocaleCount = {{localeCount}};
            internal const int SlotCount = {{slots.SlotNames.Length}};

            /// <summary>
            /// The SHA-256 of the inflated index followed by every inflated block in order, which does not depend on the
            /// deflate encoder that wrote the resource. This is the one with English, in Jint.
            /// </summary>
            internal const string EnglishPayloadSha256 = "{{result.English.PayloadSha256}}";

            /// <summary>
            /// The same for the resource with the other languages, in Jint.Localization.
            /// </summary>
            internal const string OtherLanguagesPayloadSha256 = "{{result.OtherLanguages.PayloadSha256}}";
        }

        """);
    return builder.ToString().ReplaceLineEndings("\n");
}

// A comment's text in lines of at most 120 characters, each a "// " line.
static string Wrap(string text)
{
    var lines = new List<string>();
    var line = new StringBuilder("//");
    foreach (var word in text.Split(' '))
    {
        if (line.Length + 1 + word.Length > 120)
        {
            lines.Add(line.ToString());
            line.Clear().Append("//");
        }

        line.Append(' ').Append(word);
    }

    lines.Add(line.ToString());
    return string.Join("\n", lines);
}

static void PrintSlotStatistics(string resourceName, PatternFileResult result)
{
    var payload = result.Blocks.Sum(b => b.RawLength);
    Console.WriteLine($"{resourceName}: {result.Bytes.Length:N0} bytes");
    Console.WriteLine($"  index: {result.IndexRawLength:N0} bytes inflated, {result.IndexCompressedLength:N0} deflated");
    Console.WriteLine($"  {result.Blocks.Count} language blocks: {payload:N0} bytes inflated, {result.Blocks.Sum(b => b.CompressedLength):N0} deflated");
    foreach (var block in result.Blocks.OrderByDescending(b => b.CompressedLength).Take(5))
    {
        Console.WriteLine($"  largest: {block.Language} {block.RawLength:N0} / {block.CompressedLength:N0} ({block.Locales.Count} locales)");
    }
}

static void PrintStatistics(PatternFileResult result)
{
    var payload = result.Blocks.Sum(b => b.RawLength);
    Console.WriteLine($"DateTimePatterns.bin: {result.Bytes.Length:N0} bytes");
    Console.WriteLine($"  index: {result.IndexRawLength:N0} bytes inflated, {result.IndexCompressedLength:N0} deflated; {result.ParentCount} parent entries differ from truncation");
    Console.WriteLine($"  {result.Blocks.Count} language blocks: {payload:N0} bytes inflated, {result.Blocks.Sum(b => b.CompressedLength):N0} deflated");
    foreach (var language in new[] { "de", "ja" })
    {
        var block = result.Blocks.Single(b => b.Language == language);
        Console.WriteLine($"  {language}: {block.Locales.Count} locales, {block.RawLength:N0} bytes inflated, {block.CompressedLength:N0} deflated");
    }

    foreach (var block in result.Blocks.OrderByDescending(b => b.RawLength).Take(5))
    {
        Console.WriteLine($"  largest: {block.Language} {block.RawLength:N0} / {block.CompressedLength:N0} ({block.Locales.Count} locales)");
    }
}
