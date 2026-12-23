using Jint.Native.Function;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;

namespace Jint.Native.Temporal;

/// <summary>
/// https://tc39.es/proposal-temporal/#sec-temporal.plaindatetime
/// </summary>
[JsObject(UseShape = true)]
internal sealed partial class PlainDateTimeConstructor : Constructor
{
    private static readonly JsString _functionName = new("PlainDateTime");

    internal PlainDateTimeConstructor(
        Engine engine,
        Realm realm,
        FunctionPrototype functionPrototype,
        ObjectPrototype objectPrototype) : base(engine, realm, _functionName)
    {
        _prototype = functionPrototype;
        PrototypeObject = new PlainDateTimePrototype(engine, realm, this, objectPrototype);
        _length = new PropertyDescriptor(JsNumber.Create(3), PropertyFlag.Configurable);
        _prototypeDescriptor = new PropertyDescriptor(PrototypeObject, PropertyFlag.AllForbidden);
    }

    public PlainDateTimePrototype PrototypeObject { get; }

    protected override void Initialize() => CreateProperties_Generated();


    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal.plaindatetime.from
    /// </summary>
    [JsFunction(Length = 1)]
    private JsPlainDateTime From(JsValue thisObject, JsValue item, JsValue optionsValue)
    {
        // For existing Temporal types (cloning), validate options first then convert
        if (item is JsPlainDateTime || item is JsPlainDate || item is JsZonedDateTime)
        {
            // Read options first (per spec, options are accessed before conversion)
            if (!optionsValue.IsUndefined())
            {
                TemporalHelpers.GetOverflowOption(_realm, optionsValue);
            }

            return ToTemporalDateTime(item, "constrain");
        }

        if (item.IsString())
        {
            return ToTemporalDateTimeFromString(item.ToString(), optionsValue);
        }

        // For objects, read fields first, then options (order matters for observable side effects)
        if (item.IsObject())
        {
            var obj = item.AsObject();
            return ToTemporalDateTimeFromFields(obj, optionsValue);
        }

        Throw.TypeError(_realm, "Invalid datetime");
        return null!;
    }

    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal.plaindatetime.compare
    /// </summary>
    [JsFunction]
    private JsNumber Compare(JsValue thisObject, JsValue one, JsValue two)
    {
        return JsNumber.Create(TemporalHelpers.CompareIsoDateTimes(
            ToTemporalDateTime(one, "constrain").IsoDateTime,
            ToTemporalDateTime(two, "constrain").IsoDateTime));
    }

    protected internal override JsValue Call(JsValue thisObject, JsCallArguments arguments)
    {
        Throw.TypeError(_realm, "Temporal.PlainDateTime cannot be called as a function");
        return Undefined;
    }

    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal.plaindatetime
    /// </summary>
    public override ObjectInstance Construct(JsCallArguments arguments, JsValue newTarget)
    {
        var year = TemporalHelpers.ToIntegerWithTruncationAsInt(_realm, arguments.At(0));
        var month = TemporalHelpers.ToIntegerWithTruncationAsInt(_realm, arguments.At(1));
        var day = TemporalHelpers.ToIntegerWithTruncationAsInt(_realm, arguments.At(2));
        var hour = TemporalHelpers.ToIntegerWithTruncationAsInt(_realm, arguments.At(3), 0);
        var minute = TemporalHelpers.ToIntegerWithTruncationAsInt(_realm, arguments.At(4), 0);
        var second = TemporalHelpers.ToIntegerWithTruncationAsInt(_realm, arguments.At(5), 0);
        var millisecond = TemporalHelpers.ToIntegerWithTruncationAsInt(_realm, arguments.At(6), 0);
        var microsecond = TemporalHelpers.ToIntegerWithTruncationAsInt(_realm, arguments.At(7), 0);
        var nanosecond = TemporalHelpers.ToIntegerWithTruncationAsInt(_realm, arguments.At(8), 0);
        var calendarArg = arguments.At(9);

        var calendar = TemporalHelpers.ToConstructorCalendar(_realm, calendarArg);

        // Validate ISO date limits
        if (!TemporalHelpers.IsValidIsoDateTime(year, month, day))
        {
            Throw.RangeError(_realm, "Invalid date");
        }

        var date = TemporalHelpers.RegulateIsoDate(year, month, day, "reject");
        if (date is null)
        {
            Throw.RangeError(_realm, "Invalid date");
        }

        var time = TemporalHelpers.RegulateIsoTime(hour, minute, second, millisecond, microsecond, nanosecond, "reject");
        if (time is null)
        {
            Throw.RangeError(_realm, "Invalid time");
        }

        var dateTime = new IsoDateTime(date.Value, time.Value);
        return Construct(dateTime, calendar, newTarget);
    }

