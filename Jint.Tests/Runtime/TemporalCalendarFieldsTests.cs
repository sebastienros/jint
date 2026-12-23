using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// The calendar fields every <c>Temporal</c> type reads from an object, https://tc39.es/proposal-temporal/#sec-temporal-preparecalendarfields,
/// and the date they name, https://tc39.es/proposal-temporal/#sec-temporal-calendardatefromfields. The expected values are V8's,
/// except for an era in <c>PlainMonthDay.prototype.toPlainDate</c>: V8 reads it there and does not use it.
/// </summary>
public class TemporalCalendarFieldsTests
{
    public static readonly TheoryData<string> Calendars =
    [
        "iso8601", "gregory", "buddhist", "roc", "japanese", "coptic", "ethiopic", "ethioaa", "hebrew", "indian", "persian",
        "islamic-civil", "islamic-tbla", "islamic-umalqura", "chinese", "dangi",
    ];

    private static readonly string[] TypesWithADate = ["PlainDate", "PlainDateTime", "ZonedDateTime"];

    private const string Prelude = """
        const outcome = f => { try { return String(f()); } catch (e) { return e.name; } };
        // The fields every type can be made from, beside its date
        const rest = { hour: 1, timeZone: 'UTC' };
        const inEveryType = (start) => ({
            PlainDate: start,
            PlainDateTime: start.toPlainDateTime('01:00'),
            PlainYearMonth: start.toPlainYearMonth(),
            PlainMonthDay: start.toPlainMonthDay(),
            ZonedDateTime: start.toZonedDateTime('UTC'),
        });
        """;

    private static string Outcome(string expression) => EngineWithPrelude().Evaluate($"outcome(() => {expression})").AsString();

    private static Engine EngineWithPrelude()
    {
        var engine = new Engine();
        engine.Execute(Prelude);
        return engine;
    }

    /// <summary>The last and the first date there is, and the days beside them, in the fields of every calendar.</summary>
    [Theory]
    [MemberData(nameof(Calendars))]
    public void TheLimitsAreThoseOfTheIsoDate(string calendar)
    {
        var engine = EngineWithPrelude();
        foreach (var (limit, step) in new[] { ("+275760-09-13", 1), ("-271821-04-19", -1) })
        {
            engine.Execute($$"""
                var limit = Temporal.PlainDate.from('{{limit}}').withCalendar('{{calendar}}');
                var step = {{step}};
                var fields = { ...rest, calendar: '{{calendar}}', year: limit.year, month: limit.month, day: limit.day };
                // The day after the last date is in the next month when that date is the last of its month
                var inMonth = step > 0 ? limit.day < limit.daysInMonth : limit.day > 1;
                var beyond = inMonth ? { ...fields, day: limit.day + step } : { ...fields, month: limit.month + step, day: step > 0 ? 1 : 29 };
                """);

            // .NET's chinese and dangi calendars do not reach the limits, and 'reject' refuses a year they do not have
            if (calendar is not ("chinese" or "dangi"))
            {
                engine.Evaluate("Temporal.PlainDate.from(fields, { overflow: 'reject' }).equals(limit)").AsBoolean().Should().BeTrue();
            }

            foreach (var type in TypesWithADate)
            {
                foreach (var overflow in new[] { "constrain", "reject" })
                {
                    engine.Evaluate($"outcome(() => Temporal.{type}.from(beyond, {{ overflow: '{overflow}' }}))").AsString().Should().Be("RangeError", $"{type} {overflow}");
                }

                engine.Evaluate($"outcome(() => inEveryType(Temporal.PlainDate.from('2024-05-05').withCalendar('{calendar}')).{type}.with({{ year: limit.year + step }}))")
                    .AsString().Should().Be("RangeError", type);
            }

            engine.Evaluate("outcome(() => Temporal.PlainDate.compare(beyond, limit))").AsString().Should().Be("RangeError");
            engine.Evaluate("outcome(() => Temporal.Duration.from({ days: 1 }).total({ unit: 'days', relativeTo: beyond }))").AsString().Should().Be("RangeError");
        }
    }

