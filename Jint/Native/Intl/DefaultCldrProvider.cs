using System.Collections.Concurrent;
using System.Globalization;
using System.Linq;
using Jint.Native.Intl.Data;

namespace Jint.Native.Intl;

/// <summary>
/// The locale data an engine uses unless the host replaces it: CLDR's, with the texts of English alone.
/// </summary>
/// <remarks>
/// <para>
/// The texts of every other language are in the package <c>Jint.Localization</c>, whose <c>UseLocalization</c> installs an instance
/// of this class that has them. Without it a formatter resolves to an English locale, also for the engine's culture, and
/// <c>supportedLocalesOf</c> lists no other. Plural rules, collation, segmentation and <c>Intl.Locale</c> know every language.
/// </para>
/// <para>
/// Every member is <c>virtual</c>, so changing one datum means deriving from this class and overriding
/// that one member. The other twenty are inherited, and nothing has to be delegated by hand. A derived class that should keep
/// every language is built on the provider <c>UseLocalization</c> installed
/// (<see cref="DefaultCldrProvider(ICldrProvider)"/>).
/// </para>
/// <para>
/// Install the derived instance on <see cref="Options.IntlOptions.CldrProvider"/>; leaving that property
/// alone keeps <see cref="Instance"/>, the shared singleton every unconfigured engine reads.
/// </para>
/// <para>
/// Every member has a caller: whatever this class answers is what <c>Intl</c> shows, and whatever a derived
/// class answers displaces it. Two answers here are derived rather than read, because .NET has nowhere to
/// read them from. <see cref="DateTimeFormatInfo"/> has no narrow month slot at all, so
/// <see cref="GetMonthNames"/> answers <c>"narrow"</c> with the first grapheme cluster of the abbreviated name,
/// upper-cased; and its narrowest weekday slot, <c>ShortestDayNames</c>, holds CLDR's narrow names on Windows
/// and its short ones on Linux, so <see cref="GetWeekdayNames"/> narrows that array the same way when the
/// platform handed it the short one. Both reproduce CLDR for locales whose narrow form is an initial — Latin,
/// Cyrillic and Greek — and neither does for the locales where it is not, such as the numeric narrow months of
/// <c>ja</c>, <c>ko</c>, <c>cs</c> and <c>he</c>. A host that needs them exactly overrides the one member.
/// </para>
/// <para>
/// <c>Intl.DateTimeFormat</c> writes its patterns — a component bag's and a <c>dateStyle</c>/<c>timeStyle</c>'s — and
/// its Gregorian month, weekday, era and am/pm names in the format and stand-alone contexts, from its CLDR 48.2 data
/// rather than from a member of this class. A derived class's name answer takes the place of CLDR's where it differs from <see cref="Instance"/>'s
/// answer for the same arguments, in both contexts (see <see cref="ICldrProvider.GetMonthNames"/>); the patterns are
/// not replaceable.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// sealed class GermanLists : DefaultCldrProvider
/// {
///     public override ListPatterns? GetListPatterns(string locale, string type, string style)
///         => new ListPatterns { Start = "{0}, {1}", Middle = "{0}, {1}", End = "{0} und {1}", Two = "{0} und {1}" };
/// }
///
/// options.Intl.CldrProvider = new GermanLists();
/// </code>
/// </example>
public partial class DefaultCldrProvider : ICldrProvider
{
    /// <summary>
    /// The instance an engine has unless the host replaces it. It has the texts of English alone, also when
    /// <c>UseLocalization</c> of <c>Jint.Localization</c> was called: that installs another instance.
    /// </summary>
    public static readonly DefaultCldrProvider Instance = new(CldrDataSet.English, isShipped: true);

    private readonly bool _isShipped;

