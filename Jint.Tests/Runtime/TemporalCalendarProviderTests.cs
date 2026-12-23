#nullable enable

using Jint.Native.Temporal;

namespace Jint.Tests.Runtime;

/// <summary>
/// <c>Temporal</c> now puts a calendar identifier its own table does not name to
/// <see cref="ICalendarProvider.IsSupported"/>, and <see cref="DefaultCalendarProvider.IsSupported"/> answers
/// from <see cref="DefaultCalendarProvider.GetSupportedCalendars"/> rather than from a second hardcoded list.
/// Both are only reachable once a host installs a provider of its own, and both have to leave an
/// unconfigured engine exactly where it was — which is what these check, identifier by identifier.
/// </summary>
public class TemporalCalendarProviderTests
{
    private static readonly string[] TheElevenNonIsoCalendars =
    [
        "chinese", "dangi", "hebrew", "persian",
        "coptic", "ethiopic", "ethioaa", "indian",
        "islamic-umalqura", "islamic-civil", "islamic-tbla",
    ];

    /// <summary>
    /// The list-backed <c>IsSupported</c> replaced a switch over these same eleven identifiers. Equal sets
    /// is the whole reason the replacement is invisible, so the two are compared entry by entry rather than
    /// spot-checked.
    /// </summary>
    [Test]
    public void TheDefaultProviderClaimsExactlyTheElevenCalendarsTheEngineImplements()
    {
        var provider = DefaultCalendarProvider.Instance;

        provider.GetSupportedCalendars().Should().BeEquivalentTo(TheElevenNonIsoCalendars);

        foreach (var calendar in TheElevenNonIsoCalendars)
        {
            provider.IsSupported(calendar).Should().BeTrue(calendar);
        }

        foreach (var other in new[]
        {
            "iso8601", "gregory", "buddhist", "japanese", "roc", "islamic", "islamic-rgsa",
            "ethiopic-amete-alem", "islamicc", "gregorian", "mayan", "", "CHINESE",
        })
        {
            provider.IsSupported(other).Should().BeFalse(other);
        }
    }

    /// <summary>
    /// The provider is consulted for an identifier only when the host installed one of its own; an engine
    /// that configures nothing keeps the fixed table, so a calendar nobody implements is still a RangeError.
    /// </summary>
    [Test]
    public void AnUnconfiguredEngineStillRefusesACalendarNobodyImplements()
    {
        var engine = new Engine();

        foreach (var script in new[]
        {
            "Temporal.PlainDate.from('2024-03-05').withCalendar('mayan')",
            "Temporal.PlainDate.from({ year: 2024, month: 3, day: 5, calendar: 'mayan' })",
            "Temporal.PlainDate.from('2024-03-05[u-ca=mayan]')",
        })
        {
            engine.Evaluate($"(function () {{ try {{ {script}; return 'no error'; }} catch (e) {{ return e.constructor.name; }} }})()")
                .AsString().Should().Be("RangeError", script);
        }

        // and the two the specification lists but Temporal refuses are still refused
        foreach (var calendar in new[] { "islamic", "islamic-rgsa" })
        {
            engine.Evaluate($"(function () {{ try {{ Temporal.PlainDate.from({{ year: 2024, month: 3, day: 5, calendar: '{calendar}' }}); return 'no error'; }} catch (e) {{ return e.constructor.name; }} }})()")
                .AsString().Should().Be("RangeError", calendar);
        }
    }

    /// <summary>
    /// A host provider that claims <c>islamic</c> has the observation data the engine lacks, so the calendar is as
    /// available to <c>Temporal</c> as any other. From fields it used to be refused all the same.
    /// </summary>
    [Test]
    public void AHostProviderCanSupplyTheIslamicCalendar()
    {
        var engine = new Engine(options => options.Temporal.CalendarProvider = new WithObservationalIslamic());

        foreach (var script in new[]
        {
            "Temporal.PlainDate.from('2024-03-05[u-ca=islamic]')",
            "Temporal.PlainDate.from('2024-03-05').withCalendar('islamic')",
            "Temporal.PlainDate.from({ year: 1445, month: 8, day: 24, calendar: 'islamic' })",
        })
        {
            engine.Evaluate($"{script}.toString()").AsString().Should().Be("2024-03-05[u-ca=islamic]", script);
        }
    }

