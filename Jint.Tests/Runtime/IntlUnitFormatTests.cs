#nullable enable

using Jint.Native.Intl;

namespace Jint.Tests.Runtime;

/// <summary>
/// <c>Intl.NumberFormat</c>'s <c>style: "unit"</c>, whose text is CLDR's in every locale:
/// https://tc39.es/ecma402/#sec-partitionnumberpattern. The expected values are Node 26's.
/// </summary>
public class IntlUnitFormatTests
{
    private readonly Engine _engine = EveryLanguage.NewEngine();

    [Theory]
    [InlineData("es", "year", "long", 12345, "12.345 a\u00f1os")]
    [InlineData("en", "month", "short", 2, "2 mths")]
    [InlineData("de", "month", "long", 1, "1 Monat")]
    [InlineData("zh-TW", "kilometer-per-hour", "long", 5, "\u6bcf\u5c0f\u6642 5 \u516c\u91cc")]
    [InlineData("zh-CN", "kilometer-per-hour", "long", 5, "\u6bcf\u5c0f\u65f65\u516c\u91cc")]
    [InlineData("fr", "liter-per-minute", "long", 2, "2\u00a0litres par minute")]
    [InlineData("de", "gigabyte-per-fluid-ounce", "long", 3, "3 Gigabyte pro Fl\u00fcssigunze")]
    [InlineData("en", "fluid-ounce", "long", 3, "3 fluid ounces")]
    public void TheUnitIsWrittenInTheLocalesLanguage(string locale, string unit, string display, double value, string expected)
    {
        Format(locale, unit, display, value).Should().Be(expected);
    }

    /// <summary>The unit agrees with the plural category of the number, which some languages have more than two of.</summary>
    [Theory]
    [InlineData("ru", 1, "1 \u0434\u0435\u043d\u044c")]
    [InlineData("ru", 3, "3 \u0434\u043d\u044f")]
    [InlineData("ru", 5, "5 \u0434\u043d\u0435\u0439")]
    [InlineData("ru", 21, "21 \u0434\u0435\u043d\u044c")]
    [InlineData("ru", 1.5, "1,5 \u0434\u043d\u044f")]
    [InlineData("cy", 6, "6 diwrnod")]
    [InlineData("fr", 0, "0\u00a0jour")]
    [InlineData("fr", 1.5, "1,5\u00a0jour")]
    [InlineData("fr", 2, "2\u00a0jours")]
    [InlineData("lv", 0, "0 dienu")]
    [InlineData("lv", 21, "21 diena")]
    public void TheUnitAgreesWithTheNumbersPluralCategory(string locale, double value, string expected)
    {
        Format(locale, "day", "long", value).Should().Be(expected);
    }

    /// <summary>The category is that of the digits written: English has 1 second and 1.0 seconds.</summary>
    [Theory]
    [InlineData("{ minimumFractionDigits: 1 }", "1", "1.0 seconds")]
    [InlineData("{ maximumFractionDigits: 0 }", "1.4", "1 second")]
    [InlineData("{ minimumFractionDigits: 1 }", "'1'", "1.0 seconds")]
    [InlineData("{ minimumFractionDigits: 1 }", "'1000000000000000000000000000000'", "1,000,000,000,000,000,000,000,000,000,000.0 seconds")]
    [InlineData("{}", "1n", "1 second")]
    [InlineData("{}", "-1", "-1 second")]
    [InlineData("{}", "NaN", "NaN seconds")]
    public void TheCategoryIsThatOfTheNumberAsWritten(string options, string value, string expected)
    {
        _engine.Evaluate($"new Intl.NumberFormat('en', Object.assign({{ style: 'unit', unit: 'second', unitDisplay: 'long' }}, {options})).format({value})")
            .AsString().Should().Be(expected);
    }

