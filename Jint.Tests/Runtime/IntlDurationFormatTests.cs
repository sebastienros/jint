namespace Jint.Tests.Runtime;

/// <summary>
/// <c>Intl.DurationFormat</c> resolves a numbering system and reports it from <c>resolvedOptions()</c>.
/// https://tc39.es/ecma402/#sec-partitiondurationformatpattern step 4.h.iii.1, and the three numeric-style
/// operations it delegates to, put that system into every <c>NumberFormat</c> the partition constructs — so
/// the digits are the system's, in both lanes and in every style.
/// </summary>
public class IntlDurationFormatTests
{
    private readonly Engine _engine = EveryLanguage.NewEngine();

    [Fact]
    public void TheResolvedNumberingSystemIsTheOneFormatWritesIn()
    {
        _engine.Evaluate("new Intl.DurationFormat('en', { numberingSystem: 'arab' }).resolvedOptions().numberingSystem")
            .AsString().Should().Be("arab");
        _engine.Evaluate("new Intl.DurationFormat('en', { numberingSystem: 'arab' }).format({ hours: 12, minutes: 30 })")
            .AsString().Should().Be("١٢ hr, ٣٠ min");
    }

    /// <summary>
    /// The digits come from the system and the unit names do not: a unit name is not a number, and
    /// PartitionDurationFormatPattern only ever hands a value to a NumberFormat.
    /// </summary>
    [Fact]
    public void OnlyTheNumbersAreTransliterated()
    {
        var parts = _engine.Evaluate(
            """
            JSON.stringify(new Intl.DurationFormat('en', { numberingSystem: 'arab' })
                .formatToParts({ hours: 12, minutes: 30 }))
            """).AsString();

        parts.Should().Be(
            """
            [{"type":"integer","value":"١٢","unit":"hour"},{"type":"literal","value":" ","unit":"hour"},{"type":"unit","value":"hr","unit":"hour"},{"type":"literal","value":", "},{"type":"integer","value":"٣٠","unit":"minute"},{"type":"literal","value":" ","unit":"minute"},{"type":"unit","value":"min","unit":"minute"}]
            """);
    }