    // The year-month and the month-day of a date are stored as a day of the calendar, which only the provider can find
    [TestCase("Temporal.PlainYearMonth.from('2024-03-05[u-ca={0}]')", "2024-02-11[u-ca={0}]")]
    [TestCase("Temporal.PlainDate.from('2024-03-05[u-ca={0}]').toPlainYearMonth()", "2024-02-11[u-ca={0}]")]
    [TestCase("Temporal.PlainYearMonth.from('2024-03-05[u-ca={0}]').add({{ months: 1 }})", "2024-03-11[u-ca={0}]")]
    [TestCase("Temporal.PlainYearMonth.from('2024-03-05[u-ca={0}]').since('2024-01-20[u-ca={0}]').months", "1")]
    [TestCase("Temporal.PlainMonthDay.from('2024-03-05[u-ca={0}]')", "1972-10-03[u-ca={0}]")]
    [TestCase("Temporal.PlainDate.from('2024-03-05[u-ca={0}]').toPlainMonthDay()", "1972-10-03[u-ca={0}]")]
    [TestCase("Temporal.PlainMonthDay.from('2024-03-05[u-ca={0}]').with({{ day: 1 }})", "1972-09-10[u-ca={0}]")]
    public void AHostCalendarHasItsOwnReferenceDates(string expression, string expected)
    {
        var engine = new Engine(options => options.Temporal.CalendarProvider = new WithObservationalIslamic());

        // The host's calendar computes as islamic-civil does
        foreach (var calendar in new[] { "islamic-civil", "islamic" })
        {
            engine.Evaluate($"String({string.Format(expression, calendar)})").AsString().Should().Be(string.Format(expected, calendar));
        }
    }

    /// <summary>
    /// Which ordinal a month code has depends on the leap months of the year, and only the provider knows those of its
    /// calendar: it is asked for the month code alone, and its answer is compared with a month given beside it.
    /// </summary>
    [TestCase("PlainDate.from({{ calendar: '{0}', year: 5784, month: 7, monthCode: 'M06', day: 1 }})", "2024-03-11")]
    [TestCase("PlainDate.from({{ calendar: '{0}', year: 5783, month: 6, monthCode: 'M06', day: 1 }}, {{ overflow: 'reject' }})", "2023-02-22")]
    [TestCase("PlainDate.from({{ calendar: '{0}', year: 5784, month: 6, monthCode: 'M06', day: 1 }})", "RangeError")]
    [TestCase("PlainDate.from({{ calendar: '{0}', year: 5783, month: 6, monthCode: 'M05L', day: 1 }})", "2023-02-22")]
    [TestCase("PlainDate.from({{ calendar: '{0}', year: 5783, month: 5, monthCode: 'M05L', day: 1 }})", "RangeError")]
    [TestCase("PlainMonthDay.from({{ calendar: '{0}', year: 5784, month: 7, monthCode: 'M06', day: 1 }})", "1972-02-16")]
    [TestCase("PlainMonthDay.from({{ calendar: '{0}', year: 5784, month: 6, monthCode: 'M06', day: 1 }})", "RangeError")]
    [TestCase("PlainMonthDay.from({{ calendar: '{0}', year: 5784, month: 7, day: 1 }})", "1972-02-16")]
    [TestCase("PlainMonthDay.from('2024-03-11[u-ca={0}]')", "1972-02-16")]
    [TestCase("PlainMonthDay.from({{ calendar: '{0}', monthCode: 'M01', day: 3 }}).with({{ year: 5784, monthCode: 'M06', day: 1 }}, {{ overflow: 'reject' }})", "1972-02-16")]
    [TestCase("PlainMonthDay.from({{ calendar: '{0}', monthCode: 'M01', day: 3 }}).with({{ year: 5784, month: 7, monthCode: 'M06', day: 1 }})", "1972-02-16")]
    [TestCase("PlainMonthDay.from({{ calendar: '{0}', monthCode: 'M01', day: 3 }}).with({{ monthCode: 'M05L', day: 1 }})", "1970-02-07")]
    public void AHostCalendarHasItsOwnLeapMonths(string expression, string expected)
    {
        var engine = new Engine(options => options.Temporal.CalendarProvider = new WithARenamedHebrew());

        foreach (var calendar in new[] { "hebrew", "acme" })
        {
            engine.Evaluate($"(() => {{ try {{ return Temporal.{string.Format(expression, calendar)}.toString({{ calendarName: 'never' }}); }} catch (e) {{ return e.constructor.name; }} }})()")
                .AsString().Should().Be(expected, calendar);
        }
    }

    /// <summary>A date from fields is not put back to the calendar either when it is outside the limits.</summary>
    [TestCase("year: 999999, monthCode: 'M01', day: 1")]
    [TestCase("year: 999999, month: 1, monthCode: 'M01', day: 1")]
    [TestCase("year: -999999, month: 1, monthCode: 'M01', day: 1")]
    public void AHostCalendarIsNotAskedToConvertBackADateOutsideTheLimits(string fields)
    {
        var engine = new Engine(options => options.Temporal.CalendarProvider = new WithinTheLimitsOnly());

        foreach (var type in new[] { "PlainDate", "PlainDateTime", "PlainYearMonth", "PlainMonthDay" })
        {
            engine.Evaluate($"(function () {{ try {{ return String(Temporal.{type}.from({{ calendar: 'acme', {fields} }})); }} catch (e) {{ return e.constructor.name; }} }})()")
                .AsString().Should().Be("RangeError", type);
            engine.Evaluate($"(function () {{ try {{ return String(Temporal.{type}.from({{ calendar: 'acme', year: 1445, monthCode: 'M01', day: 1 }}).with({{ {fields.Replace(", day: 1", "")} }})); }} catch (e) {{ return e.constructor.name; }} }})()")
                .AsString().Should().Be("RangeError", type);
        }
    }

