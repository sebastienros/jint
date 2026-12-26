#nullable enable

using Jint.Native.Intl;

namespace Jint.Tests.Runtime;

/// <summary>
/// https://tc39.es/ecma402/#table-datetimeformat-components makes <c>"long"</c>, <c>"short"</c> and
/// <c>"narrow"</c> textual month formats, so a formatter answering one of them with a number is answering a
/// different format. Which name it writes depends on what the resolved calendar counts months in, and there
/// are two answers rather than one.
/// </summary>
public class IntlCalendarMonthNameTests
{
    private readonly Engine _engine = new();

    /// <summary>
    /// 2024-01-15 is 5 Shevat 5784, 4 Rajab 1445, 25 Dey 1402, 6 Toba 1740, 25 Pausa 1945 and the fifth of the twelfth
    /// Chinese month.
    /// </summary>
    private const string January15 = "Date.UTC(2024, 0, 15)";

    /// <summary>2024-09-08 is the third of the thirteenth month in both the Coptic and the Ethiopic year.</summary>
    private const string September8 = "Date.UTC(2024, 8, 8)";

    private string Month(string calendar, string style, string locale = "en-US", string date = January15)
        => MonthOn(_engine, calendar, style, locale, date);

    private static string MonthOn(Engine engine, string calendar, string style, string locale, string date)
        => engine.Evaluate(
                $"new Intl.DateTimeFormat('{locale}-u-ca-{calendar}', {{ month: '{style}', timeZone: 'UTC' }}).format({date})")
            .AsString();

    /// <summary>
    /// The defect this pins: every calendar but <c>gregory</c> wrote a bare number for all three textual
    /// styles. <c>buddhist</c>, <c>japanese</c> and <c>roc</c> differ from <c>gregory</c> in era and year
    /// only — ICU writes "January" for all four — so the locale's own month name is the one to write.
    /// </summary>
    [Theory]
    [InlineData("buddhist", "long", "January")]
    [InlineData("buddhist", "short", "Jan")]
    [InlineData("buddhist", "narrow", "J")]
    [InlineData("japanese", "long", "January")]
    [InlineData("japanese", "short", "Jan")]
    [InlineData("japanese", "narrow", "J")]
    [InlineData("roc", "long", "January")]
    [InlineData("roc", "short", "Jan")]
    [InlineData("roc", "narrow", "J")]
    public void ACalendarCountingGregorianMonthsWritesTheGregorianName(string calendar, string style, string expected)
    {
        Month(calendar, style).Should().Be(expected);
    }

    /// <summary>
    /// The same rule without a literal: whatever a locale writes for a Gregorian month, these three write for
    /// the same month, in every style and in a locale whose own names are not English.
    /// </summary>
    [Theory]
    [InlineData("buddhist")]
    [InlineData("japanese")]
    [InlineData("roc")]
    public void SuchACalendarAgreesWithGregoryOnEveryMonthStyle(string calendar)
    {
        foreach (var style in new[] { "long", "short", "narrow", "numeric", "2-digit" })
        {
            foreach (var locale in new[] { "en-US", "de-DE", "th-TH", "ja-JP" })
            {
                Month(calendar, style, locale).Should().Be(
                    Month("gregory", style, locale),
                    "{0} counts the Gregorian months, for {1} in {2}", calendar, style, locale);
            }
        }
    }

    /// <summary>
    /// A calendar counting months of its own is the other case, and writes its own CLDR names
    /// (sebastienros/jint#4204), as Node 24.19 does; CLDR's narrow names for these calendars are the numbers.
    /// </summary>
    [Theory]
    [InlineData("islamic-civil", "Rajab", "Raj.", "7")]
    [InlineData("islamic-tbla", "Rajab", "Raj.", "7")]
    [InlineData("islamic-umalqura", "Rajab", "Raj.", "7")]
    [InlineData("hebrew", "Shevat", "Shevat", "5")]
    [InlineData("persian", "Dey", "Dey", "10")]
    [InlineData("coptic", "Toba", "Toba", "5")]
    [InlineData("ethiopic", "Ter", "Ter", "5")]
    [InlineData("ethioaa", "Ter", "Ter", "5")]
    [InlineData("indian", "Pausa", "Pausa", "10")]
    [InlineData("chinese", "Twelfth Month", "Mo12", "12")]
    [InlineData("dangi", "Twelfth Month", "Mo12", "12")]
    public void ACalendarWithMonthsOfItsOwnWritesItsCldrNames(string calendar, string wide, string abbreviated, string narrow)
    {
        Month(calendar, "long").Should().Be(wide);
        Month(calendar, "short").Should().Be(abbreviated);
        Month(calendar, "narrow").Should().Be(narrow);
    }

