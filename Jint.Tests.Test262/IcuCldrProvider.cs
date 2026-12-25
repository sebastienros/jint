#nullable enable

using ICU4N.Globalization;
using ICU4N.Impl;
using ICU4N.Text;
using ICU4N.Util;
using Jint.Native.Intl;

namespace Jint.Tests.Test262;

/// <summary>
/// CLDR provider implementation that combines ICU4N features with default provider fallback.
/// Uses ICU4N's PluralRules for plural category selection and ICUResourceBundle for
/// direct CLDR data access (unit patterns, list patterns, etc.).
/// Falls back to DefaultCldrProvider when ICU4N data is not available.
/// </summary>
public sealed class IcuCldrProvider : ICldrProvider
{
    private readonly ICldrProvider _fallback = DefaultCldrProvider.Instance;

    /// <summary>
    /// Singleton instance.
    /// </summary>
    public static readonly IcuCldrProvider Instance = new();

    /// <summary>
    /// Runs ICU4N's static initialization once, on one thread, before any member below can reach it. ICU4N's
    /// type initializers wait on each other in a cycle: <c>DotNetLocaleHelper</c>'s holds a lock while it waits
    /// for <c>CultureInfoExtensions</c>' initializer, which waits for that lock. Two threads that reach them
    /// first at the same moment therefore deadlock for good, and a parallel test262 run did, at no CPU and with
    /// no output. Every path into ICU4N here goes through an instance, so this type's own initializer finishes
    /// the work before any thread gets one; a host copying this provider gets the same protection.
    /// </summary>
    static IcuCldrProvider()
    {
        try
        {
            // The entry points the members below use: a culture, its numbering system, one by name, a bundle.
            var culture = new UCultureInfo("en-US");
            _ = NumberingSystem.GetInstance(culture);
            _ = NumberingSystem.GetInstanceByName("latn");
            _ = UResourceBundle.GetBundleInstance(ICUData.IcuBaseName, culture);
        }
        catch
        {
            // Every member already answers from the fallback provider when ICU4N fails; a failed warm-up
            // leaves them to do so rather than making the provider unusable.
        }
    }

    private IcuCldrProvider()
    {
    }

    // === CLDR Resource Bundle Access ===

    private static UResourceBundle? GetBundle(string locale)
    {
        try
        {
            var culture = new UCultureInfo(locale);
            return UResourceBundle.GetBundleInstance(ICUData.IcuBaseName, culture);
        }
        catch
        {
            return null;
        }
    }

    private static UResourceBundle? GetBundleAt(UResourceBundle bundle, string path)
    {
        try
        {
            foreach (var segment in path.Split('/'))
            {
                bundle = bundle.Get(segment);
            }
            return bundle;
        }
        catch
        {
            return null;
        }
    }

    private static string? TryGetString(UResourceBundle bundle, string key)
    {
        try
        {
            return bundle.GetString(key);
        }
        catch
        {
            return null;
        }
    }

    // === List Patterns ===
    // ICU4N doesn't have ListFormatter API, but we can access CLDR data directly

    public ListPatterns? GetListPatterns(string locale, string type, string style)
    {
        // Map Intl type/style to CLDR path
        var cldrType = (type, style) switch
        {
            ("conjunction", "long") => "standard",
            ("conjunction", "short") => "standard-short",
            ("conjunction", "narrow") => "standard-narrow",
            ("disjunction", "long") => "or",
            ("disjunction", "short") => "or-short",
            ("disjunction", "narrow") => "or-narrow",
            ("unit", "long") => "unit",
            ("unit", "short") => "unit-short",
            ("unit", "narrow") => "unit-narrow",
            _ => "standard"
        };

        var path = $"listPattern/{cldrType}";

        try
        {
            var bundle = GetBundle(locale);
            if (bundle == null)
            {
                return _fallback.GetListPatterns(locale, type, style);
            }

            var listBundle = GetBundleAt(bundle, path);
            if (listBundle == null)
            {
                return _fallback.GetListPatterns(locale, type, style);
            }

            var two = TryGetString(listBundle, "2");
            var start = TryGetString(listBundle, "start");
            var middle = TryGetString(listBundle, "middle");
            var end = TryGetString(listBundle, "end");

            // If we don't have the patterns, fall back
            if (two == null && start == null && end == null)
            {
                return _fallback.GetListPatterns(locale, type, style);
            }

            return new ListPatterns
            {
                Two = two ?? "{0}, {1}",
                Start = start ?? "{0}, {1}",
                Middle = middle ?? "{0}, {1}",
                End = end ?? "{0}, {1}"
            };
        }
        catch
        {
            return _fallback.GetListPatterns(locale, type, style);
        }
    }

