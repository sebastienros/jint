using System.Runtime.InteropServices;
using Jint.Native.Object;
using Jint.Runtime;

namespace Jint.Native.Temporal;

/// <summary>
/// The fields an operation reads from an object: the field name lists it gives to PrepareCalendarFields.
/// </summary>
[Flags]
internal enum CalendarFieldNames
{
    None = 0,

    Day = 1,

    /// <summary><c>month</c> and <c>monthCode</c>.</summary>
    Month = 1 << 1,

    /// <summary><c>year</c>, and in a calendar with eras <c>era</c> and <c>eraYear</c>.</summary>
    Year = 1 << 2,

    Time = 1 << 3,
    Offset = 1 << 4,
    TimeZone = 1 << 5,

    /// <summary>With <see cref="TimeZone"/>: an object without a time zone is refused.</summary>
    TimeZoneRequired = 1 << 6,

    YearMonth = Year | Month,
    MonthDay = Month | Day,
    Date = Year | Month | Day,
}

/// <summary>
/// A Calendar Fields Record: what an object, or a date in a calendar, says of a date and a time. Each field is null when it
/// was not given. https://tc39.es/proposal-temporal/#sec-temporal-calendar-fields-records
/// </summary>
/// <remarks>
/// The year is a <see cref="double"/>, because an iso8601 month-day takes any year. A date in a year past the
/// <see cref="int"/> range is outside the limits, and so is the <see cref="int"/> the year is cast to.
/// </remarks>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct CalendarFieldsRecord(
    int? Day = null,
    string? Era = null,
    int? EraYear = null,
    int? Hour = null,
    int? Microsecond = null,
    int? Millisecond = null,
    int? Minute = null,
    int? Month = null,
    string? MonthCode = null,
    int? Nanosecond = null,
    long? OffsetNanoseconds = null,
    int? Second = null,
    string? TimeZone = null,
    double? Year = null)
{
    /// <summary>
    /// Reads and converts the fields <paramref name="names"/> asks for in alphabetical order. A missing one is no error here:
    /// that is for the conversion to a date, which follows the options of the operation. The record equals the default one
    /// when the object has none of the fields. https://tc39.es/proposal-temporal/#sec-temporal-preparecalendarfields
    /// </summary>
    internal static CalendarFieldsRecord Read(Engine engine, Realm realm, ObjectInstance obj, string calendar, CalendarFieldNames names)
    {
        var hasDay = Has(names, CalendarFieldNames.Day);
        var hasMonth = Has(names, CalendarFieldNames.Month);
        var hasYear = Has(names, CalendarFieldNames.Year);
        var hasEra = hasYear && TemporalHelpers.CalendarUsesEras(calendar);
        var hasTime = Has(names, CalendarFieldNames.Time);

        // The arguments are evaluated in the order they are written in, which is the alphabetical one
        return new CalendarFieldsRecord(
            Day: hasDay ? ReadPositiveInteger(realm, obj, "day") : null,
            Era: hasEra ? ReadString(obj, "era") : null,
            EraYear: hasEra ? ReadInteger(realm, obj, "eraYear") : null,
            Hour: hasTime ? ReadInteger(realm, obj, "hour") : null,
            Microsecond: hasTime ? ReadInteger(realm, obj, "microsecond") : null,
            Millisecond: hasTime ? ReadInteger(realm, obj, "millisecond") : null,
            Minute: hasTime ? ReadInteger(realm, obj, "minute") : null,
            Month: hasMonth ? ReadPositiveInteger(realm, obj, "month") : null,
            MonthCode: hasMonth ? ReadMonthCode(realm, obj) : null,
            Nanosecond: hasTime ? ReadInteger(realm, obj, "nanosecond") : null,
            OffsetNanoseconds: Has(names, CalendarFieldNames.Offset) ? ReadOffset(realm, obj) : null,
            Second: hasTime ? ReadInteger(realm, obj, "second") : null,
            TimeZone: Has(names, CalendarFieldNames.TimeZone)
                ? ReadTimeZone(engine, realm, obj, required: Has(names, CalendarFieldNames.TimeZoneRequired))
                : null,
            Year: hasYear ? ReadYear(realm, obj) : null);
    }

    private static bool Has(CalendarFieldNames names, CalendarFieldNames name) => (names & name) != CalendarFieldNames.None;

    private static int? ReadInteger(Realm realm, ObjectInstance obj, string name)
    {
        var value = obj.Get(name);
        return value.IsUndefined() ? null : TemporalHelpers.ToIntegerWithTruncationAsInt(realm, value);
    }

    private static int? ReadPositiveInteger(Realm realm, ObjectInstance obj, string name)
    {
        var value = obj.Get(name);
        return value.IsUndefined() ? null : TemporalHelpers.ToPositiveIntegerWithTruncation(realm, value);
    }

    private static double? ReadYear(Realm realm, ObjectInstance obj)
    {
        var value = obj.Get("year");
        return value.IsUndefined() ? null : TemporalHelpers.ToIntegerWithTruncation(realm, value);
    }

    private static string? ReadString(ObjectInstance obj, string name)
    {
        var value = obj.Get(name);
        return value.IsUndefined() ? null : TypeConverter.ToString(value);
    }

    private static string? ReadMonthCode(Realm realm, ObjectInstance obj)
    {
        var value = obj.Get("monthCode");
        if (value.IsUndefined())
        {
            return null;
        }

        var primitive = TypeConverter.ToPrimitive(value, Types.String);
        if (!primitive.IsString())
        {
            Throw.TypeError(realm, "monthCode must be a string");
        }

        // Only the format is checked here: whether the calendar has such a month is an error after a missing field
        var monthCode = primitive.ToString();
        TemporalHelpers.ParseMonthCode(realm, monthCode);
        return monthCode;
    }

    private static long? ReadOffset(Realm realm, ObjectInstance obj)
    {
        var value = obj.Get("offset");
        return value.IsUndefined() ? null : TemporalHelpers.ToOffsetNanoseconds(realm, value);
    }

    private static string? ReadTimeZone(Engine engine, Realm realm, ObjectInstance obj, bool required)
    {
        var value = obj.Get("timeZone");
        if (!value.IsUndefined())
        {
            return TemporalHelpers.ToTemporalTimeZoneIdentifier(engine, realm, value);
        }

        if (required)
        {
            Throw.TypeError(realm, "Missing timeZone");
        }

        return null;
    }

    /// <summary>
    /// The day, the month code and the year a date has in a calendar, as far as <paramref name="names"/> asks for them.
    /// https://tc39.es/proposal-temporal/#sec-temporal-isodatetofields
    /// </summary>
    internal static CalendarFieldsRecord FromIsoDate(Engine engine, string calendar, in IsoDate isoDate, CalendarFieldNames names)
    {
        int day;
        int year;
        string monthCode;
        if (NonIsoCalendars.IsNonIsoCalendar(calendar))
        {
            var date = NonIsoCalendars.IsoToCalendarDate(calendar, in isoDate, engine);
            day = date.Day;
            monthCode = date.MonthCode;
            year = date.Year;
        }
        else
        {
            day = isoDate.Day;
            monthCode = TemporalHelpers.CalendarMonthCode(calendar, in isoDate, engine);
            year = TemporalHelpers.CalendarYear(calendar, isoDate.Year);
        }

        return new CalendarFieldsRecord(
            Day: Has(names, CalendarFieldNames.Day) ? day : null,
            MonthCode: Has(names, CalendarFieldNames.Month) ? monthCode : null,
            Year: Has(names, CalendarFieldNames.Year) ? year : null);
    }

    /// <summary>The fields a date and its time have in a calendar.</summary>
    internal static CalendarFieldsRecord FromIsoDateTime(Engine engine, string calendar, in IsoDateTime isoDateTime)
    {
        return FromIsoDate(engine, calendar, isoDateTime.Date, CalendarFieldNames.Date) with
        {
            Hour = isoDateTime.Hour,
            Microsecond = isoDateTime.Microsecond,
            Millisecond = isoDateTime.Millisecond,
            Minute = isoDateTime.Minute,
            Nanosecond = isoDateTime.Nanosecond,
            Second = isoDateTime.Second,
        };
    }

    /// <summary>
    /// These fields with those of <paramref name="additional"/> in their place. A month and a month code replace each other, and
    /// so do a year and an era with its year. https://tc39.es/proposal-temporal/#sec-temporal-calendarmergefields
    /// </summary>
    internal CalendarFieldsRecord Merge(in CalendarFieldsRecord additional)
    {
        var replacesMonth = additional.Month.HasValue || additional.MonthCode is not null;
        var replacesYear = additional.Year.HasValue || additional.Era is not null || additional.EraYear.HasValue;

        return new CalendarFieldsRecord(
            Day: additional.Day ?? Day,
            Era: replacesYear ? additional.Era : Era,
            EraYear: replacesYear ? additional.EraYear : EraYear,
            Hour: additional.Hour ?? Hour,
            Microsecond: additional.Microsecond ?? Microsecond,
            Millisecond: additional.Millisecond ?? Millisecond,
            Minute: additional.Minute ?? Minute,
            Month: replacesMonth ? additional.Month : Month,
            MonthCode: replacesMonth ? additional.MonthCode : MonthCode,
            Nanosecond: additional.Nanosecond ?? Nanosecond,
            OffsetNanoseconds: additional.OffsetNanoseconds ?? OffsetNanoseconds,
            Second: additional.Second ?? Second,
            TimeZone: additional.TimeZone ?? TimeZone,
            Year: replacesYear ? additional.Year : Year);
    }

    /// <summary>
    /// The date the fields name, or a RangeError when the calendar does not have it or it is outside the limits.
    /// https://tc39.es/proposal-temporal/#sec-temporal-calendardatefromfields
    /// </summary>
    internal IsoDate ToIsoDate(Engine engine, Realm realm, string calendar, string overflow)
    {
        if (!Day.HasValue)
        {
            Throw.TypeError(realm, "Missing day");
        }

        var year = ResolveYearAndMonth(engine, realm, calendar, out var month);
        var date = TemporalHelpers.CalendarDateToISO(engine, calendar, year, month, Day.Value, overflow, MonthCode);
        if (date is null)
        {
            Throw.RangeError(realm, "Invalid date");
        }

        return date.Value;
    }

    /// <summary>
    /// The first day of the month the fields name, or a RangeError when the calendar does not have the month or it is outside
    /// the limits. https://tc39.es/proposal-temporal/#sec-temporal-calendaryearmonthfromfields
    /// </summary>
    internal IsoDate ToIsoYearMonth(Engine engine, Realm realm, string calendar, string overflow)
    {
        var year = ResolveYearAndMonth(engine, realm, calendar, out var month);
        var date = TemporalHelpers.CalendarDateToUnlimitedISO(engine, calendar, year, month, day: 1, overflow, MonthCode);
        if (date is null || !TemporalHelpers.ISOYearMonthWithinLimits(date.Value.Year, date.Value.Month))
        {
            Throw.RangeError(realm, "Invalid year-month");
        }

        return date.Value;
    }

    /// <summary>
    /// The date and the time the fields name. https://tc39.es/proposal-temporal/#sec-temporal-interprettemporaldatetimefields
    /// </summary>
    internal IsoDateTime ToIsoDateTime(Engine engine, Realm realm, string calendar, string overflow)
    {
        var date = ToIsoDate(engine, realm, calendar, overflow);
        var time = TemporalHelpers.RegulateIsoTime(
            Hour ?? 0, Minute ?? 0, Second ?? 0, Millisecond ?? 0, Microsecond ?? 0, Nanosecond ?? 0, overflow);
        if (time is null)
        {
            Throw.RangeError(realm, "Invalid time");
        }

        return new IsoDateTime(date, time.Value);
    }

    /// <summary>
    /// The year and the month of a date or a year-month. What is missing is a TypeError, and comes before the RangeError for
    /// what does not fit together. https://tc39.es/proposal-temporal/#sec-temporal-calendarresolvefields
    /// </summary>
    private int ResolveYearAndMonth(Engine engine, Realm realm, string calendar, out int month)
    {
        if (Month is null && MonthCode is null)
        {
            Throw.TypeError(realm, "Missing month/monthCode");
        }

        var year = ResolveYear(realm, calendar);
        if (year is null)
        {
            Throw.TypeError(realm, "Missing year/era/eraYear");
        }

        month = ResolveMonth(engine, realm, calendar, year.Value);
        return year.Value;
    }

    /// <summary>
    /// The year the fields give, by itself or as the year of an era, or null when they give none.
    /// https://tc39.es/proposal-temporal/#sec-temporal-nonisoresolvefields
    /// </summary>
    internal int? ResolveYear(Realm realm, string calendar)
    {
        var yearOfEra = TemporalHelpers.YearOfEra(realm, calendar, Era, EraYear);
        if (yearOfEra.HasValue && Year.HasValue && Year.Value != yearOfEra.Value)
        {
            Throw.RangeError(realm, "Mismatching era/eraYear");
        }

        return yearOfEra ?? (int?) Year;
    }

    /// <summary>
    /// The month to convert with <see cref="MonthCode"/>: the ordinal one, or 0 where the calendar takes the month from the code.
    /// A code the calendar does not have, or one that names another month than <see cref="Month"/>, is a RangeError whatever the
    /// overflow option says. One of the two has to be there.
    /// </summary>
    internal int ResolveMonth(Engine engine, Realm realm, string calendar, int year)
    {
        if (MonthCode is null)
        {
            return Month.GetValueOrDefault();
        }

        // islamic and islamic-rgsa count as iso8601 does here
        if (!NonIsoCalendars.IsNonIsoCalendar(calendar))
        {
            var month = TemporalHelpers.ParseMonthCode(realm, MonthCode);
            if (MonthCode.Length == 4 || month is < 1 or > 12)
            {
                Throw.RangeError(realm, $"Month {MonthCode} is not valid for calendar {calendar}");
            }

            if (Month.HasValue && Month.Value != month)
            {
                Throw.RangeError(realm, "Mismatching month/monthCode");
            }

            return month;
        }

        if (!NonIsoCalendars.IsValidMonthCode(calendar, MonthCode))
        {
            Throw.RangeError(realm, $"Month {MonthCode} is not valid for calendar {calendar}");
        }

        if (Month.HasValue && !NonIsoCalendars.MonthAndMonthCodeAgree(engine, calendar, year, Month.Value, MonthCode))
        {
            Throw.RangeError(realm, "Mismatching month/monthCode");
        }

        return 0;
    }
}
