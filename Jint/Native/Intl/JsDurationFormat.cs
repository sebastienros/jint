using System.Globalization;
using System.Text;
using Jint.Native.Object;

namespace Jint.Native.Intl;

/// <summary>
/// https://tc39.es/proposal-intl-duration-format/
/// Represents an Intl.DurationFormat instance for locale-aware duration formatting.
/// </summary>
internal sealed class JsDurationFormat : ObjectInstance
{
    private JsListFormat? _listFormat;

    internal JsDurationFormat(
        Engine engine,
        ObjectInstance prototype,
        string locale,
        string style,
        string numberingSystem,
        CultureInfo cultureInfo,
        string yearsStyle,
        string monthsStyle,
        string weeksStyle,
        string daysStyle,
        string hoursStyle,
        string minutesStyle,
        string secondsStyle,
        string millisecondsStyle,
        string microsecondsStyle,
        string nanosecondsStyle,
        string yearsDisplay,
        string monthsDisplay,
        string weeksDisplay,
        string daysDisplay,
        string hoursDisplay,
        string minutesDisplay,
        string secondsDisplay,
        string millisecondsDisplay,
        string microsecondsDisplay,
        string nanosecondsDisplay,
        int? fractionalDigits) : base(engine)
    {
        _prototype = prototype;
        Locale = locale;
        Style = style;
        NumberingSystem = numberingSystem;
        CultureInfo = cultureInfo;

        YearsStyle = yearsStyle;
        MonthsStyle = monthsStyle;
        WeeksStyle = weeksStyle;
        DaysStyle = daysStyle;
        HoursStyle = hoursStyle;
        MinutesStyle = minutesStyle;
        SecondsStyle = secondsStyle;
        MillisecondsStyle = millisecondsStyle;
        MicrosecondsStyle = microsecondsStyle;
        NanosecondsStyle = nanosecondsStyle;

        YearsDisplay = yearsDisplay;
        MonthsDisplay = monthsDisplay;
        WeeksDisplay = weeksDisplay;
        DaysDisplay = daysDisplay;
        HoursDisplay = hoursDisplay;
        MinutesDisplay = minutesDisplay;
        SecondsDisplay = secondsDisplay;
        MillisecondsDisplay = millisecondsDisplay;
        MicrosecondsDisplay = microsecondsDisplay;
        NanosecondsDisplay = nanosecondsDisplay;

        FractionalDigits = fractionalDigits;
    }

    /// <summary>
    /// Gets the CLDR provider from engine options.
    /// </summary>
    private ICldrProvider CldrProvider => _engine.Options.Intl.CldrProvider;

    /// <summary>
    /// The locale used for formatting.
    /// </summary>
    internal string Locale { get; }

    /// <summary>
    /// The style: "long", "short", "narrow", or "digital".
    /// </summary>
    internal string Style { get; }

    /// <summary>
    /// The numbering system.
    /// </summary>
    internal string NumberingSystem { get; }

    /// <summary>
    /// The .NET CultureInfo for locale-specific formatting.
    /// </summary>
    internal CultureInfo CultureInfo { get; }

    // Unit styles
    internal string YearsStyle { get; }
    internal string MonthsStyle { get; }
    internal string WeeksStyle { get; }
    internal string DaysStyle { get; }
    internal string HoursStyle { get; }
    internal string MinutesStyle { get; }
    internal string SecondsStyle { get; }
    internal string MillisecondsStyle { get; }
    internal string MicrosecondsStyle { get; }
    internal string NanosecondsStyle { get; }

    // Unit displays
    internal string YearsDisplay { get; }
    internal string MonthsDisplay { get; }
    internal string WeeksDisplay { get; }
    internal string DaysDisplay { get; }
    internal string HoursDisplay { get; }
    internal string MinutesDisplay { get; }
    internal string SecondsDisplay { get; }
    internal string MillisecondsDisplay { get; }
    internal string MicrosecondsDisplay { get; }
    internal string NanosecondsDisplay { get; }

    // Fractional digits for sub-second units
    internal int? FractionalDigits { get; }

    /// <summary>
    /// <paramref name="value"/> as the NumberFormat of a unit that is not numeric, which keeps the default
    /// <c>useGrouping</c>, writes it: https://tc39.es/ecma402/#sec-partitiondurationformatpattern
    /// </summary>
    private string Grouped(long value)
    {
        var digits = value.ToString(CultureInfo.InvariantCulture);
        return JsNumberFormat.GroupsUnderAuto(Locale, digits.Length) ? value.ToString("N0", CultureInfo) : digits;
    }

    /// <summary>
    /// <see cref="Grouped(long)"/> for a value with a fraction of up to nine digits, trailing zeros trimmed.
    /// </summary>
    private string GroupedWithFraction(double value)
    {
        var integerDigits = ((long) value).ToString(CultureInfo.InvariantCulture).Length;
        return value.ToString(JsNumberFormat.GroupsUnderAuto(Locale, integerDigits) ? "#,##0.#########" : "0.#########", CultureInfo);
    }

