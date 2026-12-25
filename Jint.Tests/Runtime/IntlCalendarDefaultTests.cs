#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// <c>ca</c> is a relevant extension key of <c>Intl.DateTimeFormat</c>, and its locale default is
/// <c>keyLocaleData[0]</c>: https://tc39.es/ecma402/#sec-resolvelocale step 13.c. The calendar resolved is
/// the one <c>resolvedOptions()</c> reports and the one the date is written in.
/// </summary>
public class IntlCalendarDefaultTests
{
    private readonly Engine _engine = new();

    /// <summary>
    /// The calendar a locale's culture carries is the one it defaults to, and most carry the Gregorian one.
    /// </summary>
    [Theory]
    [InlineData("en-US", "gregory")]
    [InlineData("de-DE", "gregory")]
    [InlineData("ar-EG", "gregory")]
    [InlineData("ja-JP", "gregory")]
    [InlineData("ko-KR", "gregory")]
    [InlineData("zh-TW", "gregory")]
    [InlineData("he-IL", "gregory")]
    [InlineData("th-TH", "buddhist")]
    [InlineData("fa-IR", "persian")]
    [InlineData("ps-AF", "persian")]
    [InlineData("ar-SA", "islamic-umalqura")]
    public void TheLocalesOwnCalendarIsTheDefault(string locale, string expected)
    {
        _engine.Evaluate($"new Intl.DateTimeFormat('{locale}').resolvedOptions().calendar")
            .AsString().Should().Be(expected);
    }

    /// <summary>A language alone takes the calendar of its likely region.</summary>
    /// <remarks>Not <c>ar</c>, which is Saudi Arabia to Windows and Egypt to ICU.</remarks>
    [Theory]
    [InlineData("th", "buddhist")]
    [InlineData("fa", "persian")]
    [InlineData("ps", "persian")]
    [InlineData("en", "gregory")]
    public void ALanguageAloneHasADefaultToo(string locale, string expected)
    {
        _engine.Evaluate($"new Intl.DateTimeFormat('{locale}').resolvedOptions().calendar")
            .AsString().Should().Be(expected);
    }

    /// <summary>
    /// .NET's <see cref="System.Globalization.UmAlQuraCalendar"/> is <c>islamic-umalqura</c>. <c>islamic</c> is a
    /// calendar https://tc39.es/ecma402/#sec-createdatetimeformat step 9 says a formatter must resolve away from.
    /// </summary>
    [Fact]
    public void ArabicSaudiResolvesToUmmAlQuraAndFormatsInIt()
    {
        _engine.Evaluate("new Intl.DateTimeFormat('ar-SA').resolvedOptions().calendar")
            .AsString().Should().Be("islamic-umalqura");

        // …and the year it writes is that calendar's, not the Gregorian year beside a Hijri day and month
        var script = """
            (function () {
                var d = new Date(Date.UTC(2026, 7, 27));
                var hijri = new Intl.DateTimeFormat('ar-SA', { year: 'numeric', timeZone: 'UTC' }).format(d);
                var gregorian = new Intl.DateTimeFormat('en-US', { year: 'numeric', timeZone: 'UTC' }).format(d);
                return hijri !== gregorian;
            })()
            """;
        _engine.Evaluate(script).AsBoolean().Should().BeTrue();
    }

