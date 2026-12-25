using System.Buffers;
using System.Globalization;
using Jint.Native.Function;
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

    // Supported calendars per ECMA-402 and Unicode CLDR
    private static readonly StringSearchValues SupportedCalendars = new(
    [
        "buddhist", "chinese", "coptic", "dangi", "ethioaa", "ethiopic",
        "gregory", "hebrew", "indian", "islamic", "islamic-civil", "islamic-rgsa",
        "islamic-tbla", "islamic-umalqura", "iso8601", "japanese", "persian", "roc"
    ], StringComparison.Ordinal);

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

        if (calendarOption != null)
        {
            // Option provided - validate and canonicalize
            var canonicalizedOption = CanonicalizeCalendar(calendarOption);
            if (IsValidCalendar(canonicalizedOption))
            {
                // Valid option - it overrides extension
                calendar = canonicalizedOption;
                // If option matches extension, preserve the extension
                preserveCalendarExt = extCalendar != null && string.Equals(calendar, CanonicalizeCalendar(extCalendar), StringComparison.Ordinal);
            }
            else if (extCalendar != null && IsValidCalendar(CanonicalizeCalendar(extCalendar)))
            {
                // Invalid option, but valid extension - use extension
                calendar = CanonicalizeCalendar(extCalendar);
                preserveCalendarExt = true;
            }
            else
            {
                // Both invalid - use default
                calendar = null;
            }
        }
        else if (extCalendar != null)
        {
            // No option, check if extension is valid
            var canonicalizedExt = CanonicalizeCalendar(extCalendar);
            if (IsValidCalendar(canonicalizedExt))
            {
                calendar = canonicalizedExt;
                preserveCalendarExt = true;
            }
            else
            {
                calendar = null;
            }
        }
        else
        {
            calendar = null;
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
            string? validatedOption = null;
            foreach (var ns in supported)
            {
                if (string.Equals(ns, nsOptionStr, StringComparison.OrdinalIgnoreCase))
                {
                    validatedOption = ns;
                    break;
                }
            }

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
                string? validatedExt = null;
                foreach (var ns in supported)
                {
                    if (string.Equals(ns, extNumberingSystem, StringComparison.OrdinalIgnoreCase))
                    {
                        validatedExt = ns;
                        break;
                    }
                }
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
            numberingSystem = null;
            foreach (var ns in supported)
            {
                if (string.Equals(ns, extNumberingSystem, StringComparison.OrdinalIgnoreCase))
                {
                    numberingSystem = ns;
                    preserveNumberingSystemExt = true;
                    break;
                }
            }
        }
        else
        {
            numberingSystem = null;
        }

        // If no user-supplied numberingSystem and no Unicode extension, fall back to the locale's
        // default per CLDR (e.g. ar-EG → arab). The provider returns null when it has no opinion;
        // in that case we leave numberingSystem null and the formatter uses Latin digits.
        if (numberingSystem is null)
        {
            var localeDefault = _engine.Options.Intl.CldrProvider.GetDefaultNumberingSystem(resolvedLocale);
            if (localeDefault is not null && !string.Equals(localeDefault, "latn", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var ns in supported)
                {
                    if (string.Equals(ns, localeDefault, StringComparison.OrdinalIgnoreCase))
                    {
                        numberingSystem = ns;
                        break;
                    }
                }
            }
        }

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
                if (hour12.Value)
                {
                    var lang = IntlUtilities.GetLanguageSubtag(resolvedLocale).ToLowerInvariant();
                    hourCycle = string.Equals(lang, "ja", StringComparison.Ordinal) ? "h11" : "h12";
                }
                else
                {
                    hourCycle = "h23";
                }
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

        // Step 37: Get formatMatcher option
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

        // Resolve default calendar from locale if not explicitly specified
        // Per ECMA-402, the calendar is always resolved - defaults to "gregory" for most locales
        calendar ??= GetDefaultCalendarForLocale(culture);

        // https://tc39.es/ecma402/#sec-formatdatetimepattern step 13 takes the field values from
        // dateTimeFormat.[[Calendar]] — the calendar resolvedOptions() reports — and JsDateTimeFormat is
        // where that calendar is applied, by ResolveCalendarFieldsForFormatting, working from a proleptic
        // Gregorian DateTime. A DateTimeFormatInfo whose own Calendar is not Gregorian would apply a second
        // one underneath, so this formatter's copy is pinned to Gregorian first and the resolved calendar
        // stays the only one anything converts to.
        if (TryPinGregorianCalendar(dateTimeFormatInfo, culture))
        {
            // The culture IntlUtilities hands out is read-only and shared process-wide, so this formatter
            // formats through a clone carrying its own DateTimeFormatInfo.
            culture = (CultureInfo) culture.Clone();
            culture.DateTimeFormat = dateTimeFormatInfo;
        }

        return new JsDateTimeFormat(
            _engine,
            proto,
            resolvedLocale,
            calendar,
            numberingSystem,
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
            culture);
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
    /// Points one formatter's <see cref="DateTimeFormatInfo"/> at the culture's Gregorian calendar, so that
    /// .NET writes proleptic Gregorian fields and the resolved calendar is the only one applied.
    /// </summary>
    /// <remarks>
    /// <see cref="DateTimeFormatInfo.Calendar"/> accepts only a calendar the culture lists, and a culture
    /// can offer more than one <see cref="GregorianCalendarTypes"/>, so the instance comes from
    /// <see cref="CultureInfo.OptionalCalendars"/> rather than being constructed. A culture offering none is
    /// left alone: the wrong date is better than no formatter at all.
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
    /// Gets the default calendar for a locale. Per ECMA-402, most locales use "gregory".
    /// Japanese locale uses "japanese", Thai uses "buddhist", etc.
    /// </summary>
    internal static string GetDefaultCalendarForLocale(CultureInfo culture)
    {
        var calendarName = culture.Calendar.GetType().Name;
        return calendarName switch
        {
            "JapaneseCalendar" => "japanese",
            "ThaiBuddhistCalendar" => "buddhist",
            "KoreanCalendar" => "korean",
            "TaiwanCalendar" => "roc",
            "UmAlQuraCalendar" => "islamic-umalqura",
            "HijriCalendar" => "islamic",
            "HebrewCalendar" => "hebrew",
            "PersianCalendar" => "persian",
            _ => "gregory"
        };
    }

    /// <summary>
    /// Checks if the given calendar is supported.
    /// </summary>
    private static bool IsValidCalendar(string? calendar)
    {
        return calendar != null && SupportedCalendars.Contains(calendar);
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

    /// <summary>
    /// Canonicalizes calendar names per ECMA-402.
    /// Converts deprecated/alias names to their canonical forms.
    /// Per ECMA-402, "islamic" and "islamic-rgsa" should fallback to a valid calendar
    /// from AvailableCalendars (like "islamic-civil").
    /// </summary>
    private static string? CanonicalizeCalendar(string? calendar)
    {
        if (calendar == null)
        {
            return null;
        }

        // Calendar alias and fallback mappings per Unicode CLDR and ECMA-402
        return calendar.ToLowerInvariant() switch
        {
            "ethiopic-amete-alem" => "ethioaa",
            "islamicc" => "islamic-civil",
            // Per ECMA-402 §11.1.2, "islamic" and "islamic-rgsa" are deprecated
            // and should fallback to a valid calendar from AvailableCalendars
            "islamic" => "islamic-civil",
            "islamic-rgsa" => "islamic-civil",
            _ => calendar.ToLowerInvariant()
        };
    }
}
