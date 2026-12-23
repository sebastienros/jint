using Jint.Native.Function;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;

namespace Jint.Native.Temporal;

/// <summary>
/// https://tc39.es/proposal-temporal/#sec-temporal.plainyearmonth
/// </summary>
[JsObject(UseShape = true)]
internal sealed partial class PlainYearMonthConstructor : Constructor
{
    private static readonly JsString _functionName = new("PlainYearMonth");

    internal PlainYearMonthConstructor(
        Engine engine,
        Realm realm,
        FunctionPrototype functionPrototype,
        ObjectPrototype objectPrototype) : base(engine, realm, _functionName)
    {
        _prototype = functionPrototype;
        PrototypeObject = new PlainYearMonthPrototype(engine, realm, this, objectPrototype);
        _length = new PropertyDescriptor(JsNumber.Create(2), PropertyFlag.Configurable);
        _prototypeDescriptor = new PropertyDescriptor(PrototypeObject, PropertyFlag.AllForbidden);
    }

    public PlainYearMonthPrototype PrototypeObject { get; }

    protected override void Initialize() => CreateProperties_Generated();


    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal.plainyearmonth.from
    /// </summary>
    [JsFunction(Length = 1)]
    private JsPlainYearMonth From(JsValue thisObject, JsValue item, JsValue optionsValue)
    {
        // For PlainYearMonth, validate options first (for observable side effects) then convert
        if (item is JsPlainYearMonth)
        {
            // Read options first (per spec, options are accessed before conversion)
            var overflow = "constrain"; // Default, options not actually used for these types
            if (!optionsValue.IsUndefined())
            {
                overflow = TemporalHelpers.GetOverflowOption(_realm, optionsValue);
            }

            // Now perform the conversion (overflow is ignored for these types)
            return ToTemporalYearMonth(item, "constrain");
        }

        if (item.IsString())
        {
            return ToTemporalYearMonthFromString(item.ToString(), optionsValue);
        }

        // For objects, pass options value and let ToTemporalYearMonthFromFields read it after fields
        if (item.IsObject())
        {
            return ToTemporalYearMonthFromObjectWithOptions(item.AsObject(), optionsValue);
        }

        Throw.TypeError(_realm, "Invalid year-month");
        return null!;
    }

    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal.plainyearmonth.compare
    /// </summary>
    [JsFunction]
    private JsNumber Compare(JsValue thisObject, JsValue one, JsValue two)
    {
        return JsNumber.Create(CompareIsoYearMonth(
            ToTemporalYearMonth(one, "constrain").IsoDate,
            ToTemporalYearMonth(two, "constrain").IsoDate));
    }

    private static int CompareIsoYearMonth(IsoDate one, IsoDate two)
    {
        if (one.Year != two.Year)
            return one.Year < two.Year ? -1 : 1;
        if (one.Month != two.Month)
            return one.Month < two.Month ? -1 : 1;
        if (one.Day != two.Day)
            return one.Day < two.Day ? -1 : 1;
        return 0;
    }

    protected internal override JsValue Call(JsValue thisObject, JsCallArguments arguments)
    {
        Throw.TypeError(_realm, "Temporal.PlainYearMonth cannot be called as a function");
        return Undefined;
    }

    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal.plainyearmonth
    /// </summary>
    public override ObjectInstance Construct(JsCallArguments arguments, JsValue newTarget)
    {
        var year = TemporalHelpers.ToIntegerWithTruncationAsInt(_realm, arguments.At(0));
        var month = TemporalHelpers.ToIntegerWithTruncationAsInt(_realm, arguments.At(1));
        var calendarArg = arguments.At(2);
        var referenceDay = arguments.At(3);

        var calendar = TemporalHelpers.ToConstructorCalendar(_realm, calendarArg);

        var day = referenceDay.IsUndefined() ? 1 : TemporalHelpers.ToIntegerWithTruncationAsInt(_realm, referenceDay);

        // Validate the date is a valid calendar date (month 1-12, day 1-daysInMonth)
        var isoDate = new IsoDate(year, month, day);
        if (!isoDate.IsValid())
        {
            Throw.RangeError(_realm, "Invalid year-month");
        }

        // Validate year-month is within Temporal's representable range
        if (!TemporalHelpers.ISOYearMonthWithinLimits(year, month))
        {
            Throw.RangeError(_realm, "Year-month is outside the representable range");
        }

        return Construct(isoDate, calendar, newTarget);
    }

