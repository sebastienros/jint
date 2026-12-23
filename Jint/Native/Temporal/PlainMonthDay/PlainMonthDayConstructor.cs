using System.Runtime.InteropServices;
using Jint.Native.Function;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;

namespace Jint.Native.Temporal;

/// <summary>
/// https://tc39.es/proposal-temporal/#sec-temporal.plainmonthday
/// </summary>
[JsObject(UseShape = true)]
internal sealed partial class PlainMonthDayConstructor : Constructor
{
    private static readonly JsString _functionName = new("PlainMonthDay");

    internal PlainMonthDayConstructor(
        Engine engine,
        Realm realm,
        FunctionPrototype functionPrototype,
        ObjectPrototype objectPrototype) : base(engine, realm, _functionName)
    {
        _prototype = functionPrototype;
        PrototypeObject = new PlainMonthDayPrototype(engine, realm, this, objectPrototype);
        _length = new PropertyDescriptor(JsNumber.Create(2), PropertyFlag.Configurable);
        _prototypeDescriptor = new PropertyDescriptor(PrototypeObject, PropertyFlag.AllForbidden);
    }

    public PlainMonthDayPrototype PrototypeObject { get; }

    protected override void Initialize() => CreateProperties_Generated();


    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal.plainmonthday.from
    /// </summary>
    [JsFunction(Length = 1)]
    private JsPlainMonthDay From(JsValue thisObject, JsValue item, JsValue optionsValue)
    {
        // For existing PlainMonthDay (cloning), validate options first then convert
        if (item is JsPlainMonthDay)
        {
            // Read options first (per spec, options are accessed before conversion)
            if (!optionsValue.IsUndefined())
            {
                TemporalHelpers.GetOverflowOption(_realm, optionsValue);
            }

            return ToTemporalMonthDay(item, "constrain");
        }

        if (item.IsString())
        {
            return ToTemporalMonthDayFromString(item.ToString(), optionsValue);
        }

        // For objects, read fields first, then options (order matters for observable side effects)
        if (item.IsObject())
        {
            var obj = item.AsObject();
            return ToTemporalMonthDayFromFields(obj, optionsValue);
        }

        Throw.TypeError(_realm, "Invalid month-day");
        return null!;
    }

    protected internal override JsValue Call(JsValue thisObject, JsCallArguments arguments)
    {
        Throw.TypeError(_realm, "Temporal.PlainMonthDay cannot be called as a function");
        return Undefined;
    }

    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal.plainmonthday
    /// </summary>
    public override ObjectInstance Construct(JsCallArguments arguments, JsValue newTarget)
    {
        var month = TemporalHelpers.ToIntegerWithTruncationAsInt(_realm, arguments.At(0));
        var day = TemporalHelpers.ToIntegerWithTruncationAsInt(_realm, arguments.At(1));
        var calendarArg = arguments.At(2);
        var referenceYear = arguments.At(3);

        var calendar = TemporalHelpers.ToConstructorCalendar(_engine, _realm, calendarArg);

        // Use a reference year - 1972 is a leap year so Feb 29 is valid
        var year = referenceYear.IsUndefined() ? 1972 : TemporalHelpers.ToIntegerWithTruncationAsInt(_realm, referenceYear);

        var date = TemporalHelpers.RegulateIsoDate(year, month, day, "reject");
        if (date is null)
        {
            Throw.RangeError(_realm, "Invalid month-day");
        }

        return Construct(date.Value, calendar, newTarget);
    }

    internal JsPlainMonthDay Construct(IsoDate isoDate, string calendar = "iso8601", JsValue? newTarget = null)
    {
        // OrdinaryCreateFromConstructor for subclassing support
        var proto = newTarget is null
            ? PrototypeObject
            : _realm.Intrinsics.Function.GetPrototypeFromConstructor(newTarget, static intrinsics => intrinsics.TemporalPlainMonthDay.PrototypeObject);

        return new JsPlainMonthDay(_engine, proto, isoDate, calendar);
    }

    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal-totemporalmonthday
    /// </summary>
    internal JsPlainMonthDay ToTemporalMonthDay(JsValue item, string overflow)
    {
        if (item is JsPlainMonthDay plainMonthDay)
        {
            // Return a copy, not the same object
            return Construct(plainMonthDay.IsoDate, plainMonthDay.Calendar);
        }

        if (item.IsString())
        {
            return ToTemporalMonthDayFromString(item.ToString(), Undefined);
        }

        if (item.IsObject())
        {
            // For internal callers that pass objects, use the overflow parameter
            var obj = item.AsObject();
            return ToTemporalMonthDayFromFields(obj, Undefined);
        }

        Throw.TypeError(_realm, "Invalid month-day");
        return null!;
    }

