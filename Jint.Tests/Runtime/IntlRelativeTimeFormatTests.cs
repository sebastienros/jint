#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// <c>Intl.RelativeTimeFormat</c> writes CLDR 48's patterns in every locale, each plural category its locale has, and the
/// phrases <c>numeric: "auto"</c> writes for -2 to 2: https://tc39.es/ecma402/#sec-PartitionRelativeTimePattern. Every
/// expected value is what Node 26 (ICU 78.3, CLDR 48) writes.
/// </summary>
public class IntlRelativeTimeFormatTests
{
    [TestCase("ar", "long", "always", "3", "day", "خلال 3 أيام")]
    [TestCase("ar", "long", "always", "11", "day", "خلال 11 يومًا")]
    [TestCase("ar", "long", "always", "100", "day", "خلال 100 يوم")]
    [TestCase("ar", "long", "always", "2", "day", "خلال يومين")]
    [TestCase("pl", "long", "always", "2", "hour", "za 2 godziny")]
    [TestCase("pl", "long", "always", "5", "hour", "za 5 godzin")]
    [TestCase("pl", "long", "always", "22", "hour", "za 22 godziny")]
    [TestCase("pl", "long", "always", "1.5", "hour", "za 1,5 godziny")]
    [TestCase("ru", "short", "always", "-21", "minute", "21 мин. назад")]
    [TestCase("uk", "long", "always", "-11", "hour", "11 годин тому")]
    [TestCase("cy", "long", "always", "2", "week", "ymhen pythefnos")]
    [TestCase("cy", "long", "always", "3", "week", "ymhen 3 wythnos")]
    [TestCase("cy", "long", "always", "0", "week", "ymhen 0 wythnos")]
    [TestCase("he", "long", "always", "-2", "year", "לפני שנתיים")]
    [TestCase("ga", "long", "always", "3", "year", "i gceann 3 bliana")]
    [TestCase("sl", "long", "always", "103", "day", "čez 103 dni")]
    [TestCase("lt", "long", "always", "1.5", "day", "po 1,5 dienos")]
    [TestCase("fr", "long", "always", "1.5", "day", "dans 1,5 jour")]
    [TestCase("fr", "long", "always", "2", "day", "dans 2 jours")]
    [TestCase("pt-PT", "long", "always", "1", "month", "dentro de 1 mês")]
    [TestCase("ja", "narrow", "always", "3", "month", "3か月後")]
    [TestCase("fi", "narrow", "always", "-5", "second", "5 s sitten")]
    [TestCase("en", "short", "always", "-2", "year", "2 yr. ago")]
    [TestCase("en-GB", "short", "always", "-2", "year", "2 yr ago")]
    [TestCase("de", "long", "auto", "-2", "day", "vorgestern")]
    [TestCase("de", "long", "auto", "2", "day", "übermorgen")]
    [TestCase("de", "long", "auto", "-1", "year", "letztes Jahr")]
    [TestCase("es", "long", "auto", "-2", "day", "anteayer")]
    [TestCase("zh", "long", "auto", "2", "day", "后天")]
    [TestCase("ko", "long", "auto", "-1", "week", "지난주")]
    [TestCase("en", "short", "auto", "-1", "quarter", "last qtr.")]
    [TestCase("en", "long", "auto", "0", "second", "now")]
    [TestCase("en", "long", "auto", "-0", "day", "today")]
    [TestCase("en", "long", "auto", "1", "day", "tomorrow")]
    public void WritesTheLocalesCldrPatterns(string locale, string style, string numeric, string value, string unit, string expected)
    {
        EveryLanguage.NewEngine().Evaluate($"new Intl.RelativeTimeFormat('{locale}', {{ style: '{style}', numeric: '{numeric}' }}).format({value}, '{unit}')")
            .AsString().Should().Be(expected);
    }

    /// <summary>
    /// <c>numeric: "auto"</c> looks its phrase up by the value's string, so a value that is not an integer has none: 0.6 days
    /// is not "tomorrow", and 2.5 days in German is not "übermorgen".
    /// </summary>
    [TestCase("en", "0.6", "in 0.6 days")]
    [TestCase("en", "-1.5", "1.5 days ago")]
    [TestCase("de", "2.5", "in 2,5 Tagen")]
    public void OnlyAnIntegerHasAPhrase(string locale, string value, string expected)
    {
        EveryLanguage.NewEngine().Evaluate($"new Intl.RelativeTimeFormat('{locale}', {{ numeric: 'auto' }}).format({value}, 'day')")
            .AsString().Should().Be(expected);
    }

    [Test]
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
