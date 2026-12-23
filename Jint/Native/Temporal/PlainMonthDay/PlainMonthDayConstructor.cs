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

        var calendar = TemporalHelpers.ToConstructorCalendar(_realm, calendarArg);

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
        var parts = TemporalHelpers.ParsePlainString(_realm, item, out var calendar);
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

    private JsPlainMonthDay ToTemporalMonthDayFromFields(ObjectInstance obj, JsValue optionsValue)
    {
        // Read and process properties in alphabetical order per spec: calendar, day, month, monthCode, year
        // Each property must be read and converted before moving to the next

        // 1. calendar - read and process immediately
        var calendarValue = obj.Get("calendar");
        string calendar = "iso8601";
        if (!calendarValue.IsUndefined())
        {
            // Calendar must be a string, not other types
            // Use ToTemporalCalendarIdentifier for spec-compliant conversion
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

        // 5. year - use eraYear if computed, otherwise read from property. PMD allows year to
        // be omitted (uses 1972 as the reference year), so requireYear is false.
        var year = TemporalHelpers.ResolveYearFromEraOrYear(
            _realm, obj, eraYear, requireYear: false, out var yearExplicitlyProvided, defaultYear: 1972,
            yearDecidesLeapStatusOnly: string.Equals(calendar, "iso8601", StringComparison.Ordinal));

        // 6. Read options.overflow AFTER all fields (but BEFORE algorithmic validation)
        var overflow = optionsValue.IsUndefined() ? "constrain" : TemporalHelpers.GetOverflowOption(_realm, optionsValue);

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

        // Required-field checks (TypeError) MUST come before mismatch checks (RangeError).

        // For non-ISO calendars, monthCode is required unless year is explicitly provided
        // (month alone is ambiguous in calendars with leap months)
        if (!string.Equals(calendar, "iso8601", StringComparison.Ordinal) && monthCodeStr is null && !yearExplicitlyProvided)
        {
            Throw.TypeError(_realm, "monthCode is required for non-ISO calendars when year is not provided");
        }

        // For non-ISO calendars, when an explicit ordinal `month` is supplied, year is needed
        // because the ordinal-to-monthCode mapping is year-dependent (leap months shift it).
        if (NonIsoCalendars.IsNonIsoCalendar(calendar) && month != 0 && !yearExplicitlyProvided)
        {
            Throw.TypeError(_realm, "year is required when month is provided for a non-ISO calendar");
        }

        if (month == 0 && monthCodeStr is null)
        {
            Throw.TypeError(_realm, "Missing month/monthCode");
        }

        // Fundamental monthCode validity for non-ISO calendars: out-of-range display number,
        // or leap variant on a calendar without leap months → RangeError regardless of overflow.
        if (monthCodeStr is not null && NonIsoCalendars.IsNonIsoCalendar(calendar)
            && !NonIsoCalendars.TryValidateMonthCode(calendar, monthCodeStr, out var displayMonth))
        {
            var max = NonIsoCalendars.MaxDisplayMonth(calendar) ?? 12;
            Throw.RangeError(_realm, $"Invalid month: {displayMonth}; must be between 1-{max}");
        }

        // Range validation: month/monthCode mismatch — must come AFTER required-field checks.
        month = TemporalHelpers.ValidateMonthAndMonthCode(_realm, calendar, year, month, monthCodeStr, monthFromCode);

        // Bail out early when an explicit year is outside the Temporal-supported envelope
        // (year ∈ [-271821, +275760]). Without this, `PlainMonthDay.from({ year: ±999999, ... })`
        // would silently produce ISO dates that no other Temporal type would accept.
        // iso8601 PMD doesn't have an "explicit year" notion in the same way and is intentionally
        // allowed any year value (matches existing skipRangeCheck behaviour for that path).
        if (yearExplicitlyProvided
            && !string.Equals(calendar, "iso8601", StringComparison.Ordinal)
            && (year < -271821 || year > 275760))
        {
            Throw.RangeError(_realm, "year is outside the supported range for PlainMonthDay");
        }

        // For non-ISO calendars, convert calendar year/month/day to ISO.
        if (!TemporalHelpers.IsGregorianBasedCalendar(calendar))
        {
            // When year IS explicitly provided, the spec uses it for VALIDATION (date must exist
            // for that year, possibly with overflow), but the STORED reference year is still the
            // canonical 1972-anchored one (per CalendarMonthDayToISOReferenceDate). We therefore
            // first round-trip through the user's year to obtain the constrained day, then ask
            // FindCalendarReferenceYear for the canonical reference year using that constrained
            // day. Without this re-anchoring, PMD.from({year: 5781, monthCode: "M02", day: 30,
            // calendar: "hebrew"}) with constrain would store ISO 2020-11-16 instead of 1972-…
            int actualDay = day;
            string finalOverflow = overflow;
            string? effectiveMonthCode = monthCodeStr;
            if (yearExplicitlyProvided)
            {
                var validated = TemporalHelpers.CalendarDateToISO(_realm, calendar, year, month, day, overflow, monthCodeStr);
                if (validated is null)
                {
                    Throw.RangeError(_realm, "Invalid month-day");
                }

                // Extract the constrained day AND monthCode by reading back via the calendar so
                // the canonical refYear lookup uses the validated/constrained day. Also fills in
                // monthCode when the user passed numeric month without monthCode (FindCalendar-
                // ReferenceYear's non-iso path requires monthCode for the lookup).
                var calendarFields = NonIsoCalendars.IsoToCalendarDate(calendar, validated.Value, _engine);
                actualDay = calendarFields.Day;
                effectiveMonthCode ??= calendarFields.MonthCode;
                // Day already validated and constrained — the second conversion below should
                // never need to throw on its own.
                finalOverflow = "constrain";
            }

            // For Chinese/Dangi leap monthCodes that cannot represent the requested day in any
            // year (e.g. M02L D30 — M02L max ≈29 days everywhere), the spec falls back to the
            // corresponding REGULAR month. Cases where the regular month also can't represent
            // the day (e.g. M03L D31 — both M03L and M03 max at 30) BUT the leap month CAN
            // represent some smaller version still keep the leap monthCode and let the day
            // constrain within it; the test expects M03L D30, not M03 D30. We detect "leap can
            // represent some day ≥ regular's max" by comparing max-days of leap vs regular and
            // the requested day:
            //   leap max < day  AND  regular max ≥ leap max  → regular month wins (preserves
            //   more of the requested day, even when also constraining).
            if (effectiveMonthCode is { Length: 4 } leapMc
                && leapMc[3] == 'L'
                && (calendar is "chinese" or "dangi"))
            {
                // Use the ORIGINAL day (not actualDay, which may have been constrained by the
                // explicit-year validation) so the fallback decision considers the user's intent.
                var fallbackProbeDay = yearExplicitlyProvided ? day : actualDay;
                var leapMax = NonIsoCalendars.MaxDaysForChineseLeapMonth(calendar, leapMc);
                if (leapMax < fallbackProbeDay)
                {
                    var regularMc = leapMc.Substring(0, 3);
                    var regularMax = NonIsoCalendars.MaxDaysForChineseRegularMonth(calendar, regularMc);
                    if (regularMax > leapMax)
                    {
                        effectiveMonthCode = regularMc;
                        // Re-anchor day too: when falling back to the regular month from the
                        // user's leap monthCode, preserve the user's original day (the
                        // explicit-year validation may have constrained it).
                        if (yearExplicitlyProvided && day > actualDay)
                        {
                            actualDay = day;
                        }
                        if (string.Equals(overflow, "reject", StringComparison.Ordinal))
                        {
                            // Per spec, when the user requested a leap monthCode and the day
                            // cannot fit in that leap month in any year, reject overflow throws.
                            Throw.RangeError(_realm, "Invalid month-day");
                        }
                    }
                }
            }

            var calendarYear = TemporalHelpers.FindCalendarReferenceYear(calendar, 1972, month, actualDay, effectiveMonthCode);

            var calDate = TemporalHelpers.CalendarDateToISO(_realm, calendar, calendarYear, month, actualDay, finalOverflow, effectiveMonthCode);
            if (calDate is null)
            {
                Throw.RangeError(_realm, "Invalid month-day");
            }

            // The converted ISO date becomes the reference date
            return Construct(calDate.Value, calendar);
        }

        // Use input year for validation, but always use 1972 as reference year in result
        // Per spec (calendar.html CalendarMonthDayToISOReferenceDate):
        // "The reference year is always 1972"
        // For iso8601 calendar, the year is only used for overflow, not range-checked
        var date = TemporalHelpers.RegulateIsoDate(year, month, day, overflow, skipRangeCheck: true);
        if (date is null)
        {
            Throw.RangeError(_realm, "Invalid month-day");
        }

        // Store with reference year 1972 (the type represents just month+day)
        return Construct(new IsoDate(1972, date.Value.Month, date.Value.Day), calendar);
    }
}