    /// <summary>
    /// <see cref="ICldrProvider.GetMonthNames"/> takes the calendar for exactly this, and had no reachable
    /// effect through <c>Intl</c> at all: a host supplying Hebrew month names had nowhere for them to be
    /// written.
    /// </summary>
    [Theory]
    [InlineData("long", "Shevat")]
    [InlineData("short", "Sh")]
    [InlineData("narrow", "S")]
    public void AHostsMonthNamesForTheCalendarAreWritten(string style, string expected)
    {
        var engine = new Engine(options => options.Intl.CldrProvider = new HebrewMonths());

        MonthOn(engine, "hebrew", style, "en-US", January15).Should().Be(expected);
    }

    /// <summary>
    /// A thirteenth month is a month, and a host answering for a calendar that has one names it.
    /// </summary>
    [Fact]
    public void AThirteenthMonthHasAName()
    {
        var engine = new Engine(options => options.Intl.CldrProvider = new CopticMonths());

        MonthOn(engine, "coptic", "long", "en-US", September8).Should().Be("Nasie");
        MonthOn(engine, "coptic", "long", "en-US", January15).Should().Be("Toba");
    }

    /// <summary>The calendar the formatter resolved is the one the provider is asked about.</summary>
    [Fact]
    public void TheProviderIsAskedWithTheResolvedCalendar()
    {
        var provider = new RecordsWhatItWasAsked();
        var engine = new Engine(options => options.Intl.CldrProvider = provider);

        MonthOn(engine, "persian", "long", "en-US", January15);

        provider.Calendars.Should().Contain("persian");
    }

    /// <summary>
    /// <c>dateStyle</c> writes its month through the locale's own pattern rather than through the
    /// <c>month</c> option, and the two lanes have to agree: an <c>MMMM</c> run had no name left to write either.
    /// </summary>
    [Theory]
    [InlineData("full")]
    [InlineData("long")]
    [InlineData("medium")]
    public void ADateStylePatternWritesTheCalendarsMonthName(string dateStyle)
    {
        var value = _engine.Evaluate(
                $"new Intl.DateTimeFormat('en-US-u-ca-buddhist', {{ dateStyle: '{dateStyle}', timeZone: 'UTC' }}).format({January15})")
            .AsString();

        value.Should().Contain("Jan").And.Contain("2567");
    }

    /// <summary>
    /// A <c>dateStyle</c> resolves to a pattern whose <c>MMMM</c> run is written by the other lane, and a
    /// host's name for the calendar has to reach that one too.
    /// </summary>
    [Theory]
    [InlineData("full")]
    [InlineData("long")]
    public void APatternsTextualMonthTakesAHostsNameForTheCalendar(string dateStyle)
    {
        var engine = new Engine(options => options.Intl.CldrProvider = new HebrewMonths());

        engine.Evaluate(
                $"new Intl.DateTimeFormat('en-US-u-ca-hebrew', {{ dateStyle: '{dateStyle}', timeZone: 'UTC' }}).format({January15})")
            .AsString().Should().Contain("Shevat");
    }

    /// <summary><c>format</c> is the concatenation of the parts <c>formatToParts</c> walks, name included.</summary>
    [Fact]
    public void FormatAndFormatToPartsWriteTheSameName()
    {
        var engine = new Engine(options => options.Intl.CldrProvider = new HebrewMonths());

        var script = $$"""
            (function () {
                var f = new Intl.DateTimeFormat('en-US-u-ca-hebrew', { year: 'numeric', month: 'long', day: 'numeric', timeZone: 'UTC' });
                var parts = f.formatToParts({{January15}}).map(function (p) { return p.value; }).join('');
                return [f.format({{January15}}), parts].join('~');
            })()
            """;

        var pieces = engine.Evaluate(script).AsString().Split('~');
        pieces[0].Should().Contain("Shevat");
        pieces[1].Should().Be(pieces[0]);
    }