    /// <summary>A year-month is within the limits when the ISO month of its first day is, whether or not that day is.</summary>
    [Theory]
    [MemberData(nameof(Calendars))]
    public void AYearMonthHasTheLimitsOfItsFirstDay(string calendar)
    {
        var engine = EngineWithPrelude();
        engine.Execute($$"""
            var last = Temporal.PlainDate.from('+275760-09-13').withCalendar('{{calendar}}');
            var first = Temporal.PlainDate.from('-271821-04-19').withCalendar('{{calendar}}');
            var near = Temporal.PlainYearMonth.from({ calendar: '{{calendar}}', year: last.year - 5000, month: 1 });
            var results = [];
            for (const make of [
                (year, month) => Temporal.PlainYearMonth.from({ calendar: '{{calendar}}', year, month }),
                (year, month) => near.with({ year, month }),
            ]) {
                for (const [year, month] of [[last.year, last.month], [last.year, last.month + 2], [last.year + 1, 5], [first.year, first.month - 2], [first.year - 1, 5]]) {
                    results.push(month > 0 ? outcome(() => make(year, month).year === year) : 'RangeError');
                }
            }
            """);

        engine.Evaluate("results.join()").AsString().Should().Be("true,RangeError,RangeError,RangeError,RangeError,true,RangeError,RangeError,RangeError,RangeError");
    }

    /// <summary>The first day of a year-month can be outside the limits of a date, its ISO month cannot be outside those of a month.</summary>
    [Theory]
    [InlineData("Temporal.PlainYearMonth.from({ calendar: 'buddhist', year: -271278, month: 4 })", "-271821-04-01[u-ca=buddhist]")]
    [InlineData("Temporal.PlainYearMonth.from({ calendar: 'chinese', year: -271821, month: 4 })", "-271821-04-01[u-ca=chinese]")]
    [InlineData("Temporal.PlainYearMonth.from({ calendar: 'indian', year: 275682, month: 7 })", "+275760-09-23[u-ca=indian]")]
    [InlineData("Temporal.PlainDate.from('-271821-04-19').withCalendar('buddhist').toPlainYearMonth()", "-271821-04-01[u-ca=buddhist]")]
    [InlineData("Temporal.PlainDate.from('-271821-04-19').withCalendar('indian').toPlainYearMonth()", "RangeError")]
    [InlineData("Temporal.PlainYearMonth.from('-271821-04-19[u-ca=indian]')", "RangeError")]
    public void AYearMonthCanStartOutsideTheLimitsOfADate(string expression, string expected)
    {
        Outcome(expression).Should().Be(expected);
    }

    /// <summary>The year of a month-day needs a date within the limits, and the month-day need not be that date.</summary>
    [Theory]
    [InlineData("islamic-civil", 283583, "M10", 26, "1972-12-03")]
    [InlineData("islamic-civil", 283584, "M01", 1, "RangeError")]
    [InlineData("coptic", 275471, "M12", 1, "1972-08-07")]
    [InlineData("coptic", 275472, "M01", 1, "RangeError")]
    [InlineData("indian", -271899, "M01", 1, "1972-03-21")]
    [InlineData("indian", -271900, "M12", 30, "RangeError")]
    [InlineData("roc", 273849, "M12", 31, "1972-12-31")]
    [InlineData("roc", 273850, "M01", 1, "RangeError")]
    // .NET's calendar does not have these years, which count as those of iso8601
    [InlineData("chinese", -271821, "M05", 1, "1972-06-11")]
    [InlineData("chinese", -271822, "M12", 1, "RangeError")]
    [InlineData("dangi", 275760, "M05", 1, "1972-06-11")]
    [InlineData("dangi", 275761, "M01", 1, "RangeError")]
    public void AMonthDayTakesAYearThatHasADateWithinTheLimits(string calendar, int year, string monthCode, int day, string expected)
    {
        var date = expected == "RangeError" ? expected : $"{expected}[u-ca={calendar}]";

        Outcome($"Temporal.PlainMonthDay.from({{ calendar: '{calendar}', year: {year}, monthCode: '{monthCode}', day: {day} }})").Should().Be(date);
        Outcome($"Temporal.PlainMonthDay.from({{ calendar: '{calendar}', year: {year}, month: 12, monthCode: 'M11', day: 1 }})").Should().Be("RangeError");
    }