    internal JsPlainYearMonth Construct(IsoDate isoDate, string calendar = "iso8601", JsValue? newTarget = null)
    {
        // OrdinaryCreateFromConstructor for subclassing support
        var proto = newTarget is null
            ? PrototypeObject
            : _realm.Intrinsics.Function.GetPrototypeFromConstructor(newTarget, static intrinsics => intrinsics.TemporalPlainYearMonth.PrototypeObject);

        return new JsPlainYearMonth(_engine, proto, isoDate, calendar);
    }

    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal-totemporalyearmonth
    /// </summary>
    internal JsPlainYearMonth ToTemporalYearMonth(JsValue item, string overflow)
    {
        if (item is JsPlainYearMonth plainYearMonth)
        {
            // Return a copy, not the same object
            return Construct(plainYearMonth.IsoDate, plainYearMonth.Calendar);
        }

        if (item.IsString())
        {
            return ToTemporalYearMonthFromString(item.ToString(), Undefined);
        }

        if (item.IsObject())
        {
            var obj = item.AsObject();
            return ToTemporalYearMonthFromFields(obj, overflow);
        }

        Throw.TypeError(_realm, "Invalid year-month");
        return null!;
    }

    /// <summary>
    /// The string steps of https://tc39.es/proposal-temporal/#sec-temporal-totemporalyearmonth.
    /// The options are read once the string is known to be valid, and before its date is checked against the limits.
    /// </summary>
    private JsPlainYearMonth ToTemporalYearMonthFromString(string item, JsValue options)
    {
        var parts = TemporalHelpers.ParsePlainString(_realm, item, out var calendar);
        var date = parts.Date ?? parts.YearMonth;
        if (date is null)
        {
            Throw.RangeError(_realm, "Invalid year-month string");
        }

        TemporalHelpers.GetOverflowOption(_realm, options);

        // A calendar is asked only about dates Temporal can represent
        if (!TemporalHelpers.ISOYearMonthWithinLimits(date.Value.Year, date.Value.Month))
        {
            Throw.RangeError(_realm, "Year-month is outside the representable range");
        }

        // The reference day is the first of the month in the calendar, which can be in the ISO month before
        var isoDate = TemporalHelpers.IsoDateForCalendarFirstOfMonth(calendar, date.Value, _engine);
        if (!TemporalHelpers.ISOYearMonthWithinLimits(isoDate.Year, isoDate.Month))
        {
            Throw.RangeError(_realm, "Year-month is outside the representable range");
        }

        return Construct(isoDate, calendar);
    }

    private JsPlainYearMonth ToTemporalYearMonthFromObjectWithOptions(ObjectInstance obj, JsValue options)
    {
        // Read and convert properties in alphabetical order per spec: calendar, month, monthCode, year
        // Each property must be fully read and converted before moving to the next

        // 1. calendar
        var calendarValue = obj.Get("calendar");
        string calendar;
        if (calendarValue.IsUndefined())
        {
            calendar = "iso8601";
        }
        else
        {
            // Use ToTemporalCalendarIdentifier for spec-compliant conversion
            calendar = TemporalHelpers.ToTemporalCalendarIdentifier(_realm, calendarValue);
        }

        TemporalHelpers.RejectTemporalUnsupportedCalendar(_realm, calendar);

        // 2. era/eraYear - read for era-supporting calendars (alphabetically between calendar and month)
        var eraYear = TemporalHelpers.ReadEraFields(_realm, obj, calendar);

        // 3. month - read and convert immediately
        var monthValue = obj.Get("month");
        int month = 0;
        if (!monthValue.IsUndefined())
        {
            month = TemporalHelpers.ToPositiveIntegerWithTruncation(_realm, monthValue);
        }

        // 4. monthCode - read and convert immediately, validate well-formedness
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

        // 5. year - use eraYear if computed, otherwise read from property.
        var year = TemporalHelpers.ResolveYearFromEraOrYear(_realm, obj, eraYear, requireYear: true, out _);

        // 6. Read options AFTER all fields (but BEFORE algorithmic validation)
        var overflow = TemporalHelpers.GetOverflowOption(_realm, options);

        // Validate monthCode suitability - only for ISO/Gregorian calendars
        if (monthCodeStr is not null && TemporalHelpers.IsGregorianBasedCalendar(calendar))
        {
            // For ISO 8601 calendar: validate monthCode is valid (01-12, no leap months)
            if (monthCodeStr.Length == 4 && monthCodeStr[3] == 'L')
            {
                Throw.RangeError(_realm, $"Leap months are not valid for ISO 8601 calendar: {monthCodeStr}");
            }

            if (monthFromCode < 1 || monthFromCode > 12)
            {
                Throw.RangeError(_realm, $"Month {monthFromCode} is not valid for ISO 8601 calendar");
            }
        }

        // At least one of month or monthCode is required
        if (month == 0 && monthCodeStr is null)
        {
            Throw.TypeError(_realm, "Missing month/monthCode");
        }

        // Range validation: month/monthCode mismatch — must come AFTER required-field checks.
        month = TemporalHelpers.ValidateMonthAndMonthCode(_realm, calendar, year, month, monthCodeStr, monthFromCode);

        // For non-ISO/non-gregory calendars, convert calendar year/month to ISO via CalendarDateToISO
        if (calendar is not "iso8601" and not "gregory")
        {
            var date = TemporalHelpers.CalendarDateToISO(_realm, calendar, year, month, 1, overflow, monthCodeStr);
            if (date is null)
            {
                Throw.RangeError(_realm, "Invalid year-month");
            }

            return Construct(date.Value, calendar);
        }

        // Validate month range (ISO/Gregory calendars)
        if (month < 1 || month > 12)
        {
            if (string.Equals(overflow, "constrain", StringComparison.Ordinal))
            {
                month = System.Math.Max(1, System.Math.Min(12, month));
            }
            else
            {
                Throw.RangeError(_realm, "Invalid year-month");
            }
        }

        // Validate year-month is within Temporal's representable range
        if (!TemporalHelpers.ISOYearMonthWithinLimits(year, month))
        {
            Throw.RangeError(_realm, "Year-month is outside the representable range");
        }

        return Construct(new IsoDate(year, month, 1), calendar);
    }

