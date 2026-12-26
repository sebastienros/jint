namespace Jint.Native.Date;

internal static class DateExtensions
{
    public static DateTime ToDateTime(this double t)
    {
        return DateConstructor.Epoch.AddMilliseconds(t);
    }

    /// <summary>The time value of an instant in UTC, rounded down: one before 1970 is negative.</summary>
    internal static long ToEpochMilliseconds(this DateTime utc)
    {
        // Counted from the year 1, where every instant is positive.
        return utc.Ticks / TimeSpan.TicksPerMillisecond - DateConstructor.Epoch.Ticks / TimeSpan.TicksPerMillisecond;
    }

    /// <summary>
    /// The wall clock <paramref name="offset"/> from <paramref name="utc"/>. It saturates rather than throws: the last instant
    /// <see cref="DateTime"/> can hold has no <see cref="DateTime"/> to land on once a positive offset is added, and
    /// <see cref="DateTime.Add"/> answers that with a CLR exception, which leaves the engine without reaching a script's
    /// <c>catch</c>.
    /// </summary>
    internal static DateTime Shift(this DateTime utc, TimeSpan offset)
    {
        var ticks = System.Math.Min(System.Math.Max(utc.Ticks + offset.Ticks, DateTime.MinValue.Ticks), DateTime.MaxValue.Ticks);
        return new DateTime(ticks, DateTimeKind.Unspecified);
    }

    internal static DatePresentation TimeClip(this double time)
    {
        if (double.IsInfinity(time) || double.IsNaN(time))
        {
            return new DatePresentation(0, DateFlags.NaN);
        }

        if (System.Math.Abs(time) > 8640000000000000)
        {
            return new DatePresentation(0, DateFlags.NaN);
        }

        return new DatePresentation((long) time, DateFlags.None);
    }
}
