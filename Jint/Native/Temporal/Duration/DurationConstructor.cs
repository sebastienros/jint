using Jint.Native.Function;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;

namespace Jint.Native.Temporal;

/// <summary>
/// https://tc39.es/proposal-temporal/#sec-temporal.duration
/// </summary>
[JsObject(UseShape = true)]
internal sealed partial class DurationConstructor : Constructor
{
    private static readonly JsString _functionName = new("Duration");

    internal DurationConstructor(
        Engine engine,
        Realm realm,
        FunctionPrototype functionPrototype,
        ObjectPrototype objectPrototype) : base(engine, realm, _functionName)
    {
        _prototype = functionPrototype;
        PrototypeObject = new DurationPrototype(engine, realm, this, objectPrototype);
        _length = new PropertyDescriptor(JsNumber.PositiveZero, PropertyFlag.Configurable);
        _prototypeDescriptor = new PropertyDescriptor(PrototypeObject, PropertyFlag.AllForbidden);
    }

    public DurationPrototype PrototypeObject { get; }

    protected override void Initialize() => CreateProperties_Generated();


    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal.duration.from
    /// </summary>
    [JsFunction]
    private JsDuration From(JsValue thisObject, JsValue item)
    {
        // If item is already a Duration, create a copy (spec requires a new object)
        if (item is JsDuration duration)
        {
            return Construct(duration.DurationRecord);
        }
        return ToTemporalDuration(item);
    }

    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal.duration.compare
    /// </summary>
    [JsFunction(Length = 2)]
    private JsNumber Compare(JsValue thisObject, JsValue one, JsValue two, JsValue options)
    {
        var d1 = ToTemporalDuration(one).DurationRecord;
        var d2 = ToTemporalDuration(two).DurationRecord;
        var optionsObj = TemporalHelpers.GetOptionsObject(_realm, options);
        var relativeToResult = TemporalHelpers.GetTemporalRelativeToOption(_engine, _realm, optionsObj);

        // Step 5: If all components are equal, return +0
        if (d1.Years == d2.Years && d1.Months == d2.Months && d1.Weeks == d2.Weeks &&
            d1.Days == d2.Days && d1.Hours == d2.Hours && d1.Minutes == d2.Minutes &&
            d1.Seconds == d2.Seconds && d1.Milliseconds == d2.Milliseconds &&
            d1.Microseconds == d2.Microseconds && d1.Nanoseconds == d2.Nanoseconds)
        {
            return JsNumber.PositiveZero;
        }

        var zonedRelativeTo = relativeToResult.ZonedRelativeTo;
        var plainRelativeTo = relativeToResult.PlainRelativeTo;

        // Step 9-10: DefaultTemporalLargestUnit
        var largestUnit1 = TemporalHelpers.DefaultTemporalLargestUnit(d1);
        var largestUnit2 = TemporalHelpers.DefaultTemporalLargestUnit(d2);

        // Step 11: ToInternalDurationRecord for each
        var timeDuration1 = TemporalHelpers.TimeDurationFromComponents(d1);
        var timeDuration2 = TemporalHelpers.TimeDurationFromComponents(d2);

        // Step 7: If zonedRelativeTo is not undefined and either largest unit is a date unit
        var isDateUnit1 = IsDateUnit(largestUnit1);
        var isDateUnit2 = IsDateUnit(largestUnit2);

        if (zonedRelativeTo is not null && (isDateUnit1 || isDateUnit2))
        {
            var timeZone = zonedRelativeTo.TimeZone;
            var calendar = zonedRelativeTo.Calendar;
            var provider = _engine.Options.Temporal.TimeZoneProvider;
            var after1 = TemporalHelpers.AddZonedDateTime(_engine, _realm, provider, zonedRelativeTo.EpochNanoseconds, timeZone, calendar, d1, "constrain");
            var after2 = TemporalHelpers.AddZonedDateTime(_engine, _realm, provider, zonedRelativeTo.EpochNanoseconds, timeZone, calendar, d2, "constrain");
            return JsNumber.Create(after1.CompareTo(after2));
        }

        // Step 8: If IsCalendarUnit for either largest unit
        double days1, days2;
        if (TemporalHelpers.IsCalendarUnit(largestUnit1) || TemporalHelpers.IsCalendarUnit(largestUnit2))
        {
            if (plainRelativeTo is null)
            {
                Throw.RangeError(_realm, "Duration comparison with calendar units requires relativeTo");
            }
            days1 = DateDurationDays(d1, plainRelativeTo);
            days2 = DateDurationDays(d2, plainRelativeTo);
        }
        else
        {
            days1 = d1.Days;
            days2 = d2.Days;
        }

        // Step 12-13: Add24HourDaysToTimeDuration (with maxTimeDuration check)
        var td1 = TemporalHelpers.Add24HourDaysToTimeDurationChecked(_realm, timeDuration1, days1);
        var td2 = TemporalHelpers.Add24HourDaysToTimeDurationChecked(_realm, timeDuration2, days2);

        // Step 14: CompareTimeDuration
        return JsNumber.Create(td1.CompareTo(td2));
    }