    [Theory]
    [MemberData(nameof(Calendars))]
    public void AYearFarOutsideTheLimitsIsRefused(string calendar)
    {
        var engine = EngineWithPrelude();
        foreach (var year in new[] { "2147483647", "-2147483648", "2147483648", "1e20", "-1e20" })
        {
            engine.Execute($"var fields = {{ ...rest, calendar: '{calendar}', year: {year}, monthCode: 'M01', day: 1 }};");
            foreach (var type in new[] { "PlainDate", "PlainDateTime", "PlainYearMonth", "ZonedDateTime" })
            {
                engine.Evaluate($"outcome(() => Temporal.{type}.from(fields))").AsString().Should().Be("RangeError", $"{type} {year}");
                engine.Evaluate($"outcome(() => inEveryType(Temporal.PlainDate.from('2024-05-05').withCalendar('{calendar}')).{type}.with({{ year: {year} }}))")
                    .AsString().Should().Be("RangeError", $"{type} {year}");
            }
        }
    }

    /// <summary>A field beyond what an int holds is constrained to the end it lies beyond, on every runtime.</summary>
    [Theory]
    [MemberData(nameof(Calendars))]
    public void AFieldFarAboveItsRangeIsConstrainedToTheLast(string calendar)
    {
        var engine = EngineWithPrelude();
        engine.Execute($$"""
            const near = Temporal.PlainDate.from('2024-05-05').withCalendar('{{calendar}}');
            const fields = { calendar: '{{calendar}}', year: near.year, month: 1e20, day: 1e20 };
            const isLast = date => date.year === near.year && date.month === date.monthsInYear && date.day === date.daysInMonth;
            """);

        engine.Evaluate("isLast(Temporal.PlainDate.from(fields))").AsBoolean().Should().BeTrue();
        engine.Evaluate("isLast(near.with({ month: 1e20, day: 1e20 }))").AsBoolean().Should().BeTrue();
        engine.Evaluate("outcome(() => Temporal.PlainDate.from(fields, { overflow: 'reject' }))").AsString().Should().Be("RangeError");
    }

    [Theory]
    [InlineData("Temporal.PlainTime.from({ hour: 1e20, minute: -1e20 })", "23:00:00")]
    [InlineData("Temporal.PlainTime.from('12:30').with({ hour: 1e20, minute: -1e20 })", "23:00:00")]
    [InlineData("Temporal.PlainDateTime.from({ year: 2024, month: 5, day: 5, hour: 1e20, minute: -1e20 })", "2024-05-05T23:00:00")]
    [InlineData("Temporal.PlainTime.from('12:30').with({ hour: -1 }, { overflow: 'reject' })", "RangeError")]
    [InlineData("Temporal.PlainTime.from('12:30').with({ hour: -1 }, 'reject')", "TypeError")]
    [InlineData("Temporal.PlainTime.from({ hour: Infinity })", "RangeError")]
    [InlineData("Temporal.PlainTime.from({ hour: NaN })", "RangeError")]
    public void ATimeFarOutsideItsRangeIsConstrainedToTheNearestEnd(string expression, string expected)
    {
        Outcome(expression).Should().Be(expected);
    }

