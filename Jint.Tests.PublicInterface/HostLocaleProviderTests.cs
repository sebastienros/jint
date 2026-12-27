#nullable enable

using System.Globalization;
using System.Numerics;
using Jint.Native.Intl;
using Jint.Native.Temporal;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// The three shipped locale-data providers are extension points, not fixed implementations: a host that
/// disagrees with one datum derives from the default and overrides the one member that answers for it.
/// Every test here overrides exactly one member and delegates nothing — what the rest of the interface
/// answers has to come from the inherited implementation, or the extension point is not worth having.
/// </summary>
public class HostLocaleProviderTests
{
    [Test]
    public void OverridingOneCldrDatumLeavesTheOtherTwentyMembersInherited()
    {
        var engine = new Engine(options => options.Intl.CldrProvider = new OneCurrencyName());

        // the one overridden member
        engine.Evaluate("new Intl.DisplayNames('en', { type: 'currency' }).of('EUR')")
            .AsString().Should().Be("Space Credits");

        // …and every other member still answers, without the subclass forwarding anything
        engine.Evaluate("new Intl.DisplayNames('en', { type: 'currency' }).of('USD')")
            .AsString().Should().Be("US Dollar");
        engine.Evaluate("new Intl.ListFormat('en').format(['a', 'b'])")
            .AsString().Should().Be("a and b");
        engine.Evaluate("new Intl.NumberFormat('en', { style: 'unit', unit: 'meter' }).format(5)")
            .AsString().Should().Be("5 m");
        engine.Evaluate("new Intl.RelativeTimeFormat('en').format(3, 'day')")
            .AsString().Should().Be("in 3 days");
        engine.Evaluate("Intl.supportedValuesOf('unit').length").AsNumber().Should().BeGreaterThan(0);
        engine.Evaluate("JSON.stringify(new Intl.Locale('en-US').getHourCycles())").AsString().Should().Be("""["h12","h23"]""");
        engine.Evaluate("JSON.stringify(new Intl.Locale('th').getCalendars())").AsString().Should().Be("""["buddhist","gregory"]""");
    }

    [Test]
    public void OverridingOneCurrencyReachesNumberFormat()
    {
        var engine = new Engine(options => options.Intl.CldrProvider = new OneCurrency());

        // the three displays the provider answers for
        engine.Evaluate("new Intl.NumberFormat('en', { style: 'currency', currency: 'XCD' }).format(12.5)")
            .AsString().Should().Be("E$12.50");
        engine.Evaluate("new Intl.NumberFormat('en', { style: 'currency', currency: 'XCD', currencyDisplay: 'narrowSymbol' }).format(12.5)")
            .AsString().Should().Be("e$12.50");
        engine.Evaluate("new Intl.NumberFormat('en', { style: 'currency', currency: 'XCD', currencyDisplay: 'name' }).format(12.5)")
            .AsString().Should().Be("12.50 Eastern dollars");
        engine.Evaluate("new Intl.NumberFormat('en', { style: 'currency', currency: 'XCD', currencyDisplay: 'name', maximumFractionDigits: 0 }).format(1)")
            .AsString().Should().Be("1 Eastern dollar");
        engine.Evaluate("new Intl.NumberFormat('ru', { style: 'currency', currency: 'XCD', currencyDisplay: 'name', maximumFractionDigits: 0 }).format(2)")
            .AsString().Should().Be("2 Eastern dollars", "a category the provider has no name for has the other one's");

        // the code display is the currency code by specification, whatever the provider says
        engine.Evaluate("new Intl.NumberFormat('en', { style: 'currency', currency: 'XCD', currencyDisplay: 'code' }).format(12.5)")
            .AsString().Should().Be("XCD\u00a012.50");

        // …and every currency the subclass does not claim still reads the inherited data
        engine.Evaluate("new Intl.NumberFormat('en', { style: 'currency', currency: 'USD' }).format(12.5)")
            .AsString().Should().Be("$12.50");
        engine.Evaluate("new Intl.NumberFormat('en', { style: 'currency', currency: 'CAD', currencyDisplay: 'narrowSymbol' }).format(12.5)")
            .AsString().Should().Be("$12.50");
    }

    [Test]
    public void OverridingOneWeekInfoReachesIntlLocale()
    {
        var engine = new Engine(options => options.Intl.CldrProvider = new SundayIsTheWeekend());

        engine.Evaluate("new Intl.Locale('en-US').getWeekInfo().firstDay").AsNumber().Should().Be(3);
        engine.Evaluate("JSON.stringify(new Intl.Locale('en-US').getWeekInfo().weekend)").AsString().Should().Be("[7]");

        // an explicit -u-fw- still wins over the provider, per the specification
        engine.Evaluate("new Intl.Locale('en-US-u-fw-mon').getWeekInfo().firstDay").AsNumber().Should().Be(1);
    }

    [Test]
    public void OverridingOneListPatternLeavesTheRestOfTheCldrDataInherited()
    {
        var engine = new Engine(options => options.Intl.CldrProvider = new GermanLists());

        engine.Evaluate("new Intl.ListFormat('en').format(['a', 'b'])").AsString().Should().Be("a und b");
        engine.Evaluate("new Intl.ListFormat('en').format(['a', 'b', 'c'])").AsString().Should().Be("a, b und c");

        // the currency names, unit patterns and supported-value lists are the base class's
        engine.Evaluate("new Intl.DisplayNames('en', { type: 'currency' }).of('EUR')")
            .AsString().Should().Be("Euro");
        engine.Evaluate("new Intl.NumberFormat('en', { style: 'unit', unit: 'meter' }).format(5)")
            .AsString().Should().Be("5 m");
    }

    [Test]
    public void OverridingOneTimeZoneDatumLeavesTheOtherEightMembersInherited()
    {
        var engine = new Engine(options => options.Temporal.TimeZoneProvider = new FixedDefaultZone());

        // the one overridden member
        engine.Evaluate("Temporal.Now.timeZoneId()").AsString().Should().Be("Pacific/Auckland");

        // offsets, validity, canonicalization and the available list all come from the base class
        engine.Evaluate("Temporal.Instant.from('2024-01-15T12:00:00Z').toZonedDateTimeISO('America/New_York').offset")
            .AsString().Should().Be("-05:00");
        engine.Evaluate("Temporal.Instant.from('2024-07-15T12:00:00Z').toZonedDateTimeISO('America/New_York').offset")
            .AsString().Should().Be("-04:00");
        engine.Evaluate("Temporal.ZonedDateTime.from('2024-01-15T12:00:00[UTC]').timeZoneId")
            .AsString().Should().Be("UTC");
    }

