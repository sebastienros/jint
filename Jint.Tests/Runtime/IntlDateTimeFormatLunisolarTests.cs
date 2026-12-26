#nullable enable

using Jint.Native.Intl;

namespace Jint.Tests.Runtime;

/// <summary>
/// An <c>Intl.DateTimeFormat</c> in the Chinese or the Dangi calendar, whose years are named in a cycle of sixty beside
/// the Gregorian year they mostly fall in, and whose leap month repeats the month before it: written with CLDR 48.2's
/// patterns, month names and year names for the two, as every other calendar is
/// (<see cref="IntlDateTimeFormatCalendarTests"/>, whose golden table has both).
/// </summary>
/// <remarks>
/// Expected values are Node 26's (ICU 78.3, CLDR 48) except where a test says otherwise.
/// </remarks>
public class IntlDateTimeFormatLunisolarTests
{
    private readonly Engine _engine = EveryLanguage.NewEngine();

    /// <summary>2026-08-27T15:07Z, the fifteenth of the seventh month of the year 丙午 (bing-wu).</summary>
    private const string SeventhMonth = "Date.UTC(2026, 7, 27, 15, 7)";

    /// <summary>2023-04-10, the twentieth of the leap month after the second of the year 癸卯 (gui-mao).</summary>
    private const string LeapMonth = "Date.UTC(2023, 3, 10)";

    private static string Formatter(string locale, string options)
        => $"new Intl.DateTimeFormat('{locale}', Object.assign({{ timeZone: 'UTC' }}, {options}))";

    private string Format(string locale, string options, string date)
    {
        var text = _engine.Evaluate($"{Formatter(locale, options)}.format({date})").AsString();
        _engine.Evaluate($"{Formatter(locale, options)}.formatToParts({date}).map(function (p) {{ return p.value; }}).join('')")
            .AsString().Should().Be(text, "format() is the concatenation of formatToParts()");
        return text;
    }

    private string FormatRange(string locale, string options, string start, string end)
        => _engine.Evaluate($"{Formatter(locale, options)}.formatRange(new Date('{start}'), new Date('{end}'))").AsString();

    [Theory]
    [InlineData("en-u-ca-chinese", "{}", "7/15/2026", "month=7,day=15,relatedYear=2026")]
    [InlineData("en-u-ca-chinese", "{ dateStyle: 'full' }", "Thursday, Seventh Month 15, 2026(bing-wu)", "weekday=Thursday,month=Seventh Month,day=15,relatedYear=2026,yearName=bing-wu")]
    [InlineData("en-u-ca-chinese", "{ dateStyle: 'long' }", "Seventh Month 15, 2026(bing-wu)", "month=Seventh Month,day=15,relatedYear=2026,yearName=bing-wu")]
    [InlineData("en-u-ca-chinese", "{ dateStyle: 'medium' }", "Mo7 15, 2026", "month=Mo7,day=15,relatedYear=2026")]
    [InlineData("en-u-ca-chinese", "{ dateStyle: 'short' }", "7/15/2026", "month=7,day=15,relatedYear=2026")]
    [InlineData("en-u-ca-chinese", "{ dateStyle: 'long', timeStyle: 'short' }", "Seventh Month 15, 2026(bing-wu) at 3:07 PM", "month=Seventh Month,day=15,relatedYear=2026,yearName=bing-wu,hour=3,minute=07,dayPeriod=PM")]
    [InlineData("zh-u-ca-chinese", "{}", "2026年七月15", "relatedYear=2026,month=七月,day=15")]
    [InlineData("zh-u-ca-chinese", "{ dateStyle: 'full' }", "2026丙午年七月十五星期四", "relatedYear=2026,yearName=丙午,month=七月,day=十五,weekday=星期四")]
    [InlineData("zh-Hant-u-ca-dangi", "{ dateStyle: 'long' }", "丙午年七月15日", "yearName=丙午,month=七月,day=15")]
    [InlineData("ja-u-ca-chinese", "{ dateStyle: 'short' }", "丙午-7-15", "yearName=丙午,month=7,day=15")]
    [InlineData("ko-u-ca-dangi", "{}", "2026. 7. 15.", "relatedYear=2026,month=7,day=15")]
    [InlineData("ko-u-ca-dangi", "{ dateStyle: 'full' }", "병오년 7월 15일 목요일", "yearName=병오,month=7월,day=15,weekday=목요일")]
    [InlineData("ko-u-ca-dangi", "{ year: 'numeric' }", "2026년(병오년)", "relatedYear=2026,yearName=병오")]
    [InlineData("nl-u-ca-dangi", "{ dateStyle: 'long', timeStyle: 'short' }", "15 maand 7 2026 (bing-wu) om 15:07", "day=15,month=maand 7,relatedYear=2026,yearName=bing-wu,hour=15,minute=07")]
    public void ADateIsWrittenInItsCldrShape(string locale, string options, string expected, string parts)
    {
        Format(locale, options, SeventhMonth).Should().Be(expected);
        _engine.Evaluate($"{Formatter(locale, options)}.formatToParts({SeventhMonth}).filter(function (p) {{ return p.type !== 'literal'; }}).map(function (p) {{ return p.type + '=' + p.value; }}).join()")
            .AsString().Should().Be(parts);
    }

