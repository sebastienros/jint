#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// Pins the Temporal defects the test262 bumps exposed, on the entry points test262 itself does not reach:
/// <c>PlainMonthDay.prototype.with</c> reads its year through the same lane as <c>PlainMonthDay.from</c>, every
/// Temporal method taking a duration string shares one parser, and an annotation is checked whatever type parses it.
/// </summary>
public class TemporalTest262BumpRegressionTests
{
    // An iso8601 PlainMonthDay uses the year only to apply overflow, so any integral year is accepted and
    // only its leap-year status matters (https://tc39.es/proposal-temporal/#sec-temporal.plainmonthday.from,
    // https://tc39.es/proposal-temporal/#sec-temporal.plainmonthday.prototype.with). Years past int.MaxValue
    // used to saturate, which made every one of them a common year.
    [Theory]
    [InlineData("1000000000000004", 29)]
    [InlineData("1000000000000005", 28)]
    [InlineData("1000000000000000", 29)]
    [InlineData("1000000000000100", 28)]
    [InlineData("-1000000000000004", 29)]
    [InlineData("-1000000000000100", 28)]
    [InlineData("2 ** 60", 29)]
    public void PlainMonthDayFromUsesTheExactYearForLeapStatus(string year, int expectedDay)
    {
        var engine = new Engine();
        engine.Evaluate($"Temporal.PlainMonthDay.from({{ year: {year}, monthCode: 'M02', day: 29 }}).day")
            .AsNumber().Should().Be(expectedDay);
    }

    [Theory]
    [InlineData("1000000000000004", 29)]
    [InlineData("1000000000000005", 28)]
    [InlineData("-1000000000000004", 29)]
    [InlineData("-1000000000000100", 28)]
    public void PlainMonthDayWithUsesTheExactYearForLeapStatus(string year, int expectedDay)
    {
        var engine = new Engine();
        engine.Evaluate($"Temporal.PlainMonthDay.from('03-01').with({{ year: {year}, monthCode: 'M02', day: 29 }}).day")
            .AsNumber().Should().Be(expectedDay);
    }

    [Fact]
    public void PlainMonthDayWithRejectsFebruary29InAHugeCommonYear()
    {
        var engine = new Engine();
        engine.Evaluate("""
            try {
              Temporal.PlainMonthDay.from('03-01').with({ year: 1000000000000005, monthCode: 'M02', day: 29 }, { overflow: 'reject' });
              'no exception';
            } catch (e) { e.constructor.name; }
            """).AsString().Should().Be("RangeError");
    }

    // A time designator must be followed by at least one time component
    // (https://tc39.es/proposal-temporal/#sec-temporal-totemporalduration, which parses with the
    // TemporalDurationString grammar: DurationTimeDesignator TimeDuration, never a bare "T").
    [Theory]
    [InlineData("Temporal.Duration.from('P1DT')")]
    [InlineData("Temporal.Duration.from('P1YT')")]
    [InlineData("Temporal.Duration.from('-P1Y1M1W1DT')")]
    [InlineData("Temporal.PlainDate.from('2020-01-01').add('P1DT')")]
    [InlineData("Temporal.Duration.compare('P1DT', 'P1D')")]
    public void ADanglingTimeDesignatorIsRejected(string expression)
    {
        var engine = new Engine();
        engine.Evaluate($"try {{ {expression}; 'no exception'; }} catch (e) {{ e.constructor.name; }}")
            .AsString().Should().Be("RangeError");
    }

    [Theory]
    [InlineData("P1DT1H", "P1DT1H")]
    [InlineData("PT1M", "PT1M")]
    [InlineData("P1D", "P1D")]
    public void ATimeDesignatorWithAComponentStillParses(string input, string expected)
    {
        var engine = new Engine();
        engine.Evaluate($"Temporal.Duration.from('{input}').toString()").AsString().Should().Be(expected);
    }

    private static string Outcome(string expression)
        => new Engine().Evaluate($"try {{ String({expression}); }} catch (e) {{ e.constructor.name; }}").AsString();

    private static readonly string[] AnnotatedStrings =
    [
        "Temporal.Instant.from('2025-01-01T00:00Z{0}')",
        "Temporal.PlainDate.from('2025-01-01{0}')",
        "Temporal.PlainDateTime.from('2025-01-01{0}')",
        "Temporal.PlainDateTime.from('2025-01-01T00:00{0}')",
        "Temporal.PlainTime.from('T00:00{0}')",
        "Temporal.PlainTime.from('2025-01-01T00:00+01:00{0}')",
        "Temporal.PlainYearMonth.from('2025-01{0}')",
        "Temporal.PlainMonthDay.from('01-01{0}')",
    ];

    // A string that needs its time zone annotation, or that is a ZonedDateTime because of it.
    private static readonly string[] ZonedStrings =
    [
        "Temporal.ZonedDateTime.from('2025-01-01{0}')",
        "Temporal.ZonedDateTime.from('2025-01-01T00:00{0}')",
        "Temporal.ZonedDateTime.from('2025-01-01T00:00Z{0}')",
        "Temporal.ZonedDateTime.compare('2025-01-01T00:00+00:00{0}', '2025-01-01[UTC]')",
        "Temporal.Duration.from('P1M').total({{ unit: 'days', relativeTo: '2025-01-01{0}' }})",
        "Temporal.Duration.from('P1M').total({{ unit: 'days', relativeTo: '2025-01-01T00:00+00:00{0}' }})",
        "Temporal.Duration.compare('P1M', 'P30D', {{ relativeTo: '2025-01-01T00:00{0}' }})",
    ];

