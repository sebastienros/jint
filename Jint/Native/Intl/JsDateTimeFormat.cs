using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using Jint.Native.Date;
using Jint.Native.Object;
using Jint.Native.Temporal;
using Jint.Runtime;

namespace Jint.Native.Intl;

/// <summary>
/// The date fields a <c>dateStyle</c>'s pattern may write, which is the <c>allowedOptions</c> of
/// https://tc39.es/proposal-temporal/#sec-adjustdatetimestyleformat.
/// </summary>
/// <remarks>
/// A <c>dateStyle</c> resolves to the locale's own date pattern, which carries every field a full date
/// has. A <c>Temporal.PlainYearMonth</c> and a <c>Temporal.PlainMonthDay</c> do not have all of them, and
/// the fields they lack are held as reference values that are no part of the value: writing them puts a
/// year of 1972 beside a month and a day. The format such a value is written with is the one the format
/// matcher chooses for the fields of that pattern the type carries (<see cref="JsDateTimeFormat.GetStylePattern"/>).
/// </remarks>
internal enum DateStyleFields
{
    /// <summary>Every field the locale's own pattern carries.</summary>
    All,

    /// <summary>Era, year and month - what a <c>Temporal.PlainYearMonth</c> has.</summary>
    YearMonth,

    /// <summary>Month and day - what a <c>Temporal.PlainMonthDay</c> has.</summary>
    MonthDay,
}

/// <summary>
/// https://tc39.es/ecma402/#datetimeformat-objects
/// Represents an Intl.DateTimeFormat instance with locale-aware date/time formatting.
/// </summary>
internal sealed class JsDateTimeFormat : ObjectInstance
{
    /// <summary>
    /// The function the <c>format</c> getter answers ([[BoundFormat]]); created on the first read and the same object on every later one.
    /// </summary>
    internal Jint.Runtime.Interop.ClrFunction? BoundFormat;

    internal JsDateTimeFormat(
        Engine engine,
        ObjectInstance prototype,
        string locale,
        string? calendar,
        in Data.ResolvedNumberingSystem numberingSystem,
        string? timeZone,
        string? hourCycle,
        string? dateStyle,
        string? timeStyle,
        string? weekday,
        string? era,
        string? year,
        string? month,
        string? day,
        string? dayPeriod,
        string? hour,
        string? minute,
        string? second,
        int? fractionalSecondDigits,
        string? timeZoneName,
        bool hasExplicitFormatComponents,
        DateTimeFormatInfo dateTimeFormatInfo,
        CultureInfo cultureInfo,
        DateStyleFields dateStyleFields = DateStyleFields.All) : base(engine)
    {
        _prototype = prototype;
        Locale = locale;
        Calendar = calendar;
        _numberingSystem = numberingSystem;
        TimeZone = timeZone;
        HourCycle = hourCycle;
        DateStyle = dateStyle;
        TimeStyle = timeStyle;
        Weekday = weekday;
        Era = era;
        Year = year;
        Month = month;
        Day = day;
        DayPeriod = dayPeriod;
        Hour = hour;
        Minute = minute;
        Second = second;
        FractionalSecondDigits = fractionalSecondDigits;
        TimeZoneName = timeZoneName;
        HasExplicitFormatComponents = hasExplicitFormatComponents;
        DateTimeFormatInfo = dateTimeFormatInfo;
        CultureInfo = cultureInfo;
        _dateStyleFields = dateStyleFields;
    }

    private readonly Data.ResolvedNumberingSystem _numberingSystem;
    private Data.TimeZoneNames? _zoneNames;

    /// <summary>The pattern the format matcher chose for a component bag, once it is first needed.</summary>
    private DateTimeFormatPattern? _componentPattern;

    /// <summary>
    /// The pattern the <c>dateStyle</c> and <c>timeStyle</c> resolve to, and the one Temporal's AdjustDateTimeStyleFormat
    /// makes of it for a value without some of its fields, each once it is first needed.
    /// </summary>
    private DateTimeFormatPattern? _stylePattern;
    private DateTimeFormatPattern? _adjustedStylePattern;

    /// <summary>
    /// The range patterns of the format record a range was last written with, once one is first written, and the pattern
    /// they were built for.
    /// </summary>
    private DateTimeIntervalFormat? _intervalFormat;
    private DateTimeFormatPattern? _intervalFormatPattern;

    /// <summary>
    /// The runs <see cref="_hostNames"/> were read for, and a host provider's names per run of them; and the same for
    /// the other patterns it writes (its range patterns, the style a Temporal value adjusts it to), a few at most.
    /// </summary>
    private DateTimePatternRun[]? _hostNamesRuns;
    private string[]?[]? _hostNames;
    private List<(DateTimePatternRun[] Runs, string[]?[]? Names)>? _rangeHostNames;

    /// <summary>Which of that pattern's date fields the value this formatter writes actually has.</summary>
    private readonly DateStyleFields _dateStyleFields;

    internal string Locale { get; }
    internal string? Calendar { get; }
    internal string NumberingSystem => _numberingSystem.Name;

    /// <summary>The numbering system resolved once at construction, digits and all.</summary>
    internal Data.ResolvedNumberingSystem ResolvedNumberingSystem => _numberingSystem;
    internal string? TimeZone { get; }

    /// <summary>
    /// The hour cycle <c>hour12</c>, the <c>hourCycle</c> option or the <c>-u-hc-</c> keyword decided, or null
    /// when none of them did. A formatter derived from this one is handed this, not <see cref="ResolvedHourCycle"/>,
    /// so it reads the locale's default only if it writes an hour.
    /// </summary>
    internal string? HourCycle { get; }

    /// <summary>The locale's own hour cycle, looked up the first time a null <see cref="HourCycle"/> needs it.</summary>
    private string? _localeHourCycle;

    /// <summary>
    /// The hc of https://tc39.es/ecma402/#sec-createdatetimeformat: <see cref="HourCycle"/>, or when that is
    /// null, <c>resolvedLocaleData.[[hourCycle]]</c> — the CLDR provider's preferred cycle for the locale, which
    /// is <c>getHourCycles()[0]</c> of the same locale. <c>resolvedOptions()</c> reports it and every lane
    /// that writes an hour - format, formatToParts and formatRange - writes with it, so the two cannot disagree.
    /// </summary>
    /// <remarks>
    /// The provider is asked about the data locale, as the constructor asks it for <c>hour12</c>: <see cref="Locale"/>
    /// with the <c>-u-ca-</c> and <c>-u-nu-</c> keywords the formatter kept taken off again.
    /// </remarks>
    internal string ResolvedHourCycle
        => HourCycle ?? (_localeHourCycle ??= IntlUtilities.GetLocaleHourCycles(_engine, UnicodeExtension.RemoveSequence(Locale))[0]);

    internal string? DateStyle { get; }
    internal string? TimeStyle { get; }
    internal string? Weekday { get; }
    internal string? Era { get; }
    internal string? Year { get; }
    internal string? Month { get; }
    internal string? Day { get; }
    internal string? DayPeriod { get; }
    internal string? Hour { get; }
    internal string? Minute { get; }
    internal string? Second { get; }
    internal int? FractionalSecondDigits { get; }
    internal string? TimeZoneName { get; }
    internal bool HasExplicitFormatComponents { get; }
    internal DateTimeFormatInfo DateTimeFormatInfo { get; }
    internal CultureInfo CultureInfo { get; }

    /// <summary>
    /// Gets the CLDR provider from engine options.
    /// </summary>
    private ICldrProvider CldrProvider => _engine.Options.Intl.CldrProvider;

    /// <summary>
    /// The resolved calendar's own month names, one array per textual style, asked for once each and only by
    /// a formatter that writes one. An empty array is "asked, and there are none".
    /// </summary>
    private string[][]? _calendarMonthNames;

    /// <summary>
    /// A host provider's name for month <paramref name="month"/> of the calendar this formatter resolved, or null when
    /// it has none and the calendar's CLDR name (<see cref="FormatMonth"/>) stands.
    /// </summary>
    /// <remarks>
    /// <para>
    /// https://tc39.es/ecma402/#table-datetimeformat-components makes <c>"long"</c>, <c>"short"</c> and
    /// <c>"narrow"</c> textual, and a formatter is not free to answer one of them with a number. For a
    /// calendar counting the Gregorian months the name is the locale's own and no lookup happens here — the
    /// pattern's CLDR name, or a host's (<see cref="GetHostNames"/>). For a calendar counting months of its own the name
    /// is the calendar's CLDR name (<see cref="Data.DateTimeCalendarPatternData"/>), unless the host answers
    /// <see cref="ICldrProvider.GetMonthNames"/> for the calendar, which is what it takes its <c>calendar</c> argument for.
    /// </para>
    /// <para>
    /// The host's array is indexed by the calendar's month number, so it is as long as that calendar's year: thirteen
    /// for Coptic, Ethiopic and a Hebrew or Chinese leap year. A month the array is too short for takes CLDR's name, and
    /// so does an empty one; a calendar the data does not carry keeps its number.
    /// </para>
    /// </remarks>
    private string? CalendarMonthName(int month, string? style)
    {
        var index = style switch
        {
            "long" => 0,
            "short" => 1,
            "narrow" => 2,
            _ => -1
        };

        if (index < 0 || month < 1 || AvailableCalendars.UsesGregorianMonths(Calendar))
        {
            return null;
        }

        var cache = _calendarMonthNames ??= new string[3][];
        var names = cache[index];
        if (names is null)
        {
            names = CldrProvider.GetMonthNames(Locale, style!, Calendar) ?? [];
            cache[index] = names;
        }

        return month <= names.Length && names[month - 1].Length > 0 ? names[month - 1] : null;
    }

    /// <summary>
    /// Formats a date according to the formatter's locale and options.
    /// </summary>
    /// <param name="dateTime">The .NET DateTime to format</param>
    /// <param name="originalYear">Optional original JavaScript year (for dates outside .NET DateTime range)</param>
    /// <param name="isPlain">If true, skip timezone conversion (for plain Temporal types)</param>
    internal string Format(DateTime dateTime, int? originalYear = null, bool isPlain = false)
    {
        // https://tc39.es/ecma402/#sec-formatdatetime is the concatenation of the very list
        // https://tc39.es/ecma402/#sec-formatdatetimetoparts walks, so every lane - component bag, dateStyle and
        // timeStyle, the lunisolar calendars - writes its parts once and format() joins them: there is one
        // decomposition, not two that drift.
        var parts = FormatToParts(dateTime, originalYear, isPlain);
        if (parts.Count == 1)
        {
            return parts[0].Value;
        }

        var builder = new ValueStringBuilder(stackalloc char[64]);
        foreach (var part in parts)
        {
            builder.Append(part.Value);
        }

        return builder.ToString();
    }

    /// <summary>
    /// The wall-clock time of an instant in a named or offset time zone, from the UTC offset the engine's time zone
    /// provider gives that zone there: the resolution <c>Temporal</c> uses, IANA names on .NET Framework included.
    /// </summary>
    private DateTime ConvertToTimeZone(DateTime dateTime, string timeZoneId)
    {
        if (dateTime.Kind == DateTimeKind.Local)
        {
            dateTime = dateTime.ToUniversalTime();
        }

        var epochNanoseconds = EpochNanosecondsOf(dateTime);
        long offsetNanoseconds;
        try
        {
            offsetNanoseconds = _engine.Options.Temporal.TimeZoneProvider.GetOffsetNanosecondsFor(timeZoneId, epochNanoseconds);
        }
        catch (ArgumentException)
        {
            // The constructor accepts only a zone the provider resolves, so this is a provider that changed its mind;
            // a RangeError a script can catch, never the UTC wall clock passed off as this zone's.
            Throw.RangeError(_engine.Realm, $"Invalid time zone: {timeZoneId}");
            return default;
        }

        // Apply the offset, saturating rather than throwing: the last instant DateTime can hold has no DateTime to
        // land on once a positive offset is added, and Add answers that with an ArgumentOutOfRangeException - a CLR
        // exception, which leaves engine.Evaluate without ever reaching a script try/catch.
        var shiftedTicks = dateTime.Ticks + offsetNanoseconds / 100;
        if (shiftedTicks < DateTime.MinValue.Ticks)
        {
            shiftedTicks = DateTime.MinValue.Ticks;
        }
        else if (shiftedTicks > DateTime.MaxValue.Ticks)
        {
            shiftedTicks = DateTime.MaxValue.Ticks;
        }

        return new DateTime(shiftedTicks, DateTimeKind.Unspecified);
    }