    /// <summary>
    /// A <c>y</c> field is the year's place in its cycle of sixty, which is all German writes of it, and an era that no
    /// pattern has a place for is appended as the number of the cycle: 1984 is the first year of the 78th. The years stay in
    /// 1901 to 2100, the ones .NET's calendar has.
    /// </summary>
    [Theory]
    [InlineData("de-u-ca-chinese", "{}", "Date.UTC(2026, 7, 27)", "15.7.43")]
    [InlineData("de-u-ca-chinese", "{}", "Date.UTC(1984, 1, 1)", "30.12.60")]
    [InlineData("de-u-ca-chinese", "{}", "Date.UTC(1984, 1, 2)", "1.1.1")]
    [InlineData("de-u-ca-chinese", "{}", "Date.UTC(1950, 5, 15)", "1.5.27")]
    [InlineData("en-u-ca-chinese", "{ era: 'short', weekday: 'long' }", "Date.UTC(2026, 7, 27)", "78 Thursday")]
    [InlineData("en-u-ca-chinese", "{ era: 'short', weekday: 'long' }", "Date.UTC(1984, 1, 1)", "77 Wednesday")]
    [InlineData("en-u-ca-chinese", "{ era: 'short', weekday: 'long' }", "Date.UTC(1984, 1, 2)", "78 Thursday")]
    [InlineData("en-u-ca-chinese", "{ era: 'short' }", "Date.UTC(2026, 7, 27)", "Mo7 15, 2026")]
    [InlineData("en-u-ca-dangi", "{ dateStyle: 'long' }", "Date.UTC(2049, 5, 15)", "Fifth Month 16, 2049(ji-si)")]
    public void AYearIsCountedInItsCycle(string locale, string options, string date, string expected)
    {
        Format(locale, options, date).Should().Be(expected);
    }