    // A time zone annotation these types ignore is still parsed: TimeZoneAnnotation takes a TimeZoneIdentifier and
    // comes before every other annotation (https://tc39.es/proposal-temporal/#sec-temporal-iso8601grammar).
    [Theory]
    [InlineData("[]")]
    [InlineData("[!]")]
    [InlineData("[?]")]
    [InlineData("[Europe/]")]
    [InlineData("[/Paris]")]
    [InlineData("[Europe//Paris]")]
    [InlineData("[Bad/00]")]
    [InlineData("[Central Europe]")]
    [InlineData("[+1]")]
    [InlineData("[+24:00]")]
    [InlineData("[+01:60]")]
    [InlineData("[+01-00]")]
    [InlineData("[+01:00:00]")]
    [InlineData("[UTC][UTC]")]
    [InlineData("[u-ca=iso8601][UTC]")]
    [InlineData("[foo=bar][UTC]")]
    public void AMalformedTimeZoneAnnotationIsRejected(string annotation)
    {
        foreach (var expression in AnnotatedStrings.Concat(ZonedStrings))
        {
            Outcome(string.Format(expression, annotation)).Should().Be("RangeError", expression);
        }
    }

    [Theory]
    [InlineData("[UTC]")]
    [InlineData("[!UTC]")]
    [InlineData("[America/Argentina/Buenos_Aires]")]
    [InlineData("[Etc/GMT+1]")]
    [InlineData("[Not/A.Zone_-1]")]
    [InlineData("[-23]")]
    [InlineData("[+0530]")]
    [InlineData("[-05:30]")]
    [InlineData("[UTC][foo=bar]")]
    [InlineData("[UTC][!u-ca=iso8601]")]
    public void AWellFormedTimeZoneAnnotationIsIgnored(string annotation)
    {
        foreach (var expression in AnnotatedStrings)
        {
            Outcome(string.Format(expression, annotation)).Should().Be(Outcome(string.Format(expression, "")), expression);
        }
    }

    // ZonedDateTime checks the annotations after the time zone as the other types do, with a time or without one.
    [Theory]
    [InlineData("[UTC][!foo=bar]")]
    [InlineData("[UTC][Foo=bar]")]
    [InlineData("[UTC][u-ca=mayan]")]
    [InlineData("[UTC][u-ca=iso8601][!u-ca=gregory]")]
    [InlineData("[UTC][!u-ca=iso8601][u-ca=gregory]")]
    [InlineData("[UTC]junk")]
    [InlineData("[UTC][u-ca=iso8601")]
    [InlineData("[UTC")]
    public void AMalformedAnnotationAfterTheTimeZoneIsRejected(string annotations)
    {
        foreach (var expression in ZonedStrings)
        {
            Outcome(string.Format(expression, annotations)).Should().Be("RangeError", expression);
        }
    }

    [Theory]
    [InlineData("[UTC][foo=bar]", "2025-01-01T00:00:00+00:00[UTC]")]
    [InlineData("[!UTC][!u-ca=gregory]", "2025-01-01T00:00:00+00:00[UTC][u-ca=gregory]")]
    [InlineData("[UTC][u-ca=gregory][u-ca=mayan]", "2025-01-01T00:00:00+00:00[UTC][u-ca=gregory]")]
    [InlineData("[UTC][foo=bar][u-ca=GREGORY]", "2025-01-01T00:00:00+00:00[UTC][u-ca=gregory]")]
    [InlineData("[+00:00]", "2025-01-01T00:00:00+00:00[+00:00]")]
    public void ZonedDateTimeReadsTheTimeZoneAndTheFirstCalendar(string annotations, string expected)
    {
        Outcome($"Temporal.ZonedDateTime.from('2025-01-01{annotations}')").Should().Be(expected);
        Outcome($"Temporal.ZonedDateTime.from('2025-01-01T00:00{annotations}')").Should().Be(expected);
        Outcome($"Temporal.ZonedDateTime.from('2025-01-01t00:00z{annotations}')").Should().Be(expected);
        Outcome($"Temporal.ZonedDateTime.from('2025-01-01 00:00+00{annotations}')").Should().Be(expected);
        Outcome($"Temporal.Duration.from('P1M').total({{ unit: 'days', relativeTo: '2025-01-01{annotations}' }})").Should().Be("31");
    }

    // Without a time zone annotation relativeTo is a PlainDate, and a ZonedDateTime is nothing at all.
    [Theory]
    [InlineData("2025-01-01", "31")]
    [InlineData("2025-01-01[u-ca=gregory]", "31")]
    [InlineData("2025-01-01T00:00+01:00[foo=bar]", "31")]
    [InlineData("2025-01-01T00:00Z", "RangeError")]
    [InlineData("2025-01-01[!foo=bar]", "RangeError")]
    public void AStringWithoutATimeZoneAnnotationIsNoZonedDateTime(string input, string relativeTo)
    {
        Outcome($"Temporal.ZonedDateTime.from('{input}')").Should().Be("RangeError");
        Outcome($"Temporal.Duration.from('P1M').total({{ unit: 'days', relativeTo: '{input}' }})").Should().Be(relativeTo);
    }