    private static BigInteger EpochNanosecondsOf(DateTime dateTime) => (BigInteger) (dateTime.Ticks - DateConstructor.Epoch.Ticks) * 100;

    private static readonly BigInteger NanosecondsPerYear = (BigInteger) TimeSpan.FromDays(365).Ticks * 100;

    /// <summary>
    /// Whether <paramref name="instant"/> (UTC) is summer time in the named zone - https://tc39.es/ecma402/#sec-tolocaltime's
    /// [[InDST]] - by the engine's time zone provider, the one whose offset the formatter writes the time in, so a name
    /// and its time agree. Where that offset is the one the zone's .NET rules give - the default provider's always is, and
    /// so is a provider's that changes no offset - those rules say. Otherwise the provider's own offsets and transitions
    /// decide: an instant is summer time when its offset exceeds the offsets on both sides of the transitions around it
    /// and those are under a year apart - a summer, or Morocco's year between two Ramadans, and not a standard offset a
    /// zone moved to, as Volgograd did from 2018 to 2020.
    /// </summary>
    private bool IsDaylightSavingTime(string timeZoneId, DateTime instant)
    {
        var provider = _engine.Options.Temporal.TimeZoneProvider;
        DefaultTimeZoneProvider.TryFindTimeZone(timeZoneId, out var timeZoneInfo);
        if (ReferenceEquals(provider, DefaultTimeZoneProvider.Instance))
        {
            return timeZoneInfo is not null && IsDaylightSavingTime(timeZoneInfo, instant);
        }

        try
        {
            var at = EpochNanosecondsOf(instant);
            var offset = provider.GetOffsetNanosecondsFor(timeZoneId, at);
            if (timeZoneInfo is not null && offset == timeZoneInfo.GetUtcOffset(instant).Ticks * 100)
            {
                return IsDaylightSavingTime(timeZoneInfo, instant);
            }

            // A transition at the instant itself starts the interval the instant is in.
            if (provider.GetPreviousTransition(timeZoneId, at + 1) is not { } previous
                || provider.GetNextTransition(timeZoneId, at) is not { } next
                || next - previous >= NanosecondsPerYear)
            {
                return false;
            }

            return offset > provider.GetOffsetNanosecondsFor(timeZoneId, previous - 1)
                   && offset > provider.GetOffsetNanosecondsFor(timeZoneId, next);
        }
        catch (ArgumentException)
        {
            // The format already took this zone's offset from the provider; a name is no reason to fail it now.
            return false;
        }
    }

    // Per zone, its adjustment rules whose daylight saving time is negative: tzdata's own data gives Europe/Dublin Irish
    // Standard Time as its standard time and its winters' GMT as "daylight", and .NET on a system built from that data
    // reports it so: on Linux, a rule per winter and none for the summers between. CLDR, as .NET's Windows data, names
    // the summer the daylight time, so within such winters and between them the flag is read the other way round. Most
    // zones have none, which costs one lookup.
    private static readonly ConditionalWeakTable<TimeZoneInfo, TimeZoneInfo.AdjustmentRule[]> NegativeDaylightRules = new();

    /// <summary>
    /// Whether <paramref name="instant"/> is summer time in <paramref name="zone"/>, as CLDR's names have it: exactly, for an
    /// instant in UTC; for a value given as the zone's own local time, an hour a change of clocks repeats counts as standard
    /// time.
    /// </summary>
    private static bool IsDaylightSavingTime(TimeZoneInfo zone, DateTime instant)
    {
        var isDst = zone.IsDaylightSavingTime(instant.Kind == DateTimeKind.Utc ? instant : DateTime.SpecifyKind(instant, DateTimeKind.Unspecified));
        var negative = NegativeDaylightRules.GetValue(zone, static z => System.Array.FindAll(z.GetAdjustmentRules(), static rule => rule.DaylightDelta < TimeSpan.Zero));
        if (negative.Length > 0)
        {
            // The instant is in such a winter, or in a summer between two of them, each within a year of it.
            var day = (instant.Kind == DateTimeKind.Utc ? TimeZoneInfo.ConvertTimeFromUtc(instant, zone) : instant).Date;
            var yearBefore = day.Year > 1 ? day.AddYears(-1) : DateTime.MinValue;
            var yearAfter = day.Year < 9999 ? day.AddYears(1) : DateTime.MaxValue;
            bool winterBefore = false, winterAfter = false;
            foreach (var rule in negative)
            {
                if (rule.DateStart <= day && day <= rule.DateEnd)
                {
                    return !isDst;
                }

                winterBefore |= rule.DateEnd < day && yearBefore <= rule.DateEnd;
                winterAfter |= day < rule.DateStart && rule.DateStart <= yearAfter;
            }

            if (winterBefore && winterAfter)
            {
                return !isDst;
            }
        }

        return isDst;
    }

    // ICU names a zone with no daylight saving time around an instant - none at it, nor within 184 days either side - by its
    // standard name where a generic one is asked for (TimeZoneGenericNames::formatGenericNonLocationName): Arizona is
    // Mountain Standard Time, not Mountain Time. It is read at the instant and every 23 days to 184 days either side, which
    // finds a summer as short as Fiji's nine weeks of 2019.
    private static readonly int[] DaylightSavingTimeProbeDays = [0, -23, 23, -46, 46, -69, 69, -92, 92, -115, 115, -138, 138, -161, 161, -184, 184];

