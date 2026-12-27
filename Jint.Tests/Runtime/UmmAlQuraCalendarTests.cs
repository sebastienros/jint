#nullable enable

using System.Globalization;
using Jint.Native.Temporal;

namespace Jint.Tests.Runtime;

/// <summary>
/// The <c>islamic-umalqura</c> calendar has the months of ICU from 1300 to 1600 AH and those of <c>islamic-civil</c> outside,
/// as https://tc39.es/proposal-intl-era-monthcode/#table-calendar-types says, on every target framework.
/// </summary>
/// <remarks>The expected values are the answers of Node.js 26.15 with ICU 78.3.</remarks>
public class UmmAlQuraCalendarTests
{
    private const string Calendar = "islamic-umalqura";

    private static string Evaluate(string expression) => new Engine().Evaluate($"String({expression})").AsString();

    // 1318 to 1500 AH is what .NET's UmAlQuraCalendar holds; it agrees with ICU from 1420 to 1450 only
    [TestCase(1300, "1882-11-12", "30 29 30 29 30 29 30 29 30 29 30 29", 354, false)]
    [TestCase(1317, "1899-05-11", "30 29 30 30 29 30 29 30 29 30 29 29", 354, false)]
    [TestCase(1318, "1900-04-30", "30 29 30 30 29 30 30 29 30 29 30 29", 355, true)]
    [TestCase(1390, "1970-03-09", "29 30 29 30 30 30 29 30 29 30 29 30", 355, true)]
    [TestCase(1391, "1971-02-27", "29 29 30 29 30 30 29 30 30 29 30 29", 354, false)]
    [TestCase(1419, "1998-04-28", "29 30 29 30 29 30 29 30 30 30 29 29", 354, false)]
    [TestCase(1446, "2024-07-07", "29 30 30 30 29 30 30 29 29 30 29 29", 354, false)]
    [TestCase(1451, "2029-05-14", "30 30 30 29 29 30 29 29 30 30 29 30", 355, true)]
    [TestCase(1500, "2076-11-28", "29 30 29 30 29 29 30 29 30 29 30 30", 354, false)]
    [TestCase(1501, "2077-11-17", "30 29 30 29 30 29 29 29 30 29 30 30", 354, false)]
    [TestCase(1600, "2173-12-07", "29 29 30 29 30 29 29 30 30 30 29 30", 354, false)]
    public void AYearHasTheMonthsOfIcu(int year, string firstDay, string daysInMonth, int daysInYear, bool inLeapYear)
    {
        var script = $$"""
            (() => {
                const day = month => Temporal.PlainDate.from({ calendar: '{{Calendar}}', year: {{year}}, month, day: 1 });
                const lengths = Array.from({ length: 12 }, (_, i) => day(i + 1).daysInMonth).join(' ');
                return [day(1).withCalendar('iso8601'), lengths, day(1).daysInYear, day(1).inLeapYear].join('|');
            })()
            """;

        Evaluate(script).Should().Be($"{firstDay}|{daysInMonth}|{daysInYear}|{(inLeapYear ? "true" : "false")}");
    }

    [TestCase("1882-11-11", "1299|M12|29|29|354|354|false")]
    [TestCase("1882-11-12", "1300|M01|1|30|354|1|false")]
    [TestCase("2174-11-25", "1600|M12|30|30|354|354|false")]
    [TestCase("2174-11-26", "1601|M01|1|30|354|1|false")]
    public void TheTableJoinsTheTabularCalendar(string isoDate, string fields)
    {
        Evaluate($$"""
            (d => [d.year, d.monthCode, d.day, d.daysInMonth, d.daysInYear, d.dayOfYear, d.inLeapYear].join('|'))(
                Temporal.PlainDate.from('{{isoDate}}').withCalendar('{{Calendar}}'))
            """).Should().Be(fields);
    }

