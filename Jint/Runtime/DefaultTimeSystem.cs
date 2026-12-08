using System.Globalization;
using Jint.Native;
using Jint.Native.Date;

namespace Jint.Runtime;

public class DefaultTimeSystem : ITimeSystem
{
    private static readonly string[] _defaultFormats = ["yyyy-MM-dd", "yyyy-MM", "yyyy"];

    // Secondary formats partitioned by leading shape so inputs that cannot match a bucket
    // (e.g. "January 1 2001 00:00:00 +0000") skip TryParseExact instead of failing 27 format
    // comparisons in order. Order within each bucket preserves the original precedence.
    private static readonly string[] _hyphenSecondaryFormats =
    [
        "yyyy-MM-ddTHH:mm:ss.FFF",
        "yyyy-MM-ddTHH:mm:ss",
        "yyyy-MM-ddTHH:mm",
        "yyyy-M-dTH:m:s.FFFK",
        "yyyy-M-dTH:m:sK",
        "yyyy-M-dTH:mK",
        "yyyy-M-d H:m:s.FFFK",
        "yyyy-M-d H:m:sK",
        "yyyy-M-d H:mK",
        "yyyy-M-dK",
        "yyyy-MK",
        "yyyyK"
    ];

    private static readonly string[] _slashSecondaryFormats =
    [
        "yyyy/M/dTH:m:s.FFFK",
        "yyyy/M/dTH:m:sK",
        "yyyy/M/dTH:mK",
        "yyyy/M/d H:m:s.FFFK",
        "yyyy/M/d H:m:sK",
        "yyyy/M/d H:mK",
        "yyyy/M/dK",
        "yyyy/MK"
    ];

    private static readonly string[] _yearOffsetSecondaryFormats = ["yyyyK"];

    private static readonly string[] _clockSecondaryFormats = ["HH:mm:ss 'GMT'K"];

    // Formats used in DatePrototype toString methods (InvariantCulture ddd is always 3 ASCII letters).
    private static readonly string[] _weekdaySecondaryFormats =
    [
        "ddd MMM dd yyyy HH:mm:ss 'GMT'K",
        "ddd MMM dd yyyy"
    ];

    private static readonly string[] _timeOnlySecondaryFormats =
    [
        "THH:mm:ss.FFFK",
        "THH:mm:ssK",
        "THH:mmK",
        "THHK"
    ];

    private const long MillisecondsPerDay = 86_400_000;

    private readonly CultureInfo _parsingCulture;

    public DefaultTimeSystem(TimeZoneInfo timeZoneInfo, CultureInfo parsingCulture)
    {
        _parsingCulture = parsingCulture;
        DefaultTimeZone = timeZoneInfo;
    }

    public virtual DateTimeOffset GetUtcNow()
    {
        return DateTimeOffset.UtcNow;
    }

    public TimeZoneInfo DefaultTimeZone { get; }

    public virtual bool TryParse(string date, out long epochMilliseconds)
    {
        epochMilliseconds = long.MinValue;

        if (string.IsNullOrEmpty(date))
        {
            return false;
        }

        // A year DateTime has no room for is taken off the front and re-applied afterwards.
        var yearFieldLength = YearFieldBeyondDateTime(date);
        if (yearFieldLength != 0)
        {
            return TryParseSubstitutingTheYear(date, yearFieldLength, out epochMilliseconds);
        }

        return TryParseThroughDateTime(date, out epochMilliseconds);
    }

    /// <summary>
    /// The length of a leading year field <see cref="DateTime"/> cannot hold, or 0 when the string does
    /// not begin with one. https://tc39.es/ecma262/#sec-date-time-string-format writes the year as four
    /// digits or — per https://tc39.es/ecma262/#sec-expanded-years — a sign and six digits. DateTime
    /// covers years 1 through 9999, so what is out of its reach is every expanded year plus the one
    /// unsigned spelling that names year 0: "0000", which the grammar admits and which means 1 BC.
    ///
    /// The character after the field has to be one the grammar puts there, which is what keeps the
    /// non-standard "0000/01/01" on the loose parser below, where it reads as year 2000 exactly as it
    /// does in V8.
    /// </summary>
    private static int YearFieldBeyondDateTime(string date)
    {
        int length;
        if (date[0] is '+' or '-')
        {
            length = 7;
            if (date.Length < length)
            {
                return 0;
            }

            for (var i = 1; i < length; i++)
            {
                if (!char.IsDigit(date[i]))
                {
                    return 0;
                }
            }
        }
        else if (date.StartsWith("0000", StringComparison.Ordinal))
        {
            length = 4;
        }
        else
        {
            return 0;
        }

        return date.Length == length || date[length] is '-' or 'T' ? length : 0;
    }

