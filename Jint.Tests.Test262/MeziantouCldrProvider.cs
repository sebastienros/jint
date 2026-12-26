#nullable enable

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Jint.Native.Intl;
using Meziantou.Framework.Globalization;

namespace Jint.Tests.Test262;

/// <summary>
/// CLDR data for the languages .NET does not cover, from the Meziantou.Framework.Globalization packages (Lists, RelativeTime,
/// Units and Locales; .NET 10 or later). It fills the lists, the relative times, the units and the digits a locale writes with.
/// <see cref="DefaultCldrProvider"/> answers everything else, and every locale the packages have no data for.
/// </summary>
/// <remarks>
/// The packages format, Jint asks for patterns: each pattern here is a formatted text with <c>{0}</c> in the place of its number.
/// </remarks>
public sealed class MeziantouCldrProvider : ICldrProvider
{
    public static readonly MeziantouCldrProvider Instance = new();

    private static readonly ICldrProvider Fallback = DefaultCldrProvider.Instance;

    // Numbers that together have every plural category of every language. 1.5 is the "many" of Czech and the "other" of Polish,
    // a million the "many" of French.
    private static readonly decimal[] SampleNumbers = [.. Enumerable.Range(0, 101), 1.5m, 1_000_000m];

    // Keyed on the packages' formatters, which are shared and which they keep a limited number of. A dictionary keyed on the
    // locale would grow with every tag a script invents.
    private static readonly ConditionalWeakTable<UnitFormatter, UnitPatterns> Units = new();
    private static readonly ConditionalWeakTable<RelativeTimeFormatter, ConcurrentDictionary<RelativeTimeUnit, RelativeTimePatterns>> RelativeTimes = new();

    private MeziantouCldrProvider()
    {
    }

    public ListPatterns? GetListPatterns(string locale, string type, string style)
    {
        var formatter = ListFormatter.Get(DataLocale(locale), Parse<ListType>(type), Parse<ListStyle>(style));
        if (!HasData(formatter.Locale))
        {
            return Fallback.GetListPatterns(locale, type, style);
        }

        // Hebrew letters, because Hebrew writes a hyphen between its "and" and an item in another script
        var two = TextAround(formatter.FormatToParts("א", "ב"));
        var four = TextAround(formatter.FormatToParts("א", "ב", "ג", "ד"));
        return new ListPatterns
        {
            Two = $"{two[0]}{{0}}{two[1]}{{1}}{two[2]}",
            Start = $"{four[0]}{{0}}{four[1]}{{1}}",
            Middle = $"{{0}}{four[2]}{{1}}",
            End = $"{{0}}{four[3]}{{1}}{four[4]}",
        };

        // What stands before, between and after the items
        static string[] TextAround(IReadOnlyList<ListPart> parts)
        {
            var text = new List<string> { "" };
            foreach (var part in parts)
            {
                if (part.Kind == ListPartKind.Element)
                {
                    text.Add("");
                }
                else
                {
                    text[^1] += part.Value;
                }
            }

            return text.ToArray();
        }
    }

    public RelativeTimePatterns? GetRelativeTimePatterns(string locale, string unit, string style)
    {
        var formatter = RelativeTimeFormatter.Get(DataLocale(locale), Parse<RelativeTimeStyle>(style));
        if (!HasData(formatter.Locale))
        {
            return Fallback.GetRelativeTimePatterns(locale, unit, style);
        }

        return RelativeTimes.GetOrCreateValue(formatter).GetOrAdd(Parse<RelativeTimeUnit>(unit), static (unit, formatter) =>
        {
            var future = PatternsByCategory(formatter.Locale, number => formatter.Format((double) number, unit));
            // The past of zero is that of negative zero
            var past = PatternsByCategory(formatter.Locale, number => formatter.Format(-(double) number, unit));
            return new RelativeTimePatterns { FuturePatterns = future, PastPatterns = past };
        }, formatter);
    }

    public string? GetRelativeTimeSpecialPhrase(string locale, string unit, int value, bool past, string style)
    {
        var dataLocale = DataLocale(locale);
        var formatter = RelativeTimeFormatter.Get(dataLocale, Parse<RelativeTimeStyle>(style), RelativeTimeNumeric.Auto);
        if (!HasData(formatter.Locale))
        {
            return Fallback.GetRelativeTimeSpecialPhrase(locale, unit, value, past, style);
        }

        // Where the locale has no phrase, both write the number
        var number = past ? -Math.Abs((double) value) : value;
        var timeUnit = Parse<RelativeTimeUnit>(unit);
        var phrase = formatter.Format(number, timeUnit);
        var numeric = RelativeTimeFormatter.Get(dataLocale, formatter.Style, RelativeTimeNumeric.Always).Format(number, timeUnit);
        return phrase == numeric ? null : phrase;
    }