    /// <summary>The numeric styles are untouched: they were never the defect.</summary>
    [Theory]
    [InlineData("buddhist", "numeric", "1")]
    [InlineData("buddhist", "2-digit", "01")]
    [InlineData("hebrew", "numeric", "5")]
    [InlineData("hebrew", "2-digit", "05")]
    [InlineData("coptic", "numeric", "5")]
    [InlineData("coptic", "2-digit", "05")]
    public void ANumericMonthStaysANumber(string calendar, string style, string expected)
    {
        Month(calendar, style).Should().Be(expected);
    }

    /// <summary>
    /// The shipped provider reads month names out of <see cref="System.Globalization.CultureInfo"/>, and those
    /// are the Gregorian ones. Answering with them for <c>hebrew</c> would be a wrong name rather than no name,
    /// and a host subclass delegating to <c>base</c> would inherit the lie.
    /// </summary>
    [Theory]
    [InlineData("gregory")]
    [InlineData("iso8601")]
    [InlineData("buddhist")]
    [InlineData("japanese")]
    [InlineData("roc")]
    [InlineData((string?) null)]
    public void TheShippedProviderAnswersForTheCalendarsItsNamesAreFor(string? calendar)
    {
        DefaultCldrProvider.Instance.GetMonthNames("en-US", "long", calendar).Should().HaveCount(12);
    }

    [Theory]
    [InlineData("hebrew")]
    [InlineData("persian")]
    [InlineData("islamic-civil")]
    [InlineData("coptic")]
    [InlineData("chinese")]
    [InlineData("mayan")]
    public void TheShippedProviderHasNoNamesForACalendarCountingItsOwnMonths(string calendar)
    {
        DefaultCldrProvider.Instance.GetMonthNames("en-US", "long", calendar).Should().BeNull();
    }
}

/// <summary>A host with thirteen Hebrew month names of its own, and no other datum.</summary>
file sealed class HebrewMonths : DefaultCldrProvider
{
    private static readonly string[] Wide =
    [
        "Tishri", "Heshvan", "Kislev", "Tevet", "Shevat", "Adar I", "Adar II",
        "Nisan", "Iyar", "Sivan", "Tammuz", "Av", "Elul"
    ];

    public override string[]? GetMonthNames(string locale, string style, string? calendar)
    {
        if (!string.Equals(calendar, "hebrew", StringComparison.Ordinal))
        {
            return base.GetMonthNames(locale, style, calendar);
        }

        return style switch
        {
            "long" => Wide,
            "short" => Abbreviate(2),
            "narrow" => Abbreviate(1),
            _ => null
        };
    }

    private static string[] Abbreviate(int length)
    {
        var result = new string[Wide.Length];
        for (var i = 0; i < Wide.Length; i++)
        {
            result[i] = Wide[i].Substring(0, Math.Min(length, Wide[i].Length));
        }

        return result;
    }
}

/// <summary>A host answering for the thirteen months of the Coptic year.</summary>
file sealed class CopticMonths : DefaultCldrProvider
{
    private static readonly string[] Wide =
    [
        "Tout", "Baba", "Hator", "Kiahk", "Toba", "Amshir", "Baramhat",
        "Baramouda", "Bashans", "Paona", "Epep", "Mesra", "Nasie"
    ];

    public override string[]? GetMonthNames(string locale, string style, string? calendar)
        => string.Equals(calendar, "coptic", StringComparison.Ordinal) && string.Equals(style, "long", StringComparison.Ordinal)
            ? Wide
            : base.GetMonthNames(locale, style, calendar);
}

/// <summary>A host that adds nothing and remembers what it was asked.</summary>
file sealed class RecordsWhatItWasAsked : DefaultCldrProvider
{
    public List<string> Calendars { get; } = [];

    public override string[]? GetMonthNames(string locale, string style, string? calendar)
    {
        Calendars.Add(calendar ?? "<null>");
        return base.GetMonthNames(locale, style, calendar);
    }
}
