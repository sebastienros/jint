using System.Buffers;
using System.Globalization;
using Jint.Native.Function;
using Jint.Native.Intl.Data;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;

namespace Jint.Native.Intl;

/// <summary>
/// Per spec CreateDateTimeFormat 'required' parameter.
/// https://tc39.es/proposal-temporal/#sec-createdatetimeformat
/// </summary>
internal enum DateTimeRequired { Date, Time, YearMonth, MonthDay, Any }

/// <summary>
/// Per spec CreateDateTimeFormat 'defaults' parameter.
/// https://tc39.es/proposal-temporal/#sec-createdatetimeformat
/// </summary>
internal enum DateTimeDefaults { Date, Time, YearMonth, MonthDay, ZonedDateTime, All }

/// <summary>
/// https://tc39.es/ecma402/#sec-intl-datetimeformat-constructor
/// </summary>
[JsObject(UseShape = true)]
internal sealed partial class DateTimeFormatConstructor : Constructor
{
    private static readonly JsString _functionName = new("DateTimeFormat");
    private static readonly StringSearchValues LocaleMatcherValues = new(["lookup", "best fit"], StringComparison.Ordinal);
    private static readonly StringSearchValues FormatMatcherValues = new(["basic", "best fit"], StringComparison.Ordinal);
    private static readonly StringSearchValues WeekdayValues = new(["long", "short", "narrow"], StringComparison.Ordinal);
    private static readonly StringSearchValues EraValues = new(["long", "short", "narrow"], StringComparison.Ordinal);
    private static readonly StringSearchValues YearValues = new(["numeric", "2-digit"], StringComparison.Ordinal);
    private static readonly StringSearchValues MonthValues = new(["numeric", "2-digit", "long", "short", "narrow"], StringComparison.Ordinal);
    private static readonly StringSearchValues DayValues = new(["numeric", "2-digit"], StringComparison.Ordinal);
    private static readonly StringSearchValues DayPeriodValues = new(["long", "short", "narrow"], StringComparison.Ordinal);
    private static readonly StringSearchValues HourValues = new(["numeric", "2-digit"], StringComparison.Ordinal);
    private static readonly StringSearchValues MinuteValues = new(["numeric", "2-digit"], StringComparison.Ordinal);
    private static readonly StringSearchValues SecondValues = new(["numeric", "2-digit"], StringComparison.Ordinal);
    private static readonly StringSearchValues TimeZoneNameValues = new(["long", "short", "shortOffset", "longOffset", "shortGeneric", "longGeneric"], StringComparison.Ordinal);
    private static readonly StringSearchValues HourCycleValues = new(["h11", "h12", "h23", "h24"], StringComparison.Ordinal);
    private static readonly StringSearchValues DateStyleValues = new(["full", "long", "medium", "short"], StringComparison.Ordinal);
    private static readonly StringSearchValues TimeStyleValues = new(["full", "long", "medium", "short"], StringComparison.Ordinal);

    public DateTimeFormatConstructor(
        Engine engine,
        Realm realm,
        FunctionPrototype functionPrototype,
        ObjectPrototype objectPrototype) : base(engine, realm, _functionName)
    {
        _prototype = functionPrototype;
        PrototypeObject = new DateTimeFormatPrototype(engine, realm, this, objectPrototype);
        _length = new PropertyDescriptor(JsNumber.PositiveZero, PropertyFlag.Configurable);
        _prototypeDescriptor = new PropertyDescriptor(PrototypeObject, PropertyFlag.AllForbidden);
    }

    protected override void Initialize() => CreateProperties_Generated();

    public DateTimeFormatPrototype PrototypeObject { get; }