    private bool ObservesDaylightSavingTime(string timeZoneId, DateTime instant)
    {
        foreach (var days in DaylightSavingTimeProbeDays)
        {
            if (TryAddDays(instant, days, out var at) && IsDaylightSavingTime(timeZoneId, at))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ObservesDaylightSavingTime(TimeZoneInfo zone, DateTime instant)
    {
        foreach (var days in DaylightSavingTimeProbeDays)
        {
            if (TryAddDays(instant, days, out var at) && IsDaylightSavingTime(zone, at))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryAddDays(DateTime value, int days, out DateTime result)
    {
        var ticks = value.Ticks + days * TimeSpan.TicksPerDay;
        if (ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks)
        {
            result = default;
            return false;
        }

        result = new DateTime(ticks, value.Kind);
        return true;
    }

    /// <summary>
    /// Parses an offset timezone string like "+03:00" or "-07:30" and returns the TimeSpan offset.
    /// </summary>
    private static TimeSpan? TryParseOffset(string timeZoneId)
    {
        if (string.IsNullOrEmpty(timeZoneId) || timeZoneId.Length != 6)
        {
            return null;
        }

        var sign = timeZoneId[0];
        if (sign != '+' && sign != '-')
        {
            return null;
        }

        if (timeZoneId[3] != ':')
        {
            return null;
        }

        // Parse hours and minutes using direct character parsing for compatibility
        if (!char.IsDigit(timeZoneId[1]) || !char.IsDigit(timeZoneId[2]) ||
            !char.IsDigit(timeZoneId[4]) || !char.IsDigit(timeZoneId[5]))
        {
            return null;
        }

        var hours = (timeZoneId[1] - '0') * 10 + (timeZoneId[2] - '0');
        var minutes = (timeZoneId[4] - '0') * 10 + (timeZoneId[5] - '0');

        var totalMinutes = hours * 60 + minutes;
        if (sign == '-')
        {
            totalMinutes = -totalMinutes;
        }

        return TimeSpan.FromMinutes(totalMinutes);
    }

    /// <summary>
    /// Gets the era name for a date based on the calendar and style.
    /// Returns null for calendars that don't have eras (chinese, dangi).
    /// </summary>
    /// <param name="dateTime">The .NET DateTime (may be clamped for dates outside .NET range)</param>
    /// <param name="calendar">The calendar type</param>
    /// <param name="style">The era style (long, short, narrow)</param>
    /// <param name="originalYear">The original JavaScript year (for dates outside .NET DateTime range)</param>
    private string? GetEraName(DateTime dateTime, string calendar, string style, int? originalYear = null)
    {
        // Chinese and Dangi calendars don't use eras
        if (string.Equals(calendar, "chinese", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(calendar, "dangi", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // Get era names from CLDR provider if available
        var eraNames = CldrProvider.GetEraNames(Locale, style, calendar);

        // Use original year for era calculation if the date was clamped
        var effectiveYear = originalYear ?? dateTime.Year;

        return calendar.ToLowerInvariant() switch
        {
            "gregory" or "iso8601" => GetGregorianEra(effectiveYear, style, eraNames),
            "japanese" => GetJapaneseEra(dateTime, effectiveYear, style, eraNames),
            "roc" => GetRocEra(effectiveYear, style, eraNames),
            "buddhist" => GetBuddhistEra(style, eraNames),
            "hebrew" => GetHebrewEra(style, eraNames),
            "persian" => GetPersianEra(style, eraNames),
            "indian" => GetIndianEra(style, eraNames),
            "ethiopic" => GetEthiopicEra(effectiveYear, style, eraNames),
            "ethioaa" => GetEthioAaEra(style, eraNames),
            "coptic" => GetCopticEra(effectiveYear, style, eraNames),
            "islamic" or "islamic-civil" or "islamic-tbla" or "islamic-umalqura" => GetIslamicEra(effectiveYear, dateTime, style, eraNames),
            _ => GetGregorianEra(effectiveYear, style, eraNames) // Default to Gregorian
        };
    }

    /// <summary>
    /// Whether the date <paramref name="year"/> names, taking its month and day from
    /// <paramref name="dateTime"/>, falls on or after the given proleptic Gregorian date.
    ///
    /// The year has to come in separately because <paramref name="dateTime"/> may be standing on a
    /// representative year — congruent to the real one mod 400, so its month, day and weekday are the
    /// real ones and its year is not. Every era boundary here is an absolute date, so comparing against
    /// the substitute's year answers about a year 275760 years away from the one asked about. It used to
    /// happen to work, because the clamp this replaces put such a value on year 9999 or year 1, which
    /// is on the right side of every one of these boundaries by accident.
    /// </summary>
    private static bool IsOnOrAfter(int year, DateTime dateTime, int boundaryYear, int boundaryMonth, int boundaryDay)
    {
        if (year != boundaryYear)
        {
            return year > boundaryYear;
        }

        // A year DateTime can hold is never substituted, so within the boundary year the month and day
        // beside it are the real ones.
        return dateTime.Month > boundaryMonth || (dateTime.Month == boundaryMonth && dateTime.Day >= boundaryDay);
    }

    private static string GetGregorianEra(int year, string style, string[]? eraNames)
    {
        var isAD = year > 0;
        if (eraNames != null && eraNames.Length >= 2)
        {
            return isAD ? eraNames[1] : eraNames[0];
        }
        // Fallback era names
        return style switch
        {
            "long" => isAD ? "Anno Domini" : "Before Christ",
            "short" => isAD ? "AD" : "BC",
            "narrow" => isAD ? "A" : "B",
            _ => isAD ? "AD" : "BC"
        };
    }

    private static string GetJapaneseEra(DateTime dateTime, int effectiveYear, string style, string[]? eraNames)
    {
        // Japanese era calculation
        // Reiwa: 2019-05-01 onwards
        // Heisei: 1989-01-08 to 2019-04-30
        // Showa: 1926-12-25 to 1989-01-07
        // Taisho: 1912-07-30 to 1926-12-24
        // Meiji: 1868-01-25 to 1912-07-29
        // Before Meiji

        // Determine era index and get name based on style
        // For Japanese eras, short and long use the same full name
        var isNarrow = string.Equals(style, "narrow", StringComparison.Ordinal);

        if (IsOnOrAfter(effectiveYear, dateTime, 2019, 5, 1))
        {
            return isNarrow ? "R" : "Reiwa";
        }

        if (IsOnOrAfter(effectiveYear, dateTime, 1989, 1, 8))
        {
            return isNarrow ? "H" : "Heisei";
        }

        if (IsOnOrAfter(effectiveYear, dateTime, 1926, 12, 25))
        {
            return isNarrow ? "S" : "Shōwa";
        }

        if (IsOnOrAfter(effectiveYear, dateTime, 1912, 7, 30))
        {
            return isNarrow ? "T" : "Taishō";
        }

        if (IsOnOrAfter(effectiveYear, dateTime, 1868, 1, 25))
        {
            return isNarrow ? "M" : "Meiji";
        }

        // Before Meiji - use Gregorian era based on the effective year
        return effectiveYear > 0 ? "AD" : "BC";
    }

    private static string GetRocEra(int year, string style, string[]? eraNames)
    {
        // Republic of China calendar: year 1 = 1912 CE
        // Note: eraNames from CLDR are Gregorian, not ROC-specific, so we use hardcoded values
        var isAfter1912 = year >= 1912;
        return style switch
        {
            "long" => isAfter1912 ? "Minguo" : "Before R.O.C.",
            "short" => isAfter1912 ? "Minguo" : "Before R.O.C.",
            "narrow" => isAfter1912 ? "R.O.C." : "B.R.O.C.",
            _ => isAfter1912 ? "Minguo" : "Before R.O.C."
        };
    }

    private static string GetBuddhistEra(string style, string[]? eraNames)
    {
        // Buddhist calendar has single era (BE - Buddhist Era)
        // Note: eraNames from CLDR are Gregorian, not Buddhist-specific
        return style switch
        {
            "long" => "Buddhist Era",
            "short" => "BE",
            "narrow" => "BE",
            _ => "BE"
        };
    }

    private static string GetHebrewEra(string style, string[]? eraNames)
    {
        // Hebrew calendar has single era (AM - Anno Mundi)
        // Note: eraNames from CLDR are Gregorian, not Hebrew-specific
        return style switch
        {
            "long" => "Anno Mundi",
            "short" => "AM",
            "narrow" => "AM",
            _ => "AM"
        };
    }

    private static string GetPersianEra(string style, string[]? eraNames)
    {
        // Persian calendar has single era (AP - Anno Persico)
        // Note: eraNames from CLDR are Gregorian, not Persian-specific
        return style switch
        {
            "long" => "Anno Persico",
            "short" => "AP",
            "narrow" => "AP",
            _ => "AP"
        };
    }

    private static string GetIndianEra(string style, string[]? eraNames)
    {
        // Indian national calendar has single era (Saka)
        // Note: eraNames from CLDR are Gregorian, not Indian-specific
        return style switch
        {
            "long" => "Saka",
            "short" => "Saka",
            "narrow" => "Saka",
            _ => "Saka"
        };
    }

    private static string GetEthiopicEra(int year, string style, string[]? eraNames)
    {
        // Ethiopic has two eras: Anno Mundi (AA) for Ethiopic years ≤ 0, Era of the Incarnation
        // (AM) for Ethiopic years ≥ 1. Ethiopic year 1 starts roughly ISO 8 CE; the easy
        // approximation that suffices here is "ISO year ≥ 8 → AM, otherwise AA".
        var isAm = year >= 8;
        return style switch
        {
            "long" => isAm ? "Era of the Incarnation" : "Anno Mundi",
            "short" => isAm ? "ERA1" : "ERA0",
            "narrow" => isAm ? "ERA1" : "ERA0",
            _ => isAm ? "ERA1" : "ERA0"
        };
    }

    private static string GetEthioAaEra(string style, string[]? eraNames)
    {
        // Ethio-AA (Amete Alem) — single era spanning all years.
        return style switch
        {
            "long" => "Anno Mundi",
            "short" => "ERA0",
            "narrow" => "ERA0",
            _ => "ERA0"
        };
    }

    private static string GetCopticEra(int year, string style, string[]? eraNames)
    {
        // Coptic has a single era (Anno Martyrum / Era of the Martyrs) per the spec; both
        // positive and negative Coptic years use the same era name.
        return style switch
        {
            "long" => "Era of the Martyrs",
            "short" => "AM",
            "narrow" => "AM",
            _ => "AM"
        };
    }

    private static string GetIslamicEra(int year, DateTime dateTime, string style, string[]? eraNames)
    {
        // Islamic has two eras: AH (Anno Hegirae) for dates ≥ 622-07-16 CE Gregorian (the Hijra
        // epoch) and BH (Before Hijra) for earlier dates.
        var isAh = IsOnOrAfter(year, dateTime, 622, 7, 16);
        return style switch
        {
            "long" => isAh ? "Anno Hegirae" : "Before Hijra",
            "short" => isAh ? "AH" : "BH",
            "narrow" => isAh ? "AH" : "BH",
            _ => isAh ? "AH" : "BH"
        };
    }

    /// <summary>
    /// Holds locale-specific date format information.
    /// </summary>
    private readonly struct LocaleDateFormatInfo
    {
        public LocaleDateFormatInfo(string dateOrder, string dateSeparator, bool hasTextualMonth)
        {
            DateOrder = dateOrder;
            DateSeparator = dateSeparator;
            HasTextualMonth = hasTextualMonth;
        }

        /// <summary>Date component order as "Mdy", "dMy", or "yMd".</summary>
        public string DateOrder { get; }
        /// <summary>Separator between date components.</summary>
        public string DateSeparator { get; }
        /// <summary>Whether the month is textual (long, short, narrow) vs numeric.</summary>
        public bool HasTextualMonth { get; }
    }

    /// <summary>
    /// Determines the locale-specific date format order and separator
    /// by parsing the ShortDatePattern from DateTimeFormatInfo. Only the Chinese and Dangi lane reads it
    /// (<see cref="FormatLunisolarComponentsToParts"/>); every other component bag writes a CLDR pattern.
    /// </summary>
    private LocaleDateFormatInfo GetLocaleDateFormat()
    {
        var hasTextualMonth = Month != null && Month is "long" or "short" or "narrow";

        // Derive date order and separator from the locale's ShortDatePattern (e.g., "dd-MM-yyyy", "M/d/yyyy")
        var pattern = CultureInfo.DateTimeFormat.ShortDatePattern;
        var dateOrder = ParseDateOrder(pattern);
        var dateSeparator = hasTextualMonth ? " " : CultureInfo.DateTimeFormat.DateSeparator;

        return new LocaleDateFormatInfo(dateOrder, dateSeparator, hasTextualMonth);
    }

    /// <summary>
    /// Parses a .NET ShortDatePattern to extract the date component order (e.g., "dMy", "Mdy", "yMd").
    /// </summary>
    private static string ParseDateOrder(string pattern)
    {
        var order = new StringBuilder(3);
        foreach (var c in pattern)
        {
            var component = char.ToLowerInvariant(c) switch
            {
                'd' => 'd',
                'm' => 'M',
                'y' => 'y',
                _ => '\0'
            };

            if (component != '\0' && (order.Length == 0 || order[order.Length - 1] != component))
            {
                order.Append(component);
                if (order.Length == 3)
                {
                    break;
                }
            }
        }

        return order.Length == 3 ? order.ToString() : "dMy"; // fallback to DMY
    }

    /// <summary>
    /// A date in this formatter's calendar, for writing it through a pattern: the year, month and day, each null where
    /// the Gregorian one stands (<c>gregory</c>, <c>iso8601</c>, and the month and day of the calendars that count the
    /// Gregorian months), and where the calendar's own CLDR names are written, the position of its month's name and its
    /// era's in them (<see cref="Data.DateTimePatternLocale.GetMonthNames"/>, <see cref="Data.DateTimePatternLocale.GetEraNames"/>),
    /// or -1.
    /// </summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly record struct CalendarFieldValues(int? Year, int? Month, int? Day, int MonthName, int Era);

    /// <summary>
    /// The position of this formatter's calendar in <see cref="Data.DateTimeCalendarPatternData"/>, or -1 for a calendar
    /// written with the Gregorian data; looked up the first time it is needed.
    /// </summary>
    private int CalendarData => _calendarData ??= Data.DateTimeCalendarPatternData.CalendarOf(Calendar);

    private int? _calendarData;

    /// <summary>
    /// For non-ISO/non-Gregorian/non-lunisolar calendars, the calendar's view of the given DateTime. All null for
    /// ISO/Gregorian (the caller falls back to dateTime.Year/Month/Day) and for the lunisolar calendars, which take a
    /// separate code path via ChineseCalendarHelper.
    /// </summary>
    private CalendarFieldValues ResolveCalendarFieldsForFormatting(DateTime dateTime, int? originalYear)
    {
        if (Calendar is null
            || string.Equals(Calendar, "iso8601", StringComparison.OrdinalIgnoreCase)
            || string.Equals(Calendar, "gregory", StringComparison.OrdinalIgnoreCase))
        {
            return new CalendarFieldValues(null, null, null, -1, -1);
        }

        // Lunisolar calendars are handled separately via ChineseCalendarHelper / lunisolarDate.
        if (string.Equals(Calendar, "chinese", StringComparison.OrdinalIgnoreCase)
            || string.Equals(Calendar, "dangi", StringComparison.OrdinalIgnoreCase))
        {
            return new CalendarFieldValues(null, null, null, -1, -1);
        }

        // Simple offset calendars: cheap arithmetic without going through NonIsoCalendars. Only the year is
        // overridden, because only the year differs — https://tc39.es/ecma402/#table-datetimeformat-components
        // makes "long", "short" and "narrow" textual month formats, and a month override is what forced them
        // to a number. Leaving month and day to the Gregorian lane is what makes these calendars write the
        // very name gregory writes, in every style and through both the component and the pattern lane, which
        // is also what ICU does: buddhist, japanese and roc are the Gregorian months under another era.
        var sourceYear = originalYear ?? dateTime.Year;
        if (string.Equals(Calendar, "buddhist", StringComparison.OrdinalIgnoreCase))
        {
            return new CalendarFieldValues(sourceYear + 543, null, null, -1, EraName("0"));
        }

        if (string.Equals(Calendar, "roc", StringComparison.OrdinalIgnoreCase))
        {
            // Year 1 is 1912; a year before it is in the era before the Republic, written 1 - year.
            return new CalendarFieldValues(sourceYear - 1911, null, null, -1, EraName(sourceYear >= 1912 ? "1" : "0"));
        }

        if (string.Equals(Calendar, "japanese", StringComparison.OrdinalIgnoreCase))
        {
            // For Japanese, the displayed year is the era year of whichever era contains the given date, and CLDR's
            // eras 232 to 236 are Meiji to Reiwa. A date before Meiji keeps its Gregorian year and era. The comparisons
            // read sourceYear rather than dateTime.Year for the reason IsOnOrAfter gives: a year outside DateTime's
            // range arrives on a substitute congruent mod 400, whose month and day are real and whose year is not.
            var dt = dateTime;
            if (IsOnOrAfter(sourceYear, dt, 2019, 5, 1))
            {
                return new CalendarFieldValues(sourceYear - 2018, null, null, -1, EraName("236")); // Reiwa
            }

            if (IsOnOrAfter(sourceYear, dt, 1989, 1, 8))
            {
                return new CalendarFieldValues(sourceYear - 1988, null, null, -1, EraName("235")); // Heisei
            }

            if (IsOnOrAfter(sourceYear, dt, 1926, 12, 25))
            {
                return new CalendarFieldValues(sourceYear - 1925, null, null, -1, EraName("234")); // Showa
            }

            if (IsOnOrAfter(sourceYear, dt, 1912, 7, 30))
            {
                return new CalendarFieldValues(sourceYear - 1911, null, null, -1, EraName("233")); // Taisho
            }

            if (IsOnOrAfter(sourceYear, dt, 1868, 1, 25))
            {
                return new CalendarFieldValues(sourceYear - 1867, null, null, -1, EraName("232")); // Meiji
            }

            return new CalendarFieldValues(null, null, null, -1, -1);
        }

        // Other non-ISO calendars go through the full IsoToCalendarDate machinery.
        try
        {
            // With the engine, so a calendar a host ICalendarProvider added is converted by the provider that
            // knows it rather than falling through to the catch below and printing the underlying ISO date.
            var isoDate = new IsoDate(originalYear ?? dateTime.Year, dateTime.Month, dateTime.Day);
            var calDate = NonIsoCalendars.IsoToCalendarDate(Calendar, in isoDate, _engine);
            return new CalendarFieldValues(calDate.Year, calDate.Month, calDate.Day, MonthName(in calDate), EraName(EraKeyOf(in calDate, dateTime, sourceYear)));
        }
        catch
        {
            return new CalendarFieldValues(null, null, null, -1, -1);
        }
    }

    /// <summary>
    /// The position of a month's name among the calendar's CLDR month names, which follow CLDR's month keys: the month
    /// code's number, and in the Hebrew calendar Adar I (<c>M05L</c>) as the sixth, Adar as the seventh and, in a leap
    /// year, Adar II under the key of its own that comes last. -1 for a calendar without CLDR month names.
    /// </summary>
    private int MonthName(in NonIsoCalendars.CalendarDate date)
    {
        if (CalendarData < 0
            || date.MonthCode is not { Length: >= 3 } code
            || code[0] != 'M'
            || !char.IsDigit(code[1])
            || !char.IsDigit(code[2]))
        {
            return -1;
        }

        var number = (code[1] - '0') * 10 + (code[2] - '0');

        if (!string.Equals(Calendar, "hebrew", StringComparison.OrdinalIgnoreCase))
        {
            return code.Length == 3 ? number - 1 : -1;
        }

        if (code.Length == 4)
        {
            return number == 5 ? 5 : -1;
        }

        return number switch
        {
            <= 5 => number - 1,
            6 => date.InLeapYear ? 13 : 6,
            _ => number,
        };
    }

    /// <summary>
    /// CLDR's era key for a date of one of the calendars counting their own months: the era before the epoch where the
    /// calendar has one, and otherwise its only era.
    /// </summary>
    private string? EraKeyOf(in NonIsoCalendars.CalendarDate date, DateTime dateTime, int year)
    {
        if (string.Equals(Calendar, "ethiopic", StringComparison.OrdinalIgnoreCase))
        {
            // The Era of the Incarnation from its year 1; the Era of the World before it.
            return date.Year > 0 ? "1" : "0";
        }

        if (string.Equals(Calendar, "coptic", StringComparison.OrdinalIgnoreCase))
        {
            // CLDR names the Era of the Martyrs only.
            return "1";
        }

        if (Calendar is not null && Calendar.StartsWith("islamic", StringComparison.OrdinalIgnoreCase))
        {
            // Anno Hegirae from the Hijra, 622-07-16; Before Hijrah before it.
            return IsOnOrAfter(year, dateTime, 622, 7, 16) ? "0" : "1";
        }

        return "0";
    }

    /// <summary>The position of the era with CLDR key <paramref name="key"/> among the calendar's era names, or -1.</summary>
    private int EraName(string? key)
    {
        var index = CalendarData;
        if (index < 0 || key is null)
        {
            return -1;
        }

        var keys = Data.DateTimeCalendarPatternData.Shared.EraKeys(index);
        for (var i = 0; i < keys.Length; i++)
        {
            if (string.Equals(keys[i], key, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    private void AddLunisolarMonthPart(ChineseCalendarHelper.ChineseCalendarDate lunisolarDate, List<DateTimePart> result, ref bool hasDate, string separator)
    {
        if (result.Count > 0 && hasDate)
        {
            result.Add(new DateTimePart("literal", separator));
        }

        var chineseMonth = lunisolarDate.Month;
        var monthValue = Month switch
        {
            "numeric" => chineseMonth.ToString(CultureInfo),
            "2-digit" => chineseMonth.ToString("D2", CultureInfo),
            // A lunisolar month has a name — ICU writes "Twelfth Month" — and Jint ships none, so the
            // number stands unless a host answers for the calendar.
            "long" or "short" or "narrow" => CalendarMonthName(chineseMonth, Month) ?? chineseMonth.ToString(CultureInfo),
            _ => chineseMonth.ToString("D2", CultureInfo)
        };

        result.Add(new DateTimePart("month", monthValue));
        hasDate = true;
    }

    private void AddLunisolarDayPart(ChineseCalendarHelper.ChineseCalendarDate lunisolarDate, List<DateTimePart> result, ref bool hasDate, string separator)
    {
        if (result.Count > 0 && hasDate)
        {
            result.Add(new DateTimePart("literal", separator));
        }

        var chineseDay = lunisolarDate.Day;
        var dayValue = Day switch
        {
            "numeric" => chineseDay.ToString(CultureInfo),
            _ => chineseDay.ToString("D2", CultureInfo)
        };

        result.Add(new DateTimePart("day", dayValue));
        hasDate = true;
    }

    private void AddLunisolarYearPart(ChineseCalendarHelper.ChineseCalendarDate lunisolarDate, List<DateTimePart> result, ref bool hasDate, string separator, bool hasTextualMonth)
    {
        if (result.Count > 0 && hasDate)
        {
            // For textual month format, use ", " before year if it comes last
            var actualSeparator = hasTextualMonth ? ", " : separator;
            result.Add(new DateTimePart("literal", actualSeparator));
        }

        // Chinese and Dangi dates write relatedYear and yearName instead of year
        var relatedYear = lunisolarDate.RelatedYear;

        // Check locale for formatting - zh locale uses "年" suffix
        var lang = IntlUtilities.GetLanguageSubtag(Locale).ToLowerInvariant();
        var isChineseLocale = string.Equals(lang, "zh", StringComparison.Ordinal);

        var relatedYearValue = Year switch
        {
            "2-digit" => (relatedYear % 100).ToString("00", CultureInfo),
            _ => relatedYear.ToString(CultureInfo)
        };
        result.Add(new DateTimePart("relatedYear", relatedYearValue));

        // The yearName part: the sexagenary cycle name (干支)
        result.Add(new DateTimePart("yearName", lunisolarDate.YearName));

        if (isChineseLocale)
        {
            result.Add(new DateTimePart("literal", "年"));
        }

        hasDate = true;
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-formatdatetimepattern step 15.g — the <c>ampm</c> field of a pattern is
    /// "an ILD String representing post meridiem / ante meridiem", not those words, and Annex A lists
    /// "am/pm indicators" among the implementation- and locale-dependent behaviours. This is the same data the
    /// component lane's <c>tt</c> pattern letter renders through: the designators on this formatter's own
    /// <see cref="DateTimeFormatInfo"/>, which a host <see cref="ICldrProvider.GetDayPeriods"/> has already
    /// had its say over.
    /// </summary>
    private string GetDayPeriod(int hour)
    {
        return hour < 12 ? DateTimeFormatInfo.AMDesignator : DateTimeFormatInfo.PMDesignator;
    }

    /// <summary>
    /// Computes the formatted hour value based on <see cref="ResolvedHourCycle"/>, the cycle
    /// <c>resolvedOptions()</c> reports: h11=0-11 (12hr), h12=1-12 (12hr), h23=0-23 (24hr), h24=1-24 (24hr).
    /// 24-hour formats always pad to 2 digits; 12-hour formats pad only for the "2-digit" option.
    /// </summary>
    /// <param name="hour">The 0-23 hour value</param>
    /// <param name="hourStr">Output: formatted hour string</param>
    /// <param name="use12Hour">Output: whether 12-hour format is used (needs AM/PM)</param>
    /// <param name="padByDefault">If true, always pad h23/h24 hours (used by style-based formatting)</param>
    private void ComputeHourValue(int hour, out string hourStr, out bool use12Hour, bool padByDefault = false)
    {
        int hourValue;
        var hourCycle = ResolvedHourCycle;

        if (string.Equals(hourCycle, "h11", StringComparison.Ordinal))
        {
            hourValue = hour % 12; // 0-11
            use12Hour = true;
        }
        else if (string.Equals(hourCycle, "h24", StringComparison.Ordinal))
        {
            hourValue = hour == 0 ? 24 : hour; // 1-24
            use12Hour = false;
        }
        else if (string.Equals(hourCycle, "h23", StringComparison.Ordinal))
        {
            hourValue = hour; // 0-23
            use12Hour = false;
        }
        else
        {
            hourValue = hour % 12 == 0 ? 12 : hour % 12; // h12: 1-12
            use12Hour = true;
        }

        // Per ECMA-402: 24-hour formats (h23, h24) always pad to 2 digits.
        // 12-hour formats only pad when Hour option is "2-digit".
        var pad = !use12Hour || string.Equals(Hour, "2-digit", StringComparison.Ordinal);
        hourStr = pad ? hourValue.ToString("D2", CultureInfo.InvariantCulture) : hourValue.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Returns the formatted parts with their types for formatToParts.
    /// </summary>
    /// <param name="dateTime">The .NET DateTime to format</param>
    /// <param name="originalYear">Optional original JavaScript year (for dates outside .NET DateTime range)</param>
    /// <param name="isPlain">If true, skip timezone conversion (for plain Temporal types)</param>
    internal List<DateTimePart> FormatToParts(DateTime dateTime, int? originalYear = null, bool isPlain = false)
    {
        // For plain Temporal types (isPlain=true), skip timezone conversion
        var instant = dateTime;
        if (!isPlain)
        {
            dateTime = ToFormatterTimeZone(dateTime, ref originalYear, out instant);
        }

        return FormatLocalToParts(dateTime, instant, originalYear, isPlain);
    }

    /// <summary>
    /// The wall-clock time of <paramref name="dateTime"/> in this formatter's time zone, or the engine's default one, and
    /// in <paramref name="instant"/> the instant it shows, in UTC: https://tc39.es/ecma402/#sec-tolocaltime, whose
    /// [[InDST]] a zone's name is chosen by - the wall clock alone cannot tell, in the hour a change of clocks repeats. A
    /// value the engine's zone does not convert is already its local time, and is passed on as it is.
    /// </summary>
    private DateTime ToFormatterTimeZone(DateTime dateTime, ref int? originalYear, out DateTime instant)
    {
        var beforeConversion = dateTime;
        instant = dateTime;
        if (TimeZone != null)
        {
            // ConvertToTimeZone reads anything but a local time as UTC.
            instant = dateTime.Kind == DateTimeKind.Local ? dateTime.ToUniversalTime() : DateTime.SpecifyKind(dateTime, DateTimeKind.Utc);
            dateTime = ConvertToTimeZone(dateTime, TimeZone);
        }
        else if (dateTime.Kind == DateTimeKind.Utc)
        {
            // No explicit timezone: convert UTC to engine's default timezone
            var defaultTz = _engine.Options.TimeSystem.DefaultTimeZone;
            dateTime = TimeZoneInfo.ConvertTimeFromUtc(dateTime, defaultTz);
        }

        // A conversion can carry the representative date over a year boundary - an instant just
        // after midnight on 1 January in a zone behind UTC belongs to the previous year - and
        // originalYear names the year of the value that went in. Move it by what the substitute
        // moved by, so the printed year is the one the wall clock is actually in.
        if (originalYear.HasValue && dateTime.Year != beforeConversion.Year)
        {
            originalYear += dateTime.Year - beforeConversion.Year;
        }

        return dateTime;
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-formatdatetimetoparts for a wall-clock time already in the formatter's time zone.
    /// </summary>
    private List<DateTimePart> FormatLocalToParts(DateTime dateTime, DateTime instant, int? originalYear, bool isPlain)
    {
        List<DateTimePart> result;
        if (IsLunisolarCalendar)
        {
            result = new List<DateTimePart>();
            if (DateStyle != null || TimeStyle != null)
            {
                FormatLunisolarStyleToParts(dateTime, instant, result, isPlain);
            }
            else
            {
                FormatLunisolarComponentsToParts(dateTime, instant, result);
            }
        }
        else
        {
            // A component bag and a dateStyle/timeStyle alike write the pattern of their format record, one part per run.
            var pattern = DateStyle is null && TimeStyle is null ? GetComponentPattern() : GetStylePattern(isPlain);
            result = new List<DateTimePart>(pattern.Runs.Length);
            FormatPatternToParts(pattern, dateTime, instant, result, originalYear);
        }

        FinishParts(result);
        return result;
    }

    /// <summary>
    /// Writes [[NumberingSystem]]'s digits over every field, and nothing else: https://tc39.es/ecma402/#sec-formatdatetimepattern
    /// copies a "literal" through untouched, and the numbering system reaches a field's value only, through the
    /// FormatNumeric calls. The one separator this formatter writes itself, before a fractional second, is
    /// already the numbering system's. U+202F becomes a plain space in every part of every lane, so that
    /// format(), which is the concatenation of these parts, and formatToParts() never disagree.
    /// </summary>
    private void FinishParts(List<DateTimePart> result)
    {
        var rewritesDigits = _numberingSystem.RewritesDigits;
        for (var i = 0; i < result.Count; i++)
        {
            var part = result[i];
            var value = DateTimeFormatPattern.NormalizeSpaces(part.Value);
            if (rewritesDigits && !string.Equals(part.Type, "literal", StringComparison.Ordinal))
            {
                value = _numberingSystem.TransliterateDigitsOnly(value);
            }

            if (!ReferenceEquals(value, part.Value))
            {
                result[i] = new DateTimePart(part.Type, value);
            }
        }
    }

    /// <summary>
    /// A Chinese or Dangi date's <c>dateStyle</c> and <c>timeStyle</c>, which write a related year and a year name where a
    /// pattern has a year and so are not written through a CLDR pattern. Unchanged by the move of every other calendar's
    /// styles onto CLDR.
    /// </summary>
    private void FormatLunisolarStyleToParts(DateTime dateTime, DateTime instant, List<DateTimePart> result, bool isPlain)
    {
        var hasDate = DateStyle != null;
        var hasTime = TimeStyle != null;

        if (hasDate)
        {
            // A lunisolar date is not a run of pattern fields: it writes relatedYear and yearName where a
            // pattern has a year, so it keeps the shape it had.
            var lunisolarDate = string.Equals(Calendar, "chinese", StringComparison.OrdinalIgnoreCase)
                ? ChineseCalendarHelper.GetChineseDate(dateTime)
                : ChineseCalendarHelper.GetDangiDate(dateTime);

            var isFull = string.Equals(DateStyle, "full", StringComparison.Ordinal);
            if (isFull && _dateStyleFields == DateStyleFields.All)
            {
                result.Add(new DateTimePart("weekday", dateTime.ToString("dddd", CultureInfo)));
                result.Add(new DateTimePart("literal", ", "));
            }

            AddLunisolarDateParts(
                result,
                lunisolarDate,
                textualMonth: isFull || string.Equals(DateStyle, "long", StringComparison.Ordinal),
                shortFormat: string.Equals(DateStyle, "short", StringComparison.Ordinal));
        }

        if (hasDate && hasTime)
        {
            result.Add(new DateTimePart("literal", ", "));
        }

        if (hasTime)
        {
            FormatTimeStyleToParts(dateTime, instant, result, isPlain);
        }
    }

    /// <summary>
    /// Adds date parts for Chinese/Dangi lunisolar calendars.
    /// </summary>
    private void AddLunisolarDateParts(List<DateTimePart> result, ChineseCalendarHelper.ChineseCalendarDate date, bool textualMonth, bool shortFormat = false)
    {
        var lang = IntlUtilities.GetLanguageSubtag(Locale).ToLowerInvariant();
        var isChineseLocale = string.Equals(lang, "zh", StringComparison.Ordinal);

        // Month
        result.Add(new DateTimePart("month", date.Month.ToString(CultureInfo)));

        // Day - a year-month has none, and writing one fills it from the reference value.
        if (_dateStyleFields != DateStyleFields.YearMonth)
        {
            result.Add(new DateTimePart("literal", "/"));
            result.Add(new DateTimePart("day", date.Day.ToString(CultureInfo)));
        }

        // Year - a month-day has none, for the same reason.
        if (_dateStyleFields == DateStyleFields.MonthDay)
        {
            return;
        }

        result.Add(new DateTimePart("literal", "/"));

        // Use relatedYear and yearName for lunisolar calendars
        if (shortFormat)
        {
            result.Add(new DateTimePart("relatedYear", (date.RelatedYear % 100).ToString("D2", CultureInfo)));
        }
        else
        {
            result.Add(new DateTimePart("relatedYear", date.RelatedYear.ToString(CultureInfo)));
        }

        // Add yearName for Chinese locale
        if (isChineseLocale && !shortFormat)
        {
            result.Add(new DateTimePart("yearName", date.YearName));
            result.Add(new DateTimePart("literal", "年"));
        }
    }

    /// <summary>
    /// The time half of a Chinese or Dangi formatter's styles, as it was before the other calendars' styles moved onto
    /// CLDR's <c>timeFormats</c>: hour, minute, the second but for <c>short</c>, the culture's am/pm and a zone.
    /// </summary>
    private void FormatTimeStyleToParts(DateTime dateTime, DateTime instant, List<DateTimePart> result, bool isPlain)
    {
        var style = TimeStyle;
        ComputeHourValue(dateTime.Hour, out var hourStr, out var use12Hour, padByDefault: true);

        // Hour
        result.Add(new DateTimePart("hour", hourStr));

        // Minute (always for time styles)
        result.Add(new DateTimePart("literal", ":"));
        result.Add(new DateTimePart("minute", dateTime.Minute.ToString("D2", CultureInfo)));

        // Second (for medium, long, full)
        if (!string.Equals(style, "short", StringComparison.Ordinal))
        {
            result.Add(new DateTimePart("literal", ":"));
            result.Add(new DateTimePart("second", dateTime.Second.ToString("D2", CultureInfo)));
        }

        // Day period (AM/PM) for 12-hour format, from the same locale data the component lane's "tt" reads
        if (use12Hour)
        {
            var dayPeriodName = GetDayPeriod(dateTime.Hour);
            if (dayPeriodName.Length > 0)
            {
                result.Add(new DateTimePart("literal", " "));
                result.Add(new DateTimePart("dayPeriod", dayPeriodName));
            }
        }

        // Time zone name (for long and full) - omit for plain Temporal types
        if (!isPlain)
        {
            if (string.Equals(style, "full", StringComparison.Ordinal))
            {
                result.Add(new DateTimePart("literal", " "));
                result.Add(new DateTimePart("timeZoneName", GetTimeZoneDisplayName(dateTime, instant, longName: true, generic: false)));
            }
            else if (string.Equals(style, "long", StringComparison.Ordinal))
            {
                result.Add(new DateTimePart("literal", " "));
                result.Add(new DateTimePart("timeZoneName", GetTimeZoneDisplayName(dateTime, instant, longName: false, generic: false)));
            }
        }
    }

    /// <summary>
    /// The name of this formatter's zone, or of the engine's, at <paramref name="instant"/>, the instant formatted, whose
    /// wall clock is <paramref name="dateTime"/> (<see cref="ToFormatterTimeZone"/>): CLDR's name in the formatter's locale, as
    /// ICU looks it up (<see cref="Data.MetaZoneData"/>); for a zone CLDR knows but the locale has no such name for - English's
    /// short name of Europe/London's summer - the offset in the locale's GMT format; the system's name only for a zone CLDR does
    /// not know.
    /// </summary>
    private string GetTimeZoneDisplayName(DateTime dateTime, DateTime instant, bool longName, bool generic)
    {
        if (TimeZone != null)
        {
            var zone = TimeZone;
            if (TryParseOffset(TimeZone) is { } offset)
            {
                if (offset != TimeSpan.Zero)
                {
                    return FormatGmtOffset(offset, longName);
                }

                // ICU names a zero offset as GMT itself.
                zone = "Etc/GMT";
            }
            else if (string.Equals(zone, "Etc/GMT", StringComparison.OrdinalIgnoreCase) || string.Equals(zone, "GMT", StringComparison.OrdinalIgnoreCase))
            {
                // ECMA-402 makes these UTC (https://tc39.es/ecma402/#sec-use-of-iana-time-zone-database), and so names them;
                // another name of GMT, such as Etc/GMT+0, keeps CLDR's.
                zone = "Etc/UTC";
            }

            var isDst = !generic && IsDaylightSavingTime(TimeZone, instant);
            var cldrName = generic
                ? Data.MetaZoneData.GetGenericName(ZoneNames, zone, instant, longName, ObservesDaylightSavingTime(TimeZone, instant))
                : Data.MetaZoneData.GetSpecificName(ZoneNames, zone, instant, isDst, longName);
            if (cldrName != null)
            {
                return cldrName;
            }

            if (Data.MetaZoneData.IsKnown(zone))
            {
                return FormatGmtOffset(OffsetOf(dateTime, instant), longName);
            }

            // Fallback to .NET TimeZoneInfo names
            if (DefaultTimeZoneProvider.TryFindTimeZone(TimeZone, out var timeZoneInfo))
            {
                if (longName)
                {
                    return isDst ? timeZoneInfo.DaylightName : timeZoneInfo.StandardName;
                }
                var parts = TimeZone.Split('/');
                return parts[parts.Length - 1].Replace('_', ' ');
            }

            var fallbackParts = TimeZone.Split('/');
            return longName ? TimeZone : fallbackParts[fallbackParts.Length - 1];
        }
        // No explicit timezone: use the engine's default timezone, an IANA or a Windows one, which CLDR knows by its zone
        var defaultTz = _engine.Options.TimeSystem.DefaultTimeZone;
        var defaultTzId = defaultTz.Id;
        var defaultIsDst = !generic && IsDaylightSavingTime(defaultTz, instant);

        // A value the engine's zone did not convert is its wall clock; a metazone is chosen by the instant in UTC.
        var utc = instant.Kind == DateTimeKind.Utc ? instant : dateTime - OffsetOf(dateTime, instant);
        var defaultCldrName = generic
            ? Data.MetaZoneData.GetGenericName(ZoneNames, defaultTzId, utc, longName, ObservesDaylightSavingTime(defaultTz, instant))
            : Data.MetaZoneData.GetSpecificName(ZoneNames, defaultTzId, utc, defaultIsDst, longName);
        if (defaultCldrName != null)
        {
            return defaultCldrName;
        }

        if (Data.MetaZoneData.IsKnown(defaultTzId))
        {
            return FormatGmtOffset(OffsetOf(dateTime, instant), longName);
        }

        // Fallback to .NET TimeZoneInfo names
        if (longName)
        {
            return defaultIsDst ? defaultTz.DaylightName : defaultTz.StandardName;
        }

        // For short names: try to parse an abbreviation from IANA-style IDs (e.g. "America/New_York" → "New York")
        // Windows timezone IDs don't contain '/', so fall back to DST-aware names
        if (defaultTzId.Contains('/'))
        {
            var defaultParts = defaultTzId.Split('/');
            return defaultParts[defaultParts.Length - 1].Replace('_', ' ');
        }

        return defaultIsDst ? defaultTz.DaylightName : defaultTz.StandardName;
    }

    /// <summary>This formatter's locale's time zone names, read the first time a zone is named.</summary>
    private Data.TimeZoneNames ZoneNames => _zoneNames ??= Data.TimeZoneNameData.Shared.GetNames(Locale);

    /// <summary>
    /// An offset in the locale's GMT format, as ICU's <c>TimeZoneFormat::formatOffsetLocalizedGMT</c> writes it: the locale's
    /// <c>gmtFormat</c> ("GMT{0}", "UTC{0}") around the offset written with its <c>hourFormat</c>'s positive or negative
    /// pattern - the hours in two digits for a long name and in as few as they take for a short one, whose pattern also drops
    /// minutes that are zero: "GMT+01:00" and "GMT+1", "UTC+05.30" and "UTC+5.30". A zero offset is written as any other,
    /// "GMT+00:00", as ICU 78 writes it. The digits are ASCII; <see cref="FinishParts"/> writes the numbering system's over them.
    /// </summary>
    private string FormatGmtOffset(TimeSpan offset, bool longName)
    {
        var names = ZoneNames;
        var negative = offset < TimeSpan.Zero;
        var magnitude = negative ? offset.Negate() : offset;
        var minutes = magnitude.Minutes;
        var seconds = magnitude.Seconds;

        var hourFormat = names.HourFormat;
        var split = hourFormat.IndexOf(';');
        var pattern = split < 0 ? hourFormat : negative ? hourFormat.Substring(split + 1) : hourFormat.Substring(0, split);
        if (seconds != 0)
        {
            pattern = WithSeconds(pattern);
        }
        else if (!longName && minutes == 0)
        {
            pattern = HoursOnly(pattern);
        }

        var gmtFormat = names.GmtFormat;
        var placeholder = gmtFormat.IndexOf("{0}", StringComparison.Ordinal);
        var builder = new StringBuilder(gmtFormat.Length + pattern.Length);
        builder.Append(gmtFormat, 0, placeholder);
        for (var i = 0; i < pattern.Length;)
        {
            var c = pattern[i];
            var run = 1;
            while (i + run < pattern.Length && pattern[i + run] == c)
            {
                run++;
            }

            switch (c)
            {
                case 'H':
                    AppendDigits(builder, (int) magnitude.TotalHours, longName ? 2 : 1);
                    break;
                case 'm':
                    AppendDigits(builder, minutes, 2);
                    break;
                case 's':
                    AppendDigits(builder, seconds, 2);
                    break;
                default:
                    builder.Append(pattern, i, run);
                    break;
            }

            i += run;
        }

        builder.Append(gmtFormat, placeholder + 3, gmtFormat.Length - placeholder - 3);
        return builder.ToString();

        static void AppendDigits(StringBuilder builder, int value, int minimumDigits)
            => builder.Append(value.ToString(CultureInfo.InvariantCulture).PadLeft(minimumDigits, '0'));

        // ICU's truncateOffsetPattern: the pattern up to its hours, which drops the minutes and whatever follows them.
        static string HoursOnly(string pattern)
        {
            var minutesAt = pattern.IndexOf("mm", StringComparison.Ordinal);
            if (minutesAt < 0)
            {
                return pattern;
            }

            var hoursEnd = pattern.LastIndexOf('H', minutesAt);
            return hoursEnd < 0 ? pattern : pattern.Substring(0, hoursEnd + 1);
        }

        // ICU's expandOffsetPattern: seconds after the minutes, behind the separator the hours and minutes have.
        static string WithSeconds(string pattern)
        {
            var minutesAt = pattern.IndexOf("mm", StringComparison.Ordinal);
            if (minutesAt < 0)
            {
                return pattern;
            }

            var hoursEnd = pattern.LastIndexOf('H', minutesAt);
            var separator = hoursEnd < 0 ? ":" : pattern.Substring(hoursEnd + 1, minutesAt - hoursEnd - 1);
            return pattern.Insert(minutesAt + 2, separator + "ss");
        }
    }

    /// <summary>
    /// Gets the formatted timezone name in the given style: the <c>timeZoneName</c> the format record holds.
    /// </summary>
    private string GetFormattedTimeZoneName(DateTime dateTime, DateTime instant, string? style)
    {
        if (string.Equals(style, "long", StringComparison.Ordinal))
        {
            return GetTimeZoneDisplayName(dateTime, instant, longName: true, generic: false);
        }
        if (string.Equals(style, "longGeneric", StringComparison.Ordinal))
        {
            return GetTimeZoneDisplayName(dateTime, instant, longName: true, generic: true);
        }
        if (string.Equals(style, "short", StringComparison.Ordinal))
        {
            return GetTimeZoneDisplayName(dateTime, instant, longName: false, generic: false);
        }
        if (string.Equals(style, "shortGeneric", StringComparison.Ordinal))
        {
            return GetTimeZoneDisplayName(dateTime, instant, longName: false, generic: true);
        }
        if (string.Equals(style, "longOffset", StringComparison.Ordinal))
        {
            return FormatGmtOffset(OffsetOf(dateTime, instant), longName: true);
        }
        if (string.Equals(style, "shortOffset", StringComparison.Ordinal))
        {
            return FormatGmtOffset(OffsetOf(dateTime, instant), longName: false);
        }
        return GetTimeZoneDisplayName(dateTime, instant, longName: false, generic: false);
    }

    /// <summary>
    /// Whether this formatter writes a Chinese or Dangi date, which has a related year and a year name where every
    /// other calendar has a year, and keeps the lanes it had before the format matcher, component bag and styles alike.
    /// </summary>
    private bool IsLunisolarCalendar => string.Equals(Calendar, "chinese", StringComparison.OrdinalIgnoreCase)
                                        || string.Equals(Calendar, "dangi", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether this formatter writes through the pattern <see cref="GetComponentPattern"/> resolves: a component bag
    /// on any calendar but the lunisolar ones.
    /// </summary>
    internal bool UsesComponentPattern => DateStyle is null && TimeStyle is null && !IsLunisolarCalendar;

    /// <summary>
    /// Whether this formatter writes a range through CLDR's interval patterns (<see cref="FormatRangeToParts"/>): a
    /// component bag or a <c>dateStyle</c>/<c>timeStyle</c> on any calendar but the lunisolar ones.
    /// </summary>
    internal bool UsesIntervalFormat => !IsLunisolarCalendar;

    /// <summary>
    /// The format record of https://tc39.es/ecma402/#sec-createdatetimeformat for a component bag: the pattern the
    /// format matcher chose for the requested fields in this locale, resolved the first time it is needed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The matcher is <see cref="DateTimePatternGenerator"/>, over the locale's CLDR data for the formatter's calendar
    /// (<see cref="Data.DateTimeCalendarPatternData"/>), and over its Gregorian data for <c>gregory</c>, <c>iso8601</c>
    /// and a calendar the data does not carry. <c>formatMatcher</c> is read by the constructor and makes no difference;
    /// see <see cref="DateTimePatternGenerator"/> for why <c>"basic"</c> is answered by the best-fit matcher.
    /// </para>
    /// <para>
    /// The hour letter comes from <see cref="ResolvedHourCycle"/>, so the pattern and <c>resolvedOptions()</c> agree
    /// on the cycle; a bag without an hour never looks the locale's cycle up.
    /// </para>
    /// </remarks>
    internal DateTimeFormatPattern GetComponentPattern()
    {
        if (_componentPattern is not null)
        {
            return _componentPattern;
        }

        var hourCycle = Hour is null ? "h23" : ResolvedHourCycle;
        var skeleton = DateTimePatternGenerator.Skeleton.FromOptions(
            Weekday, Era, Year, Month, Day, DayPeriod, Hour, Minute, Second, FractionalSecondDigits, TimeZoneName, hourCycle);
        return _componentPattern = DateTimePatternGenerator.ForLocale(Locale, Calendar).GetPattern(skeleton, hourCycle, _numberingSystem.DecimalSeparator);
    }

    /// <summary>
    /// The format record of a <c>dateStyle</c> and/or <c>timeStyle</c> (https://tc39.es/ecma402/#sec-date-time-style-format)
    /// over the locale's CLDR <c>dateFormats</c>, <c>timeFormats</c> and <c>atTime</c> <c>dateTimeFormats</c>, in
    /// <see cref="ResolvedHourCycle"/> (<see cref="DateTimePatternGenerator.GetStylePattern"/>); and for a value that lacks
    /// some of its fields, the format https://tc39.es/proposal-temporal/#sec-adjustdatetimestyleformat makes of it.
    /// </summary>
    /// <param name="plain">
    /// Whether the value is a Temporal wall-clock one (<c>PlainDate</c>, <c>PlainTime</c>, <c>PlainDateTime</c>, ...),
    /// which has no time zone to write.
    /// </param>
    /// <remarks>
    /// <para>
    /// The fields a value lacks are what <see cref="DateStyleFields"/> says a <c>Temporal.PlainYearMonth</c> or
    /// <c>Temporal.PlainMonthDay</c> has, and for any plain value the time zone name a <c>long</c> or <c>full</c>
    /// <c>timeStyle</c> writes. The style a Temporal type cannot have is dropped before this is reached (a
    /// <c>PlainDate</c> keeps the <c>dateStyle</c>, a <c>PlainTime</c> the <c>timeStyle</c>), so a <c>timeStyle</c>
    /// beside a <c>dateStyle</c> changes nothing about how a date is written, in any locale.
    /// </para>
    /// <para>
    /// A style that has no field the value lacks is written as it is, which is what
    /// <c>datestyle-not-adjusted-when-no-conflicting-options.js</c> pins; otherwise the fields it keeps are matched the
    /// way a component bag is, so an <c>en</c> <c>dateStyle: "long"</c> writes a year and month as <c>MMMM y</c>.
    /// </para>
    /// </remarks>
    internal DateTimeFormatPattern GetStylePattern(bool plain)
    {
        var allowed = _dateStyleFields switch
        {
            DateStyleFields.YearMonth => DateTimeFormatFields.Era | DateTimeFormatFields.Year | DateTimeFormatFields.Month,
            DateStyleFields.MonthDay => DateTimeFormatFields.Month | DateTimeFormatFields.Day,
            _ => DateTimeFormatFields.All,
        };

        if (plain)
        {
            allowed &= ~DateTimeFormatFields.TimeZoneName;
        }

        if (allowed == DateTimeFormatFields.All && _stylePattern is not null)
        {
            return _stylePattern;
        }

        if (allowed != DateTimeFormatFields.All && _adjustedStylePattern is not null)
        {
            return _adjustedStylePattern;
        }

        // The hour cycle is looked up only by a formatter that writes an hour, which is one with a timeStyle.
        var hourCycle = TimeStyle is null ? "h23" : ResolvedHourCycle;
        var generator = DateTimePatternGenerator.ForLocale(Locale, Calendar);
        var decimalSeparator = _numberingSystem.DecimalSeparator;
        var style = _stylePattern ??= generator.GetStylePattern(StyleWidth(DateStyle), StyleWidth(TimeStyle), hourCycle, decimalSeparator);
        if (allowed == DateTimeFormatFields.All)
        {
            return style;
        }

        return _adjustedStylePattern = generator.AdjustStyleFormat(style, allowed, hourCycle, decimalSeparator);

        static Data.DateTimeStyleWidth? StyleWidth(string? style) => style switch
        {
            null => null,
            "full" => Data.DateTimeStyleWidth.Full,
            "long" => Data.DateTimeStyleWidth.Long,
            "medium" => Data.DateTimeStyleWidth.Medium,
            _ => Data.DateTimeStyleWidth.Short,
        };
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-formatdatetimepattern: each run of the format record's pattern — a component bag's
    /// or a style's — a literal as the pattern writes it and a field as the locale writes that field's value.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The values are this formatter's calendar's (<see cref="ResolveCalendarFieldsForFormatting"/>) and the real year
    /// where the <see cref="DateTime"/> stands on a representative one. A year of zero or less is written as
    /// <c>1 - year</c>, which is step 15.f.ii of the operation and what an era beside it needs.
    /// </para>
    /// <para>
    /// The names — months in the format (<c>M</c>) and stand-alone (<c>L</c>) contexts, weekdays (<c>E</c>, <c>c</c>),
    /// eras, am/pm and the flexible day periods — are the locale's CLDR names for the calendar, unless a host
    /// <see cref="ICldrProvider"/> answers differently from <see cref="DefaultCldrProvider.Instance"/>
    /// (<see cref="GetHostNames"/>), which it can for all of them but the flexible day periods. A calendar counting
    /// months of its own writes a host's name for its month where the host has one (<see cref="CalendarMonthName"/>), and
    /// a calendar the data does not carry writes its era through <see cref="GetEraName"/>.
    /// </para>
    /// </remarks>
    private void FormatPatternToParts(DateTimeFormatPattern pattern, DateTime dateTime, DateTime instant, List<DateTimePart> result, int? originalYear)
    {
        var runs = pattern.Runs;
        var calendar = ResolveCalendarFieldsForFormatting(dateTime, originalYear);
        var hostNames = GetHostNames(runs);
        for (var i = 0; i < runs.Length; i++)
        {
            AppendRun(result, in runs[i], hostNames?[i], pattern.Fields, dateTime, instant, originalYear, in calendar);
        }
    }

    /// <summary>
    /// One run of a pattern (https://tc39.es/ecma402/#sec-formatdatetimepattern step 15): a literal as the pattern
    /// writes it, a field as the locale writes its value, with <paramref name="hostNames"/> in place of the run's CLDR
    /// names where a host provider has its own. <paramref name="patternFields"/> are the fields the whole pattern writes,
    /// whose minute and second a day period reads.
    /// </summary>
    private void AppendRun(
        List<DateTimePart> result,
        in DateTimePatternRun run,
        string[]? hostNames,
        DateTimeFormatFields patternFields,
        DateTime dateTime,
        DateTime instant,
        int? originalYear,
        in CalendarFieldValues calendar)
    {
        if (run.IsLiteral)
        {
            result.Add(new DateTimePart("literal", run.Literal!));
            return;
        }

        var names = hostNames ?? run.Names;
        var length = run.Length;
        switch (run.Field)
        {
            case 'G':
                result.Add(new DateTimePart("era", FormatEra(dateTime, originalYear, length, names, calendar.Era)));
                break;
            case 'y' or 'Y' or 'u' or 'r':
                var year = calendar.Year ?? originalYear ?? dateTime.Year;
                if (year <= 0)
                {
                    year = 1 - year;
                }

                result.Add(new DateTimePart("year", length == 2 ? FormatTwoDigits(year % 100) : FormatPadded(year, length)));
                break;
            case 'M' or 'L':
                result.Add(new DateTimePart("month", FormatMonth(dateTime.Month, in calendar, length, names)));
                break;
            case 'd':
                result.Add(new DateTimePart("day", FormatPadded(calendar.Day ?? dateTime.Day, length)));
                break;
            case 'E' or 'c' or 'e':
                result.Add(new DateTimePart("weekday", names![(int) dateTime.DayOfWeek]));
                break;
            case 'a':
                result.Add(new DateTimePart("dayPeriod", names![dateTime.Hour < 12 ? 0 : 1]));
                break;
            case 'b':
                var noon = run.Names![DateTimePatternGenerator.NoonAfterAmPm];
                result.Add(new DateTimePart("dayPeriod", noon.Length > 0 && IsShownAsNoon(dateTime, patternFields) ? noon : names![dateTime.Hour < 12 ? 0 : 1]));
                break;
            case 'B':
                result.Add(new DateTimePart("dayPeriod", FlexibleDayPeriod(run.Names!, hostNames, dateTime, patternFields)));
                break;
            case 'h':
                result.Add(new DateTimePart("hour", FormatPadded(dateTime.Hour % 12 == 0 ? 12 : dateTime.Hour % 12, length)));
                break;
            case 'K':
                result.Add(new DateTimePart("hour", FormatPadded(dateTime.Hour % 12, length)));
                break;
            case 'H':
                result.Add(new DateTimePart("hour", FormatPadded(dateTime.Hour, length)));
                break;
            case 'k':
                result.Add(new DateTimePart("hour", FormatPadded(dateTime.Hour == 0 ? 24 : dateTime.Hour, length)));
                break;
            case 'm':
                result.Add(new DateTimePart("minute", FormatPadded(dateTime.Minute, length)));
                break;
            case 's':
                result.Add(new DateTimePart("second", FormatPadded(dateTime.Second, length)));
                break;
            case 'S':
                // floor(ms × 10^(digits - 3)), step 15.b; the fraction's own digits, zero-padded to its length.
                var fraction = length switch
                {
                    1 => dateTime.Millisecond / 100,
                    2 => dateTime.Millisecond / 10,
                    _ => dateTime.Millisecond,
                };
                result.Add(new DateTimePart("fractionalSecond", FormatPadded(fraction, System.Math.Min(length, 3))));
                break;
            case 'z' or 'Z' or 'O' or 'v' or 'V' or 'X' or 'x':
                result.Add(new DateTimePart("timeZoneName", GetFormattedTimeZoneName(dateTime, instant, DateTimeFormatPattern.TimeZoneNameStyle(run.Field, length))));
                break;
            default:
                // A letter ECMA-402 has no part for; CLDR's Gregorian patterns write none.
                result.Add(new DateTimePart("unknown", new string(run.Field, length)));
                break;
        }
    }

    /// <summary>
    /// A month: its number, or for a text width its name. A calendar counting months of its own writes a host
    /// provider's name for it where the provider has one (<see cref="CalendarMonthName"/>), and otherwise its CLDR name,
    /// which <paramref name="names"/> holds for a calendar the data carries; where there is neither, the number stands.
    /// The other calendars write the Gregorian name <paramref name="names"/> holds.
    /// </summary>
    private string FormatMonth(int gregorianMonth, in CalendarFieldValues calendar, int length, string[]? names)
    {
        if (calendar.Month.HasValue)
        {
            var month = calendar.Month.Value;
            if (length >= 3)
            {
                return CalendarMonthName(month, TextualStyle(length))
                       ?? ((uint) calendar.MonthName < (uint) (names?.Length ?? 0) && names![calendar.MonthName].Length > 0 ? names[calendar.MonthName] : null)
                       ?? month.ToString(CultureInfo.InvariantCulture);
            }

            return FormatPadded(month, length);
        }

        return length >= 3 ? names![gregorianMonth - 1] : FormatPadded(gregorianMonth, length);
    }

    /// <summary>
    /// The era: CLDR's Gregorian era for <c>gregory</c> and <c>iso8601</c>, before the common era for a year of zero
    /// or less; the calendar's own CLDR era for a calendar the data carries (<paramref name="era"/>, its position in
    /// <paramref name="names"/>), and the Gregorian one for a Japanese date before Meiji, which keeps its Gregorian year;
    /// and <see cref="GetEraName"/> for any other calendar.
    /// </summary>
    private string FormatEra(DateTime dateTime, int? originalYear, int length, string[]? names, int era)
    {
        var calendar = Calendar ?? "gregory";
        if (string.Equals(calendar, "gregory", StringComparison.OrdinalIgnoreCase)
            || string.Equals(calendar, "iso8601", StringComparison.OrdinalIgnoreCase))
        {
            return names![(originalYear ?? dateTime.Year) <= 0 ? 0 : 1];
        }

        if (CalendarData >= 0)
        {
            if ((uint) era < (uint) (names?.Length ?? 0))
            {
                return names![era];
            }

            var gregorian = DateTimePatternGenerator.ForLocale(Locale).GetEraNames(DateTimeFormatPattern.NameWidth(length, allowsShort: false));
            return gregorian[(originalYear ?? dateTime.Year) <= 0 ? 0 : 1];
        }

        return GetEraName(dateTime, calendar, TextualStyle(length), originalYear) ?? "";
    }

    /// <summary>The ECMA-402 style a text field's pattern length stands for.</summary>
    private static string TextualStyle(int length) => length switch
    {
        4 => "long",
        5 => "narrow",
        _ => "short",
    };

    /// <summary>
    /// A number with at least <paramref name="length"/> digits, in ASCII: the numbering system's digits are written
    /// over every field afterwards.
    /// </summary>
    private static string FormatPadded(int value, int length) => length switch
    {
        <= 1 => value.ToString(CultureInfo.InvariantCulture),
        2 => value.ToString("D2", CultureInfo.InvariantCulture),
        3 => value.ToString("D3", CultureInfo.InvariantCulture),
        _ => value.ToString("D" + length.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture),
    };

    private static string FormatTwoDigits(int value) => value.ToString("D2", CultureInfo.InvariantCulture);

    /// <summary>
    /// The names a host <see cref="ICldrProvider"/> puts in place of the CLDR ones, per run of
    /// <paramref name="runs"/>, or null when the provider is the shipped one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A provider's answer is a host override only where it differs from what <see cref="DefaultCldrProvider.Instance"/>
    /// answers for the same arguments, and an override is written in both the format and the stand-alone context.
    /// That is what lets a provider that derives from the default and overrides something else — or implements the
    /// interface and delegates the names, as the test262 harness's does — leave the CLDR names alone: its answer is the
    /// default's, which reads .NET's culture data and has no format-context names at all.
    /// </para>
    /// <para>
    /// Asked once per formatter, for the widths its pattern writes (the pattern of a formatter never changes), and
    /// once for each other pattern it writes: a range pattern, or the style a Temporal value adjusts it to.
    /// </para>
    /// </remarks>
    private string[]?[]? GetHostNames(DateTimePatternRun[] runs)
    {
        var provider = CldrProvider;
        if (ReferenceEquals(provider, DefaultCldrProvider.Instance))
        {
            return null;
        }

        if (ReferenceEquals(_hostNamesRuns, runs))
        {
            return _hostNames;
        }

        if (_rangeHostNames is not null)
        {
            foreach (var (rangeRuns, names) in _rangeHostNames)
            {
                if (ReferenceEquals(rangeRuns, runs))
                {
                    return names;
                }
            }
        }

        var shipped = DefaultCldrProvider.Instance;
        string[]?[]? overrides = null;
        for (var i = 0; i < runs.Length; i++)
        {
            var run = runs[i];
            if (run.Names is null)
            {
                continue;
            }

            string[]? host = null;
            var style = TextualStyle(run.Length);
            switch (run.Field)
            {
                case 'M' or 'L' when AvailableCalendars.UsesGregorianMonths(Calendar):
                    host = OverrideOf(provider.GetMonthNames(Locale, style, Calendar), shipped.GetMonthNames(Locale, style, Calendar), 12);
                    break;
                case 'E' or 'c' or 'e' when run.Length <= 5:
                    host = OverrideOf(provider.GetWeekdayNames(Locale, style), shipped.GetWeekdayNames(Locale, style), 7);
                    break;
                case 'G' when CalendarData < 0:
                    // A calendar the data carries writes its own CLDR eras, which a provider's two names do not index.
                    host = OverrideOf(provider.GetEraNames(Locale, style, Calendar), shipped.GetEraNames(Locale, style, Calendar), 2);
                    break;
                case 'a' or 'b' or 'B':
                    // The am and pm a flexible day period falls back to; ICldrProvider has no flexible day periods.
                    host = OverrideOf(provider.GetDayPeriods(Locale, style, Calendar), shipped.GetDayPeriods(Locale, style, Calendar), 2);
                    break;
            }

            if (host is not null)
            {
                overrides ??= new string[]?[runs.Length];
                overrides[i] = host;
            }
        }

        if (_hostNamesRuns is null)
        {
            _hostNamesRuns = runs;
            _hostNames = overrides;
        }
        else
        {
            (_rangeHostNames ??= []).Add((runs, overrides));
        }

        return overrides;
    }

    /// <summary>
    /// A host's names when there are enough of them and they differ from the shipped provider's, and null otherwise.
    /// </summary>
    private static string[]? OverrideOf(string[]? host, string[]? shipped, int length)
    {
        if (host is null || host.Length < length)
        {
            return null;
        }

        if (shipped is not null && shipped.Length >= length)
        {
            var same = true;
            for (var i = 0; i < length; i++)
            {
                if (!string.Equals(host[i], shipped[i], StringComparison.Ordinal))
                {
                    same = false;
                    break;
                }
            }

            if (same)
            {
                return null;
            }
        }

        var names = new string[length];
        for (var i = 0; i < length; i++)
        {
            names[i] = DateTimeFormatPattern.NormalizeSpaces(host[i]);
        }

        return names;
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-partitiondatetimerangepattern for a component bag or a <c>dateStyle</c>/<c>timeStyle</c>:
    /// the parts of a range and the source of each, from the range pattern of the largest calendar field in which the two
    /// dates differ.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The range patterns are <see cref="DateTimeIntervalFormat"/>'s, built from CLDR's intervalFormats the way ICU's
    /// DateIntervalFormat builds them, for the pattern a single date is written with: the component bag's, or the style's
    /// (adjusted for a Temporal value that lacks some of its fields), as V8 builds both. The fields are compared in the
    /// order of the DateTime Range Pattern Record
    /// (https://tc39.es/ecma402/#sec-datetimeformat-range-pattern-record): era, year, month and day in this formatter's
    /// calendar, then am/pm, hour, minute, second, and the fractional second at the digits the format writes. The day
    /// period that record lists after am/pm is read as the am/pm, as ICU reads it, so it never differs on its own.
    /// </para>
    /// <para>
    /// When no field differs, or the first that does is one the format does not show (a <c>{ month, day }</c> bag and
    /// two times on one day), the range is the start date alone, every part <c>shared</c>: the step that stops checking
    /// fields once no range pattern covers them. Otherwise a part is written from the start date if its source is
    /// <c>startRange</c> or <c>shared</c> and from the end date if it is <c>endRange</c>, and the literal text between
    /// two fields is one part.
    /// </para>
    /// </remarks>
    internal List<DateTimeRangePart> FormatRangeToParts(DateTime start, int? startYear, DateTime end, int? endYear, bool isPlain = false)
    {
        var startInstant = start;
        var endInstant = end;
        if (!isPlain)
        {
            start = ToFormatterTimeZone(start, ref startYear, out startInstant);
            end = ToFormatterTimeZone(end, ref endYear, out endInstant);
        }

        var startCalendar = ResolveCalendarFieldsForFormatting(start, startYear);
        var endCalendar = ResolveCalendarFieldsForFormatting(end, endYear);

        var format = DateStyle is null && TimeStyle is null ? GetComponentPattern() : GetStylePattern(isPlain);
        var field = -1;
        if (!string.Equals(EraKey(start, startYear), EraKey(end, endYear), StringComparison.Ordinal))
        {
            field = DateTimeIntervalFormat.Era;
        }
        else if ((startCalendar.Year ?? startYear ?? start.Year) != (endCalendar.Year ?? endYear ?? end.Year))
        {
            field = DateTimeIntervalFormat.Year;
        }
        else if ((startCalendar.Month ?? start.Month) != (endCalendar.Month ?? end.Month))
        {
            field = DateTimeIntervalFormat.Month;
        }
        else if ((startCalendar.Day ?? start.Day) != (endCalendar.Day ?? end.Day))
        {
            field = DateTimeIntervalFormat.Day;
        }
        else if (start.Hour < 12 != end.Hour < 12)
        {
            field = DateTimeIntervalFormat.AmPm;
        }
        else if (start.Hour != end.Hour)
        {
            field = DateTimeIntervalFormat.Hour;
        }
        else if (start.Minute != end.Minute)
        {
            field = DateTimeIntervalFormat.Minute;
        }
        else if (start.Second != end.Second)
        {
            field = DateTimeIntervalFormat.Second;
        }
        else
        {
            // floor(ms × 10^(fractionalSecondDigits - 3)), fractionalSecondDigits being 3 when the format writes none.
            var scale = format.FractionalSecondDigits switch
            {
                1 => 100,
                2 => 10,
                _ => 1,
            };

            if (start.Millisecond / scale != end.Millisecond / scale)
            {
                field = DateTimeIntervalFormat.FractionalSecond;
            }
        }

        var range = field < 0 ? null : GetIntervalFormat(format).GetRangePattern(field);
        List<DateTimeRangePart> result;
        if (range is null)
        {
            var single = FormatLocalToParts(start, startInstant, startYear, isPlain);
            result = new List<DateTimeRangePart>(single.Count);
            foreach (var part in single)
            {
                result.Add(new DateTimeRangePart(part.Type, part.Value, "shared"));
            }

            return result;
        }

        var runs = range.Runs;
        var sources = range.Sources;
        var hostNames = GetHostNames(runs);
        var rangeFields = range.TimeFields;
        var parts = new List<DateTimePart>(runs.Length);
        for (var i = 0; i < runs.Length; i++)
        {
            if (sources[i] == DateTimeRangeSource.EndRange)
            {
                AppendRun(parts, in runs[i], hostNames?[i], rangeFields, end, endInstant, endYear, in endCalendar);
            }
            else
            {
                AppendRun(parts, in runs[i], hostNames?[i], rangeFields, start, startInstant, startYear, in startCalendar);
            }
        }

        FinishParts(parts);

        result = new List<DateTimeRangePart>(parts.Count);
        for (var i = 0; i < parts.Count; i++)
        {
            var source = sources[i] switch
            {
                DateTimeRangeSource.StartRange => "startRange",
                DateTimeRangeSource.EndRange => "endRange",
                _ => "shared",
            };

            var part = parts[i];
            var last = result.Count - 1;
            if (last >= 0
                && string.Equals(part.Type, "literal", StringComparison.Ordinal)
                && string.Equals(result[last].Type, "literal", StringComparison.Ordinal)
                && string.Equals(result[last].Source, source, StringComparison.Ordinal))
            {
                result[last] = new DateTimeRangePart("literal", result[last].Value + part.Value, source);
            }
            else
            {
                result.Add(new DateTimeRangePart(part.Type, part.Value, source));
            }
        }

        return result;
    }

    /// <summary>
    /// The offset of this formatter's zone, or of the engine's, at the instant formatted - what its wall clock was moved by,
    /// from the engine's time zone provider or the engine's zone - for a <c>longOffset</c> or <c>shortOffset</c> name, and for
    /// a zone CLDR names but not in the form asked for. A value the engine's zone did not convert is its local time, whose
    /// offset the zone gives.
    /// </summary>
    private TimeSpan OffsetOf(DateTime wallClock, DateTime instant)
        => instant.Kind == DateTimeKind.Utc
            ? wallClock - instant
            : _engine.Options.TimeSystem.DefaultTimeZone.GetUtcOffset(DateTime.SpecifyKind(wallClock, DateTimeKind.Unspecified));

    /// <summary>
    /// The range patterns of the format record whose pattern is <paramref name="format"/>, built for this locale, pattern
    /// and hour cycle once (<see cref="DateTimePatternGenerator.GetIntervalFormat"/>) and kept for the pattern last asked
    /// for, which is the formatter's own unless a Temporal value adjusted it.
    /// </summary>
    private DateTimeIntervalFormat GetIntervalFormat(DateTimeFormatPattern format)
    {
        if (_intervalFormat is not null && ReferenceEquals(_intervalFormatPattern, format))
        {
            return _intervalFormat;
        }

        // The calendar's own generator, whose interval patterns are the calendar's (a style range too).
        _intervalFormat = DateTimePatternGenerator.ForLocale(Locale, Calendar).GetIntervalFormat(
            format,
            format.Hour is null ? "h23" : ResolvedHourCycle,
            _numberingSystem.DecimalSeparator);
        _intervalFormatPattern = format;
        return _intervalFormat;
    }

    /// <summary>
    /// What tells two dates' eras apart: before or in the common era for <c>gregory</c> and <c>iso8601</c>, and the
    /// era's name for a calendar with eras of its own.
    /// </summary>
    private string? EraKey(DateTime dateTime, int? originalYear)
    {
        var calendar = Calendar ?? "gregory";
        if (string.Equals(calendar, "gregory", StringComparison.OrdinalIgnoreCase)
            || string.Equals(calendar, "iso8601", StringComparison.OrdinalIgnoreCase))
        {
            return (originalYear ?? dateTime.Year) <= 0 ? "BC" : "AD";
        }

        return GetEraName(dateTime, calendar, "short", originalYear);
    }

    /// <summary>
    /// A Chinese or Dangi date's component bag, which writes a related year and a year name where a pattern has a
    /// year and so is not written through a CLDR pattern: the fields in the order the locale's .NET short date
    /// pattern puts them, and the time after them. Unchanged by the format matcher.
    /// </summary>
    private void FormatLunisolarComponentsToParts(DateTime dateTime, DateTime instant, List<DateTimePart> result)
    {
        var hasDate = false;
        var hasTime = false;

        var lunisolarDate = string.Equals(Calendar, "chinese", StringComparison.OrdinalIgnoreCase)
            ? ChineseCalendarHelper.GetChineseDate(dateTime)
            : ChineseCalendarHelper.GetDangiDate(dateTime);

        // Determine locale-specific date order and separators
        var formatInfo = GetLocaleDateFormat();
        var dateOrder = formatInfo.DateOrder;
        var dateSeparator = formatInfo.DateSeparator;
        var hasTextualMonth = formatInfo.HasTextualMonth;

        // Weekday (first, if present)
        if (Weekday != null)
        {
            var format = Weekday switch
            {
                "long" => "dddd",
                _ => "ddd"
            };
            result.Add(new DateTimePart("weekday", dateTime.ToString(format, CultureInfo)));
            hasDate = true;
        }

        // Add date components in locale-specific order. A lunisolar calendar has no era.
        foreach (var component in dateOrder)
        {
            switch (component)
            {
                case 'M' when Month != null:
                    AddLunisolarMonthPart(lunisolarDate, result, ref hasDate, dateSeparator);
                    break;
                case 'd' when Day != null:
                    AddLunisolarDayPart(lunisolarDate, result, ref hasDate, dateSeparator);
                    break;
                case 'y' when Year != null:
                    AddLunisolarYearPart(lunisolarDate, result, ref hasDate, dateSeparator, hasTextualMonth);
                    break;
            }
        }

        // Hour - use pre-computed value to handle all hour cycles (h11/h12/h23/h24)
        var hourUse12Hour = false;
        if (Hour != null)
        {
            if (result.Count > 0)
            {
                result.Add(new DateTimePart("literal", hasDate ? ", " : ""));
            }
            ComputeHourValue(dateTime.Hour, out var hourStr, out var use12Hr);
            hourUse12Hour = use12Hr;
            result.Add(new DateTimePart("hour", hourStr));
            hasTime = true;
        }

        // Minute - for time components, "numeric" typically uses 2-digit padding in most locales
        if (Minute != null)
        {
            if (result.Count > 0 && hasTime)
            {
                result.Add(new DateTimePart("literal", ":"));
            }
            result.Add(new DateTimePart("minute", dateTime.Minute.ToString("D2", CultureInfo)));
            hasTime = true;
        }

        // Second - for time components, "numeric" typically uses 2-digit padding in most locales
        if (Second != null)
        {
            if (result.Count > 0 && hasTime)
            {
                result.Add(new DateTimePart("literal", ":"));
            }
            result.Add(new DateTimePart("second", dateTime.Second.ToString("D2", CultureInfo)));
            hasTime = true;
        }

        // Fractional seconds
        if (FractionalSecondDigits.HasValue && FractionalSecondDigits.Value > 0)
        {
            // Use the decimal separator for the numbering system (e.g., ٫ for Arabic)
            result.Add(new DateTimePart("literal", _numberingSystem.DecimalSeparator.ToString()));
            // Use % prefix for single-character format to prevent it being interpreted as standard format
            var format = FractionalSecondDigits.Value == 1 ? "%f" : new string('f', FractionalSecondDigits.Value);
            result.Add(new DateTimePart("fractionalSecond", dateTime.ToString(format, CultureInfo)));
        }

        // Day period (AM/PM or extended day periods)
        if (DayPeriod != null)
        {
            // Extended day periods like "in the morning", "noon", etc.
            if (result.Count > 0)
            {
                result.Add(new DateTimePart("literal", " "));
            }
            result.Add(new DateTimePart("dayPeriod", GetExtendedDayPeriod(dateTime, DayPeriod)));
        }
        else if (Hour != null && hourUse12Hour)
        {
            var dayPeriodName = dateTime.ToString("tt", CultureInfo);
            if (dayPeriodName.Length > 0)
            {
                result.Add(new DateTimePart("literal", " "));
                result.Add(new DateTimePart("dayPeriod", dayPeriodName));
            }
        }

        // Time zone name
        if (TimeZoneName != null)
        {
            result.Add(new DateTimePart("literal", " "));
            result.Add(new DateTimePart("timeZoneName", GetFormattedTimeZoneName(dateTime, instant, TimeZoneName)));
        }

        // If no parts were added, use default format
        if (result.Count == 0)
        {
            result.Add(new DateTimePart("literal", dateTime.ToString("G", CultureInfo)));
        }
    }

    /// <summary>
    /// The flexible day period a Chinese or Dangi formatter's <c>dayPeriod</c> writes after its time: the one
    /// <see cref="FlexibleDayPeriod"/> writes, falling back to this lane's own am/pm (<see cref="GetDayPeriod"/>).
    /// </summary>
    private string GetExtendedDayPeriod(DateTime dateTime, string style)
    {
        var length = style switch
        {
            "long" => 4,
            "narrow" => 5,
            _ => 1,
        };

        var table = DateTimePatternGenerator.ForLocale(Locale).GetFlexibleDayPeriodNames(DateTimeFormatPattern.NameWidth(length, allowsShort: false));
        var shown = (Minute is null ? DateTimeFormatFields.None : DateTimeFormatFields.Minute)
                    | (Second is null ? DateTimeFormatFields.None : DateTimeFormatFields.Second);
        return FlexibleDayPeriodOrNull(table, dateTime, shown) ?? GetDayPeriod(dateTime.Hour);
    }

    /// <summary>
    /// A <c>B</c> field, CLDR's flexible day period (<c>dayPeriod</c>; https://tc39.es/ecma402/#sec-formatdatetimepattern
    /// leaves its text to the implementation and the locale), written as ICU writes it: the period the locale's day
    /// period rules put the hour in, or <c>noon</c> for a time shown as exactly noon where the rules have it; and where
    /// the locale names no such period, am or pm in the same width — a host's, where <paramref name="hostAmPm"/> holds
    /// them, as an <c>a</c> field would write. <paramref name="table"/> is the run's names,
    /// <see cref="DateTimePatternGenerator.GetFlexibleDayPeriodNames"/>.
    /// </summary>
    private static string FlexibleDayPeriod(string[] table, string[]? hostAmPm, DateTime dateTime, DateTimeFormatFields patternFields)
    {
        var pm = dateTime.Hour < 12 ? 0 : 1;
        return FlexibleDayPeriodOrNull(table, dateTime, patternFields)
               ?? (hostAmPm is not null ? hostAmPm[pm] : table[DateTimePatternGenerator.FlexibleAm + pm]);
    }

    private static string? FlexibleDayPeriodOrNull(string[] table, DateTime dateTime, DateTimeFormatFields patternFields)
    {
        var noon = table[DateTimePatternGenerator.FlexibleNoon];
        if (noon.Length > 0 && IsShownAsNoon(dateTime, patternFields))
        {
            return noon;
        }

        var name = table[dateTime.Hour];
        return name.Length > 0 ? name : null;
    }

    /// <summary>
    /// Whether a pattern shows a time as exactly noon: the hour is 12, and the minute and second are zero where the
    /// pattern writes them. ICU's <c>SimpleDateFormat</c> writes a day period as noon only then (icu4c
    /// <c>smpdtfmt.cpp</c>, after <c>parsePattern</c>), so <c>{ hour: 'numeric', dayPeriod: 'short' }</c> writes
    /// <c>12 noon</c> at 12:30 and <c>{ hour, minute, dayPeriod }</c> writes <c>12:30 in the afternoon</c>.
    /// </summary>
    private static bool IsShownAsNoon(DateTime dateTime, DateTimeFormatFields patternFields)
    {
        return dateTime.Hour == 12
               && ((patternFields & DateTimeFormatFields.Minute) == DateTimeFormatFields.None || dateTime.Minute == 0)
               && ((patternFields & DateTimeFormatFields.Second) == DateTimeFormatFields.None || dateTime.Second == 0);
    }

    internal readonly record struct DateTimePart(string Type, string Value);

    /// <summary>A part of a range, with the <c>source</c> <c>formatRangeToParts</c> reports.</summary>
    internal readonly record struct DateTimeRangePart(string Type, string Value, string Source);
}
