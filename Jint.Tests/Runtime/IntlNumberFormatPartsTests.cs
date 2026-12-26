#nullable enable

using Jint.Native.Intl;

namespace Jint.Tests.Runtime;

/// <summary>
/// <c>Intl.NumberFormat</c>'s two lanes are one algorithm.
/// https://tc39.es/ecma402/#sec-formatnumber defines <c>format</c> as the concatenation of exactly the
/// parts https://tc39.es/ecma402/#sec-formatnumbertoparts returns, both of them
/// https://tc39.es/ecma402/#sec-partitionnumberpattern, so the digits, the separators and the pattern text
/// are the same characters read two ways — including when <c>[[NumberingSystem]]</c> is not Latin.
/// </summary>
/// <remarks>
/// <see cref="PartsConcatenateToFormat"/> and <see cref="RangePartsConcatenateToFormatRange"/> assert the
/// join outright, in every numbering system and in <c>latn</c> alike; the relative-time grid compares each
/// numbering system against <c>latn</c> instead, which pins the narrower claim that <b>asking for a
/// numbering system introduces no disagreement</b> and skips a combination whose Latin lanes already differ
/// rather than silently blessing it.
/// </remarks>
public class IntlNumberFormatPartsTests
{
    private readonly Engine _engine = EveryLanguage.NewEngine();

    private static readonly string[] NumberingSystems =
    [
        "arab", "arabext", "beng", "deva", "thai", "hanidec", "fullwide",
        // ten digits outside the BMP, so a surrogate pair has to survive the rewrite
        "mathbold"
    ];

    // en-IN groups its digits 3, then 2 — 12,34,567 — which no lane may assume away
    private static readonly string[] Locales = ["en", "en-US", "de-DE", "fr-FR", "pt-PT", "ar-EG", "ja-JP", "en-IN"];

    private static readonly string[] OptionSets =
    [
        "{}",
        "{ minimumFractionDigits: 2 }",
        "{ useGrouping: false }",
        "{ signDisplay: 'always' }",
        "{ style: 'percent' }",
        "{ style: 'currency', currency: 'USD' }",
        "{ style: 'currency', currency: 'EUR', currencyDisplay: 'name' }",
        // an explicit fraction-digit count on a currency, which is the pair of digit counts
        // https://tc39.es/ecma402/#sec-torawfixed rounds at and trims to
        "{ style: 'currency', currency: 'USD', maximumFractionDigits: 0 }",
        "{ style: 'currency', currency: 'USD', minimumFractionDigits: 1 }",
        "{ style: 'currency', currency: 'EUR', minimumFractionDigits: 3, maximumFractionDigits: 4 }",
        "{ style: 'unit', unit: 'meter' }",
        "{ style: 'unit', unit: 'kilometer-per-hour', unitDisplay: 'long' }",
        // a percent with a fraction-digit count, which ToRawFixed trims rather than pads, and with each
        // of the options .NET's "P" specifier does not read at all
        "{ style: 'percent', maximumFractionDigits: 1 }",
        "{ style: 'percent', minimumFractionDigits: 3, maximumFractionDigits: 4 }",
        "{ style: 'percent', signDisplay: 'always' }",
        "{ style: 'percent', useGrouping: false }",
        "{ style: 'percent', minimumIntegerDigits: 3 }",
        "{ style: 'currency', currency: 'USD', currencySign: 'accounting' }",
        // the significant-digit options, which ToRawPrecision applies whatever the style writes around them
        "{ maximumSignificantDigits: 2 }",
        "{ minimumSignificantDigits: 3 }",
        "{ minimumSignificantDigits: 2, maximumSignificantDigits: 4 }",
        "{ style: 'currency', currency: 'USD', maximumSignificantDigits: 2 }",
        "{ style: 'currency', currency: 'USD', minimumSignificantDigits: 3 }",
        "{ style: 'percent', maximumSignificantDigits: 2 }",
        "{ style: 'unit', unit: 'meter', maximumSignificantDigits: 2 }",
        "{ roundingPriority: 'morePrecision', maximumSignificantDigits: 2, maximumFractionDigits: 3 }",
        "{ roundingPriority: 'lessPrecision', maximumSignificantDigits: 2, maximumFractionDigits: 3 }",
        "{ notation: 'scientific' }",
        "{ notation: 'engineering' }",
        "{ notation: 'compact' }",
        "{ notation: 'compact', compactDisplay: 'long' }",
        // https://tc39.es/ecma402/#sec-partitionnumberpattern scales the value by
        // https://tc39.es/ecma402/#sec-computeexponent and then runs FormatNumericToString over the
        // mantissa, so a digit option applies to a notation's number exactly as it applies to any other
        "{ notation: 'scientific', maximumSignificantDigits: 2 }",
        "{ notation: 'engineering', minimumSignificantDigits: 4 }",
        "{ notation: 'compact', maximumSignificantDigits: 4 }",
        "{ notation: 'compact', compactDisplay: 'long', minimumSignificantDigits: 3 }",
        "{ notation: 'compact', maximumFractionDigits: 2 }",
        "{ notation: 'scientific', signDisplay: 'exceptZero' }",
        "{ notation: 'compact', style: 'currency', currency: 'USD' }",
        "{ notation: 'scientific', style: 'currency', currency: 'USD', currencySign: 'accounting' }",
        "{ notation: 'compact', style: 'percent' }",
        "{ notation: 'engineering', style: 'percent' }",
        "{ notation: 'compact', style: 'unit', unit: 'meter' }"
    ];

    private const string Values =
        "[0, 1, -1, 0.5, 1234.5, -1234.5, 1234567.891, 12345678901234, NaN, Infinity, -Infinity, "
        // values ToIntlMathematicalValue reads exactly, which no double holds: a BigInt, an integer
        // string past 2^53, and a decimal string with more significant digits than a double carries
        + "987654321987654321n, -987654321987654321n, '987654321987654321', '1.00000000000000012', "
        // whole doubles past 2^63, where a cast to long saturates rather than answers, and one past
        // 10^15, where a .NET custom format string stops writing the digits Number::toString kept
        + "1e21, 1e25, 12345678901234567890, 1e300]";

    /// <summary>
    /// The defect: <c>format</c> transliterated and <c>formatToParts</c> did not, so
    /// <c>new Intl.NumberFormat('en', { numberingSystem: 'arab' })</c> wrote <c>"١,٢٣٤٫٥"</c> from one lane
    /// and <c>"1,234.5"</c> from the other. The grid asserts the join outright, so it also stands over the
    /// four disagreements that had nothing to do with digits — a unit pattern's prefix, a currency's sign,
    /// scientific notation of zero, and a non-finite value's style — and over the four the digit lanes
    /// added: fifteen significant digits under the decimal style, a saturated <c>long</c> under compact, a
    /// significant-digit option under a notation, and a notation's sign display.
    /// <para>
    /// <c>format</c> is now the concatenation itself rather than a second assembly of the same characters,
    /// so what the grid asserts is that this one assembly reaches every combination in it without throwing
    /// or dropping a part. The exact strings the four defects produced are asserted separately, below.
    /// </para>
    /// </summary>
    [Fact]
    public void PartsConcatenateToFormat()
    {
        AssertNoMismatch(
            $$"""
            (function () {
                var bad = [];
                var locales = {{JsArrayOf(Locales)}};
                var systems = {{JsArrayOf(NumberingSystems)}};
                var optionSets = [{{string.Join(", ", OptionSets)}}];
                var values = {{Values}};
                function join(parts) { return parts.map(function (p) { return p.value; }).join(''); }
                function check(nf, system, locale, o, value) {
                    var joined = join(nf.formatToParts(value));
                    var formatted = nf.format(value);
                    if (joined !== formatted) {
                        bad.push(locale + '/' + system + '/' + o + '/' + value
                            + ': format=' + formatted + ' parts=' + joined);
                    }
                }
                for (var l = 0; l < locales.length; l++) {
                    for (var o = 0; o < optionSets.length; o++) {
                        var latin = new Intl.NumberFormat(locales[l], optionSets[o]);
                        for (var v = 0; v < values.length; v++) {
                            check(latin, 'latn', locales[l], o, values[v]);
                        }
                        for (var s = 0; s < systems.length; s++) {
                            var options = Object.assign({ numberingSystem: systems[s] }, optionSets[o]);
                            var nf = new Intl.NumberFormat(locales[l], options);
                            for (var v = 0; v < values.length; v++) {
                                check(nf, systems[s], locales[l], o, values[v]);
                            }
                        }
                    }
                }
                return JSON.stringify(bad);
            })()
            """);
    }

