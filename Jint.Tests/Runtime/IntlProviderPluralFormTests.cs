#nullable enable

using Jint.Native.Intl;

namespace Jint.Tests.Runtime;

/// <summary>
/// The patterns of a unit a host's <see cref="ICldrProvider"/> supplies, one for each plural category of the language.
/// https://tc39.es/ecma402/#sec-partitionnumberpattern writes the one for the number as it is written. A provider of this
/// kind keeps the texts of the one it replaces, here those of every language.
/// </summary>
public class IntlProviderPluralFormTests
{
    private readonly Engine _engine = new(options => options.UseLocalization().Intl.CldrProvider = new DaysProvider());

    /// <summary>The text of <c>format</c>, checked to be the text of <c>formatToParts</c> too.</summary>
    private string Format(string constructor, string locale, string options, string value)
    {
        _engine.Execute($"var formatter = new Intl.{constructor}('{locale}', {options}), value = {value};");
        var text = _engine.Evaluate("formatter.format(value)").AsString();
        _engine.Evaluate("formatter.formatToParts(typeof value === 'bigint' ? Number(value) : value).map(p => p.value).join('')").AsString().Should().Be(text);
        return text;
    }

    [Theory]
    [InlineData("pl", "1", "1 dzień")]
    [InlineData("pl", "-1", "-1 dzień")]
    [InlineData("pl", "2", "2 dni (few)")]
    [InlineData("pl", "22", "22 dni (few)")]
    [InlineData("pl", "5", "5 dni (many)")]
    [InlineData("pl", "0", "0 dni (many)")]
    [InlineData("pl", "1.5", "1,5 dnia")]
    [InlineData("pl", "2n", "2 dni (few)")]
    [InlineData("pl", "5n", "5 dni (many)")]
    [InlineData("fr", "0", "0\u00a0jour")]
    [InlineData("fr", "1.5", "1,5\u00a0jour")]
    [InlineData("fr", "2", "2\u00a0jours")]
    // a category without a pattern has the other one
    [InlineData("fr", "1000000n", "1\u00a0000\u00a0000\u00a0jours")]
    [InlineData("fr", "NaN", "NaN\u00a0jours")]
    public void ANumberHasTheFormOfItsPluralCategory(string locale, string value, string expected)
    {
        // The group separator of French depends on the .NET that runs
        Format("NumberFormat", locale, "{ style: 'unit', unit: 'day', unitDisplay: 'long' }", value)
            .Replace('\u202f', '\u00a0').Should().Be(expected);
    }

    /// <summary>The digits decide, not the value: English has 1 day, and 1.0 days.</summary>
    [Theory]
    [InlineData("{ minimumFractionDigits: 1 }", "1", "1.0 days")]
    [InlineData("{ maximumFractionDigits: 0 }", "1.2", "1 day")]
    [InlineData("{ maximumFractionDigits: 0 }", "0.9", "1 day")]
    [InlineData("{ minimumFractionDigits: 1 }", "1n", "1.0 days")]
    public void TheFormIsThatOfTheDigitsThatAreWritten(string digits, string value, string expected)
    {
        Format("NumberFormat", "en", $"{{ style: 'unit', unit: 'day', unitDisplay: 'long', ...{digits} }}", value).Should().Be(expected);
    }

    [Theory]
    [InlineData("{ style: 'long' }", "{ days: 1 }", "1 dzień")]
    [InlineData("{ style: 'long' }", "{ days: 2 }", "2 dni (few)")]
    [InlineData("{ style: 'long' }", "{ days: -5 }", "-5 dni (many)")]
    [InlineData("{ style: 'digital' }", "{ days: 2, hours: 3 }", "2 dni (few), 3:00:00")]
    [InlineData("{ style: 'digital' }", "{ days: -5, hours: -3 }", "-5 dni (many), 3:00:00")]
    public void ADurationHasTheFormOfEachNumber(string options, string duration, string expected)
    {
        Format("DurationFormat", "pl", options, duration).Should().Be(expected);
    }

    /// <summary>The unit that ends a duration of nothing is written with the form of zero, which is <c>one</c> in French.</summary>
    [Fact]
    public void ADurationOfNothingHasTheFormOfZero()
    {
        Format("DurationFormat", "fr", "{ style: 'long', yearsDisplay: 'auto', secondsDisplay: 'always' }", "{ seconds: 0 }")
            .Should().Be("0\u00a0seconde");
    }

    [Theory]
    [InlineData("{ milliseconds: 1, microseconds: 500 }", "1.5 milliseconds")]
    [InlineData("{ milliseconds: 1 }", "1 millisecond")]
    public void ADurationsFractionCounts(string duration, string expected)
    {
        _engine.Evaluate($"new Intl.DurationFormat('en', {{ style: 'long', microseconds: 'numeric' }}).format({duration})")
            .AsString().Should().Be(expected);
    }

    /// <summary>
    /// A pattern can stand for its number: Arabic writes one day and two days as a word alone. Then no part is a digit
    /// either.
    /// </summary>
    [Theory]
    [InlineData("1", "1", "يوم")]
    [InlineData("2", "2", "يومان")]
    [InlineData("3", "3", "3 أيام")]
    [InlineData("11", "11", "11 يومًا")]
    [InlineData("100", "100", "100 يوم")]
    public void APatternCanStandForItsNumber(string number, string days, string expected)
    {
        Format("NumberFormat", "ar", "{ style: 'unit', unit: 'day', unitDisplay: 'long' }", number).Should().Be(expected);
        Format("DurationFormat", "ar", "{ style: 'long' }", $"{{ days: {days} }}").Should().Be(expected);
        Format("DurationFormat", "ar", "{ style: 'digital' }", $"{{ days: {days} }}").Should().Be(expected + ", 0:00:00");
    }

    /// <summary>CLDR separates a French number from its unit with a no-break space, which is no part of the unit's name.</summary>
    [Theory]
    [InlineData("NumberFormat", "{ style: 'unit', unit: 'day', unitDisplay: 'long' }", "2")]
    [InlineData("DurationFormat", "{ style: 'long' }", "{ days: 2 }")]
    public void ANoBreakSpaceSeparatesTheUnit(string constructor, string options, string value)
    {
        _engine.Evaluate($"new Intl.{constructor}('fr', {options}).formatToParts({value}).map(p => p.type + ':' + p.value).join('|')")
            .AsString().Should().Be("integer:2|literal:\u00a0|unit:jours");
    }

    /// <summary>
    /// CLDR's days in four languages. Polish has the same word for two of its categories, so the test tells them apart.
    /// </summary>
    private sealed class DaysProvider : DelegatingCldrProvider
    {
        public override UnitPatterns? GetUnitPatterns(string locale, string unit, string style) => (locale, unit) switch
        {
            ("pl", "day") => new UnitPatterns { DisplayName = unit, One = "{0} dzień", Few = "{0} dni (few)", Many = "{0} dni (many)", Other = "{0} dnia" },
            ("fr", "day") => new UnitPatterns { DisplayName = unit, One = "{0}\u00a0jour", Other = "{0}\u00a0jours" },
            ("fr", "second") => new UnitPatterns { DisplayName = unit, One = "{0}\u00a0seconde", Other = "{0}\u00a0secondes" },
            ("ar", "day") => new UnitPatterns { DisplayName = unit, Zero = "{0} يوم", One = "يوم", Two = "يومان", Few = "{0} أيام", Many = "{0} يومًا", Other = "{0} يوم" },
            _ => base.GetUnitPatterns(locale, unit, style),
        };
    }
}