    /// <summary>
    /// Arabic says one and two years without a number, so nothing but the unit is written, whatever the sign. The spaces and
    /// bidi controls at the ends of a unit are literals.
    /// </summary>
    [Theory]
    [InlineData("ar", "year", "long", 1, "unit:\u0633\u0646\u0629")]
    [InlineData("ar", "year", "long", -2, "unit:\u0633\u0646\u062a\u0627\u0646")]
    [InlineData("ar", "year", "long", 3, "integer:3|literal: |unit:\u0633\u0646\u0648\u0627\u062a")]
    [InlineData("ko", "kilometer-per-hour", "long", -5, "unit:\uc2dc\uc18d|literal: |minusSign:-|integer:5|unit:\ud0ac\ub85c\ubbf8\ud130")]
    [InlineData("fr", "kilometer", "narrow", 5, "integer:5|unit:km")]
    public void ThePartsAreThePatterns(string locale, string unit, string display, double value, string expected)
    {
        Parts(locale, $"{{ style: 'unit', unit: '{unit}', unitDisplay: '{display}' }}", value).Should().Be(expected);
    }

    /// <summary>
    /// ICU writes the short and narrow percent unit as the percent style writes its number, without multiplying it, so the sign
    /// is the numbering system's and stands where the locale puts it. The long one is a word.
    /// </summary>
    [Theory]
    [InlineData("tr", "short", "minusSign:-|unit:%|integer:5")]
    [InlineData("de", "narrow", "minusSign:-|integer:5|literal:\u00a0|unit:%")]
    [InlineData("ar", "short", "literal:\u200e|minusSign:-|integer:5|literal:\u200e|unit:%|literal:\u200e")]
    [InlineData("blo", "short", "unit:%|literal:\u00a0|minusSign:-|integer:5")]
    [InlineData("de", "long", "minusSign:-|integer:5|literal: |unit:Prozent")]
    public void ThePercentUnitIsWrittenAsAPercentage(string locale, string display, string expected)
    {
        Parts(locale, $"{{ style: 'unit', unit: 'percent', unitDisplay: '{display}' }}", -5).Should().Be(expected);
    }

    /// <summary>
    /// A provider's patterns displace CLDR's, categories, percent sign and all; for a unit it has none for, CLDR's are written
    /// and not English.
    /// </summary>
    [Fact]
    public void AProvidersPatternsDisplaceCldrs()
    {
        var engine = new Engine(options => options.Intl.CldrProvider = new SomeUnits());

        Format("pl", "day", "long", 1, engine).Should().Be("1 dzie\u0144!");
        Format("pl", "day", "long", 3, engine).Should().Be("3 dni!");
        Format("pl", "day", "long", 5, engine).Should().Be("5 other", "it has no pattern for many");
        Format("pl", "percent", "short", 5, engine).Should().Be("5 pct");
        Format("pl", "hour", "long", 5, engine).Should().Be("5 godzin");
    }

    private string Format(string locale, string unit, string display, double value, Engine? engine = null)
    {
        engine ??= _engine;
        engine.SetValue("value", value);
        return engine.Evaluate($"new Intl.NumberFormat('{locale}', {{ style: 'unit', unit: '{unit}', unitDisplay: '{display}' }}).format(value)").AsString();
    }

    private string Parts(string locale, string options, double value)
    {
        _engine.SetValue("value", value);
        return _engine.Evaluate($"new Intl.NumberFormat('{locale}', {options}).formatToParts(value).map(function (p) {{ return p.type + ':' + p.value; }}).join('|')").AsString();
    }

    private sealed class SomeUnits() : DefaultCldrProvider(EveryLanguage.Provider)
    {
        public override UnitPatterns? GetUnitPatterns(string locale, string unit, string style) => unit switch
        {
            "day" => new UnitPatterns { DisplayName = "dni", One = "{0} dzie\u0144!", Few = "{0} dni!", Other = "{0} other" },
            "percent" => new UnitPatterns { DisplayName = "pct", Other = "{0} pct" },
            _ => null,
        };
    }
}