    /// <summary>The two things ResolveLocale lets outrank the locale's own answer still do.</summary>
    [Fact]
    public void AnExplicitRequestStillWins()
    {
        _engine.Evaluate("new Intl.DateTimeFormat('ar-SA-u-ca-gregory').resolvedOptions().calendar")
            .AsString().Should().Be("gregory");
        _engine.Evaluate("new Intl.DateTimeFormat('th-TH', { calendar: 'gregory' }).resolvedOptions().calendar")
            .AsString().Should().Be("gregory");
        _engine.Evaluate("new Intl.DateTimeFormat('en', { calendar: 'islamic-umalqura' }).resolvedOptions().calendar")
            .AsString().Should().Be("islamic-umalqura");
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-formatdatetimepattern step 13 reads the field values out of
    /// <c>dateTimeFormat.[[Calendar]]</c> — the calendar <c>resolvedOptions()</c> reports — so the two cannot
    /// come apart, also where the locale's own <see cref="System.Globalization.CultureInfo"/> carries a
    /// non-Gregorian <see cref="System.Globalization.Calendar"/>.
    /// </summary>
    [Theory]
    [InlineData("ar-SA", "{ calendar: 'gregory', timeZone: 'UTC' }", "1448")]
    [InlineData("ar-SA-u-ca-gregory", "{ timeZone: 'UTC' }", "1448")]
    [InlineData("th-TH", "{ calendar: 'gregory', timeZone: 'UTC' }", "2569")]
    [InlineData("fa-IR", "{ calendar: 'gregory', timeZone: 'UTC' }", "1405")]
    public void ARequestedGregorianCalendarIsTheOneItFormatsIn(string locale, string options, string otherCalendarYear)
    {
        var formatted = Format(locale, options);

        formatted.Calendar.Should().Be("gregory");
        formatted.Value.Should().Contain("2026").And.NotContain(otherCalendarYear);
        formatted.Parts.Should().Be(formatted.Value);
    }

    /// <summary>The Gregorian month and day come out too, not only the year.</summary>
    [Theory]
    [InlineData("ar-SA", "{ calendar: 'gregory', timeZone: 'UTC' }")]
    [InlineData("th-TH", "{ calendar: 'gregory', timeZone: 'UTC' }")]
    [InlineData("fa-IR", "{ calendar: 'gregory', timeZone: 'UTC' }")]
    public void ARequestedGregorianCalendarWritesTheGregorianMonthAndDay(string locale, string options)
    {
        Fields(locale, options).Should().Be("2026-8-27");
    }

    /// <summary>
    /// The other direction of the same invariant: with nothing requested the locale's own calendar is still
    /// resolved, and is still the one the date is written in.
    /// </summary>
    [Theory]
    [InlineData("ar-SA", "islamic-umalqura", "1448-3-14")]
    [InlineData("th-TH", "buddhist", "2569-8-27")]
    [InlineData("fa-IR", "persian", "1405-6-5")]
    [InlineData("en-US", "gregory", "2026-8-27")]
    public void TheLocalesOwnCalendarIsStillTheOneItFormatsIn(string locale, string expectedCalendar, string expectedFields)
    {
        var formatted = Format(locale, "{ timeZone: 'UTC' }");

        formatted.Calendar.Should().Be(expectedCalendar);
        formatted.Parts.Should().Be(formatted.Value);
        Fields(locale, "{ timeZone: 'UTC' }").Should().Be(expectedFields);
    }

    /// <summary>
    /// A calendar a locale's own <see cref="System.Globalization.CultureInfo"/> knows nothing about is
    /// reached the same way, so asking <c>ar-SA</c> for the Buddhist calendar writes a Buddhist year rather
    /// than a Hijri one.
    /// </summary>
    [Fact]
    public void AThirdCalendarIsNeitherOfTheOtherTwo()
    {
        var formatted = Format("ar-SA", "{ calendar: 'buddhist', timeZone: 'UTC' }");

        formatted.Calendar.Should().Be("buddhist");
        formatted.Value.Should().Contain("2569");
        formatted.Parts.Should().Be(formatted.Value);
    }

    /// <summary>
    /// The month a name is written for moves with the resolved calendar's month, in every style.
    /// </summary>
    [Theory]
    [InlineData("narrow")]
    [InlineData("short")]
    [InlineData("long")]
    [InlineData("numeric")]
    public void TheMonthNameMovesWithTheResolvedCalendarsMonth(string style)
    {
        // 2026-08-05 and 2026-08-27 are one Gregorian month and two Hijri ones, Safar and Rabi' I.
        var options = $"{{ calendar: 'gregory', month: '{style}', timeZone: 'UTC' }}";

        MonthOn("Date.UTC(2026, 7, 5)", options).Should().Be(MonthOn("Date.UTC(2026, 7, 27)", options));
        MonthOn("Date.UTC(2026, 8, 27)", options).Should().NotBe(MonthOn("Date.UTC(2026, 7, 27)", options));
    }

    /// <summary>
    /// A locale's own calendar has month names of its own, and they are the culture's: <c>month: 'long'</c>
    /// writes one of them and not the number.
    /// </summary>
    [Theory]
    [InlineData("ar-SA", 3)]
    [InlineData("fa-IR", 6)]
    [InlineData("th-TH", 8)]
    public void TheLocalesOwnCalendarHasItsMonthNames(string locale, int month)
    {
        var names = System.Globalization.CultureInfo.GetCultureInfo(locale).DateTimeFormat;

        MonthOf(locale, "long").Should().Be(names.MonthNames[month - 1]);
        MonthOf(locale, "short").Should().Be(names.AbbreviatedMonthNames[month - 1]);
    }

    private string MonthOf(string locale, string style)
        => _engine.Evaluate($"new Intl.DateTimeFormat('{locale}', {{ month: '{style}', timeZone: 'UTC' }}).format(new Date(Date.UTC(2026, 7, 27)))").AsString();

    private string MonthOn(string date, string options)
        => _engine.Evaluate($"new Intl.DateTimeFormat('ar-SA', {options}).format(new Date({date}))").AsString();

    /// <summary>
    /// The culture a formatter adjusts is its own clone: the process-wide cache hands out a read-only
    /// instance every engine shares, so one formatter asking for <c>gregory</c> must not be the next one's
    /// calendar.
    /// </summary>
    [Fact]
    public void OneFormattersCalendarIsNotTheNextOnes()
    {
        Format("ar-SA", "{ calendar: 'gregory', timeZone: 'UTC' }").Value.Should().Contain("2026");
        Format("ar-SA", "{ timeZone: 'UTC' }").Value.Should().Contain("1448");

        new Engine().Evaluate(
            "new Intl.DateTimeFormat('ar-SA', { timeZone: 'UTC' }).format(new Date(Date.UTC(2026, 7, 27)))")
            .AsString().Should().Contain("1448");
    }

    /// <summary>2026-08-27 is 14 Rabi' I 1448, 5 Shahrivar 1405 and 27 August 2569 BE.</summary>
    private (string Calendar, string Value, string Parts) Format(string locale, string options)
    {
        var script = $$"""
            (function () {
                var d = new Date(Date.UTC(2026, 7, 27));
                var f = new Intl.DateTimeFormat('{{locale}}', {{options}});
                var parts = f.formatToParts(d).map(function (p) { return p.value; }).join('');
                return [f.resolvedOptions().calendar, f.format(d), parts].join('~');
            })()
            """;

        var pieces = _engine.Evaluate(script).AsString().Split('~');
        return (pieces[0], pieces[1], pieces[2]);
    }

    /// <summary>The year, month and day <c>formatToParts</c> names, so a separator cannot stand in for one.</summary>
    private string Fields(string locale, string options)
    {
        var script = $$"""
            (function () {
                var d = new Date(Date.UTC(2026, 7, 27));
                var f = new Intl.DateTimeFormat('{{locale}}', {{options}});
                var seen = {};
                f.formatToParts(d).forEach(function (p) { seen[p.type] = p.value; });
                return [seen.year, seen.month, seen.day].join('-');
            })()
            """;

        return _engine.Evaluate(script).AsString();
    }
}