    /// <summary>
    /// The range lanes are the same operation twice, plus the literal between them — collapsed or not.
    /// </summary>
    /// <remarks>
    /// https://tc39.es/ecma402/#sec-formatnumericrange is the concatenation of
    /// https://tc39.es/ecma402/#sec-formatnumericrangetoparts, both of them
    /// https://tc39.es/ecma402/#sec-partitionnumberrangepattern, whose last step is
    /// https://tc39.es/ecma402/#sec-collapsenumberrange. The collapse being implementation-defined does not
    /// let the two lanes disagree about it, so the Latin lanes are asserted outright here rather than used
    /// as a licence to skip a pair.
    /// </remarks>
    [Fact]
    public void RangePartsConcatenateToFormatRange()
    {
        AssertNoMismatch(
            $$"""
            (function () {
                var bad = [];
                var locales = {{JsArrayOf(Locales)}};
                var systems = {{JsArrayOf(NumberingSystems)}};
                var optionSets = [{}, { minimumFractionDigits: 2 }, { style: 'percent' },
                                  { style: 'unit', unit: 'meter' }, { notation: 'compact' },
                                  { style: 'currency', currency: 'USD' }];
                var pairs = [[1, 5], [3, 3], [-5, -1], [0, 1000000], [1234.5, 2345.6],
                             // two ends a double cannot tell apart, which formatRange keeps apart
                             ['987654321987654321', '987654321987654322'],
                             [987654321987654321n, 987654321987654322n]];
                function join(parts) { return parts.map(function (p) { return p.value; }).join(''); }
                for (var l = 0; l < locales.length; l++) {
                    for (var o = 0; o < optionSets.length; o++) {
                        var latin = new Intl.NumberFormat(locales[l], optionSets[o]);
                        for (var s = 0; s < systems.length; s++) {
                            var options = Object.assign({ numberingSystem: systems[s] }, optionSets[o]);
                            var nf = new Intl.NumberFormat(locales[l], options);
                            for (var p = 0; p < pairs.length; p++) {
                                var a = pairs[p][0], b = pairs[p][1];
                                if (join(latin.formatRangeToParts(a, b)) !== latin.formatRange(a, b)) {
                                    bad.push(locales[l] + '/latn/' + o + '/' + pairs[p]
                                        + ': formatRange=' + latin.formatRange(a, b)
                                        + ' parts=' + join(latin.formatRangeToParts(a, b)));
                                }
                                var joined = join(nf.formatRangeToParts(a, b));
                                var formatted = nf.formatRange(a, b);
                                if (joined !== formatted) {
                                    bad.push(locales[l] + '/' + systems[s] + '/' + o + '/' + pairs[p]
                                        + ': formatRange=' + formatted + ' parts=' + joined);
                                }
                            }
                        }
                    }
                }
                return JSON.stringify(bad);
            })()
            """);
    }

    /// <summary>
    /// The collapse belongs to the partition, so an endpoint whose sign or symbol was elided is elided in
    /// the parts as well.
    /// </summary>
    /// <remarks>
    /// The defect: <c>CollapseNumberRange</c> was implemented by rewriting <c>formatRange</c>'s two
    /// already-formatted endpoints, and the parts lane — which had no way to say an endpoint's own parts
    /// were dropped — wrote both ends in full. The four rows below are the shapes test262's
    /// <c>formatRange/en-US.js</c> and <c>formatRange/pt-PT.js</c> assert for the string lane; neither file
    /// asserts the parts, which is why they were free to disagree.
    /// </remarks>
    [Fact]
    public void BothRangeLanesReportTheSameCollapse()
    {
        // A prefix-currency locale sharing a sign and a symbol: written once at the front, tight separator.
        ShouldCollapseAlike("en-US", "{ style: 'currency', currency: 'USD' }", "-5, -1", "-$5.00–1.00");
        ShouldCollapseAlike("en-US", "{ style: 'currency', currency: 'USD', signDisplay: 'always' }", "2.9, 3.1", "+$2.90–3.10");

        // A shared symbol with no shared sign is ambiguous collapsed, so it is not collapsed.
        ShouldCollapseAlike("en-US", "{ style: 'currency', currency: 'USD', maximumFractionDigits: 0 }", "3, 5", "$3 – $5");

        // A suffix-currency locale sharing the trailing symbol and its space: written once at the back, with the locale's separator.
        ShouldCollapseAlike("pt-PT", "{ style: 'currency', currency: 'EUR', maximumFractionDigits: 0 }", "3, 5", "3 - 5 €");
        ShouldCollapseAlike("pt-PT", "{ style: 'currency', currency: 'EUR', signDisplay: 'always' }", "2.9, 3.1", "+2,90 - 3,10 €");
        ShouldCollapseAlike("de-DE", "{ style: 'currency', currency: 'USD' }", "1, 5", "1,00–5,00 $");
    }

    /// <summary>
    /// A collapsed range still reports which end a part came from, and that what is written once belongs to both.
    /// </summary>
    [Fact]
    public void ACollapsedRangeStillNamesEachPartsSource()
    {
        var parts = _engine.Evaluate(
            """
            JSON.stringify(new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD', signDisplay: 'always' })
                .formatRangeToParts(2.9, 3.1))
            """).AsString();

        parts.Should().Be(
            """
            [{"type":"plusSign","value":"+","source":"shared"},{"type":"currency","value":"$","source":"shared"},{"type":"integer","value":"2","source":"startRange"},{"type":"decimal","value":".","source":"startRange"},{"type":"fraction","value":"90","source":"startRange"},{"type":"literal","value":"–","source":"shared"},{"type":"integer","value":"3","source":"endRange"},{"type":"decimal","value":".","source":"endRange"},{"type":"fraction","value":"10","source":"endRange"}]
            """);
    }