    /// <summary>
    /// Formats a duration object.
    /// </summary>
    /// <remarks>
    /// https://tc39.es/ecma402/#sec-partitiondurationformatpattern writes every number of a duration with a
    /// <c>NumberFormat</c> of this formatter's numbering system. The string is assembled first and its digits are
    /// rewritten once: no unit name carries a digit.
    /// </remarks>
    internal string Format(DurationRecord duration)
    {
        var isDigital = string.Equals(Style, "digital", StringComparison.Ordinal);

        var formatted = isDigital ? FormatDigital(duration) : FormatNonDigital(duration);

        return Data.NumberingSystemData.TransliterateDigits(formatted, NumberingSystem);
    }

    private string FormatDigital(DurationRecord duration)
    {
        var parts = new List<string>();

        // Check if the duration is negative
        var isNegative = duration.Years < 0 || duration.Months < 0 || duration.Weeks < 0 ||
                        duration.Days < 0 || duration.Hours < 0 || duration.Minutes < 0 ||
                        duration.Seconds < 0 || duration.Milliseconds < 0 ||
                        duration.Microseconds < 0 || duration.Nanoseconds < 0;
        var displayNegativeSign = isNegative;

        // For digital style, years/months/weeks/days are formatted with unit labels using "short" style
        // Per Table 1 in spec, digital style uses "short" for date units
        // Date units use grouping (thousand separators) and proper pluralization
        void AddDateUnitIfNeeded(double value, string display, string unitName)
        {
            if (value == 0 && !string.Equals(display, "always", StringComparison.Ordinal))
            {
                return;
            }

            var number = Grouped((long) System.Math.Abs(value));
            var prefix = displayNegativeSign ? "-" : "";
            displayNegativeSign = false;

            parts.Add(GetUnitPattern(unitName, "short", number).Replace("{0}", prefix + number));
        }

        // Add date units with their unit names (per Table 1, digital style uses "short")
        AddDateUnitIfNeeded(duration.Years, YearsDisplay, "year");
        AddDateUnitIfNeeded(duration.Months, MonthsDisplay, "month");
        AddDateUnitIfNeeded(duration.Weeks, WeeksDisplay, "week");
        AddDateUnitIfNeeded(duration.Days, DaysDisplay, "day");

        // Now format the digital time part (HH:MM:SS.fff)
        var sb = new StringBuilder();

        var hours = System.Math.Abs(duration.Hours);
        var minutes = System.Math.Abs(duration.Minutes);
        var seconds = System.Math.Abs(duration.Seconds);
        var milliseconds = System.Math.Abs(duration.Milliseconds);
        var microseconds = System.Math.Abs(duration.Microseconds);
        var nanoseconds = System.Math.Abs(duration.Nanoseconds);

        // Convert sub-second units to total seconds (milliseconds add to seconds, not just fractional)
        // Per spec: sub-second units are converted to fractional seconds
        var totalSubSeconds = milliseconds / 1000.0 + microseconds / 1_000_000.0 + nanoseconds / 1_000_000_000.0;
        var totalSeconds = seconds + totalSubSeconds;
        var wholeSeconds = (long) System.Math.Floor(totalSeconds);
        var fractionalPart = totalSeconds - wholeSeconds;

        // Add negative sign if this is the first displayed element
        if (displayNegativeSign)
        {
            sb.Append('-');
            displayNegativeSign = false;
        }

        // Add hours if non-zero or if hoursDisplay is "always"
        var showHours = duration.Hours != 0 || string.Equals(HoursDisplay, "always", StringComparison.Ordinal);

        if (showHours)
        {
            sb.Append((long) hours);
            sb.Append(':');
        }

        // Minutes always 2-digit in digital style
        sb.Append(((long) minutes).ToString("D2", CultureInfo.InvariantCulture));

        sb.Append(':');
        // Seconds: 2-digit only if less than 100, otherwise use actual digits (no grouping)
        if (wholeSeconds < 100)
        {
            sb.Append(wholeSeconds.ToString("D2", CultureInfo.InvariantCulture));
        }
        else
        {
            sb.Append(wholeSeconds);
        }

        // Add fractional seconds if needed
        if (fractionalPart > 0 || FractionalDigits.HasValue)
        {
            if (FractionalDigits.HasValue)
            {
                var digits = FractionalDigits.Value;
                if (digits > 0)
                {
                    // Format fractional part with specified number of digits
                    var formatStr = "F" + digits;
                    var fractionalStr = fractionalPart.ToString(formatStr, CultureInfo.InvariantCulture);
                    // Remove leading "0" to get just ".xxx"
                    sb.Append(fractionalStr.AsSpan(1));
                }
            }
            else if (fractionalPart > 0)
            {
                // Format fractional part, trimming trailing zeros
                // Convert to string with enough precision, then trim
                var fractionalStr = fractionalPart.ToString("F9", CultureInfo.InvariantCulture);
                // Remove leading "0" and trailing zeros (e.g., "0.567000000" -> ".567")
                var startIndex = 1; // Skip the leading "0"
                var endIndex = fractionalStr.Length;
                while (endIndex > startIndex && fractionalStr[endIndex - 1] == '0')
                {
                    endIndex--;
                }
                if (endIndex > startIndex + 1) // More than just "."
                {
                    sb.Append(fractionalStr.AsSpan(startIndex, endIndex - startIndex));
                }
            }
        }

        parts.Add(sb.ToString());

        return ListFormat.Format(parts.ToArray());
    }

