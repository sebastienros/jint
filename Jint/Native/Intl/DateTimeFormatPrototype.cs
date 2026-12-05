using System.Numerics;
using System.Text;
using Jint.Native.Date;
using Jint.Native.Object;
using Jint.Native.Temporal;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;

namespace Jint.Native.Intl;

/// <summary>
/// https://tc39.es/ecma402/#sec-properties-of-intl-datetimeformat-prototype-object
/// </summary>
[JsObject(UseShape = true)]
internal sealed partial class DateTimeFormatPrototype : Prototype
{
    [JsProperty(Name = "constructor", Flags = PropertyFlag.NonEnumerable)]
    private readonly DateTimeFormatConstructor _constructor;

    [JsSymbol("ToStringTag", Flags = PropertyFlag.Configurable)] private static readonly JsString DateTimeFormatToStringTag = new("Intl.DateTimeFormat");

    public DateTimeFormatPrototype(Engine engine,
        Realm realm,
        DateTimeFormatConstructor constructor,
        ObjectPrototype objectPrototype) : base(engine, realm)
    {
        _prototype = objectPrototype;
        _constructor = constructor;
    }

    protected override void Initialize()
    {
        CreateProperties_Generated();
        CreateSymbols_Generated();
    }

    private JsDateTimeFormat ValidateDateTimeFormat(JsValue thisObject)
    {
        if (thisObject is JsDateTimeFormat dateTimeFormat)
        {
            return dateTimeFormat;
        }

        // UnwrapDateTimeFormat: a legacy-constructed wrapper keeps the real formatter under the
        // per-realm %Intl%.[[FallbackSymbol]] property.
        var unwrapped = IntlUtilities.UnwrapLegacyConstructor(_realm, _realm.Intrinsics.DateTimeFormat, thisObject);
        if (unwrapped is JsDateTimeFormat unwrappedDateTimeFormat)
        {
            return unwrappedDateTimeFormat;
        }

        Throw.TypeError(_realm, "Value is not an Intl.DateTimeFormat");
        return null!; // Never reached
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-intl.datetimeformat.prototype.format
    /// </summary>
    [JsAccessor("format")]
    private ClrFunction GetFormat(JsValue thisObject)
    {
        var dateTimeFormat = ValidateDateTimeFormat(thisObject);

        // [[BoundFormat]] is created once, by the first read, and every later read answers it.
        return dateTimeFormat.BoundFormat ??= CreateBoundFormat(dateTimeFormat);
    }

    /// <summary>
    /// The bound format function of the getter, https://tc39.es/ecma402/#sec-intl.datetimeformat.prototype.format: anonymous, length 1,
    /// created in the realm of the getter that made it.
    /// </summary>
    private ClrFunction CreateBoundFormat(JsDateTimeFormat dateTimeFormat)
    {
        return new ClrFunction(Engine, _realm, "", (_, args) =>
        {
            var dateValue = args.At(0);
            var formattable = ToDateTimeFormattable(dateValue);

            if (IsTemporalObject(formattable))
            {
                var temporalDtf = GetTemporalFormatDtf(dateTimeFormat, formattable);
                var dateTime = ConvertTemporalToDateTime(formattable, out var originalYear);
                var isPlain = formattable is not JsInstant;
                return temporalDtf.Format(dateTime, originalYear, isPlain: isPlain);
            }
            else
            {
                var dateTime = HandleDateTimeNonTemporal(dateTimeFormat, formattable, out var originalYear);
                return dateTimeFormat.Format(dateTime, originalYear);
            }
        }, 1, PropertyFlag.Configurable);
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-Intl.DateTimeFormat.prototype.formatToParts
    /// </summary>
    [JsFunction]
    private JsArray FormatToParts(JsValue thisObject, JsValue dateValue)
    {
        var dateTimeFormat = ValidateDateTimeFormat(thisObject);
        var formattable = ToDateTimeFormattable(dateValue);

        List<JsDateTimeFormat.DateTimePart> parts;
        if (IsTemporalObject(formattable))
        {
            var temporalDtf = GetTemporalFormatDtf(dateTimeFormat, formattable);
            var dateTime = ConvertTemporalToDateTime(formattable, out var originalYear);
            var isPlain = formattable is not JsInstant;
            parts = temporalDtf.FormatToParts(dateTime, originalYear, isPlain: isPlain);
        }
        else
        {
            var dateTime = HandleDateTimeNonTemporal(dateTimeFormat, formattable, out var originalYear);
            parts = dateTimeFormat.FormatToParts(dateTime, originalYear);
        }
        var result = new JsArray(Engine, (uint) parts.Count);

        for (var i = 0; i < parts.Count; i++)
        {
            var partObj = OrdinaryObjectCreate(Engine, Engine.Realm.Intrinsics.Object.PrototypeObject);
            partObj.Set("type", parts[i].Type);
            partObj.Set("value", parts[i].Value);
            result.SetIndexValue((uint) i, partObj, updateLength: true);
        }

        return result;
    }

    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-todatetimeformattable
    /// Returns the Temporal object as-is if it is a Temporal object, otherwise converts to Number.
    /// </summary>
    private static JsValue ToDateTimeFormattable(JsValue value)
    {
        if (value.IsUndefined())
        {
            return value;
        }

        if (IsTemporalObject(value))
        {
            return value;
        }

        if (value is JsDate)
        {
            return value;
        }

        return JsNumber.Create(TypeConverter.ToNumber(value));
    }

    /// <summary>
    /// Returns true if the value is any Temporal type.
    /// </summary>
    private static bool IsTemporalObject(JsValue value)
    {
        return value is JsPlainDate or JsPlainDateTime or JsPlainTime
            or JsPlainYearMonth or JsPlainMonthDay
            or JsInstant or JsZonedDateTime or JsDuration;
    }

    /// <summary>
    /// Validates that range arguments are of the same Temporal type.
    /// Per spec: If IsTemporalObject(x) or IsTemporalObject(y), then SameTemporalType(x, y) must be true.
    /// </summary>
    private void ValidateTemporalRangeTypes(JsValue x, JsValue y)
    {
        var xIsTemporal = IsTemporalObject(x);
        var yIsTemporal = IsTemporalObject(y);

        if (!xIsTemporal && !yIsTemporal)
        {
            return;
        }

        // One is temporal and the other isn't, or they are different types
        if (!xIsTemporal || !yIsTemporal || x.GetType() != y.GetType())
        {
            Throw.TypeError(_realm, "Both arguments must be the same Temporal type");
        }
    }

    /// <summary>
    /// Validates that two Temporal objects with calendars use the same calendar.
    /// Per spec: formatRange throws RangeError if calendars differ.
    /// </summary>
    private void ValidateTemporalCalendarsMatch(JsValue x, JsValue y)
    {
        var calX = GetTemporalCalendarId(x);
        var calY = GetTemporalCalendarId(y);
        if (calX is not null && calY is not null && !string.Equals(calX, calY, StringComparison.Ordinal))
        {
            Throw.RangeError(_realm, "Cannot format a range with Temporal objects using different calendars");
        }
    }

    private static string? GetTemporalCalendarId(JsValue value) => value switch
    {
        JsPlainDate pd => pd.Calendar,
        JsPlainDateTime pdt => pdt.Calendar,
        JsPlainYearMonth ym => ym.Calendar,
        JsPlainMonthDay md => md.Calendar,
        JsZonedDateTime zdt => zdt.Calendar,
        _ => null
    };

    /// <summary>
    /// Handles a non-temporal formattable value (Date, Number, undefined).
    /// </summary>
    private DateTime HandleDateTimeNonTemporal(JsDateTimeFormat dateTimeFormat, JsValue formattable, out int? originalYear)
    {
        originalYear = null;
        return ToDateTimeWithOriginalYear(formattable, out originalYear);
    }

    /// <summary>
    /// Per spec HandleDateTimeValue + GetDateTimeFormat: computes the per-type format DTF
    /// for a Temporal object. Each Temporal type uses a specific format record with its own
    /// required/defaults, which may differ from the main DateTimeFormat record.
    /// </summary>
    private JsDateTimeFormat GetTemporalFormatDtf(JsDateTimeFormat dtf, JsValue temporal)
    {
        if (temporal is JsZonedDateTime)
        {
            Throw.TypeError(_realm, "Temporal.ZonedDateTime is not supported in DateTimeFormat.format(). Use toLocaleString() instead.");
            return null!;
        }

        // Plain types should not show timeZoneName
        var isPlain = temporal is not JsInstant;

        // Determine per-type required and defaults
        DateTimeRequired required;
        DateTimeDefaults defaults;
        switch (temporal)
        {
            case JsPlainDate:
                required = DateTimeRequired.Date;
                defaults = DateTimeDefaults.Date;
                break;
            case JsPlainDateTime:
                required = DateTimeRequired.Any;
                defaults = DateTimeDefaults.All;
                break;
            case JsPlainTime:
                required = DateTimeRequired.Time;
                defaults = DateTimeDefaults.Time;
                break;
            case JsPlainYearMonth:
                required = DateTimeRequired.YearMonth;
                defaults = DateTimeDefaults.YearMonth;
                break;
            case JsPlainMonthDay:
                required = DateTimeRequired.MonthDay;
                defaults = DateTimeDefaults.MonthDay;
                break;
            case JsInstant:
                required = DateTimeRequired.Any;
                defaults = DateTimeDefaults.All;
                break;
            default:
                Throw.TypeError(_realm, $"Unsupported Temporal type: {temporal.GetType().Name}");
                return null!;
        }

        // If the DTF uses dateStyle/timeStyle, validate restrictions and adjust for temporal type
        if (dtf.DateStyle != null || dtf.TimeStyle != null)
        {
            if ((required is DateTimeRequired.Date or DateTimeRequired.YearMonth or DateTimeRequired.MonthDay) && dtf.TimeStyle != null && dtf.DateStyle == null)
            {
                Throw.TypeError(_realm, "Cannot format a date-only Temporal type with timeStyle and no dateStyle");
            }
            if (required == DateTimeRequired.Time && dtf.DateStyle != null && dtf.TimeStyle == null)
            {
                Throw.TypeError(_realm, "Cannot format a time-only Temporal type with dateStyle and no timeStyle");
            }

            // For date-only types: strip timeStyle; for time-only types: strip dateStyle
            var effectiveDateStyle = dtf.DateStyle;
            var effectiveTimeStyle = dtf.TimeStyle;
            if (required is DateTimeRequired.Date or DateTimeRequired.YearMonth or DateTimeRequired.MonthDay)
            {
                effectiveTimeStyle = null;
            }
            else if (required == DateTimeRequired.Time)
            {
                effectiveDateStyle = null;
            }

            // https://tc39.es/proposal-temporal/#sec-adjustdatetimestyleformat - a year-month and a month-day
            // are written with the format the matcher chooses for the fields of the dateStyle's format they have.
            // The adjustment is the formatter's (JsDateTimeFormat.GetStylePattern), so that both lanes into it -
            // this one and toLocaleString - write the same pattern.
            var dateStyleFields = required switch
            {
                DateTimeRequired.YearMonth => DateStyleFields.YearMonth,
                DateTimeRequired.MonthDay => DateStyleFields.MonthDay,
                _ => DateStyleFields.All,
            };

            // Return modified DTF if styles were stripped or fields narrowed, otherwise return as-is
            if (dateStyleFields != DateStyleFields.All
                || !string.Equals(effectiveDateStyle, dtf.DateStyle, StringComparison.Ordinal)
                || !string.Equals(effectiveTimeStyle, dtf.TimeStyle, StringComparison.Ordinal))
            {
                return new JsDateTimeFormat(
                    _engine, dtf._prototype!, dtf.Locale, dtf.Calendar, dtf.ResolvedNumberingSystem,
                    dtf.TimeZone, dtf.HourCycle, effectiveDateStyle, effectiveTimeStyle,
                    dtf.Weekday, dtf.Era, dtf.Year, dtf.Month, dtf.Day, dtf.DayPeriod,
                    dtf.Hour, dtf.Minute, dtf.Second, dtf.FractionalSecondDigits,
                    dtf.TimeZoneName, dtf.HasExplicitFormatComponents,
                    dtf.DateTimeFormatInfo, dtf.CultureInfo, dateStyleFields);
            }
            return dtf;
        }

        // Create per-type format DTF by filtering components relevant to the temporal type.
        // This implements GetDateTimeFormat with inherit=~relevant~.
        return CreatePerTypeFormatDtfFiltered(dtf, required, defaults, isPlain);
    }

    /// <summary>
    /// Creates a per-type format DTF by filtering components relevant to the temporal type.
    /// Implements GetDateTimeFormat with inherit=~relevant~.
    /// When HasExplicitFormatComponents is true: filter to relevant components, throw if no overlap.
    /// When HasExplicitFormatComponents is false: apply per-type defaults (e.g., era-only case).
    /// </summary>
    private JsDateTimeFormat CreatePerTypeFormatDtfFiltered(JsDateTimeFormat dtf, DateTimeRequired required, DateTimeDefaults defaults, bool isPlain = false)
    {
        // Plain types should not show timeZoneName (only Instant has timezone)

        // Copy era if required includes date-like components
        var era = (required is DateTimeRequired.Date or DateTimeRequired.YearMonth or DateTimeRequired.Any)
            ? dtf.Era : null;

        if (!dtf.HasExplicitFormatComponents)
        {
            // No explicit component options from user (e.g., only era, or nothing).
            // Apply per-type defaults - ignore construction defaults on the DTF.
            string? year = null, month = null, day = null;
            string? hour = null, minute = null, second = null;
            string? timeZoneName = null;

            switch (defaults)
            {
                case DateTimeDefaults.Date:
                    year = "numeric"; month = "numeric"; day = "numeric";
                    break;
                case DateTimeDefaults.Time:
                    hour = "numeric"; minute = "numeric"; second = "numeric";
                    break;
                case DateTimeDefaults.YearMonth:
                    year = "numeric"; month = "numeric";
                    break;
                case DateTimeDefaults.MonthDay:
                    month = "numeric"; day = "numeric";
                    break;
                case DateTimeDefaults.ZonedDateTime:
                case DateTimeDefaults.All:
                    year = "numeric"; month = "numeric"; day = "numeric";
                    hour = "numeric"; minute = "numeric"; second = "numeric";
                    if (defaults == DateTimeDefaults.ZonedDateTime && !isPlain)
                        timeZoneName = "short";
                    break;
            }

            return new JsDateTimeFormat(
                _engine, dtf._prototype!, dtf.Locale, dtf.Calendar, dtf.ResolvedNumberingSystem,
                dtf.TimeZone, dtf.HourCycle, null, null,
                null, era, year, month, day, null, hour, minute, second, null,
                timeZoneName, false, dtf.DateTimeFormatInfo, dtf.CultureInfo);
        }

        // User specified explicit component options - filter to relevant components
        string? fWeekday = null, fYear = null, fMonth = null, fDay = null;
        string? fDayPeriod = null, fHour = null, fMinute = null, fSecond = null;
        int? fFractionalSecondDigits = null;
        string? fTimeZoneName = isPlain ? null : dtf.TimeZoneName;

        bool anyPresent = false;

        switch (required)
        {
            case DateTimeRequired.Date:
                fWeekday = dtf.Weekday; fYear = dtf.Year; fMonth = dtf.Month; fDay = dtf.Day;
                anyPresent = fWeekday != null || fYear != null || fMonth != null || fDay != null;
                break;
            case DateTimeRequired.Time:
                fDayPeriod = dtf.DayPeriod; fHour = dtf.Hour; fMinute = dtf.Minute; fSecond = dtf.Second;
                fFractionalSecondDigits = dtf.FractionalSecondDigits;
                anyPresent = fDayPeriod != null || fHour != null || fMinute != null || fSecond != null || fFractionalSecondDigits != null;
                break;
            case DateTimeRequired.YearMonth:
                fYear = dtf.Year; fMonth = dtf.Month;
                anyPresent = fYear != null || fMonth != null;
                break;
            case DateTimeRequired.MonthDay:
                fMonth = dtf.Month; fDay = dtf.Day;
                anyPresent = fMonth != null || fDay != null;
                break;
            case DateTimeRequired.Any:
                fWeekday = dtf.Weekday; fYear = dtf.Year; fMonth = dtf.Month; fDay = dtf.Day;
                fDayPeriod = dtf.DayPeriod; fHour = dtf.Hour; fMinute = dtf.Minute; fSecond = dtf.Second;
                fFractionalSecondDigits = dtf.FractionalSecondDigits;
                anyPresent = fWeekday != null || fYear != null || fMonth != null || fDay != null ||
                    fDayPeriod != null || fHour != null || fMinute != null || fSecond != null || fFractionalSecondDigits != null;
                break;
        }

        if (!anyPresent)
        {
            // User explicitly set component options that don't overlap with this temporal type
            Throw.TypeError(_realm, "DateTimeFormat options are incompatible with this Temporal type");
            return null!;
        }

        return new JsDateTimeFormat(
            _engine, dtf._prototype!, dtf.Locale, dtf.Calendar, dtf.ResolvedNumberingSystem,
            dtf.TimeZone, dtf.HourCycle, null, null,
            fWeekday, era, fYear, fMonth, fDay, fDayPeriod, fHour, fMinute, fSecond, fFractionalSecondDigits,
            fTimeZoneName, true, dtf.DateTimeFormatInfo, dtf.CultureInfo);
    }

    /// <summary>
    /// Converts a Temporal object to a .NET DateTime for formatting.
    /// When the year is outside .NET's 1-9999 range, a representative year is used
    /// that preserves leap year status and day-of-week, and the original year is returned.
    /// </summary>
    private static DateTime ConvertTemporalToDateTime(JsValue temporal, out int? originalYear)
    {
        originalYear = null;

        return temporal switch
        {
            JsPlainDate pd => CreateDateTimeSafe(pd.IsoDate.Year, pd.IsoDate.Month, pd.IsoDate.Day, 12, 0, 0, 0, out originalYear),
            JsPlainDateTime pdt => CreateDateTimeSafe(pdt.IsoDateTime.Date.Year, pdt.IsoDateTime.Date.Month, pdt.IsoDateTime.Date.Day,
                pdt.IsoDateTime.Time.Hour, pdt.IsoDateTime.Time.Minute, pdt.IsoDateTime.Time.Second,
                pdt.IsoDateTime.Time.Millisecond, out originalYear),
            JsPlainTime pt => new DateTime(1970, 1, 1, pt.IsoTime.Hour, pt.IsoTime.Minute, pt.IsoTime.Second,
                pt.IsoTime.Millisecond, DateTimeKind.Unspecified),
            JsPlainYearMonth ym => CreateDateTimeSafe(ym.IsoDate.Year, ym.IsoDate.Month, ym.IsoDate.Day, 12, 0, 0, 0, out originalYear),
            JsPlainMonthDay md => new DateTime(md.IsoDate.Year, md.IsoDate.Month, md.IsoDate.Day, 12, 0, 0, DateTimeKind.Unspecified),
            JsInstant inst => EpochNanosecondsToDateTime(inst.EpochNanoseconds),
            _ => DateTime.Now
        };
    }

    /// <summary>
    /// Creates a <see cref="DateTime"/>, substituting a representative year when the real one is
    /// outside .NET's 1-9999 range and reporting the real one through <paramref name="originalYear"/>
    /// for the formatter to print over it.
    ///
    /// The representative is congruent to the real year modulo 400, the length of the Gregorian cycle,
    /// so leap status, weekday and every day-of-year alignment carry over untouched — the proleptic
    /// Gregorian leap rule reads nothing but the year mod 400, for negative years as much as positive
    /// ones, and 400 years is a whole number of weeks (146097 days = 20871 weeks). Everything except
    /// the year itself is therefore already right on the substitute, which is what lets a single
    /// per-field override carry the whole date.
    ///
    /// The representative is taken from 401-800 rather than 1-400 for one reason: what the formatter
    /// does next is convert this value into the resolved time zone, and <see cref="TimeZoneInfo"/>
    /// saturates at <see cref="DateTime.MinValue"/>/<see cref="DateTime.MaxValue"/> rather than
    /// wrapping, so a representative sitting on the first day of year 1 would lose its time and its day
    /// to the clamp for any zone behind UTC.
    /// </summary>
    private static DateTime CreateDateTimeSafe(int year, int month, int day, int hour, int minute, int second, int millisecond, out int? originalYear)
    {
        originalYear = null;
        if (year >= 1 && year <= 9999)
        {
            return new DateTime(year, month, day, hour, minute, second, millisecond, DateTimeKind.Unspecified);
        }

        originalYear = year;
        var repYear = ((year - 1) % 400 + 400) % 400 + 401;

        // 29 February exists in the representative year exactly when it exists in the real one, by the
        // congruence above. The guard stays as an assertion of that rather than as a fix-up: if it ever
        // fires, the representative has stopped being congruent and the weekday is wrong too.
        if (month == 2 && day == 29 && !DateTime.IsLeapYear(repYear))
        {
            day = 28;
        }

        return new DateTime(repYear, month, day, hour, minute, second, millisecond, DateTimeKind.Unspecified);
    }

    /// <summary>
    /// The UTC instant a time value names, as a <see cref="DateTime"/> the platform can hold: the real
    /// one when the year fits, and otherwise the representative <see cref="CreateDateTimeSafe"/> builds
    /// with the real year handed back through <paramref name="originalYear"/>.
    ///
    /// Deliberately unconverted and <see cref="DateTimeKind.Utc"/>: the formatter's own timezone step
    /// converts it into the resolved zone, which is the only place that knows what
    /// <c>options.timeZone</c> resolved to, and it converts an out-of-range value on exactly the terms
    /// it converts an in-range one.
    /// </summary>
    internal static DateTime FromTimeValueUtc(DatePresentation timeValue, out int? originalYear)
    {
        var fields = DatePrototype.FieldsFromTimeValue(timeValue);
        var dateTime = CreateDateTimeSafe(fields.Year, fields.Month, fields.Day,
            fields.Hour, fields.Minute, fields.Second, fields.Millisecond, out originalYear);
        return DateTime.SpecifyKind(dateTime, DateTimeKind.Utc);
    }

    /// <summary>
    /// Handles a formattable value for formatRange/formatRangeToParts.
    /// </summary>
    private DateTime HandleDateTimeTemporalOrOtherForRange(JsDateTimeFormat dateTimeFormat, JsValue formattable, out int? originalYear)
    {
        originalYear = null;

        if (formattable is JsZonedDateTime)
        {
            Throw.TypeError(_realm, "Temporal.ZonedDateTime is not supported in DateTimeFormat.formatRange().");
            return default;
        }

        if (formattable is JsPlainDate plainDate)
        {
            ValidateTemporalStyleRestrictions(dateTimeFormat, isDateOnly: true);
            return IsoDateToDateTime(plainDate.IsoDate, out originalYear);
        }

        if (formattable is JsPlainDateTime plainDateTime)
        {
            return IsoDateTimeToDateTime(plainDateTime.IsoDateTime, out originalYear);
        }

        if (formattable is JsPlainTime plainTime)
        {
            ValidateTemporalStyleRestrictions(dateTimeFormat, isTimeOnly: true);
            return IsoTimeToDateTime(plainTime.IsoTime);
        }

        if (formattable is JsPlainYearMonth yearMonth)
        {
            ValidateTemporalStyleRestrictions(dateTimeFormat, isDateOnly: true);
            return IsoDateToDateTime(yearMonth.IsoDate, out originalYear);
        }

        if (formattable is JsPlainMonthDay monthDay)
        {
            ValidateTemporalStyleRestrictions(dateTimeFormat, isDateOnly: true);
            return IsoDateToDateTime(monthDay.IsoDate, out originalYear);
        }

        if (formattable is JsInstant instant)
        {
            return EpochNanosecondsToDateTime(instant.EpochNanoseconds);
        }

        // A time value outside DateTime's range keeps its real year, as format() does.
        return ToDateTimeWithOriginalYear(formattable, out originalYear);
    }

    /// <summary>
    /// Validates style restrictions for Temporal "date-only" and "time-only" types.
    /// PlainDate/PlainYearMonth/PlainMonthDay: timeStyle without dateStyle → TypeError
    /// PlainTime: dateStyle without timeStyle → TypeError
    /// When both styles present: the "wrong" one is simply ignored by the formatting.
    /// </summary>
    private void ValidateTemporalStyleRestrictions(JsDateTimeFormat dateTimeFormat, bool isDateOnly = false, bool isTimeOnly = false)
    {
        if (isDateOnly && dateTimeFormat.TimeStyle != null && dateTimeFormat.DateStyle == null)
        {
            Throw.TypeError(_realm, "Cannot format a date-only Temporal type with timeStyle and no dateStyle");
        }

        if (isTimeOnly && dateTimeFormat.DateStyle != null && dateTimeFormat.TimeStyle == null)
        {
            Throw.TypeError(_realm, "Cannot format a time-only Temporal type with dateStyle and no timeStyle");
        }
    }

    /// <summary>
    /// Converts an IsoDate to DateTime (time set to noon for formatting).
    /// Uses representative year for out-of-range years.
    /// </summary>
    private static DateTime IsoDateToDateTime(IsoDate isoDate, out int? originalYear)
    {
        return CreateDateTimeSafe(isoDate.Year, isoDate.Month, isoDate.Day, 0, 0, 0, 0, out originalYear);
    }

    /// <summary>
    /// Converts an IsoDateTime to DateTime.
    /// Uses representative year for out-of-range years.
    /// </summary>
    private static DateTime IsoDateTimeToDateTime(IsoDateTime isoDateTime, out int? originalYear)
    {
        var date = isoDateTime.Date;
        var time = isoDateTime.Time;
        return CreateDateTimeSafe(date.Year, date.Month, date.Day,
            time.Hour, time.Minute, time.Second,
            time.Millisecond, out originalYear);
    }

    /// <summary>
    /// Converts an IsoTime to DateTime using reference date 1970-01-01.
    /// </summary>
    private static DateTime IsoTimeToDateTime(IsoTime time)
    {
        return new DateTime(1970, 1, 1, time.Hour, time.Minute, time.Second,
            time.Millisecond, DateTimeKind.Unspecified);
    }

    /// <summary>
    /// Converts epoch nanoseconds (BigInteger) to DateTime in UTC.
    /// </summary>
    private static DateTime EpochNanosecondsToDateTime(BigInteger epochNanoseconds)
    {
        const long nsPerTick = 100; // 1 tick = 100 nanoseconds

        // Convert to ticks since Unix epoch
        var ticks = (long) (epochNanoseconds / nsPerTick);

        // Unix epoch in ticks
        var unixEpochTicks = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;
        var totalTicks = unixEpochTicks + ticks;

        // Clamp to valid DateTime range
        if (totalTicks < DateTime.MinValue.Ticks)
        {
            return DateTime.MinValue;
        }

        if (totalTicks > DateTime.MaxValue.Ticks)
        {
            return DateTime.MaxValue;
        }

        return new DateTime(totalTicks, DateTimeKind.Utc);
    }

    /// <summary>
    /// Converts a JavaScript value to a <see cref="DateTime"/> the formatter can work on, reporting the
    /// real JavaScript year through <paramref name="originalYear"/> when it is one no
    /// <see cref="DateTime"/> can hold.
    ///
    /// An out-of-range value used to be clamped to <see cref="DateTime.MinValue"/>/
    /// <see cref="DateTime.MaxValue"/> with only the year carried out beside it, so month, day and every
    /// time field came from the clamp: the maximum time value formatted as December 31 rather than
    /// September 13. It is decomposed instead, onto a representative year that keeps all of them —
    /// see <see cref="FromTimeValueUtc"/>.
    /// </summary>
    private DateTime ToDateTimeWithOriginalYear(JsValue value, out int? originalYear)
    {
        if (value.IsUndefined())
        {
            originalYear = null;
            return DateTime.Now;
        }

        if (value is JsDate jsDate)
        {
            // ToDateTimeFormattable keeps a Date object as itself where the spec converts it to a
            // Number, so HandleDateTimeValue's "If x is not a finite Number, throw a RangeError" has to
            // be made here as well. It reached the Number branch below and nothing else, which was
            // invisible only because the year the clamp produced for a NaN time value was garbage
            // either way; decomposing the time value would have answered 1/1/1970 instead.
            if (double.IsNaN(jsDate.DateValue))
            {
                Throw.RangeError(_realm, "Invalid time value");
            }

            if (!jsDate.DateTimeRangeValid)
            {
                return FromTimeValueUtc(jsDate.DateValue, out originalYear);
            }

            // ECMA-402 requires formatting in local time unless a specific timezone is provided
            var dateTime = jsDate.ToDateTime();
            if (dateTime.Kind == DateTimeKind.Utc || dateTime.Kind == DateTimeKind.Unspecified)
            {
                dateTime = dateTime.ToLocalTime();
            }
            originalYear = null;
            return dateTime;
        }

        var timeValue = TypeConverter.ToNumber(value);
        DatePresentation presentation = timeValue;
        presentation = presentation.TimeClip();

        if (presentation.IsNaN)
        {
            Throw.RangeError(_realm, "Invalid time value");
        }

        if (!presentation.DateTimeRangeValid)
        {
            return FromTimeValueUtc(presentation, out originalYear);
        }

        originalYear = null;
        return presentation.ToDateTime().ToLocalTime();
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-intl.datetimeformat.prototype.resolvedoptions
    /// </summary>
    [JsFunction]
    private JsObject ResolvedOptions(JsValue thisObject)
    {
        var dateTimeFormat = ValidateDateTimeFormat(thisObject);

        var result = OrdinaryObjectCreate(Engine, Engine.Realm.Intrinsics.Object.PrototypeObject);

        // Use CreateDataPropertyOrThrow to avoid prototype chain setters
        result.CreateDataPropertyOrThrow("locale", dateTimeFormat.Locale);

        result.CreateDataPropertyOrThrow("calendar", dateTimeFormat.Calendar ?? "gregory");

        result.CreateDataPropertyOrThrow("numberingSystem", dateTimeFormat.NumberingSystem);

        // timeZone is always present - use local timezone if not specified
        // Convert Windows timezone IDs to IANA format per ECMA-402
        string timeZoneId;
        if (dateTimeFormat.TimeZone != null)
        {
            // User explicitly specified timezone - preserve as-is
            timeZoneId = dateTimeFormat.TimeZone;
        }
        else
        {
            // Default timezone from system - canonicalize Etc/UTC variants to UTC
            timeZoneId = TimeZoneInfo.Local.Id;
            // On Linux, TimeZoneInfo.Local.Id often returns "Etc/UTC" which should be
            // canonicalized to "UTC" for default timezone (but preserved if user-specified)
            if (string.Equals(timeZoneId, "Etc/UTC", StringComparison.Ordinal) ||
                string.Equals(timeZoneId, "Etc/UCT", StringComparison.Ordinal) ||
                string.Equals(timeZoneId, "Etc/Universal", StringComparison.Ordinal) ||
                string.Equals(timeZoneId, "Etc/Zulu", StringComparison.Ordinal))
            {
                timeZoneId = "UTC";
            }
        }
        result.CreateDataPropertyOrThrow("timeZone", ToIanaTimeZoneId(timeZoneId));

        // https://tc39.es/ecma402/#sec-intl.datetimeformat.prototype.resolvedoptions reads a component bag's fields off
        // dtf.[[DateTimeFormat]], the format record the matcher chose, not off the options that asked for it: an
        // en-GB { month: "numeric", day: "numeric" } resolves to "dd/MM" and reports "2-digit" for both, a Japanese
        // { month: "long" } resolves to "M月" and reports "numeric". A Chinese or Dangi date is not written through a
        // pattern, and reports what it was asked for.
        var record = dateTimeFormat.UsesComponentPattern ? dateTimeFormat.GetComponentPattern() : null;
        var weekday = record is null ? dateTimeFormat.Weekday : record.Weekday;
        var era = record is null ? dateTimeFormat.Era : record.Era;
        var year = record is null ? dateTimeFormat.Year : record.Year;
        var month = record is null ? dateTimeFormat.Month : record.Month;
        var day = record is null ? dateTimeFormat.Day : record.Day;
        var dayPeriod = record is null ? dateTimeFormat.DayPeriod : record.DayPeriod;
        var hour = record is null ? dateTimeFormat.Hour : record.Hour;
        var minute = record is null ? dateTimeFormat.Minute : record.Minute;
        var second = record is null ? dateTimeFormat.Second : record.Second;
        var fractionalSecondDigits = record is null ? dateTimeFormat.FractionalSecondDigits : record.FractionalSecondDigits;
        var timeZoneName = record is null ? dateTimeFormat.TimeZoneName : record.TimeZoneName;

        // hourCycle and hour12 should be returned if hour is present OR if timeStyle is set
        // Per ECMA-402, timeStyle implies hour formatting
        if (hour != null || dateTimeFormat.TimeStyle != null)
        {
            // The cycle the formatter writes with: an option's or keyword's, or the locale's own
            var hourCycle = dateTimeFormat.ResolvedHourCycle;
            result.CreateDataPropertyOrThrow("hourCycle", hourCycle);
            result.CreateDataPropertyOrThrow("hour12", string.Equals(hourCycle, "h11", StringComparison.Ordinal) ||
                                 string.Equals(hourCycle, "h12", StringComparison.Ordinal));
        }

        if (dateTimeFormat.DateStyle != null)
        {
            result.CreateDataPropertyOrThrow("dateStyle", dateTimeFormat.DateStyle);
        }

        if (dateTimeFormat.TimeStyle != null)
        {
            result.CreateDataPropertyOrThrow("timeStyle", dateTimeFormat.TimeStyle);
        }

        // Component options
        if (weekday != null)
        {
            result.CreateDataPropertyOrThrow("weekday", weekday);
        }

        if (era != null)
        {
            result.CreateDataPropertyOrThrow("era", era);
        }

        if (year != null)
        {
            result.CreateDataPropertyOrThrow("year", year);
        }

        if (month != null)
        {
            result.CreateDataPropertyOrThrow("month", month);
        }

        if (day != null)
        {
            result.CreateDataPropertyOrThrow("day", day);
        }

        // dayPeriod comes after day and before hour per ECMA-402 spec order
        if (dayPeriod != null)
        {
            result.CreateDataPropertyOrThrow("dayPeriod", dayPeriod);
        }

        if (hour != null)
        {
            result.CreateDataPropertyOrThrow("hour", hour);
        }

        if (minute != null)
        {
            result.CreateDataPropertyOrThrow("minute", minute);
        }

        if (second != null)
        {
            result.CreateDataPropertyOrThrow("second", second);
        }

        if (fractionalSecondDigits.HasValue)
        {
            result.CreateDataPropertyOrThrow("fractionalSecondDigits", fractionalSecondDigits.Value);
        }

        if (timeZoneName != null)
        {
            result.CreateDataPropertyOrThrow("timeZoneName", timeZoneName);
        }

        return result;
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-intl.datetimeformat.prototype.formatRange
    /// </summary>
    [JsFunction]
    private JsValue FormatRange(JsValue thisObject, JsValue startDate, JsValue endDate)
    {
        var dateTimeFormat = ValidateDateTimeFormat(thisObject);

        // Validate arguments
        if (startDate.IsUndefined() || endDate.IsUndefined())
        {
            Throw.TypeError(_realm, "startDate and endDate are required");
        }

        // Per spec: ToDateTimeFormattable on both before checking kinds
        var x = ToDateTimeFormattable(startDate);
        var y = ToDateTimeFormattable(endDate);

        // Check SameTemporalType
        ValidateTemporalRangeTypes(x, y);

        // Check calendars match for Temporal objects
        ValidateTemporalCalendarsMatch(x, y);

        var start = HandleDateTimeTemporalOrOtherForRange(dateTimeFormat, x, out var startOrigYear);
        var end = HandleDateTimeTemporalOrOtherForRange(dateTimeFormat, y, out var endOrigYear);

        // For Temporal objects, use per-type DTF and isPlain flag
        var isTemporalInput = IsTemporalObject(x);
        var isPlain = isTemporalInput && x is not JsInstant;
        var effectiveDtf = isTemporalInput ? GetTemporalFormatDtf(dateTimeFormat, x) : dateTimeFormat;

        // A component bag and a dateStyle/timeStyle are written through their range patterns
        // (https://tc39.es/ecma402/#sec-formatdatetimerange is the concatenation of
        // https://tc39.es/ecma402/#sec-partitiondatetimerangepattern's parts). The Chinese and Dangi calendars keep the
        // lane below, which joins two dates with CLDR's fallback separator, U+2009 EN DASH U+2009, as the other lane does.
        if (effectiveDtf.UsesIntervalFormat)
        {
            var rangeParts = effectiveDtf.FormatRangeToParts(start, startOrigYear, end, endOrigYear, isPlain);
            var builder = new ValueStringBuilder(stackalloc char[64]);
            foreach (var part in rangeParts)
            {
                builder.Append(part.Value);
            }

            return builder.ToString();
        }

        // Format both dates
        var startFormatted = effectiveDtf.Format(start, startOrigYear, isPlain: isPlain);
        var endFormatted = effectiveDtf.Format(end, endOrigYear, isPlain: isPlain);

        // If the dates are the same when formatted, return just one
        if (string.Equals(startFormatted, endFormatted, StringComparison.Ordinal))
        {
            return startFormatted;
        }

        // Get parts to determine shared prefix/suffix for collapsing
        var startParts = effectiveDtf.FormatToParts(start, startOrigYear, isPlain: isPlain);
        var endParts = effectiveDtf.FormatToParts(end, endOrigYear, isPlain: isPlain);

        var sharedPrefixEnd = FindNaturalBoundaryPrefix(startParts, endParts);
        var sharedSuffixLen = FindNaturalBoundarySuffix(startParts, endParts, sharedPrefixEnd);

        if (sharedPrefixEnd > 0 || sharedSuffixLen > 0)
        {
            var result = new System.Text.StringBuilder();
            var startUniqueEnd = startParts.Count - sharedSuffixLen;
            var endUniqueEnd = endParts.Count - sharedSuffixLen;

            // Shared prefix
            for (var i = 0; i < sharedPrefixEnd; i++)
            {
                result.Append(startParts[i].Value);
            }

            // Start range unique part
            for (var i = sharedPrefixEnd; i < startUniqueEnd; i++)
            {
                result.Append(startParts[i].Value);
            }

            result.Append("\u2009\u2013\u2009");

            // End range unique part
            for (var i = sharedPrefixEnd; i < endUniqueEnd; i++)
            {
                result.Append(endParts[i].Value);
            }

            // Shared suffix
            for (var i = startUniqueEnd; i < startParts.Count; i++)
            {
                result.Append(startParts[i].Value);
            }

            return result.ToString();
        }

        // Return a range string without collapsing
        return $"{startFormatted}\u2009\u2013\u2009{endFormatted}";
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-Intl.DateTimeFormat.prototype.formatRangeToParts
    /// </summary>
    [JsFunction]
    private JsArray FormatRangeToParts(JsValue thisObject, JsValue startDate, JsValue endDate)
    {
        var dateTimeFormat = ValidateDateTimeFormat(thisObject);

        // Validate arguments
        if (startDate.IsUndefined() || endDate.IsUndefined())
        {
            Throw.TypeError(_realm, "startDate and endDate are required");
        }

        // Per spec: ToDateTimeFormattable on both before checking kinds
        var x = ToDateTimeFormattable(startDate);
        var y = ToDateTimeFormattable(endDate);

        // Check SameTemporalType
        ValidateTemporalRangeTypes(x, y);

        // Check calendars match for Temporal objects
        ValidateTemporalCalendarsMatch(x, y);

        var start = HandleDateTimeTemporalOrOtherForRange(dateTimeFormat, x, out var startOrigYear);
        var end = HandleDateTimeTemporalOrOtherForRange(dateTimeFormat, y, out var endOrigYear);

        // For Temporal objects, use per-type DTF and isPlain flag
        var isTemporalInput = IsTemporalObject(x);
        var isPlain = isTemporalInput && x is not JsInstant;
        var effectiveDtf = isTemporalInput ? GetTemporalFormatDtf(dateTimeFormat, x) : dateTimeFormat;

        // https://tc39.es/ecma402/#sec-formatdatetimerangetoparts over the range patterns of a component bag or a style.
        if (effectiveDtf.UsesIntervalFormat)
        {
            var rangeParts = effectiveDtf.FormatRangeToParts(start, startOrigYear, end, endOrigYear, isPlain);
            var array = new JsArray(Engine, (uint) rangeParts.Count);
            for (var i = 0; i < rangeParts.Count; i++)
            {
                var part = rangeParts[i];
                AddPartToResult(array, (uint) i, part.Type, part.Value, part.Source);
            }

            return array;
        }

        // Get parts for both dates
        var startParts = effectiveDtf.FormatToParts(start, startOrigYear, isPlain: isPlain);
        var endParts = effectiveDtf.FormatToParts(end, endOrigYear, isPlain: isPlain);

        // Check if dates are practically equal (same formatted output)
        var startFormatted = effectiveDtf.Format(start, startOrigYear, isPlain: isPlain);
        var endFormatted = effectiveDtf.Format(end, endOrigYear, isPlain: isPlain);

        var result = new JsArray(Engine);
        uint index = 0;

        if (string.Equals(startFormatted, endFormatted, StringComparison.Ordinal))
        {
            // Dates are practically equal - return parts with source "shared"
            foreach (var part in startParts)
            {
                AddPartToResult(result, ref index, part.Type, part.Value, "shared");
            }
        }
        else
        {
            // Find shared prefix and suffix at natural boundaries
            var sharedPrefixEnd = FindNaturalBoundaryPrefix(startParts, endParts);
            var sharedSuffixLen = FindNaturalBoundarySuffix(startParts, endParts, sharedPrefixEnd);

            if (sharedPrefixEnd > 0 || sharedSuffixLen > 0)
            {
                var startUniqueEnd = startParts.Count - sharedSuffixLen;
                var endUniqueEnd = endParts.Count - sharedSuffixLen;

                // Output shared prefix
                for (var i = 0; i < sharedPrefixEnd; i++)
                {
                    AddPartToResult(result, ref index, startParts[i].Type, startParts[i].Value, "shared");
                }

                // Output start range unique part
                for (var i = sharedPrefixEnd; i < startUniqueEnd; i++)
                {
                    AddPartToResult(result, ref index, startParts[i].Type, startParts[i].Value, "startRange");
                }

                // Separator
                AddPartToResult(result, ref index, "literal", "\u2009\u2013\u2009", "shared");

                // Output end range unique part
                for (var i = sharedPrefixEnd; i < endUniqueEnd; i++)
                {
                    AddPartToResult(result, ref index, endParts[i].Type, endParts[i].Value, "endRange");
                }

                // Output shared suffix
                for (var i = startUniqueEnd; i < startParts.Count; i++)
                {
                    AddPartToResult(result, ref index, startParts[i].Type, startParts[i].Value, "shared");
                }
            }
            else
            {
                // No collapsing - output full dates with separator
                foreach (var part in startParts)
                {
                    AddPartToResult(result, ref index, part.Type, part.Value, "startRange");
                }

                AddPartToResult(result, ref index, "literal", "\u2009\u2013\u2009", "shared");

                foreach (var part in endParts)
                {
                    AddPartToResult(result, ref index, part.Type, part.Value, "endRange");
                }
            }
        }

        return result;
    }

    private void AddPartToResult(JsArray result, ref uint index, string type, string value, string source)
    {
        AddPartToResult(result, index++, type, value, source);
    }

    private void AddPartToResult(JsArray result, uint index, string type, string value, string source)
    {
        var partObj = OrdinaryObjectCreate(Engine, Engine.Realm.Intrinsics.Object.PrototypeObject);
        partObj.Set("type", type);
        partObj.Set("value", value);
        partObj.Set("source", source);
        result.SetIndexValue(index, partObj, updateLength: true);
    }

    /// <summary>
    /// dateStyle and timeStyle's range, until they are written through CLDR's patterns too (issue #4158): finds the
    /// length of the shared prefix between start and end parts,
    /// but only if the prefix ends at a natural boundary (e.g., the ", " literal
    /// separating date from time components, or a multi-char literal separator).
    /// Internal separators like "/" and ":" within date/time groups are not natural boundaries.
    /// Also ensures the remaining unique part has at least 2 non-literal components to avoid
    /// over-collapsing (e.g., collapsing "Mar 4, " when only year differs).
    /// Returns 0 if no valid shared prefix exists.
    /// </summary>
    private static int FindNaturalBoundaryPrefix(List<JsDateTimeFormat.DateTimePart> startParts, List<JsDateTimeFormat.DateTimePart> endParts)
    {
        var minLen = System.Math.Min(startParts.Count, endParts.Count);

        // Find how many parts match from the start
        var matchLen = 0;
        while (matchLen < minLen)
        {
            var sp = startParts[matchLen];
            var ep = endParts[matchLen];

            if (!string.Equals(sp.Type, ep.Type, StringComparison.Ordinal) ||
                !string.Equals(sp.Value, ep.Value, StringComparison.Ordinal))
            {
                break;
            }

            matchLen++;
        }

        // No shared prefix at all, or entire sequence matches (handled separately as "shared")
        if (matchLen == 0 || matchLen >= minLen)
        {
            return 0;
        }

        // Check if the prefix ends at a natural boundary.
        var lastPart = startParts[matchLen - 1];
        if (!string.Equals(lastPart.Type, "literal", StringComparison.Ordinal))
        {
            return 0;
        }

        var val = lastPart.Value;
        // Reject single-char internal separators
        if (val.Length == 1 && (val[0] == '/' || val[0] == ':' || val[0] == '.' || val[0] == '-'))
        {
            return 0;
        }

        // Ensure at least 2 non-literal parts remain in the unique section.
        // This prevents over-collapsing like "Mar 4, 2019 – 2020" when only years differ.
        var remainingNonLiteral = 0;
        for (var i = matchLen; i < startParts.Count; i++)
        {
            if (!string.Equals(startParts[i].Type, "literal", StringComparison.Ordinal))
            {
                remainingNonLiteral++;
            }
        }

        if (remainingNonLiteral < 2)
        {
            return 0;
        }

        return matchLen;
    }

    /// <summary>
    /// Finds the number of shared suffix parts between start and end parts,
    /// starting from the given offset (to avoid overlapping with a shared prefix).
    /// Only accepts suffixes that start at a natural boundary (multi-char literal).
    /// Returns 0 if no valid shared suffix exists.
    /// </summary>
    private static int FindNaturalBoundarySuffix(List<JsDateTimeFormat.DateTimePart> startParts, List<JsDateTimeFormat.DateTimePart> endParts, int prefixEnd)
    {
        var startLen = startParts.Count;
        var endLen = endParts.Count;

        // Find how many parts match from the end
        var matchLen = 0;
        while (matchLen < startLen - prefixEnd && matchLen < endLen - prefixEnd)
        {
            var sp = startParts[startLen - 1 - matchLen];
            var ep = endParts[endLen - 1 - matchLen];

            if (!string.Equals(sp.Type, ep.Type, StringComparison.Ordinal) ||
                !string.Equals(sp.Value, ep.Value, StringComparison.Ordinal))
            {
                break;
            }

            matchLen++;
        }

        if (matchLen == 0)
        {
            return 0;
        }

        // Check if the suffix starts at a natural boundary
        // The first suffix part (counting from the end) should be preceded by a natural boundary literal
        var firstSuffixIdx = startLen - matchLen;
        var boundaryPart = startParts[firstSuffixIdx];
        if (string.Equals(boundaryPart.Type, "literal", StringComparison.Ordinal))
        {
            var val = boundaryPart.Value;
            // Reject single-char internal separators
            if (val.Length == 1 && (val[0] == '/' || val[0] == ':' || val[0] == '.' || val[0] == '-'))
            {
                return 0;
            }

            // Accept multi-char literals like ", " as natural boundaries
            return matchLen;
        }

        return 0;
    }

    /// <summary>
    /// Converts a timezone ID to IANA format.
    /// Windows uses names like "FLE Standard Time" but ECMA-402 requires IANA names like "Europe/Helsinki".
    /// </summary>
    private static string ToIanaTimeZoneId(string timeZoneId)
    {
        // UTC is already valid
        if (string.Equals(timeZoneId, "UTC", StringComparison.OrdinalIgnoreCase))
        {
            return "UTC";
        }

        // Offset timezones are already valid (e.g., "+03:00")
        if (timeZoneId.Length > 0 && (timeZoneId[0] == '+' || timeZoneId[0] == '-'))
        {
            return timeZoneId;
        }

#if NET8_0_OR_GREATER
        // Try to convert Windows ID to IANA
        if (TimeZoneInfo.TryConvertWindowsIdToIanaId(timeZoneId, out var ianaId))
        {
            return ianaId;
        }
#endif

        // Check if it's already an IANA ID (contains '/')
        if (timeZoneId.Contains('/'))
        {
            return timeZoneId;
        }

        // Fallback: try to get the IANA ID from the TimeZoneInfo
        try
        {
            var tz = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
#if NET8_0_OR_GREATER
            // On .NET 6+, check if HasIanaId is available
            if (tz.HasIanaId)
            {
                return tz.Id;
            }
            // Try conversion again with the found timezone
            if (TimeZoneInfo.TryConvertWindowsIdToIanaId(tz.Id, out ianaId))
            {
                return ianaId;
            }
#endif
        }
        catch
        {
            // Ignore errors
        }

        // Last resort: return as-is (won't pass validation but better than crashing)
        return timeZoneId;
    }
}