    // Caches for immutable locale-dependent data, keyed on every argument the answer is allowed to depend
    // on — which for months and day periods includes the calendar, even though the bodies below read the
    // culture's own names and so answer the same for all of them. See NameCacheKey.
    private static readonly ConcurrentDictionary<string, string[]?> _monthNameCache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, string[]?> _weekdayNameCache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, string[]?> _dayPeriodCache = new(StringComparer.Ordinal);
    private static readonly Lazy<string[]> _supportedCurrencies = new(static () => CldrDataSet.English.CurrencyNames.GetLocale("en").GetNamedCurrencies());

    /// <summary>
    /// Initializes a new instance a derived provider builds on; hosts wanting the data itself read <see cref="Instance"/>.
    /// </summary>
    protected DefaultCldrProvider() : this(CldrDataSet.English, isShipped: false)
    {
    }

    /// <summary>
    /// Initializes a new instance that has the texts of another provider, so that a derived class changes single answers and keeps
    /// every language.
    /// </summary>
    /// <param name="localeData">
    /// The provider to take the texts of, such as the one <c>UseLocalization</c> of <c>Jint.Localization</c> installed. What it
    /// overrides is not taken over. One that does not derive from this class has the texts of English.
    /// </param>
    /// <example>
    /// <code>
    /// sealed class MyProvider(ICldrProvider localeData) : DefaultCldrProvider(localeData)
    /// {
    ///     public override string? GetCurrencyDisplayName(string locale, string code)
    ///         => code == "XCR" ? "credits" : base.GetCurrencyDisplayName(locale, code);
    /// }
    ///
    /// options.UseLocalization();
    /// options.Intl.CldrProvider = new MyProvider(options.Intl.CldrProvider);
    /// </code>
    /// </example>
    protected DefaultCldrProvider(ICldrProvider localeData) : this(LocaleDataOf(localeData), isShipped: false)
    {
    }

    /// <summary>
    /// What <c>Jint.Localization</c> creates its provider with.
    /// </summary>
    /// <param name="localeData">The texts this provider and the formatters of an engine that has it write.</param>
    /// <param name="isShipped">Whether this is an instance nothing is overridden in (<see cref="IsShipped"/>).</param>
    internal DefaultCldrProvider(CldrDataSet localeData, bool isShipped)
    {
        LocaleData = localeData;
        _isShipped = isShipped;
    }

    /// <summary>
    /// CLDR's texts as this provider answers them, which the formatters read what no member answers from.
    /// </summary>
    internal CldrDataSet LocaleData { get; }

    /// <summary>
    /// The texts a formatter writes with <paramref name="provider"/>: its own, or English for one that does not derive from
    /// this class.
    /// </summary>
    internal static CldrDataSet LocaleDataOf(ICldrProvider? provider)
        => provider is DefaultCldrProvider shipped ? shipped.LocaleData : CldrDataSet.English;

    /// <summary>
    /// Whether <paramref name="provider"/> is one of the shared instances Jint and <c>Jint.Localization</c> ship. A host has changed
    /// nothing in those, so what they answer is what the engine's own tables say and need not be asked for.
    /// </summary>
    internal static bool IsShipped(ICldrProvider? provider) => provider is DefaultCldrProvider { _isShipped: true };

    // === List Patterns ===

    /// <inheritdoc />
    public virtual ListPatterns? GetListPatterns(string locale, string type, string style)
    {
        // CLDR's patterns of the locale that serves the tag.
        return LocaleData.ListPatterns.GetLocale(locale).GetPatterns(type, style);
    }

    // === Relative Time Patterns ===

    /// <inheritdoc />
    public virtual RelativeTimePatterns? GetRelativeTimePatterns(string locale, string unit, string style)
    {
        // CLDR's patterns of the locale that serves the tag.
        return LocaleData.RelativeTimePatterns.GetLocale(locale).GetPatterns(unit, style);
    }

    /// <inheritdoc />
    public virtual string? GetRelativeTimeSpecialPhrase(string locale, string unit, int value, bool past, string style)
    {
        // CLDR's relative-type-<n> phrase, which exists for -2 to 2 in some locales ("vorgestern") and for none in others.
        return LocaleData.RelativeTimePatterns.GetLocale(locale).GetPhrase(unit, style, past ? -value : value);
    }

