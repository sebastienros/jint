using System.Globalization;
using Jint.Native.Function;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;

namespace Jint.Native.Temporal;

/// <summary>
/// https://tc39.es/proposal-temporal/#sec-temporal.plaindate
/// </summary>
[JsObject(UseShape = true)]
internal sealed partial class PlainDateConstructor : Constructor
{
    private static readonly JsString _functionName = new("PlainDate");

    internal PlainDateConstructor(
        Engine engine,
        Realm realm,
        FunctionPrototype functionPrototype,
        ObjectPrototype objectPrototype) : base(engine, realm, _functionName)
    {
        _prototype = functionPrototype;
        PrototypeObject = new PlainDatePrototype(engine, realm, this, objectPrototype);
        _length = new PropertyDescriptor(JsNumber.Create(3), PropertyFlag.Configurable);
        _prototypeDescriptor = new PropertyDescriptor(PrototypeObject, PropertyFlag.AllForbidden);
    }

    public PlainDatePrototype PrototypeObject { get; }

    protected override void Initialize() => CreateProperties_Generated();


    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal.plaindate.from
    /// </summary>
    [JsFunction(Length = 1)]
    private JsPlainDate From(JsValue thisObject, JsValue item, JsValue optionsValue)
    {
        // For PlainDate/PlainDateTime/ZonedDateTime, validate options first (for observable side effects) then convert
        if (item is JsPlainDate || item is JsPlainDateTime || item is JsZonedDateTime)
        {
            // Read options first (per spec, options are accessed before conversion)
            var overflow = "constrain"; // Default for these types, options not actually used
            if (!optionsValue.IsUndefined())
            {
                overflow = TemporalHelpers.GetOverflowOption(_realm, optionsValue);
            }

            // Now perform the conversion (overflow is ignored for these types)
            return ToTemporalDate(item, "constrain");
        }

        if (item.IsString())
        {
            return ToTemporalDateFromString(item.ToString(), optionsValue);
        }

        // For object, read fields first, then options (per spec order)
        if (item.IsObject())
        {
            return ToTemporalDateFromObjectWithOptions(item.AsObject(), optionsValue);
        }

        Throw.TypeError(_realm, "Invalid date");
        return null!;
    }

    private JsPlainDate ToTemporalDateFromObjectWithOptions(ObjectInstance obj, JsValue options)
    {
        // Read and convert properties in alphabetical order per spec: calendar, day, era, eraYear, month, monthCode, year
        // Each property must be fully read and converted before moving to the next

        // 1. calendar
        var calendarValue = obj.Get("calendar");
        string calendar = "iso8601";
        if (!calendarValue.IsUndefined())
        {
            // Use ToTemporalCalendarIdentifier for spec-compliant conversion
            // This handles Temporal objects (fast path) and string calendars
            calendar = TemporalHelpers.ToTemporalCalendarIdentifier(_realm, calendarValue);
        }

        TemporalHelpers.RejectTemporalUnsupportedCalendar(_realm, calendar);

        // 2. day - read and convert immediately
        var dayValue = obj.Get("day");
        if (dayValue.IsUndefined())
        {
            Throw.TypeError(_realm, "Missing day");
        }

        var day = TemporalHelpers.ToPositiveIntegerWithTruncation(_realm, dayValue);

        // 2.5. era/eraYear - read for era-supporting calendars (alphabetically between day and month)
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
                // String primitive - use directly (but call ToString for any side effects)
                monthCodeStr = TypeConverter.ToString(monthCodeValue);
            }
            else
            {
                // Number, BigInt, Boolean, Null - reject
                // Symbol - will throw TypeError from ToString
                if (monthCodeValue.Type != Types.Symbol)
                {
                    Throw.TypeError(_realm, "monthCode must be a string");
                }

                // Let ToString throw for Symbol
                monthCodeStr = TypeConverter.ToString(monthCodeValue);
            }

