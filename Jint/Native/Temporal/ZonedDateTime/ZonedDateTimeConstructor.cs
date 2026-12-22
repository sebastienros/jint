using System.Numerics;
using System.Runtime.InteropServices;
using Jint.Native.Function;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;

namespace Jint.Native.Temporal;

/// <summary>
/// https://tc39.es/proposal-temporal/#sec-temporal.zoneddatetime
/// </summary>
[JsObject(UseShape = true)]
internal sealed partial class ZonedDateTimeConstructor : Constructor
{
    private static readonly JsString _functionName = new("ZonedDateTime");

    internal ZonedDateTimeConstructor(
        Engine engine,
        Realm realm,
        FunctionPrototype functionPrototype,
        ObjectPrototype objectPrototype) : base(engine, realm, _functionName)
    {
        _prototype = functionPrototype;
        PrototypeObject = new ZonedDateTimePrototype(engine, realm, this, objectPrototype);
        _length = new PropertyDescriptor(JsNumber.Create(2), PropertyFlag.Configurable);
        _prototypeDescriptor = new PropertyDescriptor(PrototypeObject, PropertyFlag.AllForbidden);
    }

    public ZonedDateTimePrototype PrototypeObject { get; }

    protected override void Initialize() => CreateProperties_Generated();


    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal.zoneddatetime.from
    /// </summary>
    [JsFunction(Length = 1)]
    private JsZonedDateTime From(JsValue thisObject, JsValue item, JsValue options)
    {
        return ToTemporalZonedDateTime(item, options);
    }

    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal.zoneddatetime.compare
    /// </summary>
    [JsFunction]
    private JsNumber Compare(JsValue thisObject, JsValue one, JsValue two)
    {
        var cmp = ToTemporalZonedDateTime(one, Undefined).EpochNanoseconds.CompareTo(
            ToTemporalZonedDateTime(two, Undefined).EpochNanoseconds);
        return JsNumber.Create(cmp < 0 ? -1 : cmp > 0 ? 1 : 0);
    }

    protected internal override JsValue Call(JsValue thisObject, JsCallArguments arguments)
    {
        Throw.TypeError(_realm, "Temporal.ZonedDateTime cannot be called as a function");
        return Undefined;
    }

    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal.zoneddatetime
    /// </summary>
    public override ObjectInstance Construct(JsCallArguments arguments, JsValue newTarget)
    {
        var epochNanosecondsArg = arguments.At(0);
        var timeZoneArg = arguments.At(1);
        var calendarArg = arguments.At(2);

        // Get epochNanoseconds
        var epochNanoseconds = ToBigInt(epochNanosecondsArg);

        // Validate epoch nanoseconds range
        if (!InstantConstructor.IsValidEpochNanoseconds(epochNanoseconds))
        {
            Throw.RangeError(_realm, "epochNanoseconds is outside the valid range");
        }

        // Get time zone - per spec step 4, only IANA names are valid from ISO string bracket annotations
        if (!timeZoneArg.IsString())
        {
            Throw.TypeError(_realm, "Time zone must be a string");
        }

        var timeZone = ParseConstructorTimeZone(timeZoneArg.ToString());

        // Get calendar - per spec step 7, use CanonicalizeCalendar directly (not ToTemporalCalendarIdentifier)
        string calendar;
        if (calendarArg.IsUndefined())
        {
            calendar = "iso8601";
        }
        else if (calendarArg.IsString())
        {
            var canonical = TemporalHelpers.CanonicalizeCalendar(_engine, calendarArg.ToString());
            if (canonical is null)
            {
                Throw.RangeError(_realm, $"Invalid calendar: {calendarArg}");
            }

            calendar = canonical;
        }
        else
        {
            Throw.TypeError(_realm, "calendar must be a string");
            calendar = null!;
        }

        return Construct(epochNanoseconds, timeZone, calendar, newTarget);
    }