    /// <summary>
    /// Each day from two years before the table to two years after it: it follows the day before, and its fields lead back to it.
    /// </summary>
    [Test]
    public void EveryDayFollowsTheDayBeforeAndConvertsBack()
    {
        var first = (int) TemporalHelpers.IsoDateToDays(1880, 11, 1);
        var last = (int) TemporalHelpers.IsoDateToDays(2176, 12, 31);
        var previous = NonIsoCalendars.IsoToCalendarDate(Calendar, NonIsoCalendars.IsoFromDays(first - 1));

        for (var days = first; days <= last; days++)
        {
            var isoDate = NonIsoCalendars.IsoFromDays(days);
            var current = NonIsoCalendars.IsoToCalendarDate(Calendar, isoDate);

            var expected = (previous.Year, previous.Month, Day: previous.Day + 1);
            if (previous.Day == previous.DaysInMonth)
            {
                expected = previous.Month == 12 ? (previous.Year + 1, 1, 1) : (previous.Year, previous.Month + 1, 1);
            }

            if ((current.Year, current.Month, current.Day) != expected
                || NonIsoCalendars.CalendarDateToIso(Calendar, current.Year, current.MonthCode, 0, current.Day, "reject") != isoDate)
            {
                Assert.Fail($"{isoDate}: {current} after {previous}");
            }

            previous = current;
        }

        previous.Year.Should().BeGreaterThan(1601);
    }

    [TestCase("1882-11-11", "add({ months: 1 })", "1882-12-10")]
    [TestCase("1882-10-14", "add({ years: 1 })", "1883-10-03")]
    [TestCase("2174-11-25", "add({ months: 1 })", "2174-12-25")]
    [TestCase("2174-10-27", "add({ years: 1 })", "2175-10-17")]
    [TestCase("1970-01-01", "add({ months: 1 })", "1970-01-30")]
    [TestCase("1970-01-01", "subtract({ years: 1 })", "1969-01-11")]
    [TestCase("1882-11-11", "until('1900-04-30[u-ca=islamic-umalqura]', { largestUnit: 'months' })", "P216M1D")]
    [TestCase("1970-01-01", "until('2174-12-26[u-ca=islamic-umalqura]', { largestUnit: 'years' })", "P211Y3M9D")]
    public void ArithmeticUsesTheMonthsOfTheTable(string isoDate, string operation, string expected)
    {
        Evaluate($$"""
            (r => r.withCalendar?.('iso8601') ?? r)(Temporal.PlainDate.from('{{isoDate}}').withCalendar('{{Calendar}}').{{operation}})
            """).Should().Be(expected);
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(4)]
    public void Day30IsConstrainedOrRefusedInAMonthOf29Days(int month)
    {
        var fields = $"{{ calendar: '{Calendar}', year: 1391, month: {month.ToString(CultureInfo.InvariantCulture)}, day: 30 }}";

        Evaluate($"(d => d.month + '-' + d.day)(Temporal.PlainDate.from({fields}))").Should().Be($"{month}-29");
        Evaluate($$"""(() => { try { return Temporal.PlainDate.from({{fields}}, { overflow: 'reject' }); } catch (e) { return e.name; } })()""")
            .Should().Be("RangeError");
    }

    /// <summary>The latest year in which the month has 30 days and that day is in 1972 or before.</summary>
    [Test]
    public void AMonthDayTakesItsReferenceYearFromTheTable()
    {
        Evaluate($$"""
            Array.from({ length: 12 }, (_, i) => Temporal.PlainMonthDay
                .from({ calendar: '{{Calendar}}', monthCode: 'M' + String(i + 1).padStart(2, '0'), day: 30 })
                .toString().slice(0, 10)).join(' ')
            """).Should().Be("1972-03-16 1970-05-06 1971-05-25 1972-06-12 1971-07-23 1972-08-10 1969-10-12 1972-10-08 1972-11-07 1970-12-29 1972-01-17 1971-02-26");
    }

    [Test]
    public void IntlWritesTheSameDateAsTemporal()
    {
        Evaluate("new Intl.DateTimeFormat('en-u-ca-islamic-umalqura', { timeZone: 'UTC', year: 'numeric', month: 'long', day: 'numeric' }).format(0)")
            .Should().Be("Shawwal 22, 1389 AH");
    }
}
