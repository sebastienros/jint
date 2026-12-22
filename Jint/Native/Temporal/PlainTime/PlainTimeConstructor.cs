using Jint.Native.Function;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;

namespace Jint.Native.Temporal;

/// <summary>
/// https://tc39.es/proposal-temporal/#sec-temporal.plaintime
/// </summary>
[JsObject(UseShape = true)]
internal sealed partial class PlainTimeConstructor : Constructor
{
    private static readonly JsString _functionName = new("PlainTime");

    internal PlainTimeConstructor(
        Engine engine,
        Realm realm,
        FunctionPrototype functionPrototype,
        ObjectPrototype objectPrototype) : base(engine, realm, _functionName)
    {
        _prototype = functionPrototype;
        PrototypeObject = new PlainTimePrototype(engine, realm, this, objectPrototype);
        _length = new PropertyDescriptor(JsNumber.PositiveZero, PropertyFlag.Configurable);
        _prototypeDescriptor = new PropertyDescriptor(PrototypeObject, PropertyFlag.AllForbidden);
    }

    public PlainTimePrototype PrototypeObject { get; }

    protected override void Initialize() => CreateProperties_Generated();


    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal.plaintime.from
    /// </summary>
    [JsFunction(Length = 1)]
    private JsPlainTime From(JsValue thisObject, JsValue item, JsValue options)
    {
        // For existing Temporal types (cloning), validate options first then convert
        if (item is JsPlainTime || item is JsPlainDateTime || item is JsZonedDateTime)
        {
            // Read options first (per spec, options are accessed before conversion)
            if (!options.IsUndefined())
            {
                TemporalHelpers.GetOverflowOption(_realm, options);
            }

            return ToTemporalTime(item, "constrain");
        }

        // For strings, parse first (fail fast if invalid), then read options
        if (item.IsString())
        {
            // Parse string first - this will throw if string is invalid
            var result = ToTemporalTime(item, "constrain");
            // Only read options if parsing succeeded
            if (!options.IsUndefined())
            {
                TemporalHelpers.GetOverflowOption(_realm, options);
            }

            return result;
        }

        // For property bags, read fields first, then options (per spec order)
        // First, check if item is an object (non-primitives)
        if (!item.IsObject())
        {
            // Let ToTemporalTime handle the type error for non-objects
            return ToTemporalTime(item, "constrain");
        }

        return ToTemporalTimeFromObject(item.AsObject(), options);
    }

    private JsPlainTime ToTemporalTimeFromObject(ObjectInstance obj, JsValue options)
    {
        // Read time fields first in alphabetical order per spec
        var hasAny = false;
        var hour = GetTimeProperty(obj, "hour", 0, ref hasAny);
        var microsecond = GetTimeProperty(obj, "microsecond", 0, ref hasAny);
        var millisecond = GetTimeProperty(obj, "millisecond", 0, ref hasAny);
        var minute = GetTimeProperty(obj, "minute", 0, ref hasAny);
        var nanosecond = GetTimeProperty(obj, "nanosecond", 0, ref hasAny);
        var second = GetTimeProperty(obj, "second", 0, ref hasAny);

        if (!hasAny)
        {
            Throw.TypeError(_realm, "Temporal time-like object must have at least one temporal property");
        }

        // Read options AFTER fields per spec
        var overflow = TemporalHelpers.GetOverflowOption(_realm, options);

        var time = TemporalHelpers.RegulateIsoTime(hour, minute, second, millisecond, microsecond, nanosecond, overflow);
        if (time is null)
        {
            Throw.RangeError(_realm, "Invalid time");
        }

        return Construct(time.Value);
    }

    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal.plaintime.compare
    /// </summary>
    [JsFunction]
    private JsNumber Compare(JsValue thisObject, JsValue one, JsValue two)
    {
        return JsNumber.Create(TemporalHelpers.CompareIsoTimes(
            ToTemporalTime(one, "constrain").IsoTime,
            ToTemporalTime(two, "constrain").IsoTime));
    }

