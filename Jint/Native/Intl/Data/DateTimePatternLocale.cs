using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Jint.Runtime;

namespace Jint.Native.Intl.Data;

/// <summary>
/// One locale's CLDR Gregorian date and time data, resolved through its inheritance chain: what
/// <see cref="DateTimePatternData"/> hands out, built once per locale and never changed afterwards.
/// </summary>
/// <remarks>
/// The values sit in one array at the positions the generator's <c>SlotLayout</c> gives them
/// (<c>tools/cldr-dates/Jint.CldrDates.Generator/SlotLayout.cs</c>); <see cref="DateTimePatternData"/> checks the
/// resource's own list of slot names against the offsets below before it reads a record. The spans handed out
/// point into that array, which nothing writes after construction and which a derived locale shares by copying.
/// </remarks>
internal sealed class DateTimePatternLocale
{
    internal const int DateTimeFormatsStart = 0;
    internal const int AtTimeFormatsStart = 4;
    internal const int DateFormatsStart = 8;
    internal const int TimeFormatsStart = 12;
    internal const int AppendItemsStart = 16;
    internal const int FieldDisplayNamesStart = 27;
    internal const int MonthsStart = 38;
    internal const int WeekdaysStart = 110;
    internal const int ErasStart = 166;
    internal const int DayPeriodsStart = 172;
    internal const int IntervalFallbackSlot = 178;
    internal const int FlexibleDayPeriodsStart = 179;
    internal const int DayPeriodRulesSlot = 206;
    internal const int SlotCount = 207;

    /// <summary>
    /// How many flexible day periods each width has: <c>noon</c>, then <c>morning1</c>, <c>afternoon1</c>,
    /// <c>evening1</c>, <c>night1</c>, <c>morning2</c>, <c>afternoon2</c>, <c>evening2</c> and <c>night2</c>.
    /// </summary>
    internal const int FlexibleDayPeriodCount = 9;

    private const int AppendFieldCount = 11;
    private const int MonthWidthCount = 3;
    private const int WeekdayWidthCount = 4;

    private readonly string[] _slots;
    private readonly DateTimeSkeletonPattern[] _availableFormats;
    private readonly DateTimeSkeletonPattern[] _ownFormats;
    private readonly DateTimeIntervalPattern[] _intervalFormats;
    private readonly string[][] _ownCalendarFormats = [];
    private readonly string[]? _calendarMonths;
    private readonly int _calendarMonthCount;
    private readonly string[]? _calendarEras;
    private readonly int _calendarEraCount;

    /// <param name="locale">The CLDR locale.</param>
    /// <param name="slots">Every slot, resolved.</param>
    /// <param name="availableFormats">Every availableFormats entry, resolved, in ordinal order of the skeleton.</param>
    /// <param name="parent">The locale's CLDR parent, or <see langword="null"/> for the root.</param>
    /// <param name="ownFormats">
    /// The entries the locale holds itself, in ordinal order of the skeleton: new, or different from its parent's.
    /// For the root, every entry.
    /// </param>
    /// <param name="intervalFormats">Every interval pattern, resolved, in ordinal order of the skeleton and then the field.</param>
    internal DateTimePatternLocale(
        string locale,
        string[] slots,
        DateTimeSkeletonPattern[] availableFormats,
        DateTimePatternLocale? parent,
        DateTimeSkeletonPattern[] ownFormats,
        DateTimeIntervalPattern[] intervalFormats)
    {
        Locale = locale;
        _slots = slots;
        _availableFormats = availableFormats;
        Parent = parent;
        _ownFormats = ownFormats;
        _intervalFormats = intervalFormats;
    }

