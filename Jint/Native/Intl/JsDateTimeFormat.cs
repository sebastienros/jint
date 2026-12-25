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
/// https://tc39.es/ecma402/#sec-datetimeformat-objects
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
        string? numberingSystem,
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
        CultureInfo cultureInfo) : base(engine)
    {
        _prototype = prototype;
        Locale = locale;
        Calendar = calendar;
        NumberingSystem = numberingSystem;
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
    }

    internal string Locale { get; }
    internal string? Calendar { get; }
    internal string? NumberingSystem { get; }
    internal string? TimeZone { get; }
    internal string? HourCycle { get; }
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
    /// The name this formatter writes for month <paramref name="month"/> of the calendar it resolved, or null
    /// when there is none and the month number stands.
    /// </summary>
    /// <remarks>
    /// <para>
    /// https://tc39.es/ecma402/#table-datetimeformat-components makes <c>"long"</c>, <c>"short"</c> and
    /// <c>"narrow"</c> textual, and a formatter is not free to answer one of them with a number. For a
    /// calendar counting the Gregorian months the name is the locale's own and no lookup happens here - the
    /// Gregorian lane writes it. For a calendar counting months of its own the name has to come from data that
    /// knows that calendar, which is what <see cref="ICldrProvider.GetMonthNames"/> takes its <c>calendar</c>
    /// argument for.
    /// </para>
    /// <para>
    /// The array is indexed by the calendar's month number, so it is as long as that calendar's year: thirteen
    /// for Coptic, Ethiopic and a Hebrew or Chinese leap year. That is why the answer is read from the provider
    /// rather than out of <see cref="DateTimeFormatInfo"/>, whose month arrays hold twelve names and a trailing
    /// empty one. A month the array is too short for keeps its number, and so does an empty name.
    /// </para>
    /// <para>
    /// With no answer the number stands, which is what every release before this one wrote for all three
    /// styles, and what ICU itself writes for <c>"narrow"</c> on every one of these calendars.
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

        if (index < 0 || month < 1 || IntlUtilities.UsesGregorianMonths(Calendar))
        {
            return null;
        }

        var cache = _calendarMonthNames ??= new string[3][];
        var names = cache[index];
        if (names is null)
        {
            names = CldrProvider.GetMonthNames(Locale, style!, Calendar) ?? OwnCalendarMonthNames(style!) ?? [];
            cache[index] = names;
        }

        return month <= names.Length && names[month - 1].Length > 0 ? names[month - 1] : null;
    }

    /// <summary>
    /// The month names of the calendar the locale itself uses, which its culture carries: Hijri ones for
    /// <c>ar-SA</c>, Persian ones for <c>fa-IR</c>. Null for any other calendar.
    /// </summary>
    private string[]? OwnCalendarMonthNames(string style)
    {
        // This formatter's own culture is pinned to the Gregorian calendar.
        var culture = IntlUtilities.GetCultureInfo(Locale);
        if (culture is null || !string.Equals(DateTimeFormatConstructor.GetDefaultCalendarForLocale(culture), Calendar, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return string.Equals(style, "long", StringComparison.Ordinal)
            ? culture.DateTimeFormat.MonthNames
            : culture.DateTimeFormat.AbbreviatedMonthNames;
    }

    /// <summary>
    /// Formats a date according to the formatter's locale and options.
    /// </summary>
    /// <param name="dateTime">The .NET DateTime to format</param>
    /// <param name="originalYear">Optional original JavaScript year (for dates outside .NET DateTime range)</param>
    /// <param name="isPlain">If true, skip timezone conversion (for plain Temporal types)</param>
    internal string Format(DateTime dateTime, int? originalYear = null, bool isPlain = false)
    {
        // For Chinese and Dangi calendars, use FormatToParts to get consistent output
        // This ensures the special part types (relatedYear, yearName) are properly handled
        var isLunisolarCalendar = string.Equals(Calendar, "chinese", StringComparison.OrdinalIgnoreCase) ||
                                  string.Equals(Calendar, "dangi", StringComparison.OrdinalIgnoreCase);

        // For era formatting, use FormatToParts to ensure proper year formatting for BC dates
        // This is needed because .NET format strings don't handle proleptic Gregorian years correctly
        var hasEra = Era != null;

        // For non-ISO non-Gregorian calendars, route through FormatToParts so that the year/
        // month/day overrides applied there (calendar-aware values) are reflected in format()
        // output too — otherwise format() prints the underlying ISO date (March 15, 2024)
        // while formatToParts() prints the calendar fields (Adar 5, 5784), and the test in
        // lunisolar-leap-months.js asserts they match.
        var isNonIsoCalendar = Calendar is not null
            && !string.Equals(Calendar, "iso8601", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(Calendar, "gregory", StringComparison.OrdinalIgnoreCase);

        // A year no DateTime can hold arrives on a representative year with an override beside it, and
        // the parts lane is the one that knows what to do with a per-field override - AddYearPart reads
        // originalYear, FormatDateStyleToParts reads it, and neither .NET format strings nor the
        // literal-splicing FormatWithComponents used to do can express a year outside 1-9999 at all.
        // This is the same delegation era and the non-Gregorian calendars already take, and for the
        // same reason.
        if (isLunisolarCalendar || hasEra || isNonIsoCalendar || originalYear.HasValue)
        {
            var parts = FormatToParts(dateTime, originalYear, isPlain);
            var sb = new StringBuilder();
            foreach (var part in parts)
            {
                sb.Append(part.Value);
            }
            return sb.ToString();
        }

        // Convert to specified timezone if one was provided
        // For plain Temporal types (isPlain=true), skip timezone conversion since
        // they represent wall-clock time, not an absolute point in time
        var instant = dateTime;
        if (!isPlain)
        {
            if (TimeZone != null)
            {
                // ConvertToTimeZone reads anything but a local time as UTC.
                instant = dateTime.Kind == DateTimeKind.Local ? dateTime.ToUniversalTime() : DateTime.SpecifyKind(dateTime, DateTimeKind.Utc);
                dateTime = ConvertToTimeZone(dateTime, TimeZone);
            }
            else if (dateTime.Kind == DateTimeKind.Utc)
            {
                // No explicit timezone: convert UTC to engine's default timezone
                // (not system ToLocalTime which ignores engine's configured timezone)
                var defaultTz = _engine.Options.TimeSystem.DefaultTimeZone;
                dateTime = TimeZoneInfo.ConvertTimeFromUtc(dateTime, defaultTz);
            }
        }

        string result;

        // If dateStyle or timeStyle is specified, use those
        if (DateStyle != null || TimeStyle != null)
        {
            result = FormatWithStyles(dateTime, instant, isPlain);
        }
        else
        {
            // Otherwise build format from component options
            result = FormatWithComponents(dateTime, instant, originalYear);
        }

        // Apply numbering system transliteration if not using Latin digits
        if (NumberingSystem != null && !string.Equals(NumberingSystem, "latn", StringComparison.OrdinalIgnoreCase))
        {
            result = Data.NumberingSystemData.TransliterateDigits(result, NumberingSystem);
        }

        return result;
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
    /// by parsing the ShortDatePattern from DateTimeFormatInfo.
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
    /// For non-ISO/non-Gregorian/non-lunisolar calendars, returns the calendar's view of the
    /// given DateTime via the three out parameters. Sets all three to null for ISO/Gregorian
    /// (the caller falls back to dateTime.Year/Month/Day) or for lunisolar calendars (which
    /// take a separate code path via ChineseCalendarHelper).
    /// </summary>
    private void ResolveCalendarFieldsForFormatting(DateTime dateTime, int? originalYear, out int? year, out int? month, out int? day)
    {
        year = null;
        month = null;
        day = null;

        if (Calendar is null) return;
        if (string.Equals(Calendar, "iso8601", StringComparison.OrdinalIgnoreCase)
            || string.Equals(Calendar, "gregory", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        // Lunisolar calendars are handled separately via ChineseCalendarHelper / lunisolarDate.
        if (string.Equals(Calendar, "chinese", StringComparison.OrdinalIgnoreCase)
            || string.Equals(Calendar, "dangi", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        // Simple offset calendars: cheap arithmetic without going through NonIsoCalendars. Only the year is
        // overridden, because only the year differs - https://tc39.es/ecma402/#table-datetimeformat-components
        // makes "long", "short" and "narrow" textual month formats, and a month override is what forced them
        // to a number. Leaving month and day to the Gregorian lane is what makes these calendars write the
        // very name gregory writes, which is also what ICU does: buddhist, japanese and roc are the Gregorian
        // months under another era.
        var sourceYear = originalYear ?? dateTime.Year;
        if (string.Equals(Calendar, "buddhist", StringComparison.OrdinalIgnoreCase))
        {
            year = sourceYear + 543;
            return;
        }
        if (string.Equals(Calendar, "roc", StringComparison.OrdinalIgnoreCase))
        {
            year = sourceYear - 1911;
            return;
        }
        if (string.Equals(Calendar, "japanese", StringComparison.OrdinalIgnoreCase))
        {
            // For Japanese, the displayed year is the era year of whichever era contains the
            // given date. Pre-Meiji dates fall back to the Gregorian year. The comparisons read
            // sourceYear rather than dateTime.Year for the reason IsOnOrAfter gives: a year outside
            // DateTime's range arrives on a substitute congruent mod 400, whose month and day are real
            // and whose year is not.
            var dt = dateTime;
            int? eraYear = null;
            if (IsOnOrAfter(sourceYear, dt, 2019, 5, 1))
                eraYear = sourceYear - 2018; // Reiwa
            else if (IsOnOrAfter(sourceYear, dt, 1989, 1, 8))
                eraYear = sourceYear - 1988; // Heisei
            else if (IsOnOrAfter(sourceYear, dt, 1926, 12, 25))
                eraYear = sourceYear - 1925; // Showa
            else if (IsOnOrAfter(sourceYear, dt, 1912, 7, 30))
                eraYear = sourceYear - 1911; // Taisho
            else if (IsOnOrAfter(sourceYear, dt, 1868, 1, 25))
                eraYear = sourceYear - 1867; // Meiji
            if (eraYear.HasValue)
            {
                year = eraYear;
            }
            return;
        }

        // Other non-ISO calendars go through the full IsoToCalendarDate machinery.
        try
        {
            var isoDate = new IsoDate(originalYear ?? dateTime.Year, dateTime.Month, dateTime.Day);
            var calDate = NonIsoCalendars.IsoToCalendarDate(Calendar, in isoDate);
            year = calDate.Year;
            month = calDate.Month;
            day = calDate.Day;
        }
        catch
        {
            // ignore
        }
    }

    private void AddMonthPart(DateTime dateTime, List<DateTimePart> result, ref bool hasDate, string separator, bool hasTextualMonth, ChineseCalendarHelper.ChineseCalendarDate? lunisolarDate = null, int? overrideMonth = null)
    {
        if (result.Count > 0 && hasDate)
        {
            result.Add(new DateTimePart("literal", separator));
        }

        string monthValue;
        if (lunisolarDate.HasValue)
        {
            // Use Chinese/Dangi calendar month
            var chineseMonth = lunisolarDate.Value.Month;
            monthValue = Month switch
            {
                "numeric" => chineseMonth.ToString(CultureInfo),
                "2-digit" => chineseMonth.ToString("D2", CultureInfo),
                // A lunisolar month has a name - ICU writes "Twelfth Month" - and Jint ships none, so the
                // number stands unless a host answers for the calendar.
                "long" or "short" or "narrow" => CalendarMonthName(chineseMonth, Month) ?? chineseMonth.ToString(CultureInfo),
                _ => chineseMonth.ToString("D2", CultureInfo)
            };
        }
        else if (overrideMonth.HasValue)
        {
            // Calendar-aware override (e.g. coptic month for the underlying ISO date). A textual style writes
            // the calendar's own name for that month where there is one, and the number where there is not.
            monthValue = Month switch
            {
                "numeric" => overrideMonth.Value.ToString(CultureInfo),
                "2-digit" => overrideMonth.Value.ToString("D2", CultureInfo),
                _ => CalendarMonthName(overrideMonth.Value, Month) ?? overrideMonth.Value.ToString(CultureInfo)
            };
        }
        else
        {
            var format = Month switch
            {
                "numeric" => "%M",
                "2-digit" => "MM",
                "long" => "MMMM",
                "short" => "MMM",
                "narrow" => "MMM",
                _ => "MM"
            };
            monthValue = dateTime.ToString(format, CultureInfo);
        }

        result.Add(new DateTimePart("month", monthValue));
        hasDate = true;
    }

    private void AddDayPart(DateTime dateTime, List<DateTimePart> result, ref bool hasDate, string separator, bool hasTextualMonth, ChineseCalendarHelper.ChineseCalendarDate? lunisolarDate = null, int? overrideDay = null)
    {
        if (result.Count > 0 && hasDate)
        {
            result.Add(new DateTimePart("literal", separator));
        }

        string dayValue;
        if (lunisolarDate.HasValue)
        {
            // Use Chinese/Dangi calendar day
            var chineseDay = lunisolarDate.Value.Day;
            dayValue = Day switch
            {
                "numeric" => chineseDay.ToString(CultureInfo),
                "2-digit" => chineseDay.ToString("D2", CultureInfo),
                _ => chineseDay.ToString("D2", CultureInfo)
            };
        }
        else if (overrideDay.HasValue)
        {
            dayValue = Day switch
            {
                "numeric" => overrideDay.Value.ToString(CultureInfo),
                "2-digit" => overrideDay.Value.ToString("D2", CultureInfo),
                _ => overrideDay.Value.ToString("D2", CultureInfo)
            };
        }
        else
        {
            var format = Day switch
            {
                "numeric" => "%d",
                "2-digit" => "dd",
                _ => "dd"
            };
            dayValue = dateTime.ToString(format, CultureInfo);
        }

        result.Add(new DateTimePart("day", dayValue));
        hasDate = true;
    }

    private void AddYearPart(DateTime dateTime, List<DateTimePart> result, ref bool hasDate, string separator, bool hasTextualMonth, ChineseCalendarHelper.ChineseCalendarDate? lunisolarDate = null, int? originalYear = null, int? overrideYear = null)
    {
        if (result.Count > 0 && hasDate)
        {
            // For textual month format, use ", " before year if it comes last
            var actualSeparator = hasTextualMonth ? ", " : separator;
            result.Add(new DateTimePart("literal", actualSeparator));
        }

        if (lunisolarDate.HasValue)
        {
            // For Chinese/Dangi calendars, output relatedYear and yearName instead of year
            var relatedYear = lunisolarDate.Value.RelatedYear;
            var yearName = lunisolarDate.Value.YearName;

            // Check locale for formatting - zh locale uses "年" suffix
            var lang = IntlUtilities.GetLanguageSubtag(Locale).ToLowerInvariant();
            var isChineseLocale = string.Equals(lang, "zh", StringComparison.Ordinal);

            // Add relatedYear part
            var relatedYearValue = Year switch
            {
                "numeric" => relatedYear.ToString(CultureInfo),
                "2-digit" => (relatedYear % 100).ToString("00", CultureInfo),
                _ => relatedYear.ToString(CultureInfo)
            };
            result.Add(new DateTimePart("relatedYear", relatedYearValue));

            // Add yearName part (干支 sexagenary cycle name)
            result.Add(new DateTimePart("yearName", yearName));

            // For Chinese locale, add "年" (year) suffix
            if (isChineseLocale)
            {
                result.Add(new DateTimePart("literal", "年"));
            }
        }
        else
        {
            // Use override (calendar-aware) year if available, else the original year (for
            // dates outside .NET DateTime range), else the underlying ISO year.
            var effectiveYear = overrideYear ?? originalYear ?? dateTime.Year;

            // For proleptic Gregorian calendar with era, convert negative years to positive BC years
            // Year 0 in astronomical notation = 1 BC, year -1 = 2 BC, etc.
            int displayYear;
            if (Era != null && effectiveYear <= 0)
            {
                displayYear = 1 - effectiveYear;
            }
            else
            {
                displayYear = effectiveYear; // Keep sign for iso8601/gregorian without era
            }

            var yearValue = Year switch
            {
                // For numeric with era, use plain number without leading zeros
                "numeric" => displayYear.ToString(CultureInfo),
                "2-digit" => (displayYear % 100).ToString("00", CultureInfo),
                _ => displayYear.ToString(CultureInfo)
            };
            result.Add(new DateTimePart("year", yearValue));
        }
        hasDate = true;
    }

    private string FormatWithStyles(DateTime dateTime, DateTime instant, bool isPlain = false)
    {
        // When both dateStyle and timeStyle are specified, combine them appropriately
        if (DateStyle != null && TimeStyle != null)
        {
            // Format date and time separately and combine with ", "
            var datePart = FormatDateStyleOnly(dateTime);
            var timePart = FormatTimeStyle(dateTime, instant, isPlain);
            return $"{datePart}, {timePart}";
        }

        if (DateStyle != null)
        {
            return FormatDateStyleOnly(dateTime);
        }

        if (TimeStyle != null)
        {
            return FormatTimeStyle(dateTime, instant, isPlain);
        }

        return dateTime.ToString("G", CultureInfo);
    }

    private string FormatDateStyleOnly(DateTime dateTime)
    {
        return DateStyle switch
        {
            "full" => dateTime.ToString("D", CultureInfo), // Full date pattern (includes weekday)
            "long" => FormatLongDate(dateTime),  // Long date without weekday
            "medium" => FormatMediumDate(dateTime), // Medium date (same as long for most locales)
            "short" => FormatShortDate(dateTime), // Short date (numeric)
            _ => dateTime.ToString("d", CultureInfo)
        };
    }

    /// <summary>
    /// Formats a date in long style (without weekday), e.g., "May 1, 1886"
    /// </summary>
    private string FormatLongDate(DateTime dateTime)
    {
        // Use MMMM d, yyyy for en-US style, or locale-appropriate pattern
        var lang = IntlUtilities.GetLanguageSubtag(Locale).ToLowerInvariant();
        if (string.Equals(lang, "en", StringComparison.Ordinal))
        {
            return dateTime.ToString("MMMM d, yyyy", CultureInfo);
        }
        // For other locales, use the long date pattern without weekday
        var longPattern = CultureInfo.DateTimeFormat.LongDatePattern;
        // Remove weekday-related format specifiers manually
        var modifiedPattern = RemoveWeekdayFromPattern(longPattern);
        if (string.IsNullOrEmpty(modifiedPattern))
        {
            return dateTime.ToString("MMMM d, yyyy", CultureInfo);
        }
        return dateTime.ToString(modifiedPattern, CultureInfo);
    }

    private static string RemoveWeekdayFromPattern(string pattern)
    {
        // Remove dddd or ddd followed by optional comma/space
        var result = pattern;
        var weekdayPatterns = new[] { "dddd, ", "dddd,", "dddd ", "dddd", "ddd, ", "ddd,", "ddd ", "ddd" };
        foreach (var wp in weekdayPatterns)
        {
            var idx = result.IndexOf(wp, StringComparison.Ordinal);
            if (idx >= 0)
            {
                result = result.Remove(idx, wp.Length);
                break;
            }
        }
        return result.Trim().TrimStart(',').Trim();
    }

    /// <summary>
    /// Formats a date in medium style, e.g., "May 1, 1886"
    /// </summary>
    private string FormatMediumDate(DateTime dateTime)
    {
        // Medium is typically the same as long for most locales
        return FormatLongDate(dateTime);
    }

    /// <summary>
    /// Formats a date in short style, e.g., "5/1/86"
    /// </summary>
    private string FormatShortDate(DateTime dateTime)
    {
        // Use locale's short date pattern but with 2-digit year
        var lang = IntlUtilities.GetLanguageSubtag(Locale).ToLowerInvariant();
        if (string.Equals(lang, "en", StringComparison.Ordinal))
        {
            // US style: M/d/yy with literal slash separator
            return dateTime.ToString("M'/'d'/'yy", CultureInfo);
        }
        // For other locales, use the short date pattern
        return dateTime.ToString("d", CultureInfo);
    }

    /// <summary>
    /// Formats time using timeStyle, respecting hourCycle
    /// </summary>
    private string FormatTimeStyle(DateTime dateTime, DateTime instant, bool isPlain = false)
    {
        // Use ComputeHourValue to handle all hour cycles correctly
        // Style-based formatting always pads 24-hour values (e.g., "05:00:00" not "5:00:00")
        ComputeHourValue(dateTime.Hour, out var hourStr, out var use12Hour, padByDefault: true);

        // Plain Temporal types should not show timeZoneName
        var timeZoneSuffix = "";
        if (!isPlain)
        {
            if (string.Equals(TimeStyle, "full", StringComparison.Ordinal))
            {
                timeZoneSuffix = " " + GetTimeZoneDisplayName(dateTime, instant, longName: true, generic: false);
            }
            else if (string.Equals(TimeStyle, "long", StringComparison.Ordinal))
            {
                timeZoneSuffix = " " + GetTimeZoneDisplayName(dateTime, instant, longName: false, generic: false);
            }
        }

        var minuteStr = dateTime.Minute.ToString("D2", CultureInfo.InvariantCulture);
        var secondStr = dateTime.Second.ToString("D2", CultureInfo.InvariantCulture);
        var dayPeriod = use12Hour ? " " + GetDayPeriod(dateTime.Hour) : "";

        return TimeStyle switch
        {
            "full" => hourStr + ":" + minuteStr + ":" + secondStr + dayPeriod + timeZoneSuffix,
            "long" => hourStr + ":" + minuteStr + ":" + secondStr + dayPeriod + timeZoneSuffix,
            "medium" => hourStr + ":" + minuteStr + ":" + secondStr + dayPeriod,
            "short" => hourStr + ":" + minuteStr + dayPeriod,
            _ => hourStr + ":" + minuteStr + dayPeriod,
        };
    }

    private static string GetDayPeriod(int hour)
    {
        return hour < 12 ? "AM" : "PM";
    }

    private string FormatWithComponents(DateTime dateTime, DateTime instant, int? originalYear = null)
    {
        // Build a custom format string based on component options
        var parts = new List<string>();
        string? eraValue = null;

        // Get locale-specific date format info
        var formatInfo = GetLocaleDateFormat();

        // Weekday
        if (Weekday != null)
        {
            parts.Add(Weekday switch
            {
                "long" => "dddd",
                "short" => "ddd",
                "narrow" => "ddd",
                _ => "ddd"
            });
        }

        // Era - get the era name but add it after formatting (since .NET doesn't support custom eras)
        if (Era != null)
        {
            eraValue = GetEraName(dateTime, Calendar ?? "gregory", Era, originalYear);
        }

        // Add date parts in locale-specific order
        foreach (var component in formatInfo.DateOrder)
        {
            switch (component)
            {
                case 'M' when Month != null:
                    parts.Add(Month switch
                    {
                        "numeric" => "M",
                        "2-digit" => "MM",
                        "long" => "MMMM",
                        "short" => "MMM",
                        "narrow" => "MMM",
                        _ => "MM"
                    });
                    break;
                case 'd' when Day != null:
                    parts.Add(Day switch
                    {
                        "numeric" => "d",
                        "2-digit" => "dd",
                        _ => "dd"
                    });
                    break;
                case 'y' when Year != null:
                    // No originalYear branch here: Format routes a value carrying one through
                    // FormatToParts instead. Splicing the real year in as a quoted literal is what this
                    // used to do, and BuildFormatString reads a part beginning with an apostrophe as an
                    // hour - so it put the date/time separator in front of the year and then ran the
                    // real time fields together behind it: "12/31, 27576011:59:59 PM".
                    parts.Add(Year switch
                    {
                        "numeric" => "yyyy",
                        "2-digit" => "yy",
                        _ => "yyyy"
                    });
                    break;
            }
        }

        // Hour - use pre-computed value to handle all hour cycles (h11/h12/h23/h24)
        bool hourUse12Hour = false;
        if (Hour != null)
        {
            ComputeHourValue(dateTime.Hour, out var hourStr, out var use12Hr);
            hourUse12Hour = use12Hr;
            // Use escaped literal in format string so .NET outputs our pre-computed value
            parts.Add("'" + hourStr + "'");
        }

        // Minute - for time components, "numeric" typically uses 2-digit padding in most locales
        if (Minute != null)
        {
            parts.Add(Minute switch
            {
                "numeric" => "mm",
                "2-digit" => "mm",
                _ => "mm"
            });
        }

        // Second - for time components, "numeric" typically uses 2-digit padding in most locales
        if (Second != null)
        {
            parts.Add(Second switch
            {
                "numeric" => "ss",
                "2-digit" => "ss",
                _ => "ss"
            });
        }

        // Fractional seconds
        if (FractionalSecondDigits.HasValue && FractionalSecondDigits.Value > 0)
        {
            parts.Add(new string('f', FractionalSecondDigits.Value));
        }

        // Day period (AM/PM) - only add "tt" if using 12-hour format with hour specified
        // and DayPeriod is not explicitly specified (DayPeriod uses extended periods)
        var needsAmPm = Hour != null && hourUse12Hour && DayPeriod == null;
        if (needsAmPm)
        {
            parts.Add("tt");
        }

        // Time zone name - compute the display name directly (not via .NET format specifier)
        string? timeZoneNameStr = null;
        if (TimeZoneName != null)
        {
            timeZoneNameStr = GetFormattedTimeZoneName(dateTime, instant);
        }

        // Handle DayPeriod option (extended day periods like "in the morning")
        if (DayPeriod != null)
        {
            // If only dayPeriod is specified (no other components), just return the day period
            if (parts.Count == 0 && eraValue == null)
            {
                return GetExtendedDayPeriod(dateTime.Hour);
            }

            // Otherwise, format with other components and append day period
            string formatted;
            if (parts.Count > 0)
            {
                var formatString = BuildFormatString(parts);
                formatted = dateTime.ToString(formatString, CultureInfo);
            }
            else
            {
                formatted = "";
            }

            // Append era if specified
            if (eraValue != null)
            {
                if (formatted.Length > 0)
                {
                    formatted += " " + eraValue;
                }
                else
                {
                    formatted = eraValue;
                }
            }

            var dayPeriodResult = formatted + " " + GetExtendedDayPeriod(dateTime.Hour);
            if (timeZoneNameStr != null)
            {
                dayPeriodResult += " " + timeZoneNameStr;
            }
            return dayPeriodResult;
        }

        if (parts.Count == 0 && eraValue == null && timeZoneNameStr == null)
        {
            // Default format if no components specified
            return dateTime.ToString("G", CultureInfo);
        }

        // Join parts with appropriate separators
        string result;
        if (parts.Count > 0)
        {
            var formatString2 = BuildFormatString(parts);
            result = dateTime.ToString(formatString2, CultureInfo);
        }
        else
        {
            result = "";
        }

        // Append era if specified
        if (eraValue != null)
        {
            if (result.Length > 0)
            {
                result += " " + eraValue;
            }
            else
            {
                result = eraValue;
            }
        }

        // Append timezone name if specified
        if (timeZoneNameStr != null)
        {
            if (result.Length > 0)
            {
                result += " " + timeZoneNameStr;
            }
            else
            {
                result = timeZoneNameStr;
            }
        }

        return result;
    }

    private string GetHourFormat()
    {
        if (HourCycle != null)
        {
            if (string.Equals(HourCycle, "h11", StringComparison.Ordinal) ||
                string.Equals(HourCycle, "h12", StringComparison.Ordinal))
            {
                return "h12";
            }
            if (string.Equals(HourCycle, "h23", StringComparison.Ordinal) ||
                string.Equals(HourCycle, "h24", StringComparison.Ordinal))
            {
                return "h24";
            }
            return "h12";
        }

        // Default based on locale's short time pattern
        // If pattern contains uppercase H, locale uses 24-hour; lowercase h means 12-hour
        var timePattern = CultureInfo.DateTimeFormat.ShortTimePattern;
        return timePattern.Contains('H') ? "h24" : "h12";
    }

    /// <summary>
    /// Computes the formatted hour string based on the hourCycle, hour option, and actual hour value.
    /// Returns the formatted hour string and whether AM/PM should be shown.
    /// Per ECMA-402: h11=0-11 (12hr), h12=1-12 (12hr), h23=0-23 (24hr), h24=1-24 (24hr).
    /// 24-hour formats always pad to 2 digits; 12-hour formats pad only for "2-digit" option.
    /// </summary>
    /// <summary>
    /// Computes the formatted hour value based on HourCycle and locale defaults.
    /// </summary>
    /// <param name="hour">The 0-23 hour value</param>
    /// <param name="hourStr">Output: formatted hour string</param>
    /// <param name="use12Hour">Output: whether 12-hour format is used (needs AM/PM)</param>
    /// <param name="padByDefault">If true, always pad h23/h24 hours (used by style-based formatting)</param>
    private void ComputeHourValue(int hour, out string hourStr, out bool use12Hour, bool padByDefault = false)
    {
        int hourValue;

        if (string.Equals(HourCycle, "h11", StringComparison.Ordinal))
        {
            hourValue = hour % 12; // 0-11
            use12Hour = true;
        }
        else if (string.Equals(HourCycle, "h24", StringComparison.Ordinal))
        {
            hourValue = hour == 0 ? 24 : hour; // 1-24
            use12Hour = false;
        }
        else if (string.Equals(HourCycle, "h23", StringComparison.Ordinal))
        {
            hourValue = hour; // 0-23
            use12Hour = false;
        }
        else if (string.Equals(HourCycle, "h12", StringComparison.Ordinal))
        {
            hourValue = hour % 12 == 0 ? 12 : hour % 12; // 1-12
            use12Hour = true;
        }
        else
        {
            // No explicit hourCycle - derive from locale using CLDR defaults
            // (not from .NET CultureInfo which may reflect system user overrides)
            var defaultHc = DateTimeFormatPrototype.GetDefaultHourCycle(Locale);
            if (string.Equals(defaultHc, "h11", StringComparison.Ordinal))
            {
                hourValue = hour % 12; // 0-11
                use12Hour = true;
            }
            else if (string.Equals(defaultHc, "h23", StringComparison.Ordinal))
            {
                hourValue = hour; // 0-23
                use12Hour = false;
            }
            else if (string.Equals(defaultHc, "h24", StringComparison.Ordinal))
            {
                hourValue = hour == 0 ? 24 : hour; // 1-24
                use12Hour = false;
            }
            else
            {
                // h12 default
                hourValue = hour % 12 == 0 ? 12 : hour % 12; // 1-12
                use12Hour = true;
            }
        }

        // Per ECMA-402: 24-hour formats (h23, h24) always pad to 2 digits.
        // 12-hour formats only pad when Hour option is "2-digit".
        var pad = !use12Hour || string.Equals(Hour, "2-digit", StringComparison.Ordinal);
        hourStr = pad ? hourValue.ToString("D2", CultureInfo.InvariantCulture) : hourValue.ToString(CultureInfo.InvariantCulture);
    }

    private string BuildFormatString(List<string> parts)
    {
        // Simple join - a more sophisticated implementation would use
        // locale-specific patterns
        var result = new ValueStringBuilder();
        var hasDate = false;
        var hasTime = false;

        // Check if this format uses a textual month (affects separator choice)
        var hasTextualMonth = Month is "short" or "long" or "narrow";

        foreach (var part in parts)
        {
            if (part.Length == 0)
            {
                continue;
            }

            var firstChar = part[0];
            // Escaped literals starting with ' are pre-computed hour values (treated as time component)
            var isHourLiteral = firstChar == '\'';

            if (result.Length > 0)
            {
                // Add separator based on what we're joining
                if (firstChar is 'h' or 'H' or 'm' or 's' or 'f' or 't' || isHourLiteral)
                {
                    if (!hasTime)
                    {
                        if (hasDate)
                        {
                            result.Append("', '"); // Literal ", " between date and time
                        }
                        hasTime = true;
                    }
                    else if (firstChar is not 't' and not 'f' and not '\'')
                    {
                        result.Append(':');
                    }
                    else if (firstChar == 't')
                    {
                        result.Append(' ');
                    }
                    else if (firstChar == 'f')
                    {
                        result.Append('.');
                    }
                }
                else if (firstChar == 'z')
                {
                    result.Append(' ');
                }
                else
                {
                    if (!hasDate)
                    {
                        hasDate = true;
                    }
                    else
                    {
                        // Use appropriate separator based on format type
                        if (hasTextualMonth)
                        {
                            // Textual month format: "Jan 3, 2019"
                            // Use space after month, comma-space before year
                            if (firstChar is 'y' or 'Y')
                            {
                                result.Append("', '"); // Literal ", " before year
                            }
                            else
                            {
                                result.Append(' '); // Space between other parts
                            }
                        }
                        else
                        {
                            // Numeric format: use locale-specific date separator
                            var sep = CultureInfo.DateTimeFormat.DateSeparator;
                            result.Append('\'');
                            result.Append(sep);
                            result.Append('\'');
                        }
                    }
                }
            }
            else
            {
                if (firstChar is 'h' or 'H' or 'm' or 's' or 'f' || isHourLiteral)
                {
                    hasTime = true;
                }
                else if (firstChar is not 't' and not 'z')
                {
                    hasDate = true;
                }
            }

            result.Append(part);
        }

        var formatString = result.ToString();

        // In .NET, single character format strings are interpreted as standard format specifiers
        // We need to prefix with % to indicate it's a custom format
        if (formatString.Length == 1)
        {
            return "%" + formatString;
        }

        return formatString;
    }

    /// <summary>
    /// Returns the formatted parts with their types for formatToParts.
    /// </summary>
    /// <param name="dateTime">The .NET DateTime to format</param>
    /// <param name="originalYear">Optional original JavaScript year (for dates outside .NET DateTime range)</param>
    /// <param name="isPlain">If true, skip timezone conversion (for plain Temporal types)</param>
    internal List<DateTimePart> FormatToParts(DateTime dateTime, int? originalYear = null, bool isPlain = false)
    {
        // Convert to specified timezone if one was provided
        // For plain Temporal types (isPlain=true), skip timezone conversion
        var instant = dateTime;
        if (!isPlain)
        {
            var beforeConversion = dateTime;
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
        }

        var result = new List<DateTimePart>();

        if (DateStyle != null || TimeStyle != null)
        {
            // For style-based formatting, use a simpler approach
            FormatStyleToParts(dateTime, instant, result, originalYear, isPlain);
        }
        else
        {
            FormatComponentsToParts(dateTime, instant, result, originalYear);
        }

        // Apply numbering system transliteration if not using Latin digits
        if (NumberingSystem != null && !string.Equals(NumberingSystem, "latn", StringComparison.OrdinalIgnoreCase))
        {
            for (var i = 0; i < result.Count; i++)
            {
                var part = result[i];
                var transliterated = Data.NumberingSystemData.TransliterateDigits(part.Value, NumberingSystem);
                if (!ReferenceEquals(transliterated, part.Value))
                {
                    result[i] = new DateTimePart(part.Type, transliterated);
                }
            }
        }

        return result;
    }

    private void FormatStyleToParts(DateTime dateTime, DateTime instant, List<DateTimePart> result, int? originalYear, bool isPlain = false)
    {
        // For style-based formatting, decompose into proper parts
        // Map styles to component options and use component-based parts generation
        var hasDate = DateStyle != null;
        var hasTime = TimeStyle != null;

        if (hasDate)
        {
            FormatDateStyleToParts(dateTime, result, originalYear);
        }

        if (hasDate && hasTime)
        {
            // Add separator between date and time
            result.Add(new DateTimePart("literal", ", "));
        }

        if (hasTime)
        {
            FormatTimeStyleToParts(dateTime, instant, result, isPlain);
        }
    }

    /// <summary>
    /// The date half of a dateStyle format. <c>originalYear</c> is the real year when
    /// <c>dateTime</c> stands on a representative one: FormatStyleToParts took it and dropped it, so a
    /// styled format of a date outside DateTime's range printed the substitute's year - 9999 - with
    /// nothing to say it had.
    /// </summary>
    private void FormatDateStyleToParts(DateTime dateTime, List<DateTimePart> result, int? originalYear = null)
    {
        var style = DateStyle;
        var year = originalYear ?? dateTime.Year;

        // Check if using Chinese or Dangi calendar
        var isChineseCalendar = string.Equals(Calendar, "chinese", StringComparison.OrdinalIgnoreCase);
        var isDangiCalendar = string.Equals(Calendar, "dangi", StringComparison.OrdinalIgnoreCase);
        var isLunisolarCalendar = isChineseCalendar || isDangiCalendar;

        // Get Chinese/Dangi calendar date if needed
        ChineseCalendarHelper.ChineseCalendarDate? lunisolarDate = null;
        if (isLunisolarCalendar)
        {
            lunisolarDate = isChineseCalendar
                ? ChineseCalendarHelper.GetChineseDate(dateTime)
                : ChineseCalendarHelper.GetDangiDate(dateTime);
        }

        // Full: weekday, month, day, year
        // Long: month, day, year
        // Medium: month, day, year (abbreviated)
        // Short: month/day/year (numeric)

        if (string.Equals(style, "full", StringComparison.Ordinal))
        {
            result.Add(new DateTimePart("weekday", dateTime.ToString("dddd", CultureInfo)));
            result.Add(new DateTimePart("literal", ", "));
        }

        if (string.Equals(style, "full", StringComparison.Ordinal) ||
            string.Equals(style, "long", StringComparison.Ordinal))
        {
            if (lunisolarDate.HasValue)
            {
                AddLunisolarDateParts(result, lunisolarDate.Value, textualMonth: true);
            }
            else
            {
                result.Add(new DateTimePart("month", dateTime.ToString("MMMM", CultureInfo)));
                result.Add(new DateTimePart("literal", " "));
                result.Add(new DateTimePart("day", dateTime.Day.ToString(CultureInfo)));
                result.Add(new DateTimePart("literal", ", "));
                result.Add(new DateTimePart("year", year.ToString(CultureInfo)));
            }
        }
        else if (string.Equals(style, "medium", StringComparison.Ordinal))
        {
            if (lunisolarDate.HasValue)
            {
                AddLunisolarDateParts(result, lunisolarDate.Value, textualMonth: false);
            }
            else
            {
                result.Add(new DateTimePart("month", dateTime.ToString("MMM", CultureInfo)));
                result.Add(new DateTimePart("literal", " "));
                result.Add(new DateTimePart("day", dateTime.Day.ToString(CultureInfo)));
                result.Add(new DateTimePart("literal", ", "));
                result.Add(new DateTimePart("year", year.ToString(CultureInfo)));
            }
        }
        else // short
        {
            if (lunisolarDate.HasValue)
            {
                AddLunisolarDateParts(result, lunisolarDate.Value, textualMonth: false, shortFormat: true);
            }
            else
            {
                result.Add(new DateTimePart("month", dateTime.Month.ToString(CultureInfo)));
                result.Add(new DateTimePart("literal", "/"));
                result.Add(new DateTimePart("day", dateTime.Day.ToString(CultureInfo)));
                result.Add(new DateTimePart("literal", "/"));
                result.Add(new DateTimePart("year", (year % 100).ToString("D2", CultureInfo)));
            }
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
        result.Add(new DateTimePart("literal", "/"));

        // Day
        result.Add(new DateTimePart("day", date.Day.ToString(CultureInfo)));
        result.Add(new DateTimePart("literal", "/"));

        // Year - use relatedYear and yearName for lunisolar calendars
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

    private void FormatTimeStyleToParts(DateTime dateTime, DateTime instant, List<DateTimePart> result, bool isPlain = false)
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

        // Day period (AM/PM) for 12-hour format
        if (use12Hour)
        {
            result.Add(new DateTimePart("literal", " "));
            result.Add(new DateTimePart("dayPeriod", dateTime.Hour < 12 ? "AM" : "PM"));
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
    /// wall clock is <paramref name="dateTime"/> (<see cref="Format"/>, <see cref="FormatToParts"/>); a generic name never
    /// asks whether it is summer time.
    /// </summary>
    private string GetTimeZoneDisplayName(DateTime dateTime, DateTime instant, bool longName, bool generic)
    {
        if (TimeZone != null)
        {
            if (string.Equals(TimeZone, "UTC", StringComparison.OrdinalIgnoreCase))
            {
                return longName ? "Coordinated Universal Time" : "UTC";
            }

            // Handle offset timezone format like "+00:00", "+03:00", "-07:30"
            var offset = TryParseOffset(TimeZone);
            if (offset.HasValue)
            {
                // ICU names a zero offset zone as GMT itself.
                return offset.Value == TimeSpan.Zero ? "GMT" : FormatGmtOffset(offset.Value, longName);
            }

            // Try CLDR metazone data first (provides locale-correct names)
            var isDst = !generic && IsDaylightSavingTime(TimeZone, instant);
            var cldrName = Data.MetaZoneData.GetDisplayName(TimeZone, isDst, longName, generic);
            if (cldrName != null)
            {
                return cldrName;
            }

            // A zone CLDR names, but not in this form - Europe/London's short summer name - is written in CLDR's GMT format.
            if (Data.MetaZoneData.HasNames(TimeZone))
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
        // No explicit timezone: use the engine's default timezone
        var defaultTz = _engine.Options.TimeSystem.DefaultTimeZone;

        var defaultIsDst = !generic && IsDaylightSavingTime(defaultTz, instant);

        // Try to get an IANA timezone ID for the CLDR lookup.
        // The IanaToMetaZone table also includes Windows timezone ID aliases for .NET Framework compatibility.
        var defaultTzId = defaultTz.Id;
#if NET8_0_OR_GREATER
        if (!defaultTz.HasIanaId && TimeZoneInfo.TryConvertWindowsIdToIanaId(defaultTzId, out var defaultIanaId))
        {
            defaultTzId = defaultIanaId;
        }
#endif

        var defaultCldrName = Data.MetaZoneData.GetDisplayName(defaultTzId, defaultIsDst, longName, generic);
        if (defaultCldrName != null)
        {
            return defaultCldrName;
        }

        if (Data.MetaZoneData.HasNames(defaultTzId))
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
    /// An offset in CLDR's GMT format, as ICU 78 writes it: long "GMT+01:00", short "GMT+1" or "GMT+5:30", and a zero offset
    /// "GMT+00:00" and "GMT+0".
    /// </summary>
    private static string FormatGmtOffset(TimeSpan offset, bool longName)
    {
        var sign = offset < TimeSpan.Zero ? "-" : "+";
        var absOffset = offset < TimeSpan.Zero ? offset.Negate() : offset;

        if (longName)
        {
            return $"GMT{sign}{absOffset.Hours:D2}:{absOffset.Minutes:D2}";
        }

        if (absOffset.Minutes == 0)
        {
            return $"GMT{sign}{absOffset.Hours}";
        }

        return $"GMT{sign}{absOffset.Hours}:{absOffset.Minutes:D2}";
    }

    /// <summary>
    /// Gets the formatted timezone name based on the TimeZoneName option.
    /// </summary>
    private string GetFormattedTimeZoneName(DateTime dateTime, DateTime instant)
    {
        if (string.Equals(TimeZoneName, "long", StringComparison.Ordinal))
        {
            return GetTimeZoneDisplayName(dateTime, instant, longName: true, generic: false);
        }
        if (string.Equals(TimeZoneName, "longGeneric", StringComparison.Ordinal))
        {
            return GetTimeZoneDisplayName(dateTime, instant, longName: true, generic: true);
        }
        if (string.Equals(TimeZoneName, "short", StringComparison.Ordinal))
        {
            return GetTimeZoneDisplayName(dateTime, instant, longName: false, generic: false);
        }
        if (string.Equals(TimeZoneName, "shortGeneric", StringComparison.Ordinal))
        {
            return GetTimeZoneDisplayName(dateTime, instant, longName: false, generic: true);
        }
        if (string.Equals(TimeZoneName, "longOffset", StringComparison.Ordinal))
        {
            return FormatGmtOffset(OffsetOf(dateTime, instant), longName: true);
        }
        if (string.Equals(TimeZoneName, "shortOffset", StringComparison.Ordinal))
        {
            return FormatGmtOffset(OffsetOf(dateTime, instant), longName: false);
        }
        return GetTimeZoneDisplayName(dateTime, instant, longName: false, generic: false);
    }

    private void FormatComponentsToParts(DateTime dateTime, DateTime instant, List<DateTimePart> result, int? originalYear = null)
    {
        var hasDate = false;
        var hasTime = false;

        // Check if using Chinese or Dangi calendar
        var isChineseCalendar = string.Equals(Calendar, "chinese", StringComparison.OrdinalIgnoreCase);
        var isDangiCalendar = string.Equals(Calendar, "dangi", StringComparison.OrdinalIgnoreCase);
        var isLunisolarCalendar = isChineseCalendar || isDangiCalendar;

        // Get Chinese/Dangi calendar date if needed
        ChineseCalendarHelper.ChineseCalendarDate? lunisolarDate = null;
        if (isLunisolarCalendar)
        {
            lunisolarDate = isChineseCalendar
                ? ChineseCalendarHelper.GetChineseDate(dateTime)
                : ChineseCalendarHelper.GetDangiDate(dateTime);
        }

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
                "short" => "ddd",
                "narrow" => "ddd",
                _ => "ddd"
            };
            result.Add(new DateTimePart("weekday", dateTime.ToString(format, CultureInfo)));
            hasDate = true;
        }

        // For non-ISO non-lunisolar calendars, derive (calYear, calMonth, calDay) from the
        // calendar so the year/month/day components reflect the calendar — not the underlying
        // ISO date. Test262 (DateTimeFormat compare-to-temporal) verifies that DTF formats
        // values matching Temporal's calendar-aware year/month/day for buddhist/coptic/hebrew/
        // persian/etc.
        ResolveCalendarFieldsForFormatting(dateTime, originalYear, out var calOverrideYear, out var calOverrideMonth, out var calOverrideDay);

        // Add date components in locale-specific order
        foreach (var component in dateOrder)
        {
            switch (component)
            {
                case 'M' when Month != null:
                    AddMonthPart(dateTime, result, ref hasDate, dateSeparator, hasTextualMonth, lunisolarDate, calOverrideMonth);
                    break;
                case 'd' when Day != null:
                    AddDayPart(dateTime, result, ref hasDate, dateSeparator, hasTextualMonth, lunisolarDate, calOverrideDay);
                    break;
                case 'y' when Year != null:
                    AddYearPart(dateTime, result, ref hasDate, dateSeparator, hasTextualMonth, lunisolarDate, originalYear, calOverrideYear);
                    break;
            }
        }

        // Era (after date components)
        if (Era != null)
        {
            var eraName = GetEraName(dateTime, Calendar ?? "gregory", Era, originalYear);
            if (eraName != null)
            {
                if (result.Count > 0)
                {
                    result.Add(new DateTimePart("literal", " "));
                }
                result.Add(new DateTimePart("era", eraName));
            }
        }

        // Hour - use pre-computed value to handle all hour cycles (h11/h12/h23/h24)
        bool hourUse12Hour = false;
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
            // Per ECMA-402, minute and second use 2-digit format for both "numeric" and "2-digit"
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
            // Per ECMA-402, minute and second use 2-digit format for both "numeric" and "2-digit"
            result.Add(new DateTimePart("second", dateTime.Second.ToString("D2", CultureInfo)));
            hasTime = true;
        }

        // Fractional seconds
        if (FractionalSecondDigits.HasValue && FractionalSecondDigits.Value > 0)
        {
            // Use the decimal separator for the numbering system (e.g., ٫ for Arabic)
            var decimalSeparator = NumberingSystem != null
                ? Data.NumberingSystemData.GetDecimalSeparator(NumberingSystem).ToString()
                : ".";
            result.Add(new DateTimePart("literal", decimalSeparator));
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
            result.Add(new DateTimePart("dayPeriod", GetExtendedDayPeriod(dateTime.Hour)));
        }
        else if (Hour != null && hourUse12Hour)
        {
            result.Add(new DateTimePart("literal", " "));
            result.Add(new DateTimePart("dayPeriod", dateTime.ToString("tt", CultureInfo)));
        }

        // Time zone name
        if (TimeZoneName != null)
        {
            result.Add(new DateTimePart("literal", " "));
            result.Add(new DateTimePart("timeZoneName", GetFormattedTimeZoneName(dateTime, instant)));
        }

        // If no parts were added, use default format
        if (result.Count == 0)
        {
            var formatted = dateTime.ToString("G", CultureInfo);
            result.Add(new DateTimePart("literal", formatted));
        }
    }

    /// <summary>
    /// Gets the extended day period string based on the hour and dayPeriod style.
    /// CLDR defines: night1 (21:00-05:59), morning1 (06:00-11:59), noon (12:00),
    /// afternoon1 (12:01-17:59), evening1 (18:00-20:59)
    /// </summary>
    private string GetExtendedDayPeriod(int hour)
    {
        // For English locale (en), use CLDR day period names
        // Other locales would need locale-specific data
        var lang = IntlUtilities.GetLanguageSubtag(Locale);

        if (string.Equals(lang, "en", StringComparison.OrdinalIgnoreCase))
        {
            return DayPeriod switch
            {
                "long" => hour switch
                {
                    >= 0 and < 6 => "at night",
                    >= 6 and < 12 => "in the morning",
                    12 => "noon",
                    > 12 and < 18 => "in the afternoon",
                    >= 18 and < 21 => "in the evening",
                    _ => "at night"
                },
                "short" => hour switch
                {
                    >= 0 and < 6 => "at night",
                    >= 6 and < 12 => "in the morning",
                    12 => "noon",
                    > 12 and < 18 => "in the afternoon",
                    >= 18 and < 21 => "in the evening",
                    _ => "at night"
                },
                "narrow" => hour switch
                {
                    >= 0 and < 6 => "at night",
                    >= 6 and < 12 => "in the morning",
                    12 => "n",
                    > 12 and < 18 => "in the afternoon",
                    >= 18 and < 21 => "in the evening",
                    _ => "at night"
                },
                _ => hour < 12 ? "AM" : "PM"
            };
        }

        // Default: use AM/PM
        return hour < 12 ? "AM" : "PM";
    }

    internal readonly record struct DateTimePart(string Type, string Value);
}