    private string FormatNonDigital(DurationRecord duration)
    {
        var parts = new List<string>();

        // Check if the duration is negative (any non-zero component is negative)
        var isNegative = duration.Years < 0 || duration.Months < 0 || duration.Weeks < 0 ||
                        duration.Days < 0 || duration.Hours < 0 || duration.Minutes < 0 ||
                        duration.Seconds < 0 || duration.Milliseconds < 0 ||
                        duration.Microseconds < 0 || duration.Nanoseconds < 0;

        // Track whether we've shown the negative sign yet
        var displayNegativeSign = isNegative;

        void AddUnitIfNeeded(double value, string display, string unitName, string unitStyle)
        {
            if (!ShouldShowUnit(value, display))
            {
                return;
            }

            // Use absolute value for the number, handle sign separately
            var absValue = System.Math.Abs(value);

            // Format using CLDR provider
            string formatted;
            if (displayNegativeSign)
            {
                displayNegativeSign = false;
                var prefix = value == 0 ? "-" : (value < 0 ? "-" : "");
                formatted = FormatUnitWithCldr(absValue, unitName, unitStyle, prefix);
            }
            else
            {
                formatted = FormatUnitWithCldr(absValue, unitName, unitStyle, "");
            }

            parts.Add(formatted);
        }

        string FormatUnitWithCldr(double absValue, string unitName, string unitStyle, string prefix)
        {
            var number = Grouped((long) absValue);
            return GetUnitPattern(unitName, unitStyle, number).Replace("{0}", prefix + number);
        }

        void AddSubSecondUnitIfNeeded(double value, string display, string unitName, string unitStyle)
        {
            if (!ShouldShowUnit(value, display))
            {
                return;
            }

            // Sub-second units use the same CLDR provider logic as regular units
            var absValue = System.Math.Abs(value);

            string formatted;
            if (displayNegativeSign)
            {
                displayNegativeSign = false;
                var prefix = value == 0 ? "-" : (value < 0 ? "-" : "");
                formatted = FormatUnitWithCldr(absValue, unitName, unitStyle, prefix);
            }
            else
            {
                formatted = FormatUnitWithCldr(absValue, unitName, unitStyle, "");
            }

            parts.Add(formatted);
        }

        // Years
        AddUnitIfNeeded(duration.Years, YearsDisplay, "year", YearsStyle);

        // Months
        AddUnitIfNeeded(duration.Months, MonthsDisplay, "month", MonthsStyle);

        // Weeks
        AddUnitIfNeeded(duration.Weeks, WeeksDisplay, "week", WeeksStyle);

        // Days
        AddUnitIfNeeded(duration.Days, DaysDisplay, "day", DaysStyle);

        // Check if we need to format time units numerically (with : separators)
        var hoursIsNumeric = IsNumericStyle(HoursStyle);
        var minutesIsNumeric = IsNumericStyle(MinutesStyle);
        var secondsIsNumeric = IsNumericStyle(SecondsStyle);

        // Check if there are any non-zero sub-second units
        var hasSubSeconds = ShouldShowUnit(duration.Milliseconds, MillisecondsDisplay) ||
                           ShouldShowUnit(duration.Microseconds, MicrosecondsDisplay) ||
                           ShouldShowUnit(duration.Nanoseconds, NanosecondsDisplay);

        // Format hours with unit labels if not numeric
        if (!hoursIsNumeric)
        {
            AddUnitIfNeeded(duration.Hours, HoursDisplay, "hour", HoursStyle);
        }

        // Determine if we should format minutes/seconds numerically
        // Numeric mode starts when hours is numeric, or when minutes is numeric
        var formatTimeNumerically = hoursIsNumeric || minutesIsNumeric;

        // Track whether sub-seconds were consumed as fractional seconds
        var subSecondsConsumed = false;

        if (formatTimeNumerically)
        {
            // Format time units with : separators
            var sb = new StringBuilder();

            // Add negative sign if needed (only if hours wasn't already shown)
            if (displayNegativeSign && hoursIsNumeric)
            {
                sb.Append('-');
                displayNegativeSign = false;
            }

            var hours = System.Math.Abs(duration.Hours);
            var minutes = System.Math.Abs(duration.Minutes);
            var seconds = System.Math.Abs(duration.Seconds);
            var milliseconds = System.Math.Abs(duration.Milliseconds);
            var microseconds = System.Math.Abs(duration.Microseconds);
            var nanoseconds = System.Math.Abs(duration.Nanoseconds);

            // Determine which time units should be shown
            // Note: numeric style only affects HOW units are formatted (with :), not WHETHER they are shown
            // Cascade rule: later units pull in earlier numeric units ONLY if the earlier unit is shown
            var shouldShowHoursBase = ShouldShowUnit(duration.Hours, HoursDisplay);

            // When hours is shown and there are sub-seconds, cascade to show minutes and seconds
            // to format sub-seconds as fractional seconds (e.g., "1:00:00.001")
            var showSecondsBase = ShouldShowUnit(duration.Seconds, SecondsDisplay);
            var showSeconds = showSecondsBase || (shouldShowHoursBase && hasSubSeconds);

            // Minutes cascades from hours (to maintain h:mm:ss format) only if hours is also shown
            var showMinutesBase = ShouldShowUnit(duration.Minutes, MinutesDisplay);
            var showMinutes = showMinutesBase ||
                             (minutesIsNumeric && showSeconds && shouldShowHoursBase);
            var showHours = hoursIsNumeric && shouldShowHoursBase;

            if (showHours)
            {
                if (string.Equals(HoursStyle, "2-digit", StringComparison.Ordinal))
                {
                    sb.Append(((long) hours).ToString("D2", CultureInfo.InvariantCulture));
                }
                else
                {
                    sb.Append((long) hours);
                }

                if (showMinutes || showSeconds)
                {
                    sb.Append(':');
                }
            }

            if (showMinutes)
            {
                // Add negative sign before minutes if this is the first numeric unit
                if (displayNegativeSign && !showHours)
                {
                    sb.Append('-');
                    displayNegativeSign = false;
                }

                // Minutes are 2-digit when following hours or when minutes style is 2-digit
                if (showHours || string.Equals(MinutesStyle, "2-digit", StringComparison.Ordinal))
                {
                    sb.Append(((long) minutes).ToString("D2", CultureInfo.InvariantCulture));
                }
                else
                {
                    sb.Append((long) minutes);
                }

                if (showSeconds)
                {
                    sb.Append(':');
                }
            }

            if (showSeconds)
            {
                // Seconds are 2-digit when following minutes or when seconds style is 2-digit
                if (showMinutes || string.Equals(SecondsStyle, "2-digit", StringComparison.Ordinal))
                {
                    sb.Append(((long) seconds).ToString("D2", CultureInfo.InvariantCulture));
                }
                else
                {
                    sb.Append((long) seconds);
                }

                // If in numeric format with hours showing, add sub-seconds as fractional part
                if (showHours && hasSubSeconds)
                {
                    var totalSubSeconds = milliseconds / 1000.0 + microseconds / 1_000_000.0 + nanoseconds / 1_000_000_000.0;
                    if (totalSubSeconds > 0 || FractionalDigits.HasValue)
                    {
                        if (FractionalDigits.HasValue)
                        {
                            var digits = FractionalDigits.Value;
                            if (digits > 0)
                            {
                                var formatStr = "F" + digits;
                                var fractionalStr = totalSubSeconds.ToString(formatStr, CultureInfo.InvariantCulture);
                                // Remove leading "0" to get just ".xxx"
                                sb.Append(fractionalStr.AsSpan(1));
                            }
                        }
                        else if (totalSubSeconds > 0)
                        {
                            // Format fractional part, trimming trailing zeros
                            var fractionalStr = totalSubSeconds.ToString("F9", CultureInfo.InvariantCulture);
                            // Remove leading "0" and trailing zeros
                            var startIndex = 1; // Skip the leading "0"
                            var endIndex = fractionalStr.Length;
                            while (endIndex > startIndex && fractionalStr[endIndex - 1] == '0')
                            {
                                endIndex--;
                            }
                            if (endIndex > startIndex + 1) // More than just "."
                            {
                                sb.Append(fractionalStr.AsSpan(startIndex, endIndex - startIndex));
                            }
                        }
                        subSecondsConsumed = true;
                    }
                }
            }

            if (sb.Length > 0 && (sb.Length > 1 || sb[0] != '-'))
            {
                parts.Add(sb.ToString());
            }
        }
        else
        {
            // Format minutes with unit labels (hours already handled above)
            AddUnitIfNeeded(duration.Minutes, MinutesDisplay, "minute", MinutesStyle);

            // Special case: when seconds is numeric but hours/minutes are not,
            // and there are no hours/minutes to display, format seconds as just a number
            if (secondsIsNumeric && !ShouldShowUnit(duration.Hours, HoursDisplay) && !ShouldShowUnit(duration.Minutes, MinutesDisplay))
            {
                // Format seconds (including sub-seconds) as a plain numeric value
                var seconds = System.Math.Abs(duration.Seconds);
                var milliseconds = System.Math.Abs(duration.Milliseconds);
                var microseconds = System.Math.Abs(duration.Microseconds);
                var nanoseconds = System.Math.Abs(duration.Nanoseconds);

                // Convert sub-seconds to total seconds
                var totalSubSeconds = milliseconds / 1000.0 + microseconds / 1_000_000.0 + nanoseconds / 1_000_000_000.0;
                var totalSeconds = seconds + totalSubSeconds;

                if (ShouldShowUnit(totalSeconds, SecondsDisplay) || totalSubSeconds > 0)
                {
                    var prefix = displayNegativeSign ? "-" : "";
                    if (displayNegativeSign)
                    {
                        displayNegativeSign = false;
                    }

                    // Format with truncation rounding per spec
                    string formatted;
                    if (FractionalDigits.HasValue)
                    {
                        var digits = FractionalDigits.Value;
                        // Truncate to specified digits
                        var multiplier = System.Math.Pow(10, digits);
                        var truncated = System.Math.Truncate(totalSeconds * multiplier) / multiplier;
                        if (digits > 0)
                        {
                            formatted = truncated.ToString($"F{digits}", CultureInfo.InvariantCulture);
                        }
                        else
                        {
                            formatted = ((long) truncated).ToString(CultureInfo.InvariantCulture);
                        }
                    }
                    else
                    {
                        // No fractional digits specified - use default formatting with trailing zeros trimmed
                        formatted = totalSeconds.ToString("0.#########", CultureInfo.InvariantCulture);
                    }

                    parts.Add($"{prefix}{formatted}");
                    subSecondsConsumed = true;
                }
            }
            else
            {
                // Format seconds with unit label
                AddUnitIfNeeded(duration.Seconds, SecondsDisplay, "second", SecondsStyle);
            }
        }

        // Only add sub-seconds with labels if they weren't consumed as fractional seconds
        if (!subSecondsConsumed)
        {
            // Check for fractional cascade: when a sub-second unit has "numeric" style,
            // the previous unit should include it as a fractional part
            var microsecondsIsNumeric = IsNumericStyle(MicrosecondsStyle);
            var nanosecondsIsNumeric = IsNumericStyle(NanosecondsStyle);

            // Helper to format a sub-second unit with fractional parts from subsequent units
            void AddSubSecondWithFractional(double value, string display, string unitName, string unitStyle,
                double fractionalValue, int fractionalDigits)
            {
                if (!ShouldShowUnit(value, display) && fractionalValue == 0)
                {
                    return;
                }

                // Up to 9 decimal places, trailing zeros trimmed
                var absValue = System.Math.Abs(value);
                var number = fractionalValue > 0 ? GroupedWithFraction(absValue + fractionalValue) : Grouped((long) absValue);

                var prefix = displayNegativeSign ? "-" : "";
                displayNegativeSign = false;

                parts.Add(GetUnitPattern(unitName, unitStyle, number).Replace("{0}", prefix + number));
            }

            var milliseconds = System.Math.Abs(duration.Milliseconds);
            var microseconds = System.Math.Abs(duration.Microseconds);
            var nanoseconds = System.Math.Abs(duration.Nanoseconds);

            // Case 1: microseconds is numeric - milliseconds gets fractional part from micro+nano
            if (microsecondsIsNumeric && !IsNumericStyle(MillisecondsStyle))
            {
                // Milliseconds includes microseconds and nanoseconds as fractional part
                // e.g., 444 ms + 55 μs + 6 ns = 444.055006 ms
                var fractionalPart = microseconds / 1000.0 + nanoseconds / 1_000_000.0;
                AddSubSecondWithFractional(duration.Milliseconds, MillisecondsDisplay, "millisecond", MillisecondsStyle,
                    fractionalPart, 9);
                // Skip microseconds and nanoseconds - they're consumed
            }
            // Case 2: nanoseconds is numeric but microseconds is not - microseconds gets fractional from nano
            else if (nanosecondsIsNumeric && !microsecondsIsNumeric && !IsNumericStyle(MillisecondsStyle))
            {
                // Milliseconds formatted normally
                AddSubSecondUnitIfNeeded(duration.Milliseconds, MillisecondsDisplay, "millisecond", MillisecondsStyle);

                // Microseconds includes nanoseconds as fractional part
                // e.g., 55 μs + 6 ns = 55.006 μs
                var fractionalPart = nanoseconds / 1000.0;
                AddSubSecondWithFractional(duration.Microseconds, MicrosecondsDisplay, "microsecond", MicrosecondsStyle,
                    fractionalPart, 9);
                // Skip nanoseconds - they're consumed
            }
            // Case 3: No fractional cascade - format all sub-seconds normally
            else
            {
                // Milliseconds
                AddSubSecondUnitIfNeeded(duration.Milliseconds, MillisecondsDisplay, "millisecond", MillisecondsStyle);

                // Microseconds
                AddSubSecondUnitIfNeeded(duration.Microseconds, MicrosecondsDisplay, "microsecond", MicrosecondsStyle);

                // Nanoseconds
                AddSubSecondUnitIfNeeded(duration.Nanoseconds, NanosecondsDisplay, "nanosecond", NanosecondsStyle);
            }
        }

        if (parts.Count == 0)
        {
            // If all units are zero and their display is "auto", return empty string
            // Only show "0 seconds" if at least one unit has display "always"
            if (HasAnyAlwaysDisplay())
            {
                return GetUnitPattern("second", SecondsStyle, "0").Replace("{0}", "0");
            }
            return "";
        }

        return ListFormat.Format(parts.ToArray());
    }