    private void ShouldCollapseAlike(string locale, string options, string operands, string expected)
    {
        var formatter = $"new Intl.NumberFormat('{locale}', {options})";

        _engine.Evaluate($"{formatter}.formatRange({operands})")
            .AsString().Should().Be(expected, "formatRange writes the collapsed range");
        _engine.Evaluate($"{formatter}.formatRangeToParts({operands}).map(function (p) {{ return p.value; }}).join('')")
            .AsString().Should().Be(expected, "formatRangeToParts carries the same collapse");
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-torawfixed rounds at <c>maximumFractionDigits</c> and then removes up
    /// to <c>maximumFractionDigits - minimumFractionDigits</c> trailing zeros. Both lanes read the same two
    /// numbers, so a currency told to write no fraction rounds rather than truncates.
    /// </summary>
    [Fact]
    public void ACurrencyRoundsAtTheFractionDigitsItWasGiven()
    {
        const string NoFraction =
            "new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD', maximumFractionDigits: 0 })";
        Format(NoFraction, "2.9").Should().Be("$3");
        Join(NoFraction, "2.9").Should().Be("$3");
        Parts(NoFraction, "2.9").Should().Be(
            """[{"type":"currency","value":"$"},{"type":"integer","value":"3"}]""");

        Format(NoFraction, "0.5").Should().Be("$1");
        Join(NoFraction, "0.5").Should().Be("$1");
        Format(NoFraction, "1234.567").Should().Be("$1,235");
        Join(NoFraction, "1234.567").Should().Be("$1,235");

        // a currency whose own default is already zero reaches the same rounding without being asked
        const string Yen = "new Intl.NumberFormat('en-US', { style: 'currency', currency: 'JPY' })";
        Format(Yen, "2.9").Should().Be("¥3");
        Join(Yen, "2.9").Should().Be("¥3");
    }

    /// <summary>
    /// ToRawFixed's last two steps are the trim: a currency whose two digit counts differ writes the
    /// narrower one when the wider one would only be zeros.
    /// </summary>
    [Fact]
    public void ACurrencyTrimsItsFractionDownToTheMinimum()
    {
        const string OneDigit =
            "new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD', minimumFractionDigits: 1 })";
        Format(OneDigit, "0.4").Should().Be("$0.4");
        Join(OneDigit, "0.4").Should().Be("$0.4");
        Format(OneDigit, "0.45").Should().Be("$0.45");
        Join(OneDigit, "0.45").Should().Be("$0.45");

        // minimumFractionDigits 0 lets the whole fraction go, decimal separator included
        const string NoMinimum =
            "new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD', minimumFractionDigits: 0 })";
        Format(NoMinimum, "2").Should().Be("$2");
        Join(NoMinimum, "2").Should().Be("$2");
        Format(NoMinimum, "2.5").Should().Be("$2.5");
        Join(NoMinimum, "2.5").Should().Be("$2.5");

        const string Wide =
            "new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD', minimumFractionDigits: 3, maximumFractionDigits: 4 })";
        Format(Wide, "2.9").Should().Be("$2.900");
        Join(Wide, "2.9").Should().Be("$2.900");
        Format(Wide, "2.98765").Should().Be("$2.9877");
        Join(Wide, "2.98765").Should().Be("$2.9877");
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-intl.numberformat.prototype.formattoparts reads its argument with
    /// https://tc39.es/ecma402/#sec-tointlmathematicalvalue, not with <c>ToNumber</c>. It took a
    /// <c>double</c>, so a BigInt did not convert at all.
    /// </summary>
    [Fact]
    public void ABigIntIsAValueBothLanesCanRead()
    {
        const string Plain = "new Intl.NumberFormat('en')";
        Format(Plain, "1n").Should().Be("1");
        Join(Plain, "1n").Should().Be("1");
        Parts(Plain, "1n").Should().Be("""[{"type":"integer","value":"1"}]""");

        // a value no double holds, so the two lanes can only agree by reading the same one
        Format(Plain, "987654321987654321n").Should().Be("987,654,321,987,654,321");
        Join(Plain, "987654321987654321n").Should().Be("987,654,321,987,654,321");
        Format(Plain, "'987654321987654321'").Should().Be("987,654,321,987,654,321");
        Join(Plain, "'987654321987654321'").Should().Be("987,654,321,987,654,321");

        Join("new Intl.NumberFormat('en', { style: 'currency', currency: 'USD' })", "987654321987654321n")
            .Should().Be("$987,654,321,987,654,321.00");
        // the root's arab group separator, U+066C, which is the one ICU writes for en in that system
        Join("new Intl.NumberFormat('en', { numberingSystem: 'arab' })", "987654321987654321n")
            .Should().Be("٩٨٧٬٦٥٤٬٣٢١٬٩٨٧٬٦٥٤٬٣٢١");
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-applyunsignedroundingmode rounds a decimal string too long for a double as it rounds
    /// a short one. The exact lane took every mode for "halfExpand" and had no increment.
    /// </summary>
    [Theory]
    [InlineData("ceil", "567.3", "567.2", "567.3", "567.2")]
    [InlineData("floor", "567.2", "567.3", "567.2", "567.3")]
    [InlineData("expand", "567.3", "567.3", "567.3", "567.3")]
    [InlineData("trunc", "567.2", "567.2", "567.2", "567.2")]
    [InlineData("halfCeil", "567.3", "567.2", "567.3", "567.3")]
    [InlineData("halfFloor", "567.2", "567.3", "567.3", "567.3")]
    [InlineData("halfExpand", "567.3", "567.3", "567.3", "567.3")]
    [InlineData("halfTrunc", "567.2", "567.2", "567.3", "567.3")]
    [InlineData("halfEven", "567.2", "567.2", "567.3", "567.3")]
    public void AnExactValueFollowsTheRoundingMode(string mode, string tie, string negativeTie, string above, string negativeAbove)
    {
        foreach (var digits in new[] { "maximumFractionDigits: 1", "maximumSignificantDigits: 18" })
        {
            _engine.Evaluate(
                $$"""
                (function () {
                    var nf = new Intl.NumberFormat('en', { roundingMode: '{{mode}}', {{digits}} });
                    return ['12345678901234567.25', '-12345678901234567.25', '12345678901234567.26', '-12345678901234567.26']
                        .map(function (v) { return nf.format(v).slice(-5); }).join();
                })()
                """).AsString().Should().Be($"{tie},{negativeTie},{above},{negativeAbove}", digits);
        }
    }

    [Theory]
    [InlineData("12345678901234567.229", "12,345,678,901,234,567.25")]
    [InlineData("12345678901234567.22", "12,345,678,901,234,567.20")]
    [InlineData("12345678901234567.2", "12,345,678,901,234,567.20")]
    public void AnExactValueRoundsToTheIncrement(string value, string expected)
    {
        _engine.Evaluate($"new Intl.NumberFormat('en', {{ roundingIncrement: 5, maximumFractionDigits: 2, minimumFractionDigits: 2 }}).format('{value}')")
            .AsString().Should().Be(expected);
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-formatnumberstring computes both roundings under a <c>roundingPriority</c> and keeps the
    /// one that rounded less, or more; when they round at the same place, <c>morePrecision</c> keeps the significant digits
    /// and <c>lessPrecision</c> the fraction digits. The last case is a double, which has to follow the same rule.
    /// </summary>
    [Theory]
    [InlineData("maximumFractionDigits: 2, maximumSignificantDigits: 4", "'12345678901234567.239'", "12,345,678,901,234,567.24", "12,350,000,000,000,000")]
    [InlineData("maximumFractionDigits: 2, maximumSignificantDigits: 20", "'-12345678901234567.239'", "-12,345,678,901,234,567.239", "-12,345,678,901,234,567.24")]
    [InlineData("maximumFractionDigits: 2, maximumSignificantDigits: 4", "'0.000012345678901234567'", "0.00001235", "0")]
    [InlineData("maximumFractionDigits: 2, maximumSignificantDigits: 4, roundingMode: 'trunc'", "'99999999999999999999.996'", "99,999,999,999,999,999,999.99", "99,990,000,000,000,000,000")]
    [InlineData("maximumFractionDigits: 2, maximumSignificantDigits: 4", "12345678901234567890n", "12,345,678,901,234,567,890", "12,350,000,000,000,000,000")]
    [InlineData("maximumFractionDigits: 2, maximumSignificantDigits: 4, style: 'percent'", "12345678901234567890n", "1,234,567,890,123,456,789,000%", "1,235,000,000,000,000,000,000%")]
    [InlineData("minimumFractionDigits: 2, maximumFractionDigits: 2, minimumSignificantDigits: 2, maximumSignificantDigits: 5", "0n", "0.0", "0.00")]
    [InlineData("minimumFractionDigits: 2, maximumFractionDigits: 2, minimumSignificantDigits: 1, maximumSignificantDigits: 19", "'12345678901234567.2'", "12,345,678,901,234,567.2", "12,345,678,901,234,567.20")]
    [InlineData("minimumFractionDigits: 2, maximumFractionDigits: 2, minimumSignificantDigits: 1, maximumSignificantDigits: 5", "123.2", "123.2", "123.20")]
    public void AnExactValueFollowsTheRoundingPriority(string digits, string value, string more, string less)
    {
        foreach (var (priority, expected) in new[] { ("morePrecision", more), ("lessPrecision", less) })
        {
            _engine.Evaluate(
                $$"""
                (function () {
                    var nf = new Intl.NumberFormat('en', { roundingPriority: '{{priority}}', {{digits}} });
                    return nf.format({{value}}) + '|' + nf.formatToParts({{value}}).map(function (p) { return p.value; }).join('');
                })()
                """).AsString().Should().Be($"{expected}|{expected}", $"{priority} {value}");
        }
    }

    [Fact]
    public void AnExactValueWithAUnitKeepsItsFraction()
    {
        const string Formatter = "new Intl.NumberFormat('en', { style: 'unit', unit: 'second', unitDisplay: 'long' })";

        _engine.Evaluate($"{Formatter}.format('12345678901234567.25')").AsString().Should().Be("12,345,678,901,234,567.25 seconds");
    }

    /// <summary>A unit's name agrees with the number written, not with the one that was rounded.</summary>
    [Theory]
    [InlineData("1.4", "1 second")]
    [InlineData("0.6", "1 second")]
    [InlineData("1.6", "2 seconds")]
    [InlineData("-1.4", "-1 second")]
    public void AUnitAgreesWithTheRoundedNumber(string value, string expected)
    {
        const string Formatter = "new Intl.NumberFormat('en', { style: 'unit', unit: 'second', unitDisplay: 'long', maximumFractionDigits: 0 })";

        _engine.Evaluate($"{Formatter}.format({value})").AsString().Should().Be(expected);
    }

    /// <summary>French puts a no-break space between a number and its unit, which is a literal part as a space is.</summary>
    [Fact]
    public void ANoBreakSpaceBeforeAUnitIsALiteralPart()
    {
        var engine = new Engine(options => options.Intl.CldrProvider = new NoBreakUnits());

        engine.Evaluate(
            """
            new Intl.NumberFormat('fr', { style: 'unit', unit: 'year' }).formatToParts(2)
                .map(function (p) { return p.type + ':' + p.value; }).join('|')
            """).AsString().Should().Be("integer:2|literal:\u00a0|unit:ans");
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-formatnumericrange and
    /// https://tc39.es/ecma402/#sec-formatnumericrangetoparts are the same
    /// https://tc39.es/ecma402/#sec-partitionnumberrangepattern over the same two Intl mathematical
    /// values, so the lanes cannot disagree about the digits — nor about whether the range is a range,
    /// which that algorithm decides by comparing the two ends formatted.
    /// </summary>
    [Fact]
    public void ARangeOfExactValuesIsARangeInBothLanes()
    {
        const string Nf = "new Intl.NumberFormat('en')";
        const string Expected = "987,654,321,987,654,321–987,654,321,987,654,322";

        Range(Nf, "'987654321987654321'", "'987654321987654322'").Should().Be(Expected);
        JoinRange(Nf, "'987654321987654321'", "'987654321987654322'").Should().Be(Expected);

        Range(Nf, "987654321987654321n", "987654321987654322n").Should().Be(Expected);
        JoinRange(Nf, "987654321987654321n", "987654321987654322n").Should().Be(Expected);

        // the two ends round to the same double, so reading them as doubles collapsed the range
        _engine.Evaluate(
            $"{Nf}.formatRangeToParts('987654321987654321', '987654321987654322').map(function (p) {{ return p.type; }})[0]")
            .AsString().Should().NotBe("approximatelySign");

        // two ends that really are one value still collapse
        JoinRange(Nf, "'987654321987654321'", "'987654321987654321'").Should().Be("~987,654,321,987,654,321");
    }

    /// <summary>
    /// <c>Intl.RelativeTimeFormat.prototype.formatToParts</c> copies <c>NumberFormat</c>'s parts
    /// (https://tc39.es/ecma402/#sec-PartitionRelativeTimePattern step 8.b), so it inherited whichever digits
    /// that lane wrote — and its own <c>format</c> transliterated the assembled string, pattern text and all.
    /// </summary>
    [Fact]
    public void RelativeTimePartsConcatenateToFormat()
    {
        AssertNoMismatch(
            $$"""
            (function () {
                var bad = [];
                var locales = {{JsArrayOf(Locales)}};
                var systems = {{JsArrayOf(NumberingSystems)}};
                var styles = ['long', 'short', 'narrow'];
                var numerics = ['always', 'auto'];
                var units = ['second', 'minute', 'hour', 'day', 'week', 'month', 'quarter', 'year'];
                var values = [0, 1, -1, 3, -3, 1234.5];
                function join(parts) { return parts.map(function (p) { return p.value; }).join(''); }
                for (var l = 0; l < locales.length; l++) {
                    for (var st = 0; st < styles.length; st++) {
                        for (var n = 0; n < numerics.length; n++) {
                            var latin = new Intl.RelativeTimeFormat(locales[l],
                                { style: styles[st], numeric: numerics[n] });
                            for (var s = 0; s < systems.length; s++) {
                                var rtf = new Intl.RelativeTimeFormat(locales[l],
                                    { numberingSystem: systems[s], style: styles[st], numeric: numerics[n] });
                                for (var u = 0; u < units.length; u++) {
                                    for (var v = 0; v < values.length; v++) {
                                        if (join(latin.formatToParts(values[v], units[u]))
                                            !== latin.format(values[v], units[u])) {
                                            continue;
                                        }
                                        var joined = join(rtf.formatToParts(values[v], units[u]));
                                        var formatted = rtf.format(values[v], units[u]);
                                        if (joined !== formatted) {
                                            bad.push(locales[l] + '/' + systems[s] + '/' + styles[st] + '/'
                                                + numerics[n] + '/' + units[u] + '/' + values[v]
                                                + ': format=' + formatted + ' parts=' + joined);
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
                return JSON.stringify(bad);
            })()
            """);
    }

    /// <summary>
    /// The reported issue, verbatim: the parts lane wrote Latin digits the string lane never did. Both separators are
    /// the root's arab ones, U+066C and U+066B, which ICU writes for a locale that defines no arab symbols of its own.
    /// </summary>
    [Fact]
    public void TheResolvedNumberingSystemReachesTheParts()
    {
        _engine.Evaluate("new Intl.NumberFormat('en', { numberingSystem: 'arab' }).format(1234.5)")
            .AsString().Should().Be("١٬٢٣٤٫٥");
        _engine.Evaluate(
            "new Intl.NumberFormat('en', { numberingSystem: 'arab' }).formatToParts(1234.5).map(function (p) { return p.value; }).join('')")
            .AsString().Should().Be("١٬٢٣٤٫٥");

        _engine.Evaluate("new Intl.RelativeTimeFormat('en', { numberingSystem: 'arab' }).format(3, 'day')")
            .AsString().Should().Be("in ٣ days");
        _engine.Evaluate(
            "new Intl.RelativeTimeFormat('en', { numberingSystem: 'arab' }).formatToParts(3, 'day').map(function (p) { return p.value; }).join('')")
            .AsString().Should().Be("in ٣ days");
    }

    /// <summary>
    /// A currency symbol, a unit name and a literal are pattern text, and pattern text is not a number.
    /// The full stop of a <c>style: "short"</c> abbreviation is the case that made
    /// <c>Intl.RelativeTimeFormat</c> write <c>"in ٣ sec٫"</c>, where <c>٫</c> is U+066B, the Arabic decimal
    /// separator that only a decimal point should ever have become.
    /// </summary>
    [Fact]
    public void OnlyTheNumberIsTransliterated()
    {
        _engine.Evaluate("new Intl.RelativeTimeFormat('en', { style: 'short', numberingSystem: 'arab' }).format(3, 'second')")
            .AsString().Should().Be("in ٣ sec.");
        _engine.Evaluate("new Intl.RelativeTimeFormat('en', { style: 'short', numberingSystem: 'arab' }).format(3, 'minute')")
            .AsString().Should().Be("in ٣ min.");

        _engine.Evaluate(
            """
            JSON.stringify(new Intl.NumberFormat('en', { numberingSystem: 'arab', style: 'unit', unit: 'meter' }).formatToParts(1.5))
            """)
            .AsString().Should().Be(
                """
                [{"type":"integer","value":"١"},{"type":"decimal","value":"٫"},{"type":"fraction","value":"٥"},{"type":"literal","value":" "},{"type":"unit","value":"m"}]
                """);
    }

    /// <summary>
    /// A full stop a locale does not use as its decimal separator is pattern text like any other.
    /// German writes <c>1,2 Mio.</c>, and the comma is the number while the full stop is the abbreviation's.
    /// </summary>
    [Fact]
    public void ALocaleWhoseSeparatorIsACommaKeepsItsFullStops()
    {
        // the space between the two is .NET's, and is a non-breaking one on some platforms
        var compact = _engine.Evaluate(
            "new Intl.NumberFormat('de-DE', { numberingSystem: 'arab', notation: 'compact' }).format(1234567.891)").AsString();
        compact.Should().StartWith("١٫٢").And.EndWith("Mio.");
        // German defines no arab symbols, so the root's are the ones, as in ICU
        _engine.Evaluate("new Intl.NumberFormat('de-DE', { numberingSystem: 'arab' }).format(1234.5)")
            .AsString().Should().Be("١٬٢٣٤٫٥");
    }

    /// <summary>
    /// The separator between two range endpoints is the one the string lane writes: the locale's tight form
    /// for a plain number, its spaced form for a currency. test262's
    /// <c>NumberFormat/prototype/formatRange/en-US.js</c> pins <c>"987,654,321–987,654,322"</c> against
    /// <c>formatRangeToParts/en-US.js</c>'s <c>{ type: "literal", value: " – " }</c> for a currency.
    /// </summary>
    [Fact]
    public void TheRangeSeparatorIsTheOneFormatRangeWrites()
    {
        _engine.Evaluate("new Intl.NumberFormat('en-US').formatRange(1, 5)").AsString().Should().Be("1–5");
        _engine.Evaluate(
            "new Intl.NumberFormat('en-US').formatRangeToParts(1, 5).map(function (p) { return p.value; }).join('')")
            .AsString().Should().Be("1–5");

        _engine.Evaluate(
            "new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD', maximumFractionDigits: 0 }).formatRange(3, 5)")
            .AsString().Should().Be("$3 – $5");
        _engine.Evaluate(
            """
            new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD', maximumFractionDigits: 0 })
                .formatRangeToParts(3, 5).map(function (p) { return p.value; }).join('')
            """)
            .AsString().Should().Be("$3 – $5");
    }

    /// <summary>An engine that asks for no numbering system writes exactly what it always wrote.</summary>
    [Fact]
    public void TheLatinDefaultIsUnchanged()
    {
        _engine.Evaluate("new Intl.NumberFormat('en').formatToParts(1234.5).map(function (p) { return p.value; }).join('')")
            .AsString().Should().Be("1,234.5");
        _engine.Evaluate("new Intl.NumberFormat('en').format(1234.5)").AsString().Should().Be("1,234.5");
        _engine.Evaluate("new Intl.RelativeTimeFormat('en', { style: 'short' }).format(3, 'second')")
            .AsString().Should().Be("in 3 sec.");
        _engine.Evaluate("new Intl.RelativeTimeFormat('en', { numeric: 'auto' }).format(-1, 'day')")
            .AsString().Should().Be("yesterday");
    }

    /// <summary>
    /// A non-finite value chooses only the number's own text.
    /// https://tc39.es/ecma402/#sec-partitionnumberpattern's NaN and infinity branches set nothing but
    /// <c>formattedString</c>, so the pattern https://tc39.es/ecma402/#sec-getnumberformatpattern selects is
    /// still walked and the currency symbol, the unit and the percent sign are still written around it.
    /// </summary>
    [Fact]
    public void ANonFiniteValueKeepsTheStyleAroundIt()
    {
        const string Usd = "new Intl.NumberFormat('en', { style: 'currency', currency: 'USD' })";
        Format(Usd, "NaN").Should().Be("$NaN");
        Format(Usd, "Infinity").Should().Be("$∞");
        Format(Usd, "-Infinity").Should().Be("-$∞");

        const string Percent = "new Intl.NumberFormat('en', { style: 'percent' })";
        Format(Percent, "NaN").Should().Be("NaN%");
        Format(Percent, "-Infinity").Should().Be("-∞%");

        const string Meter = "new Intl.NumberFormat('en', { style: 'unit', unit: 'meter' })";
        Format(Meter, "NaN").Should().Be("NaN m");
        Format(Meter, "Infinity").Should().Be("∞ m");

        // de-DE writes the number, a non-breaking space and the symbol, and NaN takes the same pattern
        // every non-negative value takes
        Format("new Intl.NumberFormat('de-DE', { style: 'currency', currency: 'EUR' })", "NaN")
            .Should().Be("NaN €");
    }

    /// <summary>
    /// The parts lane reports the pattern the string lane writes, one part per pattern part:
    /// https://tc39.es/ecma402/#sec-partitionnotationsubpattern makes the number itself exactly one
    /// <c>nan</c> or <c>infinity</c> part, and everything else around it belongs to the style.
    /// </summary>
    [Fact]
    public void ANonFiniteValuesPartsCarryTheStyleToo()
    {
        const string Usd = "new Intl.NumberFormat('en', { style: 'currency', currency: 'USD' })";
        Parts(Usd, "NaN").Should().Be("""[{"type":"currency","value":"$"},{"type":"nan","value":"NaN"}]""");
        Parts(Usd, "-Infinity").Should().Be(
            """[{"type":"minusSign","value":"-"},{"type":"currency","value":"$"},{"type":"infinity","value":"∞"}]""");

        Parts("new Intl.NumberFormat('en', { style: 'percent' })", "NaN")
            .Should().Be("""[{"type":"nan","value":"NaN"},{"type":"percentSign","value":"%"}]""");

        Parts("new Intl.NumberFormat('en', { style: 'unit', unit: 'meter' })", "NaN")
            .Should().Be(
                """[{"type":"nan","value":"NaN"},{"type":"literal","value":" "},{"type":"unit","value":"m"}]""");
    }

    /// <summary>
    /// <c>currencySign: "accounting"</c> takes the negative pattern for -∞ as it does for any other negative
    /// value, and the two lanes agree on which one that is.
    /// </summary>
    [Fact]
    public void AccountingWrapsANonFiniteValueTheWayItWrapsAFiniteOne()
    {
        const string Accounting =
            "new Intl.NumberFormat('en', { style: 'currency', currency: 'USD', currencySign: 'accounting' })";
        Format(Accounting, "-5").Should().Be("($5.00)");
        Format(Accounting, "-Infinity").Should().Be("($∞)");
        Join(Accounting, "-Infinity").Should().Be("($∞)");
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-partitionnotationsubpattern gives a non-finite value one part and no
    /// notation sub-pattern, so no exponent is ever written for it — which is what test262's
    /// <c>engineering-scientific-en-US.js</c> asserts.
    /// </summary>
    [Fact]
    public void NotationAddsNoExponentToANonFiniteValue()
    {
        const string Scientific = "new Intl.NumberFormat('en', { notation: 'scientific' })";
        Format(Scientific, "NaN").Should().Be("NaN");
        Format(Scientific, "Infinity").Should().Be("∞");
        Format(Scientific, "-Infinity").Should().Be("-∞");
        Join(Scientific, "-Infinity").Should().Be("-∞");
    }

    /// <summary>
    /// Zero is a finite value like any other, and
    /// https://tc39.es/ecma402/#sec-partitionnotationsubpattern writes <c>"0"</c> for an exponent of zero
    /// rather than dropping the exponent. The parts lane already did; the string lane fell back to plain
    /// decimal formatting.
    /// </summary>
    [Fact]
    public void ScientificNotationOfZeroStillHasAnExponent()
    {
        const string Scientific = "new Intl.NumberFormat('en', { notation: 'scientific' })";
        Format(Scientific, "0").Should().Be("0E0");
        Format("new Intl.NumberFormat('en', { notation: 'engineering' })", "0").Should().Be("0E0");
        Format(Scientific, "-0").Should().Be("-0E0");
        Join(Scientific, "-0").Should().Be("-0E0");
        Format(Scientific, "5").Should().Be("5E0");
    }

    /// <summary>
    /// ECMA-402 calls the sign "the ILND String representing the minus sign", so it is the locale's own
    /// datum in both lanes: <c>ar-EG</c>'s Arabic-Indic signs are U+061C ARABIC LETTER MARK and the sign, which
    /// the string lane wrote for a plain number and not for a currency.
    /// </summary>
    /// <remarks>
    /// The signs are CLDR's, the same on .NET and .NET Framework, so they are written here; the parts report the
    /// mark as a literal before the sign, as ICU does.
    /// </remarks>
    [Fact]
    public void TheCurrencySignIsTheOneTheLocaleWrites()
    {
        const string MinusSign = "\u061c-";
        const string PlusSign = "\u061c+";
        Format("new Intl.NumberFormat('ar-EG')", "-5").Should().StartWith(MinusSign);
        PartValue("new Intl.NumberFormat('ar-EG')", "-5", "minusSign").Should().Be("-");

        const string Egp = "new Intl.NumberFormat('ar-EG', { style: 'currency', currency: 'EGP' })";
        Format(Egp, "-5").Should().StartWith(MinusSign).And.Be(Join(Egp, "-5"));

        const string Always =
            "new Intl.NumberFormat('ar-EG', { style: 'currency', currency: 'EGP', signDisplay: 'always' })";
        Format(Always, "5").Should().StartWith(PlusSign).And.Be(Join(Always, "5"));

        // ar has no accounting parentheses, so accounting falls through to the same negative pattern
        const string Accounting =
            "new Intl.NumberFormat('ar-EG', { style: 'currency', currency: 'EGP', currencySign: 'accounting' })";
        Format(Accounting, "-5").Should().StartWith(MinusSign).And.Be(Join(Accounting, "-5"));
    }

    /// <summary>
    /// A CLDR unit pattern can put text on both sides of the number, and
    /// https://tc39.es/ecma402/#sec-partitionnumberpattern's <c>unitPrefix</c> branch appends a <c>unit</c>
    /// part for the leading one. test262's <c>formatToParts/unit-ja-JP.js</c> builds its expectation from
    /// that part, and <c>format/unit-ja-JP.js</c> reads the separator back out of the same list.
    /// </summary>
    [Fact]
    public void AUnitPatternsPrefixIsAPartOfItsOwn()
    {
        const string Japanese =
            "new Intl.NumberFormat('ja-JP', { style: 'unit', unit: 'kilometer-per-hour', unitDisplay: 'long' })";
        Format(Japanese, "1").Should().Be("時速 1 キロメートル");
        Parts(Japanese, "1").Should().Be(
            """
            [{"type":"unit","value":"時速"},{"type":"literal","value":" "},{"type":"integer","value":"1"},{"type":"literal","value":" "},{"type":"unit","value":"キロメートル"}]
            """);

        // the sign stands inside the pattern, after its prefix
        Parts(Japanese, "-987").Should().Be(
            """
            [{"type":"unit","value":"時速"},{"type":"literal","value":" "},{"type":"minusSign","value":"-"},{"type":"integer","value":"987"},{"type":"literal","value":" "},{"type":"unit","value":"キロメートル"}]
            """);

        // ko-KR separates the prefix from the number but not the number from the suffix
        Parts("new Intl.NumberFormat('ko-KR', { style: 'unit', unit: 'kilometer-per-hour', unitDisplay: 'long' })", "987")
            .Should().Be(
                """
                [{"type":"unit","value":"시속"},{"type":"literal","value":" "},{"type":"integer","value":"987"},{"type":"unit","value":"킬로미터"}]
                """);

        // a pattern with no prefix keeps reporting none
        Parts("new Intl.NumberFormat('de-DE', { style: 'unit', unit: 'kilometer-per-hour', unitDisplay: 'long' })", "987")
            .Should().Be(
                """
                [{"type":"integer","value":"987"},{"type":"literal","value":" "},{"type":"unit","value":"Kilometer pro Stunde"}]
                """);
    }

    /// <summary>
    /// ToRawFixed's trim is the same two steps whatever the style wraps them in, so a percent asked for
    /// one fraction digit writes none when that digit would be a zero.
    /// </summary>
    /// <remarks>
    /// The defect: the percent string lane was .NET's <c>"P"</c> specifier over
    /// <c>NumberFormatInfo.PercentDecimalDigits</c>, which the constructor sets to
    /// <c>maximumFractionDigits</c> — so it wrote exactly that many digits always.
    /// </remarks>
    [Fact]
    public void APercentTrimsItsFractionDownToTheMinimum()
    {
        const string OneDigit = "new Intl.NumberFormat('en-US', { style: 'percent', maximumFractionDigits: 1 })";
        Format(OneDigit, "0.4").Should().Be("40%");
        Join(OneDigit, "0.4").Should().Be("40%");
        Format(OneDigit, "0.455").Should().Be("45.5%");
        Join(OneDigit, "0.455").Should().Be("45.5%");

        const string Wide =
            "new Intl.NumberFormat('en-US', { style: 'percent', minimumFractionDigits: 3, maximumFractionDigits: 4 })";
        Format(Wide, "2.9").Should().Be("290.000%");
        Join(Wide, "2.9").Should().Be("290.000%");
        Format(Wide, "2.912345").Should().Be("291.2345%");
        Join(Wide, "2.912345").Should().Be("291.2345%");
    }

    /// <summary>
    /// The percent pattern is walked around a number the rest of the options built, so the options that
    /// build it are read: the sign, the grouping and the integer-digit floor.
    /// </summary>
    /// <remarks>
    /// <c>"P"</c> reads one datum and it is the fraction-digit count, so none of these reached the string
    /// lane at all — <c>signDisplay: "always"</c> wrote no plus sign, <c>useGrouping: false</c> grouped
    /// anyway, and <c>minimumIntegerDigits</c> padded nothing.
    /// </remarks>
    [Fact]
    public void APercentReadsTheOptionsThatBuildItsNumber()
    {
        const string Always = "new Intl.NumberFormat('en-US', { style: 'percent', signDisplay: 'always' })";
        Format(Always, "0.4").Should().Be("+40%");
        Join(Always, "0.4").Should().Be("+40%");

        const string Never = "new Intl.NumberFormat('en-US', { style: 'percent', signDisplay: 'never' })";
        Format(Never, "-0.4").Should().Be("40%");
        Join(Never, "-0.4").Should().Be("40%");

        const string NoGrouping = "new Intl.NumberFormat('en-US', { style: 'percent', useGrouping: false })";
        Format(NoGrouping, "1234.567").Should().Be("123457%");
        Join(NoGrouping, "1234.567").Should().Be("123457%");

        const string ThreeIntegers = "new Intl.NumberFormat('en-US', { style: 'percent', minimumIntegerDigits: 3 })";
        Format(ThreeIntegers, "0.04").Should().Be("004%");
        Join(ThreeIntegers, "0.04").Should().Be("004%");
    }

    /// <summary>
    /// The space a percent pattern puts before its sign is CLDR's U+00A0, which is the character
    /// <c>intl402/BigInt/prototype/toLocaleString/de-DE.js</c> asserts. .NET writes a plain space for the
    /// same locale, so the pattern says where the space goes and CLDR says which space it is.
    /// </summary>
    [Fact]
    public void APercentPatternsSpaceIsTheOneCldrWrites()
    {
        const string German = "new Intl.NumberFormat('de-DE', { style: 'percent' })";
        Format(German, "2").Should().Be("200 %");
        Join(German, "2").Should().Be("200 %");
    }

    /// <summary>
    /// A locale whose groups are not three digits wide keeps them in both lanes: <c>en-IN</c> writes
    /// <c>12,34,567</c>, from CLDR's pattern <c>#,##,##0.###</c>.
    /// </summary>
    [Fact]
    public void TheGroupsAreTheWidthsTheLocaleUses()
    {
        const string Indian = "new Intl.NumberFormat('en-IN')";
        Format(Indian, "1234567.891").Should().Be("12,34,567.891");
        Join(Indian, "1234567.891").Should().Be("12,34,567.891");

        // .NET Framework and .NET disagree about whether en-IN spaces its currency symbol, so the digits
        // are what is asserted here
        Join("new Intl.NumberFormat('en-IN', { style: 'currency', currency: 'INR' })", "123456789")
            .Should().EndWith("12,34,56,789.00");
        Join("new Intl.NumberFormat('en-IN', { style: 'percent' })", "1234567.891").Should().Be("12,34,56,789%");
    }

    /// <summary>
    /// A value a <c>long</c> cannot hold is written, not saturated:
    /// https://tc39.es/ecma402/#sec-tointlmathematicalvalue reads a Number as <c>Number::toString</c>'s
    /// digits, and every one of them survives to https://tc39.es/ecma402/#sec-torawfixed.
    /// </summary>
    /// <remarks>
    /// The defect: the parts lane split its value with <c>(long) Math.Truncate(value)</c>, and .NET's
    /// saturating conversion pins everything from 2^63 up to <c>long.MaxValue</c> — so every such value
    /// formatted as <c>9,223,372,036,854,775,807.9223372036854775807</c>, whatever it was.
    /// </remarks>
    [Fact]
    public void AValuePastTheRangeOfALongIsStillItsOwnDigits()
    {
        const string Plain = "new Intl.NumberFormat('en-US')";
        const string Sextillion = "1,000,000,000,000,000,000,000";
        Format(Plain, "1e21").Should().Be(Sextillion);
        Join(Plain, "1e21").Should().Be(Sextillion);

        Join("new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD' })", "1e21")
            .Should().Be("$" + Sextillion + ".00");
        Join("new Intl.NumberFormat('en-US', { style: 'unit', unit: 'meter' })", "1e21")
            .Should().Be(Sextillion + " m");
        Join("new Intl.NumberFormat('en-US', { style: 'percent' })", "1e19")
            .Should().Be(Sextillion + "%");
    }

    /// <summary>
    /// A value read exactly is dressed in the pattern a Number of the same size is dressed in:
    /// https://tc39.es/ecma402/#sec-partitionnumberpattern chooses that pattern with
    /// https://tc39.es/ecma402/#sec-getnumberformatpattern, which reads the style and the sign and never
    /// the value's carrier.
    /// </summary>
    /// <remarks>
    /// The defect: the exact lane wrote the currency symbol and then the number, with none of the locale's
    /// pattern, its accounting form or the sign display — so <c>format(-123n)</c> was <c>"$-123.00"</c>
    /// where <c>format(-123)</c> was <c>"-$123.00"</c>, and a suffix-currency locale put its symbol in
    /// front.
    /// </remarks>
    [Fact]
    public void AnExactValueTakesTheSamePatternADoubleTakes()
    {
        const string Usd = "new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD' })";
        Format(Usd, "-123n").Should().Be("-$123.00").And.Be(Format(Usd, "-123"));

        const string Euro = "new Intl.NumberFormat('de-DE', { style: 'currency', currency: 'EUR' })";
        Format(Euro, "123n").Should().Be("123,00 €").And.Be(Format(Euro, "123"));

        const string Accounting =
            "new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD', currencySign: 'accounting' })";
        Format(Accounting, "-123n").Should().Be("($123.00)").And.Be(Format(Accounting, "-123"));

        const string Always = "new Intl.NumberFormat('en-US', { signDisplay: 'always' })";
        Format(Always, "5n").Should().Be("+5").And.Be(Format(Always, "5"));

        // a decimal string long enough to reach the exact lane takes the same pattern
        Format(Usd, "'987654321987654321'").Should().Be("$987,654,321,987,654,321.00");
        Format(Accounting, "'-987654321987654321'").Should().Be("($987,654,321,987,654,321.00)");
    }

    /// <summary>
    /// A notation writes a scaled mantissa or an abbreviation that
    /// https://tc39.es/ecma402/#sec-partitionnotationsubpattern picks from the value's own magnitude, and
    /// an exactly-read value gets the one a Number of that magnitude gets.
    /// </summary>
    /// <remarks>
    /// The defect: the exact lane never looked at <c>[[Notation]]</c>, so a BigInt and a long numeric
    /// string wrote a plain grouped decimal under every notation.
    /// </remarks>
    [Fact]
    public void AnExactValueTakesTheNotationTheFormatterWasGiven()
    {
        const string Scientific = "new Intl.NumberFormat('en-US', { notation: 'scientific' })";
        Format(Scientific, "12345n").Should().Be("1.235E4").And.Be(Format(Scientific, "12345"));
        Format(Scientific, "'987654321987654321'").Should().Be("9.877E17");

        const string Compact = "new Intl.NumberFormat('en-US', { notation: 'compact' })";
        Format(Compact, "12345n").Should().Be("12K").And.Be(Format(Compact, "12345"));

        const string Engineering = "new Intl.NumberFormat('en-US', { notation: 'engineering' })";
        Format(Engineering, "12345n").Should().Be(Format(Engineering, "12345"));
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-formatnumberstring computes the digits once, and which of the two
    /// roundings it uses is the formatter's — never the style's. The significant-digit options reached the
    /// decimal parts lane and no other, so a currency, a percent and a unit ignored them there.
    /// </summary>
    [Fact]
    public void TheSignificantDigitOptionsReachEveryStyle()
    {
        const string Usd =
            "new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD', maximumSignificantDigits: 2 })";
        Format(Usd, "1234.567").Should().Be("$1,200");
        Join(Usd, "1234.567").Should().Be("$1,200");

        const string Percent = "new Intl.NumberFormat('en-US', { style: 'percent', maximumSignificantDigits: 2 })";
        Format(Percent, "1234.567").Should().Be("120,000%");
        Join(Percent, "1234.567").Should().Be("120,000%");

        const string Meter =
            "new Intl.NumberFormat('en-US', { style: 'unit', unit: 'meter', maximumSignificantDigits: 2 })";
        Format(Meter, "1234.567").Should().Be("1,200 m");
        Join(Meter, "1234.567").Should().Be("1,200 m");
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-torawprecision's last steps remove up to
    /// <c>maxPrecision - minPrecision</c> trailing zeros, exactly as
    /// https://tc39.es/ecma402/#sec-torawfixed does for fraction digits.
    /// </summary>
    /// <remarks>
    /// The defect: only the string lane trimmed, so <c>maximumSignificantDigits: 2</c> wrote <c>"0.4"</c>
    /// from one lane and <c>"0.40"</c> from the other.
    /// </remarks>
    [Fact]
    public void ToRawPrecisionTrimsItsTrailingZeros()
    {
        const string TwoDigits = "new Intl.NumberFormat('en', { maximumSignificantDigits: 2 })";
        Format(TwoDigits, "0.4").Should().Be("0.4");
        Join(TwoDigits, "0.4").Should().Be("0.4");

        const string TwoToFour =
            "new Intl.NumberFormat('en', { minimumSignificantDigits: 2, maximumSignificantDigits: 4 })";
        Format(TwoToFour, "2.9").Should().Be("2.9");
        Join(TwoToFour, "2.9").Should().Be("2.9");
        Format(TwoToFour, "2.90001").Should().Be("2.9");

        // the trim stops at the minimum, so the zeros the minimum requires stay
        const string ThreeToFive =
            "new Intl.NumberFormat('en', { minimumSignificantDigits: 3, maximumSignificantDigits: 5 })";
        Format(ThreeToFive, "1.2").Should().Be("1.20");
        Join(ThreeToFive, "1.2").Should().Be("1.20");
    }

    /// <summary>
    /// A Number's Intl mathematical value is the one
    /// https://tc39.es/ecma402/#sec-tointlmathematicalvalue reads: <c>Number::toString</c>'s digits, which
    /// is the shortest decimal that reads back as that double — not the double's own binary expansion.
    /// </summary>
    /// <remarks>
    /// <c>maximumSignificantDigits</c> defaults to 21, so a lane reading the expansion had 21 digits to
    /// write and wrote them: <c>0.4</c> came out as <c>"0.400000000000000022204"</c>. The parts lane got
    /// there differently and worse — it scaled a fraction by 10^21 and cast the product to
    /// <c>long</c>, which .NET saturates, so it wrote <c>long.MaxValue</c>'s digits as a fraction.
    /// </remarks>
    [Fact]
    public void ANumbersDigitsAreTheOnesNumberToStringWrites()
    {
        const string ThreeDigits = "new Intl.NumberFormat('en', { minimumSignificantDigits: 3 })";
        Format(ThreeDigits, "0.4").Should().Be("0.400");
        Join(ThreeDigits, "0.4").Should().Be("0.400");
        Format(ThreeDigits, "0.5").Should().Be("0.500");
        Join(ThreeDigits, "0.5").Should().Be("0.500");
        Format(ThreeDigits, "1.1").Should().Be("1.10");
        Join(ThreeDigits, "1.1").Should().Be("1.10");

        const string TwoDigits = "new Intl.NumberFormat('en', { minimumSignificantDigits: 2 })";
        Format(TwoDigits, "123.5").Should().Be("123.5");
        Join(TwoDigits, "123.5").Should().Be("123.5");
    }

    /// <summary>
    /// An exactly-read value takes ToRawPrecision too, and the minimum is a floor there as well.
    /// </summary>
    [Fact]
    public void AnExactValueReadsTheSignificantDigitOptionsAsWell()
    {
        const string ThreeDigits = "new Intl.NumberFormat('en', { minimumSignificantDigits: 3 })";
        Format(ThreeDigits, "1n").Should().Be("1.00").And.Be(Format(ThreeDigits, "1"));
        Format(ThreeDigits, "-5n").Should().Be("-5.00").And.Be(Format(ThreeDigits, "-5"));

        const string TwoDigits = "new Intl.NumberFormat('en-US', { maximumSignificantDigits: 2 })";
        Format(TwoDigits, "1234n").Should().Be("1,200").And.Be(Format(TwoDigits, "1234"));

        // a value no double holds keeps every digit the rounding leaves
        Format("new Intl.NumberFormat('en-US', { minimumSignificantDigits: 3, maximumSignificantDigits: 5 })",
                "'12344501000000000000000000000000000'")
            .Should().Be("12,345,000,000,000,000,000,000,000,000,000,000");

        const string Usd =
            "new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD', maximumSignificantDigits: 2 })";
        Format(Usd, "1234n").Should().Be("$1,200").And.Be(Format(Usd, "1234"));
    }

    /// <summary>
    /// A Number's digits are the seventeen <c>Number::toString</c> can write, in the string lane as much
    /// as in the parts lane: https://tc39.es/ecma402/#sec-tointlmathematicalvalue reads a Number by
    /// parsing that string, and never by rounding it again.
    /// </summary>
    /// <remarks>
    /// The defect: <c>FormatDecimal</c> handed the value to <c>double.ToString("#,##0.###")</c>, and a
    /// .NET custom numeric format string rounds at fifteen significant digits. So
    /// <c>format(12345678901234567890)</c> wrote <c>"12,345,678,901,234,600,000"</c> against the parts'
    /// <c>"12,345,678,901,234,567,000"</c> — and <c>style: "unit"</c> reported the first, because
    /// <c>FormatUnit</c> formatted its number with <c>FormatDecimal</c>.
    /// </remarks>
    [Fact]
    public void TheStringLaneKeepsEverySignificantDigitTheValueHas()
    {
        // 12345678901234567890 as a decimal literal does not parse to the same double on every target
        // framework this builds for, so the value is written as the double the issue is about — the one
        // Number::toString spells with seventeen significant digits and .NET's "#,##0.###" with fifteen.
        const string Value = "1.2345678901234567e19";
        _engine.Evaluate($"({Value}).toString()").AsString().Should().Be("12345678901234567000");

        const string Expected = "12,345,678,901,234,567,000";
        const string Plain = "new Intl.NumberFormat('en-US')";
        Format(Plain, Value).Should().Be(Expected);
        Join(Plain, Value).Should().Be(Expected);

        const string Meter = "new Intl.NumberFormat('en-US', { style: 'unit', unit: 'meter' })";
        Format(Meter, Value).Should().Be(Expected + " m");
        Join(Meter, Value).Should().Be(Expected + " m");

        const string Usd = "new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD' })";
        Format(Usd, Value).Should().Be("$" + Expected + ".00");
    }

    /// <summary>
    /// A compact mantissa is written from digits, so it is written for a value of any size:
    /// https://tc39.es/ecma402/#sec-computeexponentformagnitude stops at the largest abbreviation the
    /// locale has, and everything above it is the mantissa spelled out.
    /// </summary>
    /// <remarks>
    /// The defect: both compact lanes split their scaled value with <c>(long) Math.Truncate(...)</c>, and
    /// .NET pins an out-of-range conversion rather than throwing — so they agreed, on
    /// <c>long.MaxValue</c>'s digits, and <c>format(1e300)</c> was <c>"9223372036854775807T"</c>.
    /// </remarks>
    [Fact]
    public void ACompactMantissaPastTheRangeOfALongIsStillItsOwnDigits()
    {
        const string Compact = "new Intl.NumberFormat('en-US', { notation: 'compact' })";

        // there is no abbreviation past a trillion, so 1e300 is 10^288 of them
        var trillions = "1" + string.Concat(Enumerable.Repeat(",000", 96)) + "T";
        Format(Compact, "1e300").Should().Be(trillions);
        Join(Compact, "1e300").Should().Be(trillions);
    }

    /// <summary>
    /// The number of a notation is grouped as any other, by the sizes of the style's pattern and the locale's minimum, under the
    /// notation's own default: compact groups from two digits before the separator on
    /// (https://tc39.es/ecma402/#sec-intl.numberformat). The values are Node 26's.
    /// </summary>
    [Theory]
    [InlineData("en", "{ notation: 'compact' }", "1e15", "1000T")]
    [InlineData("en", "{ notation: 'compact' }", "1e16", "10,000T")]
    [InlineData("en", "{ notation: 'compact' }", "1e21", "1,000,000,000T")]
    [InlineData("en", "{ notation: 'compact', useGrouping: 'always' }", "1e15", "1,000T")]
    [InlineData("en", "{ notation: 'compact', useGrouping: false }", "1e16", "10000T")]
    [InlineData("es", "{ notation: 'compact' }", "1e16", "10.000\u00a0B")]
    [InlineData("en", "{ notation: 'scientific', minimumIntegerDigits: 6 }", "1234", "000,001.234E3")]
    public void TheNumberOfANotationIsGrouped(string locale, string options, string value, string expected)
    {
        var formatter = $"new Intl.NumberFormat('{locale}', {options})";
        Format(formatter, value).Should().Be(expected);
        Join(formatter, value).Should().Be(expected);
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-tointlmathematicalvalue keeps every digit of a string and of a BigInt, so a notation finds
    /// its exponent and rounds from those digits and not from the nearest Number. The values are Node 26's.
    /// </summary>
    [Theory]
    [InlineData("notation: 'compact', roundingMode: 'ceil'", "'1000.0000000000000001'", "1.1K")]
    [InlineData("notation: 'compact'", "'1049.9999999999999999'", "1K")]
    [InlineData("notation: 'compact'", "'999999.9999999999999999'", "1M")]
    [InlineData("notation: 'compact', roundingMode: 'trunc'", "'999999.9999999999999999'", "999K")]
    [InlineData("notation: 'compact', roundingMode: 'floor'", "'-999999.9999999999999999'", "-1M")]
    [InlineData("notation: 'compact', maximumFractionDigits: 20", "9007199254740993n", "9007.199254740993T")]
    [InlineData("notation: 'compact', maximumFractionDigits: 20", "'999.9999999999999999'", "999.9999999999999999")]
    [InlineData("notation: 'compact', compactDisplay: 'long', maximumFractionDigits: 20", "'-9007199254740993.25'", "-9007.19925474099325 trillion")]
    [InlineData("notation: 'compact', maximumFractionDigits: 20, style: 'percent'", "'1000.0000000000000001'", "100.00000000000000001K%")]
    [InlineData("notation: 'compact', maximumFractionDigits: 20, style: 'currency', currency: 'USD'", "'1000.0000000000000001'", "$1.0000000000000000001K")]
    [InlineData("notation: 'scientific', maximumFractionDigits: 20", "'9007199254740993.25'", "9.00719925474099325E15")]
    [InlineData("notation: 'scientific', maximumFractionDigits: 20", "'-0.00012345678901234567891'", "-1.2345678901234567891E-4")]
    [InlineData("notation: 'scientific', maximumSignificantDigits: 21", "1234567890123456789012345n", "1.23456789012345678901E24")]
    [InlineData("notation: 'scientific'", "10n ** 400n", "1E400")]
    [InlineData("notation: 'scientific'", "0n", "0E0")]
    [InlineData("notation: 'engineering', maximumFractionDigits: 20", "'99999.99999999999999999'", "99.99999999999999999999E3")]
    [InlineData("notation: 'engineering', maximumFractionDigits: 20", "'1.5e-7'", "150E-9")]
    public void ANotationWritesEveryDigitOfAStringOrBigInt(string options, string value, string expected)
    {
        var formatter = $"new Intl.NumberFormat('en', {{ {options} }})";
        Format(formatter, value).Should().Be(expected);
        Join(formatter, value).Should().Be(expected);
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-partitionnumberpattern puts what
    /// https://tc39.es/ecma402/#sec-partitionnotationsubpattern returns where the style's pattern has its number, so the
    /// currency, the percent sign and the unit stand around the abbreviation or the exponent. The values are Node 26's, except
    /// that it calls the percent sign of compact notation a <c>unit</c>.
    /// </summary>
    [Theory]
    [InlineData("en", "notation: 'compact', style: 'currency', currency: 'USD'", "1234", "currency:$|integer:1|decimal:.|fraction:2|compact:K")]
    [InlineData("en", "notation: 'compact', style: 'currency', currency: 'USD'", "-1234567", "minusSign:-|currency:$|integer:1|decimal:.|fraction:2|compact:M")]
    [InlineData("de", "notation: 'compact', style: 'currency', currency: 'EUR'", "1234567", "integer:1|decimal:,|fraction:2|literal:\u00a0|compact:Mio.|literal:\u00a0|currency:€")]
    [InlineData("ja", "notation: 'compact', style: 'currency', currency: 'USD'", "1234567", "currency:$|integer:123|compact:万")]
    [InlineData("en", "notation: 'scientific', style: 'currency', currency: 'USD'", "1234", "currency:$|integer:1|decimal:.|fraction:234|exponentSeparator:E|exponentInteger:3")]
    [InlineData("de", "notation: 'scientific', style: 'currency', currency: 'EUR'", "-0.00012", "minusSign:-|integer:1|decimal:,|fraction:2|exponentSeparator:E|exponentMinusSign:-|exponentInteger:4|literal:\u00a0|currency:€")]
    [InlineData("en", "notation: 'compact', style: 'percent'", "1234", "integer:123|compact:K|percentSign:%")]
    [InlineData("en", "notation: 'compact', style: 'percent'", "0.5", "integer:50|percentSign:%")]
    [InlineData("en", "notation: 'engineering', style: 'percent'", "1234", "integer:123|exponentSeparator:E|exponentInteger:3|percentSign:%")]
    [InlineData("tr", "notation: 'scientific', style: 'percent'", "-12", "minusSign:-|percentSign:%|integer:1|exponentSeparator:E|exponentInteger:3")]
    [InlineData("en", "notation: 'compact', style: 'unit', unit: 'meter'", "1234567", "integer:1|decimal:.|fraction:2|compact:M|literal: |unit:m")]
    [InlineData("en", "notation: 'compact', compactDisplay: 'long', style: 'unit', unit: 'meter'", "1234567", "integer:1|decimal:.|fraction:2|literal: |compact:million|literal: |unit:m")]
    [InlineData("en", "notation: 'compact', style: 'unit', unit: 'percent'", "1234", "integer:1|decimal:.|fraction:2|compact:K|unit:%")]
    [InlineData("en", "notation: 'scientific', style: 'unit', unit: 'meter'", "1234567", "integer:1|decimal:.|fraction:235|exponentSeparator:E|exponentInteger:6|literal: |unit:m")]
    public void ANotationStandsInsideTheStylesPattern(string locale, string options, string value, string expected)
    {
        var formatter = $"new Intl.NumberFormat('{locale}', {{ {options} }})";
        _engine.Evaluate($"{formatter}.formatToParts({value}).map(function (p) {{ return p.type + ':' + p.value; }}).join('|')")
            .AsString().Should().Be(expected);
        Format(formatter, value).Should().Be(Join(formatter, value));
    }

    /// <summary>
    /// CLDR has one compact pattern for a currency's symbol: short, without an accounting form. An amount too small to abbreviate
    /// has the ordinary pattern. The values are Node 26's.
    /// </summary>
    [Theory]
    [InlineData("notation: 'compact', currencySign: 'accounting'", "-1234", "-$1.2K")]
    [InlineData("notation: 'compact', currencySign: 'accounting'", "-12", "($12)")]
    [InlineData("notation: 'scientific', currencySign: 'accounting'", "-1234", "($1.234E3)")]
    [InlineData("notation: 'compact', compactDisplay: 'long'", "1234", "$1.2K")]
    public void ACompactCurrencyIsShortAndHasNoAccountingForm(string options, string value, string expected)
        => Format($"new Intl.NumberFormat('en', {{ style: 'currency', currency: 'USD', {options} }})", value).Should().Be(expected);

    /// <summary>
    /// A unit agrees with the whole number and not with the digits before its abbreviation or exponent: 1K is 1000. The values
    /// are Node 26's.
    /// </summary>
    [Theory]
    [InlineData("en", "compact", "1", "1 meter")]
    [InlineData("en", "compact", "1000", "1K meters")]
    [InlineData("en", "scientific", "1", "1E0 meter")]
    [InlineData("en", "scientific", "10", "1E1 meters")]
    [InlineData("en", "scientific", "0.1", "1E-1 meters")]
    [InlineData("ru", "compact", "2", "2 метра")]
    [InlineData("ru", "compact", "2000", "2 тыс. метров")]
    [InlineData("fr", "scientific", "1.5", "1,5E0 mètre")]
    [InlineData("fr", "scientific", "15", "1,5E1 mètres")]
    public void TheUnitOfANotationAgreesWithTheWholeNumber(string locale, string notation, string value, string expected)
        => Format($"new Intl.NumberFormat('{locale}', {{ notation: '{notation}', style: 'unit', unit: 'meter', unitDisplay: 'long' }})", value)
            .Replace('\u00a0', ' ').Should().Be(expected);

    /// <summary>
    /// https://tc39.es/ecma402/#sec-partitionnumberpattern multiplies and divides a mathematical value, so scaling adds no digits
    /// for a rounding mode to act on, and a percentage can be larger than any double.
    /// </summary>
    [Theory]
    [InlineData("style: 'percent', maximumFractionDigits: 20", "0.07", "7%")]
    [InlineData("style: 'percent', roundingMode: 'ceil'", "0.07", "7%")]
    [InlineData("style: 'percent', roundingMode: 'floor'", "0.29", "29%")]
    [InlineData("style: 'percent', notation: 'scientific'", "1.7e308", "2E310%")]
    [InlineData("notation: 'scientific', maximumFractionDigits: 20", "5e-324", "5E-324")]
    [InlineData("notation: 'compact', roundingMode: 'ceil'", "-1250", "-1.2K")]
    [InlineData("notation: 'compact', roundingMode: 'ceil'", "-999999", "-999K")]
    [InlineData("notation: 'compact', roundingMode: 'floor'", "-999999", "-1M")]
    public void ScalingKeepsTheValuesOwnDigits(string options, string value, string expected)
        => Format($"new Intl.NumberFormat('en', {{ {options} }})", value).Should().Be(expected);

    [Fact]
    public void APercentageLargerThanADoubleIsWrittenWhole()
        => Format("new Intl.NumberFormat('en', { style: 'percent' })", "1.7e308").Should()
            .Be("17" + string.Concat(Enumerable.Repeat(",000", 103)) + "%");

    /// <summary>
    /// https://tc39.es/ecma402/#sec-partitionnumberpattern computes the exponent first and runs
    /// https://tc39.es/ecma402/#sec-formatnumberstring over the scaled value, so a notation's mantissa
    /// reads <c>[[MinimumSignificantDigits]]</c> and <c>[[MaximumSignificantDigits]]</c> the way a
    /// standard-notation number does.
    /// </summary>
    /// <remarks>
    /// The defect: the three notation lanes rounded a mantissa of their own at
    /// <c>maximumFractionDigits</c> and read neither option, so both lanes agreed on an answer that
    /// ignored it — <c>"1.235E4"</c> for 12345 at <c>maximumSignificantDigits: 2</c>, and <c>"12K"</c> at
    /// <c>maximumSignificantDigits: 4</c>.
    /// </remarks>
    [Fact]
    public void ANotationsMantissaReadsTheSignificantDigitOptions()
    {
        const string Scientific =
            "new Intl.NumberFormat('en-US', { notation: 'scientific', maximumSignificantDigits: 2 })";
        Format(Scientific, "12345").Should().Be("1.2E4");
        Join(Scientific, "12345").Should().Be("1.2E4");

        const string Engineering =
            "new Intl.NumberFormat('en-US', { notation: 'engineering', maximumSignificantDigits: 2 })";
        Format(Engineering, "12345").Should().Be("12E3");
        Join(Engineering, "12345").Should().Be("12E3");

        const string Compact =
            "new Intl.NumberFormat('en-US', { notation: 'compact', maximumSignificantDigits: 4 })";
        Format(Compact, "12345").Should().Be("12.35K");
        Join(Compact, "12345").Should().Be("12.35K");

        // the minimum is a floor under a notation too
        const string Padded =
            "new Intl.NumberFormat('en-US', { notation: 'scientific', minimumSignificantDigits: 4 })";
        Format(Padded, "1000").Should().Be("1.000E3");
        Join(Padded, "1000").Should().Be("1.000E3");
    }

    /// <summary>
    /// Compact notation with no digit option of its own is the one case
    /// https://tc39.es/ecma402/#sec-setnumberformatdigitoptions configures itself: one to two significant
    /// digits at more-precision against no fraction digits, which is what it resolves to.
    /// </summary>
    /// <remarks>
    /// That rounding is the reason <c>1234</c> is <c>"1.2K"</c> and <c>12345</c> is <c>"12K"</c>, and it
    /// used to be open-coded in the compact lanes as "two significant figures" instead of being read from
    /// the formatter — which is why the significant-digit options had nowhere to arrive.
    /// </remarks>
    [Fact]
    public void CompactResolvesTheDigitOptionsTheAlgorithmGivesIt()
    {
        var resolved = _engine.Evaluate(
            "JSON.stringify(new Intl.NumberFormat('en-US', { notation: 'compact' }).resolvedOptions())").AsString();

        resolved.Should().Contain("\"minimumFractionDigits\":0");
        resolved.Should().Contain("\"maximumFractionDigits\":0");
        resolved.Should().Contain("\"minimumSignificantDigits\":1");
        resolved.Should().Contain("\"maximumSignificantDigits\":2");
        resolved.Should().Contain("\"roundingPriority\":\"morePrecision\"");

        const string Compact = "new Intl.NumberFormat('en-US', { notation: 'compact' })";
        Format(Compact, "1234").Should().Be("1.2K");
        Format(Compact, "12345").Should().Be("12K");

        // an explicit digit option is the formatter's own, so the default is not applied over it
        var explicitly = _engine.Evaluate(
            "JSON.stringify(new Intl.NumberFormat('en-US', { notation: 'compact', maximumFractionDigits: 2 })"
            + ".resolvedOptions())").AsString();
        explicitly.Should().Contain("\"roundingPriority\":\"auto\"");
        explicitly.Should().NotContain("minimumSignificantDigits");
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-computeexponent re-reads the exponent when rounding the mantissa
    /// carries it into the next magnitude, which is what its own note is about.
    /// </summary>
    /// <remarks>
    /// The defect: the compact lanes picked an abbreviation from the unrounded value and never looked
    /// again, so 999999 rounded to a thousand thousands and was written <c>"1000K"</c> rather than
    /// <c>"1M"</c>.
    /// </remarks>
    [Fact]
    public void ACompactMantissaThatRoundsUpTakesTheNextAbbreviation()
    {
        const string Compact = "new Intl.NumberFormat('en-US', { notation: 'compact' })";
        Format(Compact, "999999").Should().Be("1M");
        Join(Compact, "999999").Should().Be("1M");
        Format(Compact, "999999999").Should().Be("1B");
        Format(Compact, "999").Should().Be("999");
    }

    private string Format(string formatter, string value)
        => _engine.Evaluate($"{formatter}.format({value})").AsString();

    private string Join(string formatter, string value)
        => _engine.Evaluate(
            $"{formatter}.formatToParts({value}).map(function (p) {{ return p.value; }}).join('')").AsString();

    private string Parts(string formatter, string value)
        => _engine.Evaluate($"JSON.stringify({formatter}.formatToParts({value}))").AsString();

    private string Range(string formatter, string start, string end)
        => _engine.Evaluate($"{formatter}.formatRange({start}, {end})").AsString();

    private string JoinRange(string formatter, string start, string end)
        => _engine.Evaluate(
            $"{formatter}.formatRangeToParts({start}, {end}).map(function (p) {{ return p.value; }}).join('')")
            .AsString();

    private string PartValue(string formatter, string value, string type)
        => _engine.Evaluate(
            $"{formatter}.formatToParts({value}).filter(function (p) {{ return p.type === '{type}'; }})[0].value")
            .AsString();

    private void AssertNoMismatch(string script)
    {
        var mismatches = _engine.Evaluate(script).AsString();
        mismatches.Should().Be("[]", "every part list joins back to the string the same formatter writes");
    }

    private static string JsArrayOf(string[] values) => "['" + string.Join("', '", values) + "']";
}

file sealed class NoBreakUnits() : DefaultCldrProvider(EveryLanguage.Provider)
{
    public override UnitPatterns? GetUnitPatterns(string locale, string unit, string style)
        => new() { DisplayName = unit, One = "{0}\u00a0an", Other = "{0}\u00a0ans" };
}
