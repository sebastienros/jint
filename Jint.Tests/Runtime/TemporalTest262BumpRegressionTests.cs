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
    [TestCase("1000000000000004", 29)]
    [TestCase("1000000000000005", 28)]
    [TestCase("1000000000000000", 29)]
    [TestCase("1000000000000100", 28)]
    [TestCase("-1000000000000004", 29)]
    [TestCase("-1000000000000100", 28)]
    [TestCase("2 ** 60", 29)]
    public void PlainMonthDayFromUsesTheExactYearForLeapStatus(string year, int expectedDay)
    {
        var engine = new Engine();
        engine.Evaluate($"Temporal.PlainMonthDay.from({{ year: {year}, monthCode: 'M02', day: 29 }}).day")
            .AsNumber().Should().Be(expectedDay);
    }

    [TestCase("1000000000000004", 29)]
    [TestCase("1000000000000005", 28)]
    [TestCase("-1000000000000004", 29)]
    [TestCase("-1000000000000100", 28)]
    public void PlainMonthDayWithUsesTheExactYearForLeapStatus(string year, int expectedDay)
    {
        var engine = new Engine();
        engine.Evaluate($"Temporal.PlainMonthDay.from('03-01').with({{ year: {year}, monthCode: 'M02', day: 29 }}).day")
            .AsNumber().Should().Be(expectedDay);
    }

    [Test]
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
    [TestCase("Temporal.Duration.from('P1DT')")]
    [TestCase("Temporal.Duration.from('P1YT')")]
    [TestCase("Temporal.Duration.from('-P1Y1M1W1DT')")]
    [TestCase("Temporal.PlainDate.from('2020-01-01').add('P1DT')")]
    [TestCase("Temporal.Duration.compare('P1DT', 'P1D')")]
    public void ADanglingTimeDesignatorIsRejected(string expression)
    {
        var engine = new Engine();
        engine.Evaluate($"try {{ {expression}; 'no exception'; }} catch (e) {{ e.constructor.name; }}")
            .AsString().Should().Be("RangeError");
    }

    [TestCase("P1DT1H", "P1DT1H")]
    [TestCase("PT1M", "PT1M")]
    [TestCase("P1D", "P1D")]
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
    [TestCase("[]")]
    [TestCase("[!]")]
    [TestCase("[?]")]
    [TestCase("[Europe/]")]
    [TestCase("[/Paris]")]
    [TestCase("[Europe//Paris]")]
    [TestCase("[Bad/00]")]
    [TestCase("[Central Europe]")]
    [TestCase("[+1]")]
    [TestCase("[+24:00]")]
    [TestCase("[+01:60]")]
    [TestCase("[+01-00]")]
    [TestCase("[+01:00:00]")]
    [TestCase("[UTC][UTC]")]
    [TestCase("[u-ca=iso8601][UTC]")]
    [TestCase("[foo=bar][UTC]")]
    public void AMalformedTimeZoneAnnotationIsRejected(string annotation)
    {
        foreach (var expression in AnnotatedStrings.Concat(ZonedStrings))
        {
            Outcome(string.Format(expression, annotation)).Should().Be("RangeError", expression);
        }
    }

    [TestCase("[UTC]")]
    [TestCase("[!UTC]")]
    [TestCase("[America/Argentina/Buenos_Aires]")]
    [TestCase("[Etc/GMT+1]")]
    [TestCase("[Not/A.Zone_-1]")]
    [TestCase("[-23]")]
    [TestCase("[+0530]")]
    [TestCase("[-05:30]")]
    [TestCase("[UTC][foo=bar]")]
    [TestCase("[UTC][!u-ca=iso8601]")]
    public void AWellFormedTimeZoneAnnotationIsIgnored(string annotation)
    {
        foreach (var expression in AnnotatedStrings)
        {
            Outcome(string.Format(expression, annotation)).Should().Be(Outcome(string.Format(expression, "")), expression);
        }
    }

    // ZonedDateTime checks the annotations after the time zone as the other types do, with a time or without one.
    [TestCase("[UTC][!foo=bar]")]
    [TestCase("[UTC][Foo=bar]")]
    [TestCase("[UTC][u-ca=mayan]")]
    [TestCase("[UTC][u-ca=iso8601][!u-ca=gregory]")]
    [TestCase("[UTC][!u-ca=iso8601][u-ca=gregory]")]
    [TestCase("[UTC]junk")]
    [TestCase("[UTC][u-ca=iso8601")]
    [TestCase("[UTC")]
    public void AMalformedAnnotationAfterTheTimeZoneIsRejected(string annotations)
    {
        foreach (var expression in ZonedStrings)
        {
            Outcome(string.Format(expression, annotations)).Should().Be("RangeError", expression);
        }
    }

    [TestCase("[UTC][foo=bar]", "2025-01-01T00:00:00+00:00[UTC]")]
    [TestCase("[!UTC][!u-ca=gregory]", "2025-01-01T00:00:00+00:00[UTC][u-ca=gregory]")]
    [TestCase("[UTC][u-ca=gregory][u-ca=mayan]", "2025-01-01T00:00:00+00:00[UTC][u-ca=gregory]")]
    [TestCase("[UTC][foo=bar][u-ca=GREGORY]", "2025-01-01T00:00:00+00:00[UTC][u-ca=gregory]")]
    [TestCase("[+00:00]", "2025-01-01T00:00:00+00:00[+00:00]")]
    public void ZonedDateTimeReadsTheTimeZoneAndTheFirstCalendar(string annotations, string expected)
    {
        Outcome($"Temporal.ZonedDateTime.from('2025-01-01{annotations}')").Should().Be(expected);
        Outcome($"Temporal.ZonedDateTime.from('2025-01-01T00:00{annotations}')").Should().Be(expected);
        Outcome($"Temporal.ZonedDateTime.from('2025-01-01t00:00z{annotations}')").Should().Be(expected);
        Outcome($"Temporal.ZonedDateTime.from('2025-01-01 00:00+00{annotations}')").Should().Be(expected);
        Outcome($"Temporal.Duration.from('P1M').total({{ unit: 'days', relativeTo: '2025-01-01{annotations}' }})").Should().Be("31");
    }

    // Without a time zone annotation relativeTo is a PlainDate, and a ZonedDateTime is nothing at all.
    [TestCase("2025-01-01", "31")]
    [TestCase("2025-01-01[u-ca=gregory]", "31")]
    [TestCase("2025-01-01T00:00+01:00[foo=bar]", "31")]
    [TestCase("2025-01-01T00:00Z", "RangeError")]
    [TestCase("2025-01-01[!foo=bar]", "RangeError")]
    public void AStringWithoutATimeZoneAnnotationIsNoZonedDateTime(string input, string relativeTo)
    {
        Outcome($"Temporal.ZonedDateTime.from('{input}')").Should().Be("RangeError");
        Outcome($"Temporal.Duration.from('P1M').total({{ unit: 'days', relativeTo: '{input}' }})").Should().Be(relativeTo);
    }

    [TestCase("2025-01-01T00:00Z05[UTC]")]
    [TestCase("2025-01-01T00:00ZZ[UTC]")]
    [TestCase("2025-01-01T00:00Z+01:00[UTC]")]
    [TestCase("2025-01-01T[UTC]")]
    [TestCase("2025-01-01Z[UTC]")]
    [TestCase("2025-01-01+00:00[UTC]")]
    public void WhatStandsBeforeTheAnnotationsIsADateAndMaybeATime(string input)
    {
        Outcome($"Temporal.ZonedDateTime.from('{input}')").Should().Be("RangeError");
        Outcome($"Temporal.PlainDate.from('{input}')").Should().Be("RangeError");
        Outcome($"Temporal.PlainDateTime.from('{input}')").Should().Be("RangeError");
    }

    // Annotations alone used to end the run with an ArgumentOutOfRangeException from the CLR.
    [TestCase("[UTC]")]
    [TestCase("[u-ca=iso8601]")]
    [TestCase("[UTC][u-ca=iso8601]")]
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
    [TestCase("2025-01-01[Not/AZone]")]
    [TestCase("2025-01-01T00:00[UTC][u-ca=mayan]")]
    [TestCase("2025-01-01")]
    public void AZonedDateTimeStringIsReadBeforeTheOptions(string input)
    {
        Outcome($"Temporal.ZonedDateTime.from('{input}', {{ get disambiguation() {{ throw new TypeError(); }} }})")
            .Should().Be("RangeError");
    }

    // PlainDateTime takes a date alone, annotated or not, and the calendar the annotation names. It used to read the
    // annotation as part of the date, and to fall back to iso8601 for a calendar it did not know.
    [TestCase("2025-01-01[u-ca=gregory]", "2025-01-01T00:00:00[u-ca=gregory]")]
    [TestCase("2025-01-01[UTC][u-ca=gregory]", "2025-01-01T00:00:00[u-ca=gregory]")]
    [TestCase("+002025-01-01[u-ca=iso8601]", "2025-01-01T00:00:00")]
    [TestCase("2025-01-01T10:00+01:00[Europe/Paris][u-ca=gregory]", "2025-01-01T10:00:00[u-ca=gregory]")]
    [TestCase("2025-01-01T10:00[u-ca=mayan]", "RangeError")]
    [TestCase("2025-01-01[u-ca=mayan]", "RangeError")]
    [TestCase("2025-01-01T10:00[UTC", "RangeError")]
    [TestCase("2025-01-01T10:00[UTC]junk", "RangeError")]
    public void PlainDateTimeReadsTheAnnotationsOfADate(string input, string expected)
    {
        Outcome($"Temporal.PlainDateTime.from('{input}')").Should().Be(expected);
    }

    // islamic and islamic-rgsa are for Intl.DateTimeFormat alone, so they are no calendars here, wherever one is named
    // (https://tc39.es/proposal-temporal/#sec-temporal-canonicalizecalendar).
    [TestCase("new Temporal.PlainDate(2025, 1, 1, '{0}')")]
    [TestCase("new Temporal.PlainDateTime(2025, 1, 1, 0, 0, 0, 0, 0, 0, '{0}')")]
    [TestCase("new Temporal.PlainYearMonth(2025, 1, '{0}')")]
    [TestCase("new Temporal.PlainMonthDay(1, 1, '{0}')")]
    [TestCase("new Temporal.ZonedDateTime(0n, 'UTC', '{0}')")]
    [TestCase("Temporal.PlainDate.from('2025-01-01').withCalendar('{0}')")]
    [TestCase("Temporal.PlainDate.from('2025-01-01').withCalendar('2025-01-01[u-ca={0}]')")]
    [TestCase("Temporal.PlainDateTime.from('2025-01-01T00:00').withCalendar('{0}')")]
    [TestCase("Temporal.ZonedDateTime.from('2025-01-01T00:00[UTC]').withCalendar('{0}')")]
    [TestCase("Temporal.PlainDate.from({{ year: 2025, month: 1, day: 1, calendar: '{0}' }})")]
    [TestCase("Temporal.PlainDate.from('2025-01-01[u-ca={0}]')")]
    public void TheObservationalIslamicCalendarsAreNotAvailable(string expression)
    {
        foreach (var calendar in new[] { "islamic", "islamic-rgsa", "ISLAMIC" })
        {
            Outcome(string.Format(expression, calendar)).Should().Be("RangeError", calendar);
        }

        Outcome(string.Format(expression, "islamic-civil")).Should().Contain("islamic-civil");
    }
}