    /// <summary>What is missing is found after every field and the options have been read, and before what does not fit together.</summary>
    [Theory]
    [InlineData("{ era: 'ce', month: 1, day: 1 }")]
    [InlineData("{ eraYear: 2024, month: 1, day: 1 }")]
    [InlineData("{ era: 'ce', year: 2024, month: 1, day: 1 }")]
    [InlineData("{ era: 'ce', month: 1, monthCode: 'M02', day: 1 }")]
    [InlineData("{ month: 1, day: 1 }")]
    [InlineData("{ year: 2024, day: 1 }")]
    [InlineData("{ era: 'ce', eraYear: 2024, year: 2023, day: 1 }")]
    public void AMissingFieldIsReportedAfterTheOptions(string fields)
    {
        var engine = EngineWithPrelude();
        foreach (var type in new[] { "PlainDate", "PlainDateTime", "PlainYearMonth", "ZonedDateTime" })
        {
            engine.Evaluate($"outcome(() => Temporal.{type}.from({{ ...rest, calendar: 'gregory', ...{fields} }}))").AsString().Should().Be("TypeError", type);
            engine.Evaluate($"outcome(() => Temporal.{type}.from({{ ...rest, calendar: 'gregory', ...{fields} }}, {{ overflow: 'bad' }}))").AsString().Should().Be("RangeError", type);
        }

        engine.Evaluate($"outcome(() => Temporal.Duration.from({{ days: 1 }}).total({{ unit: 'days', relativeTo: {{ calendar: 'gregory', ...{fields} }} }}))")
            .AsString().Should().Be("TypeError");
    }

    /// <summary>Two fields that name different years or months are refused wherever they are read.</summary>
    [Theory]
    [InlineData("gregory", "{ era: 'ce', eraYear: 2024, year: 2023 }")]
    [InlineData("coptic", "{ month: 3, monthCode: 'M05' }")]
    public void FieldsThatDoNotFitTogetherAreRefused(string calendar, string fields)
    {
        var engine = EngineWithPrelude();
        engine.Execute($$"""
            const date = Temporal.PlainDate.from('2024-05-05').withCalendar('{{calendar}}');
            const start = inEveryType(date);
            const all = { ...rest, calendar: '{{calendar}}', year: date.year, monthCode: date.monthCode, day: 1, ...{{fields}} };
            """);

        foreach (var type in new[] { "PlainDate", "PlainDateTime", "PlainYearMonth", "ZonedDateTime" })
        {
            engine.Evaluate($"outcome(() => Temporal.{type}.from(all))").AsString().Should().Be("RangeError", type);
            engine.Evaluate($"outcome(() => Temporal.{type}.compare(all, start.{type}))").AsString().Should().Be("RangeError", type);
            engine.Evaluate($"outcome(() => start.{type}.equals(all))").AsString().Should().Be("RangeError", type);
            engine.Evaluate($"outcome(() => start.{type}.until(all))").AsString().Should().Be("RangeError", type);
            engine.Evaluate($"outcome(() => start.{type}.with({fields}))").AsString().Should().Be("RangeError", type);
        }

        engine.Evaluate("outcome(() => Temporal.Duration.from({ days: 1 }).total({ unit: 'days', relativeTo: all }))").AsString().Should().Be("RangeError");
    }

    /// <summary><c>relativeTo</c> passed such a code on to the calendar: <c>M5</c> ended in a CLR exception in <c>hebrew</c>.</summary>
    [Theory]
    [MemberData(nameof(Calendars))]
    public void AnIllFormedMonthCodeIsRefusedInRelativeTo(string calendar)
    {
        var engine = EngineWithPrelude();
        foreach (var monthCode in new[] { "", "M", "M5", "M05X", "X05" })
        {
            engine.Evaluate($"outcome(() => Temporal.Duration.from({{ days: 40 }}).total({{ unit: 'months', relativeTo: {{ calendar: '{calendar}', year: 5784, monthCode: '{monthCode}', day: 1 }} }}))")
                .AsString().Should().Be("RangeError", monthCode);
        }
    }

    [Theory]
    [InlineData("{ era: 'ce' }")]
    [InlineData("{ eraYear: 2024 }")]
    [InlineData("{ era: 'ce', year: 2024 }")]
    public void WithReportsAnEraWithoutItsYearAfterTheOptions(string fields)
    {
        var engine = EngineWithPrelude();
        foreach (var type in new[] { "PlainDate", "PlainDateTime", "PlainYearMonth", "PlainMonthDay", "ZonedDateTime" })
        {
            var receiver = $"inEveryType(Temporal.PlainDate.from('2024-05-05[u-ca=gregory]')).{type}";
            engine.Evaluate($"outcome(() => {receiver}.with({fields}))").AsString().Should().Be("TypeError", type);
            engine.Evaluate($"outcome(() => {receiver}.with({fields}, {{ overflow: 'bad' }}))").AsString().Should().Be("RangeError", type);
        }
    }