    /// <summary>A leap month is written as the month it repeats, in CLDR's leap-month pattern for its width.</summary>
    [Theory]
    [InlineData("en-u-ca-chinese", "Second Monthbis", "Mo2bis", "2b", "2bis", "02bis", "2bis/20/2023", "Second Monthbis 20, 2023(gui-mao)")]
    [InlineData("zh-u-ca-chinese", "闰二月", "闰二月", "闰二", "闰二月", "闰二月", "2023年闰二月20", "2023癸卯年闰二月二十")]
    [InlineData("ko-u-ca-dangi", "윤2월", "윤2월", "윤2", "윤2월", "윤2월", "2023. 윤2. 20.", "계묘년 윤2월 20일")]
    [InlineData("fr-u-ca-dangi", "èryuèbis", "2yuèbis", "2b", "2bis", "02bis", "20/2bis/40", "20 èryuèbis gui-mao")]
    [InlineData("vi-u-ca-chinese", "2 Nhuận", "2 Nhuận", "2 Nhuận", "2 Nhuận", "02 Nhuận", "20-02 Nhuận-2023", "Ngày 20 tháng 2 Nhuận năm Quý Mão")]
    public void ALeapMonthIsTheMonthItRepeats(string locale, string wide, string abbreviated, string narrow, string numeric, string twoDigit, string date, string dateStyleLong)
    {
        Format(locale, "{ month: 'long' }", LeapMonth).Should().Be(wide);
        Format(locale, "{ month: 'short' }", LeapMonth).Should().Be(abbreviated);
        Format(locale, "{ month: 'narrow' }", LeapMonth).Should().Be(narrow);
        Format(locale, "{ month: 'numeric' }", LeapMonth).Should().Be(numeric);
        Format(locale, "{ month: '2-digit' }", LeapMonth).Should().Be(twoDigit);
        Format(locale, "{}", LeapMonth).Should().Be(date);
        Format(locale, "{ dateStyle: 'long' }", LeapMonth).Should().Be(dateStyleLong);
    }

    /// <summary>
    /// CLDR writes the day of some of these calendars' date styles in numerals of its own, whatever the formatter's
    /// numbering system; the thirty days of the leap month's predecessor, 2023-02-20 to 2023-03-21, have every one.
    /// </summary>
    [Theory]
    [InlineData("zh-u-ca-chinese", "初一,初二,初三,初四,初五,初六,初七,初八,初九,初十,十一,十二,十三,十四,十五,十六,十七,十八,十九,二十,廿一,廿二,廿三,廿四,廿五,廿六,廿七,廿八,廿九,三十")]
    [InlineData("ja-u-ca-chinese", "一,二,三,四,五,六,七,八,九,一〇,一一,一二,一三,一四,一五,一六,一七,一八,一九,二〇,二一,二二,二三,二四,二五,二六,二七,二八,二九,三〇")]
    public void AStyleWritesItsDayInItsOwnNumerals(string locale, string expected)
    {
        _engine.Evaluate($$"""
            Array.from({ length: 30 }, function (_, i) {
                return {{Formatter(locale, "{ dateStyle: 'long' }")}}.formatToParts(Date.UTC(2023, 1, 20 + i)).find(function (p) { return p.type === 'day'; }).value;
            }).join()
            """).AsString().Should().Be(expected);
    }

    /// <summary>
    /// The numerals belong to the style's own pattern: a time joined to it keeps them, and a component bag, a range or a
    /// style matched again for an hour cycle the locale does not write has the formatter's digits.
    /// </summary>
    [Theory]
    [InlineData("zh-u-ca-chinese-nu-thai", "{ dateStyle: 'long' }", "๒๐๒๖丙午年七月十五")]
    [InlineData("ja-u-ca-chinese", "{ dateStyle: 'long', timeStyle: 'short' }", "丙午年七月一五日 15:07")]
    [InlineData("zh-u-ca-chinese", "{ dateStyle: 'long', timeStyle: 'short', hourCycle: 'h12' }", "丙午年七月15 下午03:07")]
    [InlineData("zh-u-ca-chinese", "{ year: 'numeric', month: 'long', day: 'numeric' }", "2026丙午年七月15")]
    public void OnlyTheStylesOwnPatternHasTheNumerals(string locale, string options, string expected)
    {
        Format(locale, options, SeventhMonth).Should().Be(expected);
    }