            // Validate well-formedness (format) - this happens before year type validation
            monthFromCode = TemporalHelpers.ParseMonthCode(_realm, monthCodeStr);
        }

        // 5. year - use eraYear if computed, otherwise read from property.
        var year = TemporalHelpers.ResolveYearFromEraOrYear(_realm, obj, eraYear, requireYear: true, out _);

        // 6. Read options AFTER all fields (but BEFORE algorithmic validation)
        var overflow = TemporalHelpers.GetOverflowOption(_realm, options);

        // Validate monthCode suitability
        if (monthCodeStr is not null)
        {
            if (TemporalHelpers.IsGregorianBasedCalendar(calendar))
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
        }

        if (month == 0 && monthCodeStr is null)
        {
            Throw.TypeError(_realm, "Missing month/monthCode");
        }

        // Range validation: month/monthCode mismatch — must come AFTER all required-field
        // (TypeError) checks per CalendarResolveFields error ordering.
        month = TemporalHelpers.ValidateMonthAndMonthCode(_realm, calendar, year, month, monthCodeStr, monthFromCode);

        var date = TemporalHelpers.CalendarDateToISO(_realm, calendar, year, month, day, overflow, monthCodeStr);
        if (date is null)
        {
            Throw.RangeError(_realm, "Invalid date");
        }

        return Construct(date.Value, calendar);
    }

    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal.plaindate.compare
    /// </summary>
    [JsFunction]
    private JsNumber Compare(JsValue thisObject, JsValue one, JsValue two)
    {
        return JsNumber.Create(TemporalHelpers.CompareIsoDates(
            ToTemporalDate(one, "constrain").IsoDate,
            ToTemporalDate(two, "constrain").IsoDate));
    }

    protected internal override JsValue Call(JsValue thisObject, JsCallArguments arguments)
    {
        Throw.TypeError(_realm, "Temporal.PlainDate cannot be called as a function");
        return Undefined;
    }

    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal.plaindate
    /// </summary>
    public override ObjectInstance Construct(JsCallArguments arguments, JsValue newTarget)
    {
        var year = TemporalHelpers.ToIntegerWithTruncationAsInt(_realm, arguments.At(0));
        var month = TemporalHelpers.ToIntegerWithTruncationAsInt(_realm, arguments.At(1));
        var day = TemporalHelpers.ToIntegerWithTruncationAsInt(_realm, arguments.At(2));
        var calendarArg = arguments.At(3);

        var calendar = TemporalHelpers.ToConstructorCalendar(_realm, calendarArg);

        var date = TemporalHelpers.RegulateIsoDate(year, month, day, "reject");
        if (date is null)
        {
            Throw.RangeError(_realm, "Invalid date");
        }

        return Construct(date.Value, calendar, newTarget);
    }

    internal JsPlainDate Construct(IsoDate isoDate, string calendar = "iso8601", JsValue? newTarget = null)
    {
        // OrdinaryCreateFromConstructor for subclassing support
        var proto = newTarget is null
            ? PrototypeObject
            : _realm.Intrinsics.Function.GetPrototypeFromConstructor(newTarget, static intrinsics => intrinsics.TemporalPlainDate.PrototypeObject);

        return new JsPlainDate(_engine, proto, isoDate, calendar);
    }

    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal-totemporaldate
    /// </summary>
    internal JsPlainDate ToTemporalDate(JsValue item, string overflow)
    {
        if (item is JsPlainDate plainDate)
        {
            // Create a copy rather than returning the same object
            return Construct(plainDate.IsoDate, plainDate.Calendar);
        }

        if (item is JsPlainDateTime plainDateTime)
        {
            return Construct(plainDateTime.IsoDateTime.Date, plainDateTime.Calendar);
        }

        if (item is JsZonedDateTime zonedDateTime)
        {
            var dt = zonedDateTime.GetIsoDateTime();
            return Construct(dt.Date, zonedDateTime.Calendar);
        }

        if (item.IsString())
        {
            return ToTemporalDateFromString(item.ToString(), Undefined);
        }

        if (item.IsObject())
        {
            var obj = item.AsObject();
            return ToTemporalDateFromFields(obj, overflow);
        }

        Throw.TypeError(_realm, "Invalid date");
        return null!;
    }

    /// <summary>
    /// The string steps of https://tc39.es/proposal-temporal/#sec-temporal-totemporaldate.
    /// The options are read once the string is known to be valid, and before its date is checked against the limits.
    /// </summary>
    private JsPlainDate ToTemporalDateFromString(string item, JsValue options)
    {
        var date = TemporalHelpers.ParsePlainString(_realm, item, out var calendar).Date;
        if (date is null)
        {
            Throw.RangeError(_realm, "Invalid date string");
        }

        TemporalHelpers.GetOverflowOption(_realm, options);

        if (!TemporalHelpers.IsValidIsoDateTime(date.Value.Year, date.Value.Month, date.Value.Day))
        {
            Throw.RangeError(_realm, "Date is outside valid range");
        }

        return Construct(date.Value, calendar);
    }

    private JsPlainDate ToTemporalDateFromFields(ObjectInstance obj, string overflow)
    {
        // Read and convert properties in alphabetical order per spec: calendar, day, month, monthCode, year
        // Each property must be fully read and converted before moving to the next

        // 1. calendar
        var calendarValue = obj.Get("calendar");
        string calendar = "iso8601";
        if (!calendarValue.IsUndefined())
        {
            // Use ToTemporalCalendarIdentifier for spec-compliant conversion
            // This handles Temporal objects (fast path) and string calendars
            calendar = TemporalHelpers.ToTemporalCalendarIdentifier(_realm, calendarValue);
        }

        // 2. day - read and convert immediately
        var dayValue = obj.Get("day");
        if (dayValue.IsUndefined())
        {
            Throw.TypeError(_realm, "Missing day");
        }

        var day = TemporalHelpers.ToPositiveIntegerWithTruncation(_realm, dayValue);

        // 2.5. era/eraYear - read for era-supporting calendars
        var eraYear = TemporalHelpers.ReadEraFields(_realm, obj, calendar);

        // 3. month - read and convert immediately
        var monthValue = obj.Get("month");
        int month = 0;
        if (!monthValue.IsUndefined())
        {
            month = TemporalHelpers.ToPositiveIntegerWithTruncation(_realm, monthValue);
        }

        // 4. monthCode - read and convert immediately
        var monthCodeValue = obj.Get("monthCode");
        int? monthFromCode = null;
        string? code = null;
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

                code = primitive.ToString();
            }
            else if (monthCodeValue.IsString())
            {
                code = TypeConverter.ToString(monthCodeValue);
            }
            else
            {
                // Number, BigInt, Boolean, Null - reject; Symbol throws from ToString
                if (monthCodeValue.Type != Types.Symbol)
                {
                    Throw.TypeError(_realm, "monthCode must be a string");
                }

                code = TypeConverter.ToString(monthCodeValue);
            }

            if (code.Length >= 2 && code[0] == 'M')
            {
                if (int.TryParse(code.AsSpan(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedMonth))
                {
                    monthFromCode = parsedMonth;
                }
            }

            // If we couldn't parse monthCode, it's invalid
            if (!monthFromCode.HasValue)
            {
                Throw.RangeError(_realm, $"Invalid monthCode: {code}");
            }
        }

        // 5. year - use eraYear if computed, otherwise read from property
        int year;
        if (eraYear.HasValue)
        {
            year = eraYear.Value;
            obj.Get("year");
        }
        else
        {
            var yearValue = obj.Get("year");
            if (yearValue.IsUndefined())
            {
                Throw.TypeError(_realm, "Missing year/era/eraYear");
            }

            year = TemporalHelpers.ToIntegerWithTruncationAsInt(_realm, yearValue);
        }

        // Required-field check (TypeError) MUST come before mismatch check (RangeError).
        if (month == 0 && !monthFromCode.HasValue)
        {
            Throw.TypeError(_realm, "Missing month/monthCode");
        }

        // Validate: both month and monthCode provided - they must match
        if (month != 0 && monthFromCode.HasValue && month != monthFromCode.Value)
        {
            Throw.RangeError(_realm, "Mismatching month/monthCode");
        }

        // Use whichever is provided
        if (monthFromCode.HasValue)
        {
            month = monthFromCode.Value;
        }

        var date = TemporalHelpers.CalendarDateToISO(_realm, calendar, year, month, day, overflow);
        if (date is null)
        {
            Throw.RangeError(_realm, "Invalid date");
        }

        return Construct(date.Value, calendar);
    }
}