    [Theory]
    [InlineData("Temporal.PlainDate.from(fields, options)", "calendar day era eraYear month monthCode year overflow")]
    [InlineData("Temporal.PlainYearMonth.from(fields, options)", "calendar era eraYear month monthCode year overflow")]
    [InlineData("Temporal.PlainDateTime.from(fields, options)", "calendar day era eraYear hour microsecond millisecond minute month monthCode nanosecond second year overflow")]
    [InlineData("Temporal.ZonedDateTime.from(fields, options)", "calendar day era eraYear hour microsecond millisecond minute month monthCode nanosecond offset second timeZone year disambiguation offset overflow")]
    [InlineData("start.PlainDate.with(fields, options)", "calendar timeZone day era eraYear month monthCode year overflow")]
    [InlineData("start.PlainYearMonth.with(fields, options)", "calendar timeZone era eraYear month monthCode year overflow")]
    [InlineData("start.PlainDateTime.with(fields, options)", "calendar timeZone day era eraYear hour microsecond millisecond minute month monthCode nanosecond second year overflow")]
    [InlineData("start.ZonedDateTime.with(fields, options)", "calendar timeZone day era eraYear hour microsecond millisecond minute month monthCode nanosecond offset second year disambiguation offset overflow")]
    [InlineData("start.PlainMonthDay.toPlainDate(fields)", "era eraYear year")]
    [InlineData("start.PlainYearMonth.toPlainDate(fields)", "day")]
    [InlineData("Temporal.Duration.from({ days: 1 }).total({ unit: 'days', relativeTo: fields })", "calendar day era eraYear hour microsecond millisecond minute month monthCode nanosecond offset second timeZone year")]
    public void EveryFieldIsReadOnceInAlphabeticalOrder(string expression, string expected)
    {
        var engine = EngineWithPrelude();
        engine.Execute($$"""
            const log = [];
            const values = { day: 1, era: 'ce', eraYear: 2024, hour: 1, month: 1, monthCode: 'M01', year: 2024 };
            if (!{{(expression.Contains("start.") ? "true" : "false")}}) { values.calendar = 'gregory'; values.timeZone = 'UTC'; }
            const reader = known => new Proxy({}, { get(_, name) { log.push(String(name)); return known[name]; } });
            const fields = reader(values), options = reader({});
            const start = inEveryType(Temporal.PlainDate.from('2024-05-05[u-ca=gregory]'));
            """);

        engine.Evaluate(expression);

        engine.Evaluate("log.join(' ')").AsString().Should().Be(expected);
    }

    /// <summary>A month code names the same month whether the object is converted or compared.</summary>
    [Theory]
    [InlineData("hebrew", 5784, "M05L", "2024-02-10")]
    [InlineData("hebrew", 5784, "M07", "2024-04-09")]
    [InlineData("hebrew", 5783, "M07", "2023-03-23")]
    [InlineData("chinese", 2023, "M02L", "2023-03-22")]
    [InlineData("chinese", 2023, "M03", "2023-04-20")]
    public void AMonthCodeIsReadInEveryPlace(string calendar, int year, string monthCode, string expected)
    {
        var engine = EngineWithPrelude();
        engine.Execute($$"""
            const fields = { calendar: '{{calendar}}', year: {{year}}, monthCode: '{{monthCode}}', day: 1 };
            const date = Temporal.PlainDate.from('{{expected}}').withCalendar('{{calendar}}');
            const zero = Temporal.Duration.from({ hours: 0 });
            """);

        engine.Evaluate("Temporal.PlainDate.from(fields).toString()").AsString().Should().Be($"{expected}[u-ca={calendar}]");
        engine.Evaluate("Temporal.PlainDate.compare(fields, date)").AsNumber().Should().Be(0);
        engine.Evaluate("date.equals(fields)").AsBoolean().Should().BeTrue();
        engine.Evaluate("date.until(fields).toString()").AsString().Should().Be("PT0S");
        engine.Evaluate("date.toPlainDateTime('00:00').equals(fields)").AsBoolean().Should().BeTrue();
        engine.Evaluate("date.toPlainYearMonth().equals(fields)").AsBoolean().Should().BeTrue();
        engine.Evaluate("date.toZonedDateTime('UTC').equals({ ...fields, timeZone: 'UTC' })").AsBoolean().Should().BeTrue();
        engine.Evaluate("date.toPlainMonthDay().toPlainDate({ year: fields.year }).equals(date)").AsBoolean().Should().BeTrue();
        engine.Evaluate("date.toPlainYearMonth().toPlainDate({ day: 1 }).equals(date)").AsBoolean().Should().BeTrue();
    }