    [Theory]
    [InlineData("2025-01-01T00:00Z05[UTC]")]
    [InlineData("2025-01-01T00:00ZZ[UTC]")]
    [InlineData("2025-01-01T00:00Z+01:00[UTC]")]
    [InlineData("2025-01-01T[UTC]")]
    [InlineData("2025-01-01Z[UTC]")]
    [InlineData("2025-01-01+00:00[UTC]")]
    public void WhatStandsBeforeTheAnnotationsIsADateAndMaybeATime(string input)
    {
        Outcome($"Temporal.ZonedDateTime.from('{input}')").Should().Be("RangeError");
        Outcome($"Temporal.PlainDate.from('{input}')").Should().Be("RangeError");
        Outcome($"Temporal.PlainDateTime.from('{input}')").Should().Be("RangeError");
    }

    // Annotations alone used to end the run with an ArgumentOutOfRangeException from the CLR.
    [Theory]
    [InlineData("[UTC]")]
    [InlineData("[u-ca=iso8601]")]
    [InlineData("[UTC][u-ca=iso8601]")]
    public void AnnotationsAloneAreNoString(string input)
    {
        foreach (var type in new[] { "Instant", "PlainDate", "PlainDateTime", "PlainMonthDay", "PlainTime", "PlainYearMonth", "ZonedDateTime" })
        {
            Outcome($"Temporal.{type}.from('{input}')").Should().Be("RangeError", type);
        }

        Outcome($"Temporal.Duration.from('P1M').total({{ unit: 'days', relativeTo: '{input}' }})").Should().Be("RangeError");
        Outcome($"Temporal.PlainDate.from('2025-01-01').withCalendar('{input}')").Should().Be("RangeError");
    }

    // The string, its time zone and its calendar are read before the options
    // (https://tc39.es/proposal-temporal/#sec-temporal-totemporalzoneddatetime).
    [Theory]
    [InlineData("2025-01-01[Not/AZone]")]
    [InlineData("2025-01-01T00:00[UTC][u-ca=mayan]")]
    [InlineData("2025-01-01")]
    public void AZonedDateTimeStringIsReadBeforeTheOptions(string input)
    {
        Outcome($"Temporal.ZonedDateTime.from('{input}', {{ get disambiguation() {{ throw new TypeError(); }} }})")
            .Should().Be("RangeError");
    }

    // PlainDateTime takes a date alone, annotated or not, and the calendar the annotation names. It used to read the
    // annotation as part of the date, and to fall back to iso8601 for a calendar it did not know.
    [Theory]
    [InlineData("2025-01-01[u-ca=gregory]", "2025-01-01T00:00:00[u-ca=gregory]")]
    [InlineData("2025-01-01[UTC][u-ca=gregory]", "2025-01-01T00:00:00[u-ca=gregory]")]
    [InlineData("+002025-01-01[u-ca=iso8601]", "2025-01-01T00:00:00")]
    [InlineData("2025-01-01T10:00+01:00[Europe/Paris][u-ca=gregory]", "2025-01-01T10:00:00[u-ca=gregory]")]
    [InlineData("2025-01-01T10:00[u-ca=mayan]", "RangeError")]
    [InlineData("2025-01-01[u-ca=mayan]", "RangeError")]
    [InlineData("2025-01-01T10:00[UTC", "RangeError")]
    [InlineData("2025-01-01T10:00[UTC]junk", "RangeError")]
    public void PlainDateTimeReadsTheAnnotationsOfADate(string input, string expected)
    {
        Outcome($"Temporal.PlainDateTime.from('{input}')").Should().Be(expected);
    }

    // islamic and islamic-rgsa are for Intl.DateTimeFormat alone, but 4.x has always taken them in a string and as an
    // argument, and scripts may rely on it. Only a property bag refuses them.
    [Theory]
    [InlineData("new Temporal.PlainDate(2025, 1, 1, '{0}')")]
    [InlineData("new Temporal.PlainDateTime(2025, 1, 1, 0, 0, 0, 0, 0, 0, '{0}')")]
    [InlineData("new Temporal.PlainYearMonth(2025, 1, '{0}')")]
    [InlineData("new Temporal.PlainMonthDay(1, 1, '{0}')")]
    [InlineData("new Temporal.ZonedDateTime(0n, 'UTC', '{0}')")]
    [InlineData("Temporal.PlainDate.from('2025-01-01').withCalendar('{0}')")]
    [InlineData("Temporal.PlainDate.from('2025-01-01').withCalendar('2025-01-01[u-ca={0}]')")]
    [InlineData("Temporal.PlainDateTime.from('2025-01-01T00:00').withCalendar('{0}')")]
    [InlineData("Temporal.ZonedDateTime.from('2025-01-01T00:00[UTC]').withCalendar('{0}')")]
    [InlineData("Temporal.PlainDate.from('2025-01-01[u-ca={0}]')")]
    [InlineData("Temporal.PlainDate.from('2025-01-01[u-ca={0}]').toPlainMonthDay()")]
    [InlineData("Temporal.PlainMonthDay.from('2025-01-01[u-ca={0}]')")]
    [InlineData("Temporal.PlainMonthDay.from('2025-01-01T00:00[u-ca={0}]')")]
    public void TheObservationalIslamicCalendarsStayAvailable(string expression)
    {
        foreach (var calendar in new[] { "islamic", "islamic-rgsa", "islamic-civil" })
        {
            Outcome(string.Format(expression, calendar)).Should().EndWith($"[u-ca={calendar}]");
            Outcome($"Temporal.PlainDate.from({{ year: 1446, month: 1, day: 1, calendar: '{calendar}' }})")
                .Should().EndWith(calendar == "islamic-civil" ? "[u-ca=islamic-civil]" : "RangeError");
        }
    }

