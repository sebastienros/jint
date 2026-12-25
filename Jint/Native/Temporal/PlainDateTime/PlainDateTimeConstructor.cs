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

            return ToTemporalDateTime(item);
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
            ToTemporalDateTime(one).IsoDateTime,
            ToTemporalDateTime(two).IsoDateTime));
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

        var calendar = TemporalHelpers.ToConstructorCalendar(_engine, _realm, calendarArg);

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
    internal JsPlainDateTime ToTemporalDateTime(JsValue item)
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
            return ToTemporalDateTimeFromFields(item.AsObject(), Undefined);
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
        var parts = TemporalHelpers.ParsePlainString(_engine, _realm, item, out var calendar);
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

    /// <summary>
    /// The property bag steps of https://tc39.es/proposal-temporal/#sec-temporal-totemporaldatetime.
    /// </summary>
    private JsPlainDateTime ToTemporalDateTimeFromFields(ObjectInstance obj, JsValue options)
    {
        var calendar = TemporalHelpers.ToTemporalCalendarIdentifierWithIsoDefault(_engine, _realm, obj);
        var fields = CalendarFieldsRecord.Read(_engine, _realm, obj, calendar, CalendarFieldNames.Date | CalendarFieldNames.Time);
        var overflow = TemporalHelpers.GetOverflowOption(_realm, options);

        return Construct(fields.ToIsoDateTime(_engine, _realm, calendar, overflow), calendar);
    }
}