    // === Number Formatting ===

    /// <inheritdoc />
    public virtual string? GetNumberingSystemDigits(string numberingSystem)
    {
        return NumberingSystemData.Digits.TryGetValue(numberingSystem, out var digits) ? digits : null;
    }

    /// <inheritdoc />
    public virtual string? GetDefaultNumberingSystem(string locale)
    {
        // CLDR's defaultNumberingSystem for the locale that serves the tag; null where it is Latin.
        return DefaultNumberingSystemData.Of(LocaleData.DateTimePatterns, locale);
    }

    /// <inheritdoc />
    public virtual CurrencyData? GetCurrencyData(string locale, string currencyCode)
    {
        // CLDR's names of the locale that serves the tag; a currency it has none for is written as its code.
        var names = LocaleData.CurrencyNames.GetLocale(locale).GetNames(currencyCode);
        return new CurrencyData
        {
            Symbol = names?.Symbol ?? currencyCode,
            NarrowSymbol = names?.NarrowSymbol,
            DisplayName = names?.Other ?? currencyCode,
            DisplayNameZero = names?.Zero,
            DisplayNameOne = names?.One,
            DisplayNameTwo = names?.Two,
            DisplayNameFew = names?.Few,
            DisplayNameMany = names?.Many,
        };
    }

    /// <inheritdoc />
    public virtual UnitPatterns? GetUnitPatterns(string locale, string unit, string style)
    {
        return LocaleData.UnitPatterns.GetLocale(locale).GetPatterns(unit, style);
    }

    // === Date/Time Formatting ===

    /// <summary>
    /// The key a cached name array is stored under: every argument its member takes, so an entry can never
    /// answer a question the caller did not ask.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The calendar is in it because the two members taking one are <c>public virtual</c> on a class hosts
    /// derive from, and a derived provider answering per calendar for some calendars and delegating the rest
    /// asks the base for more than one. Whether the base's answer happens to depend on the argument is a
    /// property of today's body rather than of the contract, and these caches outlive every engine in the
    /// process.
    /// </para>
    /// <para>
    /// The key space stays closed: a calendar reaching a provider from <c>Intl.DateTimeFormat</c> has been
    /// through <c>AvailableCalendars.ResolveForDateTimeFormat</c>, so it is one of the sixteen built-in
    /// identifiers, one an <see cref="Temporal.ICalendarProvider"/> claims, or <c>"gregory"</c> — never a
    /// string a script invented.
    /// </para>
    /// </remarks>
    private static string NameCacheKey(string locale, string style, string? calendar)
        => string.Concat(locale, "_", style, "_", calendar);

    /// <inheritdoc />
    /// <remarks>
    /// <para>
    /// The answer is cached per locale, style and calendar. The names come from
    /// <see cref="DateTimeFormatInfo.MonthNames"/>, and those are the twelve Gregorian months, so this
    /// provider answers for the calendars that count them — <c>gregory</c>, <c>iso8601</c>, <c>buddhist</c>,
    /// <c>japanese</c> and <c>roc</c>, which differ in era and year only — and answers null for a calendar
    /// counting months of its own. Writing "May" for Shevat would be a wrong name rather than no name, and a
    /// derived provider delegating the calendars it does not handle would inherit it.
    /// </para>
    /// <para>
    /// A null calendar is the caller with nothing resolved, and reads the culture's names as before.
    /// </para>
    /// </remarks>
    public virtual string[]? GetMonthNames(string locale, string style, string? calendar)
    {
        if (!AvailableCalendars.UsesGregorianMonths(calendar))
        {
            return null;
        }

        var cacheKey = NameCacheKey(locale, style, calendar);
        return _monthNameCache.GetOrAdd(cacheKey, _ =>
        {
            var culture = IntlUtilities.GetCultureInfo(locale);
            if (culture is null)
            {
                return null;
            }

            return style switch
            {
                "long" => culture.DateTimeFormat.MonthNames.Take(12).ToArray(),
                "short" => culture.DateTimeFormat.AbbreviatedMonthNames.Take(12).ToArray(),
                "narrow" => NarrowMonths(culture),
                _ => null
            };
        });
    }