    [Theory]
    [InlineData("Temporal.PlainDate.from('2025-03-05[u-ca={0}]').with({{ day: 1 }})", "2025-03-01[u-ca={0}]")]
    [InlineData("Temporal.PlainDate.from('2025-03-05[u-ca={0}]').with({{ month: 4, monthCode: 'M04' }})", "2025-04-05[u-ca={0}]")]
    [InlineData("Temporal.PlainDate.from('2025-03-05[u-ca={0}]').with({{ year: 2024 }})", "2024-03-05[u-ca={0}]")]
    [InlineData("Temporal.PlainDateTime.from('2025-03-05T01:00[u-ca={0}]').with({{ hour: 2 }})", "2025-03-05T02:00:00[u-ca={0}]")]
    [InlineData("Temporal.ZonedDateTime.from('2025-03-05T01:00[UTC][u-ca={0}]').with({{ hour: 2 }})", "2025-03-05T02:00:00+00:00[UTC][u-ca={0}]")]
    [InlineData("Temporal.PlainYearMonth.from('2025-03-05[u-ca={0}]').with({{ monthCode: 'M04' }})", "2025-04-01[u-ca={0}]")]
    [InlineData("Temporal.PlainMonthDay.from('2025-03-05[u-ca={0}]').with({{ day: 6 }})", "1972-03-06[u-ca={0}]")]
    [InlineData("Temporal.PlainYearMonth.from('2025-03-05[u-ca={0}]').toPlainDate({{ day: 6 }})", "2025-03-06[u-ca={0}]")]
    [InlineData("Temporal.PlainMonthDay.from('2025-03-05[u-ca={0}]').toPlainDate({{ year: 2024 }})", "2024-03-05[u-ca={0}]")]
    public void ADateInAnObservationalIslamicCalendarTakesOtherFields(string expression, string expected)
    {
        foreach (var calendar in new[] { "islamic", "islamic-rgsa" })
        {
            Outcome(string.Format(expression, calendar)).Should().Be(string.Format(expected, calendar));
        }
    }

    // A key starts with a lowercase letter or '_' and a value has no empty component
    // (https://tc39.es/proposal-temporal/#sec-temporal-iso8601grammar).
    [Theory]
    [InlineData("[1foo=bar]")]
    [InlineData("[-a=b]")]
    [InlineData("[=b]")]
    [InlineData("[Foo=bar]")]
    [InlineData("[foo=]")]
    [InlineData("[foo=a_b]")]
    [InlineData("[foo=a--b]")]
    [InlineData("[foo=-a]")]
    [InlineData("[foo=a-]")]
    [InlineData("[foo=a=b]")]
    [InlineData("[u-ca=]")]
    public void AMalformedAnnotationKeyOrValueIsRejected(string annotation)
    {
        foreach (var expression in AnnotatedStrings)
        {
            Outcome(string.Format(expression, annotation)).Should().Be("RangeError", expression);
        }

        foreach (var expression in ZonedStrings)
        {
            Outcome(string.Format(expression, "[UTC]" + annotation)).Should().Be("RangeError", expression);
        }

        Outcome(TimeZoneOf("2025-01-01T00:00Z" + annotation)).Should().Be("RangeError");
        Outcome(CalendarOf("2025-01-01" + annotation)).Should().Be("RangeError");
    }

    [Theory]
    [InlineData("[_=0]")]
    [InlineData("[a_1-b=A-1-z]")]
    public void AWellFormedUnknownAnnotationIsIgnored(string annotation)
    {
        foreach (var expression in AnnotatedStrings)
        {
            Outcome(string.Format(expression, annotation)).Should().Be(Outcome(string.Format(expression, "")), expression);
        }

        Outcome(TimeZoneOf("2025-01-01T00:00Z" + annotation)).Should().Be("UTC");
        Outcome(CalendarOf("2025-01-01" + annotation)).Should().Be("iso8601");
    }

    private static string TimeZoneOf(string timeZone)
        => $"Temporal.Instant.from('2025-01-01T00:00Z').toZonedDateTimeISO('{timeZone}').timeZoneId";

    private static string CalendarOf(string calendar)
        => $"Temporal.PlainDate.from('2025-01-01').withCalendar('{calendar}').calendarId";