    [Test]
    public void TheZoneTheHostGivesTheEngineWinsOverTheProvidersDefault()
    {
        // Date runs on Options.TimeZone, and Temporal.Now has to agree with it: the provider's default names
        // the machine's zone, so it answers only for an engine left on that zone.
        var engine = new Engine(options =>
        {
            options.Temporal.TimeZoneProvider = new FixedDefaultZone();
            options.TimeZone = TimeZoneInfo.Utc;
        });

        engine.Evaluate("Temporal.Now.timeZoneId()").AsString().Should().Be("UTC");
        engine.Evaluate("Temporal.Now.zonedDateTimeISO().timeZoneId").AsString().Should().Be("UTC");
    }

    [Test]
    public void IntlDateTimeFormatTakesAZonesOffsetFromTheTimeZoneProvider()
    {
        var engine = new Engine(options => options.Temporal.TimeZoneProvider = new TokyoAnHourAhead());

        engine.Evaluate("new Intl.DateTimeFormat('en-US', { timeZone: 'Asia/Tokyo', hour: 'numeric', minute: 'numeric', hourCycle: 'h23' }).format(0)")
            .AsString().Should().Be("10:00");
        engine.Evaluate("Temporal.Instant.fromEpochMilliseconds(0).toZonedDateTimeISO('Asia/Tokyo').hour").AsNumber().Should().Be(10);
    }

    [Test]
    public void IntlDateTimeFormatRefusesAZoneTheTimeZoneProviderRefuses()
    {
        var engine = new Engine(options => options.Temporal.TimeZoneProvider = new NoRiga());

        engine.Evaluate("try { new Intl.DateTimeFormat('en-US', { timeZone: 'Europe/Riga' }); 'accepted' } catch (e) { e.constructor.name }")
            .AsString().Should().Be("RangeError");
        engine.Evaluate("new Intl.DateTimeFormat('en-US', { timeZone: 'Europe/Helsinki' }).resolvedOptions().timeZone")
            .AsString().Should().Be("Europe/Helsinki");
    }

    [Test]
    public void IntlDateTimeFormatNamesAZoneByTheTimeZoneProvidersRules()
    {
        var engine = new Engine(options => options.Temporal.TimeZoneProvider = new HelsinkiWithoutSummerTime());

        // The machine's rules put Helsinki on summer time in July; the provider's, whose offset the time is written in, do not.
        engine.Evaluate("new Intl.DateTimeFormat('en-US', { timeZone: 'Europe/Helsinki', hour: 'numeric', minute: 'numeric', hourCycle: 'h23', timeZoneName: 'long' }).format(Date.UTC(2024, 6, 15, 12))")
            .AsString().Should().Be("14:00 Eastern European Standard Time");
    }

    // A provider that overrides something else writes the zone's .NET offsets, so .NET's rules name them - summer time
    // and the hour New York's clocks repeat on 3 November 2024 included.
    [TestCase("Europe/Helsinki", "Date.UTC(2024, 6, 15, 12)", "15:00 Eastern European Summer Time")]
    [TestCase("America/New_York", "Date.UTC(2024, 10, 3, 5, 30)", "01:30 Eastern Daylight Time")]
    [TestCase("America/New_York", "Date.UTC(2024, 10, 3, 6, 30)", "01:30 Eastern Standard Time")]
    public void IntlDateTimeFormatNamesAZoneByItsRulesUnderAProviderThatOverridesSomethingElse(string timeZone, string instant, string expected)
    {
        var engine = new Engine(options => options.Temporal.TimeZoneProvider = new FixedDefaultZone());

        engine.Evaluate($"new Intl.DateTimeFormat('en-US', {{ timeZone: '{timeZone}', hour: 'numeric', minute: 'numeric', hourCycle: 'h23', timeZoneName: 'long' }}).format({instant})")
            .AsString().Should().Be(expected);
    }

    [Test]
    public void OverridingOneCalendarLeavesTheOtherTenInherited()
    {
        var engine = new Engine(options => options.Temporal.CalendarProvider = new ShiftedHebrewEra());

        var stock = new Engine();
        var stockHebrewYear = stock.Evaluate("Temporal.PlainDate.from('2024-03-05').withCalendar('hebrew').year").AsNumber();

        // the one overridden member, on the one calendar it claims
        engine.Evaluate("Temporal.PlainDate.from('2024-03-05').withCalendar('hebrew').year")
            .AsNumber().Should().Be(stockHebrewYear + 1000);

        // every other calendar still reads the inherited BCL-backed arithmetic
        foreach (var calendar in new[] { "islamic-civil", "coptic", "persian", "indian" })
        {
            var script = $"Temporal.PlainDate.from('2024-03-05').withCalendar('{calendar}').toString()";
            engine.Evaluate(script).AsString().Should().Be(stock.Evaluate(script).AsString());
        }

        // …and so does the other direction, which the subclass never mentions
        engine.Evaluate("Temporal.PlainDate.from({ year: 1445, monthCode: 'M08', day: 25, calendar: 'islamic-civil' }).toString()")
            .AsString().Should().Be(
                stock.Evaluate("Temporal.PlainDate.from({ year: 1445, monthCode: 'M08', day: 25, calendar: 'islamic-civil' }).toString()").AsString());
    }

    /// <summary>
    /// <c>ca</c> is a relevant extension key, and its locale default is a datum like any other: it used to be
    /// read off <c>CultureInfo.Calendar</c>, where a host had no way to reach it.
    /// </summary>
    [Test]
    public void OverridingTheDefaultCalendarReachesDateTimeFormat()
    {
        var engine = new Engine(options => options.Intl.CldrProvider = new HebrewByDefault());

        // the one overridden member
        engine.Evaluate("new Intl.DateTimeFormat('en-US').resolvedOptions().calendar")
            .AsString().Should().Be("hebrew");

        // …and the two things ResolveLocale lets outrank it still do
        engine.Evaluate("new Intl.DateTimeFormat('en-US', { calendar: 'gregory' }).resolvedOptions().calendar")
            .AsString().Should().Be("gregory");
        engine.Evaluate("new Intl.DateTimeFormat('en-US-u-ca-buddhist').resolvedOptions().calendar")
            .AsString().Should().Be("buddhist");

        // …and every other member is the inherited data, delegated by nobody — the calendar list included,
        // which is a member of its own, so moving the default alone leaves getCalendars()[0] where it was
        engine.Evaluate("new Intl.NumberFormat('en', { style: 'unit', unit: 'meter' }).format(5)")
            .AsString().Should().Be("5 m");
        engine.Evaluate("new Intl.DisplayNames('en', { type: 'currency' }).of('USD')")
            .AsString().Should().Be("US Dollar");
        engine.Evaluate("new Intl.Locale('en-US').getCalendars()[0]").AsString().Should().Be("gregory");
    }

