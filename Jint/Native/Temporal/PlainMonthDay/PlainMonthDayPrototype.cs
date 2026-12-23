using Jint.Native.Object;
using Jint.Native.Symbol;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;

namespace Jint.Native.Temporal;

/// <summary>
/// https://tc39.es/proposal-temporal/#sec-properties-of-the-temporal-plainmonthday-prototype-object
/// </summary>
[JsObject(UseShape = true)]
internal sealed partial class PlainMonthDayPrototype : Prototype
{
    [JsProperty(Name = "constructor", Flags = PropertyFlag.NonEnumerable)]
    private readonly PlainMonthDayConstructor _constructor;

    [JsSymbol("ToStringTag", Flags = PropertyFlag.Configurable)] private static readonly JsString PlainMonthDayToStringTag = new("Temporal.PlainMonthDay");

    internal PlainMonthDayPrototype(
        Engine engine,
        Realm realm,
        PlainMonthDayConstructor constructor,
        ObjectPrototype objectPrototype) : base(engine, realm)
    {
        _constructor = constructor;
        _prototype = objectPrototype;
    }

    protected override void Initialize()
    {
        CreateProperties_Generated();
        CreateSymbols_Generated();
    }


    private JsPlainMonthDay ValidatePlainMonthDay(JsValue thisObject)
    {
        if (thisObject is JsPlainMonthDay plainMonthDay)
            return plainMonthDay;
        Throw.TypeError(_realm, "Value is not a Temporal.PlainMonthDay");
        return null!;
    }

    // Getters
    [JsAccessor("calendarId")]
    private JsString GetCalendarId(JsValue thisObject) => new JsString(ValidatePlainMonthDay(thisObject).Calendar);
    [JsAccessor("monthCode")]
    private JsString GetMonthCode(JsValue thisObject)
    {
        var md = ValidatePlainMonthDay(thisObject);
        return new JsString(TemporalHelpers.CalendarMonthCode(md.Calendar, md.IsoDate, _engine));
    }
    [JsAccessor("day")]
    private JsNumber GetDay(JsValue thisObject)
    {
        var md = ValidatePlainMonthDay(thisObject);
        return JsNumber.Create(TemporalHelpers.CalendarDay(md.Calendar, md.IsoDate, _engine));
    }

    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal.plainmonthday.prototype.with
    /// </summary>
    [JsFunction(Length = 1)]
    private JsPlainMonthDay With(JsValue thisObject, JsValue temporalMonthDayLike, JsValue options)
    {
        var md = ValidatePlainMonthDay(thisObject);
        if (!temporalMonthDayLike.IsObject())
        {
            Throw.TypeError(_realm, "with argument must be an object");
        }

        var obj = temporalMonthDayLike.AsObject();

        // Reject Temporal objects (IsPartialTemporalObject step 2)
        // Only plain objects are allowed, not Temporal types
        if (obj is JsPlainDate or JsPlainDateTime or JsPlainMonthDay or JsPlainTime or JsPlainYearMonth or JsZonedDateTime or JsDuration or JsInstant)
        {
            Throw.TypeError(_realm, "with argument must be a plain object, not a Temporal object");
        }

        // RejectObjectWithCalendarOrTimeZone - check for calendar and timeZone properties first
        var calendarProperty = obj.Get("calendar");
        if (!calendarProperty.IsUndefined())
        {
            Throw.TypeError(_realm, "calendar property not supported");
        }

        var timeZoneProperty = obj.Get("timeZone");
        if (!timeZoneProperty.IsUndefined())
        {
            Throw.TypeError(_realm, "timeZone property not supported");
        }

        var given = _constructor.ReadFields(obj, md.Calendar);
        if (given == default)
        {
            Throw.TypeError(_realm, "with argument must have at least one temporal property");
        }

        var overflow = TemporalHelpers.GetOverflowOption(_realm, options);

        // https://tc39.es/proposal-temporal/#sec-temporal-calendarmergefields: a month and a month code replace each other.
        // The year of the reference date is no field of a month-day, so it is not merged.
        var hasMonth = given.Month.HasValue || given.MonthCode is not null;
        var fields = given with
        {
            Day = given.Day ?? TemporalHelpers.CalendarDay(md.Calendar, md.IsoDate, _engine),
            MonthCode = hasMonth ? given.MonthCode : TemporalHelpers.CalendarMonthCode(md.Calendar, md.IsoDate, _engine),
        };

        return _constructor.FromFields(md.Calendar, in fields, overflow);
    }

    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal.plainmonthday.prototype.equals
    /// </summary>
    [JsFunction]
    private JsBoolean Equals(JsValue thisObject, JsValue other)
    {
        var md = ValidatePlainMonthDay(thisObject);
        var otherMd = _constructor.ToTemporalMonthDay(other, "constrain");

        return md.IsoDate.Year == otherMd.IsoDate.Year &&
               md.IsoDate.Month == otherMd.IsoDate.Month &&
               md.IsoDate.Day == otherMd.IsoDate.Day &&
               string.Equals(md.Calendar, otherMd.Calendar, StringComparison.Ordinal)
            ? JsBoolean.True
            : JsBoolean.False;
    }

    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal.plainmonthday.prototype.tostring
    /// </summary>
    [JsFunction(Length = 0, Name = "toString")]
    private JsString ToTemporalString(JsValue thisObject, JsValue optionsValue)
    {
        var md = ValidatePlainMonthDay(thisObject);
        var options = TemporalHelpers.GetOptionsObject(_realm, optionsValue);
        var showCalendar = GetCalendarNameOption(options);

        // For non-ISO calendars, always include the year (month-day alone is ambiguous)
        // The year is needed regardless of calendarName option
        var isNonIsoCalendar = !string.Equals(md.Calendar, "iso8601", StringComparison.Ordinal);

        // Include the calendar annotation based on the calendarName option
        var includeCalendar = string.Equals(showCalendar, "always", StringComparison.Ordinal) ||
                              string.Equals(showCalendar, "critical", StringComparison.Ordinal) ||
                              (string.Equals(showCalendar, "auto", StringComparison.Ordinal) && isNonIsoCalendar);

        // Include year for non-ISO calendar or when calendar annotation is shown
        var includeYear = isNonIsoCalendar || includeCalendar;

        string result;
        if (includeYear)
        {
            var yearStr = TemporalHelpers.PadIsoYear(md.IsoDate.Year);
            if (includeCalendar)
            {
                // Add critical flag (!) if showCalendar is "critical"
                var criticalFlag = string.Equals(showCalendar, "critical", StringComparison.Ordinal) ? "!" : "";
                result = $"{yearStr}-{md.IsoDate.Month:D2}-{md.IsoDate.Day:D2}[{criticalFlag}u-ca={md.Calendar}]";
            }
            else
            {
                result = $"{yearStr}-{md.IsoDate.Month:D2}-{md.IsoDate.Day:D2}";
            }
        }
        else
        {
            result = $"{md.IsoDate.Month:D2}-{md.IsoDate.Day:D2}";
        }

        return new JsString(result);
    }

    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal.plainmonthday.prototype.tojson
    /// </summary>
    [JsFunction]
    private JsString ToJSON(JsValue thisObject)
    {
        var md = ValidatePlainMonthDay(thisObject);
        // toJSON uses "auto" for calendarName: include year+calendar for non-ISO
        if (!string.Equals(md.Calendar, "iso8601", StringComparison.Ordinal))
        {
            var yearStr = TemporalHelpers.PadIsoYear(md.IsoDate.Year);
            return new JsString($"{yearStr}-{md.IsoDate.Month:D2}-{md.IsoDate.Day:D2}[u-ca={md.Calendar}]");
        }

        return new JsString($"{md.IsoDate.Month:D2}-{md.IsoDate.Day:D2}");
    }