    /// <summary>
    /// Derives narrow month names from the abbreviated ones, because <see cref="DateTimeFormatInfo"/> has no
    /// narrow month slot to read at all.
    /// </summary>
    private static string[] NarrowMonths(CultureInfo culture)
    {
        var abbreviated = culture.DateTimeFormat.AbbreviatedMonthNames;
        var result = new string[12];
        for (var i = 0; i < 12; i++)
        {
            result[i] = Narrow(culture, abbreviated[i]);
        }

        return result;
    }

    /// <summary>
    /// .NET's narrowest weekday names, narrowed further when the platform filled that slot with CLDR's
    /// <em>short</em> names rather than its <em>narrow</em> ones.
    /// </summary>
    /// <remarks>
    /// Which of the two <c>ShortestDayNames</c> holds is a platform difference rather than a locale one: for
    /// <c>en</c> it is <c>S,M,T,W,T,F,S</c> on Windows and <c>Su,Mo,Tu,We,Th,Fr,Sa</c> on Linux. An array in
    /// which no entry is a single grapheme cluster is one of the latter, and narrowing each entry recovers the
    /// CLDR narrow name for every locale whose narrow form is an initial. An array that already has a
    /// single-element entry is left alone, so the locales whose narrow names are genuinely two characters
    /// long — <c>th</c>'s <c>อา</c>, <c>hi</c>'s <c>सो</c> — keep them.
    /// </remarks>
    private static string[] NarrowWeekdays(CultureInfo culture)
    {
        var shortest = culture.DateTimeFormat.ShortestDayNames;

        foreach (var name in shortest)
        {
            if (name.Length == 0 || GraphemeBreaker.NextBreak(name, 0) == name.Length)
            {
                return shortest;
            }
        }

        var result = new string[shortest.Length];
        for (var i = 0; i < shortest.Length; i++)
        {
            result[i] = Narrow(culture, shortest[i]);
        }

        return result;
    }

    /// <summary>
    /// One name reduced to its narrow form: the first extended grapheme cluster, upper-cased in the locale's own
    /// casing rules.
    /// </summary>
    /// <remarks>
    /// A grapheme cluster rather than a <c>char</c>, so a surrogate pair, a base letter carrying a combining mark or
    /// a conjunct (GB9c, https://www.unicode.org/reports/tr29/#GB9c) stays whole. The cluster is
    /// <see cref="GraphemeBreaker"/>'s, from the pinned Unicode table, rather than <see cref="StringInfo"/>'s text
    /// element, which follows the runtime's Unicode data: no runtime applies GB9c, and .NET Framework's data
    /// predates most of the other rules, so the same name was cut differently by each target framework. The locale's
    /// own casing, so Turkish dotted and dotless I are not anglicised.
    /// </remarks>
    private static string Narrow(CultureInfo culture, string name)
        => name.Length == 0 ? name : culture.TextInfo.ToUpper(name.Substring(0, GraphemeBreaker.NextBreak(name, 0)));

    /// <inheritdoc />
    /// <remarks>
    /// The answer is cached per locale and style, which is every argument there is: a weekday name is the
    /// same in every calendar, which is why this is the one of the three name members taking no calendar.
    /// </remarks>
    public virtual string[]? GetWeekdayNames(string locale, string style)
    {
        var cacheKey = NameCacheKey(locale, style, calendar: null);
        return _weekdayNameCache.GetOrAdd(cacheKey, _ =>
        {
            var culture = IntlUtilities.GetCultureInfo(locale);
            if (culture is null)
            {
                return null;
            }

            return style switch
            {
                "long" => culture.DateTimeFormat.DayNames,
                "short" => culture.DateTimeFormat.AbbreviatedDayNames,
                "narrow" => NarrowWeekdays(culture),
                _ => null
            };
        });
    }