    internal JsPlainDateTime Construct(IsoDateTime isoDateTime, string calendar = "iso8601", JsValue? newTarget = null)
    {
        // ISODateTimeWithinLimits check
        if (!TemporalHelpers.ISODateTimeWithinLimits(isoDateTime))
        {
            Throw.RangeError(_realm, "DateTime is outside the representable range");
        }

        // OrdinaryCreateFromConstructor for subclassing support
        var proto = newTarget is null
            ? PrototypeObject
            : _realm.Intrinsics.Function.GetPrototypeFromConstructor(newTarget, static intrinsics => intrinsics.TemporalPlainDateTime.PrototypeObject);

        return new JsPlainDateTime(_engine, proto, isoDateTime, calendar);
    }

    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal-totemporaldatetime
    /// </summary>
    internal JsPlainDateTime ToTemporalDateTime(JsValue item, string overflow)
    {
        if (item is JsPlainDateTime plainDateTime)
        {
            // Return a COPY, not the original instance (per spec: from() always creates a new object)
            return Construct(plainDateTime.IsoDateTime, plainDateTime.Calendar);
        }

        if (item is JsPlainDate plainDate)
        {
            var time = new IsoTime(0, 0, 0, 0, 0, 0);
            var dateTime = new IsoDateTime(plainDate.IsoDate, time);
            return Construct(dateTime, plainDate.Calendar);
        }

        if (item is JsZonedDateTime zonedDateTime)
        {
            return Construct(zonedDateTime.GetIsoDateTime(), zonedDateTime.Calendar);
        }

        if (item.IsString())
        {
            return ToTemporalDateTimeFromString(item.ToString(), Undefined);
        }

        if (item.IsObject())
        {
            // For internal callers that pass objects, use the overflow parameter
            var obj = item.AsObject();
            return ToTemporalDateTimeFromFields(obj, Undefined);
        }

        Throw.TypeError(_realm, "Invalid date-time");
        return null!;
    }

    /// <summary>
    /// The string steps of https://tc39.es/proposal-temporal/#sec-temporal-totemporaldatetime.
    /// The options are read once the string is known to be valid, and before its date is checked against the limits.
    /// </summary>
    private JsPlainDateTime ToTemporalDateTimeFromString(string item, JsValue options)
    {
        var parts = TemporalHelpers.ParsePlainString(_realm, item, out var calendar);
        if (parts.Date is null)
        {
            Throw.RangeError(_realm, "Invalid date-time string");
        }

        TemporalHelpers.GetOverflowOption(_realm, options);

        var date = parts.Date.Value;
        var time = parts.Time ?? new IsoTime(0, 0, 0, 0, 0, 0);
        if (!TemporalHelpers.IsValidIsoDateTime(date.Year, date.Month, date.Day, time.Hour, time.Minute, time.Second, time.Millisecond, time.Microsecond, time.Nanosecond))
        {
            Throw.RangeError(_realm, "Date-time is outside valid range");
        }

        return Construct(new IsoDateTime(date, time), calendar);
    }

