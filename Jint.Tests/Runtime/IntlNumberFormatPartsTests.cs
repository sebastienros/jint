#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// <c>Intl.NumberFormat</c>'s two lanes are one algorithm.
/// https://tc39.es/ecma402/#sec-formatnumeric defines <c>format</c> as the concatenation of exactly the
/// parts https://tc39.es/ecma402/#sec-formatnumerictoparts returns, both of them
/// https://tc39.es/ecma402/#sec-partitionnumberpattern, so the digits, the separators and the pattern text
/// are the same characters read two ways.
/// </summary>
public class IntlNumberFormatPartsTests
{
    private readonly Engine _engine = new();

    private static readonly string[] Locales = ["en", "en-US", "de-DE", "fr-FR", "pt-PT", "ar-EG", "ja-JP"];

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
        "{ notation: 'scientific' }",
        "{ notation: 'engineering' }",
        "{ notation: 'compact' }",
        "{ notation: 'compact', compactDisplay: 'long' }"
    ];

    private const string Values =
        "[0, 1, -1, 0.5, 1234.5, -1234.5, 1234567.891, 12345678901234, NaN, Infinity, -Infinity]";

    /// <summary>
    /// The parts of every value join back to the string: a unit pattern's prefix, a currency's sign and
    /// fraction, scientific notation of zero, and the style around NaN and infinity included.
    /// </summary>
    [Fact]
    public void PartsConcatenateToFormat()
    {
        AssertNoMismatch(
            $$"""
            (function () {
                var bad = [];
                var locales = {{JsArrayOf(Locales)}};
                var optionSets = [{{string.Join(", ", OptionSets)}}];
                var values = {{Values}};
                for (var l = 0; l < locales.length; l++) {
                    for (var o = 0; o < optionSets.length; o++) {
                        var nf = new Intl.NumberFormat(locales[l], optionSets[o]);
                        for (var v = 0; v < values.length; v++) {
                            var joined = nf.formatToParts(values[v]).map(function (p) { return p.value; }).join('');
                            var formatted = nf.format(values[v]);
                            if (joined !== formatted) {
                                bad.push(locales[l] + '/' + JSON.stringify(optionSets[o]) + '/' + values[v]
                                    + ': format=' + formatted + ' parts=' + joined);
                            }
                        }
                    }
                }
                return JSON.stringify(bad);
            })()
            """);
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
    /// datum in both lanes: <c>ar</c> prefixes U+061C ARABIC LETTER MARK, which the string lane wrote for a
    /// plain number and not for a currency.
    /// </summary>
    /// <remarks>
    /// The sign itself is read back out of the formatter rather than written here, because it is locale data
    /// and the two frameworks do not carry the same: .NET gives <c>ar</c> the directionality mark, .NET
    /// Framework a plain hyphen.
    /// </remarks>
    [Fact]
    public void TheCurrencySignIsTheOneTheLocaleWrites()
    {
        var minusSign = PartValue("new Intl.NumberFormat('ar-EG')", "-5", "minusSign");
        var plusSign = PartValue("new Intl.NumberFormat('ar-EG', { signDisplay: 'always' })", "5", "plusSign");

        const string Egp = "new Intl.NumberFormat('ar-EG', { style: 'currency', currency: 'EGP' })";
        Format(Egp, "-5").Should().StartWith(minusSign).And.Be(Join(Egp, "-5"));

        const string Always =
            "new Intl.NumberFormat('ar-EG', { style: 'currency', currency: 'EGP', signDisplay: 'always' })";
        Format(Always, "5").Should().StartWith(plusSign).And.Be(Join(Always, "5"));

        // ar has no accounting parentheses, so accounting falls through to the same negative pattern
        const string Accounting =
            "new Intl.NumberFormat('ar-EG', { style: 'currency', currency: 'EGP', currencySign: 'accounting' })";
        Format(Accounting, "-5").Should().StartWith(minusSign).And.Be(Join(Accounting, "-5"));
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

    private string Format(string formatter, string value)
        => _engine.Evaluate($"{formatter}.format({value})").AsString();

    private string Join(string formatter, string value)
        => _engine.Evaluate(
            $"{formatter}.formatToParts({value}).map(function (p) {{ return p.value; }}).join('')").AsString();

    private string Parts(string formatter, string value)
        => _engine.Evaluate($"JSON.stringify({formatter}.formatToParts({value}))").AsString();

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