    /// <inheritdoc />
    /// <remarks>
    /// The answer is cached per locale, style and calendar, for the reason given over
    /// <see cref="GetMonthNames"/>: this body reads the culture's own designators and answers the same for
    /// every calendar, and an override that does not gets one entry per calendar.
    /// </remarks>
    public virtual string[]? GetDayPeriods(string locale, string style, string? calendar)
    {
        var cacheKey = NameCacheKey(locale, style, calendar);
        return _dayPeriodCache.GetOrAdd(cacheKey, _ =>
        {
            var culture = IntlUtilities.GetCultureInfo(locale);
            if (culture is null)
            {
                return null;
            }

            return new[] { culture.DateTimeFormat.AMDesignator, culture.DateTimeFormat.PMDesignator };
        });
    }

    /// <inheritdoc />
    public virtual string[]? GetEraNames(string locale, string style, string? calendar)
    {
        if (!IsEnglish(locale))
        {
            return null;
        }

        return style switch
        {
            "long" => ["Before Christ", "Anno Domini"],
            "short" => ["BC", "AD"],
            "narrow" => ["B", "A"],
            _ => null
        };
    }

    // === Display Names ===

    /// <inheritdoc />
    public virtual string? GetCurrencyDisplayName(string locale, string code)
    {
        return LocaleData.CurrencyNames.GetLocale(locale).GetNames(code.ToUpperInvariant())?.DisplayName;
    }

    /// <summary>
    /// Gets the calendar a locale itself uses (e.g. <c>"th-TH"</c> → <c>"buddhist"</c>), for a formatter
    /// constructed without an explicit <c>calendar</c> option or Unicode extension.
    /// </summary>
    /// <param name="locale">The locale identifier.</param>
    /// <returns>The calendar identifier, or null if the provider has no opinion (caller falls back to "gregory").</returns>
    /// <remarks>
    /// This is <c>keyLocaleData[0]</c> for <c>ca</c> — https://tc39.es/ecma402/#sec-resolvelocale step 13.c —
    /// so it sits below the locale's <c>-u-ca-</c> extension and below the <c>calendar</c> option, both of
    /// which the same step lets overwrite it. A calendar this engine does not answer for is not in
    /// <c>keyLocaleData</c> at all, and is ignored rather than becoming a calendar nothing can format in.
    /// <para>
    /// Only <c>Intl.DateTimeFormat</c> reads it, with the locale it matched, which carries no Unicode extension.
    /// <c>Intl.Locale.prototype.getCalendars</c> reads <see cref="GetCalendars"/> instead, so a host that wants
    /// <c>getCalendars()[0]</c> to be the formatter's default calendar overrides both.
    /// </para>
    /// <para>
    /// Read out of CLDR 48.2's <c>calendarPreferenceData</c>, which keys the answer by region, so a locale that
    /// names none is maximized first — <c>"th"</c> is <c>"th-Thai-TH"</c> and therefore <c>"buddhist"</c>.
    /// Three regions prefer something other than <c>"gregory"</c>: <c>AF</c> and <c>IR</c> (<c>"persian"</c>)
    /// and <c>TH</c> (<c>"buddhist"</c>). <c>SA</c> preferred <c>"islamic-umalqura"</c> until CLDR 46.
    /// </para>
    /// <para>
    /// <see cref="GetCalendars"/> reads the same table, so for a locale without <c>-u-rg-</c> or <c>-u-sd-</c>
    /// this is the first calendar <c>Intl.Locale.prototype.getCalendars</c> lists. An override here moves only
    /// <c>Intl.DateTimeFormat</c>'s default; a host that wants the two to agree overrides both members.
    /// </para>
    /// <para>
    /// The <c>-u-rg-</c> and <c>-u-sd-</c> keywords are not read here. <c>Intl.DateTimeFormat</c> asks for the
    /// locale https://tc39.es/ecma402/#sec-resolvelocale matched, which carries no extension, and the
    /// specification keys that default by the matched locale alone.
    /// </para>
    /// </remarks>
    public virtual string? GetDefaultCalendar(string locale)
    {
        var region = ExtractRegion(locale) ?? ExtractRegion(LikelySubtags.AddLikelySubtags(locale));
        return CalendarPreferenceData.GetFirstPreference(region);
    }