    /// <summary>
    /// The list the units of a duration make: https://tc39.es/ecma402/#sec-listformatparts
    /// </summary>
    private JsListFormat ListFormat
    {
        get
        {
            if (_listFormat is null)
            {
                var options = OrdinaryObjectCreate(_engine, null);
                options.CreateDataPropertyOrThrow("type", "unit");
                options.CreateDataPropertyOrThrow("style", Style is "digital" ? "short" : Style);

                var constructor = _engine.Realm.Intrinsics.ListFormat;
                _listFormat = (JsListFormat) constructor.Construct([new JsString(Locale), options], constructor);
            }

            return _listFormat;
        }
    }

    /// <summary>
    /// Writes the separators between the units into the parts that stand for them. They depend on how many units there are, so
    /// this comes after the last unit.
    /// </summary>
    private void WriteSeparators(JsArray parts, List<uint> indexes)
    {
        var separators = ListFormat.GetSeparators(indexes.Count + 1);
        for (var i = 0; i < separators.Length; i++)
        {
            ((ObjectInstance) parts[indexes[i]]).Set("value", separators[i]);
        }
    }

    private static bool IsNumericStyle(string style)
        => string.Equals(style, "numeric", StringComparison.Ordinal) || string.Equals(style, "2-digit", StringComparison.Ordinal);

