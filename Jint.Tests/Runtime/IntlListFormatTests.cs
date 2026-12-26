#nullable enable

using Jint.Native.Intl;

namespace Jint.Tests.Runtime;

/// <summary>
/// <c>Intl.ListFormat</c> writes CLDR 48's list patterns in every locale, composed as
/// https://tc39.es/ecma402/#sec-createpartsfromlist composes them, and picks Spanish's and Hebrew's conjunction by the
/// element that follows it, as ICU does. Every expected value is what Node 26 (ICU 78.3, CLDR 48) writes.
/// </summary>
public class IntlListFormatTests
{
    [Theory]
    [InlineData("fr", "conjunction", "long", "['a', 'b', 'c']", "a, b et c")]
    [InlineData("ja", "conjunction", "long", "['a', 'b', 'c']", "a、b、c")]
    [InlineData("ar", "conjunction", "long", "['a', 'b', 'c']", "a وb وc")]
    [InlineData("zh", "conjunction", "long", "['a', 'b', 'c', 'd']", "a、b、c和d")]
    [InlineData("ko", "conjunction", "long", "['a', 'b', 'c']", "a, b 및 c")]
    [InlineData("th", "conjunction", "long", "['a', 'b', 'c']", "a b และc")]
    [InlineData("fa", "conjunction", "long", "['a', 'b', 'c']", "a،‏ b، و c")]
    [InlineData("de", "disjunction", "short", "['a', 'b', 'c']", "a, b oder c")]
    [InlineData("pt", "disjunction", "long", "['a', 'b', 'c']", "a, b ou c")]
    [InlineData("hi", "disjunction", "long", "['a', 'b']", "a या b")]
    [InlineData("ru", "unit", "short", "['a', 'b', 'c']", "a b c")]
    [InlineData("en", "conjunction", "long", "['a', 'b', 'c']", "a, b, and c")]
    [InlineData("en", "conjunction", "short", "['a', 'b', 'c']", "a, b, & c")]
    [InlineData("en", "unit", "narrow", "['a', 'b', 'c']", "a b c")]
    [InlineData("en-GB", "conjunction", "short", "['a', 'b', 'c']", "a, b and c")]
    [InlineData("fr", "conjunction", "long", "['a']", "a")]
    [InlineData("fr", "conjunction", "long", "[]", "")]
    // A pattern with text after {1}: Maori's and Mongolian's "or" and Tigrinya's "and" close the list.
    [InlineData("mi", "disjunction", "long", "['a', 'b', 'c']", "a, b, c rānei")]
    [InlineData("mn", "disjunction", "long", "['a', 'b', 'c']", "a, b, c зэргийн аль нэг")]
    [InlineData("ti", "conjunction", "long", "['a', 'b', 'c', 'd']", "a፣ b፣ cን dን")]
    // The one locale whose start pattern is not its middle one.
    [InlineData("ff-Adlm", "unit", "long", "['a', 'b', 'c', 'd']", "a⹁ b, c \U0001E92B d")]
    public void WritesTheLocalesCldrPatterns(string locale, string type, string style, string list, string expected)
    {
        EveryLanguage.NewEngine().Evaluate($"new Intl.ListFormat('{locale}', {{ type: '{type}', style: '{style}' }}).format({list})")
            .AsString().Should().Be(expected);
    }

    /// <summary>
    /// Spanish writes "e" for "y" before a word that starts with "i" or "hi" (but "hia", "hie"), and "u" for "o" before
    /// one that starts with "o", "ho" or "8", or is "11"; Hebrew writes "ו-" for "ו" before an element whose first character is not
    /// Hebrew. ICU's ListFormatter picks the two-element and the end pattern so, and only where they are CLDR's "{0} y {1}",
    /// "{0} o {1}" and "{0} ו{1}".
    /// </summary>
    [Theory]
    [InlineData("es", "conjunction", "long", "['agua', 'hielo']", "agua y hielo")]
    [InlineData("es", "conjunction", "long", "['agua', 'hiato']", "agua y hiato")]
    [InlineData("es", "conjunction", "long", "['agua', 'hijo']", "agua e hijo")]
    [InlineData("es-MX", "conjunction", "long", "['a', 'b', 'iglesia']", "a, b e iglesia")]
    [InlineData("es", "conjunction", "long", "['Ibiza', 'agua', 'hielo', 'iglesia']", "Ibiza, agua, hielo e iglesia")]
    [InlineData("es", "disjunction", "long", "['siete', 'ocho']", "siete u ocho")]
    [InlineData("es", "disjunction", "long", "['siete', 'hora']", "siete u hora")]
    [InlineData("es", "disjunction", "long", "['diez', '11']", "diez u 11")]
    [InlineData("es", "disjunction", "long", "['diez', '110']", "diez o 110")]
    [InlineData("es", "unit", "short", "['a', 'hijo']", "a e hijo")]
    [InlineData("es", "unit", "short", "['a', 'b', 'hijo']", "a, b, hijo")]
    [InlineData("ca", "conjunction", "long", "['a', 'iglesia']", "a i iglesia")]
    [InlineData("he", "conjunction", "long", "['א', 'abc']", "א ו-abc")]
    [InlineData("he", "conjunction", "long", "['א', 'שלום']", "א ושלום")]
    [InlineData("he", "conjunction", "long", "['א', '־x']", "א ו־x")]
    [InlineData("he", "conjunction", "long", "['א', '']", "א ו")]
    [InlineData("he", "conjunction", "narrow", "['א', 'ב', '1']", "א, ב ו-1")]
    [InlineData("he", "disjunction", "long", "['א', 'abc']", "א או abc")]
    [InlineData("he", "unit", "long", "['א', 'ב', 'abc']", "א, ב ו-abc")]
    public void PicksTheConjunctionByTheElementAfterIt(string locale, string type, string style, string list, string expected)
    {
        EveryLanguage.NewEngine().Evaluate($"new Intl.ListFormat('{locale}', {{ type: '{type}', style: '{style}' }}).format({list})")
            .AsString().Should().Be(expected);
    }