    /// <summary>
    /// Parses a date whose year is beyond <see cref="DateTime"/> by handing .NET the same string under a
    /// year it can hold and then moving the answer. The proleptic Gregorian calendar repeats every 400
    /// years, so a substitute congruent to the real year mod 400 has the same leap status, the same month
    /// lengths and the same weekdays: February 29 still parses, the substituted string is accepted on
    /// exactly the terms the original would have been, and the two instants end up a whole number of days
    /// apart. Landing the substitute in 2000-2399 also keeps it four digits wide, which is what every
    /// format string here expects.
    ///
    /// Deferring to the ordinary path is the point rather than a convenience. What the previous
    /// implementation got wrong was the UTC rules: it converted its parse to UTC and then read month, day
    /// and time back out to rebuild the date under the real year, which dropped the date-only-means-UTC
    /// rule and, when the offset crossed midnight, kept the target year beside the shifted month and day
    /// — so "+010000-01-01" came back as the last day of year 10000 rather than the first. Here the
    /// offset and the date-only rule are applied once, by the parser that already implements them, and
    /// only whole days are added afterwards.
    /// </summary>
    private bool TryParseSubstitutingTheYear(string date, int yearFieldLength, out long epochMilliseconds)
    {
        epochMilliseconds = long.MinValue;

        if (!int.TryParse(date.AsSpan(0, yearFieldLength), NumberStyles.Integer, CultureInfo.InvariantCulture, out var year))
        {
            return false;
        }

        if (year == 0 && date[0] == '-')
        {
            // https://tc39.es/ecma262/#sec-expanded-years: year 0 is considered positive, so "-000000" is
            // the one expanded year the grammar excludes. It is rejected outright rather than handed on,
            // because the loose parser below would read it as something else.
            return false;
        }

        var substituteYear = 2000 + (year % 400 + 400) % 400;
#pragma warning disable CA1845
        var substituteDate = substituteYear.ToString(CultureInfo.InvariantCulture) + date.Substring(yearFieldLength);
#pragma warning restore CA1845

        if (!TryParseThroughDateTime(substituteDate, out var substituteMilliseconds))
        {
            return false;
        }

        var dayShift = DatePrototype.MakeDay(year, 0, 1) - DatePrototype.MakeDay(substituteYear, 0, 1);
        if (!double.IsFinite(dayShift))
        {
            // MakeDay refuses a year beyond ±1,000,000, which no six-digit field can reach; the guard is
            // here so a future caller cannot turn NaN into a nonsense number of days.
            return false;
        }

        epochMilliseconds = substituteMilliseconds + (long) dayShift * MillisecondsPerDay;
        return true;
    }