    internal JsZonedDateTime Construct(BigInteger epochNanoseconds, string timeZone, string calendar = "iso8601", JsValue? newTarget = null)
    {
        // OrdinaryCreateFromConstructor for subclassing support
        var proto = newTarget is null
            ? PrototypeObject
            : _realm.Intrinsics.Function.GetPrototypeFromConstructor(newTarget, static intrinsics => intrinsics.TemporalZonedDateTime.PrototypeObject);

        return new JsZonedDateTime(_engine, proto, epochNanoseconds, timeZone, calendar);
    }

    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal-totemporalzoneddatetime
    /// </summary>
    internal JsZonedDateTime ToTemporalZonedDateTime(JsValue item, JsValue options)
    {
        if (item is JsZonedDateTime zonedDateTime)
        {
            // Validate options even though we don't use them for existing ZonedDateTime
            // Read in alphabetical order per spec: disambiguation, offset, overflow
            if (!options.IsUndefined())
            {
                GetDisambiguationOption(options);
                GetOffsetOption(options);
                TemporalHelpers.GetOverflowOption(_realm, options);
            }

            // Return a COPY, not the original instance (per spec: from() always creates a new object)
            return Construct(zonedDateTime.EpochNanoseconds, zonedDateTime.TimeZone, zonedDateTime.Calendar);
        }

        if (item.IsString())
        {
            // The string is read in full before the options are, so what is wrong with it is reported first
            var parsed = ParseZonedDateTimeString(item.ToString());

            var disambiguation = GetDisambiguationOption(options);
            var offsetOption = GetOffsetOption(options);
            TemporalHelpers.GetOverflowOption(_realm, options);

            return InterpretParsedString(in parsed, disambiguation, offsetOption);
        }

        if (item.IsObject())
        {
            var obj = item.AsObject();
            return ToZonedDateTimeFromFieldsWithOptions(obj, options);
        }

        Throw.TypeError(_realm, "Invalid ZonedDateTime");
        return null!;
    }

    private JsZonedDateTime ToZonedDateTimeFromFieldsWithOptions(ObjectInstance obj, JsValue options)
    {
        // Read and convert properties in strict alphabetical order per spec:
        // calendar, day, hour, microsecond, millisecond, minute, month, monthCode, nanosecond, offset, second, timeZone, year
        // Each property must be fully read and converted before moving to the next

        // 1. calendar
        var calendarProp = obj.Get("calendar");
        string calendar = "iso8601";
        if (!calendarProp.IsUndefined())
        {
            // Use ToTemporalCalendarIdentifier for spec-compliant conversion (handles Temporal objects)
            calendar = TemporalHelpers.ToTemporalCalendarIdentifier(_engine, _realm, calendarProp);
        }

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

        // 10. offset - read and convert immediately
        var offsetProp = obj.Get("offset");
        long? offsetNs = null;
        if (!offsetProp.IsUndefined())
        {
            var offsetStr = TemporalHelpers.ToOffsetString(_realm, offsetProp);
            offsetNs = TemporalHelpers.ParseOffsetString(offsetStr);
            if (offsetNs is null)
            {
                Throw.RangeError(_realm, "Invalid offset string");
            }
        }

        // 11. second - read and convert immediately
        var secondValue = obj.Get("second");
        var second = secondValue.IsUndefined() ? 0 : TemporalHelpers.ToIntegerWithTruncationAsInt(_realm, secondValue);

        // 12. timeZone - read and convert immediately (required)
        var timeZoneProp = obj.Get("timeZone");
        if (timeZoneProp.IsUndefined())
        {
            Throw.TypeError(_realm, "Missing timeZone");
        }

        var timeZone = ToTemporalTimeZoneIdentifier(timeZoneProp);

        // 13. year - use eraYear if computed, otherwise read from property.
        var year = TemporalHelpers.ResolveYearFromEraOrYear(_realm, obj, eraYear, requireYear: true, out _);

        // 14-16. Read options AFTER all fields(but BEFORE algorithmic validation)
        // Alphabetical order: disambiguation, offset, overflow
        var disambiguation = GetDisambiguationOption(options);
        var offsetOption = GetOffsetOption(options);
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

        if (month == 0 && monthCodeStr is null)
        {
            Throw.TypeError(_realm, "Missing month/monthCode");
        }

        // Range validation: month/monthCode mismatch — must come AFTER required-field checks.
        month = TemporalHelpers.ValidateMonthAndMonthCode(_realm, calendar, year, month, monthCodeStr, monthFromCode);

        // Regulate date (with calendar conversion for non-ISO calendars)
        var date = TemporalHelpers.CalendarDateToISO(_engine, _realm, calendar, year, month, day, overflow, monthCodeStr);
        if (date is null)
        {
            Throw.RangeError(_realm, "Invalid date");
        }

        // Regulate time
        var time = TemporalHelpers.RegulateIsoTime(hour, minute, second, millisecond, microsecond, nanosecond, overflow);
        if (time is null)
        {
            Throw.RangeError(_realm, "Invalid time");
        }

        var isoDateTime = new IsoDateTime(date.Value, time.Value);

        // Convert local date-time to instant
        // For object input, hasUtcDesignator is false (only strings can have Z)
        var epochNs = GetEpochFromIsoDateTime(isoDateTime, timeZone, disambiguation, offsetNs, false, offsetOption);

        return Construct(epochNs, timeZone, calendar);
    }