    // === Locale Data ===

    /// <inheritdoc />
    /// <remarks>
    /// Read out of CLDR's <c>weekData</c> for the region https://tc39.es/ecma402/#sec-weekinfooflocale picks:
    /// a <c>-u-rg-</c> override CLDR has week data for, else the region subtag, a <c>-u-sd-</c> subdivision's
    /// region, the region Add Likely Subtags supplies, and <c>001</c>, in that order - so <c>"en"</c> is
    /// <c>"en-US"</c>'s Sunday and <c>"en-US-u-rg-gbzzzz"</c> is Great Britain's Monday.
    /// </remarks>
    public virtual WeekInfo? GetWeekInfo(string locale)
    {
        var region = WeekData.GetLookupRegion(RegionPreference.Of(locale));

        var weekendNumbers = WeekData.GetWeekend(region);
        var weekend = new DayOfWeek[weekendNumbers.Length];
        for (var i = 0; i < weekendNumbers.Length; i++)
        {
            weekend[i] = IntlUtilities.CldrDayNumberToDayOfWeek(weekendNumbers[i]);
        }

        return new WeekInfo
        {
            FirstDay = IntlUtilities.CldrDayNumberToDayOfWeek(WeekData.GetFirstDayOfWeek(region)),
            MinimalDays = WeekData.GetMinDays(region),
            Weekend = weekend
        };
    }

    /// <summary>
    /// Gets the hour cycles in common use for a locale, most preferred first.
    /// </summary>
    /// <param name="locale">The locale identifier.</param>
    /// <returns>Hour cycle identifiers, or null to fall back to the embedded CLDR time data.</returns>
    /// <remarks>
    /// <para>
    /// Read by <c>Intl.Locale.prototype.getHourCycles</c> with the whole tag, whose <c>-u-rg-</c> and
    /// <c>-u-sd-</c> keywords can move the region, and by <c>Intl.DateTimeFormat</c> with the locale it matched,
    /// for its default cycle and the cycles <c>hour12</c> picks. Neither asks when a <c>-u-hc-</c> keyword or an
    /// <c>hourCycle</c> option decides the cycle.
    /// </para>
    /// <para>
    /// Only <c>"h11"</c>, <c>"h12"</c>, <c>"h23"</c> and <c>"h24"</c> are kept, each once; an answer left with
    /// none of them reads as <c>["h23"]</c>.
    /// </para>
    /// <para>
    /// Read out of CLDR 48.2's <c>timeData</c> for the language and the region
    /// https://tc39.es/ecma402/#sec-hourcyclesoflocale picks: a <c>-u-rg-</c> override CLDR has time data for,
    /// else the region subtag, a <c>-u-sd-</c> subdivision's region, the likely region, and <c>001</c>. The
    /// language joined to a region is tried first, so <c>"fr-CA"</c> is <c>h23</c> first and <c>"en-CA"</c> <c>h12</c>.
    /// </para>
    /// <para>
    /// Never null: a region CLDR has no time data for answers <c>["h23"]</c>. Each call returns a new array.
    /// </para>
    /// </remarks>
    public virtual string[]? GetHourCycles(string locale)
    {
        return [.. TimeData.GetHourCycles(locale)];
    }

