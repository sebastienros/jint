using System.Globalization;
using Jint.Extensions;
using Jint.Native;
using Jint.Native.Date;

namespace Jint.Runtime;

/// <summary>
/// The clock, date parser and time zone an engine uses unless the host replaces them. The offsets are .NET's.
/// </summary>
/// <remarks>
/// .NET's offsets are right today, but on Windows they leave out much of a zone's history. The package <c>Jint.Localization</c>
/// has the tz database's own.
/// </remarks>
public class DefaultTimeSystem : ITimeSystem
{
    private static readonly string[] _defaultFormats = ["yyyy-MM-dd", "yyyy-MM", "yyyy"];

    private static readonly string[] _secondaryFormats =
    [
        "yyyy-MM-ddTHH:mm:ss.FFF",
        "yyyy-MM-ddTHH:mm:ss",
        "yyyy-MM-ddTHH:mm",

        // Formats used in DatePrototype toString methods
        "ddd MMM dd yyyy HH:mm:ss 'GMT'K",
        "ddd MMM dd yyyy",
        "HH:mm:ss 'GMT'K",

        // standard formats
        "yyyy-M-dTH:m:s.FFFK",
        "yyyy/M/dTH:m:s.FFFK",
        "yyyy-M-dTH:m:sK",
        "yyyy/M/dTH:m:sK",
        "yyyy-M-dTH:mK",
        "yyyy/M/dTH:mK",
        "yyyy-M-d H:m:s.FFFK",
        "yyyy/M/d H:m:s.FFFK",
        "yyyy-M-d H:m:sK",
        "yyyy/M/d H:m:sK",
        "yyyy-M-d H:mK",
        "yyyy/M/d H:mK",
        "yyyy-M-dK",
        "yyyy/M/dK",
        "yyyy-MK",
        "yyyy/MK",
        "yyyyK",
        "THH:mm:ss.FFFK",
        "THH:mm:ssK",
        "THH:mmK",
        "THHK"
    ];

    internal const long MillisecondsPerDay = 86_400_000;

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