    /// <summary>
    /// The numeric styles construct their own NumberFormats — FormatNumericHours, FormatNumericMinutes and
    /// FormatNumericSeconds — and each is handed the same <c>[[NumberingSystem]]</c>. The fractional second
    /// separator is the system's too.
    /// </summary>
    [Fact]
    public void TheNumericStylesWriteTheSameDigits()
    {
        _engine.Evaluate("new Intl.DurationFormat('en', { numberingSystem: 'arab', style: 'digital' }).format({ hours: 1, minutes: 2, seconds: 3 })")
            .AsString().Should().Be("١:٠٢:٠٣");

        _engine.Evaluate(
            """
            new Intl.DurationFormat('en', { numberingSystem: 'arab', style: 'digital', fractionalDigits: 3 })
                .format({ hours: 1, minutes: 2, seconds: 3, milliseconds: 456 })
            """).AsString().Should().Be("١:٠٢:٠٣٫٤٥٦");
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-Intl.DurationFormat.prototype.format steps 4-7 define <c>format</c> as
    /// the concatenation of the very partition <c>formatToParts</c> returns, so the two can never disagree.
    /// </summary>
    [Theory]
    [InlineData("{ hours: 12, minutes: 30 }", "style: 'short'")]
    [InlineData("{ years: 1234, months: 2 }", "style: 'long'")]
    [InlineData("{ hours: 1, minutes: 2, seconds: 3 }", "style: 'digital'")]
    [InlineData("{ days: 3, hours: 4 }", "style: 'narrow'")]
    [InlineData("{ hours: -1, minutes: -30 }", "style: 'digital'")]
    [InlineData("{ hours: -1, minutes: -30 }", "style: 'long'")]
    [InlineData("{ seconds: 3, milliseconds: 456 }", "style: 'digital'")]
    [InlineData("{ weeks: 2, days: 1, hours: 5, minutes: 6, seconds: 7 }", "style: 'short'")]
    [InlineData("{ days: 1, hours: 2, minutes: 3, seconds: 4 }", "hours: 'numeric'")]
    [InlineData("{ hours: -2, minutes: -3, seconds: -4 }", "minutes: '2-digit'")]
    [InlineData("{ minutes: 3, seconds: 4, nanoseconds: 5 }", "seconds: 'numeric'")]
    [InlineData("{ seconds: 5, milliseconds: 6 }", "milliseconds: 'numeric'")]
    [InlineData("{ milliseconds: -5, microseconds: -6 }", "microseconds: 'numeric', style: 'long'")]
    [InlineData("{ microseconds: 5, nanoseconds: 6 }", "nanoseconds: 'numeric', style: 'narrow'")]
    [InlineData("{ seconds: 5, milliseconds: 6 }", "milliseconds: 'numeric', fractionalDigits: 2")]
    [InlineData("{ nanoseconds: 1e20 }", "style: 'long'")]
    [InlineData("{ hours: 0 }", "style: 'short'")]
    public void PartsConcatenateToFormat(string duration, string options)
    {
        foreach (var locale in new[] { "en", "es", "ja", "he" })
        {
            foreach (var numberingSystem in new[] { "latn", "arab", "beng", "deva" })
            {
                var both = FormatBothWays(locale, $"{{ numberingSystem: '{numberingSystem}', {options} }}", duration).Split('|');

                both[1].Should().Be(both[0], $"{locale}/{numberingSystem}/{options}/{duration}");
            }
        }
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-formatnumericunits writes the units of a numeric style as one element of the list, and
    /// writes the minutes between hours and seconds even when they are zero and "auto".
    /// </summary>
    [Theory]
    [InlineData("{ hours: 'numeric' }", "{ hours: 1, minutes: 2, seconds: 3 }", "1:02:03")]
    [InlineData("{ hours: '2-digit' }", "{ hours: 1, minutes: 2, seconds: 3 }", "01:02:03")]
    [InlineData("{ hours: 'numeric', minutes: 'numeric', seconds: 'numeric' }", "{ hours: 1, minutes: 2, seconds: 3 }", "1:02:03")]
    [InlineData("{ hours: 'numeric', style: 'narrow' }", "{ years: 1, hours: 1 }", "1y 1:00:00")]
    [InlineData("{ hours: 'numeric', minutesDisplay: 'auto', secondsDisplay: 'auto' }", "{ hours: 1, seconds: 3 }", "1:00:03")]
    [InlineData("{ hours: 'numeric', minutesDisplay: 'auto', secondsDisplay: 'auto' }", "{ hours: 1 }", "1")]
    [InlineData("{ style: 'digital', secondsDisplay: 'auto' }", "{ hours: 1 }", "1:00")]
    [InlineData("{ minutes: 'numeric' }", "{ hours: -1, minutes: -2, seconds: -3 }", "-1 hr, 2:03")]
    [InlineData("{ seconds: 'numeric' }", "{ minutes: 2, seconds: 3, milliseconds: 4 }", "2 min, 3.004")]
    [InlineData("{ seconds: '2-digit' }", "{ seconds: 3 }", "03")]
    [InlineData("{ style: 'digital' }", "{ minutes: -1 }", "-0:01:00")]
    public void TheNumericUnitsAreOneElement(string options, string duration, string expected)
    {
        FormatBothWays("en", options, duration).Should().Be($"{expected}|{expected}");
    }

    [Fact]
    public void FormatToPartsReportsTheUnitOfEachNumericPart()
    {
        PartsOf("{ hours: 'numeric' }", "{ days: 1, hours: -0, minutes: 2, seconds: 3, milliseconds: 400 }").Should().Be(
            "integer:1:day|literal: :day|unit:day:day|literal:, :undefined|integer:0:hour|literal:::undefined|integer:02:minute|"
            + "literal:::undefined|integer:03:second|decimal:.:second|fraction:4:second");
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-nextunitfractional: a numeric sub-second unit is the fraction of the unit above it, the
    /// seconds included, and https://tc39.es/ecma402/#sec-partitiondurationformatpattern truncates it at
    /// <c>fractionalDigits</c>.
    /// </summary>
    [Theory]
    [InlineData("{ milliseconds: 'numeric' }", "{ seconds: 5, milliseconds: 6 }", "5.006 sec")]
    [InlineData("{ milliseconds: 'numeric' }", "{ milliseconds: 6 }", "0.006 sec")]
    [InlineData("{ milliseconds: 'numeric' }", "{ milliseconds: -500 }", "-0.5 sec")]
    [InlineData("{ milliseconds: 'numeric' }", "{ seconds: 5 }", "5 sec")]
    [InlineData("{ milliseconds: 'numeric' }", "{ minutes: 5 }", "5 min")]
    [InlineData("{ milliseconds: 'numeric', style: 'long' }", "{ seconds: 1, milliseconds: 500 }", "1.5 seconds")]
    [InlineData("{ microseconds: 'numeric' }", "{ milliseconds: 5, microseconds: 6 }", "5.006 ms")]
    [InlineData("{ nanoseconds: 'numeric' }", "{ milliseconds: 3, microseconds: 5, nanoseconds: 6 }", "3 ms, 5.006 \u03bcs")]
    [InlineData("{ milliseconds: 'numeric', fractionalDigits: 2 }", "{ seconds: 5, milliseconds: 6 }", "5.00 sec")]
    [InlineData("{ milliseconds: 'numeric', fractionalDigits: 2 }", "{ seconds: 5, milliseconds: 999 }", "5.99 sec")]
    [InlineData("{ milliseconds: 'numeric', fractionalDigits: 0 }", "{ milliseconds: -500 }", "-0 sec")]
    [InlineData("{ milliseconds: 'numeric', fractionalDigits: 0, style: 'long' }", "{ seconds: 1, milliseconds: 500 }", "1 second")]
    [InlineData("{ style: 'digital', fractionalDigits: 3 }", "{ seconds: 1, microseconds: 999999 }", "0:00:01.999")]
    public void AFractionalUnitIsFoldedIntoTheUnitAboveIt(string options, string duration, string expected)
    {
        FormatBothWays("en", options, duration).Should().Be($"{expected}|{expected}");
    }

    [Fact]
    public void FormatToPartsReportsTheFractionWithTheUnitItIsFoldedInto()
    {
        PartsOf("{ milliseconds: 'numeric' }", "{ seconds: 5, milliseconds: 6 }").Should().Be(
            "integer:5:second|decimal:.:second|fraction:006:second|literal: :second|unit:sec:second");
    }

    /// <summary>
    /// The values are exact: neither a cast to <c>long</c> nor a sum of doubles holds the digits of the longest durations.
    /// </summary>
    [Theory]
    [InlineData("{ style: 'long' }", "{ nanoseconds: 1e20 }", "100,000,000,000,000,000,000 nanoseconds")]
    [InlineData("{ style: 'long' }", "{ nanoseconds: 9007199254740991e9 }", "9,007,199,254,740,991,000,000,000 nanoseconds")]
    [InlineData("{ style: 'digital' }", "{ nanoseconds: 1e20 }", "0:00:100000000000")]
    [InlineData("{ style: 'digital' }", "{ seconds: 9007199254740990, nanoseconds: 999999999 }", "0:00:9007199254740990.999999999")]
    [InlineData("{ milliseconds: 'numeric' }", "{ seconds: 9007199254740990, nanoseconds: 999999999 }", "9,007,199,254,740,990.999999999 sec")]
    [InlineData("{ milliseconds: 'numeric', fractionalDigits: 8 }", "{ seconds: 9007199254740990, nanoseconds: 999999999 }", "9,007,199,254,740,990.99999999 sec")]
    public void ALongDurationKeepsEveryDigit(string options, string duration, string expected)
    {
        FormatBothWays("en", options, duration).Should().Be($"{expected}|{expected}");
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-listformatparts joins the units with an <c>Intl.ListFormat</c> of type "unit", so the
    /// last separator is the locale's word for it where it has one.
    /// </summary>
    [Theory]
    [InlineData("es", "long")]
    [InlineData("de", "short")]
    [InlineData("ja", "long")]
    [InlineData("ar-EG", "narrow")]
    public void TheUnitsAreJoinedAsTheLocalesListFormatDoes(string locale, string style)
    {
        var expected = _engine.Evaluate(
            $$"""
            new Intl.ListFormat('{{locale}}', { type: 'unit', style: '{{style}}' }).format([['year', 1], ['month', 2], ['day', 3]].map(function (u) {
                return new Intl.NumberFormat('{{locale}}', { style: 'unit', unit: u[0], unitDisplay: '{{style}}' }).format(u[1]);
            }))
            """).AsString();

        FormatBothWays(locale, $"{{ style: '{style}' }}", "{ years: 1, months: 2, days: 3 }").Should().Be($"{expected}|{expected}");
    }

    /// <summary>The units have the locale's names, each agreeing with its number.</summary>
    [Theory]
    [InlineData("de", "{ style: 'long' }", "{ years: 1, months: 2, days: 3 }", "1 Jahr, 2 Monate und 3 Tage")]
    [InlineData("en", "{ style: 'short' }", "{ months: 2, weeks: 3 }", "2 mths, 3 wks")]
    [InlineData("en", "{ milliseconds: 'numeric', style: 'long', fractionalDigits: 1 }", "{ seconds: 1 }", "1.0 seconds")]
    [InlineData("pl", "{ style: 'long' }", "{ hours: 5, minutes: 2, seconds: 1 }", "5 godzin, 2 minuty i 1 sekunda")]
    public void TheUnitsHaveTheLocalesNames(string locale, string options, string duration, string expected)
    {
        FormatBothWays(locale, options, duration).Should().Be($"{expected}|{expected}");
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-formatnumericunits writes the locale's separators between the numeric units: CLDR's
    /// <c>timeSeparator</c> for the numbering system, as ICU looks it up. The values are Node 26's.
    /// </summary>
    [Theory]
    [InlineData("da", "1.02.03")]
    [InlineData("fi", "1.02.03")]
    [InlineData("en-FI", "1.02.03")]
    [InlineData("sv-FI", "1.02.03")]
    [InlineData("sv", "1:02:03")]
    [InlineData("de", "1:02:03")]
    [InlineData("da-u-nu-beng", "\u09e7.\u09e6\u09e8.\u09e6\u09e9")]
    [InlineData("en-u-nu-arabext", "\u06f1\u066b\u06f0\u06f2\u066b\u06f0\u06f3")]
    [InlineData("fr-u-nu-arabext", "\u06f1\u066b\u06f0\u06f2\u066b\u06f0\u06f3")]
    [InlineData("ur-IN", "\u06f1:\u06f0\u06f2:\u06f0\u06f3")]
    [InlineData("fa", "\u06f1:\u06f0\u06f2:\u06f0\u06f3")]
    public void ADigitalDurationHasTheLocalesSeparator(string locale, string expected)
    {
        FormatBothWays(locale, "{ style: 'digital' }", "{ hours: 1, minutes: 2, seconds: 3 }").Should().Be($"{expected}|{expected}");
    }

    [Fact]
    public void ADurationThatDisplaysNothingIsEmpty()
    {
        _engine.Evaluate("new Intl.DurationFormat('en').format({ hours: 0 })").AsString().Should().BeEmpty();
        _engine.Evaluate("new Intl.DurationFormat('en').formatToParts({ hours: 0 }).length").AsNumber().Should().Be(0);
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-Intl.DurationFormat.prototype.formatToParts creates own properties of the parts, so a
    /// setter a script put on <c>Object.prototype</c> is never called.
    /// </summary>
    [Fact]
    public void ThePartsAreCreatedWithoutReachingThePrototype()
    {
        _engine.Execute("['type', 'value', 'unit'].forEach(function (n) { Object.defineProperty(Object.prototype, n, { __proto__: null, set: function () { throw new Error(n); } }); })");

        PartsOf("{ hours: 'numeric' }", "{ hours: 1 }").Should().Be(
            "integer:1:hour|literal:::undefined|integer:00:minute|literal:::undefined|integer:00:second");
    }

    /// <summary>
    /// The last step of https://tc39.es/ecma402/#sec-getdurationunitoptions: minutes and seconds after a numeric unit have
    /// two digits, whichever numeric style was asked for.
    /// </summary>
    [Fact]
    public void MinutesAndSecondsAfterANumericUnitAreTwoDigit()
    {
        _engine.Evaluate(
            """
            var o = new Intl.DurationFormat('en', { hours: 'numeric', minutes: 'numeric', seconds: 'numeric' }).resolvedOptions();
            var p = new Intl.DurationFormat('en', { minutes: 'numeric', seconds: 'numeric' }).resolvedOptions();
            [o.hours, o.minutes, o.seconds, o.milliseconds, p.minutes, p.seconds].join()
            """).AsString().Should().Be("numeric,2-digit,2-digit,numeric,numeric,2-digit");
    }

    /// <summary>The Latin default writes what it always wrote, and pays nothing to find that out.</summary>
    [Fact]
    public void TheLatinDefaultIsUnchanged()
    {
        _engine.Evaluate("new Intl.DurationFormat('en').format({ hours: 12, minutes: 30 })")
            .AsString().Should().Be("12 hr, 30 min");
        _engine.Evaluate("new Intl.DurationFormat('en', { numberingSystem: 'latn' }).format({ hours: 12, minutes: 30 })")
            .AsString().Should().Be("12 hr, 30 min");
        _engine.Evaluate("new Intl.DurationFormat('en', { style: 'digital' }).format({ hours: 1, minutes: 2, seconds: 3 })")
            .AsString().Should().Be("1:02:03");
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-getdurationunitoptions steps 2-3: digital's hours, minutes and seconds, a
    /// unit whose own style option is given, and the minutes and seconds after a numeric unit are displayed
    /// even when zero. Everything else defaults to "auto".
    /// </summary>
    [Theory]
    [InlineData("{ style: 'digital' }", "{ seconds: 1 }", "0:00:01")]
    [InlineData("{ style: 'digital' }", "{ minutes: 1 }", "0:01:00")]
    [InlineData("{ style: 'digital' }", "{ days: 1 }", "1 day, 0:00:00")]
    [InlineData("{ style: 'digital' }", "{ seconds: -1 }", "-0:00:01")]
    [InlineData("{ style: 'digital' }", "{ seconds: 3, milliseconds: 456 }", "0:00:03.456")]
    [InlineData("{ style: 'digital', hoursDisplay: 'auto' }", "{ seconds: 1 }", "00:01")]
    [InlineData("{ hours: 'numeric' }", "{ hours: 1 }", "1:00:00")]
    [InlineData("{ hours: 'numeric' }", "{ seconds: 1 }", "0:00:01")]
    [InlineData("{ hours: 'long' }", "{ minutes: 1 }", "0 hours, 1 min")]
    [InlineData("{ years: 'long' }", "{ days: 1 }", "0 years, 1 day")]
    [InlineData("{ minutes: 'numeric' }", "{ hours: 1 }", "1 hr, 0:00")]
    [InlineData("{}", "{ hours: 1 }", "1 hr")]
    public void UnitsAreDisplayedByDefaultWhereTheSpecSaysAlways(string options, string duration, string expected)
    {
        _engine.Evaluate($"new Intl.DurationFormat('en', {options}).format({duration})")
            .AsString().Should().Be(expected);
    }

    [Fact]
    public void ResolvedOptionsReportTheDisplayDefaults()
    {
        _engine.Evaluate(
            """
            var o = new Intl.DurationFormat('en', { style: 'digital' }).resolvedOptions();
            [o.daysDisplay, o.hoursDisplay, o.minutesDisplay, o.secondsDisplay, o.millisecondsDisplay].join()
            """).AsString().Should().Be("auto,always,always,always,auto");

        _engine.Evaluate(
            """
            var o = new Intl.DurationFormat('en', { years: 'long', seconds: 'numeric' }).resolvedOptions();
            [o.yearsDisplay, o.monthsDisplay, o.hoursDisplay, o.secondsDisplay, o.millisecondsDisplay].join()
            """).AsString().Should().Be("always,auto,auto,always,auto");
    }

    /// <summary>
    /// A numeric sub-second unit is "fractional" (GetDurationUnitOptions step 4), and ValidateDurationUnitStyle
    /// step 1 rejects a fractional unit that is asked to be displayed on its own.
    /// </summary>
    [Theory]
    [InlineData("{ milliseconds: 'numeric', millisecondsDisplay: 'always' }")]
    [InlineData("{ style: 'digital', millisecondsDisplay: 'always' }")]
    [InlineData("{ seconds: 'numeric', nanosecondsDisplay: 'always' }")]
    public void AFractionalUnitCannotBeDisplayedAlways(string options)
    {
        _engine.Evaluate(
            $$"""
            (function () {
                try { new Intl.DurationFormat('en', {{options}}); return 'no error'; }
                catch (e) { return e.name; }
            })()
            """).AsString().Should().Be("RangeError");
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-partitiondurationformatpattern formats a unit that is not numeric with a NumberFormat
    /// that keeps its default grouping, so the number is written as <c>Intl.NumberFormat</c> writes it, in both lanes.
    /// </summary>
    [Theory]
    [InlineData("en", "{ style: 'long' }", "{ days: 1234567 }", "1,234,567 days")]
    [InlineData("en", "{}", "{ hours: 12345 }", "12,345 hr")]
    [InlineData("en", "{ style: 'narrow' }", "{ hours: 12345 }", "12,345h")]
    [InlineData("en", "{ style: 'long' }", "{ days: -1234567 }", "-1,234,567 days")]
    [InlineData("en", "{ style: 'long' }", "{ days: 999, milliseconds: 1000 }", "999 days, 1,000 milliseconds")]
    [InlineData("en-IN", "{ style: 'long' }", "{ days: 1234567 }", "12,34,567 days")]
    [InlineData("en", "{ style: 'long', numberingSystem: 'arab' }", "{ days: 12345 }", "\u0661\u0662\u066c\u0663\u0664\u0665 days")]
    public void AUnitWithANameGroupsItsDigits(string locale, string options, string duration, string expected)
    {
        FormatBothWays(locale, options, duration).Should().Be($"{expected}|{expected}");
    }

    /// <summary>
    /// A locale whose "auto" grouping needs two digits before the first separator gets that rule from
    /// <c>Intl.NumberFormat</c>, in every style.
    /// </summary>
    [Theory]
    [InlineData("pl", "{ style: 'long' }", 1234)]
    [InlineData("pl", "{ style: 'long' }", 12345)]
    [InlineData("pl", "{ style: 'digital' }", 1234)]
    [InlineData("pl", "{ style: 'digital' }", 12345)]
    [InlineData("es", "{ style: 'long' }", 1234)]
    [InlineData("es", "{ style: 'digital' }", 1234)]
    [InlineData("es-MX", "{ style: 'long' }", 1234)]
    [InlineData("pt-PT", "{ style: 'digital' }", 1234)]
    public void FourDigitsAreGroupedAsTheLocalesNumberFormatDoes(string locale, string options, int days)
    {
        var number = _engine.Evaluate($"new Intl.NumberFormat('{locale}').format({days})").AsString();

        var both = FormatBothWays(locale, options, $"{{ days: {days} }}").Split('|');

        both[0].Should().StartWith(number + " ");
        both[1].Should().Be(both[0]);
    }

    /// <summary>The number a unit shares with the fractional unit after it is grouped before its decimal separator only.</summary>
    [Theory]
    [InlineData("en", "{ microseconds: 'numeric' }", "{ milliseconds: 12345, microseconds: 678, nanoseconds: 901 }", "12,345.678901 ms")]
    [InlineData("en", "{ nanoseconds: 'numeric' }", "{ microseconds: 12345, nanoseconds: 6 }", "12,345.006 \u03bcs")]
    [InlineData("de", "{ microseconds: 'numeric' }", "{ milliseconds: 12345, microseconds: 6 }", "12.345,006 ")]
    [InlineData("en", "{ microseconds: 'numeric' }", "{ milliseconds: 12345 }", "12,345 ms")]
    public void AUnitWithAFractionGroupsItsIntegerDigits(string locale, string options, string duration, string expected)
    {
        var both = FormatBothWays(locale, options, duration).Split('|');

        both[0].Should().StartWith(expected);
        both[1].Should().Be(both[0]);
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-formatnumerichours, https://tc39.es/ecma402/#sec-formatnumericminutes and
    /// https://tc39.es/ecma402/#sec-formatnumericseconds turn grouping off.
    /// </summary>
    [Theory]
    [InlineData("{ style: 'digital' }", "{ hours: 12345 }", "12345:00:00")]
    [InlineData("{ hours: 'numeric' }", "{ hours: 12345 }", "12345:00:00")]
    [InlineData("{ minutes: 'numeric' }", "{ minutes: 12345 }", "12345:00")]
    [InlineData("{ seconds: 'numeric' }", "{ seconds: 12345, milliseconds: 500 }", "12345.5")]
    public void ANumericUnitIsNotGrouped(string options, string duration, string expected)
    {
        FormatBothWays("en", options, duration).Should().Be($"{expected}|{expected}");
    }

    /// <summary>The separators are parts of their own, with the unit of the number they belong to.</summary>
    [Fact]
    public void FormatToPartsReportsTheGroupSeparators()
    {
        PartsOf("{ style: 'long' }", "{ days: 1234567 }").Should().Be(
            "integer:1:day|group:,:day|integer:234:day|group:,:day|integer:567:day|literal: :day|unit:days:day");
    }

    private string PartsOf(string options, string duration) => _engine.Evaluate(
        $$"""
        new Intl.DurationFormat('en', {{options}}).formatToParts({{duration}})
            .map(function (p) { return p.type + ':' + p.value + ':' + p.unit; }).join('|')
        """).AsString();

    private string FormatBothWays(string locale, string options, string duration) => _engine.Evaluate(
        $$"""
        (function () {
            var df = new Intl.DurationFormat('{{locale}}', {{options}});
            var d = {{duration}};
            return df.format(d) + '|' + df.formatToParts(d).map(function (p) { return p.value; }).join('');
        })()
        """).AsString();
}
