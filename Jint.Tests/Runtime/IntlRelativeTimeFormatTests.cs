#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// <c>Intl.RelativeTimeFormat</c> writes CLDR 48's patterns in every locale, each plural category its locale has, and the
/// phrases <c>numeric: "auto"</c> writes for -2 to 2: https://tc39.es/ecma402/#sec-PartitionRelativeTimePattern. Every
/// expected value is what Node 26 (ICU 78.3, CLDR 48) writes.
/// </summary>
public class IntlRelativeTimeFormatTests
{
    [Theory]
    [InlineData("ar", "long", "always", "3", "day", "خلال 3 أيام")]
    [InlineData("ar", "long", "always", "11", "day", "خلال 11 يومًا")]
    [InlineData("ar", "long", "always", "100", "day", "خلال 100 يوم")]
    [InlineData("ar", "long", "always", "2", "day", "خلال يومين")]
    [InlineData("pl", "long", "always", "2", "hour", "za 2 godziny")]
    [InlineData("pl", "long", "always", "5", "hour", "za 5 godzin")]
    [InlineData("pl", "long", "always", "22", "hour", "za 22 godziny")]
    [InlineData("pl", "long", "always", "1.5", "hour", "za 1,5 godziny")]
    [InlineData("ru", "short", "always", "-21", "minute", "21 мин. назад")]
    [InlineData("uk", "long", "always", "-11", "hour", "11 годин тому")]
    [InlineData("cy", "long", "always", "2", "week", "ymhen pythefnos")]
    [InlineData("cy", "long", "always", "3", "week", "ymhen 3 wythnos")]
    [InlineData("cy", "long", "always", "0", "week", "ymhen 0 wythnos")]
    [InlineData("he", "long", "always", "-2", "year", "לפני שנתיים")]
    [InlineData("ga", "long", "always", "3", "year", "i gceann 3 bliana")]
    [InlineData("sl", "long", "always", "103", "day", "čez 103 dni")]
    [InlineData("lt", "long", "always", "1.5", "day", "po 1,5 dienos")]
    [InlineData("fr", "long", "always", "1.5", "day", "dans 1,5 jour")]
    [InlineData("fr", "long", "always", "2", "day", "dans 2 jours")]
    [InlineData("pt-PT", "long", "always", "1", "month", "dentro de 1 mês")]
    [InlineData("ja", "narrow", "always", "3", "month", "3か月後")]
    [InlineData("fi", "narrow", "always", "-5", "second", "5 s sitten")]
    [InlineData("en", "short", "always", "-2", "year", "2 yr. ago")]
    [InlineData("en-GB", "short", "always", "-2", "year", "2 yr ago")]
    [InlineData("de", "long", "auto", "-2", "day", "vorgestern")]
    [InlineData("de", "long", "auto", "2", "day", "übermorgen")]
    [InlineData("de", "long", "auto", "-1", "year", "letztes Jahr")]
    [InlineData("es", "long", "auto", "-2", "day", "anteayer")]
    [InlineData("zh", "long", "auto", "2", "day", "后天")]
    [InlineData("ko", "long", "auto", "-1", "week", "지난주")]
    [InlineData("en", "short", "auto", "-1", "quarter", "last qtr.")]
    [InlineData("en", "long", "auto", "0", "second", "now")]
    [InlineData("en", "long", "auto", "-0", "day", "today")]
    [InlineData("en", "long", "auto", "1", "day", "tomorrow")]
    public void WritesTheLocalesCldrPatterns(string locale, string style, string numeric, string value, string unit, string expected)
    {
        EveryLanguage.NewEngine().Evaluate($"new Intl.RelativeTimeFormat('{locale}', {{ style: '{style}', numeric: '{numeric}' }}).format({value}, '{unit}')")
            .AsString().Should().Be(expected);
    }

    /// <summary>
    /// <c>numeric: "auto"</c> looks its phrase up by the value's string, so a value that is not an integer has none: 0.6 days
    /// is not "tomorrow", and 2.5 days in German is not "übermorgen".
    /// </summary>
    [Theory]
    [InlineData("en", "0.6", "in 0.6 days")]
    [InlineData("en", "-1.5", "1.5 days ago")]
    [InlineData("de", "2.5", "in 2,5 Tagen")]
    public void OnlyAnIntegerHasAPhrase(string locale, string value, string expected)
    {
        EveryLanguage.NewEngine().Evaluate($"new Intl.RelativeTimeFormat('{locale}', {{ numeric: 'auto' }}).format({value}, 'day')")
            .AsString().Should().Be(expected);
    }

    [Fact]
    public void FormatsToPartsAroundThePatternsNumber()
    {
        var engine = EveryLanguage.NewEngine();
        engine.Evaluate("JSON.stringify(new Intl.RelativeTimeFormat('de', { numeric: 'auto' }).formatToParts(-2, 'day'))").AsString()
            .Should().Be("""[{"type":"literal","value":"vorgestern"}]""");
        engine.Evaluate("JSON.stringify(new Intl.RelativeTimeFormat('de', { numeric: 'auto' }).formatToParts(3, 'day'))").AsString()
            .Should().Be("""[{"type":"literal","value":"in "},{"type":"integer","value":"3","unit":"day"},{"type":"literal","value":" Tagen"}]""");
        engine.Evaluate("JSON.stringify(new Intl.RelativeTimeFormat('ar').formatToParts(-11, 'month'))").AsString()
            .Should().Be("""[{"type":"literal","value":"قبل "},{"type":"integer","value":"11","unit":"month"},{"type":"literal","value":" شهرًا"}]""");
    }
}
