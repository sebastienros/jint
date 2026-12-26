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
public class IntlNumberSymbolTests
{
    [Theory]
    [InlineData("ar", 1234.5, "1,234.5", TestDisplayName = "Latin digits in Arabic take the latn symbols")]
    [InlineData("fa-IR-u-nu-latn", 1234.5, "1,234.5", TestDisplayName = "Latin digits in Persian take the latn symbols")]
    [InlineData("ar-EG", 1234.5, "\u0661\u066c\u0662\u0663\u0664\u066b\u0665", TestDisplayName = "Arabic-Indic digits take the arab symbols")]
    [InlineData("en-u-nu-arab", 1234.5, "\u0661\u066c\u0662\u0663\u0664\u066b\u0665", TestDisplayName = "A locale with no arab symbols of its own takes the root's")]
    [InlineData("de-u-nu-thai", 1234.5, "\u0e51.\u0e52\u0e53\u0e54,\u0e55", TestDisplayName = "A system nothing defines symbols for takes the locale's latn ones")]
    [InlineData("fr-u-nu-arab", -1234.5, "\u061c-\u0661\u066c\u0662\u0663\u0664\u066b\u0665", TestDisplayName = "French's own arab symbols, which cldr-json does not carry")]
    [InlineData("ur-u-nu-arab", -1234.5, "\u061c-\u0661,\u0662\u0663\u0664\u060c\u0665", TestDisplayName = "Urdu's own arab symbols")]
    [InlineData("de-CH", 1234567.5, "1'234'567.5", TestDisplayName = "Swiss German groups with an apostrophe")]
    [InlineData("fr", 1234567.5, "1\u202f234\u202f567,5", TestDisplayName = "French groups with a narrow no-break space")]
    [InlineData("sv", -5d, "\u22125", TestDisplayName = "Swedish writes U+2212 MINUS SIGN")]
    [InlineData("en", -1234.5, "-1,234.5", TestDisplayName = "English is what it was")]
    public void FormatWritesTheSymbolsOfTheNumberingSystem(string locale, double value, string expected)
    {
        var engine = EveryLanguage.NewEngine();
        engine.SetValue("value", value);
        engine.Evaluate($"new Intl.NumberFormat('{locale}').format(value)").AsString().Should().Be(expected);
    }

    /// <summary>
    /// Number.prototype.toLocaleString and BigInt.prototype.toLocaleString are a NumberFormat's format, and the reported
    /// defect reaches them as it reached the formatter.
    /// </summary>
    [Fact]
    public void ToLocaleStringWritesTheSameSymbols()
    {
        var engine = EveryLanguage.NewEngine();
        engine.Evaluate("(1234.5).toLocaleString('ar')").AsString().Should().Be("1,234.5");
        engine.Evaluate("(1234.5).toLocaleString('fa-IR-u-nu-latn')").AsString().Should().Be("1,234.5");
        engine.Evaluate("(12345678901234567890n).toLocaleString('ar')").AsString().Should().Be("12,345,678,901,234,567,890");
    }