    /// <summary>
    /// The default calendar and the calendar list are two members, because the specification keys the one by
    /// the matched locale and the other by the whole tag. A host that overrides both keeps
    /// <c>getCalendars()[0]</c> and the formatter's default calendar the same answer.
    /// </summary>
    [Test]
    public void OverridingTheDefaultCalendarAndTheCalendarListTogetherKeepsThemInAgreement()
    {
        var engine = new Engine(options => options.Intl.CldrProvider = new HebrewByDefaultAndFirst());

        foreach (var locale in new[] { "en-US", "th", "ar-SA", "en-GB-u-rg-thzzzz" })
        {
            var first = engine.Evaluate($"new Intl.Locale('{locale}').getCalendars()[0]").AsString();
            var formatter = engine.Evaluate($"new Intl.DateTimeFormat('{locale}').resolvedOptions().calendar").AsString();

            first.Should().Be("hebrew", locale);
            formatter.Should().Be(first, locale);
        }

        engine.Evaluate("JSON.stringify(new Intl.Locale('th').getCalendars())").AsString().Should().Be("""["hebrew","gregory"]""");

        // a calendar the locale names is still ahead of both
        engine.Evaluate("JSON.stringify(new Intl.Locale('th-u-ca-buddhist').getCalendars())").AsString().Should().Be("""["buddhist"]""");
        engine.Evaluate("new Intl.DateTimeFormat('th-u-ca-buddhist').resolvedOptions().calendar").AsString().Should().Be("buddhist");
    }

    /// <summary>
    /// One member answers both readers of a locale's hour cycles: <c>Intl.Locale.prototype.getHourCycles</c>,
    /// and the cycles <c>Intl.DateTimeFormat</c> resolves when nothing but the locale decides — its default,
    /// and the one <c>hour12</c> picks either way — so the two cannot disagree.
    /// </summary>
    [Test]
    public void OverridingTheHourCyclesReachesIntlLocaleAndDateTimeFormat()
    {
        var engine = new Engine(options => options.Intl.CldrProvider = new ZeroBasedClocks());

        engine.Evaluate("JSON.stringify(new Intl.Locale('en-GB').getHourCycles())").AsString().Should().Be("""["h11","h24"]""");
        engine.Evaluate("new Intl.DateTimeFormat('en-GB', { hour: 'numeric' }).resolvedOptions().hourCycle").AsString().Should().Be("h11");
        engine.Evaluate("new Intl.DateTimeFormat('en-GB', { hour: 'numeric', hour12: true }).resolvedOptions().hourCycle").AsString().Should().Be("h11");
        engine.Evaluate("new Intl.DateTimeFormat('en-GB', { hour: 'numeric', hour12: false }).resolvedOptions().hourCycle").AsString().Should().Be("h24");
        // noon on the 0-11 clock; the day period after it is the platform's designator ("pm" or "PM")
        engine.Evaluate("new Intl.DateTimeFormat('en-GB', { hour: 'numeric', minute: 'numeric', timeZone: 'UTC' }).format(Date.UTC(2024, 0, 15, 12, 7))")
            .AsString().Should().StartWith("0:07 ");

        // …a cycle the locale or the options name is still ahead of the provider
        engine.Evaluate("JSON.stringify(new Intl.Locale('en-GB-u-hc-h23').getHourCycles())").AsString().Should().Be("""["h23"]""");
        engine.Evaluate("new Intl.DateTimeFormat('en-GB-u-hc-h23', { hour: 'numeric' }).resolvedOptions().hourCycle").AsString().Should().Be("h23");
        engine.Evaluate("new Intl.DateTimeFormat('en-GB', { hour: 'numeric', hourCycle: 'h12' }).resolvedOptions().hourCycle").AsString().Should().Be("h12");

        // …and the calendars are still the inherited data
        engine.Evaluate("JSON.stringify(new Intl.Locale('th').getCalendars())").AsString().Should().Be("""["buddhist","gregory"]""");
    }

    [Test]
    public void OverridingOneNumberingSystemsDigitsMakesItUsable()
    {
        var engine = new Engine(options => options.Intl.CldrProvider = new AlphabetDigits());

        // a numbering system the engine has never heard of: the provider is the only thing that can
        // say it exists, and the only thing that can transliterate it
        engine.Evaluate("new Intl.NumberFormat('en', { numberingSystem: 'lettera' }).format(1024)")
            .AsString().Should().Be("B,ACE");
        engine.Evaluate("new Intl.NumberFormat('en', { numberingSystem: 'lettera' }).resolvedOptions().numberingSystem")
            .AsString().Should().Be("lettera");
        engine.Evaluate("new Intl.RelativeTimeFormat('en', { numberingSystem: 'lettera' }).format(3, 'day')")
            .AsString().Should().Be("in D days");

        // …and every system the subclass does not claim still reads the inherited digit table
        engine.Evaluate("new Intl.NumberFormat('en', { numberingSystem: 'arab' }).format(123)")
            .AsString().Should().Be("١٢٣");
        engine.Evaluate("new Intl.NumberFormat('en').format(123)")
            .AsString().Should().Be("123");
    }

    [Test]
    public void OverridingOneMonthNameReachesDateTimeFormat()
    {
        var engine = new Engine(options => options.Intl.CldrProvider = new RevolutionaryMonths());

        engine.Evaluate("new Intl.DateTimeFormat('en', { month: 'long', timeZone: 'UTC' }).format(Date.UTC(2024, 0, 15))")
            .AsString().Should().Be("Nivose");
        engine.Evaluate("new Intl.DateTimeFormat('en', { year: 'numeric', month: 'long', day: 'numeric', timeZone: 'UTC' }).format(Date.UTC(2024, 6, 4))")
            .AsString().Should().Be("Messidor 4, 2024");
        engine.Evaluate("new Intl.DateTimeFormat('en', { month: 'long', timeZone: 'UTC' }).formatToParts(Date.UTC(2024, 0, 15))[0].value")
            .AsString().Should().Be("Nivose");

        // the style the subclass does not answer for, and every other member, are the inherited data
        engine.Evaluate("new Intl.DateTimeFormat('en', { month: 'short', timeZone: 'UTC' }).format(Date.UTC(2024, 0, 15))")
            .AsString().Should().Be("Jan");
        engine.Evaluate("new Intl.DateTimeFormat('en', { weekday: 'long', timeZone: 'UTC' }).format(Date.UTC(2024, 0, 15))")
            .AsString().Should().Be("Monday");
    }