    private bool TryParseThroughDateTime(string date, out long epochMilliseconds)
    {
        epochMilliseconds = long.MinValue;

        var startParen = date.IndexOf('(');
        if (startParen != -1)
        {
            // informative text
            date = date.Substring(0, startParen);
        }

        date = date.Trim();
        if (date.Length == 0)
        {
            return false;
        }

        if (TryParseAsciiFast(date, out var fastUtcMs, out var fastIsLocal))
        {
            if (fastIsLocal)
            {
                DatePresentation localPres = fastUtcMs;
                var offset = GetUtcOffset(localPres.Value).TotalMilliseconds;
                var estimatedUtc = (localPres - offset).Value;
                var refinedOffset = GetUtcOffset(estimatedUtc).TotalMilliseconds;
                localPres -= refinedOffset;
                epochMilliseconds = localPres.Value;
            }
            else
            {
                epochMilliseconds = fastUtcMs;
            }

            return true;
        }

        if (!TryParseExactFast(date, out var result))
        {
            if (!DateTime.TryParse(date, _parsingCulture, DateTimeStyles.AdjustToUniversal, out result))
            {
                if (!DateTime.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out result))
                {
                    // fall back to trying with MimeKit
                    if (DateUtils.TryParse(date, out var mimeKitResult))
                    {
                        // Ticks again, and floored the way Math.Floor on the double used to be: the
                        // same lossy conversion reached this branch too, so "Sat, 15 Jun 5627
                        // 12:30:13 PST" — a named zone, which only MimeKit parses — came back a
                        // millisecond early. Floor and truncation differ only below the epoch, and
                        // only for a sub-millisecond remainder MimeKit cannot produce, but keeping
                        // the rounding direction means the fix moves nothing but the precision.
                        var elapsedTicks = mimeKitResult.UtcTicks - DateConstructor.Epoch.Ticks;
                        epochMilliseconds = elapsedTicks / TimeSpan.TicksPerMillisecond;
                        if (elapsedTicks < 0 && epochMilliseconds * TimeSpan.TicksPerMillisecond != elapsedTicks)
                        {
                            epochMilliseconds--;
                        }

                        return true;
                    }

                    return false;
                }
            }
        }

        var convertToUtcAfter = result.Kind == DateTimeKind.Unspecified;

        var dateAsUtc1 = result.Kind == DateTimeKind.Local
            ? result.ToUniversalTime()
            : DateTime.SpecifyKind(result, DateTimeKind.Utc);

        // Counted in ticks rather than read off TimeSpan.TotalMilliseconds. That property converts the
        // tick count to a double first, and above 2^53 the conversion is already lossy: the last instant
        // of year 9999 is 253402300799999 ms exactly, but on .NET 8/10 the quotient comes back as
        // 253402300799998.96875 and the truncating cast then dropped the fraction, so
        // Date.parse("9999-12-31T23:59:59.999Z") answered one millisecond short of what toISOString had
        // been given. .NET Framework multiplies by 1e-4 where modern .NET divides by 10000 and happens to
        // round the other way, so the same string parsed to two different numbers depending on the target
        // framework. Integer division truncates toward zero exactly as the cast did, so nothing else about
        // the conversion moves. Same defect as the one #2965 fixed in JsDate.Max, one conversion along.
        DatePresentation datePresentation = (dateAsUtc1.Ticks - DateConstructor.Epoch.Ticks) / TimeSpan.TicksPerMillisecond;

        if (convertToUtcAfter)
        {
            // datePresentation is local time encoded as epoch milliseconds.
            // Two-pass conversion to get correct DST offset near transitions.
            var offset = GetUtcOffset(datePresentation.Value).TotalMilliseconds;
            var estimatedUtc = (datePresentation - offset).Value;
            var refinedOffset = GetUtcOffset(estimatedUtc).TotalMilliseconds;
            datePresentation -= refinedOffset;
        }