    [Theory]
    [InlineData("en-u-ca-chinese", "{ dateStyle: 'long' }", "2023-05-01", "2023-07-05", "Third Month 12, 2023(gui-mao)\u2009–\u2009Fifth Month 18, 2023(gui-mao)")]
    [InlineData("en-u-ca-chinese", "{ dateStyle: 'medium' }", "2022-12-24", "2023-03-06", "Mo12 2, 2022\u2009–\u2009Mo2 15, 2023")]
    [InlineData("en-u-ca-chinese", "{}", "2000-01-01", "1950-01-01", "11/25/1999\u2009–\u200911/13/1949")]
    [InlineData("en-u-ca-chinese", "{ month: 'short', day: 'numeric' }", "2023-05-01", "2023-05-03", "Mo3 12\u2009–\u200914")]
    [InlineData("en-u-ca-chinese", "{ month: 'short', day: 'numeric' }", "2023-05-01", "2024-07-05", "Mo3 12, gui-mao\u2009–\u2009Mo5 30, jia-chen")]
    [InlineData("zh-u-ca-chinese", "{ dateStyle: 'long' }", "2023-05-01", "2023-07-05", "癸卯年三月12–癸卯年五月18")]
    [InlineData("ko-u-ca-dangi", "{ month: 'short', day: 'numeric' }", "2023-05-01", "2023-07-05", "3월 12\u2009–\u20095월 18")]
    public void ARangeIsWrittenWithTheCalendarsIntervalPatterns(string locale, string options, string start, string end, string expected)
    {
        FormatRange(locale, options, start, end).Should().Be(expected);
        _engine.Evaluate($"{Formatter(locale, options)}.formatRangeToParts(new Date('{start}'), new Date('{end}')).map(function (p) {{ return p.value; }}).join('')")
            .AsString().Should().Be(expected);
    }