    [Test]
    public void OverridingOneWeekdayNameReachesDateTimeFormat()
    {
        var engine = new Engine(options => options.Intl.CldrProvider = new PlanetaryWeekdays());

        engine.Evaluate("new Intl.DateTimeFormat('en', { weekday: 'long', timeZone: 'UTC' }).format(Date.UTC(2024, 0, 15))")
            .AsString().Should().Be("Moonday");
        engine.Evaluate("new Intl.DateTimeFormat('en', { weekday: 'long', timeZone: 'UTC' }).formatToParts(Date.UTC(2024, 0, 14))[0].value")
            .AsString().Should().Be("Sunday");

        // the abbreviated names, and the months, are the inherited data
        engine.Evaluate("new Intl.DateTimeFormat('en', { weekday: 'short', timeZone: 'UTC' }).format(Date.UTC(2024, 0, 15))")
            .AsString().Should().Be("Mon");
        engine.Evaluate("new Intl.DateTimeFormat('en', { month: 'long', timeZone: 'UTC' }).format(Date.UTC(2024, 0, 15))")
            .AsString().Should().Be("January");
    }

    [Test]
    public void OverridingOneDayPeriodReachesDateTimeFormat()
    {
        var engine = new Engine(options => options.Intl.CldrProvider = new NauticalDayPeriods());

        engine.Evaluate("new Intl.DateTimeFormat('en', { hour: 'numeric', hour12: true, timeZone: 'UTC' }).format(Date.UTC(2024, 0, 15, 15, 30))")
            .AsString().Should().Be("3 EVE");
        engine.Evaluate("new Intl.DateTimeFormat('en', { hour: 'numeric', hour12: true, timeZone: 'UTC' }).format(Date.UTC(2024, 0, 15, 9, 30))")
            .AsString().Should().Be("9 MORN");
        engine.Evaluate("new Intl.DateTimeFormat('en', { hour: 'numeric', hour12: true, timeZone: 'UTC' }).formatToParts(Date.UTC(2024, 0, 15, 15, 30))[2].value")
            .AsString().Should().Be("EVE");

        // …and the timeStyle lane, which wrote two English literals and reached no locale data at all
        engine.Evaluate("new Intl.DateTimeFormat('en', { timeStyle: 'short', timeZone: 'UTC' }).format(Date.UTC(2024, 0, 15, 15, 30))")
            .AsString().Should().Be("3:30 EVE");
        engine.Evaluate("new Intl.DateTimeFormat('en', { timeStyle: 'medium', timeZone: 'UTC' }).formatToParts(Date.UTC(2024, 0, 15, 9, 5, 7))[6].value")
            .AsString().Should().Be("MORN");

        // the months and weekdays are still the inherited data
        engine.Evaluate("new Intl.DateTimeFormat('en', { month: 'long', timeZone: 'UTC' }).format(Date.UTC(2024, 0, 15))")
            .AsString().Should().Be("January");
    }

    /// <summary>
    /// The narrow styles are the two <see cref="ICldrProvider"/> members the engine never asked for, because
    /// it wrote the abbreviated name for a narrow style and so had no narrow lane to feed.
    /// </summary>
    [Test]
    public void OverridingTheNarrowNamesReachesDateTimeFormat()
    {
        var engine = new Engine(options => options.Intl.CldrProvider = new GreekInitials());

        engine.Evaluate("new Intl.DateTimeFormat('en', { month: 'narrow', timeZone: 'UTC' }).format(Date.UTC(2024, 0, 15))")
            .AsString().Should().Be("Ι");
        engine.Evaluate("new Intl.DateTimeFormat('en', { weekday: 'narrow', timeZone: 'UTC' }).format(Date.UTC(2024, 0, 15))")
            .AsString().Should().Be("Δ");
        engine.Evaluate("new Intl.DateTimeFormat('en', { month: 'narrow', timeZone: 'UTC' }).formatToParts(Date.UTC(2024, 0, 15))[0].value")
            .AsString().Should().Be("Ι");
        engine.Evaluate("new Intl.DateTimeFormat('en', { weekday: 'narrow', month: 'narrow', day: 'numeric', timeZone: 'UTC' }).format(Date.UTC(2024, 0, 15))")
            .AsString().Should().StartWith("Δ");

        // the styles the subclass does not answer for are the inherited data
        engine.Evaluate("new Intl.DateTimeFormat('en', { month: 'short', timeZone: 'UTC' }).format(Date.UTC(2024, 0, 15))")
            .AsString().Should().Be("Jan");
        engine.Evaluate("new Intl.DateTimeFormat('en', { month: 'long', timeZone: 'UTC' }).format(Date.UTC(2024, 0, 15))")
            .AsString().Should().Be("January");
        engine.Evaluate("new Intl.DateTimeFormat('en', { weekday: 'short', timeZone: 'UTC' }).format(Date.UTC(2024, 0, 15))")
            .AsString().Should().Be("Mon");
        engine.Evaluate("new Intl.DateTimeFormat('en', { weekday: 'long', timeZone: 'UTC' }).format(Date.UTC(2024, 0, 15))")
            .AsString().Should().Be("Monday");
    }

