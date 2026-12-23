#nullable enable

using Jint.Native.Intl.Data;

namespace Jint.Tests.Runtime;

/// <summary>
/// The separators and signs https://tc39.es/ecma402/#sec-partitionnumberpattern writes are ILND strings of the
/// formatter's locale and numbering system: CLDR's <c>symbols[@numberSystem]</c>, which ICU's
/// <c>DecimalFormatSymbols</c> reads. Every expected value is Node 26's (ICU 78.3, CLDR 48).
/// </summary>
/// <remarks>
/// .NET's <c>NumberFormatInfo</c> was the source until these: it has one set of separators per culture whatever the
/// numbering system, so Latin digits in Arabic and Persian came out with Arabic separators — <c>"1٬234٫5"</c> for
/// <c>"1,234.5"</c> — and its answers differ between .NET Framework and modern .NET.
/// </remarks>
[Parallelizable(ParallelScope.All)]
public class IntlNumberSymbolTests
{
    [TestCase("ar", 1234.5, "1,234.5", TestName = "Latin digits in Arabic take the latn symbols")]
    [TestCase("fa-IR-u-nu-latn", 1234.5, "1,234.5", TestName = "Latin digits in Persian take the latn symbols")]
    [TestCase("ar-EG", 1234.5, "\u0661\u066c\u0662\u0663\u0664\u066b\u0665", TestName = "Arabic-Indic digits take the arab symbols")]
    [TestCase("en-u-nu-arab", 1234.5, "\u0661\u066c\u0662\u0663\u0664\u066b\u0665", TestName = "A locale with no arab symbols of its own takes the root's")]
    [TestCase("de-u-nu-thai", 1234.5, "\u0e51.\u0e52\u0e53\u0e54,\u0e55", TestName = "A system nothing defines symbols for takes the locale's latn ones")]
    [TestCase("fr-u-nu-arab", -1234.5, "\u061c-\u0661\u066c\u0662\u0663\u0664\u066b\u0665", TestName = "French's own arab symbols, which cldr-json does not carry")]
    [TestCase("ur-u-nu-arab", -1234.5, "\u061c-\u0661,\u0662\u0663\u0664\u060c\u0665", TestName = "Urdu's own arab symbols")]
    [TestCase("de-CH", 1234567.5, "1'234'567.5", TestName = "Swiss German groups with an apostrophe")]
    [TestCase("fr", 1234567.5, "1\u202f234\u202f567,5", TestName = "French groups with a narrow no-break space")]
    [TestCase("sv", -5d, "\u22125", TestName = "Swedish writes U+2212 MINUS SIGN")]
    [TestCase("en", -1234.5, "-1,234.5", TestName = "English is what it was")]
    public void FormatWritesTheSymbolsOfTheNumberingSystem(string locale, double value, string expected)
    {
        var engine = new Engine();
        engine.SetValue("value", value);
        engine.Evaluate($"new Intl.NumberFormat('{locale}').format(value)").AsString().Should().Be(expected);
    }

    /// <summary>
    /// Number.prototype.toLocaleString and BigInt.prototype.toLocaleString are a NumberFormat's format, and the reported
    /// defect reaches them as it reached the formatter.
    /// </summary>
    [Test]
    public void ToLocaleStringWritesTheSameSymbols()
    {
        var engine = new Engine();
        engine.Evaluate("(1234.5).toLocaleString('ar')").AsString().Should().Be("1,234.5");
        engine.Evaluate("(1234.5).toLocaleString('fa-IR-u-nu-latn')").AsString().Should().Be("1,234.5");
        engine.Evaluate("(12345678901234567890n).toLocaleString('ar')").AsString().Should().Be("12,345,678,901,234,567,890");
    }