    private static bool ShouldShowUnit(double value, string display)
    {
        if (string.Equals(display, "always", StringComparison.Ordinal))
        {
            return true;
        }
        // "auto" - only show if non-zero
        return value != 0;
    }

    private bool HasAnyAlwaysDisplay()
    {
        return string.Equals(YearsDisplay, "always", StringComparison.Ordinal) ||
               string.Equals(MonthsDisplay, "always", StringComparison.Ordinal) ||
               string.Equals(WeeksDisplay, "always", StringComparison.Ordinal) ||
               string.Equals(DaysDisplay, "always", StringComparison.Ordinal) ||
               string.Equals(HoursDisplay, "always", StringComparison.Ordinal) ||
               string.Equals(MinutesDisplay, "always", StringComparison.Ordinal) ||
               string.Equals(SecondsDisplay, "always", StringComparison.Ordinal) ||
               string.Equals(MillisecondsDisplay, "always", StringComparison.Ordinal) ||
               string.Equals(MicrosecondsDisplay, "always", StringComparison.Ordinal) ||
               string.Equals(NanosecondsDisplay, "always", StringComparison.Ordinal);
    }

    /// <summary>
    /// Rewrites one part's value in this formatter's numbering system, for the part types a NumberFormat
    /// would have produced under https://tc39.es/ecma402/#sec-partitiondurationformatpattern. A unit name and
    /// a literal are not numbers and keep their own digits, whatever they turn out to be.
    /// </summary>
    private string TransliterateNumericPart(string type, string value)
    {
        return type switch
        {
            "integer" or "fraction" or "decimal" or "group" => Data.NumberingSystemData.TransliterateDigits(value, NumberingSystem),
            _ => value
        };
    }