    /// <summary>
    /// The steps of ToTemporalZonedDateTime that read a string.
    /// https://tc39.es/proposal-temporal/#sec-temporal-totemporalzoneddatetime
    /// </summary>
    private ParsedZonedDateTime ParseZonedDateTimeString(string input)
    {
        if (TemporalHelpers.HasNegativeZeroYear(input))
        {
            Throw.RangeError(_realm, "Negative zero year is not allowed");
        }

        var error = TemporalHelpers.StripAnnotations(_engine, input, out var core, out var timeZoneAnnotation, out var calendar);
        if (error is not null)
        {
            Throw.RangeError(_realm, error);
        }

        // An offset or a Z does not stand in for it
        if (timeZoneAnnotation is null)
        {
            Throw.RangeError(_realm, "ZonedDateTime string must include a time zone annotation");
        }

        var timeZone = TemporalHelpers.ParseTemporalTimeZoneString(_engine, _realm, timeZoneAnnotation);
        calendar ??= "iso8601";

        var separator = core.AsSpan().IndexOfAny('T', 't', ' ');
        var date = TemporalHelpers.ParseIsoDate(separator < 0 ? core : core.Substring(0, separator));
        if (date is null)
        {
            Throw.RangeError(_realm, "Invalid date");
        }

        if (separator < 0)
        {
            return new ParsedZonedDateTime(date.Value, Time: null, timeZone, calendar, HasUtcDesignator: false, OffsetNanoseconds: null, OffsetHasSubMinutePrecision: false);
        }

        var remainder = core.Substring(separator + 1);
        var timeEnd = remainder.AsSpan().IndexOfAny("Zz+-".AsSpan());
        var timeString = timeEnd < 0 ? remainder : remainder.Substring(0, timeEnd);

        // Handle leap second
        var time = TemporalHelpers.ParseIsoTime(timeString.Replace(":60", ":59"));
        if (time is null)
        {
            Throw.RangeError(_realm, "Invalid time");
        }

        var hasUtcDesignator = false;
        long? offsetNanoseconds = null;
        var offsetHasSubMinutePrecision = false;
        if (timeEnd >= 0)
        {
            var offset = remainder.Substring(timeEnd);
            hasUtcDesignator = offset is "Z" or "z";
            if (!hasUtcDesignator)
            {
                offsetNanoseconds = TemporalHelpers.ParseOffsetString(offset);
                if (offsetNanoseconds is null)
                {
                    Throw.RangeError(_realm, "Invalid offset");
                }

                offsetHasSubMinutePrecision = HasOffsetSubMinutePrecision(offset);
            }
        }

        // The limits are not checked here: with offset "use" only the resulting instant has to be within them
        return new ParsedZonedDateTime(date.Value, time, timeZone, calendar, hasUtcDesignator, offsetNanoseconds, offsetHasSubMinutePrecision);
    }

    /// <summary>
    /// The steps of ToTemporalZonedDateTime that follow the options, for a string.
    /// https://tc39.es/proposal-temporal/#sec-temporal-totemporalzoneddatetime
    /// </summary>
    private JsZonedDateTime InterpretParsedString(in ParsedZonedDateTime parsed, string disambiguation, string offsetOption)
    {
        var provider = _engine.Options.Temporal.TimeZoneProvider;

        BigInteger epochNs;
        if (parsed.Time is null)
        {
            // InterpretISODateTimeOffset step 1: time is ~start-of-day~
            epochNs = TemporalHelpers.GetStartOfDay(_realm, provider, parsed.TimeZone, parsed.Date);
        }
        else
        {
            string offsetBehaviour;
            if (parsed.HasUtcDesignator)
            {
                offsetBehaviour = "exact";
            }
            else if (parsed.OffsetNanoseconds.HasValue)
            {
                offsetBehaviour = "option";
            }
            else
            {
                offsetBehaviour = "wall";
            }

            epochNs = TemporalHelpers.InterpretISODateTimeOffset(
                _realm,
                provider,
                parsed.Date,
                parsed.Time.Value,
                offsetBehaviour,
                parsed.OffsetNanoseconds ?? 0,
                parsed.TimeZone,
                disambiguation,
                offsetOption,
                parsed.OffsetHasSubMinutePrecision ? "match-exactly" : "match-minutes");
        }

        return Construct(epochNs, parsed.TimeZone, parsed.Calendar);
    }