    /// <summary>
    /// A sign's bidi controls are not the sign: ICU trims U+200E, U+200F and U+061C off a field, so
    /// <c>formatToParts</c> reports them as literal parts around the sign, the percent sign and an exponent's minus.
    /// </summary>
    [Theory]
    [InlineData("ar-EG", "{}", -1234.5, "literal:\u061c|minusSign:-|integer:\u0661|group:\u066c|integer:\u0662\u0663\u0664|decimal:\u066b|fraction:\u0665")]
    [InlineData("ar-EG", "{ style: 'percent' }", -0.5, "literal:\u061c|minusSign:-|integer:\u0665\u0660|percentSign:\u066a|literal:\u061c")]
    [InlineData("fa", "{ signDisplay: 'always' }", 5d, "literal:\u200e|plusSign:+|integer:\u06f5")]
    [InlineData("he", "{ signDisplay: 'always' }", 5d, "literal:\u200e|plusSign:+|integer:5")]
    [InlineData("ar", "{ notation: 'scientific' }", 0.00012, "integer:1|decimal:.|fraction:2|exponentSeparator:E|literal:\u200e|exponentMinusSign:-|exponentInteger:4")]
    [InlineData("sv", "{}", -5d, "minusSign:\u2212|integer:5")]
    public void FormatToPartsSplitsBidiControlsOffTheSigns(string locale, string options, double value, string expected)
    {
        var engine = EveryLanguage.NewEngine();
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
    /// What https://tc39.es/ecma402/#sec-partitionnotationsubpattern writes between a number and its exponent is the locale's
    /// too, and its numbering system's: CLDR's <c>exponential</c>, <c>E</c> in most. Ukrainian's is a Cyrillic letter.
    /// </summary>
    [Theory]
    [InlineData("en", 1234d, "1.234E3")]
    [InlineData("sv", 1234d, "1,234\u00d710^3")]
    [InlineData("sv", 0.00012, "1,2\u00d710^\u22124")]
    [InlineData("se", 1234d, "1,234\u00b710^3")]
    [InlineData("sl", 1234d, "1,234e3")]
    [InlineData("uk", 1234d, "1,234\u04153")]
    [InlineData("ar", 1234d, "1.234E3")]
    [InlineData("ar-EG", 1234d, "\u0661\u066b\u0662\u0663\u0664\u0623\u0633\u0663")]
    [InlineData("en-u-nu-arab", 1234d, "\u0661\u066b\u0662\u0663\u0664\u0627\u0633\u0663")]
    [InlineData("fa", 1234d, "\u06f1\u066b\u06f2\u06f3\u06f4\u00d7\u06f1\u06f0^\u06f3")]
    [InlineData("sv-u-nu-thai", 1234d, "\u0e51,\u0e52\u0e53\u0e54\u00d710^\u0e53")]
    public void TheExponentSignIsTheLocalesAndTheNumberingSystems(string locale, double value, string expected)
    {
        var engine = EveryLanguage.NewEngine();
        engine.SetValue("value", value);
        engine.Evaluate($"new Intl.NumberFormat('{locale}', {{ notation: 'scientific' }}).format(value)").AsString().Should().Be(expected);
    }

    /// <summary>
    /// NaN and infinity are written with the locale's text, which is one <c>nan</c> or <c>infinity</c> part whatever it says.
    /// The signs and the style's pattern stand around it as around a number.
    /// </summary>
    [Theory]
    [InlineData("en", "NaN", "nan:NaN")]
    [InlineData("de", "NaN", "nan:NaN")]
    [InlineData("fi", "NaN", "nan:ep\u00e4luku")]
    [InlineData("lv", "NaN", "nan:NS")]
    [InlineData("ru", "NaN", "nan:\u043d\u0435\u00a0\u0447\u0438\u0441\u043b\u043e")]
    [InlineData("ru-u-nu-thai", "NaN", "nan:\u043d\u0435\u00a0\u0447\u0438\u0441\u043b\u043e")]
    [InlineData("zh-TW", "NaN", "nan:\u975e\u6578\u503c")]
    [InlineData("ar-EG", "NaN", "nan:\u0644\u064a\u0633\u00a0\u0631\u0642\u0645\u064b\u0627")]
    [InlineData("am", "NaN", "nan:\u1260\u1241\u1325\u122d\u00a0\u120a\u1308\u1208\u133d\u00a0\u12e8\u121b\u12ed\u127d\u120d")]
    [InlineData("sv", "-Infinity", "minusSign:\u2212|infinity:\u221e")]
    [InlineData("ar-EG", "-Infinity", "literal:\u061c|minusSign:-|infinity:\u221e")]
    [InlineData("dz", "Infinity", "infinity:\u0f42\u0fb2\u0f44\u0f66\u0f0b\u0f58\u0f7a\u0f51")]
    public void NaNAndInfinityHaveTheLocalesText(string locale, string value, string expected)
    {
        EveryLanguage.NewEngine().Evaluate(
                $"new Intl.NumberFormat('{locale}').formatToParts({value}).map(function (p) {{ return p.type + ':' + p.value; }}).join('|')")
            .AsString().Should().Be(expected);
    }

    /// <summary>
    /// The percent sign stands where CLDR's pattern puts it, on the side, at the distance and beyond the number's sign as the
    /// locale has it. The values are Node 26's.
    /// </summary>
    [Theory]
    [InlineData("en", -5, "minusSign:-|integer:5|percentSign:%")]
    [InlineData("de", -5, "minusSign:-|integer:5|literal:\u00a0|percentSign:%")]
    [InlineData("fr", -5, "minusSign:-|integer:5|literal:\u00a0|percentSign:%")]
    [InlineData("es", 5, "integer:5|literal:\u00a0|percentSign:%")]
    [InlineData("es-419", 5, "integer:5|percentSign:%")]
    [InlineData("tr", -5, "minusSign:-|percentSign:%|integer:5")]
    [InlineData("eu", -5, "minusSign:\u2212|percentSign:%|literal:\u00a0|integer:5")]
    [InlineData("blo", -5, "percentSign:%|literal:\u00a0|minusSign:-|integer:5")]
    [InlineData("blo", 5, "percentSign:%|literal:\u00a0|integer:5")]
    public void ThePercentSignStandsWhereTheLocalePutsIt(string locale, int percent, string expected)
    {
        EveryLanguage.NewEngine().Evaluate(
                $"new Intl.NumberFormat('{locale}', {{ style: 'percent' }}).formatToParts({percent} / 100).map(function (p) {{ return p.type + ':' + p.value; }}).join('|')")
            .AsString().Should().Be(expected);
    }

    /// <summary>
    /// CLDR's <c>currencyDecimal</c> and <c>currencyGroup</c>: Swiss French writes a franc amount with a full stop, Austrian
    /// German groups a euro amount with one. ICU looks a monetary separator up in the numbering system's symbols and
    /// then in the Latin ones, so the Latin one reaches an Arabic-Indic amount too.
    /// </summary>
    [Theory]
    [InlineData("fr-CH", "latn", "CHF", "decimal", ".")]
    [InlineData("fr-CH", "latn", "CHF", "group", "'")]
    [InlineData("de-AT", "latn", "EUR", "group", ".")]
    [InlineData("de-AT", "latn", "EUR", "decimal", ",")]
    [InlineData("fr-CH", "arab", "CHF", "decimal", ".")]
    [InlineData("de-AT", "arab", "EUR", "group", ".")]
    [InlineData("de-AT", "arab", "EUR", "decimal", "\u066b")]
    public void ACurrencyAmountTakesTheMonetarySeparators(string locale, string numberingSystem, string currency, string type, string expected)
    {
        var engine = EveryLanguage.NewEngine();
        engine.Evaluate(
                $$"""
                new Intl.NumberFormat('{{locale}}', { numberingSystem: '{{numberingSystem}}', style: 'currency', currency: '{{currency}}' })
                    .formatToParts(1234.5).filter(function (p) { return p.type === '{{type}}'; })[0].value
                """)
            .AsString().Should().Be(expected);
    }

    /// <summary>Intl.RelativeTimeFormat writes its number with the NumberFormat it built, so the same symbols.</summary>
    [Theory]
    [InlineData("ar", -1234.5, "1,234.5")]
    [InlineData("fa-IR-u-nu-latn", 1234.5, "1,234.5")]
    [InlineData("de", 1234.5, "1.234,5")]
    [InlineData("ar-EG", 1234.5, "\u0661\u066c\u0662\u0663\u0664\u066b\u0665")]
    public void RelativeTimeFormatWritesItsNumberWithTheSameSymbols(string locale, double value, string expected)
    {
        var engine = EveryLanguage.NewEngine();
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
    [Theory]
    [InlineData("de", "{ style: 'digital' }", "{ hours: 1, minutes: 2, seconds: 3, milliseconds: 456 }", "1:02:03,456")]
    [InlineData("fr", "{ style: 'digital', fractionalDigits: 3 }", "{ seconds: 3, milliseconds: 456 }", "0:00:03,456")]
    [InlineData("sv", "{ style: 'digital' }", "{ hours: -1, minutes: -2 }", "\u22121:02:00")]
    [InlineData("ar", "{ style: 'digital' }", "{ hours: -1, minutes: -2 }", "\u200e-1:02:00")]
    [InlineData("ar-EG", "{ style: 'digital' }", "{ hours: 1, seconds: 3, milliseconds: 5 }", "\u0661:\u0660\u0660:\u0660\u0663\u066b\u0660\u0660\u0665")]
    public void DurationFormatWritesItsNumbersWithTheSameSymbols(string locale, string options, string duration, string expected)
    {
        var engine = EveryLanguage.NewEngine();
        engine.Evaluate($"new Intl.DurationFormat('{locale}', {options}).format({duration})").AsString().Should().Be(expected);

        // …and formatToParts reports the same characters
        engine.Evaluate($"new Intl.DurationFormat('{locale}', {options}).formatToParts({duration}).map(function (p) {{ return p.value; }}).join('')")
            .AsString().Should().Be(expected);
    }

    /// <summary>Seconds alone, written as a number with their fraction, take the same decimal separator.</summary>
    [Fact]
    public void DurationFormatWritesNumericSecondsWithTheDecimalSeparator()
    {
        var engine = EveryLanguage.NewEngine();
        engine.Evaluate("new Intl.DurationFormat('de', { seconds: 'numeric' }).format({ seconds: 3, milliseconds: 456 })")
            .AsString().Should().Be("3,456");
        engine.Evaluate("new Intl.DurationFormat('ar-EG', { seconds: 'numeric' }).format({ seconds: 3, milliseconds: 456 })")
            .AsString().Should().Be("\u0663\u066b\u0664\u0665\u0666");
    }

    [Theory]
    [InlineData("de", "{ style: 'digital' }", "{ hours: 1, minutes: 2, seconds: 3, milliseconds: 456 }", "decimal", ",")]
    [InlineData("sv", "{ style: 'digital' }", "{ hours: -1, minutes: -2 }", "minusSign", "\u2212")]
    [InlineData("ar", "{ style: 'digital' }", "{ hours: -1, minutes: -2 }", "minusSign", "-")]
    [InlineData("de-CH", "{ style: 'digital' }", "{ days: 12345 }", "group", "'")]
    public void DurationFormatToPartsReportsTheSymbols(string locale, string options, string duration, string type, string expected)
    {
        var engine = EveryLanguage.NewEngine();
        engine.Evaluate(
                $"new Intl.DurationFormat('{locale}', {options}).formatToParts({duration}).filter(function (p) {{ return p.type === '{type}'; }})[0].value")
            .AsString().Should().Be(expected);
    }

    /// <summary>
    /// The table holds only what differs from a locale's parent, so the lookup has to walk the parents: a region
    /// inherits its language's symbols, and a system the chain defines nothing for falls back to its Latin ones.
    /// </summary>
    [Fact]
    public void TheLookupWalksTheLocalesParents()
    {
        EveryLanguage.Data.NumberSymbols.Of("de-DE", "latn").Symbols.Decimal.Should().Be(",", "de-DE is served by de");
        EveryLanguage.Data.NumberSymbols.Of("de-AT", "latn").Symbols.CurrencyGroup.Should().Be(".", "de-AT's own currencyGroup");
        EveryLanguage.Data.NumberSymbols.Of("de-AT", "latn").Symbols.Group.Should().Be("\u00a0", "de-AT's own group");
        EveryLanguage.Data.NumberSymbols.Of("en-GB", "arab").Symbols.Group.Should().Be("\u066c", "the root's arab symbols");
        EveryLanguage.Data.NumberSymbols.Of("zh-Hant-TW", "hanidec").Symbols.Decimal.Should().Be(".", "a system with no symbols takes the latn ones");
        EveryLanguage.Data.NumberSymbols.Of("es-MX", "latn").Symbols.Decimal.Should().Be(".", "es-MX inherits from es-419, not from es");
        EveryLanguage.Data.NumberSymbols.Of("xx-unknown", "latn").Symbols.Decimal.Should().Be(".", "an unknown language is served by the root");
    }

    /// <summary>
    /// The default grouping, "auto", is the locale's: https://tc39.es/ecma402/#sec-partitionnotationsubpattern. CLDR's
    /// <c>minimumGroupingDigits</c> says how many digits the first separator needs before it, and a region can differ from
    /// its language (<c>es-MX</c>, <c>pt-PT</c>, <c>ru-UA</c>). Ewe's is three.
    /// </summary>
    [Theory]
    [InlineData("es", "1234", "12.345", "123.456")]
    [InlineData("es-ES", "1234", "12.345", "123.456")]
    [InlineData("es-MX", "1,234", "12,345", "123,456")]
    [InlineData("es-PH", "1234", "12.345", "123.456")]
    [InlineData("it-CH", "1234", "12'345", "123'456")]
    [InlineData("pt", "1.234", "12.345", "123.456")]
    [InlineData("pt-PT", "1234", "12\u00a0345", "123\u00a0456")]
    [InlineData("pt-MZ", "1234", "12\u00a0345", "123\u00a0456")]
    [InlineData("pt-AO", "1\u00a0234", "12\u00a0345", "123\u00a0456")]
    [InlineData("pl", "1234", "12\u00a0345", "123\u00a0456")]
    [InlineData("bg", "1234", "12\u00a0345", "123\u00a0456")]
    [InlineData("hu", "1234", "12\u00a0345", "123\u00a0456")]
    [InlineData("lv", "1234", "12\u00a0345", "123\u00a0456")]
    [InlineData("ru", "1\u00a0234", "12\u00a0345", "123\u00a0456")]
    [InlineData("ru-UA", "1234", "12\u00a0345", "123\u00a0456")]
    [InlineData("ee", "1234", "12345", "123,456")]
    [InlineData("en", "1,234", "12,345", "123,456")]
    public void AutoGroupsFromTheLocalesMinimumOn(string locale, string four, string five, string six)
    {
        var engine = EveryLanguage.NewEngine();
        engine.Evaluate($"[1234, 12345, 123456].map(function (n) {{ return new Intl.NumberFormat('{locale}').format(n); }}).join('|')")
            .AsString().Should().Be($"{four}|{five}|{six}");
    }

    /// <summary>
    /// "always" groups whatever the locale says, and "min2" asks for two digits, or for the locale's number where that is
    /// more, as ICU's <c>Grouper</c> does.
    /// </summary>
    [Theory]
    [InlineData("en", "always", "1,234|12,345|123,456")]
    [InlineData("en", "min2", "1234|12,345|123,456")]
    [InlineData("es", "always", "1.234|12.345|123.456")]
    [InlineData("es", "min2", "1234|12.345|123.456")]
    [InlineData("ee", "always", "1,234|12,345|123,456")]
    [InlineData("ee", "min2", "1234|12345|123,456")]
    [InlineData("en-IN", "min2", "1234|12,345|1,23,456")]
    public void TheOtherGroupingsCombineWithTheLocalesMinimum(string locale, string useGrouping, string expected)
    {
        var engine = EveryLanguage.NewEngine();
        engine.Evaluate($"[1234, 12345, 123456].map(function (n) {{ return new Intl.NumberFormat('{locale}', {{ useGrouping: '{useGrouping}' }}).format(n); }}).join('|')")
            .AsString().Should().Be(expected);
    }

    /// <summary>Everything that writes a number through a NumberFormat follows; padding counts as digits.</summary>
    [Theory]
    [InlineData("new Intl.NumberFormat('es', { style: 'currency', currency: 'EUR' }).format(1234.5)", "1234,50\u00a0\u20ac")]
    [InlineData("new Intl.NumberFormat('es', { minimumIntegerDigits: 5 }).format(12)", "00.012")]
    [InlineData("(1234).toLocaleString('es')", "1234")]
    [InlineData("(1234n).toLocaleString('es')", "1234")]
    [InlineData("new Intl.RelativeTimeFormat('es').format(1234, 'day')", "dentro de 1234 d\u00edas")]
    [InlineData("new Intl.NumberFormat('es').formatToParts(1234).map(function (p) { return p.type; }).join()", "integer")]
    public void EveryNumberOfTheLocaleFollowsItsMinimum(string expression, string expected)
    {
        EveryLanguage.NewEngine().Evaluate(expression).AsString().Should().Be(expected);
    }

    /// <summary>The numbers are the locale's alone and are looked up through its parents, whatever extensions its tag has.</summary>
    [Fact]
    public void TheMinimumGroupingDigitsWalkTheLocalesParents()
    {
        EveryLanguage.Data.NumberSymbols.Of("es-ES", "latn").MinimumGroupingDigits.Should().Be(2, "es-ES is served by es");
        EveryLanguage.Data.NumberSymbols.Of("es-MX", "latn").MinimumGroupingDigits.Should().Be(1, "es-MX inherits from es-419, not from es");
        EveryLanguage.Data.NumberSymbols.Of("pt-MZ", "latn").MinimumGroupingDigits.Should().Be(2, "pt-MZ inherits from pt-PT");
        EveryLanguage.Data.NumberSymbols.Of("pt-BR", "latn").MinimumGroupingDigits.Should().Be(1, "pt-BR is served by pt");
        EveryLanguage.Data.NumberSymbols.Of("xx-unknown", "latn").MinimumGroupingDigits.Should().Be(1, "an unknown language is served by the root");
        EveryLanguage.NewEngine().Evaluate("new Intl.NumberFormat('es-u-nu-latn').format(1234)").AsString().Should().Be("1234");
    }

    /// <summary>
    /// The groups are as wide as the locale's CLDR pattern says, <c>#,##,##0.###</c> in Konkani, whatever .NET knows of the
    /// locale: https://tc39.es/ecma402/#sec-partitionnotationsubpattern. The values are Node 26's.
    /// </summary>
    [Theory]
    [InlineData("kok", "1,234|12,345|1,23,456|12,34,567")]
    [InlineData("kok-Latn", "1,234|12,345|1,23,456|12,34,567")]
    [InlineData("kxv", "1,234|12,345|1,23,456|12,34,567")]
    [InlineData("xnr", "1,234|12,345|1,23,456|12,34,567")]
    [InlineData("tok", "12\u00a034|1\u00a023\u00a045|12\u00a034\u00a056|1\u00a023\u00a045\u00a067")]
    [InlineData("en-IN", "1,234|12,345|1,23,456|12,34,567")]
    [InlineData("ta", "1,234|12,345|1,23,456|12,34,567")]
    [InlineData("ta-MY", "1,234|12,345|123,456|1,234,567")]
    [InlineData("en", "1,234|12,345|123,456|1,234,567")]
    public void TheGroupsAreAsWideAsTheLocalesPattern(string locale, string expected)
    {
        var engine = EveryLanguage.NewEngine();
        engine.Evaluate($"[1234, 12345, 123456, 1234567].map(function (n) {{ return new Intl.NumberFormat('{locale}').format(n); }}).join('|')")
            .AsString().Should().Be(expected);
    }

    /// <summary>
    /// ICU takes the sizes from the pattern it writes with, and a locale's patterns need not agree. An amount beside the
    /// currency's name and a percent unit written out stand in the decimal pattern. A pattern without a separator groups
    /// nothing, save under "always". The digits per group are Node 26's for 1234567.
    /// </summary>
    [Theory]
    [InlineData("mr-u-nu-latn", "{}", "2,2,3")]
    [InlineData("mr-u-nu-latn", "{ style: 'percent' }", "1,3,3")]
    [InlineData("mr-u-nu-latn", "{ style: 'unit', unit: 'percent' }", "1,3,3")]
    [InlineData("mr-u-nu-latn", "{ style: 'unit', unit: 'percent', unitDisplay: 'long' }", "2,2,3")]
    [InlineData("mr-u-nu-latn", "{ style: 'unit', unit: 'meter' }", "2,2,3")]
    [InlineData("ml", "{ style: 'currency', currency: 'INR' }", "1,3,3")]
    [InlineData("ml", "{ style: 'currency', currency: 'INR', currencyDisplay: 'name' }", "2,2,3")]
    [InlineData("en-IN", "{ style: 'currency', currency: 'INR' }", "2,2,3")]
    [InlineData("en-IN", "{ style: 'currency', currency: 'INR', currencySign: 'accounting' }", "1,3,3")]
    [InlineData("bn-u-nu-latn", "{ style: 'percent' }", "2,2,3")]
    [InlineData("bn-u-nu-beng", "{ style: 'percent' }", "1,3,3")]
    [InlineData("hi", "{ style: 'percent' }", "2,2,3")]
    [InlineData("hi-u-nu-arab", "{ style: 'percent' }", "1,3,3")]
    [InlineData("hi-u-nu-arab", "{}", "2,2,3")]
    [InlineData("hi-u-nu-thai", "{ style: 'percent' }", "2,2,3")]
    [InlineData("blo", "{ style: 'percent' }", "1,2,2,2")]
    [InlineData("sd-Deva-u-nu-deva", "{ style: 'percent' }", "7")]
    [InlineData("sd-Deva-u-nu-deva", "{ style: 'percent', useGrouping: 'always' }", "1,3,3")]
    [InlineData("en-IN", "{ useGrouping: false }", "7")]
    public void EachPatternHasItsOwnGroups(string locale, string options, string expected)
    {
        EveryLanguage.NewEngine().Evaluate(
            $$"""
            (function () {
                var options = {{options}};
                return new Intl.NumberFormat('{{locale}}', options).formatToParts(options.style === 'percent' ? 12345.67 : 1234567)
                    .filter(function (p) { return p.type === 'integer'; })
                    .map(function (p) { return Array.from(p.value).length; }).join();
            })()
            """).AsString().Should().Be(expected);
    }

    /// <summary>Everything that writes a number through a NumberFormat follows; padding counts as digits.</summary>
    [Theory]
    [InlineData("(12345678901234567890n).toLocaleString('kok')", "1,23,45,67,89,01,23,45,67,890")]
    [InlineData("new Intl.NumberFormat('kok').format('12345678901234567.25')", "12,34,56,78,90,12,34,567.25")]
    [InlineData("new Intl.NumberFormat('kok', { minimumIntegerDigits: 8 }).format(12)", "0,00,00,012")]
    [InlineData("new Intl.RelativeTimeFormat('kok').formatToParts(1234567, 'day').filter(function (p) { return p.unit; }).map(function (p) { return p.value; }).join('')", "12,34,567")]
    [InlineData("new Intl.DurationFormat('kok').formatToParts({ seconds: 1234567 }).filter(function (p) { return p.type === 'integer' || p.type === 'group'; }).map(function (p) { return p.value; }).join('')", "12,34,567")]
    public void EveryNumberOfTheLocaleHasItsGroups(string expression, string expected)
    {
        EveryLanguage.NewEngine().Evaluate(expression).AsString().Should().Be(expected);
    }

    /// <summary>The sizes are found as the symbols are: the system's own through the locale's parents, then the Latin ones.</summary>
    [Fact]
    public void TheGroupSizesWalkTheLocalesParents()
    {
        var threes = new GroupSizes(3, 3);
        var twos = new GroupSizes(3, 2);
        EveryLanguage.Data.NumberSymbols.Of("kok-IN", "latn").Patterns.Decimal.Should().Be(twos, "kok-IN is served by kok");
        EveryLanguage.Data.NumberSymbols.Of("en-IN", "latn").Patterns.Decimal.Should().Be(twos, "en-IN's own");
        EveryLanguage.Data.NumberSymbols.Of("en-GB", "latn").Patterns.Decimal.Should().Be(threes, "nothing between en-GB and the root says otherwise");
        EveryLanguage.Data.NumberSymbols.Of("bn-IN", "beng").Patterns.Percent.Should().Be(threes, "bn's Bengali percent pattern");
        EveryLanguage.Data.NumberSymbols.Of("bn-IN", "thai").Patterns.Percent.Should().Be(twos, "bn has no Thai patterns, so its Latin one");
        EveryLanguage.Data.NumberSymbols.Of("xx-unknown", "latn").Patterns.Decimal.Should().Be(threes, "an unknown language is served by the root");
    }
}