    /// <summary>
    /// Formats a duration object and returns parts.
    /// </summary>
    internal JsArray FormatToParts(Engine engine, DurationRecord duration)
    {
        var isDigital = string.Equals(Style, "digital", StringComparison.Ordinal);

        if (isDigital)
        {
            return FormatToPartsDigital(engine, duration);
        }

        return FormatToPartsNonDigital(engine, duration);
    }

    private JsArray FormatToPartsDigital(Engine engine, DurationRecord duration)
    {
        var result = new JsArray(engine);
        var separators = new List<uint>();
        uint index = 0;

        // Check if the duration is negative
        var isNegative = duration.Years < 0 || duration.Months < 0 || duration.Weeks < 0 ||
                        duration.Days < 0 || duration.Hours < 0 || duration.Minutes < 0 ||
                        duration.Seconds < 0 || duration.Milliseconds < 0 ||
                        duration.Microseconds < 0 || duration.Nanoseconds < 0;
        var displayNegativeSign = isNegative;

        // Use absolute values for formatting
        var years = System.Math.Abs(duration.Years);
        var months = System.Math.Abs(duration.Months);
        var weeks = System.Math.Abs(duration.Weeks);
        var days = System.Math.Abs(duration.Days);
        var hours = System.Math.Abs(duration.Hours);
        var minutes = System.Math.Abs(duration.Minutes);
        var seconds = System.Math.Abs(duration.Seconds);
        var milliseconds = System.Math.Abs(duration.Milliseconds);
        var microseconds = System.Math.Abs(duration.Microseconds);
        var nanoseconds = System.Math.Abs(duration.Nanoseconds);

        // Convert sub-second units to total seconds
        var totalSubSeconds = milliseconds / 1000.0 + microseconds / 1_000_000.0 + nanoseconds / 1_000_000_000.0;
        var totalSeconds = seconds + totalSubSeconds;
        var wholeSeconds = (long) System.Math.Floor(totalSeconds);
        var fractionalPart = totalSeconds - wholeSeconds;

        void AddPart(string type, string value, string? unit = null)
        {
            var part = OrdinaryObjectCreate(engine, engine.Realm.Intrinsics.Object.PrototypeObject);
            part.Set("type", type);
            part.Set("value", TransliterateNumericPart(type, value));
            if (unit != null)
            {
                part.Set("unit", unit);
            }
            result.SetIndexValue(index++, part, updateLength: true);
        }

        // Helper to add date unit parts (for years, months, weeks, days in digital style)
        void AddDateUnitParts(double value, string display, string unitName)
        {
            if (value == 0 && !string.Equals(display, "always", StringComparison.Ordinal))
            {
                return;
            }

            // Add separator if not first
            if (index > 0)
            {
                separators.Add(index);
                AddPart("literal", "");
            }

            AddUnitPatternParts((long) value, unitName, "short", displayNegativeSign, AddPart);
            displayNegativeSign = false;
        }

        // Add date unit parts (digital style uses short form labels with proper pluralization)
        AddDateUnitParts(years, YearsDisplay, "year");
        AddDateUnitParts(months, MonthsDisplay, "month");
        AddDateUnitParts(weeks, WeeksDisplay, "week");
        AddDateUnitParts(days, DaysDisplay, "day");

        // Add separator before time portion if there were date units
        if (index > 0)
        {
            separators.Add(index);
            AddPart("literal", "");
        }

        // Add minus sign for time if negative and no date units were shown
        if (displayNegativeSign)
        {
            displayNegativeSign = false;
            AddPart("minusSign", "-", "hour");
        }

        // Hours
        var showHours = duration.Hours != 0 || string.Equals(HoursDisplay, "always", StringComparison.Ordinal);
        if (showHours)
        {
            AddPart("integer", ((long) hours).ToString(CultureInfo.InvariantCulture), "hour");
            AddPart("literal", ":");
        }

        // Minutes
        AddPart("integer", ((long) minutes).ToString("D2", CultureInfo.InvariantCulture), "minute");
        AddPart("literal", ":");

        // Seconds (whole part)
        if (wholeSeconds < 100)
        {
            AddPart("integer", wholeSeconds.ToString("D2", CultureInfo.InvariantCulture), "second");
        }
        else
        {
            AddPart("integer", wholeSeconds.ToString(CultureInfo.InvariantCulture), "second");
        }

        // Fractional seconds if needed
        if (fractionalPart > 0 || FractionalDigits.HasValue)
        {
            string? fractionStr = null;

            if (FractionalDigits.HasValue)
            {
                var digits = FractionalDigits.Value;
                if (digits > 0)
                {
                    var formatStr = "F" + digits;
                    var fractionalStr = fractionalPart.ToString(formatStr, CultureInfo.InvariantCulture);
                    // Remove leading "0" to get just the digits after decimal
                    fractionStr = fractionalStr.Substring(2); // Skip "0."
                }
            }
            else if (fractionalPart > 0)
            {
                var fractionalStr = fractionalPart.ToString("F9", CultureInfo.InvariantCulture);
                // Remove leading "0." and trailing zeros
                var startIndex = 2; // Skip "0."
                var endIndex = fractionalStr.Length;
                while (endIndex > startIndex && fractionalStr[endIndex - 1] == '0')
                {
                    endIndex--;
                }
                if (endIndex > startIndex)
                {
                    fractionStr = fractionalStr.Substring(startIndex, endIndex - startIndex);
                }
            }

            if (fractionStr is { Length: > 0 })
            {
                AddPart("decimal", ".", "second");
                AddPart("fraction", fractionStr, "second");
            }
        }

        WriteSeparators(result, separators);
        return result;
    }