    /// <summary>
    /// The string steps of https://tc39.es/proposal-temporal/#sec-temporal-totemporalmonthday.
    /// The options are read once the string is known to be valid, and before its date is checked against the limits.
    /// </summary>
    private JsPlainMonthDay ToTemporalMonthDayFromString(string item, JsValue options)
    {
        var parts = TemporalHelpers.ParsePlainString(_engine, _realm, item, out var calendar);
        var date = parts.Date ?? parts.MonthDay;
        if (date is null)
        {
            Throw.RangeError(_realm, "Invalid month-day string");
        }

        TemporalHelpers.GetOverflowOption(_realm, options);

        // The iso8601 calendar does not use the year, so there any year will do
        if (!string.Equals(calendar, "iso8601", StringComparison.Ordinal)
            && !TemporalHelpers.IsValidIsoDateTime(date.Value.Year, date.Value.Month, date.Value.Day))
        {
            Throw.RangeError(_realm, "Date is outside valid range");
        }

        return Construct(TemporalHelpers.IsoDateForCalendarMonthDay(_engine, _realm, calendar, date.Value), calendar);
    }

    /// <summary>
    /// The property bag steps of https://tc39.es/proposal-temporal/#sec-temporal-totemporalmonthday.
    /// </summary>
    private JsPlainMonthDay ToTemporalMonthDayFromFields(ObjectInstance obj, JsValue optionsValue)
    {
        var calendarValue = obj.Get("calendar");
        var calendar = calendarValue.IsUndefined()
            ? "iso8601"
            : TemporalHelpers.ToTemporalCalendarIdentifier(_engine, _realm, calendarValue);

        var fields = ReadFields(obj, calendar);
        var overflow = TemporalHelpers.GetOverflowOption(_realm, optionsValue);
        return FromFields(calendar, in fields, overflow);
    }

    /// <summary>
    /// The calendar fields of a month-day, each of them null when it was not given.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct MonthDayFields(int? Day, string? Era, int? EraYear, int? Month, string? MonthCode, int? Year);

    /// <summary>
    /// Reads and converts the fields of a month-day in alphabetical order, without asking for any of them.
    /// https://tc39.es/proposal-temporal/#sec-temporal-preparecalendarfields
    /// </summary>
    internal MonthDayFields ReadFields(ObjectInstance obj, string calendar)
    {
        var dayValue = obj.Get("day");
        int? day = dayValue.IsUndefined() ? null : TemporalHelpers.ToPositiveIntegerWithTruncation(_realm, dayValue);

        var (era, eraYear) = TemporalHelpers.ReadEra(_realm, obj, calendar);

        var monthValue = obj.Get("month");
        int? month = monthValue.IsUndefined() ? null : TemporalHelpers.ToPositiveIntegerWithTruncation(_realm, monthValue);

        var monthCodeValue = obj.Get("monthCode");
        string? monthCode = null;
        if (!monthCodeValue.IsUndefined())
        {
            var primitive = TypeConverter.ToPrimitive(monthCodeValue, Types.String);
            if (!primitive.IsString())
            {
                Throw.TypeError(_realm, "monthCode must be a string");
            }

            // Only the format is checked here; whether the calendar has such a month is not known before the year is read
            monthCode = primitive.ToString();
            TemporalHelpers.ParseMonthCode(_realm, monthCode);
        }

        var yearValue = obj.Get("year");
        int? year = null;
        if (!yearValue.IsUndefined())
        {
            // The year of an iso8601 month-day only decides whether February has a 29th day, so any year will do
            year = string.Equals(calendar, "iso8601", StringComparison.Ordinal)
                ? TemporalHelpers.ToLeapYearEquivalentIsoYear(TemporalHelpers.ToIntegerWithTruncation(_realm, yearValue))
                : TemporalHelpers.ToIntegerWithTruncationAsInt(_realm, yearValue);
        }

        return new MonthDayFields(day, era, eraYear, month, monthCode, year);
    }

