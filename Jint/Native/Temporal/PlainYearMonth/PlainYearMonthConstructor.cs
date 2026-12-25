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
            return ToTemporalYearMonth(item);
        }

        if (item.IsString())
        {
            return ToTemporalYearMonthFromString(item.ToString(), optionsValue);
        }

        // For objects, the fields are read first and then the options
        if (item.IsObject())
        {
            return ToTemporalYearMonthFromFields(item.AsObject(), optionsValue);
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
            ToTemporalYearMonth(one).IsoDate,
            ToTemporalYearMonth(two).IsoDate));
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

        var calendar = TemporalHelpers.ToConstructorCalendar(_engine, _realm, calendarArg);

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
    internal JsPlainYearMonth ToTemporalYearMonth(JsValue item)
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
            return ToTemporalYearMonthFromFields(item.AsObject(), Undefined);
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
        var parts = TemporalHelpers.ParsePlainString(_engine, _realm, item, out var calendar);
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

        return FromDate(date.Value, calendar);
    }

    /// <summary>
    /// The year-month a date is in. Its reference day is the first of the month in the calendar, which can be in the ISO month
    /// before, and that one outside the limits. https://tc39.es/proposal-temporal/#sec-temporal-calendaryearmonthfromfields
    /// </summary>
    internal JsPlainYearMonth FromDate(in IsoDate date, string calendar)
    {
        var isoDate = TemporalHelpers.IsoDateForCalendarFirstOfMonth(calendar, in date, _engine);
        if (!TemporalHelpers.ISOYearMonthWithinLimits(isoDate.Year, isoDate.Month))
        {
            Throw.RangeError(_realm, "Year-month is outside the representable range");
        }

        return Construct(isoDate, calendar);
    }

    /// <summary>
    /// The property bag steps of https://tc39.es/proposal-temporal/#sec-temporal-totemporalyearmonth.
    /// </summary>
    private JsPlainYearMonth ToTemporalYearMonthFromFields(ObjectInstance obj, JsValue options)
    {
        var calendar = TemporalHelpers.ToTemporalCalendarIdentifierWithIsoDefault(_engine, _realm, obj);
        var fields = CalendarFieldsRecord.Read(_engine, _realm, obj, calendar, CalendarFieldNames.YearMonth);
        var overflow = TemporalHelpers.GetOverflowOption(_realm, options);

        return Construct(fields.ToIsoYearMonth(_engine, _realm, calendar, overflow), calendar);
    }
}