    private JsArray FormatToPartsNonDigital(Engine engine, DurationRecord duration)
    {
        var result = new JsArray(engine);
        var separators = new List<uint>();
        uint index = 0;

        // Check if the duration is negative
        var isNegative = duration.Years < 0 || duration.Months < 0 || duration.Weeks < 0 ||
                        duration.Days < 0 || duration.Hours < 0 || duration.Minutes < 0 ||
                        duration.Seconds < 0 || duration.Milliseconds < 0 ||
                        duration.Microseconds < 0 || duration.Nanoseconds < 0;
        var displayNegativeSign = isNegative;

        void AddPart(string type, string value, string? unit = null)
        {
            var part = OrdinaryObjectCreate(engine, engine.Realm.Intrinsics.Object.PrototypeObject);
            part.Set("type", type);
            part.Set("value", TransliterateNumericPart(type, value));
            if (unit != null)
            {
                part.Set("unit", unit);
            }
            result.SetIndexValue(index++, part, updateLength: true);
        }

        void AddUnitParts(double unitValue, string unitName, string display, string unitStyle)
        {
            if (!ShouldShowUnit(unitValue, display))
            {
                return;
            }

            // Add separator if not first
            if (index > 0)
            {
                separators.Add(index);
                AddPart("literal", "");
            }

            // Use absolute value for formatting
            var absValue = System.Math.Abs(unitValue);

            if (!IsNumericStyle(unitStyle))
            {
                AddUnitPatternParts((long) absValue, unitName, unitStyle, displayNegativeSign, AddPart);
                displayNegativeSign = false;
                return;
            }

            // Add minus sign for first displayed unit of negative duration
            if (displayNegativeSign)
            {
                displayNegativeSign = false;
                AddPart("minusSign", "-", unitName);
            }

            // The numeric styles write a number that is not grouped and has no unit label
            var format = string.Equals(unitStyle, "2-digit", StringComparison.Ordinal) ? "D2" : "D";
            AddPart("integer", ((long) absValue).ToString(format, CultureInfo.InvariantCulture), unitName);
        }

        // Add parts for each unit
        AddUnitParts(duration.Years, "year", YearsDisplay, YearsStyle);
        AddUnitParts(duration.Months, "month", MonthsDisplay, MonthsStyle);
        AddUnitParts(duration.Weeks, "week", WeeksDisplay, WeeksStyle);
        AddUnitParts(duration.Days, "day", DaysDisplay, DaysStyle);
        AddUnitParts(duration.Hours, "hour", HoursDisplay, HoursStyle);
        AddUnitParts(duration.Minutes, "minute", MinutesDisplay, MinutesStyle);
        AddUnitParts(duration.Seconds, "second", SecondsDisplay, SecondsStyle);
        AddUnitParts(duration.Milliseconds, "millisecond", MillisecondsDisplay, MillisecondsStyle);
        AddUnitParts(duration.Microseconds, "microsecond", MicrosecondsDisplay, MicrosecondsStyle);
        AddUnitParts(duration.Nanoseconds, "nanosecond", NanosecondsDisplay, NanosecondsStyle);

        // If no parts, add zero seconds
        if (index == 0)
        {
            AddUnitPatternParts(0, "second", SecondsStyle, isNegative: false, AddPart);
        }

        WriteSeparators(result, separators);
        return result;
    }