    // A time zone is an identifier, or an ISO string that has one in its annotation, a Z or an offset, in this order
    // (https://tc39.es/proposal-temporal/#sec-temporal-parsetemporaltimezonestring). The whole string is checked.
    [Theory]
    [InlineData("2025-01-01T00:00[UTC]", "UTC")]
    [InlineData("2025-01-01T00:00[!UTC]", "UTC")]
    [InlineData("2025-01-01T00:00+01:00[UTC][u-ca=mayan]", "UTC")]
    [InlineData("2025-01-01T00:00+01:00:00[UTC]", "UTC")]
    [InlineData("2025-01-01T00:00Z[-05:30]", "-05:30")]
    [InlineData("2025-01-01[UTC]", "UTC")]
    [InlineData("2025-01[UTC]", "UTC")]
    [InlineData("202501[UTC]", "UTC")]
    [InlineData("+002025-01[UTC]", "UTC")]
    [InlineData("01-01[UTC]", "UTC")]
    [InlineData("--0229[UTC]", "UTC")]
    [InlineData("T10[UTC]", "UTC")]
    [InlineData("2025-01-01t00:00z", "UTC")]
    [InlineData("2025-01-01 00:00-0530", "-05:30")]
    [InlineData("T10:00+01:00", "+01:00")]
    [InlineData("10:00-05", "-05:00")]
    [InlineData("2021-13", "-13:00")]
    [InlineData("utc", "UTC")]
    [InlineData("+01", "+01:00")]
    [InlineData("-00:00", "+00:00")]
    [InlineData("-00", "+00:00")]
    [InlineData("2025-01-01[u-ca=iso8601][UTC]", "RangeError")]
    [InlineData("2025-01-01[UTC", "RangeError")]
    [InlineData("2025-01-01T00:00[UTC][UTC]", "RangeError")]
    [InlineData("2025-01-01T00:00[UTC][!foo=bar]", "RangeError")]
    [InlineData("2025-01-01T00:00[UTC]x", "RangeError")]
    [InlineData("2025-01[UTC][u-ca=gregory]", "RangeError")]
    [InlineData("garbage[UTC]", "RangeError")]
    [InlineData("2025-13-45T99:99[UTC]", "RangeError")]
    [InlineData("2025-13-45T99:99Z", "RangeError")]
    [InlineData("-000000-01-01T00:00Z", "RangeError")]
    [InlineData("---01-01[UTC]", "RangeError")]
    [InlineData("-01-01[UTC]", "RangeError")]
    [InlineData("02-30[UTC]", "RangeError")]
    [InlineData("T10:00Z", "RangeError")]
    [InlineData("T10:00", "RangeError")]
    [InlineData("2025-01-01", "RangeError")]
    [InlineData("2025-01-01T00:00+01:00:00", "RangeError")]
    [InlineData("+01:00:00", "RangeError")]
    [InlineData("+ 1:00", "RangeError")]
    [InlineData("+01:00\\n", "RangeError")]
    [InlineData("", "RangeError")]
    public void ATimeZoneStringIsCheckedWhole(string input, string expected)
    {
        Outcome(TimeZoneOf(input)).Should().Be(expected);
    }

    [Fact]
    public void ANegativeZeroOffsetIsTheSameTimeZoneAsAPositiveOne()
    {
        Outcome("Temporal.ZonedDateTime.from('2025-01-01[-00:00]').equals('2025-01-01[+00:00]')").Should().Be("true");
        Outcome("new Temporal.ZonedDateTime(0n, '-00').timeZoneId").Should().Be("+00:00");
    }

    // The constructor takes an identifier alone (https://tc39.es/proposal-temporal/#sec-temporal.zoneddatetime).
    [Theory]
    [InlineData("UTC", "UTC")]
    [InlineData("-0530", "-05:30")]
    [InlineData("2025-01-01T00:00[UTC]", "RangeError")]
    [InlineData("2025-01-01T00:00Z", "RangeError")]
    [InlineData("2025-01-01[UTC", "RangeError")]
    [InlineData("T10:00+01:00", "RangeError")]
    [InlineData("", "RangeError")]
    public void TheZonedDateTimeConstructorTakesNoIsoString(string timeZone, string expected)
    {
        Outcome($"new Temporal.ZonedDateTime(0n, '{timeZone}').timeZoneId").Should().Be(expected);
    }

    // https://tc39.es/proposal-temporal/#sec-temporal-totemporalcalendaridentifier
    [Theory]
    [InlineData("GREGORY", "gregory")]
    [InlineData("2025-01-01T00:00Z[UTC][u-ca=GREGORY]", "gregory")]
    [InlineData("2025-01-01[u-ca=gregory][u-ca=mayan]", "gregory")]
    [InlineData("T10:00[u-ca=gregory]", "gregory")]
    [InlineData("2025-01-01", "iso8601")]
    [InlineData("2025-01[u-ca=ISO8601]", "iso8601")]
    [InlineData("1214", "iso8601")]
    [InlineData("--12-14", "iso8601")]
    [InlineData("2025-01-01[foo=u-ca=gregory]", "RangeError")]
    [InlineData("2025-01-01[u-ca=gregory]x", "RangeError")]
    [InlineData("2025-01-01[u-ca=mayan]", "RangeError")]
    [InlineData("2025-01[u-ca=gregory]", "RangeError")]
    [InlineData("12-14[u-ca=gregory]", "RangeError")]
    [InlineData("2025-99-99", "RangeError")]
    [InlineData("99:99", "RangeError")]
    [InlineData("", "RangeError")]
    public void ACalendarStringIsCheckedWhole(string input, string expected)
    {
        Outcome(CalendarOf(input)).Should().Be(expected);
    }