        epochMilliseconds = datePresentation.Value;
        return true;
    }

    private static bool TryParseExactFast(string date, out DateTime result)
    {
        var first = date[0];
        var len = date.Length;

        if ((uint) (first - '0') <= 9)
        {
            if ((len == 4 || ((len == 7 || len == 10) && date[4] == '-'))
                && DateTime.TryParseExact(date, _defaultFormats, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out result))
            {
                return true;
            }

            if (len >= 5)
            {
                var sep = date[4];
                string[]? bucket = sep switch
                {
                    '-' => _hyphenSecondaryFormats,
                    '/' => _slashSecondaryFormats,
                    'Z' or 'z' or '+' => _yearOffsetSecondaryFormats,
                    _ => date[2] == ':' ? _clockSecondaryFormats : null
                };

                if (bucket is not null
                    && DateTime.TryParseExact(date, bucket, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out result))
                {
                    return true;
                }
            }
        }
        else if (first is 'T' or 't' && len >= 3 && (uint) (date[1] - '0') <= 9)
        {
            if (DateTime.TryParseExact(date, _timeOnlySecondaryFormats, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out result))
            {
                return true;
            }
        }
        else if (len >= 15 && date[3] == ' '
            && DateTime.TryParseExact(date, _weekdaySecondaryFormats, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out result))
        {
            return true;
        }

        result = default;
        return false;
    }

    /// <summary>
    /// Fast zero-allocation parser for the two most common ASCII date string shapes:
    /// ISO-8601 (<c>YYYY-MM-DD</c>, <c>YYYY-MM-DDTHH:mm[:ss[.fff]][Z|±HH:MM]</c>) and
    /// English month-first strings (<c>Month D[,] YYYY [HH:mm[:ss[.fff]] [Z|GMT|UTC|±HHMM|±HH:MM]]</c>).
    /// Anything outside these exact shapes returns <c>false</c> and falls through to .NET's parser.
    /// </summary>
    private static bool TryParseAsciiFast(string date, out long epochMilliseconds, out bool isLocal)
    {
        epochMilliseconds = 0;
        isLocal = false;

        var span = date.AsSpan();
        var first = span[0];

        if ((uint) (first - '0') <= 9)
        {
            return TryParseIso8601Fast(span, out epochMilliseconds, out isLocal);
        }

        if ((uint) ((first | 0x20) - 'a') <= ('z' - 'a'))
        {
            return TryParseMonthFirstFast(span, out epochMilliseconds, out isLocal);
        }

        return false;
    }

    private static bool TryParseIso8601Fast(ReadOnlySpan<char> s, out long epochMilliseconds, out bool isLocal)
    {
        epochMilliseconds = 0;
        isLocal = false;

        // Minimum: "YYYY-MM-DD" (10 chars)
        if (s.Length < 10 || s[4] != '-' || s[7] != '-')
        {
            return false;
        }

        if (!TryReadDigits(s, 0, 4, out var year)
            || !TryReadDigits(s, 5, 2, out var month)
            || !TryReadDigits(s, 8, 2, out var day)
            || year < 1
            || (uint) (month - 1) >= 12
            || (uint) (day - 1) >= (uint) DateTime.DaysInMonth(year, month))
        {
            return false;
        }

        if (s.Length == 10)
        {
            // Date-only ISO-8601 forms are UTC per https://tc39.es/ecma262/#sec-date-time-string-format
            epochMilliseconds = ComputeEpochMs(year, month, day, 0, 0, 0, 0);
            return true;
        }

        if (s[10] != 'T')
        {
            return false;
        }

        var pos = 11;
        if (!TryReadTimeAndOffset(s, ref pos, allowSpaceBeforeOffset: false, requireColonInOffset: true, out var hour, out var minute, out var second, out var millisecond, out var offsetMinutes, out var hasOffset)
            || pos != s.Length)
        {
            return false;
        }

        var ms = ComputeEpochMs(year, month, day, hour, minute, second, millisecond);
        if (hasOffset)
        {
            epochMilliseconds = ms - offsetMinutes * 60_000L;
            return true;
        }

        epochMilliseconds = ms;
        isLocal = true;
        return true;
    }

    private static bool TryParseMonthFirstFast(ReadOnlySpan<char> s, out long epochMilliseconds, out bool isLocal)
    {
        epochMilliseconds = 0;
        isLocal = false;

        // Read ASCII word for English month name (e.g. "January", "Jan", "December", "Dec")
        var pos = 0;
        while (pos < s.Length && (uint) ((s[pos] | 0x20) - 'a') <= ('z' - 'a'))
        {
            pos++;
        }

        if (pos < 3 || pos > 9 || pos >= s.Length || s[pos] != ' ')
        {
            return false;
        }

        var month = MatchEnglishMonth(s.Slice(0, pos));
        if (month == 0)
        {
            return false;
        }

        while (pos < s.Length && s[pos] == ' ')
        {
            pos++;
        }

        // Day: 1-2 digits
        if (!TryReadVariableDigits(s, ref pos, 1, 2, out var day))
        {
            return false;
        }

        if (pos < s.Length && s[pos] == ',')
        {
            pos++;
        }

        if (pos >= s.Length || s[pos] != ' ')
        {
            return false;
        }

        while (pos < s.Length && s[pos] == ' ')
        {
            pos++;
        }

        // Year: 4 digits (leave 2-digit or out-of-range years to .NET's parser)
        if (!TryReadVariableDigits(s, ref pos, 4, 4, out var year)
            || year < 1
            || (uint) (day - 1) >= (uint) DateTime.DaysInMonth(year, month))
        {
            return false;
        }

        var hour = 0;
        var minute = 0;
        var second = 0;
        var millisecond = 0;
        var offsetMinutes = 0;
        var hasOffset = false;

        if (pos < s.Length)
        {
            if (s[pos] != ' ')
            {
                return false;
            }

            while (pos < s.Length && s[pos] == ' ')
            {
                pos++;
            }

            if (!TryReadTimeAndOffset(s, ref pos, allowSpaceBeforeOffset: true, requireColonInOffset: false, out hour, out minute, out second, out millisecond, out offsetMinutes, out hasOffset))
            {
                return false;
            }

            if (pos != s.Length)
            {
                return false;
            }
        }

        var ms = ComputeEpochMs(year, month, day, hour, minute, second, millisecond);
        if (hasOffset)
        {
            epochMilliseconds = ms - offsetMinutes * 60_000L;
            return true;
        }

        epochMilliseconds = ms;
        isLocal = true;
        return true;
    }

    private static bool TryReadTimeAndOffset(
        ReadOnlySpan<char> s,
        ref int pos,
        bool allowSpaceBeforeOffset,
        bool requireColonInOffset,
        out int hour,
        out int minute,
        out int second,
        out int millisecond,
        out int offsetMinutes,
        out bool hasOffset)
    {
        hour = 0;
        minute = 0;
        second = 0;
        millisecond = 0;
        offsetMinutes = 0;
        hasOffset = false;

        // HH:mm[:ss[.fff]]
        if (pos + 5 > s.Length
            || s[pos + 2] != ':'
            || !TryReadDigits(s, pos, 2, out hour)
            || !TryReadDigits(s, pos + 3, 2, out minute)
            || (uint) hour >= 24
            || (uint) minute >= 60)
        {
            return false;
        }

        pos += 5;

        if (pos < s.Length && s[pos] == ':')
        {
            pos++;
            if (pos + 2 > s.Length || !TryReadDigits(s, pos, 2, out second) || (uint) second >= 60)
            {
                return false;
            }

            pos += 2;

            if (pos < s.Length && s[pos] == '.')
            {
                pos++;
                var fracStart = pos;
                var frac = 0;
                var digits = 0;
                while (pos < s.Length && (uint) (s[pos] - '0') <= 9)
                {
                    if (digits < 3)
                    {
                        frac = frac * 10 + (s[pos] - '0');
                    }
                    digits++;
                    pos++;
                }

                if (pos == fracStart || digits > 3)
                {
                    // Defer >3 fractional digits to .NET for exact truncation/rounding parity
                    return false;
                }

                millisecond = digits switch
                {
                    1 => frac * 100,
                    2 => frac * 10,
                    _ => frac
                };
            }
        }

        if (allowSpaceBeforeOffset)
        {
            while (pos < s.Length && s[pos] == ' ')
            {
                pos++;
            }
        }

        if (pos == s.Length)
        {
            return true;
        }

        var c = s[pos];
        if (c is 'Z' or 'z')
        {
            pos++;
            hasOffset = true;
            return true;
        }

        if (c is '+' or '-')
        {
            var sign = c == '-' ? -1 : 1;
            pos++;
            if (pos + 2 > s.Length || !TryReadDigits(s, pos, 2, out var offH) || (uint) offH >= 24)
            {
                return false;
            }

            pos += 2;
            if (pos < s.Length && s[pos] == ':')
            {
                pos++;
            }
            else if (requireColonInOffset)
            {
                return false;
            }

            if (pos + 2 > s.Length || !TryReadDigits(s, pos, 2, out var offM) || (uint) offM >= 60)
            {
                return false;
            }

            pos += 2;
            offsetMinutes = sign * (offH * 60 + offM);
            hasOffset = true;
            return true;
        }

        return false;
    }

    private static int MatchEnglishMonth(ReadOnlySpan<char> word)
    {
        // Fast switch on length + ASCII case-insensitive comparison
        if (word.Length == 3)
        {
            if (word.Equals("Jan".AsSpan(), StringComparison.OrdinalIgnoreCase)) return 1;
            if (word.Equals("Feb".AsSpan(), StringComparison.OrdinalIgnoreCase)) return 2;
            if (word.Equals("Mar".AsSpan(), StringComparison.OrdinalIgnoreCase)) return 3;
            if (word.Equals("Apr".AsSpan(), StringComparison.OrdinalIgnoreCase)) return 4;
            if (word.Equals("May".AsSpan(), StringComparison.OrdinalIgnoreCase)) return 5;
            if (word.Equals("Jun".AsSpan(), StringComparison.OrdinalIgnoreCase)) return 6;
            if (word.Equals("Jul".AsSpan(), StringComparison.OrdinalIgnoreCase)) return 7;
            if (word.Equals("Aug".AsSpan(), StringComparison.OrdinalIgnoreCase)) return 8;
            if (word.Equals("Sep".AsSpan(), StringComparison.OrdinalIgnoreCase)) return 9;
            if (word.Equals("Oct".AsSpan(), StringComparison.OrdinalIgnoreCase)) return 10;
            if (word.Equals("Nov".AsSpan(), StringComparison.OrdinalIgnoreCase)) return 11;
            if (word.Equals("Dec".AsSpan(), StringComparison.OrdinalIgnoreCase)) return 12;
            return 0;
        }

        if (word.Equals("January".AsSpan(), StringComparison.OrdinalIgnoreCase)) return 1;
        if (word.Equals("February".AsSpan(), StringComparison.OrdinalIgnoreCase)) return 2;
        if (word.Equals("March".AsSpan(), StringComparison.OrdinalIgnoreCase)) return 3;
        if (word.Equals("April".AsSpan(), StringComparison.OrdinalIgnoreCase)) return 4;
        if (word.Equals("June".AsSpan(), StringComparison.OrdinalIgnoreCase)) return 6;
        if (word.Equals("July".AsSpan(), StringComparison.OrdinalIgnoreCase)) return 7;
        if (word.Equals("August".AsSpan(), StringComparison.OrdinalIgnoreCase)) return 8;
        if (word.Equals("September".AsSpan(), StringComparison.OrdinalIgnoreCase)) return 9;
        if (word.Equals("October".AsSpan(), StringComparison.OrdinalIgnoreCase)) return 10;
        if (word.Equals("November".AsSpan(), StringComparison.OrdinalIgnoreCase)) return 11;
        if (word.Equals("December".AsSpan(), StringComparison.OrdinalIgnoreCase)) return 12;
        return 0;
    }

    private static bool TryReadDigits(ReadOnlySpan<char> s, int start, int count, out int value)
    {
        value = 0;
        for (var i = 0; i < count; i++)
        {
            var d = (uint) (s[start + i] - '0');
            if (d > 9)
            {
                return false;
            }

            value = value * 10 + (int) d;
        }

        return true;
    }

    private static bool TryReadVariableDigits(ReadOnlySpan<char> s, ref int pos, int minDigits, int maxDigits, out int value)
    {
        value = 0;
        var count = 0;
        while (pos < s.Length && (uint) (s[pos] - '0') <= 9)
        {
            if (count == maxDigits)
            {
                return false;
            }

            value = value * 10 + (s[pos] - '0');
            count++;
            pos++;
        }

        return count >= minDigits;
    }

    private static long ComputeEpochMs(int year, int month, int day, int hour, int minute, int second, int millisecond)
    {
        var dt = new DateTime(year, month, day, hour, minute, second, millisecond, DateTimeKind.Utc);
        return (dt.Ticks - DateConstructor.Epoch.Ticks) / TimeSpan.TicksPerMillisecond;
    }

    public virtual TimeSpan GetUtcOffset(long epochMilliseconds)
    {
        // we have limited capabilities without addon like NodaTime
        if (epochMilliseconds is < -62135596800000L or > 253402300799999L)
        {
            return this.DefaultTimeZone.BaseUtcOffset;
        }

        return this.DefaultTimeZone.GetUtcOffset(DateTimeOffset.FromUnixTimeMilliseconds(epochMilliseconds));
    }
}