    private BigInteger GetEpochFromIsoDateTime(IsoDateTime dateTime, string timeZone, string disambiguation, long? offsetNs, bool hasUtcDesignator, string offsetOption)
    {
        var provider = _engine.Options.Temporal.TimeZoneProvider;

        // Calculate local date-time as nanoseconds
        var localNs = IsoDateTimeToNanoseconds(dateTime);

        // Determine offsetBehaviour per spec
        // If hasUtcDesignator (Z present), offsetBehaviour = "exact"
        // Else if offsetNs has value, offsetBehaviour = "option"
        // Else offsetBehaviour = "wall"

        // If offsetBehaviour is "exact" (has Z), use the offset directly (offset is 0 for Z)
        if (hasUtcDesignator)
        {
            // Z means UTC, so offset is 0
            var epochNs = localNs - (offsetNs ?? 0);

            // Validate the result instant is within valid range
            if (!InstantConstructor.IsValidEpochNanoseconds(epochNs))
            {
                Throw.RangeError(_realm, "Resulting instant is outside the valid range");
            }

            return epochNs;
        }

        // If we have an offset, use it based on offsetOption (offsetBehaviour = "option")
        if (offsetNs.HasValue)
        {
            if (string.Equals(offsetOption, "use", StringComparison.Ordinal))
            {
                // Use the offset directly
                // https://tc39.es/proposal-temporal/#sec-temporal-interpretisodatetimeoffset step 18-19
                var epochNs = localNs - offsetNs.Value;

                // Validate the result instant is within valid range
                if (!InstantConstructor.IsValidEpochNanoseconds(epochNs))
                {
                    Throw.RangeError(_realm, "Resulting instant is outside the valid range");
                }

                return epochNs;
            }

            if (string.Equals(offsetOption, "ignore", StringComparison.Ordinal))
            {
                // Ignore the offset, use disambiguation
                return GetInstantFor(provider, timeZone, dateTime, disambiguation);
            }

            if (string.Equals(offsetOption, "prefer", StringComparison.Ordinal))
            {
                // For prefer/reject, must check the wall-clock datetime is within valid range first
                // https://tc39.es/proposal-temporal/#sec-temporal-interpretisodatetimeoffset step 26
                TemporalHelpers.CheckISODaysRange(_realm, dateTime.Date);

                // Try to use the offset if it matches a possible instant
                var possibleInstants = provider.GetPossibleInstantsFor(timeZone,
                    dateTime.Year, dateTime.Month, dateTime.Day,
                    dateTime.Hour, dateTime.Minute, dateTime.Second,
                    dateTime.Millisecond, dateTime.Microsecond, dateTime.Nanosecond);

                // Validate each possible instant is within valid range
                foreach (var instant in possibleInstants)
                {
                    if (!InstantConstructor.IsValidEpochNanoseconds(instant))
                    {
                        Throw.RangeError(_realm, "Instant is outside the valid range");
                    }
                }

                var preferredEpochNs = localNs - offsetNs.Value;
                foreach (var instant in possibleInstants)
                {
                    if (instant == preferredEpochNs)
                    {
                        return instant;
                    }
                }

                // Offset doesn't match any possible instant, fall back to disambiguation
                return GetInstantFor(provider, timeZone, dateTime, disambiguation);
            }

            if (string.Equals(offsetOption, "reject", StringComparison.Ordinal))
            {
                // For prefer/reject, must check the wall-clock datetime is within valid range first
                // https://tc39.es/proposal-temporal/#sec-temporal-interpretisodatetimeoffset step 26
                TemporalHelpers.CheckISODaysRange(_realm, dateTime.Date);

                // The offset must match exactly
                var possibleInstants = provider.GetPossibleInstantsFor(timeZone,
                    dateTime.Year, dateTime.Month, dateTime.Day,
                    dateTime.Hour, dateTime.Minute, dateTime.Second,
                    dateTime.Millisecond, dateTime.Microsecond, dateTime.Nanosecond);

                // Validate each possible instant is within valid range
                foreach (var instant in possibleInstants)
                {
                    if (!InstantConstructor.IsValidEpochNanoseconds(instant))
                    {
                        Throw.RangeError(_realm, "Instant is outside the valid range");
                    }
                }

                var preferredEpochNs = localNs - offsetNs.Value;
                foreach (var instant in possibleInstants)
                {
                    if (instant == preferredEpochNs)
                    {
                        return instant;
                    }
                }

                Throw.RangeError(_realm, "Offset does not match any possible instant for the given date-time in the time zone");
            }
        }

        // No offset provided, use disambiguation
        return GetInstantFor(provider, timeZone, dateTime, disambiguation);
    }