    public UnitPatterns? GetUnitPatterns(string locale, string unit, string style)
    {
        // SupportedUnits has the simple units only. The formatter also takes two of them as "kilometer-per-hour".
        if (!unit.Split("-per-").All(UnitFormatter.SupportedUnits.Contains))
        {
            return Fallback.GetUnitPatterns(locale, unit, style);
        }

        var formatter = UnitFormatter.Get(DataLocale(locale), unit, Parse<UnitDisplay>(style));
        if (!HasData(formatter.Locale))
        {
            return Fallback.GetUnitPatterns(locale, unit, style);
        }

        return Units.GetValue(formatter, static formatter =>
        {
            var patterns = PatternsByCategory(formatter.Locale, formatter.Format);
            return new UnitPatterns
            {
                DisplayName = formatter.Unit,
                Zero = patterns.GetValueOrDefault("zero"),
                One = patterns.GetValueOrDefault("one"),
                Two = patterns.GetValueOrDefault("two"),
                Few = patterns.GetValueOrDefault("few"),
                Many = patterns.GetValueOrDefault("many"),
                Other = patterns["other"],
            };
        });
    }

    // The whole tag, unlike the other members: its -u-nu- names the digits
    public string? GetDefaultNumberingSystem(string locale)
        => Locale.TryGet(locale, out var parsed) ? parsed.NumberingSystem : Fallback.GetDefaultNumberingSystem(locale);

    /// <summary>The tag to ask the packages for: without the extensions of <paramref name="locale"/>, and with ASCII digits.</summary>
    private static string DataLocale(string locale)
    {
        if (!Locale.TryGet(locale, out var parsed))
        {
            return "und";
        }

        // Version 1.0.0 has the data of Norwegian Bokmål under "no" only
        var name = parsed.Language == "nb" ? "no" + parsed.BaseName[2..] : parsed.BaseName;
        return name + "-u-nu-latn";
    }

    // Without data for a locale, a formatter takes the root's, which is no language's
    private static bool HasData(string formatterLocale) => formatterLocale != "und";

    private static T Parse<T>(string value) where T : struct, Enum => Enum.Parse<T>(value, ignoreCase: true);

    /// <summary>One pattern for each plural category of the locale, "one": "{0} day" and "other": "{0} days".</summary>
    private static Dictionary<string, string> PatternsByCategory(string locale, Func<decimal, string> format)
    {
        var rules = PluralRules.Get(locale);
        return rules.Categories.ToDictionary(
            category => category.ToString().ToLowerInvariant(),
            category => ToPattern(format(SampleNumbers.First(number => rules.Select(number) == category))));
    }

    private static string ToPattern(string text)
    {
        // Some forms stand for their number: Arabic has "يومان" for two days. Their pattern has no {0}.
        var first = text.AsSpan().IndexOfAnyInRange('0', '9');
        var last = text.AsSpan().LastIndexOfAnyInRange('0', '9');
        return first < 0 ? text : $"{text[..first]}{{0}}{text[(last + 1)..]}";
    }

    // The packages have no data for the rest, or Jint does not ask a provider for it

    public string? GetNumberingSystemDigits(string numberingSystem) => Fallback.GetNumberingSystemDigits(numberingSystem);

    public CompactPatterns? GetCompactPatterns(string locale, string style) => Fallback.GetCompactPatterns(locale, style);

    public CurrencyData? GetCurrencyData(string locale, string currencyCode) => Fallback.GetCurrencyData(locale, currencyCode);

    public string? GetCurrencyDisplayName(string locale, string code) => Fallback.GetCurrencyDisplayName(locale, code);

    public DateTimePatterns? GetDateTimePatterns(string locale, string? dateStyle, string? timeStyle) => Fallback.GetDateTimePatterns(locale, dateStyle, timeStyle);

    public string[]? GetMonthNames(string locale, string style, string? calendar) => Fallback.GetMonthNames(locale, style, calendar);

    public string[]? GetWeekdayNames(string locale, string style) => Fallback.GetWeekdayNames(locale, style);

    public string[]? GetDayPeriods(string locale, string style, string? calendar) => Fallback.GetDayPeriods(locale, style, calendar);

    public string[]? GetEraNames(string locale, string style, string? calendar) => Fallback.GetEraNames(locale, style, calendar);

    public string? GetLikelySubtags(string locale) => Fallback.GetLikelySubtags(locale);

    public WeekInfo? GetWeekInfo(string locale) => Fallback.GetWeekInfo(locale);

    public string SelectPluralCategory(string locale, double value, string type) => Fallback.SelectPluralCategory(locale, value, type);

    public IReadOnlyCollection<string> GetSupportedCalendars() => Fallback.GetSupportedCalendars();

    public IReadOnlyCollection<string> GetSupportedCollations() => Fallback.GetSupportedCollations();

    public IReadOnlyCollection<string> GetSupportedCurrencies() => Fallback.GetSupportedCurrencies();

    public IReadOnlyCollection<string> GetSupportedNumberingSystems() => Fallback.GetSupportedNumberingSystems();

    public IReadOnlyCollection<string> GetSupportedTimeZones() => Fallback.GetSupportedTimeZones();

    public IReadOnlyCollection<string> GetSupportedUnits() => Fallback.GetSupportedUnits();
}