    /// <summary>
    /// Adds the parts of a number with its unit, each with the name of the unit: what
    /// https://tc39.es/ecma402/#sec-partitiondurationformatpattern takes from the unit's NumberFormat.
    /// </summary>
    private void AddUnitPatternParts(long value, string unitName, string unitStyle, bool isNegative, Action<string, string, string?> addPart)
    {
        var number = new List<NumberFormatPart>();
        if (isNegative)
        {
            number.Add(new NumberFormatPart("minusSign", "-"));
        }

        var grouped = Grouped(value);
        AddGroupedIntegerParts(number, grouped);

        var parts = new List<NumberFormatPart>();
        JsNumberFormat.AddUnitPatternParts(parts, GetUnitPattern(unitName, unitStyle, grouped), number);
        foreach (var part in parts)
        {
            addPart(part.Type, part.Value, unitName);
        }
    }

    /// <summary>
    /// What <see cref="Grouped(long)"/> writes, as parts: each group separator between the integer parts it separates.
    /// </summary>
    private void AddGroupedIntegerParts(List<NumberFormatPart> parts, string grouped)
    {
        var separator = CultureInfo.NumberFormat.NumberGroupSeparator;
        var start = 0;
        while (separator.Length > 0 && grouped.IndexOf(separator, start, StringComparison.Ordinal) is var boundary and >= 0)
        {
            parts.Add(new NumberFormatPart("integer", grouped.Substring(start, boundary - start)));
            parts.Add(new NumberFormatPart("group", separator));
            start = boundary + separator.Length;
        }

        parts.Add(new NumberFormatPart("integer", grouped.Substring(start)));
    }

    /// <summary>
    /// The pattern of a unit around a number, <c>{0} days</c>: the provider's for the plural category of the number, or the
    /// English name where the provider has none.
    /// </summary>
    /// <param name="unitName">The unit, in the singular.</param>
    /// <param name="style">The style of the unit.</param>
    /// <param name="number">The number as it is written.</param>
    private string GetUnitPattern(string unitName, string style, string number)
    {
        // A provider knows three styles. A unit of a numeric style that is not part of a clock has its long name.
        var patterns = CldrProvider.GetUnitPatterns(Locale, unitName, IsNumericStyle(style) ? "long" : style);
        if (patterns is not null)
        {
            return patterns.For(Locale, number, CultureInfo.NumberFormat.NumberDecimalSeparator);
        }

        var name = GetEnglishUnitName(unitName, style, plural: !string.Equals(number, "1", StringComparison.Ordinal));
        return string.Equals(style, "narrow", StringComparison.Ordinal) ? "{0}" + name : "{0} " + name;
    }

    private static string GetEnglishUnitName(string unitName, string style, bool plural)
    {
        var isLong = string.Equals(style, "long", StringComparison.Ordinal);

        if (string.Equals(unitName, "millisecond", StringComparison.Ordinal))
        {
            return isLong ? (plural ? "milliseconds" : "millisecond") : "millisecond";
        }
        else if (string.Equals(unitName, "microsecond", StringComparison.Ordinal))
        {
            return isLong ? (plural ? "microseconds" : "microsecond") : "microsecond";
        }
        else if (string.Equals(unitName, "nanosecond", StringComparison.Ordinal))
        {
            return isLong ? (plural ? "nanoseconds" : "nanosecond") : "nanosecond";
        }

        return unitName;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    internal struct DurationRecord
    {
        public double Years;
        public double Months;
        public double Weeks;
        public double Days;
        public double Hours;
        public double Minutes;
        public double Seconds;
        public double Milliseconds;
        public double Microseconds;
        public double Nanoseconds;
    }
}
