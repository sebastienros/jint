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

        // Get time zone: an identifier, not an ISO string
        if (!timeZoneArg.IsString())
        {
            Throw.TypeError(_realm, "Time zone must be a string");
        }

        var timeZone = TemporalHelpers.ValidateTimeZoneId(_engine, _realm, timeZoneArg.ToString());

        var calendar = TemporalHelpers.ToConstructorCalendar(_engine, _realm, calendarArg);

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
            return ToTemporalZonedDateTimeFromFields(item.AsObject(), options);
        }

        Throw.TypeError(_realm, "Invalid ZonedDateTime");
        return null!;
    }

    /// <summary>
    /// The property bag steps of https://tc39.es/proposal-temporal/#sec-temporal-totemporalzoneddatetime.
    /// </summary>
    private JsZonedDateTime ToTemporalZonedDateTimeFromFields(ObjectInstance obj, JsValue options)
    {
        var calendar = TemporalHelpers.ToTemporalCalendarIdentifierWithIsoDefault(_engine, _realm, obj);
        var fields = CalendarFieldsRecord.Read(_engine, _realm, obj, calendar,
            CalendarFieldNames.Date | CalendarFieldNames.Time | CalendarFieldNames.Offset | CalendarFieldNames.TimeZone | CalendarFieldNames.TimeZoneRequired);
        var timeZone = fields.TimeZone!;

        var disambiguation = GetDisambiguationOption(options);
        var offsetOption = GetOffsetOption(options);
        var overflow = TemporalHelpers.GetOverflowOption(_realm, options);

        var isoDateTime = fields.ToIsoDateTime(_engine, _realm, calendar, overflow);

        // Only a string can have the UTC designator
        var epochNs = GetEpochFromIsoDateTime(isoDateTime, timeZone, disambiguation, fields.OffsetNanoseconds, hasUtcDesignator: false, offsetOption);

        return Construct(epochNs, timeZone, calendar);
    }

    /// <summary>
    /// The steps of ToTemporalZonedDateTime that read a string.
    /// https://tc39.es/proposal-temporal/#sec-temporal-totemporalzoneddatetime
    /// </summary>
    private ParsedZonedDateTime ParseZonedDateTimeString(string input)
    {
        var error = TemporalHelpers.ParseIsoString(input, out var parts);
        if (error is not null)
        {
            Throw.RangeError(_realm, error);
        }

        if (parts.Date is null)
        {
            Throw.RangeError(_realm, "ZonedDateTime string must include a date");
        }

        // An offset or a Z does not stand in for it
        if (parts.TimeZone is null)
        {
            Throw.RangeError(_realm, "ZonedDateTime string must include a time zone annotation");
        }

        var timeZone = TemporalHelpers.ValidateTimeZoneId(_engine, _realm, parts.TimeZone);
        var calendar = TemporalHelpers.CanonicalizeAnnotatedCalendar(_engine, parts.Calendar);
        if (calendar is null)
        {
            Throw.RangeError(_realm, $"Invalid calendar: {parts.Calendar}");
        }

        // The limits are not checked here: with offset "use" only the resulting instant has to be within them
        return new ParsedZonedDateTime(
            parts.Date.Value,
            parts.Time,
            timeZone,
            calendar,
            parts.HasUtcDesignator,
            parts.OffsetNanoseconds,
            OffsetHasSubMinutePrecision: parts.Offset is not null && HasOffsetSubMinutePrecision(parts.Offset));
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