    /// <summary>
    /// <c>GetMonthNames</c> and <c>GetDayPeriods</c> take a calendar, so a provider that answers for one of
    /// them itself and delegates the rest asks the base for more than one — and each calendar has to get its
    /// own answer, whichever order they were asked in.
    /// </summary>
    /// <remarks>
    /// Asked of the provider rather than through <c>Intl.DateTimeFormat</c>, because a formatter on a non-ISO
    /// calendar writes a numeric month whatever names it holds: <c>AddMonthPart</c> has no month-name data for
    /// one and falls back to the number. The provider is the extension point either way, and this is the shape
    /// a host reaches it in.
    /// </remarks>
    [Test]
    public void ADerivedProviderDelegatingTwoCalendarsToTheBaseGetsOneAnswerPerCalendar()
    {
        var provider = new SolarMonthsForBuddhist();

        // the calendar the subclass answers for is its own data
        provider.GetMonthNames("en-GB", "long", "buddhist").Should().StartWith("Makara");

        // …and the ones it delegates are the base's: one answer per calendar, not the first one asked for
        var gregory = provider.GetMonthNames("en-GB", "long", "gregory");
        var japanese = provider.GetMonthNames("en-GB", "long", "japanese");

        gregory.Should().StartWith("January");
        japanese.Should().StartWith("January");
        japanese.Should().NotBeSameAs(gregory);

        // …and asking for one does not displace the other, in either direction
        provider.GetMonthNames("en-GB", "long", "gregory").Should().BeSameAs(gregory);
        provider.GetMonthNames("en-GB", "long", "buddhist").Should().StartWith("Makara");
        provider.GetMonthNames("en-GB", "long", "japanese").Should().BeSameAs(japanese);

        // the style the subclass does not answer for is the inherited data, for its own calendar too
        provider.GetMonthNames("en-GB", "short", "buddhist").Should().StartWith("Jan");
    }

    /// <summary>
    /// The same promise seen from the base itself: the two members that take a calendar cache their answer
    /// process-wide, and one entry per calendar is what lets a delegating override be answered correctly.
    /// </summary>
    /// <remarks>
    /// The shipped bodies read the culture's own names, so the two calendars come back equal — the assertions
    /// are that they are two answers rather than one, which is a property of the key rather than of the data.
    /// </remarks>
    [Test]
    public void TheDefaultProviderCachesOneNameArrayPerCalendarItWasAskedAbout()
    {
        var provider = DefaultCldrProvider.Instance;

        var gregoryMonths = provider.GetMonthNames("en-US", "long", "gregory");
        var buddhistMonths = provider.GetMonthNames("en-US", "long", "buddhist");

        gregoryMonths.Should().NotBeNull();
        buddhistMonths.Should().NotBeSameAs(gregoryMonths);
        buddhistMonths.Should().Equal(gregoryMonths);
        provider.GetMonthNames("en-US", "long", "buddhist").Should().BeSameAs(buddhistMonths);
        provider.GetMonthNames("en-US", "long", "gregory").Should().BeSameAs(gregoryMonths);

        var gregoryPeriods = provider.GetDayPeriods("en-US", "short", "gregory");
        var buddhistPeriods = provider.GetDayPeriods("en-US", "short", "buddhist");

        gregoryPeriods.Should().NotBeNull();
        buddhistPeriods.Should().NotBeSameAs(gregoryPeriods);
        buddhistPeriods.Should().Equal(gregoryPeriods);
        provider.GetDayPeriods("en-US", "short", "buddhist").Should().BeSameAs(buddhistPeriods);

        // …and the member that takes no calendar keeps its one answer per locale and style
        provider.GetWeekdayNames("en-US", "long").Should().BeSameAs(provider.GetWeekdayNames("en-US", "long"));
    }

    [Test]
    public void AddingACalendarTheEngineHasNeverSeenIsThreeOverrides()
    {
        var engine = new Engine(options => options.Temporal.CalendarProvider = new WithMayan());

        // the identifier is valid everywhere a calendar identifier can appear
        engine.Evaluate("Temporal.PlainDate.from('2024-03-05').withCalendar('mayan').year").AsNumber().Should().Be(5138);
        engine.Evaluate("Temporal.PlainDate.from('2024-03-05').withCalendar('mayan').toString()")
            .AsString().Should().Be("2024-03-05[u-ca=mayan]");
        engine.Evaluate("Temporal.PlainDate.from({ year: 5138, monthCode: 'M03', day: 5, calendar: 'mayan' }).toString()")
            .AsString().Should().Be("2024-03-05[u-ca=mayan]");
        engine.Evaluate("Temporal.PlainDate.from('2024-03-05[u-ca=mayan]').year").AsNumber().Should().Be(5138);
        engine.Evaluate("Temporal.PlainDateTime.from('2024-03-05T12:00[u-ca=mayan]').year").AsNumber().Should().Be(5138);
        engine.Evaluate("Temporal.ZonedDateTime.from('2024-03-05T12:00[UTC][u-ca=mayan]').year").AsNumber().Should().Be(5138);

        // …and every field accessor reads it through the two conversions
        engine.Evaluate("Temporal.PlainDate.from('2024-03-05').withCalendar('mayan').monthCode").AsString().Should().Be("M03");
        engine.Evaluate("Temporal.PlainDate.from('2024-03-05').withCalendar('mayan').daysInMonth").AsNumber().Should().Be(31);
        engine.Evaluate("Temporal.PlainDate.from('2024-03-05').withCalendar('mayan').inLeapYear").AsBoolean().Should().BeTrue();
        engine.Evaluate("Temporal.PlainDate.from('2024-03-05').withCalendar('mayan').with({ day: 10 }).toString()")
            .AsString().Should().Be("2024-03-10[u-ca=mayan]");
        engine.Evaluate("Temporal.PlainYearMonth.from({ year: 5138, monthCode: 'M03', calendar: 'mayan' }).toString()")
            .AsString().Should().Be("2024-03-01[u-ca=mayan]");
        engine.Evaluate("Temporal.PlainMonthDay.from({ monthCode: 'M03', day: 5, calendar: 'mayan' }).toString()")
            .AsString().Should().Be("1972-03-05[u-ca=mayan]");

        // every calendar the subclass does not claim still reads the inherited BCL-backed arithmetic
        var stock = new Engine();
        foreach (var calendar in new[] { "islamic-civil", "coptic", "persian", "indian", "hebrew" })
        {
            var script = $"Temporal.PlainDate.from('2024-03-05').withCalendar('{calendar}').toString()";
            engine.Evaluate(script).AsString().Should().Be(stock.Evaluate(script).AsString());
        }
    }