    /// <summary>
    /// Called when Intl.DateTimeFormat is invoked without `new`.
    /// </summary>
    protected internal override JsValue Call(JsValue thisObject, JsCallArguments arguments)
    {
        var dateTimeFormat = Construct(arguments, this);

        // Normative-optional ChainDateTimeFormat: when called as a plain function on a DateTimeFormat
        // receiver, stash the formatter under %Intl%.[[FallbackSymbol]] and return the receiver.
        return IntlUtilities.ChainLegacyConstructor(_realm, this, thisObject, dateTimeFormat);
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-intl.datetimeformat
    /// </summary>
    public override ObjectInstance Construct(JsCallArguments arguments, JsValue newTarget)
    {
        var locales = arguments.At(0);
        var options = arguments.At(1);
        return CreateDateTimeFormat(locales, options, newTarget);
    }

    /// <summary>
    /// CreateDateTimeFormat per spec, with optional required/defaults/toLocaleStringTimeZone parameters
    /// for Temporal toLocaleString support. <paramref name="keepUnrelatedComponents"/> is for
    /// <c>Date.prototype.toLocale*String</c>, which formats a component of the other half of the date-time
    /// where a Temporal type drops it.
    /// https://tc39.es/proposal-temporal/#sec-createdatetimeformat
    /// </summary>
    internal JsDateTimeFormat CreateDateTimeFormat(
        JsValue locales,
        JsValue options,
        JsValue? newTarget = null,
        DateTimeRequired required = DateTimeRequired.Any,
        DateTimeDefaults defaults = DateTimeDefaults.Date,
        string? toLocaleStringTimeZone = null,
        bool keepUnrelatedComponents = false)
    {
        newTarget ??= this;

        // https://tc39.es/ecma402/#sec-createdatetimeformat: OrdinaryCreateFromConstructor reads
        // newTarget.prototype first, then ResolveOptions canonicalizes locales (step 1) and only then coerces
        // options (step 3), so a throwing locales argument is the error the caller sees, not an options one.
        var proto = GetPrototypeFromConstructor(newTarget, static intrinsics => intrinsics.DateTimeFormat.PrototypeObject);
        var requestedLocales = IntlUtilities.CanonicalizeLocaleList(_engine, locales);
        var optionsObj = IntlUtilities.CoerceOptionsToObject(_engine, options);

        // ResolveOptions step 4: localeMatcher, then the resolution option descriptors (calendar, numberingSystem, hour12, hourCycle)
        var localeMatcher = GetStringOption(optionsObj, "localeMatcher", in LocaleMatcherValues, "best fit") ?? "best fit";

        // Resolve locale (uses pre-read localeMatcher)
        var availableLocales = IntlUtilities.GetAvailableLocales();
        var resolved = IntlUtilities.ResolveLocale(_engine, availableLocales, requestedLocales, localeMatcher, []);
        var resolvedLocale = resolved.Locale;

        // The matched available locale, which carries no Unicode extension: the locale the CLDR provider is
        // asked about. resolvedLocale gains the extensions the formatter keeps further down.
        var dataLocale = resolvedLocale;

        // Extract unicode extension values from the requested locale. One walk answers for all three
        // keys, and UnicodeExtension is the only thing in the engine that knows where a value ends —
        // reading a key at a time by hand is what cost every tag carrying more than one of them.
        var requestedLocale = requestedLocales.Count > 0 ? requestedLocales[0] : "";
        string? extCalendar = null;
        string? extHourCycle = null;
        string? extNumberingSystem = null;
        foreach (var keyword in UnicodeExtension.EnumerateKeywords(requestedLocale))
        {
            if (keyword.Value.IsEmpty)
            {
                continue;
            }

            // Duplicate keys are not canonical, and the first occurrence is the one that counts.
            if (extCalendar is null && keyword.KeyIs("ca"))
            {
                extCalendar = keyword.Value.ToString();
            }
            else if (extHourCycle is null && keyword.KeyIs("hc"))
            {
                extHourCycle = keyword.Value.ToString();
            }
            else if (extNumberingSystem is null && keyword.KeyIs("nu"))
            {
                extNumberingSystem = keyword.Value.ToString();
            }
        }

        // Track which extensions should be preserved in the resolved locale
        var preserveCalendarExt = false;
        var preserveHourCycleExt = false;
        var preserveNumberingSystemExt = false;

        // Step 7: Get calendar option (between localeMatcher and hour12)
        var calendarOption = GetUnicodeExtensionOption(optionsObj, "calendar");
        string? calendar;

        // https://tc39.es/ecma402/#sec-createdatetimeformat steps 7-9. An identifier this engine does not
        // answer for is not an error: ResolveLocale simply keeps the locale's own calendar, and the option
        // is dropped. AvailableCalendars is the one list all of that is decided against.
        var resolvedExtCalendar = extCalendar != null ? AvailableCalendars.ResolveForDateTimeFormat(_engine, extCalendar) : null;
        calendar = calendarOption != null ? AvailableCalendars.ResolveForDateTimeFormat(_engine, calendarOption) : null;

        if (calendar != null)
        {
            // The extension is preserved in the resolved locale only when it asked for the same calendar.
            preserveCalendarExt = resolvedExtCalendar != null && string.Equals(calendar, resolvedExtCalendar, StringComparison.Ordinal);
        }
        else if (resolvedExtCalendar != null)
        {
            calendar = resolvedExtCalendar;
            preserveCalendarExt = true;
        }

        // Step 10: Get numberingSystem option
        var numberingSystemOption = optionsObj.Get("numberingSystem");
        string? numberingSystem;
        var supported = _engine.Options.Intl.CldrProvider.GetSupportedNumberingSystems();

        if (!numberingSystemOption.IsUndefined())
        {
            var nsOptionStr = TypeConverter.ToString(numberingSystemOption);
            if (!IntlUtilities.IsValidUnicodeExtensionValue(nsOptionStr))
            {
                Throw.RangeError(_realm, $"Invalid value '{nsOptionStr}' for option 'numberingSystem'");
            }
            // Validate against supported numbering systems
            var validatedOption = ResolveSupportedNumberingSystem(supported, nsOptionStr);

            if (validatedOption != null)
            {
                // Valid option - it overrides extension
                numberingSystem = validatedOption;
                // If option matches extension, preserve the extension
                preserveNumberingSystemExt = extNumberingSystem != null &&
                    string.Equals(numberingSystem, extNumberingSystem, StringComparison.OrdinalIgnoreCase);
            }
            else if (extNumberingSystem != null)
            {
                // Invalid option, check if extension is valid
                var validatedExt = ResolveSupportedNumberingSystem(supported, extNumberingSystem);
                if (validatedExt != null)
                {
                    numberingSystem = validatedExt;
                    preserveNumberingSystemExt = true;
                }
                else
                {
                    // Both invalid - use default
                    numberingSystem = null;
                }
            }
            else
            {
                // Invalid option and no extension - use default
                numberingSystem = null;
            }
        }
        else if (extNumberingSystem != null)
        {
            // No option, use extension value if supported
            numberingSystem = ResolveSupportedNumberingSystem(supported, extNumberingSystem);
            preserveNumberingSystemExt = numberingSystem != null;
        }
        else
        {
            numberingSystem = null;
        }

        // If no user-supplied numberingSystem and no Unicode extension, fall back to the locale's
        // default per CLDR (e.g. ar-EG → arab). The provider returns null when it has no opinion;
        // in that case we leave numberingSystem null and the formatter uses Latin digits.
        numberingSystem ??= IntlUtilities.GetLocaleDefaultNumberingSystem(_engine, resolvedLocale);

        // Step 13: Get hour12 option
        var hour12Value = optionsObj.Get("hour12");
        bool? hour12 = null;
        if (!hour12Value.IsUndefined())
        {
            hour12 = TypeConverter.ToBoolean(hour12Value);
        }

        // Step 14: Get hourCycle option
        var hourCycleOption = GetStringOption(optionsObj, "hourCycle", in HourCycleValues, null);
        string? hourCycle;

        if (hourCycleOption != null || hour12.HasValue)
        {
            // Option or hour12 provided - they override extension
            if (hour12.HasValue)
            {
                // https://tc39.es/ecma402/#sec-createdatetimeformat
                // If hour12 is true, then
                //   Let hc be resolvedLocaleData.[[hourCycle12]].
                // Else if hour12 is false, then
                //   Let hc be resolvedLocaleData.[[hourCycle24]].
                // The locale data is the CLDR provider's answer for the data locale, which getHourCycles reads too.
                var localeHourCycles = IntlUtilities.GetLocaleHourCycles(_engine, dataLocale);
                hourCycle = hour12.Value ? Data.TimeData.GetHourCycle12(localeHourCycles) : Data.TimeData.GetHourCycle24(localeHourCycles);
            }
            else
            {
                hourCycle = hourCycleOption;
            }
            // If result matches extension, preserve the extension
            preserveHourCycleExt = extHourCycle != null && string.Equals(hourCycle, extHourCycle, StringComparison.Ordinal);
        }
        else if (extHourCycle != null && HourCycleValues.Contains(extHourCycle))
        {
            // No option, use extension value and preserve it
            hourCycle = extHourCycle;
            preserveHourCycleExt = true;
        }
        else
        {
            // "If hc is null, set hc to resolvedLocaleData.[[hourCycle]]." That is a table lookup a formatter
            // without an hour never needs, so JsDateTimeFormat.ResolvedHourCycle makes it on first use.
            hourCycle = null;
        }

        // Build the resolved locale with only preserved extensions
        resolvedLocale = BuildResolvedLocale(resolvedLocale,
            preserveCalendarExt ? extCalendar : null,
            preserveHourCycleExt ? extHourCycle : null,
            preserveNumberingSystemExt ? extNumberingSystem : null);

        // Step 29: Get timeZone option (read once to avoid double property access)
        var timeZoneValue = optionsObj.Get("timeZone");
        string? timeZone;
        if (timeZoneValue.IsUndefined())
        {
            if (toLocaleStringTimeZone != null)
            {
                // Per ECMA-402 CanonicalizeTimeZoneName, resolve to primary identifier for formatting
                // (Temporal preserves non-primary names in timeZoneId, but Intl canonicalizes to primary)
                var provider = _engine.Options.Temporal.TimeZoneProvider;
                timeZone = provider.GetPrimaryTimeZoneIdentifier(toLocaleStringTimeZone) ?? toLocaleStringTimeZone;
            }
            else
            {
                timeZone = null; // Will use system default
            }
        }
        else
        {
            if (toLocaleStringTimeZone != null)
            {
                Throw.TypeError(_realm, "TimeZone option is not allowed when formatting a Temporal.ZonedDateTime");
            }
            timeZone = ValidateAndCanonicalizeTimeZone(TypeConverter.ToString(timeZoneValue));
        }

        // Step 36: Get component options in order (per Table 7 of ECMA-402)
        // Order: weekday, era, year, month, day, dayPeriod, hour, minute, second, fractionalSecondDigits, timeZoneName
        var weekday = GetStringOption(optionsObj, "weekday", in WeekdayValues, null);
        var era = GetStringOption(optionsObj, "era", in EraValues, null);
        var year = GetStringOption(optionsObj, "year", in YearValues, null);
        var month = GetStringOption(optionsObj, "month", in MonthValues, null);
        var day = GetStringOption(optionsObj, "day", in DayValues, null);
        var dayPeriod = GetStringOption(optionsObj, "dayPeriod", in DayPeriodValues, null);
        var hour = GetStringOption(optionsObj, "hour", in HourValues, null);
        var minute = GetStringOption(optionsObj, "minute", in MinuteValues, null);
        var second = GetStringOption(optionsObj, "second", in SecondValues, null);
        var fractionalSecondDigits = GetNumberOption(optionsObj, "fractionalSecondDigits", 1, 3, null);
        var timeZoneName = GetStringOption(optionsObj, "timeZoneName", in TimeZoneNameValues, null);

        // Track whether user explicitly specified any core component option (before defaults are applied).
        // Per spec, era and timeZoneName are supplementary options - they don't participate in
        // overlap checking for Temporal types or prevent defaults from being applied.
        var hasExplicitFormatComponents = weekday != null || year != null ||
            month != null || day != null || dayPeriod != null || hour != null ||
            minute != null || second != null || fractionalSecondDigits != null;

        // Step 37: Get formatMatcher option. It is read and validated, and both values are answered by the best-fit
        // matcher: https://tc39.es/ecma402/#sec-basicformatmatcher presumes a [[formats]] list with every width of
        // every field already expanded, and run over CLDR's availableFormats as they are it disagrees with ICU on about
        // half of the bags a locale is asked for. V8 ignores "basic" the same way. See DateTimePatternGenerator.
        GetStringOption(optionsObj, "formatMatcher", in FormatMatcherValues, null);

        // Date/time style options
        var dateStyle = GetStringOption(optionsObj, "dateStyle", in DateStyleValues, null);
        var timeStyle = GetStringOption(optionsObj, "timeStyle", in TimeStyleValues, null);

        // If dateStyle or timeStyle is specified, component options must NOT be specified
        if (dateStyle != null || timeStyle != null)
        {
            if (weekday != null || era != null || year != null || month != null ||
                day != null || dayPeriod != null || hour != null || minute != null ||
                second != null || fractionalSecondDigits != null || timeZoneName != null)
            {
                Throw.TypeError(_realm, "Can't set date/time component options when dateStyle or timeStyle is used");
            }

            // Per spec: required=~date~/~year-month~/~month-day~ + timeStyle → TypeError
            //           required=~time~ + dateStyle → TypeError
            if ((required == DateTimeRequired.Date || required == DateTimeRequired.YearMonth || required == DateTimeRequired.MonthDay)
                && timeStyle != null)
            {
                Throw.TypeError(_realm, "timeStyle is not allowed when formatting a date-only Temporal type");
            }
            if (required == DateTimeRequired.Time && dateStyle != null)
            {
                Throw.TypeError(_realm, "dateStyle is not allowed when formatting a time-only Temporal type");
            }
        }
        else
        {
            // Determine needDefaults based on required parameter per spec GetDateTimeFormat
            var needDefaults = true;
            switch (required)
            {
                case DateTimeRequired.Date:
                    if (weekday != null || year != null || month != null || day != null)
                        needDefaults = false;
                    break;
                case DateTimeRequired.Time:
                    if (dayPeriod != null || hour != null || minute != null || second != null || fractionalSecondDigits != null)
                        needDefaults = false;
                    break;
                case DateTimeRequired.YearMonth:
                    if (year != null || month != null)
                        needDefaults = false;
                    break;
                case DateTimeRequired.MonthDay:
                    if (month != null || day != null)
                        needDefaults = false;
                    break;
                case DateTimeRequired.Any:
                    if (weekday != null || year != null || month != null || day != null ||
                        dayPeriod != null || hour != null || minute != null || second != null || fractionalSecondDigits != null)
                        needDefaults = false;
                    break;
            }

            if (needDefaults)
            {
                // Apply defaults based on defaults parameter per spec
                switch (defaults)
                {
                    case DateTimeDefaults.Date:
                        year = "numeric";
                        month = "numeric";
                        day = "numeric";
                        break;
                    case DateTimeDefaults.Time:
                        hour = "numeric";
                        minute = "numeric";
                        second = "numeric";
                        break;
                    case DateTimeDefaults.YearMonth:
                        year = "numeric";
                        month = "numeric";
                        break;
                    case DateTimeDefaults.MonthDay:
                        month = "numeric";
                        day = "numeric";
                        break;
                    case DateTimeDefaults.ZonedDateTime:
                    case DateTimeDefaults.All:
                        year = "numeric";
                        month = "numeric";
                        day = "numeric";
                        hour = "numeric";
                        minute = "numeric";
                        second = "numeric";
                        if (defaults == DateTimeDefaults.ZonedDateTime && timeZoneName == null)
                        {
                            timeZoneName = "short";
                        }
                        break;
                }
            }
        }

        // Per spec GetDateTimeFormat: filter out irrelevant components based on required.
        // For time-only types, date components should not appear in the format.
        // For date-only types, time components should not appear.
        // Date.prototype.toLocale*String keeps them: https://tc39.es/ecma402/#sup-date.prototype.tolocaledatestring
        // formats an hour a script asked for, which only the Temporal types discard.
        if (!keepUnrelatedComponents && required == DateTimeRequired.Time)
        {
            weekday = null;
            era = null;
            year = null;
            month = null;
            day = null;
        }
        else if (!keepUnrelatedComponents && required is DateTimeRequired.Date or DateTimeRequired.YearMonth or DateTimeRequired.MonthDay)
        {
            dayPeriod = null;
            hour = null;
            minute = null;
            second = null;
            fractionalSecondDigits = null;
        }

        // Get DateTimeFormatInfo for the locale
        var culture = IntlUtilities.GetCultureInfo(resolvedLocale) ?? CultureInfo.InvariantCulture;
        var dateTimeFormatInfo = (DateTimeFormatInfo) culture.DateTimeFormat.Clone();

        // https://tc39.es/ecma402/#sec-resolvelocale step 13.c: with no calendar option and no -u-ca-
        // extension, the key starts at keyLocaleData[0] — the locale's own calendar, which the CLDR
        // provider answers for. The calendar is always resolved, so an answer this engine cannot format
        // in becomes "gregory" rather than a calendar nothing can write a date with. keyLocaleData is the
        // data locale's, so the provider is asked about it and not about the -u-hc- or -u-nu- keyword the
        // formatter kept, the same locale the hour cycles are asked about.
        calendar ??= GetDefaultCalendarForLocale(dataLocale);

        // Every calendar but the Chinese and Dangi ones writes a CLDR pattern with CLDR's names, whatever lane it takes;
        // those two still write their weekday, their date shape and their am/pm through this culture.
        var lunisolar = string.Equals(calendar, "chinese", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(calendar, "dangi", StringComparison.OrdinalIgnoreCase);

        // https://tc39.es/ecma402/#sec-formatdatetimepattern step 13 takes the field values from
        // dateTimeFormat.[[Calendar]] — the calendar resolvedOptions() reports — and JsDateTimeFormat is
        // where that calendar is applied, working from a proleptic Gregorian DateTime. A DateTimeFormatInfo whose
        // own Calendar is not Gregorian would apply a second one underneath the .NET patterns the lunisolar lanes
        // render, so that formatter's copy is pinned to Gregorian first and the resolved calendar stays the only one
        // anything converts to. No other formatter renders a .NET pattern.
        var calendarPinned = lunisolar && TryPinGregorianCalendar(dateTimeFormatInfo, culture);

        // https://tc39.es/proposal-temporal/#sec-adjustdatetimestyleformat - a dateStyle resolves to the
        // locale's own date pattern, and the format a year-month or a month-day is written with is the one the
        // format matcher chooses for the fields of that pattern the type carries. Which type asked is what
        // required says.
        var dateStyleFields = required switch
        {
            DateTimeRequired.YearMonth => DateStyleFields.YearMonth,
            DateTimeRequired.MonthDay => DateStyleFields.MonthDay,
            _ => DateStyleFields.All,
        };

        // https://tc39.es/ecma402/#sec-formatdatetimepattern — the weekday and day-period names a pattern writes
        // are locale data. Every pattern Jint resolves writes CLDR's names, and JsDateTimeFormat reads a host's straight
        // off the provider (JsDateTimeFormat.GetHostNames). What is left rendering through this culture are the
        // Chinese and Dangi lanes, which write its weekday names and its am/pm, and the flexible day period (dayPeriod,
        // "B") outside English, which writes its am/pm; seeding the culture's own tables is the one place a host's
        // names reach those, and it happens here, once per formatter, rather than on the per-format() path.
        //
        // The shared singleton is recognized by identity and skipped, the way the engine already treats
        // DefaultCalendarProvider.Instance: it reads these very names out of this very culture, so it can
        // only ever answer with what is already there, and asking it would cost provider calls, cache-key
        // allocations and cloned DateTimeFormatInfo arrays to learn nothing. That the two agree is not
        // assumed — IntlTests.TheDefaultCldrProviderAnswersWithDotNetsOwnDateNames walks every culture on the
        // machine and compares the arrays entry by entry.
        var cldrProvider = _engine.Options.Intl.CldrProvider;
        var namesChanged = !ReferenceEquals(cldrProvider, DefaultCldrProvider.Instance)
            && ApplyProviderNames(cldrProvider, dateTimeFormatInfo, resolvedLocale, calendar, weekdays: lunisolar);

        // https://tc39.es/ecma402/#table-datetimeformat-components — "narrow" is a value of weekday in its own
        // right, and there is no .NET pattern letter for it. The Chinese and Dangi lane writes its weekday with "ddd",
        // so a narrow one goes into the abbreviated slot of this formatter's own DateTimeFormatInfo, which that
        // formatter reads for nothing else. Unlike the block above this reaches the shared singleton too, because the
        // names are CLDR's, the ones every other formatter writes, and not the culture's.
        if (lunisolar)
        {
            var weekdayAlone = era == null && year == null && month == null && day == null && dayPeriod == null
                               && hour == null && minute == null && second == null && fractionalSecondDigits == null
                               && timeZoneName == null;
            namesChanged |= ApplyNarrowWeekdayNames(cldrProvider, dateTimeFormatInfo, resolvedLocale, weekday, weekdayAlone);
        }

        // The culture IntlUtilities hands out is read-only and shared process-wide, so a formatter that
        // adjusted anything formats through a clone carrying its own DateTimeFormatInfo instead. Both lanes
        // read it: the string lane hands the CultureInfo to DateTime.ToString, the parts lane reads month
        // and weekday names out of the same instance.
        if (namesChanged || calendarPinned)
        {
            culture = (CultureInfo) culture.Clone();
            culture.DateTimeFormat = dateTimeFormatInfo;
        }

        return new JsDateTimeFormat(
            _engine,
            proto,
            resolvedLocale,
            calendar,
            Data.ResolvedNumberingSystem.Resolve(_engine, numberingSystem),
            timeZone,
            hourCycle,
            dateStyle,
            timeStyle,
            weekday,
            era,
            year,
            month,
            day,
            dayPeriod,
            hour,
            minute,
            second,
            fractionalSecondDigits,
            timeZoneName,
            hasExplicitFormatComponents,
            dateTimeFormatInfo,
            culture,
            dateStyleFields);
    }

    /// <summary>
    /// https://tc39.es/ecma402/#table-numbering-system-digits
    /// Resolves one candidate numbering system to the spelling <c>resolvedOptions()</c> reports, or null
    /// when nothing can format in it. The advertised list is scanned first because it carries the
    /// canonical spelling; a system the provider has digits for but does not advertise is still accepted,
    /// because digits are what formatting actually needs.
    /// </summary>
    private string? ResolveSupportedNumberingSystem(IReadOnlyCollection<string> supported, string candidate)
    {
        foreach (var ns in supported)
        {
            if (string.Equals(ns, candidate, StringComparison.OrdinalIgnoreCase))
            {
                return ns;
            }
        }

        return IntlUtilities.IsSupportedNumberingSystem(_engine, candidate) ? candidate.ToLowerInvariant() : null;
    }

    /// <summary>
    /// Points one formatter's <see cref="DateTimeFormatInfo"/> at the culture's Gregorian calendar, so that
    /// .NET writes proleptic Gregorian fields and the resolved calendar is the only one applied.
    /// </summary>
    /// <remarks>
    /// <para>
    /// https://tc39.es/ecma402/#sec-formatdatetimepattern step 13 says the fields come from
    /// <c>dateTimeFormat.[[Calendar]]</c>, which <c>JsDateTimeFormat.ResolveCalendarFieldsForFormatting</c>
    /// applies to a proleptic Gregorian <see cref="DateTime"/>. Where a locale's own
    /// <see cref="CultureInfo"/> carries a non-Gregorian <see cref="Calendar"/> — <c>ar-SA</c>,
    /// <c>fa-IR</c>, <c>th-TH</c> and a dozen others — every <c>DateTime.ToString(pattern, culture)</c>
    /// applied a second conversion underneath, so a formatter reporting <c>"gregory"</c> wrote a Hijri,
    /// Persian or Buddhist date, and the parts lane, which reads <see cref="DateTime.Year"/> directly,
    /// disagreed with it field by field.
    /// </para>
    /// <para>
    /// <see cref="DateTimeFormatInfo.Calendar"/> accepts only a calendar the culture lists, and a culture
    /// can offer more than one <see cref="GregorianCalendarTypes"/>, so the instance comes from
    /// <see cref="CultureInfo.OptionalCalendars"/> rather than being constructed. A culture offering none is
    /// left alone: the wrong date is better than no formatter at all.
    /// </para>
    /// <para>
    /// The setter resets the patterns, month names and era names it owns to the new calendar's, which is why
    /// this runs before <see cref="ApplyProviderNames"/> seeds a host's data over them.
    /// </para>
    /// </remarks>
    private static bool TryPinGregorianCalendar(DateTimeFormatInfo target, CultureInfo culture)
    {
        if (target.Calendar is GregorianCalendar)
        {
            return false;
        }

        foreach (var candidate in culture.OptionalCalendars)
        {
            if (candidate is not GregorianCalendar)
            {
                continue;
            }

            try
            {
                target.Calendar = candidate;
                return true;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>
    /// Seeds one formatter's <see cref="DateTimeFormatInfo"/> with the day-period names, and for a Chinese or Dangi
    /// formatter the weekday names, a host <see cref="ICldrProvider"/> answers with, and reports whether any of them
    /// differed from what .NET already held. Reached only for a provider the host installed:
    /// <see cref="DefaultCldrProvider"/>'s shared singleton reads these names out of this same culture, so the caller
    /// skips it by identity.
    /// </summary>
    /// <remarks>
    /// <para>
    /// No formatter writes a month name through the culture any more — every calendar's month is a CLDR name, the
    /// resolved calendar's own through <see cref="ICldrProvider.GetMonthNames"/>, or a number — so the month tables
    /// are not seeded, and neither are the weekday tables of a formatter that writes CLDR's.
    /// </para>
    /// <para>
    /// The fallback is per group and per style: a host answering only for <c>"long"</c> keeps .NET's data for
    /// everything else, and so does an answer of the wrong length. The narrow styles are not read here;
    /// <see cref="ApplyNarrowWeekdayNames"/> reads them instead, from every provider and only for the formatter that
    /// asked for one.
    /// </para>
    /// <para>
    /// "What .NET already held" is read off <paramref name="target"/> rather than off the culture, because
    /// <see cref="TryPinGregorianCalendar"/> may already have re-based it.
    /// </para>
    /// </remarks>
    private static bool ApplyProviderNames(
        ICldrProvider provider,
        DateTimeFormatInfo target,
        string locale,
        string? calendar,
        bool weekdays)
    {
        var changed = false;

        if (weekdays)
        {
            var longWeekdays = provider.GetWeekdayNames(locale, "long");
            if (DiffersFrom(longWeekdays, target.DayNames, 7))
            {
                target.DayNames = (string[]) longWeekdays!.Clone();
                changed = true;
            }

            var shortWeekdays = provider.GetWeekdayNames(locale, "short");
            if (DiffersFrom(shortWeekdays, target.AbbreviatedDayNames, 7))
            {
                target.AbbreviatedDayNames = (string[]) shortWeekdays!.Clone();
                changed = true;
            }
        }

        // The pattern letter is "tt", whose CLDR counterpart is the abbreviated day period.
        var dayPeriods = provider.GetDayPeriods(locale, "short", calendar);
        if (dayPeriods is { Length: 2 }
            && (!string.Equals(dayPeriods[0], target.AMDesignator, StringComparison.Ordinal)
                || !string.Equals(dayPeriods[1], target.PMDesignator, StringComparison.Ordinal)))
        {
            target.AMDesignator = dayPeriods[0];
            target.PMDesignator = dayPeriods[1];
            changed = true;
        }

        return changed;
    }

    /// <summary>
    /// Puts the narrow weekday names into the abbreviated slot of one Chinese or Dangi formatter's
    /// <see cref="DateTimeFormatInfo"/>, so that <c>ddd</c> writes the narrow form. Called only for such a
    /// formatter, acts only when <c>weekday</c> is <c>"narrow"</c>, and reports whether it wrote anything.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The names are CLDR's narrow weekdays, in the stand-alone context when the weekday is the only field and in the
    /// format context otherwise, which is what the pattern of every other formatter writes and what ICU writes for these
    /// two calendars too: a weekday is the same day in every calendar. They used to be the provider's answer, which for
    /// <see cref="DefaultCldrProvider"/> is derived from .NET's culture data and so differed from CLDR by platform —
    /// <c>vi</c>'s <c>T</c> for every weekday but Sunday, where CLDR writes <c>T2</c> to <c>T7</c>.
    /// </para>
    /// <para>
    /// A host's answer takes CLDR's place where it differs from <see cref="DefaultCldrProvider.Instance"/>'s, the rule
    /// <see cref="JsDateTimeFormat"/> applies to every other name a host supplies; an answer of the wrong length is not
    /// one.
    /// </para>
    /// </remarks>
    private static bool ApplyNarrowWeekdayNames(
        ICldrProvider provider,
        DateTimeFormatInfo target,
        string locale,
        string? weekday,
        bool weekdayAlone)
    {
        if (!string.Equals(weekday, "narrow", StringComparison.Ordinal))
        {
            return false;
        }

        var narrowWeekdays = DateTimePatternGenerator.ForLocale(locale).GetWeekdayNames(
            weekdayAlone ? DateTimeNameContext.StandAlone : DateTimeNameContext.Format,
            DateTimeNameWidth.Narrow);

        if (!ReferenceEquals(provider, DefaultCldrProvider.Instance))
        {
            var host = provider.GetWeekdayNames(locale, "narrow");
            if (host is { Length: 7 } && !SameNames(host, DefaultCldrProvider.Instance.GetWeekdayNames(locale, "narrow")))
            {
                narrowWeekdays = host;
            }
        }

        target.AbbreviatedDayNames = (string[]) narrowWeekdays.Clone();
        return true;
    }

    private static bool SameNames(string[] host, string[]? shipped)
    {
        if (shipped is null || shipped.Length != host.Length)
        {
            return false;
        }

        for (var i = 0; i < host.Length; i++)
        {
            if (!string.Equals(host[i], shipped[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static bool DiffersFrom(string[]? provided, string[] current, int length)
    {
        if (provided is null || provided.Length != length || current.Length < length)
        {
            return false;
        }

        for (var i = 0; i < length; i++)
        {
            if (!string.Equals(provided[i], current[i], StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private string? GetStringOption(ObjectInstance options, string property, in StringSearchValues values, string? fallback)
    {
        var value = options.Get(property);
        if (value.IsUndefined())
        {
            return fallback;
        }

        var stringValue = TypeConverter.ToString(value);

        if (!values.Contains(stringValue))
        {
            Throw.RangeError(_realm, $"Invalid value '{stringValue}' for option '{property}'");
        }

        return stringValue;
    }

    private string? GetUnicodeExtensionOption(ObjectInstance options, string property)
    {
        var value = options.Get(property);
        if (value.IsUndefined())
        {
            return null;
        }

        var stringValue = TypeConverter.ToString(value);

        // Validate against pattern: (3*8alphanum) *("-" (3*8alphanum))
        if (!IntlUtilities.IsValidUnicodeExtensionValue(stringValue))
        {
            Throw.RangeError(_realm, $"Invalid value '{stringValue}' for option '{property}'");
        }

        return stringValue;
    }

    private int? GetNumberOption(ObjectInstance options, string property, int minimum, int maximum, int? fallback)
    {
        var value = options.Get(property);
        if (value.IsUndefined())
        {
            return fallback;
        }

        var number = TypeConverter.ToNumber(value);

        // Per spec: check NaN and bounds BEFORE flooring
        if (double.IsNaN(number) || number < minimum || number > maximum)
        {
            Throw.RangeError(_realm, $"Invalid value for option '{property}'");
        }

        // Return floor(value)
        return (int) System.Math.Floor(number);
    }

    private string? GetTimeZoneOption(ObjectInstance options)
    {
        var value = options.Get("timeZone");
        if (value.IsUndefined())
        {
            return null;
        }

        return ValidateAndCanonicalizeTimeZone(TypeConverter.ToString(value));
    }

    private string ValidateAndCanonicalizeTimeZone(string timeZone)
    {
        // Validate and canonicalize time zone using IANA database
        // Per ECMA-402, only IANA timezone identifiers are allowed
        if (string.Equals(timeZone, "UTC", StringComparison.OrdinalIgnoreCase))
        {
            return "UTC";
        }

        // Check for offset time zones like "+03", "-07:30", "+05:45"
        var canonicalOffset = TryParseOffsetTimeZone(timeZone);
        if (canonicalOffset != null)
        {
            return canonicalOffset;
        }

        // Look up in our IANA timezone database (case-insensitive)
        // This is the only source of valid timezone names per ECMA-402
        var canonicalId = Data.TimeZoneData.FindCanonical(timeZone);

        // A zone is available only if the engine's time zone provider resolves it, as it must for Temporal: the
        // formatter converts through that provider, and accepting what it cannot convert would format the UTC wall
        // clock under this zone's name (.NET Framework knows only the IANA names the provider maps to Windows zones).
        if (canonicalId != null && _engine.Options.Temporal.TimeZoneProvider.IsValidTimeZone(canonicalId))
        {
            return canonicalId;
        }

        // Not a valid IANA timezone identifier
        Throw.RangeError(_realm, $"Invalid time zone: {timeZone}");
        return null!;
    }

    /// <summary>
    /// Parses and canonicalizes an offset time zone string.
    /// Valid formats: "+HH", "-HH", "+HH:MM", "-HH:MM", "+HHMM", "-HHMM"
    /// Returns canonical form like "+03:00" or "-07:30", or null if not a valid offset.
    /// </summary>
    private static string? TryParseOffsetTimeZone(string timeZone)
    {
        if (string.IsNullOrEmpty(timeZone) || timeZone.Length < 3)
        {
            return null;
        }

        var sign = timeZone[0];
        if (sign != '+' && sign != '-')
        {
            return null;
        }

        var len = timeZone.Length;
        int hours;
        int minutes = 0;

        // Parse based on format with strict position validation
        if (len == 3)
        {
            // "+HH" or "-HH" format - positions 1,2 must be digits
            if (!char.IsDigit(timeZone[1]) || !char.IsDigit(timeZone[2]))
            {
                return null;
            }
            hours = (timeZone[1] - '0') * 10 + (timeZone[2] - '0');
        }
        else if (len == 5)
        {
            // "+HHMM" format - positions 1,2,3,4 must all be digits
            if (!char.IsDigit(timeZone[1]) || !char.IsDigit(timeZone[2]) ||
                !char.IsDigit(timeZone[3]) || !char.IsDigit(timeZone[4]))
            {
                return null;
            }
            hours = (timeZone[1] - '0') * 10 + (timeZone[2] - '0');
            minutes = (timeZone[3] - '0') * 10 + (timeZone[4] - '0');
        }
        else if (len == 6 && timeZone[3] == ':')
        {
            // "+HH:MM" format - positions 1,2 and 4,5 must be digits, position 3 is ':'
            if (!char.IsDigit(timeZone[1]) || !char.IsDigit(timeZone[2]) ||
                !char.IsDigit(timeZone[4]) || !char.IsDigit(timeZone[5]))
            {
                return null;
            }
            hours = (timeZone[1] - '0') * 10 + (timeZone[2] - '0');
            minutes = (timeZone[4] - '0') * 10 + (timeZone[5] - '0');
        }
        else
        {
            return null;
        }

        // Validate ranges: hours 0-23, minutes 0-59
        // Note: ECMA-402 allows offsets up to ±23:59
        if (hours > 23 || minutes > 59)
        {
            return null;
        }

        // Return canonical form: ±HH:MM
        // Per ECMA-402, -00:00 is normalized to +00:00
        if (hours == 0 && minutes == 0)
        {
            return "+00:00";
        }

        return $"{sign}{hours:D2}:{minutes:D2}";
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-intl.datetimeformat.supportedlocalesof
    /// </summary>
    [JsFunction(Length = 1)]
    private JsArray SupportedLocalesOf(JsValue thisObject, JsValue locales, JsValue options)
    {

        var requestedLocales = IntlUtilities.CanonicalizeLocaleList(_engine, locales);
        var availableLocales = IntlUtilities.GetAvailableLocales();

        // Validate localeMatcher option
        var optionsObj = IntlUtilities.CoerceOptionsToObject(_engine, options);
        GetStringOption(optionsObj, "localeMatcher", in LocaleMatcherValues, fallback: null);

        List<JsValue> supported = [];
        foreach (var locale in requestedLocales)
        {
            var bestAvailable = IntlUtilities.BestAvailableLocale(availableLocales, locale);
            if (bestAvailable != null)
            {
                supported.Add(locale);
            }
        }

        return new JsArray(_engine, supported.ToArray());
    }

    /// <summary>
    /// The calendar a locale itself uses, as <see cref="ICldrProvider.GetDefaultCalendar"/> answers it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It used to be read off <c>CultureInfo.Calendar</c> and mapped by .NET calendar class, which no host
    /// could correct and which is coarser than the data: <see cref="System.Globalization.HijriCalendar"/> and
    /// <see cref="System.Globalization.UmAlQuraCalendar"/> are one .NET type each and were both answered
    /// <c>"islamic"</c>, so <c>ar-SA</c> could not resolve to the <c>islamic-umalqura</c> that CLDR's
    /// <c>calendarPreferenceData</c> then put first for <c>SA</c>, even though Jint knows that calendar and an
    /// explicit option resolves to it. (CLDR 46 put <c>gregorian</c> first for <c>SA</c>, and the CLDR 48.2
    /// data the shipped provider reads now answers <c>"gregory"</c> there.)
    /// </para>
    /// <para>
    /// An answer the engine does not answer for is discarded rather than resolved to: the specification
    /// builds <c>keyLocaleData</c> out of the calendars the implementation supports, so a provider naming one
    /// outside that list has named something that is not in the list at all.
    /// </para>
    /// </remarks>
    private string GetDefaultCalendarForLocale(string locale)
    {
        var preferred = _engine.Options.Intl.CldrProvider.GetDefaultCalendar(locale);
        if (preferred is null)
        {
            return "gregory";
        }

        return AvailableCalendars.ResolveForDateTimeFormat(_engine, preferred) ?? "gregory";
    }

    /// <summary>
    /// Builds the resolved locale string, including only the unicode extensions that should be preserved.
    /// </summary>
    private static string BuildResolvedLocale(string baseLocale,
        string? calendar, string? hourCycle, string? numberingSystem)
    {
        // If no extensions to preserve, return base locale (without any extensions)
        if (calendar == null && hourCycle == null && numberingSystem == null)
        {
            return baseLocale;
        }

        // Build the unicode extension string
        var extensions = new List<string>();

        // Extensions are added in alphabetical order by key
        if (calendar != null)
        {
            extensions.Add($"ca-{calendar}");
        }
        if (hourCycle != null)
        {
            extensions.Add($"hc-{hourCycle}");
        }
        if (numberingSystem != null)
        {
            extensions.Add($"nu-{numberingSystem}");
        }

        if (extensions.Count == 0)
        {
            return baseLocale;
        }

        return $"{baseLocale}-u-{string.Join('-', extensions)}";
    }
}