    /// <summary>
    /// https://tc39.es/proposal-temporal/#sup-temporal.plainmonthday.prototype.tolocalestring
    /// </summary>
    [JsFunction(Length = 0)]
    private JsValue ToLocaleString(JsValue thisObject, JsValue locales, JsValue options)
    {
        var md = ValidatePlainMonthDay(thisObject);
        // CreateDateTimeFormat with required=~month-day~, defaults=~month-day~: the month and the day are the
        // fields this type has, and the reference year it carries beside them is no part of the value.
        var dtf = _realm.Intrinsics.DateTimeFormat.CreateDateTimeFormat(
            locales, options, required: Intl.DateTimeRequired.MonthDay, defaults: Intl.DateTimeDefaults.MonthDay);

        // Calendar mismatch check: PlainMonthDay calendar must match DTF calendar exactly
        var cal = md.Calendar;
        if (dtf.Calendar != null && !string.Equals(cal, dtf.Calendar, StringComparison.Ordinal))
        {
            Throw.RangeError(_realm, $"Calendar mismatch: PlainMonthDay uses '{cal}' but DateTimeFormat uses '{dtf.Calendar}'");
        }

        return dtf.Format(new DateTime(md.IsoDate.Year, md.IsoDate.Month, md.IsoDate.Day, 12, 0, 0, DateTimeKind.Unspecified), isPlain: true);
    }

    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal.plainmonthday.prototype.valueof
    /// </summary>
    [JsFunction]
    private JsValue ValueOf(JsValue thisObject)
    {
        Throw.TypeError(_realm, "Temporal.PlainMonthDay cannot be converted to a primitive value");
        return Undefined;
    }

    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal.plainmonthday.prototype.toplaindate
    /// </summary>
    [JsFunction]
    private JsPlainDate ToPlainDate(JsValue thisObject, JsValue item)
    {
        var md = ValidatePlainMonthDay(thisObject);
        if (!item.IsObject())
        {
            Throw.TypeError(_realm, "toPlainDate requires an object argument");
        }

        var obj = item.AsObject();

        // Read era/eraYear for era-supporting calendars (alphabetically before year)
        var eraYear = TemporalHelpers.ReadEraFields(_realm, obj, md.Calendar);

        int year;
        if (eraYear.HasValue)
        {
            year = eraYear.Value;
            obj.Get("year");
        }
        else
        {
            var yearProp = obj.Get("year");
            if (yearProp.IsUndefined())
            {
                Throw.TypeError(_realm, "year is required");
            }

            year = TemporalHelpers.ToIntegerWithTruncationAsInt(_realm, yearProp);
        }

        var date = TemporalHelpers.RegulateIsoDate(year, md.IsoDate.Month, md.IsoDate.Day, "constrain");
        if (date is null)
        {
            Throw.RangeError(_realm, "Invalid date");
        }

        return _engine.Realm.Intrinsics.TemporalPlainDate.Construct(date.Value, md.Calendar);
    }

    private string GetCalendarNameOption(ObjectInstance? options)
    {
        if (options is null)
            return "auto";

        var calendarName = options.Get("calendarName");
        if (calendarName.IsUndefined())
            return "auto";

        var value = TypeConverter.ToString(calendarName);
        if (!TemporalHelpers.IsValidCalendarNameOption(value))
        {
            Throw.RangeError(_realm, $"Invalid calendarName option: {value}");
        }
        return value;
    }

}
