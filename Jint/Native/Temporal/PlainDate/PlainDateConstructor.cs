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
            return ToTemporalDate(item);
        }

        if (item.IsString())
        {
            return ToTemporalDateFromString(item.ToString(), optionsValue);
        }

        // For object, read fields first, then options (per spec order)
        if (item.IsObject())
        {
            return ToTemporalDateFromFields(item.AsObject(), optionsValue);
        }

        Throw.TypeError(_realm, "Invalid date");
        return null!;
    }

    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal.plaindate.compare
    /// </summary>
    [JsFunction]
    private JsNumber Compare(JsValue thisObject, JsValue one, JsValue two)
    {
        return JsNumber.Create(TemporalHelpers.CompareIsoDates(
            ToTemporalDate(one).IsoDate,
            ToTemporalDate(two).IsoDate));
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

        var calendar = TemporalHelpers.ToConstructorCalendar(_engine, _realm, calendarArg);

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
    internal JsPlainDate ToTemporalDate(JsValue item)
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
            return ToTemporalDateFromFields(item.AsObject(), Undefined);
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
        var date = TemporalHelpers.ParsePlainString(_engine, _realm, item, out var calendar).Date;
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

    /// <summary>
    /// The property bag steps of https://tc39.es/proposal-temporal/#sec-temporal-totemporaldate.
    /// </summary>
    private JsPlainDate ToTemporalDateFromFields(ObjectInstance obj, JsValue options)
    {
        var calendar = TemporalHelpers.ToTemporalCalendarIdentifierWithIsoDefault(_engine, _realm, obj);
        var fields = CalendarFieldsRecord.Read(_engine, _realm, obj, calendar, CalendarFieldNames.Date);
        var overflow = TemporalHelpers.GetOverflowOption(_realm, options);

        return Construct(fields.ToIsoDate(_engine, _realm, calendar, overflow), calendar);
    }
}
