namespace Jint.Native.Intl;

/// <summary>
/// Provider interface for CLDR (Common Locale Data Repository) data.
/// Implementations can supply locale-specific data for Intl formatters.
/// </summary>
public interface ICldrProvider
{
    // === List Patterns (ListFormat) ===

    /// <summary>
    /// Gets list formatting patterns for a locale.
    /// </summary>
    /// <param name="locale">The locale identifier (e.g., "en-US").</param>
    /// <param name="type">List type: "conjunction", "disjunction", or "unit".</param>
    /// <param name="style">Style: "long", "short", or "narrow".</param>
    /// <returns>List patterns or null if not available.</returns>
    ListPatterns? GetListPatterns(string locale, string type, string style);

    // === Relative Time Patterns (RelativeTimeFormat) ===

    /// <summary>
    /// Gets relative time formatting patterns for a locale.
    /// </summary>
    /// <param name="locale">The locale identifier.</param>
    /// <param name="unit">Time unit: "second", "minute", "hour", "day", "week", "month", "quarter", "year".</param>
    /// <param name="style">Style: "long", "short", or "narrow".</param>
    /// <returns>Relative time patterns, or null for those of CLDR.</returns>
    RelativeTimePatterns? GetRelativeTimePatterns(string locale, string unit, string style);

    /// <summary>
    /// Gets a special relative time phrase (e.g., "yesterday", "tomorrow", "last week").
    /// </summary>
    /// <param name="locale">The locale identifier.</param>
    /// <param name="unit">Time unit.</param>
    /// <param name="value">The relative value (-1, 0, or 1).</param>
    /// <param name="past">Whether the value represents past time.</param>
    /// <param name="style">Style: "long", "short", or "narrow".</param>
    /// <returns>Special phrase, or null for that of CLDR, and for a number where CLDR has none.</returns>
    string? GetRelativeTimeSpecialPhrase(string locale, string unit, int value, bool past, string style);

    // === Number Formatting (NumberFormat) ===

    /// <summary>
    /// Gets the digit characters for a numbering system.
    /// </summary>
    /// <param name="numberingSystem">The numbering system identifier (e.g., "latn", "arab").</param>
    /// <returns>A string of 10 digit characters (0-9) or null if not supported.</returns>
    string? GetNumberingSystemDigits(string numberingSystem);

    /// <summary>
    /// Gets the default numbering system for a locale (e.g., "ar-EG" → "arab", "en-US" → "latn").
    /// Used when a formatter is constructed without an explicit "nu" option or Unicode extension.
    /// </summary>
    /// <param name="locale">The locale identifier.</param>
    /// <returns>The default numbering system name, or null if the provider has no opinion (caller falls back to "latn").</returns>
    string? GetDefaultNumberingSystem(string locale);

    /// <summary>
    /// Gets the symbols and name <c>Intl.NumberFormat</c> writes beside an amount in this currency.
    /// </summary>
    /// <param name="locale">The locale identifier.</param>
    /// <param name="currencyCode">ISO 4217 currency code (e.g., "USD").</param>
    /// <returns>Currency data, or null to fall back to the currency code itself.</returns>
    /// <remarks>
    /// Read once per <c>Intl.NumberFormat</c> construction, not per <c>format()</c> call, and only when
    /// <c>style</c> is <c>"currency"</c>. <c>currencyDisplay: "code"</c> never reads it: the specification
    /// fixes that display to the currency code.
    /// </remarks>
    CurrencyData? GetCurrencyData(string locale, string currencyCode);

    /// <summary>
    /// Gets unit formatting patterns for a locale.
    /// </summary>
    /// <param name="locale">The locale identifier.</param>
    /// <param name="unit">The unit identifier (e.g., "meter", "kilometer-per-hour").</param>
    /// <param name="style">Style: "long", "short", or "narrow".</param>
    /// <returns>Unit patterns, or null to fall back to the CLDR data embedded in the engine.</returns>
    /// <remarks>
    /// Read once per <c>Intl.NumberFormat</c> with <c>style: "unit"</c>, when it first formats. The number's plural category in
    /// the locale picks the pattern, and <see cref="UnitPatterns.Other"/> stands in for a category without one.
    /// </remarks>
    UnitPatterns? GetUnitPatterns(string locale, string unit, string style);

    // === Date/Time Formatting (DateTimeFormat) ===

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
    /// </remarks>
    string? GetDefaultCalendar(string locale);

    /// <summary>
    /// Gets month names for a locale.
    /// </summary>
    /// <param name="locale">The locale identifier.</param>
    /// <param name="style">Style: "long", "short", "narrow", or "numeric".</param>
    /// <param name="calendar">Calendar identifier (e.g., "gregory", "buddhist"), or null for default.</param>
    /// <returns>Array of 12 month names (January-December) or null if not available.</returns>
    /// <remarks>
    /// <c>Intl.DateTimeFormat</c> writes Gregorian month names — a component bag's and a <c>dateStyle</c>'s — from the
    /// CLDR 48.2 data embedded in the engine, in the format context (<c>MMMM</c>) or the stand-alone one (<c>LLLL</c>)
    /// as its pattern asks. This member's answer replaces them only where it differs from
    /// <see cref="DefaultCldrProvider.Instance"/>'s answer for the same arguments, and then in both contexts; so a
    /// provider that delegates this member, or derives from <see cref="DefaultCldrProvider"/> without overriding it,
    /// leaves the CLDR names in place. A calendar that counts months of its own writes this member's answer for it where
    /// there is one, indexed by the calendar's month number, and the calendar's CLDR names otherwise. A Chinese or Dangi
    /// leap month has the number of the month it repeats, and CLDR's pattern for a leap month is written around its name.
    /// </remarks>
    string[]? GetMonthNames(string locale, string style, string? calendar);