    // === Relative Time Patterns ===
    // ICU4N doesn't have RelativeDateTimeFormatter, use fallback
    public RelativeTimePatterns? GetRelativeTimePatterns(string locale, string unit, string style)
        => _fallback.GetRelativeTimePatterns(locale, unit, style);

    public string? GetRelativeTimeSpecialPhrase(string locale, string unit, int value, bool past, string style)
        => _fallback.GetRelativeTimeSpecialPhrase(locale, unit, value, past, style);

    // === Number Formatting ===

    public string? GetNumberingSystemDigits(string numberingSystem)
    {
        // Use ICU's numbering system data
        try
        {
            var ns = NumberingSystem.GetInstanceByName(numberingSystem);
            if (ns != null && !ns.IsAlgorithmic)
            {
                return ns.Description; // Contains the digit characters
            }
            return _fallback.GetNumberingSystemDigits(numberingSystem);
        }
        catch
        {
            return _fallback.GetNumberingSystemDigits(numberingSystem);
        }
    }

    // ICU4N is ICU 60, whose CLDR data predates defaults CLDR has changed since: it still answers arab for ar.
    public string? GetDefaultNumberingSystem(string locale)
        => _fallback.GetDefaultNumberingSystem(locale);

    public Jint.Native.Intl.CurrencyData? GetCurrencyData(string locale, string currencyCode)
        => _fallback.GetCurrencyData(locale, currencyCode);

    public UnitPatterns? GetUnitPatterns(string locale, string unit, string style)
        => _fallback.GetUnitPatterns(locale, unit, style);

    // === Date/Time Formatting ===
    // The fallback provider's answers leave the engine's own CLDR names and patterns in place, for every calendar,
    // which is what the suite is to test.

    // The default provider reads CLDR's own calendarPreferenceData, which is the table ICU would answer
    // from, so there is nothing ICU4N could add here.
    public string? GetDefaultCalendar(string locale)
        => _fallback.GetDefaultCalendar(locale);

    public string[]? GetMonthNames(string locale, string style, string? calendar)
        => _fallback.GetMonthNames(locale, style, calendar);

    public string[]? GetWeekdayNames(string locale, string style)
        => _fallback.GetWeekdayNames(locale, style);

    public string[]? GetDayPeriods(string locale, string style, string? calendar)
        => _fallback.GetDayPeriods(locale, style, calendar);

    public string[]? GetEraNames(string locale, string style, string? calendar)
        => _fallback.GetEraNames(locale, style, calendar);

    // === Display Names ===

    public string? GetCurrencyDisplayName(string locale, string code)
        => _fallback.GetCurrencyDisplayName(locale, code);

    // === Locale Data ===

    public WeekInfo? GetWeekInfo(string locale)
        => _fallback.GetWeekInfo(locale);

    // The default provider reads CLDR's own timeData and calendarPreferenceData, the tables ICU would answer
    // from, so these delegate the way GetDefaultCalendar does.
    public string[]? GetHourCycles(string locale)
        => _fallback.GetHourCycles(locale);

    public string[]? GetCalendars(string locale)
        => _fallback.GetCalendars(locale);

    // === Supported Values ===

    public IReadOnlyCollection<string> GetSupportedCollations()
        => _fallback.GetSupportedCollations();

    public IReadOnlyCollection<string> GetSupportedCurrencies()
        => _fallback.GetSupportedCurrencies();

    public IReadOnlyCollection<string> GetSupportedNumberingSystems()
    {
        // Use fallback - ICU4N's list may not include all required numbering systems
        // Our embedded NumberingSystemData has the complete ECMA-402 spec list
        return _fallback.GetSupportedNumberingSystems();
    }

    public IReadOnlyCollection<string> GetSupportedTimeZones()
        => _fallback.GetSupportedTimeZones();

    public IReadOnlyCollection<string> GetSupportedUnits()
        => _fallback.GetSupportedUnits();
}