    /// <summary>
    /// The data of another calendar than the Gregorian one, which <see cref="DateTimeCalendarPatternData"/> builds over
    /// the Gregorian locale's: <paramref name="slots"/> are that locale's with the calendar's patterns laid over them.
    /// </summary>
    /// <param name="locale">The CLDR locale.</param>
    /// <param name="slots">Every slot, resolved, in the Gregorian layout.</param>
    /// <param name="availableFormats">The calendar's availableFormats, resolved, in ordinal order of the skeleton.</param>
    /// <param name="parent">The parent locale's data of the same calendar, or <see langword="null"/> for the root.</param>
    /// <param name="ownFormats">The entries new or different from the parent's, in ordinal order of the skeleton.</param>
    /// <param name="intervalFormats">The calendar's interval patterns, resolved.</param>
    /// <param name="calendar">CLDR's name for the calendar.</param>
    /// <param name="ownCalendarFormats">The availableFormats skeletons that are the calendar's own at this level (<see cref="OwnCalendarFormats"/>).</param>
    /// <param name="calendarMonths">
    /// The calendar's month names, by context (format, stand-alone) and width (abbreviated, wide, narrow), each
    /// <paramref name="calendarMonthCount"/> long; or <see langword="null"/> for a calendar that writes the Gregorian months.
    /// </param>
    /// <param name="calendarMonthCount">How many month names each context and width has.</param>
    /// <param name="calendarEras">The calendar's era names, by width (abbreviated, wide, narrow), each <paramref name="calendarEraCount"/> long.</param>
    /// <param name="calendarEraCount">How many eras each width has.</param>
    /// <param name="cyclicYears">The year names and leap months of the Chinese or Dangi calendar, and <see langword="null"/> for the others.</param>
    internal DateTimePatternLocale(
        string locale,
        string[] slots,
        DateTimeSkeletonPattern[] availableFormats,
        DateTimePatternLocale? parent,
        DateTimeSkeletonPattern[] ownFormats,
        DateTimeIntervalPattern[] intervalFormats,
        string calendar,
        string[][] ownCalendarFormats,
        string[]? calendarMonths,
        int calendarMonthCount,
        string[] calendarEras,
        int calendarEraCount,
        DateTimeCyclicYearNames? cyclicYears)
        : this(locale, slots, availableFormats, parent, ownFormats, intervalFormats)
    {
        Calendar = calendar;
        _ownCalendarFormats = ownCalendarFormats;
        _calendarMonths = calendarMonths;
        _calendarMonthCount = calendarMonthCount;
        _calendarEras = calendarEras;
        _calendarEraCount = calendarEraCount;
        CyclicYears = cyclicYears;
    }

    /// <summary>
    /// CLDR's name for the calendar the data is for, or <see langword="null"/> for the Gregorian data.
    /// </summary>
    internal string? Calendar { get; }

    /// <summary>
    /// The names of the Chinese or Dangi calendar's years and what it writes a leap month with, or <see langword="null"/>
    /// for a calendar whose years are numbered in eras.
    /// </summary>
    internal DateTimeCyclicYearNames? CyclicYears { get; }

    /// <summary>
    /// For another calendar than the Gregorian one, the <see cref="AvailableFormats"/> skeletons this level of the chain
    /// defines for the calendar itself and then for each one ICU's root aliases it to but the generic calendar (for
    /// <c>dangi</c>, the Chinese calendar), each in ordinal order; empty for the Gregorian data.
    /// </summary>
    /// <remarks>
    /// ICU adds the entries of each of those calendars from every level of the chain before any of the next one's, and the
    /// generic calendar's, which <see cref="OwnFormats"/> holds, last; the order decides the format matcher's ties.
    /// </remarks>
    internal ReadOnlySpan<string[]> OwnCalendarFormats => _ownCalendarFormats;

    /// <summary>A copy of every slot, which another calendar's data is built over.</summary>
    internal string[] CopySlots() => (string[]) _slots.Clone();

    /// <summary>
    /// The CLDR locale the data belongs to, as cldr-json names it (<c>de-AT</c>, <c>zh-Hant-HK</c>, <c>und</c>).
    /// </summary>
    internal string Locale { get; }

    /// <summary>
    /// The locale this one inherits from under CLDR's parent-locale rules, or <see langword="null"/> for the root.
    /// </summary>
    internal DateTimePatternLocale? Parent { get; }

    /// <summary>
    /// The <c>availableFormats</c> skeletons and their patterns, in ordinal order of the skeleton, without the
    /// skeletons with a quarter or week field and without CLDR's <c>-count-</c> and <c>-alt-</c> variants.
    /// </summary>
    internal ReadOnlySpan<DateTimeSkeletonPattern> AvailableFormats => _availableFormats;