    /// <summary>
    /// Gets weekday names for a locale.
    /// </summary>
    /// <param name="locale">The locale identifier.</param>
    /// <param name="style">Style: "long", "short", or "narrow".</param>
    /// <returns>Array of 7 weekday names (Sunday-Saturday) or null if not available.</returns>
    /// <remarks>
    /// <c>Intl.DateTimeFormat</c> writes weekday names — a component bag's and a <c>dateStyle</c>'s — from the CLDR
    /// 48.2 data embedded in the engine, in the format context (<c>EEEE</c>) or the stand-alone one (<c>cccc</c>) as
    /// its pattern asks. This member's answer replaces them only where it differs from
    /// <see cref="DefaultCldrProvider.Instance"/>'s answer for the same arguments, and then in both contexts; so a
    /// provider that delegates this member, or derives from <see cref="DefaultCldrProvider"/> without overriding it,
    /// leaves the CLDR names in place.
    /// </remarks>
    string[]? GetWeekdayNames(string locale, string style);

    /// <summary>
    /// Gets day period names (AM/PM) for a locale.
    /// </summary>
    /// <param name="locale">The locale identifier.</param>
    /// <param name="style">Style: "long", "short", or "narrow".</param>
    /// <param name="calendar">Calendar identifier (e.g., "gregory", "buddhist"), or null for default.</param>
    /// <returns>Array of day period names or null if not available.</returns>
    /// <remarks>
    /// <c>Intl.DateTimeFormat</c> writes am/pm — a component bag's and a <c>timeStyle</c>'s — from the CLDR 48.2 data
    /// embedded in the engine. This member's answer replaces them only where it differs from
    /// <see cref="DefaultCldrProvider.Instance"/>'s answer for the same arguments, so a provider that delegates this
    /// member, or derives from <see cref="DefaultCldrProvider"/> without overriding it, leaves the CLDR names in place.
    /// The <c>dayPeriod</c> option writes CLDR's flexible day periods, which this member does not replace, and its
    /// answer only where the locale writes am/pm in their place.
    /// </remarks>
    string[]? GetDayPeriods(string locale, string style, string? calendar);

    /// <summary>
    /// Gets era names for a locale.
    /// </summary>
    /// <param name="locale">The locale identifier.</param>
    /// <param name="style">Style: "long", "short", or "narrow".</param>
    /// <param name="calendar">Calendar identifier (e.g., "gregory", "japanese"), or null for default.</param>
    /// <returns>Array of era names or null if not available.</returns>
    /// <remarks>
    /// <c>Intl.DateTimeFormat</c> writes a component bag's <c>gregory</c> and <c>iso8601</c> eras from the CLDR 48.2
    /// data embedded in the engine. This member's answer replaces them only where it differs from
    /// <see cref="DefaultCldrProvider.Instance"/>'s answer for the same arguments, so a provider that delegates this
    /// member, or derives from <see cref="DefaultCldrProvider"/> without overriding it, leaves the CLDR names in place.
    /// The other calendars the engine carries CLDR data for — <c>buddhist</c>, <c>japanese</c>, <c>roc</c>,
    /// <c>hebrew</c>, <c>persian</c>, <c>indian</c>, <c>coptic</c>, <c>ethiopic</c>, <c>ethioaa</c> and the Islamic
    /// ones — write their own CLDR eras, and this member is not read for them, nor for <c>chinese</c> and <c>dangi</c>,
    /// which have no eras.
    /// </remarks>
    string[]? GetEraNames(string locale, string style, string? calendar);

    // === Display Names ===

    /// <summary>
    /// Gets the name <c>Intl.DisplayNames</c> shows for a currency. E.g., "US Dollar".
    /// </summary>
    /// <param name="locale">The locale whose language the name is in.</param>
    /// <param name="code">The currency's code, in upper case.</param>
    /// <returns>The name, or null for a currency without one, which script sees as the code or as undefined.</returns>
    string? GetCurrencyDisplayName(string locale, string code);

    // === Locale Data ===

    /// <summary>
    /// Gets the day a week starts on and the days that are weekend, for a locale.
    /// </summary>
    /// <param name="locale">The locale identifier.</param>
    /// <returns>Week info, or null to fall back to the embedded CLDR week data.</returns>
    /// <remarks>
    /// Read by <c>Intl.Locale.prototype.getWeekInfo</c>, once per call. A <c>-u-fw-</c> extension on the
    /// locale takes precedence over <see cref="WeekInfo.FirstDay"/>, as the specification requires.
    /// </remarks>
    WeekInfo? GetWeekInfo(string locale);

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
    /// </remarks>
    string[]? GetHourCycles(string locale);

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
    /// </remarks>
    string[]? GetCalendars(string locale);

    // === Supported Values ===

    /// <summary>
    /// Gets all supported collation identifiers.
    /// </summary>
    IReadOnlyCollection<string> GetSupportedCollations();

    /// <summary>
    /// Gets all supported currency codes.
    /// </summary>
    IReadOnlyCollection<string> GetSupportedCurrencies();

    /// <summary>
    /// Gets all supported numbering system identifiers.
    /// </summary>
    IReadOnlyCollection<string> GetSupportedNumberingSystems();

    /// <summary>
    /// Gets all supported IANA timezone names.
    /// </summary>
    IReadOnlyCollection<string> GetSupportedTimeZones();

    /// <summary>
    /// Gets all supported unit identifiers.
    /// </summary>
    IReadOnlyCollection<string> GetSupportedUnits();
}