    /// <summary>
    /// Two ranges ICU writes otherwise, because it compares the numbers of two months and not whether one is a leap month,
    /// and takes the number of a cycle for an era: <c>Mo2 10 – 11</c> for a month, and <c>Mo11 27 – Mo1 29</c>, without
    /// their years, for two dates in two years. The month before a leap month and the leap month are two months, and
    /// neither calendar has an era (https://tc39.es/ecma402/#sec-partitiondatetimerangepattern compares the fields).
    /// </summary>
    [Fact]
    public void ARangeTellsALeapMonthFromTheMonthItRepeatsAndTheLastYearOfACycleFromTheNext()
    {
        FormatRange("en-u-ca-chinese", "{ month: 'short', day: 'numeric' }", "2023-03-01", "2023-04-01").Should().Be("Mo2 10\u2009–\u2009Mo2bis 11");
        FormatRange("en-u-ca-chinese", "{ month: 'short', day: 'numeric' }", "1983-12-30", "1984-03-01").Should().Be("Mo11 27, gui-hai\u2009–\u2009Mo1 29, jia-zi");
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-intl.datetimeformat.prototype.resolvedoptions reports the fields of the format record,
    /// and a related year or a year's name is its year. V8 reports none, reading the <c>y</c> of a pattern alone.
    /// </summary>
    [Theory]
    [InlineData("en-u-ca-chinese", "{}", "year=numeric,month=numeric,day=numeric")]
    [InlineData("en-u-ca-chinese", "{ year: 'numeric', month: 'long' }", "year=numeric,month=long")]
    [InlineData("en-u-ca-chinese", "{ era: 'short', year: 'numeric' }", "year=numeric")]
    [InlineData("de-u-ca-chinese", "{ year: 'numeric' }", "year=numeric")]
    [InlineData("en-u-ca-dangi", "{ dateStyle: 'long' }", "")]
    public void ResolvedOptionsReportsTheYear(string locale, string options, string expected)
    {
        _engine.Evaluate($$"""
            (function (o) {
                return ['era', 'year', 'month', 'day'].filter(function (k) { return o[k] !== undefined; }).map(function (k) { return k + '=' + o[k]; }).join();
            })({{Formatter(locale, options)}}.resolvedOptions())
            """).AsString().Should().Be(expected);
    }

    /// <summary>
    /// A Temporal value without all of a style's fields is matched again over the ones it has
    /// (https://tc39.es/proposal-temporal/#sec-adjustdatetimestyleformat): a year and month keep the year, which V8 drops
    /// for the reason <see cref="ResolvedOptionsReportsTheYear"/> gives.
    /// </summary>
    [Theory]
    [InlineData("en", "Seventh Month 15, 2026(bing-wu)", "Seventh Month 2026(bing-wu)", "Seventh Month 15")]
    [InlineData("zh", "2026丙午年七月十五", "2026丙午年七月", "七月15日")]
    [InlineData("de", "15. M07 bing-wu", "M07 bing-wu", "15. M07")]
    public void ATemporalValueWritesTheFieldsItHas(string locale, string date, string yearMonth, string monthDay)
    {
        string Text(string value) => _engine.Evaluate($"Temporal.PlainDate.from('2026-08-27').withCalendar('chinese'){value}.toLocaleString('{locale}-u-ca-chinese', {{ dateStyle: 'long' }})").AsString();

        Text("").Should().Be(date);
        Text(".toPlainYearMonth()").Should().Be(yearMonth);
        Text(".toPlainMonthDay()").Should().Be(monthDay);
    }

    /// <summary>
    /// A host's month names are written in place of CLDR's, by the number a month has, so that a leap month is the name of
    /// the month it repeats in CLDR's pattern.
    /// </summary>
    [Fact]
    public void AHostsMonthNamesAreWrittenInTheLeapMonthPattern()
    {
        var engine = new Engine(options => options.Intl.CldrProvider = new FestivalMonths());
        string Month(string locale, string style, string date) => engine.Evaluate($"{Formatter(locale, $"{{ month: '{style}' }}")}.format({date})").AsString();

        Month("en-u-ca-chinese", "long", SeventhMonth).Should().Be("Ghost");
        Month("en-u-ca-chinese", "long", LeapMonth).Should().Be("Apricotbis");
        Month("zh-u-ca-chinese", "long", LeapMonth).Should().Be("闰Apricot");
        Month("en-u-ca-chinese", "short", LeapMonth).Should().Be("Mo2bis", "the host has no short names");
        Month("en-u-ca-dangi", "long", SeventhMonth).Should().Be("Seventh Month", "nor names for the Dangi calendar");
    }

    /// <summary>
    /// The numbering system writes the numbers of a date (https://tc39.es/ecma402/#sec-formatdatetimepattern) and leaves
    /// its names alone, in every calendar: the digits of <c>M07</c> and of Chinese's <c>4月</c> are CLDR's text.
    /// </summary>
    [Theory]
    [InlineData("bn-u-ca-chinese", "{ dateStyle: 'medium' }", SeventhMonth, "২০২৬ M07 ১৫")]
    [InlineData("en-u-ca-chinese-nu-arab", "{ month: 'short', day: 'numeric' }", LeapMonth, "Mo2bis ٢٠")]
    [InlineData("en-u-ca-chinese-nu-arab", "{ month: 'numeric' }", LeapMonth, "٢bis")]
    [InlineData("zh-u-nu-hanidec", "{ month: 'short' }", LeapMonth, "4月")]
    [InlineData("zh-u-nu-hanidec", "{ month: 'numeric' }", LeapMonth, "四月")]
    public void ADigitInANameIsNotANumber(string locale, string options, string date, string expected)
    {
        Format(locale, options, date).Should().Be(expected);
    }

    /// <summary>Names for the months of the Chinese calendar, in the long style only.</summary>
    private sealed class FestivalMonths() : DefaultCldrProvider(EveryLanguage.Provider)
    {
        public override string[]? GetMonthNames(string locale, string style, string? calendar)
            => string.Equals(calendar, "chinese", StringComparison.Ordinal) && string.Equals(style, "long", StringComparison.Ordinal)
                ? ["Primary", "Apricot", "Peach", "Plum", "Guava", "Lotus", "Ghost", "Laurel", "Chrysanthemum", "Yang", "Winter", "Offering"]
                : base.GetMonthNames(locale, style, calendar);
    }
}