    /// <summary>
    /// A sign's bidi controls are not the sign: ICU trims U+200E, U+200F and U+061C off a field, so
    /// <c>formatToParts</c> reports them as literal parts around the sign, the percent sign and an exponent's minus.
    /// </summary>
    [TestCase("ar-EG", "{}", -1234.5, "literal:\u061c|minusSign:-|integer:\u0661|group:\u066c|integer:\u0662\u0663\u0664|decimal:\u066b|fraction:\u0665")]
    [TestCase("ar-EG", "{ style: 'percent' }", -0.5, "literal:\u061c|minusSign:-|integer:\u0665\u0660|percentSign:\u066a|literal:\u061c")]
    [TestCase("fa", "{ signDisplay: 'always' }", 5d, "literal:\u200e|plusSign:+|integer:\u06f5")]
    [TestCase("he", "{ signDisplay: 'always' }", 5d, "literal:\u200e|plusSign:+|integer:5")]
    [TestCase("ar", "{ notation: 'scientific' }", 0.00012, "integer:1|decimal:.|fraction:2|exponentSeparator:E|literal:\u200e|exponentMinusSign:-|exponentInteger:4")]
    [TestCase("sv", "{}", -5d, "minusSign:\u2212|integer:5")]
    public void FormatToPartsSplitsBidiControlsOffTheSigns(string locale, string options, double value, string expected)
    {
        var engine = new Engine();
        engine.SetValue("value", value);
        var parts = engine.Evaluate(
            $"new Intl.NumberFormat('{locale}', {options}).formatToParts(value).map(function (p) {{ return p.type + ':' + p.value; }}).join('|')").AsString();
        parts.Should().Be(expected);

        // format() is still the concatenation of the parts
        var joined = engine.Evaluate(
            $"new Intl.NumberFormat('{locale}', {options}).formatToParts(value).map(function (p) {{ return p.value; }}).join('')").AsString();
        engine.Evaluate($"new Intl.NumberFormat('{locale}', {options}).format(value)").AsString().Should().Be(joined);
    }

    /// <summary>
    /// CLDR's <c>currencyDecimal</c> and <c>currencyGroup</c>: Swiss French writes a franc amount with a full stop, Austrian
    /// German groups a euro amount with one. ICU looks a monetary separator up in the numbering system's symbols and
    /// then in the Latin ones, so the Latin one reaches an Arabic-Indic amount too.
    /// </summary>
    [TestCase("fr-CH", "latn", "CHF", "decimal", ".")]
    [TestCase("fr-CH", "latn", "CHF", "group", "'")]
    [TestCase("de-AT", "latn", "EUR", "group", ".")]
    [TestCase("de-AT", "latn", "EUR", "decimal", ",")]
    [TestCase("fr-CH", "arab", "CHF", "decimal", ".")]
    [TestCase("de-AT", "arab", "EUR", "group", ".")]
    [TestCase("de-AT", "arab", "EUR", "decimal", "\u066b")]
    public void ACurrencyAmountTakesTheMonetarySeparators(string locale, string numberingSystem, string currency, string type, string expected)
    {
        var engine = new Engine();
        engine.Evaluate(
                $$"""
                new Intl.NumberFormat('{{locale}}', { numberingSystem: '{{numberingSystem}}', style: 'currency', currency: '{{currency}}' })
                    .formatToParts(1234.5).filter(function (p) { return p.type === '{{type}}'; })[0].value
                """)
            .AsString().Should().Be(expected);
    }

    /// <summary>Intl.RelativeTimeFormat writes its number with the NumberFormat it built, so the same symbols.</summary>
    [TestCase("ar", -1234.5, "1,234.5")]
    [TestCase("fa-IR-u-nu-latn", 1234.5, "1,234.5")]
    [TestCase("de", 1234.5, "1.234,5")]
    [TestCase("ar-EG", 1234.5, "\u0661\u066c\u0662\u0663\u0664\u066b\u0665")]
    public void RelativeTimeFormatWritesItsNumberWithTheSameSymbols(string locale, double value, string expected)
    {
        var engine = new Engine();
        engine.SetValue("value", value);
        engine.Evaluate(
                $$"""
                new Intl.RelativeTimeFormat('{{locale}}').formatToParts(value, 'day')
                    .filter(function (p) { return p.type !== 'literal'; }).map(function (p) { return p.value; }).join('')
                """)
            .AsString().Should().Be(expected);
    }