    private JsPlainDateTime ToTemporalDateTimeFromFields(ObjectInstance obj, JsValue optionsValue)
    {
        // Read and process properties in alphabetical order per spec
        // Each property must be read and converted before moving to the next
        // Order: calendar, day, hour, microsecond, millisecond, minute, month, monthCode, nanosecond, second, year

        // 1. calendar - read and process immediately
        var calendarProp = obj.Get("calendar");
        string calendar = "iso8601";
        if (!calendarProp.IsUndefined())
        {
            // Use ToTemporalCalendarIdentifier for spec-compliant conversion
            // This handles Temporal objects (fast path) and string calendars
            calendar = TemporalHelpers.ToTemporalCalendarIdentifier(_realm, calendarProp);
        }

        TemporalHelpers.RejectTemporalUnsupportedCalendar(_realm, calendar);

        // 2. day - read and convert immediately
        var dayValue = obj.Get("day");
        if (dayValue.IsUndefined())
        {
            Throw.TypeError(_realm, "Missing day");
        }

        var day = TemporalHelpers.ToPositiveIntegerWithTruncation(_realm, dayValue);

        // 2.5. era/eraYear - read for era-supporting calendars (alphabetically between day and hour)
        var eraYear = TemporalHelpers.ReadEraFields(_realm, obj, calendar);

        // 3. hour - read and convert immediately
        var hourValue = obj.Get("hour");
        var hour = hourValue.IsUndefined() ? 0 : TemporalHelpers.ToIntegerWithTruncationAsInt(_realm, hourValue);

        // 4. microsecond - read and convert immediately
        var microsecondValue = obj.Get("microsecond");
        var microsecond = microsecondValue.IsUndefined() ? 0 : TemporalHelpers.ToIntegerWithTruncationAsInt(_realm, microsecondValue);

        // 5. millisecond - read and convert immediately
        var millisecondValue = obj.Get("millisecond");
        var millisecond = millisecondValue.IsUndefined() ? 0 : TemporalHelpers.ToIntegerWithTruncationAsInt(_realm, millisecondValue);

        // 6. minute - read and convert immediately
        var minuteValue = obj.Get("minute");
        var minute = minuteValue.IsUndefined() ? 0 : TemporalHelpers.ToIntegerWithTruncationAsInt(_realm, minuteValue);

        // 7. month - read and convert immediately
        var monthValue = obj.Get("month");
        int month = 0;
        if (!monthValue.IsUndefined())
        {
            month = TemporalHelpers.ToPositiveIntegerWithTruncation(_realm, monthValue);
        }

        // 8. monthCode - read and convert immediately, validate well-formedness
        var monthCodeValue = obj.Get("monthCode");
        string? monthCodeStr = null;
        int monthFromCode = 0;
        if (!monthCodeValue.IsUndefined())
        {
            // monthCode must be a string (per spec)
            // Handle objects specially: call ToPrimitive and ensure result is a string
            if (monthCodeValue.IsObject())
            {
                var primitive = TypeConverter.ToPrimitive(monthCodeValue, Types.String);
                if (!primitive.IsString())
                {
                    Throw.TypeError(_realm, "monthCode must be a string");
                }

                monthCodeStr = primitive.ToString();
            }
            else if (monthCodeValue.IsString())
            {
                monthCodeStr = TypeConverter.ToString(monthCodeValue);
            }
            else
            {
                // Number, BigInt, Boolean, Null - reject; Symbol throws from ToString
                if (monthCodeValue.Type != Types.Symbol)
                {
                    Throw.TypeError(_realm, "monthCode must be a string");
                }

                monthCodeStr = TypeConverter.ToString(monthCodeValue);
            }

            // Validate well-formedness (format) - this happens before year type validation
            monthFromCode = TemporalHelpers.ParseMonthCode(_realm, monthCodeStr);
        }

        // 9. nanosecond - read and convert immediately
        var nanosecondValue = obj.Get("nanosecond");
        var nanosecond = nanosecondValue.IsUndefined() ? 0 : TemporalHelpers.ToIntegerWithTruncationAsInt(_realm, nanosecondValue);

        // 10. second - read and convert immediately
        var secondValue = obj.Get("second");
        var second = secondValue.IsUndefined() ? 0 : TemporalHelpers.ToIntegerWithTruncationAsInt(_realm, secondValue);

        // 11. year - use eraYear if computed, otherwise read from property.
        var year = TemporalHelpers.ResolveYearFromEraOrYear(_realm, obj, eraYear, requireYear: true, out _);

        // 12. Read options.overflow AFTER all fields (but BEFORE algorithmic validation)
        var overflow = optionsValue.IsUndefined() ? "constrain" : TemporalHelpers.GetOverflowOption(_realm, optionsValue);

        // NOW validate monthCode suitability (ISO calendar checks) - after year type validation AND options reading
        if (monthCodeStr is not null && string.Equals(calendar, "iso8601", StringComparison.Ordinal))
        {
            // Check for leap month suffix (not allowed in ISO calendar)
            if (monthCodeStr.Length == 4 && monthCodeStr[3] == 'L')
            {
                Throw.RangeError(_realm, $"Leap months are not valid for ISO 8601 calendar: {monthCodeStr}");
            }

            // Check month is in range 01-12 (not 00, 13, etc.)
            if (monthFromCode < 1 || monthFromCode > 12)
            {
                Throw.RangeError(_realm, $"Month {monthFromCode} is not valid for ISO 8601 calendar");
            }
        }

        // Required-field check (TypeError) MUST come before mismatch check (RangeError).
        if (month == 0 && monthCodeStr is null)
        {
            Throw.TypeError(_realm, "Missing month/monthCode");
        }

        // Range validation: month/monthCode mismatch — must come AFTER required-field checks.
        month = TemporalHelpers.ValidateMonthAndMonthCode(_realm, calendar, year, month, monthCodeStr, monthFromCode);

        // Validate year range for ISO calendars only (non-ISO will validate during conversion)
        if (TemporalHelpers.IsGregorianBasedCalendar(calendar) && (year < -271821 || year > 275760))
        {
            Throw.RangeError(_realm, "Date is outside valid range");
        }

        var date = TemporalHelpers.CalendarDateToISO(_realm, calendar, year, month, day, overflow, monthCodeStr);
        if (date is null)
        {
            Throw.RangeError(_realm, "Invalid date");
        }

        var time = TemporalHelpers.RegulateIsoTime(hour, minute, second, millisecond, microsecond, nanosecond, overflow);
        if (time is null)
        {
            Throw.RangeError(_realm, "Invalid time");
        }

        return Construct(new IsoDateTime(date.Value, time.Value), calendar);
    }
}