    /// <summary>
    /// The two conversions are the whole of what a host writes, and arithmetic is now walked in terms of
    /// them — so a calendar the host added moves, and moves where its own conversions say. Adding a calendar
    /// is still the three overrides <see cref="WithMayan"/> makes; none of them is an <c>add</c>.
    /// </summary>
    [Test]
    public void AHostCalendarGetsItsArithmeticFromItsOwnConversions()
    {
        var engine = new Engine(options => options.Temporal.CalendarProvider = new WithMayan());

        foreach (var (script, expected) in new[]
        {
            ("Temporal.PlainDate.from('2024-03-05').withCalendar('mayan').add({ days: 1 }).toString()", "2024-03-06[u-ca=mayan]"),
            ("Temporal.PlainDate.from('2024-03-05').withCalendar('mayan').add({ months: 1 }).toString()", "2024-04-05[u-ca=mayan]"),
            ("Temporal.PlainDate.from('2024-03-05').withCalendar('mayan').add({ years: 1, months: 2 }).toString()", "2025-05-05[u-ca=mayan]"),
            ("Temporal.PlainDate.from('2024-03-05').withCalendar('mayan').subtract({ months: 1 }).toString()", "2024-02-05[u-ca=mayan]"),
            ("Temporal.PlainDate.from('2024-03-05').withCalendar('mayan').until(Temporal.PlainDate.from('2024-05-05').withCalendar('mayan')).toString()", "P61D"),
            ("Temporal.PlainDate.from('2024-03-05').withCalendar('mayan').until(Temporal.PlainDate.from('2025-07-19').withCalendar('mayan'), { largestUnit: 'month' }).toString()", "P16M14D"),
        })
        {
            engine.Evaluate(script).AsString().Should().Be(expected, script);
        }

        // the day is clamped against the month length the provider itself reported, and "reject" refuses
        engine.Evaluate("Temporal.PlainDate.from('2024-01-31').withCalendar('mayan').add({ months: 1 }).toString()")
            .AsString().Should().Be("2024-02-29[u-ca=mayan]");
        engine.Evaluate(
            """
            (function () {
                try {
                    Temporal.PlainDate.from('2024-01-31').withCalendar('mayan').add({ months: 1 }, { overflow: 'reject' });
                    return 'no error';
                } catch (e) { return e.constructor.name; }
            })()
            """).AsString().Should().Be("RangeError");

        // the calendars the engine implements itself are unaffected
        engine.Evaluate("Temporal.PlainDate.from('2024-03-05').withCalendar('hebrew').add({ months: 1 }).toString()")
            .AsString().Should().Be(new Engine().Evaluate("Temporal.PlainDate.from('2024-03-05').withCalendar('hebrew').add({ months: 1 }).toString()").AsString());
    }

    /// <summary>
    /// The calendars an engine answers for are one list, so the calendar a host adds through
    /// <see cref="ICalendarProvider"/> is a calendar <c>Intl</c> knows about too. Before this it existed for
    /// <c>Temporal</c> alone: <c>Intl.supportedValuesOf</c> read a different provider's list, and
    /// <c>Intl.DateTimeFormat</c> read a third that nothing could change.
    /// </summary>
    [Test]
    public void ACalendarTheHostAddsIsOneIntlKnowsAbout()
    {
        var engine = new Engine(options => options.Temporal.CalendarProvider = new WithMayan());

        engine.Evaluate("Intl.supportedValuesOf('calendar').indexOf('mayan') >= 0").AsBoolean().Should().BeTrue();
        engine.Evaluate("new Intl.DateTimeFormat('en', { calendar: 'mayan' }).resolvedOptions().calendar")
            .AsString().Should().Be("mayan");
        engine.Evaluate("new Intl.DateTimeFormat('en-u-ca-mayan').resolvedOptions().calendar")
            .AsString().Should().Be("mayan");

        // …and a date in it can be formatted, in the calendar's own fields rather than the ISO ones
        engine.Evaluate("new Intl.DateTimeFormat('en', { calendar: 'mayan', year: 'numeric', timeZone: 'UTC' }).format(Date.UTC(2024, 2, 5))")
            .AsString().Should().Be("5138");
        engine.Evaluate("Temporal.PlainDate.from('2024-03-05').withCalendar('mayan').toLocaleString('en', { calendar: 'mayan', year: 'numeric' })")
            .AsString().Should().Be("5138");

        // a stock engine answers for exactly the sixteen it always did, and no host calendar
        var stock = new Engine();
        stock.Evaluate("Intl.supportedValuesOf('calendar').indexOf('mayan') >= 0").AsBoolean().Should().BeFalse();
        stock.Evaluate("new Intl.DateTimeFormat('en', { calendar: 'mayan' }).resolvedOptions().calendar")
            .AsString().Should().Be("gregory");
    }

    [Test]
    public void AnEngineThatConfiguresNothingStillReadsTheSharedSingletons()
    {
        var options = new Options();

        options.Intl.CldrProvider.Should().BeSameAs(DefaultCldrProvider.Instance);
        options.Temporal.TimeZoneProvider.Should().BeSameAs(DefaultTimeZoneProvider.Instance);
        options.Temporal.CalendarProvider.Should().BeSameAs(DefaultCalendarProvider.Instance);
    }
}

/// <summary>One currency's display name; the other twenty members are inherited.</summary>
file sealed class OneCurrencyName : DefaultCldrProvider
{
    public override string? GetCurrencyDisplayName(string locale, string code)
        => string.Equals(code, "EUR", StringComparison.Ordinal) ? "Space Credits" : base.GetCurrencyDisplayName(locale, code);
}

/// <summary>One currency's symbols and name; every other currency is the inherited data.</summary>
file sealed class OneCurrency : DefaultCldrProvider
{
    public override CurrencyData? GetCurrencyData(string locale, string currencyCode)
        => string.Equals(currencyCode, "XCD", StringComparison.Ordinal)
            ? new CurrencyData { Symbol = "E$", NarrowSymbol = "e$", DisplayName = "Eastern dollars", DisplayNameOne = "Eastern dollar" }
            : base.GetCurrencyData(locale, currencyCode);
}

/// <summary>One locale's week layout; every other member is inherited.</summary>
file sealed class SundayIsTheWeekend : DefaultCldrProvider
{
    public override WeekInfo? GetWeekInfo(string locale)
        => new WeekInfo { FirstDay = DayOfWeek.Wednesday, Weekend = [DayOfWeek.Sunday] };
}

/// <summary>A host whose locales all keep the Hebrew calendar.</summary>
file sealed class HebrewByDefault : DefaultCldrProvider
{
    public override string? GetDefaultCalendar(string locale) => "hebrew";
}

/// <summary>The same host, answering the calendar list too, so the two readers agree.</summary>
file sealed class HebrewByDefaultAndFirst() : DefaultCldrProvider(new Options().UseLocalization().Intl.CldrProvider)
{
    public override string? GetDefaultCalendar(string locale) => "hebrew";

    public override string[]? GetCalendars(string locale) => ["hebrew", "gregory"];
}