        if (TryReadDateTimeStringFormat(date, out var isValid, out epochMilliseconds))
        {
            return isValid;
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
    /// Reads the format of https://tc39.es/ecma262/#sec-date-time-string-format, which every implementation has
    /// to accept: a date (<c>YYYY</c>, <c>YYYY-MM</c> or <c>YYYY-MM-DD</c>) and optionally <c>THH:mm</c>,
    /// <c>:ss</c>, a fraction and an offset. Returns false when the string has another form, which is for the
    /// parsers below. A string of this form with a value out of bounds is not valid in any of them.
    /// The fraction may have any number of digits, and those past the milliseconds are cut off.
    /// </summary>
    private bool TryReadDateTimeStringFormat(string date, out bool isValid, out long epochMilliseconds)
    {
        isValid = false;
        epochMilliseconds = long.MinValue;

        var position = 0;
        var isExpandedYear = date[0] is '+' or '-';
        if (isExpandedYear)
        {
            position++;
        }

        if (!TryReadDigits(date, ref position, isExpandedYear ? 6 : 4, out var year))
        {
            return false;
        }

        var isNegativeZero = date[0] == '-' && year == 0;
        if (date[0] == '-')
        {
            year = -year;
        }

        int month = 1, day = 1;
        if (TryReadChar(date, ref position, '-'))
        {
            if (!TryReadDigits(date, ref position, 2, out month))
            {
                return false;
            }

            if (TryReadChar(date, ref position, '-') && !TryReadDigits(date, ref position, 2, out day))
            {
                return false;
            }
        }

        int hour = 0, minute = 0, second = 0, millisecond = 0;
        int offsetSign = 0, offsetHour = 0, offsetMinute = 0;
        var isLocal = false;
        if (TryReadChar(date, ref position, 'T'))
        {
            if (!TryReadDigits(date, ref position, 2, out hour)
                || !TryReadChar(date, ref position, ':')
                || !TryReadDigits(date, ref position, 2, out minute))
            {
                return false;
            }

            if (TryReadChar(date, ref position, ':'))
            {
                if (!TryReadDigits(date, ref position, 2, out second))
                {
                    return false;
                }

                if (TryReadChar(date, ref position, '.') && !TryReadFraction(date, ref position, out millisecond))
                {
                    return false;
                }
            }

            if (position == date.Length)
            {
                isLocal = true;
            }
            else if (!TryReadChar(date, ref position, 'Z'))
            {
                offsetSign = date[position] switch { '+' => 1, '-' => -1, _ => 0 };
                position++;
                if (offsetSign == 0
                    || !TryReadDigits(date, ref position, 2, out offsetHour)
                    || !TryReadChar(date, ref position, ':')
                    || !TryReadDigits(date, ref position, 2, out offsetMinute))
                {
                    return false;
                }
            }
        }

        if (position != date.Length)
        {
            return false;
        }

        if (isNegativeZero
            || month is < 1 or > 12
            || day < 1
            // A year that DateTime can hold with the same leap days
            || day > DateTime.DaysInMonth(2000 + year % 400, month)
            || hour > 24
            || hour == 24 && (minute | second | millisecond) != 0
            || minute > 59
            || second > 59
            || offsetHour > 23
            || offsetMinute > 59)
        {
            return true;
        }

        epochMilliseconds = (long) DatePrototype.MakeDay(year, month - 1, day) * MillisecondsPerDay
                            + (long) DatePrototype.MakeTime(hour, minute, second, millisecond)
                            - offsetSign * (offsetHour * 60 + offsetMinute) * 60_000L;

        if (isLocal)
        {
            epochMilliseconds -= (long) this.GetUtcOffsetOfLocalTime(epochMilliseconds).TotalMilliseconds;
        }

        isValid = true;
        return true;
    }

    private static bool TryReadChar(string date, ref int position, char expected)
    {
        if (position < date.Length && date[position] == expected)
        {
            position++;
            return true;
        }

        return false;
    }

    private static bool TryReadDigits(string date, ref int position, int count, out int value)
    {
        value = 0;
        for (var end = position + count; position < end; position++)
        {
            if (position >= date.Length || date[position] is < '0' or > '9')
            {
                return false;
            }

            value = value * 10 + (date[position] - '0');
        }

        return true;
    }

    internal static bool TryReadFraction(string date, ref int position, out int millisecond)
    {
        millisecond = 0;
        var start = position;
        for (var unit = 100; position < date.Length && date[position] is >= '0' and <= '9'; position++, unit /= 10)
        {
            millisecond += (date[position] - '0') * unit;
        }

        return position > start;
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

    /// <summary>
    /// Whether the string starts with a year, a two-digit month that no year has and a day. The loose parser
    /// reads "2020-13-01" with the month and the day swapped, as 13 January, but
    /// https://tc39.es/ecma262/#sec-date.parse asks for NaN when a format element value is out of bounds.
    /// The day has to be a digit because in "2020-13-Jan", which is not that format, 13 is the day.
    /// </summary>
    private static bool HasMonthOutOfBounds(string date)
    {
        return date.Length > 8
               && char.IsDigit(date[0]) && char.IsDigit(date[1]) && char.IsDigit(date[2]) && char.IsDigit(date[3])
               && date[4] == '-' && char.IsDigit(date[5]) && char.IsDigit(date[6]) && date[7] == '-' && char.IsDigit(date[8])
               && (date[5] - '0') * 10 + (date[6] - '0') is < 1 or > 12;
    }

    /// <summary>
    /// Reads the offset that follows "GMT", "UTC" or a time, where V8 reads one too, and puts "+0000" in the place of the
    /// zone. .NET knows no offset after a zone name and none of more than 14 hours, and MimeKit ignores what it does not know.
    /// </summary>
    private static string TakeOffset(string date, out int offsetMinutes)
    {
        offsetMinutes = 0;

        var sign = date.LastIndexOfAny(['+', '-']);
        var end = sign + 1;
        if (sign < 0 || !TryReadOffset(date, ref end, out var minutes))
        {
            return date;
        }

        var before = date.AsSpan(0, sign).TrimEnd();
        if (EndsWith(before, "GMT") || EndsWith(before, "UTC"))
        {
            before = before.Slice(0, before.Length - 3);
        }
        else if (!EndsWith(before, "AM") && !EndsWith(before, "PM") && !EndsWith(before.TrimEnd("0123456789.".AsSpan()), ":"))
        {
            return date;
        }

        offsetMinutes = date[sign] == '-' ? -minutes : minutes;
        return $"{before.ToString()} +0000{date.Substring(end)}";

        static bool EndsWith(ReadOnlySpan<char> text, string word) => text.EndsWith(word.AsSpan(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Reads <c>h</c>, <c>hh</c>, <c>hmm</c>, <c>hhmm</c>, <c>h:mm</c> or <c>hh:mm</c> up to white space or the end.
    /// </summary>
    private static bool TryReadOffset(string date, ref int position, out int minutes)
    {
        minutes = 0;

        var length = 0;
        while (position + length < date.Length && date[position + length] is >= '0' and <= '9')
        {
            length++;
        }

        if (length is < 1 or > 4 || !TryReadDigits(date, ref position, length, out var hour))
        {
            return false;
        }

        var minute = 0;
        if (length > 2)
        {
            minute = hour % 100;
            hour /= 100;
        }
        else if (TryReadChar(date, ref position, ':') && !TryReadDigits(date, ref position, 2, out minute))
        {
            return false;
        }

        minutes = hour * 60 + minute;
        return hour < 24 && minute < 60 && (position == date.Length || date[position].IsJsWhiteSpace());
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
        var offsetMinutes = 0;

        if (!DateTime.TryParseExact(date, _defaultFormats, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var result))
        {
            if (!DateTime.TryParseExact(date, _secondaryFormats, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out result))
            {
                if (HasMonthOutOfBounds(date))
                {
                    return false;
                }

                date = TakeOffset(date, out offsetMinutes);

                if (!DateTime.TryParse(date, _parsingCulture, DateTimeStyles.AdjustToUniversal, out result))
                {
                    if (!DateTime.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out result))
                    {
                        // fall back to trying with MimeKit
                        if (DateUtils.TryParse(date, out var mimeKitResult, out var hasZone))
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

                            epochMilliseconds -= hasZone
                                ? offsetMinutes * 60_000L
                                : (long) this.GetUtcOffsetOfLocalTime(epochMilliseconds).TotalMilliseconds;

                            return true;
                        }

                        return false;
                    }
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
            datePresentation -= this.GetUtcOffsetOfLocalTime(datePresentation.Value).TotalMilliseconds;
        }

        epochMilliseconds = datePresentation.Value - offsetMinutes * 60_000L;
        return true;
    }

    /// <summary>
    /// Whether this is a time system Jint or <c>Jint.Localization</c> made, whose clock runs no code of the host and cannot throw.
    /// </summary>
    internal virtual bool IsShipped => GetType() == typeof(DefaultTimeSystem);

    /// <inheritdoc />
    public virtual TimeSpan GetUtcOffset(long epochMilliseconds)
    {
        // .NET has no dates outside the years 1 to 9999
        if (epochMilliseconds is < -62135596800000L or > 253402300799999L)
        {
            return this.DefaultTimeZone.BaseUtcOffset;
        }

        return this.DefaultTimeZone.GetUtcOffset(DateTimeOffset.FromUnixTimeMilliseconds(epochMilliseconds));
    }
}

internal static class TimeSystemExtensions
{
    /// <summary>
    /// The offset that https://tc39.es/ecma262/#sec-utc-t reads a local time with. For a time that a change of clocks skips or
    /// repeats it is the one before the change.
    /// </summary>
    /// <param name="timeSystem">The time system whose zone the time is in.</param>
    /// <param name="localMilliseconds">The local time, as the milliseconds since the epoch it would be in UTC.</param>
    internal static TimeSpan GetUtcOffsetOfLocalTime(this ITimeSystem timeSystem, long localMilliseconds)
    {
        // An offset is less than a day, so this one is from before the local time, whichever instant that names.
        var before = timeSystem.GetUtcOffset(localMilliseconds - DefaultTimeSystem.MillisecondsPerDay);
        var after = OffsetAtInstantWith(before);

        // The clocks have changed by the instant the old offset gives. The new offset counts, unless its own instant is before the
        // change: then no instant has this local time.
        return after == before || OffsetAtInstantWith(after) != after ? before : after;

        TimeSpan OffsetAtInstantWith(TimeSpan offset) => timeSystem.GetUtcOffset(localMilliseconds - (long) offset.TotalMilliseconds);
    }

    /// <summary>
    /// The local time of an instant in the engine's zone, https://tc39.es/ecma262/#sec-localtime for a <see cref="DateTime"/>.
    /// </summary>
    internal static DateTime ToLocalTime(this ITimeSystem timeSystem, DateTime utc)
        => utc.Shift(timeSystem.GetUtcOffset(utc.ToEpochMilliseconds()));
}