    protected internal override JsValue Call(JsValue thisObject, JsCallArguments arguments)
    {
        Throw.TypeError(_realm, "Temporal.PlainTime cannot be called as a function");
        return Undefined;
    }

    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal.plaintime
    /// </summary>
    public override ObjectInstance Construct(JsCallArguments arguments, JsValue newTarget)
    {
        var hour = TemporalHelpers.ToIntegerWithTruncationAsInt(_realm, arguments.At(0), 0);
        var minute = TemporalHelpers.ToIntegerWithTruncationAsInt(_realm, arguments.At(1), 0);
        var second = TemporalHelpers.ToIntegerWithTruncationAsInt(_realm, arguments.At(2), 0);
        var millisecond = TemporalHelpers.ToIntegerWithTruncationAsInt(_realm, arguments.At(3), 0);
        var microsecond = TemporalHelpers.ToIntegerWithTruncationAsInt(_realm, arguments.At(4), 0);
        var nanosecond = TemporalHelpers.ToIntegerWithTruncationAsInt(_realm, arguments.At(5), 0);

        var time = TemporalHelpers.RegulateIsoTime(hour, minute, second, millisecond, microsecond, nanosecond, "reject");
        if (time is null)
        {
            Throw.RangeError(_realm, "Invalid time");
        }

        return Construct(time.Value, newTarget);
    }

    internal JsPlainTime Construct(IsoTime isoTime, JsValue? newTarget = null)
    {
        // OrdinaryCreateFromConstructor for subclassing support
        var proto = newTarget is null
            ? PrototypeObject
            : _realm.Intrinsics.Function.GetPrototypeFromConstructor(newTarget, static intrinsics => intrinsics.TemporalPlainTime.PrototypeObject);

        return new JsPlainTime(_engine, proto, isoTime);
    }

    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal-totemporaltime
    /// </summary>
    internal JsPlainTime ToTemporalTime(JsValue item, string overflow)
    {
        if (item is JsPlainTime plainTime)
        {
            // Return a COPY, not the original instance (per spec: from() always creates a new object)
            return Construct(plainTime.IsoTime);
        }

        if (item is JsPlainDateTime plainDateTime)
        {
            return Construct(plainDateTime.IsoDateTime.Time);
        }

        if (item is JsZonedDateTime zonedDateTime)
        {
            // Get the time part from zoned date time
            var time = zonedDateTime.GetIsoDateTime().Time;
            return Construct(time);
        }

        if (item.IsString())
        {
            var error = TemporalHelpers.ParseIsoString(item.ToString(), out var parts);
            if (error is not null)
            {
                Throw.RangeError(_realm, error);
            }

            if (parts.HasUtcDesignator)
            {
                Throw.RangeError(_realm, "UTC designator Z is not allowed for PlainTime");
            }

            if (parts.Time is null)
            {
                Throw.RangeError(_realm, "PlainTime string must include a time, after a T when it also reads as a date");
            }

            return Construct(parts.Time.Value);
        }

        if (item.IsObject())
        {
            var obj = item.AsObject();
            return ToTemporalTimeFromFields(obj, overflow);
        }

        Throw.TypeError(_realm, "Invalid time");
        return null!;
    }

    private JsPlainTime ToTemporalTimeFromFields(ObjectInstance obj, string overflow)
    {
        // Read time fields in alphabetical order per spec (hour, microsecond, millisecond, minute, nanosecond, second)
        // Note: PlainTime does NOT read calendar per ToTemporalTimeRecord spec
        var hasAny = false;
        var hour = GetTimeProperty(obj, "hour", 0, ref hasAny);
        var microsecond = GetTimeProperty(obj, "microsecond", 0, ref hasAny);
        var millisecond = GetTimeProperty(obj, "millisecond", 0, ref hasAny);
        var minute = GetTimeProperty(obj, "minute", 0, ref hasAny);
        var nanosecond = GetTimeProperty(obj, "nanosecond", 0, ref hasAny);
        var second = GetTimeProperty(obj, "second", 0, ref hasAny);

        // At least one temporal property must be present
        if (!hasAny)
        {
            Throw.TypeError(_realm, "Temporal time-like object must have at least one temporal property");
        }

        var time = TemporalHelpers.RegulateIsoTime(hour, minute, second, millisecond, microsecond, nanosecond, overflow);
        if (time is null)
        {
            Throw.RangeError(_realm, "Invalid time");
        }

        return Construct(time.Value);
    }

    private int GetTimeProperty(ObjectInstance obj, string name, int defaultValue, ref bool hasAny)
    {
        var value = obj.Get(name);
        if (value.IsUndefined())
            return defaultValue;

        hasAny = true;

        var number = TypeConverter.ToNumber(value);
        if (!double.IsFinite(number))
        {
            Throw.RangeError(_realm, $"Time {name} must be a finite number");
        }

        // Truncate to integer per spec (ToIntegerWithTruncation behavior)
        return (int) System.Math.Truncate(number);
    }
}