/// <summary>A host whose clocks count from zero; every other member is inherited.</summary>
file sealed class ZeroBasedClocks : DefaultCldrProvider
{
    public override string[]? GetHourCycles(string locale) => ["h11", "h24"];
}

/// <summary>One numbering system the engine has never heard of; every other one is inherited.</summary>
file sealed class AlphabetDigits : DefaultCldrProvider
{
    public override string? GetNumberingSystemDigits(string numberingSystem)
        => string.Equals(numberingSystem, "lettera", StringComparison.OrdinalIgnoreCase)
            ? "ABCDEFGHIJ"
            : base.GetNumberingSystemDigits(numberingSystem);
}

/// <summary>One month-name style; every other name the formatter needs is inherited.</summary>
file sealed class RevolutionaryMonths : DefaultCldrProvider
{
    public override string[]? GetMonthNames(string locale, string style, string? calendar)
        => string.Equals(style, "long", StringComparison.Ordinal)
            ? ["Nivose", "Pluviose", "Ventose", "Germinal", "Floreal", "Prairial", "Messidor", "Thermidor", "Fructidor", "Vendemiaire", "Brumaire", "Frimaire"]
            : base.GetMonthNames(locale, style, calendar);
}

/// <summary>One calendar's long month names; every other calendar, style and member is inherited.</summary>
file sealed class SolarMonthsForBuddhist : DefaultCldrProvider
{
    public override string[]? GetMonthNames(string locale, string style, string? calendar)
        => string.Equals(calendar, "buddhist", StringComparison.Ordinal) && string.Equals(style, "long", StringComparison.Ordinal)
            ? ["Makara", "Kumbha", "Mina", "Mesha", "Vrishabha", "Mithuna", "Karka", "Simha", "Kanya", "Tula", "Vrischika", "Dhanus"]
            : base.GetMonthNames(locale, style, calendar);
}

/// <summary>One weekday-name style; every other name the formatter needs is inherited.</summary>
file sealed class PlanetaryWeekdays : DefaultCldrProvider
{
    public override string[]? GetWeekdayNames(string locale, string style)
        => string.Equals(style, "long", StringComparison.Ordinal)
            ? ["Sunday", "Moonday", "Marsday", "Mercuryday", "Jupiterday", "Venusday", "Saturnday"]
            : base.GetWeekdayNames(locale, style);
}

/// <summary>Only the narrow month and weekday names; the other styles are the inherited data.</summary>
file sealed class GreekInitials : DefaultCldrProvider
{
    public override string[]? GetMonthNames(string locale, string style, string? calendar)
        => string.Equals(style, "narrow", StringComparison.Ordinal)
            ? ["Ι", "Φ", "Μ", "Α", "Μ", "Ι", "Ι", "Α", "Σ", "Ο", "Ν", "Δ"]
            : base.GetMonthNames(locale, style, calendar);

    public override string[]? GetWeekdayNames(string locale, string style)
        => string.Equals(style, "narrow", StringComparison.Ordinal)
            ? ["Κ", "Δ", "Τ", "Τ", "Π", "Π", "Σ"]
            : base.GetWeekdayNames(locale, style);
}

/// <summary>One pair of day periods; every other name the formatter needs is inherited.</summary>
file sealed class NauticalDayPeriods : DefaultCldrProvider
{
    public override string[]? GetDayPeriods(string locale, string style, string? calendar) => ["MORN", "EVE"];
}

/// <summary>One list-pattern set; the other twenty members are inherited.</summary>
file sealed class GermanLists : DefaultCldrProvider
{
    public override ListPatterns? GetListPatterns(string locale, string type, string style)
        => new ListPatterns { Start = "{0}, {1}", Middle = "{0}, {1}", End = "{0} und {1}", Two = "{0} und {1}" };
}

/// <summary>One time zone datum — the system default; the other eight members are inherited.</summary>
file sealed class FixedDefaultZone : DefaultTimeZoneProvider
{
    public override string GetDefaultTimeZone() => "Pacific/Auckland";
}

/// <summary>One time zone datum — Tokyo's offset, an hour more than its own; the other eight members are inherited.</summary>
file sealed class TokyoAnHourAhead : DefaultTimeZoneProvider
{
    public override long GetOffsetNanosecondsFor(string timeZoneId, BigInteger epochNanoseconds)
        => timeZoneId == "Asia/Tokyo" ? 10L * 3_600_000_000_000L : base.GetOffsetNanosecondsFor(timeZoneId, epochNanoseconds);
}

/// <summary>One time zone datum — Helsinki's offset, two hours all year as if Finland had stopped changing its clocks; the other eight members are inherited.</summary>
file sealed class HelsinkiWithoutSummerTime : DefaultTimeZoneProvider
{
    public override long GetOffsetNanosecondsFor(string timeZoneId, BigInteger epochNanoseconds)
        => timeZoneId == "Europe/Helsinki" ? 2L * 3_600_000_000_000L : base.GetOffsetNanosecondsFor(timeZoneId, epochNanoseconds);
}

/// <summary>One time zone datum — which zones are valid, all but Riga; the other eight members are inherited.</summary>
file sealed class NoRiga : DefaultTimeZoneProvider
{
    public override bool IsValidTimeZone(string timeZoneId)
        => timeZoneId != "Europe/Riga" && base.IsValidTimeZone(timeZoneId);
}

/// <summary>One calendar's ISO-to-fields conversion; the other three members are inherited.</summary>
file sealed class ShiftedHebrewEra : DefaultCalendarProvider
{
    public override CalendarFields IsoToCalendarFields(string calendar, int isoYear, int isoMonth, int isoDay)
    {
        var fields = base.IsoToCalendarFields(calendar, isoYear, isoMonth, isoDay);
        return string.Equals(calendar, "hebrew", StringComparison.Ordinal)
            ? fields with { Year = fields.Year + 1000 }
            : fields;
    }
}