    private BigInteger GetInstantFor(ITimeZoneProvider provider, string timeZone, IsoDateTime dateTime, string disambiguation)
    {
        return TemporalHelpers.GetEpochNanosecondsFor(_realm, provider, timeZone, dateTime, disambiguation);
    }

    private static IsoDateTime AddHoursToIsoDateTime(IsoDateTime dateTime, int hours)
    {
        var totalHours = dateTime.Hour + hours;
        var newHour = totalHours % 24;
        var dayOverflow = totalHours / 24;

        var newDate = dateTime.Date;
        if (dayOverflow > 0)
        {
            var days = TemporalHelpers.IsoDateToDays(dateTime.Year, dateTime.Month, dateTime.Day) + dayOverflow;
            newDate = TemporalHelpers.DaysToIsoDate(days);
        }

        return new IsoDateTime(newDate, new IsoTime(newHour, dateTime.Minute, dateTime.Second,
            dateTime.Millisecond, dateTime.Microsecond, dateTime.Nanosecond));
    }

    private static BigInteger IsoDateTimeToNanoseconds(IsoDateTime dateTime)
    {
        var days = TemporalHelpers.IsoDateToDays(dateTime.Year, dateTime.Month, dateTime.Day);
        BigInteger ns = days;
        ns *= TemporalHelpers.NanosecondsPerDay;
        ns += dateTime.Time.TotalNanoseconds();
        return ns;
    }

    /// <summary>
    /// Constructor-specific timezone parsing per spec step 4.
    /// Unlike ToTemporalTimeZoneIdentifier, this rejects ISO datetime strings where the
    /// bracket annotation contains only a UTC offset (not an IANA name).
    /// </summary>
    private string ParseConstructorTimeZone(string input)
    {
        if (string.IsNullOrEmpty(input))
        {
            Throw.RangeError(_realm, "Invalid time zone string");
            return null!;
        }

        // Step 4a: ParseTemporalTimeZoneString
        // Step 1 of ParseTemporalTimeZoneString: try parsing as a plain TimeZoneIdentifier
        // If the whole string is just a timezone identifier (IANA name or UTC offset), accept it
        var bracketStart = input.IndexOf('[');
        var hasDateTimeSeparator = false;
        if (input.Length > 4 && char.IsDigit(input[0]))
        {
            for (var i = 4; i < input.Length; i++)
            {
                if (input[i] == 'T' || input[i] == 't')
                {
                    hasDateTimeSeparator = true;
                    break;
                }
            }
        }

        if (!hasDateTimeSeparator && bracketStart < 0)
        {
            // Plain identifier (not an ISO string) — use normal path
            return TemporalHelpers.ParseTemporalTimeZoneString(_engine, _realm, input);
        }

        // It's an ISO datetime string — extract bracket annotation
        // Per spec: if the bracket annotation is a UTC offset, [[TimeZoneIANAName]] is empty → reject
        if (bracketStart >= 0)
        {
            var bracketEnd = input.IndexOf(']', bracketStart);
            if (bracketEnd > bracketStart)
            {
                var annotation = input.Substring(bracketStart + 1, bracketEnd - bracketStart - 1);
                // Skip calendar annotations
                if (!annotation.StartsWith("u-ca=", StringComparison.Ordinal))
                {
                    // Strip critical flag
                    if (annotation.Length > 0 && annotation[0] == '!')
                    {
                        annotation = annotation.Substring(1);
                    }

                    // Per spec step 4c: if TimeZoneIANAName is empty, throw RangeError
                    // UTC offsets start with +/-/−, IANA names don't
                    if (TemporalHelpers.IsOffsetString(annotation))
                    {
                        Throw.RangeError(_realm, "UTC offset time zones from ISO strings are not valid for the ZonedDateTime constructor");
                        return null!;
                    }

                    // It's an IANA name — validate and return
                    return TemporalHelpers.ParseTemporalTimeZoneString(_engine, _realm, input);
                }
            }
        }

        // No valid timezone annotation found
        Throw.RangeError(_realm, $"Invalid time zone: {input}");
        return null!;
    }