    /// <summary>ISO 8601 and the calendars that count as it does never reach the provider, whatever it says it supports.</summary>
    [TestCase("PlainDate.from({{ calendar: '{0}', year: 2024, monthCode: 'M05', day: 1 }}).monthCode", "M05")]
    [TestCase("PlainDate.from({{ calendar: '{0}', year: 2024, month: 5, day: 1 }}).with({{ monthCode: 'M06' }}).monthCode", "M06")]
    [TestCase("PlainMonthDay.from({{ calendar: '{0}', monthCode: 'M05', day: 1 }}).monthCode", "M05")]
    [TestCase("PlainYearMonth.from({{ calendar: '{0}', year: 2024, monthCode: 'M05' }}).add({{ months: 1 }}).monthCode", "M06")]
    public void AProviderThatClaimsEveryCalendarIsNotAskedAboutTheIsoOnes(string expression, string expected)
    {
        var engine = new Engine(options => options.Temporal.CalendarProvider = new ClaimingEverything());

        foreach (var calendar in new[] { "iso8601", "gregory", "japanese", "buddhist", "roc" })
        {
            engine.Evaluate("Temporal." + string.Format(expression, calendar)).AsString().Should().Be(expected, calendar);
        }
    }

    /// <summary>
    /// A string's date is checked against the limits before its calendar is asked about it, as
    /// https://tc39.es/proposal-temporal/#sec-temporal-totemporalyearmonth orders them, so a host's calendar never
    /// sees a date it may have no answer for.
    /// </summary>
    [TestCase("PlainDate")]
    [TestCase("PlainDateTime")]
    [TestCase("PlainYearMonth")]
    [TestCase("PlainMonthDay")]
    public void AHostCalendarIsNotAskedAboutADateOutsideTheLimits(string type)
    {
        var engine = new Engine(options => options.Temporal.CalendarProvider = new WithinTheLimitsOnly());

        foreach (var date in new[] { "+999999-01-01", "-999999-01-01" })
        {
            engine.Evaluate($"(function () {{ try {{ return String(Temporal.{type}.from('{date}[u-ca=acme]')); }} catch (e) {{ return e.constructor.name; }} }})()")
                .AsString().Should().Be("RangeError", date);
        }
    }

    private sealed class WithinTheLimitsOnly : DefaultCalendarProvider
    {
        public override IReadOnlyCollection<string> GetSupportedCalendars() => [.. base.GetSupportedCalendars(), "acme"];

        public override CalendarFields IsoToCalendarFields(string calendar, int isoYear, int isoMonth, int isoDay)
        {
            if (calendar == "acme" && isoYear is < -271821 or > 275760)
            {
                throw new ArgumentOutOfRangeException(nameof(isoYear));
            }

            return base.IsoToCalendarFields(calendar == "acme" ? "islamic-civil" : calendar, isoYear, isoMonth, isoDay);
        }

        public override IsoDateFields? CalendarFieldsToIso(string calendar, int year, string? monthCode, int month, int day, string overflow)
            => base.CalendarFieldsToIso(calendar == "acme" ? "islamic-civil" : calendar, year, monthCode, month, day, overflow);
    }

    private sealed class ClaimingEverything : DefaultCalendarProvider
    {
        public override bool IsSupported(string calendar) => true;
    }

    private sealed class WithARenamedHebrew : DefaultCalendarProvider
    {
        public override IReadOnlyCollection<string> GetSupportedCalendars() => [.. base.GetSupportedCalendars(), "acme"];

        public override CalendarFields IsoToCalendarFields(string calendar, int isoYear, int isoMonth, int isoDay)
            => base.IsoToCalendarFields(calendar == "acme" ? "hebrew" : calendar, isoYear, isoMonth, isoDay);

        public override IsoDateFields? CalendarFieldsToIso(string calendar, int year, string? monthCode, int month, int day, string overflow)
        {
            (monthCode is null || month == 0).Should().BeTrue("the month is 0 when there is a month code");
            return base.CalendarFieldsToIso(calendar == "acme" ? "hebrew" : calendar, year, monthCode, month, day, overflow);
        }
    }

    private sealed class WithObservationalIslamic : DefaultCalendarProvider
    {
        public override IReadOnlyCollection<string> GetSupportedCalendars() => [.. base.GetSupportedCalendars(), "islamic"];

        public override CalendarFields IsoToCalendarFields(string calendar, int isoYear, int isoMonth, int isoDay)
            => base.IsoToCalendarFields(Computed(calendar), isoYear, isoMonth, isoDay);

        public override IsoDateFields? CalendarFieldsToIso(string calendar, int year, string? monthCode, int month, int day, string overflow)
            => base.CalendarFieldsToIso(Computed(calendar), year, monthCode, month, day, overflow);

        private static string Computed(string calendar) => calendar == "islamic" ? "islamic-civil" : calendar;
    }
}