    // The calendar of a constructor is a name: no ISO string, and no Temporal object either.
    [Theory]
    [InlineData("new Temporal.PlainDate(2025, 1, 1, {0})")]
    [InlineData("new Temporal.PlainDateTime(2025, 1, 1, 0, 0, 0, 0, 0, 0, {0})")]
    [InlineData("new Temporal.PlainYearMonth(2025, 1, {0})")]
    [InlineData("new Temporal.PlainMonthDay(1, 1, {0})")]
    [InlineData("new Temporal.ZonedDateTime(0n, 'UTC', {0})")]
    public void AConstructorTakesTheNameOfACalendar(string expression)
    {
        Outcome(string.Format(expression, "'Gregory'")).Should().Contain("[u-ca=gregory]");
        Outcome(string.Format(expression, "undefined")).Should().NotContain("u-ca");

        foreach (var calendar in new[] { "'2025-01-01'", "'2025-01-01[u-ca=gregory]'", "'--01-01'", "'T10'", "''" })
        {
            Outcome(string.Format(expression, calendar)).Should().Be("RangeError", calendar);
        }

        foreach (var calendar in new[] { "Temporal.PlainDate.from('2025-01-01')", "null", "1" })
        {
            Outcome(string.Format(expression, calendar)).Should().Be("TypeError", calendar);
        }
    }

    // A time may have an offset and stand after a date, and both are checked. '-' separates no parts of a time, so what
    // follows it is an offset. https://tc39.es/proposal-temporal/#sec-temporal-totemporaltime
    [Theory]
    [InlineData("13-14", "13:00:00")]
    [InlineData("T12-14", "12:00:00")]
    [InlineData("2021-13", "20:21:00")]
    [InlineData("T2021-12", "20:21:00")]
    [InlineData("1060", "RangeError")]
    [InlineData("152330.5", "15:23:30.5")]
    [InlineData("10:59:60", "10:59:59")]
    [InlineData("2025-01-01 10:00-05:00[UTC][u-ca=mayan]", "10:00:00")]
    [InlineData("12-14", "RangeError")]
    [InlineData("2021-12", "RangeError")]
    [InlineData("0229", "RangeError")]
    [InlineData("0230", "02:30:00")]
    [InlineData("12-34-56", "RangeError")]
    [InlineData("T10:60", "RangeError")]
    [InlineData("10:00+ 1:00", "RangeError")]
    [InlineData("10:00+01:60", "RangeError")]
    [InlineData(" 10:00", "RangeError")]
    [InlineData("2025-01-01", "RangeError")]
    [InlineData("2025-01-01T10:00Z", "RangeError")]
    [InlineData("2025-01T10:00", "RangeError")]
    [InlineData("2025-13-45T10:00", "RangeError")]
    [InlineData("garbageT10:00", "RangeError")]
    public void PlainTimeChecksWhatStandsAroundTheTime(string input, string expected)
    {
        Outcome($"Temporal.PlainTime.from('{input}')").Should().Be(expected);
    }

    // The separators of a date, a time and an offset are all there or all left out, and no part may be out of range.
    [Theory]
    [InlineData("2025-01-01T00:00:60Z", "2025-01-01T00:00:59Z")]
    [InlineData("20250101T000000.5+01", "2024-12-31T23:00:00.5Z")]
    [InlineData("2025-01-01T00:00+01:00:30.5", "2024-12-31T22:59:29.5Z")]
    [InlineData("2025-0101T00:00Z", "RangeError")]
    [InlineData("2025-01-01T12:3456Z", "RangeError")]
    [InlineData("2025-01-01T00:60Z", "RangeError")]
    [InlineData("2025-01-01T00:00+01:60", "RangeError")]
    [InlineData("2025-01-01T00:00+01:00:60", "RangeError")]
    [InlineData("2025-01-01T00:00", "RangeError")]
    [InlineData("2025-01-01Z", "RangeError")]
    [InlineData("T00:00Z", "RangeError")]
    [InlineData("+275760-09-13T00:00:00.000000001Z", "RangeError")]
    [InlineData("+275760-09-13T00:00Z", "+275760-09-13T00:00:00Z")]
    [InlineData("-271821-04-20T00:00Z", "-271821-04-20T00:00:00Z")]
    [InlineData("-271821-04-20T00:00+00:01", "RangeError")]
    public void AnInstantStringIsCheckedWhole(string input, string expected)
    {
        Outcome($"Temporal.Instant.from('{input}')").Should().Be(expected);
    }

