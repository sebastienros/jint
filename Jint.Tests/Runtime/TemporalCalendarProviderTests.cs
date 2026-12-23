#nullable enable

using Jint.Native.Temporal;

namespace Jint.Tests.Runtime;

/// <summary>
/// A host that installs an <see cref="ICalendarProvider"/> answers for the calendars it claims wherever
/// <c>Temporal</c> converts a date.
/// </summary>
public class TemporalCalendarProviderTests
{
    // The year-month of a date is stored as the first day of its month in the calendar, which only the provider can find
    [Theory]
    [InlineData("Temporal.PlainYearMonth.from('2024-03-05[u-ca=hebrew]')", "2024-02-11[u-ca=hebrew]")]
    [InlineData("Temporal.PlainDate.from('2024-03-05[u-ca=hebrew]').toPlainYearMonth()", "2024-02-11[u-ca=hebrew]")]
    [InlineData("Temporal.PlainYearMonth.from('2024-03-05[u-ca=hebrew]').since('2024-01-20[u-ca=hebrew]').months", "1")]
    public void AHostCalendarHasItsOwnReferenceDates(string expression, string expected)
    {
        var engine = new Engine(options => options.Temporal.CalendarProvider = new HebrewAsIslamicCivil());

        engine.Evaluate($"String({expression})").AsString().Should().Be(expected);
    }

    /// <summary>
    /// A string's date is checked against the limits before its calendar is asked about it, as
    /// https://tc39.es/proposal-temporal/#sec-temporal-totemporalyearmonth orders them, so a host's calendar never
    /// sees a date it may have no answer for.
    /// </summary>
    [Theory]
    [InlineData("PlainDate")]
    [InlineData("PlainDateTime")]
    [InlineData("PlainYearMonth")]
    [InlineData("PlainMonthDay")]
    public void AHostCalendarIsNotAskedAboutADateOutsideTheLimits(string type)
    {
        var engine = new Engine(options => options.Temporal.CalendarProvider = new HebrewAsIslamicCivil());

        foreach (var date in new[] { "+999999-01-01", "-999999-01-01" })
        {
            engine.Evaluate($"(function () {{ try {{ return String(Temporal.{type}.from('{date}[u-ca=hebrew]')); }} catch (e) {{ return e.constructor.name; }} }})()")
                .AsString().Should().Be("RangeError", date);
        }
    }

    /// <summary>Computes <c>hebrew</c> as <c>islamic-civil</c>, so an answer shows who was asked.</summary>
    private sealed class HebrewAsIslamicCivil : ICalendarProvider
    {
        public bool IsSupported(string calendar) => calendar == "hebrew";

        public IReadOnlyCollection<string> GetSupportedCalendars() => ["hebrew"];

        public CalendarFields IsoToCalendarFields(string calendar, int isoYear, int isoMonth, int isoDay)
        {
            if (isoYear is < -271821 or > 275760)
            {
                throw new ArgumentOutOfRangeException(nameof(isoYear));
            }

            return DefaultCalendarProvider.Instance.IsoToCalendarFields("islamic-civil", isoYear, isoMonth, isoDay);
        }

        public IsoDateFields? CalendarFieldsToIso(string calendar, int year, string? monthCode, int month, int day, string overflow)
            => DefaultCalendarProvider.Instance.CalendarFieldsToIso("islamic-civil", year, monthCode, month, day, overflow);
    }
}