    /// <summary>
    /// Returns whether a unit is a date category unit (year, month, week, day).
    /// </summary>
    private static bool IsDateUnit(string unit)
    {
        return unit is "year" or "month" or "week" or "day";
    }

    /// <summary>
    /// DateDurationDays ( dateDuration, plainRelativeTo )
    /// https://tc39.es/proposal-temporal/#sec-temporal-datedurationdays
    /// Converts calendar units of a duration into a number of days.
    /// </summary>
    private double DateDurationDays(DurationRecord duration, JsPlainDate plainRelativeTo)
    {
        // Create a duration with only years/months/weeks (days=0)
        var yearsMonthsWeeksDuration = new DurationRecord(
            duration.Years, duration.Months, duration.Weeks, 0,
            0, 0, 0, 0, 0, 0);

        // If no calendar components, just return days
        if (yearsMonthsWeeksDuration.Years == 0 && yearsMonthsWeeksDuration.Months == 0 && yearsMonthsWeeksDuration.Weeks == 0)
        {
            return duration.Days;
        }

        // Add years/months/weeks to get the later date
        var later = TemporalHelpers.CalendarDateAdd(_engine, _realm, plainRelativeTo.Calendar, plainRelativeTo.IsoDate, yearsMonthsWeeksDuration, "constrain");

        // Compute epoch days difference
        var epochDays1 = TemporalHelpers.IsoDateToDays(plainRelativeTo.IsoDate.Year, plainRelativeTo.IsoDate.Month, plainRelativeTo.IsoDate.Day);
        var epochDays2 = TemporalHelpers.IsoDateToDays(later.Year, later.Month, later.Day);
        var yearsMonthsWeeksInDays = epochDays2 - epochDays1;

        return duration.Days + yearsMonthsWeeksInDays;
    }

    protected internal override JsValue Call(JsValue thisObject, JsCallArguments arguments)
    {
        Throw.TypeError(_realm, "Temporal.Duration cannot be called as a function");
        return Undefined;
    }

    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal.duration
    /// </summary>
    public override ObjectInstance Construct(JsCallArguments arguments, JsValue newTarget)
    {
        var years = ToIntegerIfIntegral(arguments.At(0), "years");
        var months = ToIntegerIfIntegral(arguments.At(1), "months");
        var weeks = ToIntegerIfIntegral(arguments.At(2), "weeks");
        var days = ToIntegerIfIntegral(arguments.At(3), "days");
        var hours = ToIntegerIfIntegral(arguments.At(4), "hours");
        var minutes = ToIntegerIfIntegral(arguments.At(5), "minutes");
        var seconds = ToIntegerIfIntegral(arguments.At(6), "seconds");
        var milliseconds = ToIntegerIfIntegral(arguments.At(7), "milliseconds");
        var microseconds = ToIntegerIfIntegral(arguments.At(8), "microseconds");
        var nanoseconds = ToIntegerIfIntegral(arguments.At(9), "nanoseconds");

        var record = new DurationRecord(years, months, weeks, days, hours, minutes, seconds, milliseconds, microseconds, nanoseconds);

        if (!TemporalHelpers.IsValidDuration(record))
        {
            Throw.RangeError(_realm, "Invalid duration");
        }

        return Construct(record, newTarget);
    }

