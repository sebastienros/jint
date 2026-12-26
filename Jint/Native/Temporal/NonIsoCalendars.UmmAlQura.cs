namespace Jint.Native.Temporal;

/// <summary>
/// The months of the Umm al-Qura calendar (<c>islamic-umalqura</c>) from 1300 to 1600 AH.
/// </summary>
/// <remarks>
/// https://tc39.es/proposal-intl-era-monthcode/#table-calendar-types takes these years from the King Abdulaziz City for
/// Science and Technology, and the others from <c>islamic-civil</c>. The data is ICU's, which test262 expects.
/// <see cref="System.Globalization.UmAlQuraCalendar"/> has the years 1318 to 1500 only, and other month lengths in most of them.
/// </remarks>
internal static class UmmAlQuraTable
{
    private const int FirstYear = 1300;

    /// <summary>The first day of <see cref="FirstYear"/>, 1882-11-12, in days since 1970-01-01.</summary>
    private const int FirstDay = -31826;

    /// <summary>The first day of each year, and then of the year after the last, in days since 1970-01-01.</summary>
    private static readonly int[] _yearStarts = ComputeYearStarts();

    /// <summary>One year per entry: twelve bits, the highest for the first month, set for a month of 30 days and clear for one of 29.</summary>
    /// <remarks>
    /// UMALQURA_MONTHLENGTH of ICU 78 (icu4c/source/i18n/islamcal.cpp), Unicode License v3 (CREDITS.txt). ICU4X has the same
    /// lengths in ummalqura_data.rs. Update it from a later release, not entry by entry.
    /// </remarks>
    private static ReadOnlySpan<ushort> LongMonths =>
    [
        0xAAA, 0xD54, 0xEC9, 0x6D4, 0x6EA, 0x36C, 0xAAD, 0x555, 0x6A9, 0x792, // 1300
        0xBA9, 0x5D4, 0xADA, 0x55C, 0xD2D, 0x695, 0x74A, 0xB54, 0xB6A, 0x5AD, // 1310
        0x4AE, 0xA4F, 0x517, 0x68B, 0x6A5, 0xAD5, 0x2D6, 0x95B, 0x49D, 0xA4D, // 1320
        0xD26, 0xD95, 0x5AC, 0x9B6, 0x2BA, 0xA5B, 0x52B, 0xA95, 0x6CA, 0xAE9, // 1330
        0x2F4, 0x976, 0x2B6, 0x956, 0xACA, 0xBA4, 0xBD2, 0x5D9, 0x2DC, 0x96D, // 1340
        0x54D, 0xAA5, 0xB52, 0xBA5, 0x5B4, 0x9B6, 0x557, 0x297, 0x54B, 0x6A3, // 1350
        0x752, 0xB65, 0x56A, 0xAAB, 0x52B, 0xC95, 0xD4A, 0xDA5, 0x5CA, 0xAD6, // 1360
        0x957, 0x4AB, 0x94B, 0xAA5, 0xB52, 0xB6A, 0x575, 0x276, 0x8B7, 0x45B, // 1370
        0x555, 0x5A9, 0x5B4, 0x9DA, 0x4DD, 0x26E, 0x936, 0xAAA, 0xD54, 0xDB2, // 1380
        0x5D5, 0x2DA, 0x95B, 0x4AB, 0xA55, 0xB49, 0xB64, 0xB71, 0x5B4, 0xAB5, // 1390
        0xA55, 0xD25, 0xE92, 0xEC9, 0x6D4, 0xAE9, 0x96B, 0x4AB, 0xA93, 0xD49, // 1400
        0xDA4, 0xDB2, 0xAB9, 0x4BA, 0xA5B, 0x52B, 0xA95, 0xB2A, 0xB55, 0x55C, // 1410
        0x4BD, 0x23D, 0x91D, 0xA95, 0xB4A, 0xB5A, 0x56D, 0x2B6, 0x93B, 0x49B, // 1420
        0x655, 0x6A9, 0x754, 0xB6A, 0x56C, 0xAAD, 0x555, 0xB29, 0xB92, 0xBA9, // 1430
        0x5D4, 0xADA, 0x55A, 0xAAB, 0x595, 0x749, 0x764, 0xBAA, 0x5B5, 0x2B6, // 1440
        0xA56, 0xE4D, 0xB25, 0xB52, 0xB6A, 0x5AD, 0x2AE, 0x92F, 0x497, 0x64B, // 1450
        0x6A5, 0x6AC, 0xAD6, 0x55D, 0x49D, 0xA4D, 0xD16, 0xD95, 0x5AA, 0x5B5, // 1460
        0x2DA, 0x95B, 0x4AD, 0x595, 0x6CA, 0x6E4, 0xAEA, 0x4F5, 0x2B6, 0x956, // 1470
        0xAAA, 0xB54, 0xBD2, 0x5D9, 0x2EA, 0x96D, 0x4AD, 0xA95, 0xB4A, 0xBA5, // 1480
        0x5B2, 0x9B5, 0x4D6, 0xA97, 0x547, 0x693, 0x749, 0xB55, 0x56A, 0xA6B, // 1490
        0x52B, 0xA8B, 0xD46, 0xDA3, 0x5CA, 0xAD6, 0x4DB, 0x26B, 0x94B, 0xAA5, // 1500
        0xB52, 0xB69, 0x575, 0x176, 0x8B7, 0x25B, 0x52B, 0x565, 0x5B4, 0x9DA, // 1510
        0x4ED, 0x16D, 0x8B6, 0xAA6, 0xD52, 0xDA9, 0x5D4, 0xADA, 0x95B, 0x4AB, // 1520
        0x653, 0x729, 0x762, 0xBA9, 0x5B2, 0xAB5, 0x555, 0xB25, 0xD92, 0xEC9, // 1530
        0x6D2, 0xAE9, 0x56B, 0x4AB, 0xA55, 0xD29, 0xD54, 0xDAA, 0x9B5, 0x4BA, // 1540
        0xA3B, 0x49B, 0xA4D, 0xAAA, 0xAD5, 0x2DA, 0x95D, 0x45E, 0xA2E, 0xC9A, // 1550
        0xD55, 0x6B2, 0x6B9, 0x4BA, 0xA5D, 0x52D, 0xA95, 0xB52, 0xBA8, 0xBB4, // 1560
        0x5B9, 0x2DA, 0x95A, 0xB4A, 0xDA4, 0xED1, 0x6E8, 0xB6A, 0x56D, 0x535, // 1570
        0x695, 0xD4A, 0xDA8, 0xDD4, 0x6DA, 0x55B, 0x29D, 0x62B, 0xB15, 0xB4A, // 1580
        0xB95, 0x5AA, 0xAAE, 0x92E, 0xC8F, 0x527, 0x695, 0x6AA, 0xAD6, 0x55D, // 1590
        0x29D, // 1600
    ];