    // \d takes any Unicode digit, and parsing one ended the run with a FormatException from the CLR. $ takes a newline.
    [Theory]
    [InlineData("Temporal.PlainDate.from('\\u0662\\u0660\\u0662\\u0665-01-01')")]
    [InlineData("Temporal.PlainTime.from('\\u0661\\u0660:00')")]
    [InlineData("Temporal.PlainDateTime.from('2025-01-01T\\u0661\\u0660:00')")]
    [InlineData("Temporal.Instant.from('2025-01-01T00:00+\\u0660\\u0661:00')")]
    [InlineData("Temporal.Duration.from('P\\u0661Y')")]
    [InlineData("Temporal.PlainDate.from('2025-01-01\\n')")]
    [InlineData("Temporal.PlainTime.from('10:00\\n')")]
    [InlineData("Temporal.PlainDateTime.from('2025-01-01T10:00\\n')")]
    [InlineData("Temporal.ZonedDateTime.from('2025-01-01\\n[UTC]')")]
    [InlineData("Temporal.Instant.from('2025-01-01T00:00Z\\n')")]
    [InlineData("Temporal.Duration.from('P1D\\n')")]
    public void OnlyAsciiDigitsAndNoTrailingNewline(string expression)
    {
        Outcome(expression).Should().Be("RangeError");
    }

    [Fact]
    public void ZonedDateTimeRejectsAMinuteOfSixty()
    {
        Outcome("Temporal.ZonedDateTime.from('2025-01-01T10:60[UTC]')").Should().Be("RangeError");
        Outcome("Temporal.ZonedDateTime.from('2025-01-01T10:59:60[UTC]')").Should().Be("2025-01-01T10:59:59+00:00[UTC]");
    }

    // A date, a date-time, a year-month and a month-day ignore the offset of a string, and all but a date-time its time, but the
    // string has to be right (https://tc39.es/proposal-temporal/#sec-temporal-parseisodatetime). A Z is for an exact time alone.
    [Theory]
    [InlineData("2025-01-01T12:34+24:00")]
    [InlineData("2025-01-01T12:34+01:60")]
    [InlineData("2025-01-01T12:34+01:00:60")]
    [InlineData("2025-01-01T12-34")]
    [InlineData("2025-01-01T12:3456")]
    [InlineData("2025-01-01T12:60")]
    [InlineData("2025-01-01T12:34Z")]
    [InlineData("2025-01-01T12:34z")]
    [InlineData("2025-01-01+01:00")]
    [InlineData("2025-01-01\n")]
    [InlineData("2025-0101")]
    [InlineData("2025-02-29")]
    [InlineData("-000000-01-01")]
    [InlineData("2025-01-01[u-ca=mayan]")]
    [InlineData("T12:34")]
    [InlineData("")]
    public void APlainDateChecksWhatItIgnores(string input)
    {
        foreach (var type in new[] { "PlainDate", "PlainDateTime", "PlainYearMonth", "PlainMonthDay" })
        {
            Outcome($"Temporal.{type}.from({JsonString(input)})").Should().Be("RangeError", type);
        }
    }

    [Theory]
    [InlineData("PlainDate", "2025-01-01T12-14", "2025-01-01")]
    [InlineData("PlainDate", "-271821-04-19", "-271821-04-19")]
    [InlineData("PlainDate", "-271821-04-18", "RangeError")]
    [InlineData("PlainDate", "+275760-09-14", "RangeError")]
    [InlineData("PlainDate", "2025-01", "RangeError")]
    [InlineData("PlainDateTime", "2025-01-01T12-14", "2025-01-01T12:00:00")]
    [InlineData("PlainDateTime", "20250101t123460", "2025-01-01T12:34:59")]
    [InlineData("PlainDateTime", "-271821-04-19", "RangeError")]
    [InlineData("PlainDateTime", "-271821-04-19T00:00:00.000000001", "-271821-04-19T00:00:00.000000001")]
    [InlineData("PlainDateTime", "+275760-09-14", "RangeError")]
    [InlineData("PlainYearMonth", "2025-01", "2025-01")]
    [InlineData("PlainYearMonth", "+00202501", "2025-01")]
    [InlineData("PlainYearMonth", "+0020250101", "2025-01")]
    [InlineData("PlainYearMonth", "2025-01-15T10:00+01:00[UTC]", "2025-01")]
    [InlineData("PlainYearMonth", "-271821-04", "-271821-04")]
    [InlineData("PlainYearMonth", "-271821-03", "RangeError")]
    [InlineData("PlainYearMonth", "+275760-10", "RangeError")]
    [InlineData("PlainYearMonth", "20250-01", "RangeError")]
    [InlineData("PlainYearMonth", "2025-01T10:00", "RangeError")]
    [InlineData("PlainYearMonth", "2025-01\n", "RangeError")]
    [InlineData("PlainYearMonth", "01-01", "RangeError")]
    [InlineData("PlainYearMonth", "2025-01[u-ca=gregory]", "RangeError")]
    [InlineData("PlainMonthDay", "01-31", "01-31")]
    [InlineData("PlainMonthDay", "--0229", "02-29")]
    [InlineData("PlainMonthDay", "01-01\n", "RangeError")]
    [InlineData("PlainMonthDay", "01-01T10:00", "RangeError")]
    [InlineData("PlainMonthDay", "2025-01", "RangeError")]
    [InlineData("PlainMonthDay", "01-01[u-ca=gregory]", "RangeError")]
    [InlineData("PlainMonthDay", "+999999-01-01", "01-01")]
    [InlineData("PlainMonthDay", "+999999-01-01T00:00", "01-01")]
    [InlineData("PlainMonthDay", "+999999-01-01[u-ca=gregory]", "RangeError")]
    public void APlainTypeReadsWhatItNeedsOfAString(string type, string input, string expected)
        => Outcome($"Temporal.{type}.from({JsonString(input)})").Should().Be(expected);