    private double ToIntegerIfIntegral(JsValue value, string name)
    {
        if (value.IsUndefined())
            return 0;

        var number = TypeConverter.ToNumber(value);

        if (double.IsNaN(number))
        {
            Throw.RangeError(_realm, $"Duration {name} must be a finite number");
        }

        if (double.IsInfinity(number))
        {
            Throw.RangeError(_realm, $"Duration {name} must be a finite number");
        }

        if (number != System.Math.Truncate(number))
        {
            Throw.RangeError(_realm, $"Duration {name} must be an integer");
        }

        // Mathematical values don't have -0
        return number == 0 ? 0 : number;
    }

    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal-totemporalduration
    /// </summary>
    internal JsDuration ToTemporalDuration(JsValue item)
    {
        return item as JsDuration ?? Construct(ToDurationRecord(item));
    }

    /// <summary>
    /// ToTemporalDuration without the object, for a caller that only reads the fields.
    /// https://tc39.es/proposal-temporal/#sec-temporal-totemporalduration
    /// </summary>
    internal DurationRecord ToDurationRecord(JsValue item)
    {
        if (item is JsDuration duration)
        {
            return duration.DurationRecord;
        }

        DurationRecord record;
        if (item.IsString())
        {
            var parsed = TemporalHelpers.ParseDuration(item.ToString());
            if (parsed is null)
            {
                Throw.RangeError(_realm, "Invalid duration string");
            }

            record = parsed.Value;
        }
        else if (item.IsObject())
        {
            record = MergePartialDuration(item.AsObject(), default, out var anyDefined);
            if (!anyDefined)
            {
                Throw.TypeError(_realm, "Duration object must have at least one temporal property");
            }
        }
        else
        {
            Throw.TypeError(_realm, "Invalid duration");
            return default;
        }

        if (!TemporalHelpers.IsValidDuration(record))
        {
            Throw.RangeError(_realm, "Invalid duration");
        }

        return record;
    }

    /// <summary>
    /// Reads the fields of a duration-like object, and takes those it does not define from <paramref name="fallback"/>.
    /// The specification reads them in alphabetical order.
    /// https://tc39.es/proposal-temporal/#sec-temporal-totemporalpartialdurationrecord
    /// </summary>
    internal DurationRecord MergePartialDuration(ObjectInstance obj, DurationRecord fallback, out bool anyDefined)
    {
        anyDefined = false;
        var days = GetDurationProperty(obj, "days", fallback.Days, ref anyDefined);
        var hours = GetDurationProperty(obj, "hours", fallback.Hours, ref anyDefined);
        var microseconds = GetDurationProperty(obj, "microseconds", fallback.Microseconds, ref anyDefined);
        var milliseconds = GetDurationProperty(obj, "milliseconds", fallback.Milliseconds, ref anyDefined);
        var minutes = GetDurationProperty(obj, "minutes", fallback.Minutes, ref anyDefined);
        var months = GetDurationProperty(obj, "months", fallback.Months, ref anyDefined);
        var nanoseconds = GetDurationProperty(obj, "nanoseconds", fallback.Nanoseconds, ref anyDefined);
        var seconds = GetDurationProperty(obj, "seconds", fallback.Seconds, ref anyDefined);
        var weeks = GetDurationProperty(obj, "weeks", fallback.Weeks, ref anyDefined);
        var years = GetDurationProperty(obj, "years", fallback.Years, ref anyDefined);

        return new DurationRecord(years, months, weeks, days, hours, minutes, seconds, milliseconds, microseconds, nanoseconds);
    }

    private double GetDurationProperty(ObjectInstance obj, string name, double fallback, ref bool anyDefined)
    {
        var value = obj.Get(name);
        if (value.IsUndefined())
        {
            return fallback;
        }

        anyDefined = true;
        return ToIntegerIfIntegral(value, name);
    }

    internal JsDuration Construct(DurationRecord duration, JsValue? newTarget = null)
    {
        if (!TemporalHelpers.IsValidDuration(duration))
        {
            Throw.RangeError(_realm, "Invalid duration");
        }

        // OrdinaryCreateFromConstructor for subclassing support
        var proto = newTarget is null
            ? PrototypeObject
            : _realm.Intrinsics.Function.GetPrototypeFromConstructor(newTarget, static intrinsics => intrinsics.TemporalDuration.PrototypeObject);

        return new JsDuration(_engine, proto, duration);
    }
}