    internal static bool Covers(int year) => year >= FirstYear && year < FirstYear + LongMonths.Length;

    /// <summary>The length of a month, 1 to 12, of a year the table <see cref="Covers"/>.</summary>
    internal static int DaysInMonth(int year, int month) => 29 + ((LongMonths[year - FirstYear] >> (12 - month)) & 1);

    /// <summary>354 or 355, for a year the table <see cref="Covers"/>.</summary>
    internal static int DaysInYear(int year) => _yearStarts[year - FirstYear + 1] - _yearStarts[year - FirstYear];

    /// <summary>The days since 1970-01-01 of a date in a year the table <see cref="Covers"/>.</summary>
    internal static long ToDays(int year, int month, int day)
    {
        var days = _yearStarts[year - FirstYear] + day - 1;
        for (var m = 1; m < month; m++)
        {
            days += DaysInMonth(year, m);
        }

        return days;
    }

    /// <summary>The date of a day since 1970-01-01, or false for a day outside the table.</summary>
    internal static bool TryFromDays(long days, out int year, out int month, out int day)
    {
        if (days < FirstDay || days >= _yearStarts[LongMonths.Length])
        {
            year = month = day = 0;
            return false;
        }

        // The complement is the index of the next year start
        var index = System.Array.BinarySearch(_yearStarts, (int) days);
        if (index < 0)
        {
            index = ~index - 1;
        }

        year = FirstYear + index;
        month = 1;
        day = (int) days - _yearStarts[index] + 1;
        for (var length = DaysInMonth(year, month); day > length; length = DaysInMonth(year, month))
        {
            day -= length;
            month++;
        }

        return true;
    }

    private static int[] ComputeYearStarts()
    {
        var starts = new int[LongMonths.Length + 1];
        starts[0] = FirstDay;
        for (var i = 0; i < LongMonths.Length; i++)
        {
            starts[i + 1] = starts[i];
            for (var month = 1; month <= 12; month++)
            {
                starts[i + 1] += DaysInMonth(FirstYear + i, month);
            }
        }

        return starts;
    }
}