    private string ToTemporalTimeZoneIdentifier(JsValue timeZoneLike)
    {
        if (timeZoneLike.IsUndefined())
        {
            Throw.TypeError(_realm, "Time zone is required");
        }

        return TemporalHelpers.ToTemporalTimeZoneIdentifier(_engine, _realm, timeZoneLike);
    }

    private BigInteger ToBigInt(JsValue value)
    {
        if (value is JsBigInt bigInt)
        {
            return bigInt._value;
        }

        // undefined is not allowed - throw TypeError per spec
        if (value.IsUndefined())
        {
            Throw.TypeError(_realm, "epochNanoseconds is required");
        }

        var number = TypeConverter.ToNumber(value);
        if (!double.IsFinite(number))
        {
            Throw.RangeError(_realm, "epochNanoseconds must be a finite number");
        }

        if (number != System.Math.Truncate(number))
        {
            Throw.RangeError(_realm, "epochNanoseconds must be an integer");
        }

        return new BigInteger(number);
    }


    private string GetDisambiguationOption(JsValue options)
    {
        if (options.IsUndefined() || options.IsNull())
            return "compatible";

        if (!options.IsObject())
        {
            Throw.TypeError(_realm, "Options must be an object");
        }

        var obj = options.AsObject();
        var value = obj.Get("disambiguation");
        if (value.IsUndefined())
            return "compatible";

        var str = TypeConverter.ToString(value);
        if (!string.Equals(str, "compatible", StringComparison.Ordinal) &&
            !string.Equals(str, "earlier", StringComparison.Ordinal) &&
            !string.Equals(str, "later", StringComparison.Ordinal) &&
            !string.Equals(str, "reject", StringComparison.Ordinal))
        {
            Throw.RangeError(_realm, "Invalid disambiguation option");
        }

        return str;
    }

    private string GetOffsetOption(JsValue options)
    {
        if (options.IsUndefined() || options.IsNull())
            return "reject";

        if (!options.IsObject())
        {
            Throw.TypeError(_realm, "Options must be an object");
        }

        var obj = options.AsObject();
        var value = obj.Get("offset");
        if (value.IsUndefined())
            return "reject";

        var str = TypeConverter.ToString(value);
        if (!string.Equals(str, "use", StringComparison.Ordinal) &&
            !string.Equals(str, "prefer", StringComparison.Ordinal) &&
            !string.Equals(str, "ignore", StringComparison.Ordinal) &&
            !string.Equals(str, "reject", StringComparison.Ordinal))
        {
            Throw.RangeError(_realm, "Invalid offset option");
        }

        return str;
    }

    /// <summary>
    /// Per spec: determines if an offset string has sub-minute precision (contains seconds).
    /// Used to set matchBehaviour to ~match-exactly~ vs ~match-minutes~.
    /// https://tc39.es/proposal-temporal/#sec-temporal-totemporalzoneddatetime step 23-24
    /// </summary>
    private static bool HasOffsetSubMinutePrecision(string offsetStr)
    {
        // ±HH (3 chars) or ±HH:MM (6 chars) or ±HHMM (5 chars) = minute precision
        // ±HH:MM:SS (9+ chars) or ±HHMMSS (7 chars) = sub-minute precision
        if (offsetStr.Length <= 3)
            return false; // ±HH

        if (offsetStr[3] == ':')
        {
            // Colon format: ±HH:MM = 6 chars, ±HH:MM:SS = 9+ chars
            return offsetStr.Length > 6;
        }

        // No-colon format: ±HHMM = 5 chars, ±HHMMSS = 7 chars
        return offsetStr.Length > 5;
    }

    /// <summary>What a string says. It has no time when it names a date alone, which is the start of that day.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct ParsedZonedDateTime(
        IsoDate Date,
        IsoTime? Time,
        string TimeZone,
        string Calendar,
        bool HasUtcDesignator,
        long? OffsetNanoseconds,
        bool OffsetHasSubMinutePrecision);
}