    /// <summary>
    /// Creates the month-day the fields name, with the reference date it has whatever year they give.
    /// https://tc39.es/proposal-temporal/#sec-temporal-calendarmonthdayfromfields
    /// </summary>
    internal JsPlainMonthDay FromFields(string calendar, in MonthDayFields fields, string overflow)
    {
        var isIso8601 = string.Equals(calendar, "iso8601", StringComparison.Ordinal);
        var monthCode = fields.MonthCode;

        // Required-field checks (TypeError) MUST come before the checks of the values (RangeError).
        if (fields.Day is not { } day)
        {
            Throw.TypeError(_realm, "Missing day");
            return null!;
        }

        if (fields.Month is null && monthCode is null)
        {
            Throw.TypeError(_realm, "Missing month/monthCode");
        }

        var yearOfEra = TemporalHelpers.YearOfEra(_realm, calendar, fields.Era, fields.EraYear);
        var givenYear = fields.Year ?? yearOfEra;
        var hasYear = givenYear.HasValue;

        // Which month an ordinal names depends on the year, so every calendar but iso8601 needs one with it.
        if (!isIso8601 && !hasYear && (monthCode is null || fields.Month.HasValue))
        {
            Throw.TypeError(_realm, "year is required when month is provided for a non-ISO calendar");
        }

        if (yearOfEra.HasValue && yearOfEra != givenYear)
        {
            Throw.RangeError(_realm, "Mismatching era/eraYear");
        }

        var month = fields.Month ?? 0;
        var year = givenYear ?? 1972;
        var monthFromCode = monthCode is null ? 0 : TemporalHelpers.ParseMonthCode(_realm, monthCode);

        // A month code the calendar does not have, or a leap month it does not have, is a RangeError whatever the overflow.
        if (monthCode is not null)
        {
            if (TemporalHelpers.IsGregorianBasedCalendar(calendar))
            {
                if (monthCode.Length == 4 || monthFromCode is < 1 or > 12)
                {
                    Throw.RangeError(_realm, $"Month {monthCode} is not valid for calendar {calendar}");
                }
            }
            else if (!NonIsoCalendars.TryValidateMonthCode(calendar, monthCode, out var displayMonth))
            {
                var max = NonIsoCalendars.MaxDisplayMonth(calendar) ?? 12;
                Throw.RangeError(_realm, $"Invalid month: {displayMonth}; must be between 1-{max}");
            }
        }

        // month and monthCode must name the same month
        month = TemporalHelpers.ValidateMonthAndMonthCode(_engine, _realm, calendar, year, month, monthCode, monthFromCode);

        // For non-ISO calendars, convert calendar year/month/day to ISO.
        if (!TemporalHelpers.IsGregorianBasedCalendar(calendar))
        {
            // A given year decides which month and day the fields name: it constrains or rejects them, and a leap
            // month the year does not have becomes a regular one. The year itself is not kept; the reference year
            // is searched for the month code and the day of that date.
            var finalOverflow = overflow;
            if (hasYear)
            {
                var validated = TemporalHelpers.CalendarDateToISO(_engine, _realm, calendar, year, month, day, overflow, monthCode);
                if (validated is null)
                {
                    Throw.RangeError(_realm, "Invalid month-day");
                }

                CheckIsoYear(validated.Value.Year);
                var calendarFields = NonIsoCalendars.IsoToCalendarDate(calendar, validated.Value, _engine);
                day = calendarFields.Day;
                month = 0;
                monthCode = calendarFields.MonthCode;
                finalOverflow = "constrain";
            }

            // A chinese or dangi leap month that has the day in no year (M02L has 29 days at most) gives way to the
            // regular month when that one is longer: M02L-30 is M02-30. When neither has the day, as for M03L-31,
            // the leap month stays and the day is constrained in it.
            if (monthCode is { Length: 4 } && (calendar is "chinese" or "dangi"))
            {
                var leapMax = NonIsoCalendars.MaxDaysForChineseLeapMonth(calendar, monthCode);
                var regularMonthCode = monthCode.Substring(0, 3);
                if (leapMax < day && NonIsoCalendars.MaxDaysForChineseRegularMonth(calendar, regularMonthCode) > leapMax)
                {
                    if (string.Equals(overflow, "reject", StringComparison.Ordinal))
                    {
                        Throw.RangeError(_realm, "Invalid month-day");
                    }

                    monthCode = regularMonthCode;
                }
            }

            var calendarYear = TemporalHelpers.FindCalendarReferenceYear(calendar, 1972, month, day, monthCode, _engine);

            var calDate = TemporalHelpers.CalendarDateToISO(_engine, _realm, calendar, calendarYear, month, day, finalOverflow, monthCode);
            if (calDate is null)
            {
                Throw.RangeError(_realm, "Invalid month-day");
            }

            // The converted ISO date becomes the reference date
            return Construct(calDate.Value, calendar);
        }

        var isoYear = calendar switch
        {
            "buddhist" when hasYear => year - 543,
            "roc" when hasYear => year + 1911,
            _ => year,
        };

        // Any year will do for an iso8601 month-day
        if (hasYear && !isIso8601)
        {
            CheckIsoYear(isoYear);
        }

        var date = TemporalHelpers.RegulateIsoDate(isoYear, month, day, overflow, skipRangeCheck: true);
        if (date is null)
        {
            Throw.RangeError(_realm, "Invalid month-day");
        }

        // The reference year of these calendars is always 1972, which has every day they have
        return Construct(new IsoDate(1972, date.Value.Month, date.Value.Day), calendar);
    }

    /// <summary>
    /// Refuses the year of a month-day when the ISO 8601 year it corresponds to is outside Temporal's limits.
    /// https://tc39.es/proposal-temporal/#sec-temporal-nonisomonthdaytoisoreferencedate
    /// </summary>
    private void CheckIsoYear(int isoYear)
    {
        if (!TemporalHelpers.IsIsoYearWithinLimits(isoYear))
        {
            Throw.RangeError(_realm, "year is outside the supported range for PlainMonthDay");
        }
    }
}