    /// <summary>
    /// Intl.DurationFormat writes each number as https://tc39.es/ecma402/#sec-partitiondurationformatpattern's NumberFormat
    /// would, so with the locale's decimal separator, minus sign and group separator.
    /// </summary>
    [TestCase("de", "{ style: 'digital' }", "{ hours: 1, minutes: 2, seconds: 3, milliseconds: 456 }", "1:02:03,456")]
    [TestCase("fr", "{ style: 'digital', fractionalDigits: 3 }", "{ seconds: 3, milliseconds: 456 }", "0:00:03,456")]
    [TestCase("sv", "{ style: 'digital' }", "{ hours: -1, minutes: -2 }", "\u22121:02:00")]
    [TestCase("ar", "{ style: 'digital' }", "{ hours: -1, minutes: -2 }", "\u200e-1:02:00")]
    [TestCase("ar-EG", "{ style: 'digital' }", "{ hours: 1, seconds: 3, milliseconds: 5 }", "\u0661:\u0660\u0660:\u0660\u0663\u066b\u0660\u0660\u0665")]
    public void DurationFormatWritesItsNumbersWithTheSameSymbols(string locale, string options, string duration, string expected)
    {
        var engine = new Engine();
        engine.Evaluate($"new Intl.DurationFormat('{locale}', {options}).format({duration})").AsString().Should().Be(expected);

        // …and formatToParts reports the same characters
        engine.Evaluate($"new Intl.DurationFormat('{locale}', {options}).formatToParts({duration}).map(function (p) {{ return p.value; }}).join('')")
            .AsString().Should().Be(expected);
    }

    /// <summary>Seconds alone, written as a number with their fraction, take the same decimal separator.</summary>
    [Test]
    public void DurationFormatWritesNumericSecondsWithTheDecimalSeparator()
    {
        var engine = new Engine();
        engine.Evaluate("new Intl.DurationFormat('de', { seconds: 'numeric' }).format({ seconds: 3, milliseconds: 456 })")
            .AsString().Should().Be("3,456");
        engine.Evaluate("new Intl.DurationFormat('ar-EG', { seconds: 'numeric' }).format({ seconds: 3, milliseconds: 456 })")
            .AsString().Should().Be("\u0663\u066b\u0664\u0665\u0666");
    }

    [TestCase("de", "{ style: 'digital' }", "{ hours: 1, minutes: 2, seconds: 3, milliseconds: 456 }", "decimal", ",")]
    [TestCase("sv", "{ style: 'digital' }", "{ hours: -1, minutes: -2 }", "minusSign", "\u2212")]
    [TestCase("ar", "{ style: 'digital' }", "{ hours: -1, minutes: -2 }", "minusSign", "-")]
    [TestCase("de-CH", "{ style: 'digital' }", "{ days: 12345 }", "group", "'")]
    public void DurationFormatToPartsReportsTheSymbols(string locale, string options, string duration, string type, string expected)
    {
        var engine = new Engine();
        engine.Evaluate(
                $"new Intl.DurationFormat('{locale}', {options}).formatToParts({duration}).filter(function (p) {{ return p.type === '{type}'; }})[0].value")
            .AsString().Should().Be(expected);
    }

    /// <summary>
    /// The table holds only what differs from a locale's parent, so the lookup has to walk the parents: a region
    /// inherits its language's symbols, and a system the chain defines nothing for falls back to its Latin ones.
    /// </summary>
    [Test]
    public void TheLookupWalksTheLocalesParents()
    {
        NumberSymbolData.Of("de-DE", "latn").Decimal.Should().Be(",", "de-DE is served by de");
        NumberSymbolData.Of("de-AT", "latn").CurrencyGroup.Should().Be(".", "de-AT's own currencyGroup");
        NumberSymbolData.Of("de-AT", "latn").Group.Should().Be("\u00a0", "de-AT's own group");
        NumberSymbolData.Of("en-GB", "arab").Group.Should().Be("\u066c", "the root's arab symbols");
        NumberSymbolData.Of("zh-Hant-TW", "hanidec").Decimal.Should().Be(".", "a system with no symbols takes the latn ones");
        NumberSymbolData.Of("es-MX", "latn").Decimal.Should().Be(".", "es-MX inherits from es-419, not from es");
        NumberSymbolData.Of("xx-unknown", "latn").Decimal.Should().Be(".", "an unknown language is served by the root");
    }