    /// <summary>
    /// Gets the calendars in common use for a locale, most preferred first.
    /// </summary>
    /// <param name="locale">The locale identifier.</param>
    /// <returns>Calendar identifiers, or null to fall back to the embedded CLDR calendar preferences.</returns>
    /// <remarks>
    /// <para>
    /// Read by <c>Intl.Locale.prototype.getCalendars</c> with the whole tag, whose <c>-u-rg-</c> and
    /// <c>-u-sd-</c> keywords can move the region, unless a <c>-u-ca-</c> keyword or a <c>calendar</c> option
    /// already names a calendar. Each identifier is canonicalized and kept once, and only when this engine can
    /// format in it; an answer left with none reads as <c>["gregory"]</c>.
    /// </para>
    /// <para>
    /// <c>Intl.DateTimeFormat</c> reads <see cref="GetDefaultCalendar"/> instead, so a host that wants
    /// <c>getCalendars()[0]</c> to be the formatter's default calendar overrides both.
    /// </para>
    /// <para>
    /// Read out of CLDR 48.2's <c>calendarPreferenceData</c> for the region
    /// https://tc39.es/ecma402/#sec-calendarsoflocale picks, the way <see cref="GetHourCycles"/> picks it, and
    /// answered as CLDR orders it — <c>islamic</c> and <c>islamic-rgsa</c> included, which
    /// <c>getCalendars</c> then leaves out unless an <see cref="Temporal.ICalendarProvider"/> claims them.
    /// </para>
    /// <para>
    /// Never null: a region CLDR lists no preferences for answers <c>["gregory"]</c>, the world's. Each call
    /// returns a new array.
    /// </para>
    /// </remarks>
    public virtual string[]? GetCalendars(string locale)
    {
        var calendars = CalendarPreferenceData.GetCalendarsInUse(RegionPreference.Of(locale));
        return calendars.Length == 0 ? [CalendarPreferenceData.Default] : [.. calendars];
    }

    private static string? ExtractRegion(string locale)
    {
        // Locale format: language-Script-REGION-...
        var parts = locale.Split('-');
        foreach (var part in parts)
        {
            // Region is typically 2 uppercase letters or 3 digits
            if (part.Length == 2 && char.IsUpper(part[0]) && char.IsUpper(part[1]))
            {
                return part;
            }
            if (part.Length == 3 && char.IsDigit(part[0]) && char.IsDigit(part[1]) && char.IsDigit(part[2]))
            {
                return part;
            }
        }
        return null;
    }

    // === Supported Values ===

    /// <inheritdoc />
    public virtual IReadOnlyCollection<string> GetSupportedCollations()
    {
        // https://tc39.es/ecma402/#sec-availablecanonicalcollations wants the collations the
        // implementation provides Intl.Collator functionality for, which is the union of the one
        // [[co]] list every locale has - so it is read off that data rather than restated here.
        return CollatorConstructor.AvailableCanonicalCollations;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Every currency CLDR 48.2 has an English name for, those no longer in use included: <c>Intl.DisplayNames</c> names them
    /// all, and the specification has <c>Intl.supportedValuesOf</c> list what it names.
    /// </remarks>
    public virtual IReadOnlyCollection<string> GetSupportedCurrencies()
    {
        return _supportedCurrencies.Value;
    }

    /// <inheritdoc />
    public virtual IReadOnlyCollection<string> GetSupportedNumberingSystems()
    {
        return NumberingSystemData.Digits.Keys.ToArray();
    }

    /// <inheritdoc />
    public virtual IReadOnlyCollection<string> GetSupportedTimeZones()
    {
        return TimeZoneData.GetPrimaryTimeZones();
    }

    /// <inheritdoc />
    public virtual IReadOnlyCollection<string> GetSupportedUnits()
    {
        return new[]
        {
            "acre", "bit", "byte", "celsius", "centimeter", "day", "degree",
            "fahrenheit", "fluid-ounce", "foot", "gallon", "gigabit", "gigabyte",
            "gram", "hectare", "hour", "inch", "kilobit", "kilobyte", "kilogram",
            "kilometer", "liter", "megabit", "megabyte", "meter", "microsecond",
            "mile", "mile-scandinavian", "milliliter", "millimeter", "millisecond",
            "minute", "month", "nanosecond", "ounce", "percent", "petabyte",
            "pound", "second", "stone", "terabit", "terabyte", "week", "yard", "year"
        };
    }

    // === Helper Methods ===

    private static bool IsEnglish(string locale)
    {
        return locale.StartsWith("en", StringComparison.OrdinalIgnoreCase);
    }
}