    [Theory]
    [InlineData("Temporal.PlainMonthDay.from({ calendar: 'buddhist', monthCode: 'M02', day: 29 }).toPlainDate({ year: 2567 })", "2024-02-29[u-ca=buddhist]")]
    [InlineData("Temporal.PlainMonthDay.from({ calendar: 'buddhist', monthCode: 'M02', day: 29 }).toPlainDate({ year: 2566 })", "2023-02-28[u-ca=buddhist]")]
    [InlineData("Temporal.PlainMonthDay.from({ calendar: 'roc', monthCode: 'M02', day: 29 }).toPlainDate({ era: 'roc', eraYear: 113 })", "2024-02-29[u-ca=roc]")]
    [InlineData("Temporal.PlainMonthDay.from({ calendar: 'hebrew', monthCode: 'M05L', day: 1 }).toPlainDate({ year: 5783 })", "2023-02-22[u-ca=hebrew]")]
    [InlineData("Temporal.PlainMonthDay.from({ calendar: 'gregory', monthCode: 'M02', day: 1 }).toPlainDate({ era: 'ce' })", "TypeError")]
    [InlineData("Temporal.PlainMonthDay.from({ calendar: 'gregory', monthCode: 'M02', day: 1 }).toPlainDate({ era: 'ce', eraYear: 5, year: 6 })", "RangeError")]
    [InlineData("Temporal.PlainMonthDay.from({ calendar: 'gregory', monthCode: 'M02', day: 1 }).toPlainDate({})", "TypeError")]
    public void AMonthDayTakesTheYearOfItsCalendar(string expression, string expected)
    {
        Outcome(expression).Should().Be(expected);
    }

    /// <summary>A code the calendar does not have is refused under every overflow option, a leap month a year lacks only under reject.</summary>
    [Theory]
    [InlineData("persian", 1400, "M13", "RangeError")]
    [InlineData("persian", 1400, "M05L", "RangeError")]
    [InlineData("indian", 1945, "M00", "RangeError")]
    [InlineData("coptic", 1740, "M14", "RangeError")]
    [InlineData("coptic", 1740, "M01L", "RangeError")]
    [InlineData("islamic-civil", 1445, "M12L", "RangeError")]
    [InlineData("hebrew", 5784, "M04L", "RangeError")]
    [InlineData("hebrew", 5784, "M13", "RangeError")]
    [InlineData("gregory", 2024, "M12L", "RangeError")]
    [InlineData("hebrew", 5783, "M05L", "constrained")]
    [InlineData("chinese", 2024, "M02L", "constrained")]
    public void AMonthCodeTheCalendarDoesNotHaveIsRefused(string calendar, int year, string monthCode, string expected)
    {
        var engine = EngineWithPrelude();
        engine.Execute($"const fields = {{ ...rest, calendar: '{calendar}', year: {year}, monthCode: '{monthCode}', day: 1 }};");
        foreach (var type in new[] { "PlainDate", "PlainDateTime", "PlainYearMonth", "PlainMonthDay", "ZonedDateTime" })
        {
            engine.Evaluate($"outcome(() => (Temporal.{type}.from(fields), 'constrained'))").AsString().Should().Be(expected, type);
            engine.Evaluate($"outcome(() => Temporal.{type}.from(fields, {{ overflow: 'reject' }}))").AsString().Should().Be("RangeError", type);
            engine.Evaluate($"outcome(() => (inEveryType(Temporal.PlainDate.from('2024-05-05').withCalendar('{calendar}')).{type}.with({{ year: {year}, monthCode: '{monthCode}' }}), 'constrained'))")
                .AsString().Should().Be(expected, type);
        }
    }