    /// <summary>
    /// The <c>availableFormats</c> entries this locale holds itself rather than inherits — new, or different from
    /// its <see cref="Parent"/>'s — in ordinal order of the skeleton; for the root, all of them.
    /// </summary>
    /// <remarks>
    /// ICU adds a locale's own entries before its parent's, and its format matcher gives a tie to whichever it added
    /// first, so the order a locale's entries were inherited in is part of what it formats with.
    /// </remarks>
    internal ReadOnlySpan<DateTimeSkeletonPattern> OwnFormats => _ownFormats;

    internal bool TryGetAvailableFormat(string skeleton, [NotNullWhen(true)] out string? pattern)
    {
        var low = 0;
        var high = _availableFormats.Length - 1;
        while (low <= high)
        {
            var middle = low + ((high - low) >> 1);
            var comparison = string.CompareOrdinal(_availableFormats[middle].Skeleton, skeleton);
            if (comparison == 0)
            {
                pattern = _availableFormats[middle].Pattern;
                return true;
            }

            if (comparison < 0)
            {
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        pattern = null;
        return false;
    }

    /// <summary>
    /// CLDR's <c>intervalFormats</c>, one pattern per skeleton and greatest-difference field, in ordinal order of the
    /// skeleton and then the field: what <c>formatRange</c> writes two dates with.
    /// </summary>
    /// <remarks>
    /// Each (skeleton, field) is the one ICU's <c>DateIntervalInfo</c> reads: the nearest locale of the CLDR parent chain
    /// that has a pattern for it, and CLDR's <c>B</c> before its <c>a</c> where one locale has both. The generator
    /// resolves this (<c>tools/cldr-dates/Jint.CldrDates.Generator/CldrLocale.cs</c>).
    /// </remarks>
    internal ReadOnlySpan<DateTimeIntervalPattern> IntervalFormats => _intervalFormats;

    /// <summary>
    /// CLDR's <c>intervalFormatFallback</c>: the text two whole dates are joined with when no interval pattern fits,
    /// <c>{0}</c> the start and <c>{1}</c> the end.
    /// </summary>
    internal string IntervalFormatFallback => _slots[IntervalFallbackSlot];

    /// <summary>
    /// CLDR's <c>dateTimeFormats</c>: how a date (<c>{1}</c>) and a time (<c>{0}</c>) are joined, by the width of the date.
    /// </summary>
    internal string GetDateTimeFormat(DateTimeStyleWidth width) => _slots[DateTimeFormatsStart + CheckStyleWidth(width)];

    /// <summary>
    /// CLDR's <c>dateTimeFormats-atTime</c>: the same join for a time that is a point on that date ("at", "um", "à").
    /// </summary>
    internal string GetAtTimeFormat(DateTimeStyleWidth width) => _slots[AtTimeFormatsStart + CheckStyleWidth(width)];

    internal string GetDateFormat(DateTimeStyleWidth width) => _slots[DateFormatsStart + CheckStyleWidth(width)];

    internal string GetTimeFormat(DateTimeStyleWidth width) => _slots[TimeFormatsStart + CheckStyleWidth(width)];

    /// <summary>
    /// CLDR's <c>appendItems</c> entry for a field the matched pattern lacks: <c>{0}</c> the pattern so far,
    /// <c>{1}</c> the field, <c>{2}</c> its <see cref="GetFieldDisplayName">display name</see>.
    /// </summary>
    internal string GetAppendItem(DateTimeAppendField field) => _slots[AppendItemsStart + CheckAppendField(field)];

    /// <summary>
    /// The field's wide display name from CLDR's <c>dateFields</c>, which is what ICU puts in an appendItems <c>{2}</c>.
    /// </summary>
    internal string GetFieldDisplayName(DateTimeAppendField field) => _slots[FieldDisplayNamesStart + CheckAppendField(field)];

    /// <summary>
    /// The month names, the first month's first: the twelve Gregorian months, or for another calendar with months of its
    /// own, its names in the order of CLDR's month keys, which for the Hebrew calendar are its thirteen months and Adar II
    /// last. Months have no <see cref="DateTimeNameWidth.Short"/> width.
    /// </summary>
    internal ReadOnlySpan<string> GetMonthNames(DateTimeNameContext context, DateTimeNameWidth width)
    {
        var table = CheckContext(context) * MonthWidthCount + CheckWidth(width, MonthWidthCount);
        if (_calendarMonths is not null)
        {
            return new ReadOnlySpan<string>(_calendarMonths, table * _calendarMonthCount, _calendarMonthCount);
        }

        return new ReadOnlySpan<string>(_slots, MonthsStart + table * 12, 12);
    }

    /// <summary>
    /// The seven weekday names, Sunday first.
    /// </summary>
    internal ReadOnlySpan<string> GetWeekdayNames(DateTimeNameContext context, DateTimeNameWidth width)
    {
        return new ReadOnlySpan<string>(_slots, WeekdaysStart + (CheckContext(context) * WeekdayWidthCount + CheckWidth(width, WeekdayWidthCount)) * 7, 7);
    }

    /// <summary>
    /// The eras of CLDR's <c>eraAbbr</c>, <c>eraNames</c> and <c>eraNarrow</c>: the Gregorian ones, before the common era
    /// first, or another calendar's, in the order of the era keys <see cref="DateTimeCalendarPatternData.EraKeys"/> lists.
    /// </summary>
    internal ReadOnlySpan<string> GetEraNames(DateTimeNameWidth width)
    {
        if (_calendarEras is not null)
        {
            return new ReadOnlySpan<string>(_calendarEras, CheckWidth(width, MonthWidthCount) * _calendarEraCount, _calendarEraCount);
        }

        return new ReadOnlySpan<string>(_slots, ErasStart + CheckWidth(width, MonthWidthCount) * 2, 2);
    }

    /// <summary>
    /// The format-context <c>am</c> and <c>pm</c> day periods, in that order.
    /// </summary>
    internal ReadOnlySpan<string> GetDayPeriodNames(DateTimeNameWidth width)
    {
        return new ReadOnlySpan<string>(_slots, DayPeriodsStart + CheckWidth(width, MonthWidthCount) * 2, 2);
    }

    /// <summary>
    /// The format-context flexible day periods: <c>noon</c>, then <c>morning1</c> to <c>night2</c> in the order of
    /// <see cref="FlexibleDayPeriodCount"/>. A period the locale has no name for is empty.
    /// </summary>
    /// <remarks>
    /// ICU writes only these in a pattern; the stand-alone names are not carried. A wide or narrow name CLDR leaves
    /// out is the abbreviated one, as ICU's <c>DateFormatSymbols</c> fills it, and <c>midnight</c> is not carried
    /// because ICU does not write it.
    /// </remarks>
    internal ReadOnlySpan<string> GetFlexibleDayPeriodNames(DateTimeNameWidth width)
    {
        return new ReadOnlySpan<string>(_slots, FlexibleDayPeriodsStart + CheckWidth(width, MonthWidthCount) * FlexibleDayPeriodCount, FlexibleDayPeriodCount);
    }

    /// <summary>
    /// The flexible day period CLDR's day period rules put an hour in: its position in
    /// <see cref="GetFlexibleDayPeriodNames"/> (1 <c>morning1</c> to 8 <c>night2</c>), or 0 where the rules give the
    /// hour am or pm, which the locale then writes instead.
    /// </summary>
    /// <remarks>
    /// The rules are cldr-core's <c>supplemental/dayPeriods.json</c>, looked up the way ICU's
    /// <c>DayPeriodRules::getInstance</c> finds them — the locale, then each truncation of it — so <c>zh-Hant</c> has
    /// <c>zh</c>'s, although its CLDR parent is the root. A language without rules has the root's, which are am and pm.
    /// The generator writes them as one character per hour (<c>tools/cldr-dates/Jint.CldrDates.Generator/DayPeriodRuleSets.cs</c>).
    /// </remarks>
    internal int GetFlexibleDayPeriod(int hour)
    {
        var rules = _slots[DayPeriodRulesSlot];
        if ((uint) hour >= 24 || rules.Length < 24)
        {
            Throw.ArgumentOutOfRangeException(nameof(hour), "No day period rule for that hour.");
        }

        var code = rules[hour];
        return code is >= '1' and <= '8' ? code - '0' : 0;
    }

    /// <summary>
    /// Whether the locale's day period rules have <c>noon</c> at 12:00, which a time shown as exactly noon is written as.
    /// </summary>
    internal bool DayPeriodRulesHaveNoon
    {
        get
        {
            var rules = _slots[DayPeriodRulesSlot];
            return rules.Length > 24 && rules[24] == 'n';
        }
    }

    /// <summary>
    /// The locale's values with <paramref name="record"/> laid over them: what a derived locale is built from.
    /// </summary>
    internal DateTimePatternLocale Derive(string locale, in DateTimePatternRecord record)
    {
        var slots = (string[]) _slots.Clone();
        for (var i = 0; i < record.SlotIndexes.Length; i++)
        {
            slots[record.SlotIndexes[i]] = record.SlotValues[i];
        }

        return new DateTimePatternLocale(
            locale,
            slots,
            Merge(_availableFormats, record.SetFormats, record.RemovedSkeletons),
            this,
            record.SetFormats,
            MergeIntervals(_intervalFormats, record.SetIntervals, record.RemovedIntervals));
    }

    /// <summary>
    /// <see cref="Merge"/> for the interval patterns, keyed by skeleton and field.
    /// </summary>
    internal static DateTimeIntervalPattern[] MergeIntervals(DateTimeIntervalPattern[] inherited, DateTimeIntervalPattern[] set, DateTimeIntervalPattern[] removed)
    {
        if (set.Length == 0 && removed.Length == 0)
        {
            return inherited;
        }

        var merged = new List<DateTimeIntervalPattern>(inherited.Length + set.Length);
        var i = 0;
        var j = 0;
        while (i < inherited.Length || j < set.Length)
        {
            int comparison;
            if (i == inherited.Length)
            {
                comparison = 1;
            }
            else if (j == set.Length)
            {
                comparison = -1;
            }
            else
            {
                comparison = DateTimeIntervalPattern.Compare(in inherited[i], in set[j]);
            }

            if (comparison < 0)
            {
                if (!IsRemoved(removed, in inherited[i]))
                {
                    merged.Add(inherited[i]);
                }

                i++;
            }
            else
            {
                merged.Add(set[j]);
                j++;
                if (comparison == 0)
                {
                    i++;
                }
            }
        }

        return merged.ToArray();

        static bool IsRemoved(DateTimeIntervalPattern[] removed, in DateTimeIntervalPattern entry)
        {
            foreach (var key in removed)
            {
                if (DateTimeIntervalPattern.Compare(in key, in entry) == 0)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// Merges two skeleton-ordered lists: an entry of <paramref name="set"/> replaces the inherited one with the same
    /// skeleton, and an inherited skeleton in <paramref name="removed"/> is dropped.
    /// </summary>
    internal static DateTimeSkeletonPattern[] Merge(DateTimeSkeletonPattern[] inherited, DateTimeSkeletonPattern[] set, string[] removed)
    {
        if (set.Length == 0 && removed.Length == 0)
        {
            return inherited;
        }

        var merged = new List<DateTimeSkeletonPattern>(inherited.Length + set.Length);
        var i = 0;
        var j = 0;
        while (i < inherited.Length || j < set.Length)
        {
            int comparison;
            if (i == inherited.Length)
            {
                comparison = 1;
            }
            else if (j == set.Length)
            {
                comparison = -1;
            }
            else
            {
                comparison = string.CompareOrdinal(inherited[i].Skeleton, set[j].Skeleton);
            }

            if (comparison < 0)
            {
                if (System.Array.IndexOf(removed, inherited[i].Skeleton) < 0)
                {
                    merged.Add(inherited[i]);
                }

                i++;
            }
            else
            {
                merged.Add(set[j]);
                j++;
                if (comparison == 0)
                {
                    i++;
                }
            }
        }

        return merged.ToArray();
    }

    private static int CheckStyleWidth(DateTimeStyleWidth width)
    {
        if ((uint) width > (uint) DateTimeStyleWidth.Short)
        {
            Throw.ArgumentOutOfRangeException(nameof(width), "Unknown style width.");
        }

        return (int) width;
    }

    private static int CheckAppendField(DateTimeAppendField field)
    {
        if ((uint) field >= AppendFieldCount)
        {
            Throw.ArgumentOutOfRangeException(nameof(field), "Unknown field.");
        }

        return (int) field;
    }

    private static int CheckContext(DateTimeNameContext context)
    {
        if ((uint) context > (uint) DateTimeNameContext.StandAlone)
        {
            Throw.ArgumentOutOfRangeException(nameof(context), "Unknown context.");
        }

        return (int) context;
    }

    private static int CheckWidth(DateTimeNameWidth width, int widthCount)
    {
        if ((uint) width >= (uint) widthCount)
        {
            Throw.ArgumentOutOfRangeException(nameof(width), "CLDR has no names of that width here.");
        }

        return (int) width;
    }
}

/// <summary>
/// What CLDR has for the Chinese and Dangi calendars alone, in one locale: the names of the sixty years of their cycle,
/// what a leap month is written with, and the numerals a style pattern writes the day in.
/// </summary>
internal sealed class DateTimeCyclicYearNames
{
    private readonly string[] _leapMonthPatterns;
    private readonly string[] _yearNames;
    private readonly string[] _dayNumbers;

    /// <param name="leapMonthPatterns">CLDR's <c>monthPatterns</c>, by context (format, stand-alone) and width (abbreviated, wide, narrow), and the numeric one last.</param>
    /// <param name="yearNames">CLDR's abbreviated <c>cyclicNameSets/years</c>, the first year's first.</param>
    /// <param name="dayNumbers">The numbering system of the day in each date style's pattern, by style width; empty for the formatter's own.</param>
    internal DateTimeCyclicYearNames(string[] leapMonthPatterns, string[] yearNames, string[] dayNumbers)
    {
        _leapMonthPatterns = leapMonthPatterns;
        _yearNames = yearNames;
        _dayNumbers = dayNumbers;
    }

    /// <summary>
    /// The names a <c>U</c> field writes, the first year of the cycle's first: the only width ICU reads, whatever the
    /// field's length.
    /// </summary>
    internal ReadOnlySpan<string> YearNames => _yearNames;

    /// <summary>A leap month's text, <paramref name="month"/> being the name of the month it repeats.</summary>
    internal string LeapMonthName(string month, DateTimeNameContext context, DateTimeNameWidth width)
        => _leapMonthPatterns[(int) context * 3 + (int) width].Replace("{0}", month);

    /// <summary>A leap month's number, <paramref name="month"/> being the one of the month it repeats.</summary>
    internal string LeapMonthNumber(string month) => _leapMonthPatterns[6].Replace("{0}", month);

    /// <summary>
    /// The numbering system CLDR writes the day of a date style's pattern in — <c>hanidays</c> (初一, 十五, 廿九) or
    /// <c>hanidec</c> — or an empty string for the formatter's own.
    /// </summary>
    internal string GetDayNumbers(DateTimeStyleWidth width) => _dayNumbers[(int) width];
}

/// <summary>
/// An <c>availableFormats</c> entry: a skeleton (the fields, in canonical order) and the locale's pattern for it.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal readonly struct DateTimeSkeletonPattern
{
    internal DateTimeSkeletonPattern(string skeleton, string pattern)
    {
        Skeleton = skeleton;
        Pattern = pattern;
    }

    internal string Skeleton { get; }

    internal string Pattern { get; }
}

/// <summary>
/// An <c>intervalFormats</c> entry: a skeleton, the field that differs between the two dates (<c>G</c> era, <c>y</c>
/// year, <c>M</c> month, <c>d</c> day, <c>a</c> am/pm, <c>h</c> hour, <c>m</c> minute) and the pattern writing both.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal readonly struct DateTimeIntervalPattern
{
    internal DateTimeIntervalPattern(string skeleton, char field, string pattern)
    {
        Skeleton = skeleton;
        Field = field;
        Pattern = pattern;
    }

    internal string Skeleton { get; }

    internal char Field { get; }

    /// <summary>The pattern; empty for an entry a record removes.</summary>
    internal string Pattern { get; }

    /// <summary>The order the resource keeps them in: ordinal by skeleton, then by field.</summary>
    internal static int Compare(in DateTimeIntervalPattern x, in DateTimeIntervalPattern y)
    {
        var bySkeleton = string.CompareOrdinal(x.Skeleton, y.Skeleton);
        return bySkeleton != 0 ? bySkeleton : x.Field.CompareTo(y.Field);
    }
}

/// <summary>
/// What one record of <c>DateTimePatterns.bin</c> holds: the slots that differ from the locale's CLDR parent (all of
/// them, for the root), the <c>availableFormats</c> entries that are new or differ, and the skeletons it drops; and the
/// same two lists for the interval patterns.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal readonly struct DateTimePatternRecord
{
    internal DateTimePatternRecord(
        byte[] slotIndexes,
        string[] slotValues,
        DateTimeSkeletonPattern[] setFormats,
        string[] removedSkeletons,
        DateTimeIntervalPattern[] setIntervals,
        DateTimeIntervalPattern[] removedIntervals)
    {
        SlotIndexes = slotIndexes;
        SlotValues = slotValues;
        SetFormats = setFormats;
        RemovedSkeletons = removedSkeletons;
        SetIntervals = setIntervals;
        RemovedIntervals = removedIntervals;
    }

    /// <summary>
    /// Reads a record as the generators of both resources write it: the slots, then the formats and the intervals, each
    /// sorted and followed by those of the parent that the locale does not have.
    /// </summary>
    internal static DateTimePatternRecord Read(ref CldrDataReader reader, int slotCount)
    {
        var count = reader.ReadVarint();
        var slotIndexes = new byte[count];
        var slotValues = new string[count];
        var slot = -1;
        for (var j = 0; j < count; j++)
        {
            slot += reader.ReadVarint() + 1;
            if (slot >= slotCount || slot > byte.MaxValue)
            {
                reader.ThrowCorrupt();
            }

            slotIndexes[j] = (byte) slot;
            slotValues[j] = reader.ReadString();
        }

        var set = new DateTimeSkeletonPattern[reader.ReadVarint()];
        for (var j = 0; j < set.Length; j++)
        {
            set[j] = new DateTimeSkeletonPattern(reader.ReadString(), reader.ReadString());
            if (j > 0 && string.CompareOrdinal(set[j - 1].Skeleton, set[j].Skeleton) >= 0)
            {
                reader.ThrowCorrupt();
            }
        }

        var removed = new string[reader.ReadVarint()];
        for (var j = 0; j < removed.Length; j++)
        {
            removed[j] = reader.ReadString();
        }

        var setIntervals = new DateTimeIntervalPattern[reader.ReadVarint()];
        for (var j = 0; j < setIntervals.Length; j++)
        {
            var skeleton = reader.ReadString();
            setIntervals[j] = new DateTimeIntervalPattern(skeleton, reader.ReadField(), reader.ReadString());
            if (j > 0 && DateTimeIntervalPattern.Compare(in setIntervals[j - 1], in setIntervals[j]) >= 0)
            {
                reader.ThrowCorrupt();
            }
        }

        var removedIntervals = new DateTimeIntervalPattern[reader.ReadVarint()];
        for (var j = 0; j < removedIntervals.Length; j++)
        {
            var skeleton = reader.ReadString();
            removedIntervals[j] = new DateTimeIntervalPattern(skeleton, reader.ReadField(), "");
        }

        return new DateTimePatternRecord(slotIndexes, slotValues, set, removed, setIntervals, removedIntervals);
    }

    internal byte[] SlotIndexes { get; }

    internal string[] SlotValues { get; }

    internal DateTimeSkeletonPattern[] SetFormats { get; }

    internal string[] RemovedSkeletons { get; }

    internal DateTimeIntervalPattern[] SetIntervals { get; }

    /// <summary>The (skeleton, field) keys the locale drops; their <see cref="DateTimeIntervalPattern.Pattern"/> is empty.</summary>
    internal DateTimeIntervalPattern[] RemovedIntervals { get; }
}

/// <summary>
/// CLDR's four style widths, which <c>dateFormats</c>, <c>timeFormats</c> and <c>dateTimeFormats</c> are keyed by.
/// </summary>
internal enum DateTimeStyleWidth
{
    Full,
    Long,
    Medium,
    Short,
}

/// <summary>
/// CLDR's name widths. <see cref="Short"/> exists for weekdays only.
/// </summary>
internal enum DateTimeNameWidth
{
    Abbreviated,
    Wide,
    Narrow,
    Short,
}

/// <summary>
/// CLDR's name contexts: <see cref="Format"/> inside a pattern (<c>MMMM</c>, <c>EEEE</c>) and
/// <see cref="StandAlone"/> on its own (<c>LLLL</c>, <c>cccc</c>).
/// </summary>
internal enum DateTimeNameContext
{
    Format,
    StandAlone,
}

/// <summary>
/// The fields CLDR's <c>appendItems</c> are keyed by, in the order of ICU's <c>UDateTimePatternField</c>.
/// </summary>
internal enum DateTimeAppendField
{
    Era,
    Year,
    Quarter,
    Month,
    Week,
    Weekday,
    Day,
    Hour,
    Minute,
    Second,
    Zone,
}