/// <summary>
/// A calendar Jint has never heard of, defined as ISO shifted by the Mayan Long Count epoch so the
/// arithmetic is checkable by eye. The two conversions are the whole subclass: nobody but the host can
/// convert a calendar the engine does not know, and everything else about it is inherited.
/// </summary>
file sealed class WithMayan : DefaultCalendarProvider
{
    private const int EpochOffset = 3114;

    public override IReadOnlyCollection<string> GetSupportedCalendars()
        => [.. base.GetSupportedCalendars(), "mayan"];

    public override CalendarFields IsoToCalendarFields(string calendar, int isoYear, int isoMonth, int isoDay)
    {
        if (!string.Equals(calendar, "mayan", StringComparison.Ordinal))
        {
            return base.IsoToCalendarFields(calendar, isoYear, isoMonth, isoDay);
        }

        var leap = DateTime.IsLeapYear(isoYear);
        return new CalendarFields(
            isoYear + EpochOffset, isoMonth, $"M{isoMonth:D2}", isoDay,
            IsLeapMonth: false, MonthsInYear: 12, DaysInMonth: DateTime.DaysInMonth(isoYear, isoMonth),
            DaysInYear: leap ? 366 : 365, InLeapYear: leap);
    }

    public override IsoDateFields? CalendarFieldsToIso(string calendar, int year, string? monthCode, int month, int day, string overflow)
    {
        if (!string.Equals(calendar, "mayan", StringComparison.Ordinal))
        {
            return base.CalendarFieldsToIso(calendar, year, monthCode, month, day, overflow);
        }

        var resolved = monthCode is not null ? int.Parse(monthCode.Substring(1), CultureInfo.InvariantCulture) : month;
        return new IsoDateFields(year - EpochOffset, resolved, day);
    }
}

/// <summary>
/// Present only to be compiled: a host reaching a member the engine never consults still has to be able
/// to override it, and the compiler is the only thing that checks that all twenty-one are virtual.
/// </summary>
file sealed class EveryCldrMemberOverridden : DefaultCldrProvider
{
    public override ListPatterns? GetListPatterns(string locale, string type, string style) => base.GetListPatterns(locale, type, style);
    public override RelativeTimePatterns? GetRelativeTimePatterns(string locale, string unit, string style) => base.GetRelativeTimePatterns(locale, unit, style);
    public override string? GetRelativeTimeSpecialPhrase(string locale, string unit, int value, bool past, string style) => base.GetRelativeTimeSpecialPhrase(locale, unit, value, past, style);
    public override string? GetNumberingSystemDigits(string numberingSystem) => base.GetNumberingSystemDigits(numberingSystem);
    public override string? GetDefaultNumberingSystem(string locale) => base.GetDefaultNumberingSystem(locale);
    public override CurrencyData? GetCurrencyData(string locale, string currencyCode) => base.GetCurrencyData(locale, currencyCode);
    public override UnitPatterns? GetUnitPatterns(string locale, string unit, string style) => base.GetUnitPatterns(locale, unit, style);
    public override string? GetDefaultCalendar(string locale) => base.GetDefaultCalendar(locale);
    public override string[]? GetMonthNames(string locale, string style, string? calendar) => base.GetMonthNames(locale, style, calendar);
    public override string[]? GetWeekdayNames(string locale, string style) => base.GetWeekdayNames(locale, style);
    public override string[]? GetDayPeriods(string locale, string style, string? calendar) => base.GetDayPeriods(locale, style, calendar);
    public override string[]? GetEraNames(string locale, string style, string? calendar) => base.GetEraNames(locale, style, calendar);
    public override string? GetCurrencyDisplayName(string locale, string code) => base.GetCurrencyDisplayName(locale, code);
    public override WeekInfo? GetWeekInfo(string locale) => base.GetWeekInfo(locale);
    public override string[]? GetHourCycles(string locale) => base.GetHourCycles(locale);
    public override string[]? GetCalendars(string locale) => base.GetCalendars(locale);
    public override IReadOnlyCollection<string> GetSupportedCollations() => base.GetSupportedCollations();
    public override IReadOnlyCollection<string> GetSupportedCurrencies() => base.GetSupportedCurrencies();
    public override IReadOnlyCollection<string> GetSupportedNumberingSystems() => base.GetSupportedNumberingSystems();
    public override IReadOnlyCollection<string> GetSupportedTimeZones() => base.GetSupportedTimeZones();
    public override IReadOnlyCollection<string> GetSupportedUnits() => base.GetSupportedUnits();
}

/// <summary>The same compile-time census for the nine time zone members.</summary>
file sealed class EveryTimeZoneMemberOverridden : DefaultTimeZoneProvider
{
    public override long GetOffsetNanosecondsFor(string timeZoneId, BigInteger epochNanoseconds) => base.GetOffsetNanosecondsFor(timeZoneId, epochNanoseconds);
    public override BigInteger[] GetPossibleInstantsFor(string timeZoneId, int year, int month, int day, int hour, int minute, int second, int millisecond, int microsecond, int nanosecond)
        => base.GetPossibleInstantsFor(timeZoneId, year, month, day, hour, minute, second, millisecond, microsecond, nanosecond);
    public override BigInteger? GetNextTransition(string timeZoneId, BigInteger epochNanoseconds) => base.GetNextTransition(timeZoneId, epochNanoseconds);
    public override BigInteger? GetPreviousTransition(string timeZoneId, BigInteger epochNanoseconds) => base.GetPreviousTransition(timeZoneId, epochNanoseconds);
    public override bool IsValidTimeZone(string timeZoneId) => base.IsValidTimeZone(timeZoneId);
    public override string? CanonicalizeTimeZone(string timeZoneId) => base.CanonicalizeTimeZone(timeZoneId);
    public override IReadOnlyCollection<string> GetAvailableTimeZones() => base.GetAvailableTimeZones();
    public override string GetDefaultTimeZone() => base.GetDefaultTimeZone();
    public override string? GetPrimaryTimeZoneIdentifier(string timeZoneId) => base.GetPrimaryTimeZoneIdentifier(timeZoneId);
}

/// <summary>And for the four calendar members.</summary>
file sealed class EveryCalendarMemberOverridden : DefaultCalendarProvider
{
    public override bool IsSupported(string calendar) => base.IsSupported(calendar);
    public override IReadOnlyCollection<string> GetSupportedCalendars() => base.GetSupportedCalendars();
    public override CalendarFields IsoToCalendarFields(string calendar, int isoYear, int isoMonth, int isoDay) => base.IsoToCalendarFields(calendar, isoYear, isoMonth, isoDay);
    public override IsoDateFields? CalendarFieldsToIso(string calendar, int year, string? monthCode, int month, int day, string overflow) => base.CalendarFieldsToIso(calendar, year, monthCode, month, day, overflow);
}
