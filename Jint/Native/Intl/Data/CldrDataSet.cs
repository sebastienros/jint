using System.Reflection;
using System.Threading;
using Jint.Runtime;

namespace Jint.Native.Intl.Data;

/// <summary>
/// CLDR's texts as an engine reads them: the resources <c>tools/cldr-dates</c> writes, and what is built from them. There is one
/// with English alone, which is Jint's own, and one that <c>Jint.Localization</c> creates, which adds the other languages to it. An
/// engine uses the one its provider has (<see cref="Options.IntlOptions.LocaleData"/>).
/// </summary>
/// <remarks>
/// A resource is read, and a language in it inflated, the first time it is asked for. Every engine with the same provider shares
/// what was read, and everything here is immutable once published or a concurrent cache.
/// </remarks>
internal sealed class CldrDataSet
{
    /// <summary>
    /// The locale values of English and the root. The other locales are named, because what writes no text knows them
    /// (<see cref="AllLocales"/>).
    /// </summary>
    internal static readonly CldrDataSet English = new(typeof(CldrDataSet).Assembly, "Jint.Native.Intl.Data.English.", static () => NumberSymbolData.EnglishRows, english: null);

    private readonly Assembly _assembly;
    private readonly string _resourcePrefix;
    private HashSet<string>? _allLocales;
    private HashSet<string>? _availableLocales;

    /// <summary>
    /// The data of every language: <see cref="English"/>, and the others from <paramref name="numberSymbols"/> and the resources of
    /// <paramref name="assembly"/> whose names start with <paramref name="resourcePrefix"/>.
    /// </summary>
    internal CldrDataSet(Assembly assembly, string resourcePrefix, Func<NumberSymbolRows> numberSymbols) : this(assembly, resourcePrefix, numberSymbols, English)
    {
    }

    private CldrDataSet(Assembly assembly, string resourcePrefix, Func<NumberSymbolRows> numberSymbols, CldrDataSet? english)
    {
        _assembly = assembly;
        _resourcePrefix = resourcePrefix;
        DateTimePatterns = new DateTimePatternData(() => OpenResource("DateTimePatterns.bin"), english?.DateTimePatterns);
        DateTimeCalendarPatterns = new DateTimeCalendarPatternData(() => OpenResource("DateTimeCalendarPatterns.bin"), DateTimePatterns, english?.DateTimeCalendarPatterns);
        TimeZoneNames = new TimeZoneNameData(() => OpenResource("TimeZoneNames.bin"), DateTimePatterns, english?.TimeZoneNames);
        RelativeTimePatterns = new RelativeTimePatternData(() => OpenResource("RelativeTimePatterns.bin"), DateTimePatterns, english?.RelativeTimePatterns);
        ListPatterns = new ListPatternData(() => OpenResource("ListPatterns.bin"), DateTimePatterns, english?.ListPatterns);
        UnitPatterns = new UnitPatternData(() => OpenResource("UnitPatterns.bin"), DateTimePatterns, english?.UnitPatterns);
        CompactPatterns = new CompactPatternData(() => OpenResource("CompactPatterns.bin"), DateTimePatterns, english?.CompactPatterns);
        CurrencyNames = new CurrencyNameData(() => OpenResource("CurrencyNames.bin"), DateTimePatterns, english?.CurrencyNames);
        DisplayNames = new DisplayNameData(() => OpenResource("DisplayNames.bin"), DateTimePatterns, english?.DisplayNames);
        NumberSymbols = new NumberSymbolData(DateTimePatterns, numberSymbols, english?.NumberSymbols);
        PatternGenerators = new DateTimePatternGenerators(DateTimePatterns, DateTimeCalendarPatterns);
    }

    internal DateTimePatternData DateTimePatterns { get; }

    internal DateTimeCalendarPatternData DateTimeCalendarPatterns { get; }

    internal TimeZoneNameData TimeZoneNames { get; }

    internal RelativeTimePatternData RelativeTimePatterns { get; }

    internal ListPatternData ListPatterns { get; }

    internal UnitPatternData UnitPatterns { get; }

    internal CompactPatternData CompactPatterns { get; }

    internal CurrencyNameData CurrencyNames { get; }

    internal DisplayNameData DisplayNames { get; }

    internal NumberSymbolData NumberSymbols { get; }

    /// <summary>The format matchers over <see cref="DateTimePatterns"/> and <see cref="DateTimeCalendarPatterns"/>.</summary>
    internal DateTimePatternGenerators PatternGenerators { get; }

    /// <summary>
    /// Every locale CLDR names (<see cref="AvailableLocaleData"/>), whether its values are here or not; read-only by convention.
    /// </summary>
    internal HashSet<string> AllLocales
        => Volatile.Read(ref _allLocales) ?? Publish(ref _allLocales, AvailableLocaleData.Build(DateTimePatterns.Locales));

    /// <summary>
    /// The locales whose values are here, which are those a formatter negotiates a tag against; read-only by convention.
    /// </summary>
    internal HashSet<string> AvailableLocales
        => Volatile.Read(ref _availableLocales) ?? Publish(ref _availableLocales, BuildAvailableLocales());

    private HashSet<string> BuildAvailableLocales()
    {
        var available = new HashSet<string>(AllLocales, StringComparer.OrdinalIgnoreCase);
        available.RemoveWhere(locale => !DateTimePatterns.HasValues(locale));
        return available;
    }

    private static HashSet<string> Publish(ref HashSet<string>? field, HashSet<string> built)
        => Interlocked.CompareExchange(ref field, built, null) ?? built;

    private Stream OpenResource(string name)
    {
        // A name from the declaring type's own assembly: trimming and Native AOT keep every manifest resource of an assembly.
        return _assembly.GetManifestResourceStream(_resourcePrefix + name)
               ?? throw new InvalidOperationException($"{_assembly.GetName().Name} has no resource {_resourcePrefix}{name}.");
    }

    /// <summary>
    /// The one error for a resource that is not of the version its reader was generated with. In a host that is a
    /// <c>Jint.Localization</c> of another version than Jint.
    /// </summary>
    /// <param name="description">What the data is: <c>time zone name</c>.</param>
    /// <param name="reader">The class that reads it.</param>
    internal static void ThrowMismatch(string description, string reader)
        => Throw.InvalidOperationException($"The {description} data is not of the version {reader} reads, CLDR {DateTimePatternData.CldrVersion}. Use the same version of the packages Jint and Jint.Localization. In Jint's repository, tools/cldr-dates writes the data and its readers' headers together.");
}