    [Theory]
    [InlineData("mi", "disjunction", "['a', 'b', 'c']", """[{"type":"element","value":"a"},{"type":"literal","value":", "},{"type":"element","value":"b"},{"type":"literal","value":", "},{"type":"element","value":"c"},{"type":"literal","value":" rānei"}]""")]
    [InlineData("ti", "conjunction", "['a', 'b', 'c', 'd']", """[{"type":"element","value":"a"},{"type":"literal","value":"፣ "},{"type":"element","value":"b"},{"type":"literal","value":"፣ "},{"type":"element","value":"c"},{"type":"literal","value":"ን "},{"type":"element","value":"d"},{"type":"literal","value":"ን"}]""")]
    [InlineData("fa", "conjunction", "['a', 'b', 'c']", "[{\"type\":\"element\",\"value\":\"a\"},{\"type\":\"literal\",\"value\":\"،‏ \"},{\"type\":\"element\",\"value\":\"b\"},{\"type\":\"literal\",\"value\":\"، و \"},{\"type\":\"element\",\"value\":\"c\"}]")]
    [InlineData("he", "conjunction", "['א', 'abc']", """[{"type":"element","value":"א"},{"type":"literal","value":" ו-"},{"type":"element","value":"abc"}]""")]
    [InlineData("es", "disjunction", "['a', 'b', 'ocho']", """[{"type":"element","value":"a"},{"type":"literal","value":", "},{"type":"element","value":"b"},{"type":"literal","value":" u "},{"type":"element","value":"ocho"}]""")]
    public void FormatsToPartsAroundEachPatternsLiterals(string locale, string type, string list, string expected)
    {
        EveryLanguage.NewEngine().Evaluate($"JSON.stringify(new Intl.ListFormat('{locale}', {{ type: '{type}' }}).formatToParts({list}))")
            .AsString().Should().Be(expected);
    }

    [Fact]
    public void FormatsToPartsWithTheStartPattern()
    {
        EveryLanguage.NewEngine().Evaluate("JSON.stringify(new Intl.ListFormat('ff-Adlm', { type: 'unit' }).formatToParts(['a', 'b', 'c', 'd']).map(p => p.value))")
            .AsString().Should().Be("[\"a\",\"⹁ \",\"b\",\", \",\"c\",\" \U0001E92B \",\"d\"]");
    }

    /// <summary>
    /// A provider that has no patterns for a locale leaves CLDR's in place, as the other members that answer null do; one
    /// that answers writes its patterns, each where CreatePartsFromList places it: the end pattern joins the last two
    /// elements, and each pattern before it joins an element to everything after it.
    /// </summary>
    [Fact]
    public void AProvidersPatternsAreComposedAndItsNullIsCldrs()
    {
        var engine = new Engine(options => options.Intl.CldrProvider = new BracketedLists());
        engine.Evaluate("new Intl.ListFormat('fr').format(['a', 'b', 'c', 'd', 'e'])").AsString().Should().Be("<a; [b| [c| (d| e) : ]]>");
        engine.Evaluate("JSON.stringify(new Intl.ListFormat('fr').formatToParts(['a', 'b', 'c']).map(p => p.type[0] + p.value))").AsString()
            .Should().Be("""["l<","ea","l; ","l(","eb","l| ","ec","l) : ","l>"]""");
        engine.Evaluate("new Intl.ListFormat('fr').format(['a', 'b'])").AsString().Should().Be("a / b");
        engine.Evaluate("new Intl.ListFormat('de').format(['a', 'b', 'c'])").AsString().Should().Be("a, b und c");
    }

    private sealed class BracketedLists() : DefaultCldrProvider(EveryLanguage.Provider)
    {
        public override ListPatterns? GetListPatterns(string locale, string type, string style)
            => locale.StartsWith("fr", StringComparison.Ordinal)
                ? new ListPatterns { Start = "<{0}; {1}>", Middle = "[{0}| {1}]", End = "({0}| {1}) : ", Two = "{0} / {1}" }
                : null;
    }
}