    /// <summary>A month code that no calendar can have is refused when it is read, and so before a missing field is.</summary>
    [Theory]
    [InlineData("'M00'", "RangeError", "RangeError")]
    [InlineData("'M00L'", "TypeError", "RangeError")]
    [InlineData("'M99'", "TypeError", "RangeError")]
    [InlineData("5", "TypeError", "TypeError")]
    public void AMonthCodeIsCheckedWhenItIsRead(string monthCode, string withoutAYear, string withAYear)
    {
        Outcome($"Temporal.PlainDate.from({{ monthCode: {monthCode}, day: 1 }})").Should().Be(withoutAYear);
        Outcome($"Temporal.PlainDateTime.from('2024-05-05').with({{ monthCode: {monthCode} }})").Should().Be(withAYear);
    }

    /// <summary>The digits of a month code are ASCII digits.</summary>
    [Theory]
    [InlineData("M\u0660\u0665")]
    [InlineData("M\uFF10\uFF15")]
    [InlineData("M0\u0665")]
    public void AMonthCodeWithOtherDigitsIsARangeError(string monthCode)
    {
        var engine = EngineWithPrelude();
        foreach (var type in new[] { "PlainDate", "PlainDateTime", "PlainYearMonth", "PlainMonthDay", "ZonedDateTime" })
        {
            engine.Evaluate($"outcome(() => Temporal.{type}.from({{ ...rest, year: 2024, monthCode: '{monthCode}', day: 1 }}))").AsString().Should().Be("RangeError", type);
        }
    }

    /// <summary>https://tc39.es/proposal-temporal/#sec-temporal-gettemporalcalendarslotvaluewithisodefault</summary>
    [Theory]
    [InlineData("Temporal.PlainMonthDay.from(date)", "PlainMonthDay")]
    [InlineData("Temporal.PlainMonthDay.from(date.toPlainDateTime('01:00'))", "PlainMonthDay")]
    [InlineData("Temporal.PlainYearMonth.from(date)", "PlainYearMonth")]
    [InlineData("Temporal.PlainYearMonth.from(date.toZonedDateTime('UTC'))", "PlainYearMonth")]
    public void ATemporalObjectIsReadInItsOwnCalendar(string expression, string type)
    {
        var engine = EngineWithPrelude();
        engine.Execute("const date = Temporal.PlainDate.from('2024-05-05[u-ca=hebrew]');");

        engine.Evaluate($"{expression}.equals(inEveryType(date).{type})").AsBoolean().Should().BeTrue();
        engine.Evaluate($"{expression}.calendarId").AsString().Should().Be("hebrew");
    }

    /// <summary>The values are converted when they are read, and only a day and a month have to be positive.</summary>
    [Theory]
    [InlineData("{ hour: -1 }", "2024-05-05T00:30:00+00:00[UTC]")]
    [InlineData("{ minute: 75 }", "2024-05-05T12:59:00+00:00[UTC]")]
    [InlineData("{ minute: NaN }", "RangeError")]
    [InlineData("{ year: NaN }", "RangeError")]
    [InlineData("{ day: 0 }", "RangeError")]
    [InlineData("{ month: -1 }", "RangeError")]
    [InlineData("{ month: 2, day: 31 }", "2024-02-29T12:30:00+00:00[UTC]")]
    [InlineData("{ offset: '+1' }", "RangeError")]
    [InlineData("{ offset: 1 }", "TypeError")]
    [InlineData("{ days: 1 }", "TypeError")]
    public void ZonedDateTimeWithReadsItsFieldsAsTheOtherTypesDo(string fields, string expected)
    {
        Outcome($"Temporal.ZonedDateTime.from('2024-05-05T12:30[UTC]').with({fields})").Should().Be(expected);
    }
}