    private JsPlainYearMonth ToTemporalYearMonthFromFields(ObjectInstance obj, string overflow)
    {
        // Read and convert properties in alphabetical order per spec: calendar, month, monthCode, year
        // Each property must be fully read and converted before moving to the next

        // 1. calendar
        var calendarValue = obj.Get("calendar");
        string calendar;
        if (calendarValue.IsUndefined())
        {
            calendar = "iso8601";
        }
        else
        {
            // Use ToTemporalCalendarIdentifier for spec-compliant conversion
            calendar = TemporalHelpers.ToTemporalCalendarIdentifier(_realm, calendarValue);
        }

        // 2. era/eraYear - read for era-supporting calendars (alphabetically between calendar and month)
        var eraYear = TemporalHelpers.ReadEraFields(_realm, obj, calendar);

        // 3. month - read and convert immediately
        var monthValue = obj.Get("month");
        int month = 0;
        if (!monthValue.IsUndefined())
        {
            month = TemporalHelpers.ToPositiveIntegerWithTruncation(_realm, monthValue);
        }

        // 4. monthCode - read and convert immediately, validate well-formedness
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

        // 5. year - use eraYear if computed, otherwise read from property.
        var year = TemporalHelpers.ResolveYearFromEraOrYear(_realm, obj, eraYear, requireYear: true, out _);

        // Validate monthCode suitability - only for ISO/Gregorian calendars
        if (monthCodeStr is not null && TemporalHelpers.IsGregorianBasedCalendar(calendar))
        {
            // For ISO 8601 calendar: validate monthCode is valid (01-12, no leap months)
            if (monthCodeStr.Length == 4 && monthCodeStr[3] == 'L')
            {
                Throw.RangeError(_realm, $"Leap months are not valid for ISO 8601 calendar: {monthCodeStr}");
            }

            if (monthFromCode < 1 || monthFromCode > 12)
            {
                Throw.RangeError(_realm, $"Month {monthFromCode} is not valid for ISO 8601 calendar");
            }
        }

        // At least one of month or monthCode is required
        if (month == 0 && monthCodeStr is null)
        {
            Throw.TypeError(_realm, "Missing month/monthCode");
        }

        // Range validation: month/monthCode mismatch — must come AFTER required-field checks.
        month = TemporalHelpers.ValidateMonthAndMonthCode(_realm, calendar, year, month, monthCodeStr, monthFromCode);

        // Note: overflow option is already read in From() method before calling this method, per spec

        // For non-ISO/non-gregory calendars, convert calendar year/month to ISO via CalendarDateToISO
        if (calendar is not "iso8601" and not "gregory")
        {
            var date = TemporalHelpers.CalendarDateToISO(_realm, calendar, year, month, 1, overflow, monthCodeStr);
            if (date is null)
            {
                Throw.RangeError(_realm, "Invalid year-month");
            }

            return Construct(date.Value, calendar);
        }

        // Validate month range (ISO/Gregory calendars)
        if (month < 1 || month > 12)
        {
            if (string.Equals(overflow, "constrain", StringComparison.Ordinal))
            {
                month = System.Math.Max(1, System.Math.Min(12, month));
            }
            else
            {
                Throw.RangeError(_realm, "Invalid year-month");
            }
        }

        // Validate year-month is within Temporal's representable range
        if (!TemporalHelpers.ISOYearMonthWithinLimits(year, month))
        {
            Throw.RangeError(_realm, "Year-month is outside the representable range");
        }

        return Construct(new IsoDate(year, month, 1), calendar);
    }
}