    // In a calendar other than iso8601 the two types keep a reference date: the first day of the calendar's month, and the
    // calendar's day in or before 1972. A time in the string changes nothing.
    // https://tc39.es/proposal-temporal/#sec-temporal-totemporalyearmonth
    // https://tc39.es/proposal-temporal/#sec-temporal-totemporalmonthday
    [Theory]
    [InlineData("PlainYearMonth", "2025-01-15", "gregory", "2025-01-01[u-ca=gregory]")]
    [InlineData("PlainYearMonth", "2023-01-15", "hebrew", "2022-12-25[u-ca=hebrew]")]
    [InlineData("PlainMonthDay", "2025-01-15", "gregory", "1972-01-15[u-ca=gregory]")]
    [InlineData("PlainMonthDay", "2023-01-15", "hebrew", "1972-12-27[u-ca=hebrew]")]
    public void AStringInAnotherCalendarGivesTheReferenceDateOfThatCalendar(string type, string date, string calendar, string expected)
    {
        Outcome($"Temporal.{type}.from('{date}[u-ca={calendar}]')").Should().Be(expected);
        Outcome($"Temporal.{type}.from('{date}T10:00[u-ca={calendar}]')").Should().Be(expected);

        // The same as through a date
        Outcome($"Temporal.PlainDate.from('{date}[u-ca={calendar}]').to{type}()").Should().Be(expected);
    }

    private static string JsonString(string value) => "'" + value.Replace("\n", "\\n") + "'";

    /// <summary>
    /// The options of <c>from</c> are read between the string and the limits, as
    /// https://tc39.es/proposal-temporal/#sec-temporal-totemporaldate orders them: a string that is no date at all is
    /// refused without reading them, and one outside the limits only after it.
    /// </summary>
    [Theory]
    [InlineData("PlainDate", "+999999-01-01")]
    [InlineData("PlainDateTime", "-999999-01-01T00:00")]
    [InlineData("PlainYearMonth", "+999999-01")]
    [InlineData("PlainMonthDay", "+999999-01-01[u-ca=gregory]")]
    [InlineData("ZonedDateTime", "+999999-01-01[UTC]")]
    public void OptionsAreReadBeforeAStringIsCheckedAgainstTheLimits(string type, string outside)
    {
        const string Overflow = "{ get overflow() { log.push('read'); return 'reject'; } }";
        Outcome(outside, Overflow).Should().Be("read,RangeError");
        Outcome(outside, "null").Should().Be("TypeError");
        Outcome("nonsense", Overflow).Should().Be("RangeError");
        Outcome("2025-01-01[UTC][u-ca=nope]", Overflow).Should().Be("RangeError");
        Outcome("2025-01-01[UTC]", Overflow).Should().Be("read,ok");

        string Outcome(string text, string options)
        {
            var engine = new Engine();
            return engine.Evaluate($$"""
                (() => {
                    const log = [];
                    try { Temporal.{{type}}.from('{{text}}', {{options}}); log.push('ok'); } catch (e) { log.push(e.constructor.name); }
                    return log.join();
                })()
                """).AsString();
        }
    }

    /// <summary>
    /// The reference date of a month and day is the latest one up to the end of 1972
    /// (https://tc39.es/proposal-temporal/#sec-temporal-nonisomonthdaytoisoreferencedate). 1972 has 366 days, so a calendar
    /// year of 365 leaves one date that falls in it twice. The expected values are V8's.
    /// </summary>
    [Theory]
    [InlineData("M04", 21, "1972-12-30")]
    [InlineData("M04", 22, "1972-12-31")]
    [InlineData("M04", 23, "1972-01-02")]
    [InlineData("M01", 31, "1972-10-10")]
    [InlineData("M13", 5, "1972-09-10")]
    [InlineData("M13", 6, "1971-09-11")]
    [InlineData("M13", 7, "1971-09-11")]
    public void AFixedEpochMonthDayTakesItsLatestReferenceDate(string monthCode, int day, string expected)
    {
        foreach (var calendar in new[] { "coptic", "ethiopic", "ethioaa" })
        {
            var engine = new Engine();
            engine.Evaluate($"Temporal.PlainMonthDay.from({{ monthCode: '{monthCode}', day: {day}, calendar: '{calendar}' }}).toString()")
                .AsString().Should().Be($"{expected}[u-ca={calendar}]");
        }
    }

    [Fact]
    public void AFixedEpochMonthDayStringTakesItsLatestReferenceDate()
    {
        var engine = new Engine();
        engine.Evaluate("Temporal.PlainMonthDay.from('1972-01-01[u-ca=coptic]').toString()").AsString().Should().Be("1972-12-31[u-ca=coptic]");
        engine.Evaluate("Temporal.PlainDate.from('2024-12-31[u-ca=coptic]').toPlainMonthDay().toString()").AsString().Should().Be("1972-12-31[u-ca=coptic]");
    }
}