    /// <summary>
    /// The default grouping, "auto", is the locale's: https://tc39.es/ecma402/#sec-partitionnotationsubpattern. CLDR's
    /// <c>minimumGroupingDigits</c> says how many digits the first separator needs before it, and a region can differ from
    /// its language (<c>es-MX</c>, <c>pt-PT</c>, <c>ru-UA</c>). Ewe's is three.
    /// </summary>
    [TestCase("es", "1234", "12.345", "123.456")]
    [TestCase("es-ES", "1234", "12.345", "123.456")]
    [TestCase("es-MX", "1,234", "12,345", "123,456")]
    [TestCase("es-PH", "1234", "12.345", "123.456")]
    [TestCase("it-CH", "1234", "12'345", "123'456")]
    [TestCase("pt", "1.234", "12.345", "123.456")]
    [TestCase("pt-PT", "1234", "12\u00a0345", "123\u00a0456")]
    [TestCase("pt-MZ", "1234", "12\u00a0345", "123\u00a0456")]
    [TestCase("pt-AO", "1\u00a0234", "12\u00a0345", "123\u00a0456")]
    [TestCase("pl", "1234", "12\u00a0345", "123\u00a0456")]
    [TestCase("bg", "1234", "12\u00a0345", "123\u00a0456")]
    [TestCase("hu", "1234", "12\u00a0345", "123\u00a0456")]
    [TestCase("lv", "1234", "12\u00a0345", "123\u00a0456")]
    [TestCase("ru", "1\u00a0234", "12\u00a0345", "123\u00a0456")]
    [TestCase("ru-UA", "1234", "12\u00a0345", "123\u00a0456")]
    [TestCase("ee", "1234", "12345", "123,456")]
    [TestCase("en", "1,234", "12,345", "123,456")]
    public void AutoGroupsFromTheLocalesMinimumOn(string locale, string four, string five, string six)
    {
        var engine = new Engine();
        engine.Evaluate($"[1234, 12345, 123456].map(function (n) {{ return new Intl.NumberFormat('{locale}').format(n); }}).join('|')")
            .AsString().Should().Be($"{four}|{five}|{six}");
    }

    /// <summary>
    /// "always" groups whatever the locale says, and "min2" asks for two digits, or for the locale's number where that is
    /// more, as ICU's <c>Grouper</c> does.
    /// </summary>
    [TestCase("en", "always", "1,234|12,345|123,456")]
    [TestCase("en", "min2", "1234|12,345|123,456")]
    [TestCase("es", "always", "1.234|12.345|123.456")]
    [TestCase("es", "min2", "1234|12.345|123.456")]
    [TestCase("ee", "always", "1,234|12,345|123,456")]
    [TestCase("ee", "min2", "1234|12345|123,456")]
    [TestCase("en-IN", "min2", "1234|12,345|1,23,456")]
    public void TheOtherGroupingsCombineWithTheLocalesMinimum(string locale, string useGrouping, string expected)
    {
        var engine = new Engine();
        engine.Evaluate($"[1234, 12345, 123456].map(function (n) {{ return new Intl.NumberFormat('{locale}', {{ useGrouping: '{useGrouping}' }}).format(n); }}).join('|')")
            .AsString().Should().Be(expected);
    }

    /// <summary>Everything that writes a number through a NumberFormat follows; padding counts as digits.</summary>
    [TestCase("new Intl.NumberFormat('es', { style: 'currency', currency: 'EUR' }).format(1234.5)", "1234,50\u00a0\u20ac")]
    [TestCase("new Intl.NumberFormat('es', { minimumIntegerDigits: 5 }).format(12)", "00.012")]
    [TestCase("(1234).toLocaleString('es')", "1234")]
    [TestCase("(1234n).toLocaleString('es')", "1234")]
    [TestCase("new Intl.RelativeTimeFormat('es').format(1234, 'day')", "dentro de 1234 d\u00edas")]
    [TestCase("new Intl.NumberFormat('es').formatToParts(1234).map(function (p) { return p.type; }).join()", "integer")]
    public void EveryNumberOfTheLocaleFollowsItsMinimum(string expression, string expected)
    {
        new Engine().Evaluate(expression).AsString().Should().Be(expected);
    }

    /// <summary>The numbers are the locale's alone and are looked up through its parents, whatever extensions its tag has.</summary>
    [Test]
    public void TheMinimumGroupingDigitsWalkTheLocalesParents()
    {
        NumberSymbolData.MinimumGroupingDigitsOf("es-ES").Should().Be(2, "es-ES is served by es");
        NumberSymbolData.MinimumGroupingDigitsOf("es-MX").Should().Be(1, "es-MX inherits from es-419, not from es");
        NumberSymbolData.MinimumGroupingDigitsOf("pt-MZ").Should().Be(2, "pt-MZ inherits from pt-PT");
        NumberSymbolData.MinimumGroupingDigitsOf("pt-BR").Should().Be(1, "pt-BR is served by pt");
        NumberSymbolData.MinimumGroupingDigitsOf("xx-unknown").Should().Be(1, "an unknown language is served by the root");
        new Engine().Evaluate("new Intl.NumberFormat('es-u-nu-latn').format(1234)").AsString().Should().Be("1234");
    }
}
