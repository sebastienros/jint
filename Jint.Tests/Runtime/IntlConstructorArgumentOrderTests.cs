#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// The observable order in which an <c>Intl</c> service constructor reads its arguments (sebastienros/jint#4778).
/// </summary>
/// <remarks>
/// <para>
/// Every ECMA-402 service constructor is written in the same order: <c>OrdinaryCreateFromConstructor</c> reads
/// <c>newTarget.prototype</c>, then <see href="https://tc39.es/ecma402/#sec-resolveoptions">ResolveOptions</see>
/// step 1 canonicalizes <c>locales</c>, step 3 coerces <c>options</c>, step 4 reads <c>localeMatcher</c> and the
/// resolution option descriptors (<c>numberingSystem</c>, <c>calendar</c>, ...), and only then does the constructor read
/// its own options in the order of its steps. <see href="https://tc39.es/ecma402/#sec-initializecollator">Intl.Collator</see>
/// is the one exception, and reads <c>usage</c> before <c>ResolveOptions</c> because the locale data it resolves against
/// depends on it. A <c>Proxy</c> or a getter makes every one of these reads visible, so the order is an observable contract:
/// when both <c>locales</c> and <c>options</c> throw, the locales error must win.
/// </para>
/// <para>
/// The expected logs are what Node 26 (V8) writes for the same script, and the clauses are
/// <see href="https://tc39.es/ecma402/#sec-initializenumberformat">Intl.NumberFormat</see>,
/// <see href="https://tc39.es/ecma402/#sec-createdatetimeformat">CreateDateTimeFormat</see>,
/// <see href="https://tc39.es/ecma402/#sec-Intl.DurationFormat">Intl.DurationFormat</see>,
/// <see href="https://tc39.es/ecma402/#sec-InitializeRelativeTimeFormat">Intl.RelativeTimeFormat</see>,
/// <see href="https://tc39.es/ecma402/#sec-initializepluralrules">Intl.PluralRules</see>,
/// <see href="https://tc39.es/ecma402/#sec-Intl.ListFormat">Intl.ListFormat</see>,
/// <see href="https://tc39.es/ecma402/#sec-Intl.DisplayNames">Intl.DisplayNames</see> and
/// <see href="https://tc39.es/ecma402/#sec-Intl.Locale">Intl.Locale</see>.
/// </para>
/// </remarks>
public class IntlConstructorArgumentOrderTests
{
    private const string Prelude = """
        var log = [];
        function trace(tag, target) {
            return new Proxy(target, { get(t, k, r) { log.push(tag + "." + String(k)); return Reflect.get(t, k, r); } });
        }
        var locales = trace("locales", ["en"]);
        """;

    private static string Run(string constructorName, string optionsLiteral, string call)
    {
        var engine = new Engine();
        return engine.Evaluate($$"""
            {{Prelude}}
            var options = trace("options", {{optionsLiteral}});
            var newTarget = trace("newTarget", Intl.{{constructorName}});
            {{call}};
            log.join(", ");
            """).AsString();
    }

    public static IEnumerable<TestCaseData> ConstructorOrders()
    {
        yield return new TestCaseData(
            "Collator",
            "{}",
            "Reflect.construct(Intl.Collator, [locales, options], newTarget)",
            "newTarget.prototype, locales.length, locales.0, options.usage, options.localeMatcher, options.collation, options.numeric, options.caseFirst, options.sensitivity, options.ignorePunctuation").SetName("Collator");
        yield return new TestCaseData(
            "NumberFormat",
            "{}",
            "Reflect.construct(Intl.NumberFormat, [locales, options], newTarget)",
            "newTarget.prototype, locales.length, locales.0, options.localeMatcher, options.numberingSystem, options.style, options.currency, options.currencyDisplay, options.currencySign, options.unit, options.unitDisplay, options.notation, options.minimumIntegerDigits, options.minimumFractionDigits, options.maximumFractionDigits, options.minimumSignificantDigits, options.maximumSignificantDigits, options.roundingIncrement, options.roundingMode, options.roundingPriority, options.trailingZeroDisplay, options.compactDisplay, options.useGrouping, options.signDisplay").SetName("NumberFormat");
        yield return new TestCaseData(
            "DateTimeFormat",
            "{}",
            "Reflect.construct(Intl.DateTimeFormat, [locales, options], newTarget)",
            "newTarget.prototype, locales.length, locales.0, options.localeMatcher, options.calendar, options.numberingSystem, options.hour12, options.hourCycle, options.timeZone, options.weekday, options.era, options.year, options.month, options.day, options.dayPeriod, options.hour, options.minute, options.second, options.fractionalSecondDigits, options.timeZoneName, options.formatMatcher, options.dateStyle, options.timeStyle").SetName("DateTimeFormat");
        yield return new TestCaseData(
            "DurationFormat",
            "{}",
            "Reflect.construct(Intl.DurationFormat, [locales, options], newTarget)",
            "newTarget.prototype, locales.length, locales.0, options.localeMatcher, options.numberingSystem, options.style, options.years, options.yearsDisplay, options.months, options.monthsDisplay, options.weeks, options.weeksDisplay, options.days, options.daysDisplay, options.hours, options.hoursDisplay, options.minutes, options.minutesDisplay, options.seconds, options.secondsDisplay, options.milliseconds, options.millisecondsDisplay, options.microseconds, options.microsecondsDisplay, options.nanoseconds, options.nanosecondsDisplay, options.fractionalDigits").SetName("DurationFormat");
        yield return new TestCaseData(
            "RelativeTimeFormat",
            "{}",
            "Reflect.construct(Intl.RelativeTimeFormat, [locales, options], newTarget)",
            "newTarget.prototype, locales.length, locales.0, options.localeMatcher, options.numberingSystem, options.style, options.numeric").SetName("RelativeTimeFormat");
        yield return new TestCaseData(
            "PluralRules",
            "{}",
            "Reflect.construct(Intl.PluralRules, [locales, options], newTarget)",
            "newTarget.prototype, locales.length, locales.0, options.localeMatcher, options.type, options.notation, options.compactDisplay, options.minimumIntegerDigits, options.minimumFractionDigits, options.maximumFractionDigits, options.minimumSignificantDigits, options.maximumSignificantDigits, options.roundingIncrement, options.roundingMode, options.roundingPriority, options.trailingZeroDisplay").SetName("PluralRules");
        yield return new TestCaseData(
            "ListFormat",
            "{}",
            "Reflect.construct(Intl.ListFormat, [locales, options], newTarget)",
            "newTarget.prototype, locales.length, locales.0, options.localeMatcher, options.type, options.style").SetName("ListFormat");
        yield return new TestCaseData(
            "DisplayNames",
            "{ type: \"region\" }",
            "Reflect.construct(Intl.DisplayNames, [locales, options], newTarget)",
            "newTarget.prototype, locales.length, locales.0, options.localeMatcher, options.style, options.type, options.fallback, options.languageDisplay").SetName("DisplayNames");
        yield return new TestCaseData(
            "Segmenter",
            "{}",
            "Reflect.construct(Intl.Segmenter, [locales, options], newTarget)",
            "newTarget.prototype, locales.length, locales.0, options.localeMatcher, options.granularity").SetName("Segmenter");
        yield return new TestCaseData(
            "Locale",
            "{}",
            "Reflect.construct(Intl.Locale, [{ toString() { log.push(\"tag.toString\"); return \"en\"; } }, options], newTarget)",
            "newTarget.prototype, tag.toString, options.language, options.script, options.region, options.variants, options.calendar, options.collation, options.firstDayOfWeek, options.hourCycle, options.caseFirst, options.numeric, options.numberingSystem").SetName("Locale");
    }

    [TestCaseSource(nameof(ConstructorOrders))]
    public void ConstructorReadsPrototypeThenLocalesThenOptionsInSpecificationOrder(string name, string optionsLiteral, string call, string expected)
    {
        Run(name, optionsLiteral, call).Should().Be(expected);
    }

    public static IEnumerable<TestCaseData> SupportedLocalesOfOrders()
    {
        yield return new TestCaseData("Collator", "locales.length, locales.0, options.localeMatcher").SetName("Collator.supportedLocalesOf");
        yield return new TestCaseData("NumberFormat", "locales.length, locales.0, options.localeMatcher").SetName("NumberFormat.supportedLocalesOf");
        yield return new TestCaseData("DateTimeFormat", "locales.length, locales.0, options.localeMatcher").SetName("DateTimeFormat.supportedLocalesOf");
        yield return new TestCaseData("DurationFormat", "locales.length, locales.0, options.localeMatcher").SetName("DurationFormat.supportedLocalesOf");
        yield return new TestCaseData("RelativeTimeFormat", "locales.length, locales.0, options.localeMatcher").SetName("RelativeTimeFormat.supportedLocalesOf");
        yield return new TestCaseData("PluralRules", "locales.length, locales.0, options.localeMatcher").SetName("PluralRules.supportedLocalesOf");
        yield return new TestCaseData("ListFormat", "locales.length, locales.0, options.localeMatcher").SetName("ListFormat.supportedLocalesOf");
        yield return new TestCaseData("DisplayNames", "locales.length, locales.0, options.localeMatcher").SetName("DisplayNames.supportedLocalesOf");
        yield return new TestCaseData("Segmenter", "locales.length, locales.0, options.localeMatcher").SetName("Segmenter.supportedLocalesOf");
    }

    /// <summary>
    /// <see href="https://tc39.es/ecma402/#sec-intl.collator.supportedlocalesof">supportedLocalesOf</see> canonicalizes
    /// <c>locales</c> first and reads only <c>localeMatcher</c>. It already did; pinned so the constructors cannot drift from it.
    /// </summary>
    [TestCaseSource(nameof(SupportedLocalesOfOrders))]
    public void SupportedLocalesOfReadsLocalesBeforeOptions(string name, string expected)
    {
        Run(name, "{}", $"Intl.{name}.supportedLocalesOf(locales, options)").Should().Be(expected);
    }

    public static IEnumerable<TestCaseData> LocaleSensitiveMethodOrders()
    {
        yield return new TestCaseData("(1).toLocaleString(locales, options)", "locales.length, locales.0, options.localeMatcher, options.numberingSystem, options.style, options.currency, options.currencyDisplay, options.currencySign, options.unit, options.unitDisplay, options.notation, options.minimumIntegerDigits, options.minimumFractionDigits, options.maximumFractionDigits, options.minimumSignificantDigits, options.maximumSignificantDigits, options.roundingIncrement, options.roundingMode, options.roundingPriority, options.trailingZeroDisplay, options.compactDisplay, options.useGrouping, options.signDisplay").SetName("Number.toLocaleString");
        yield return new TestCaseData("new Date(0).toLocaleString(locales, options)", "locales.length, locales.0, options.localeMatcher, options.calendar, options.numberingSystem, options.hour12, options.hourCycle, options.timeZone, options.weekday, options.era, options.year, options.month, options.day, options.dayPeriod, options.hour, options.minute, options.second, options.fractionalSecondDigits, options.timeZoneName, options.formatMatcher, options.dateStyle, options.timeStyle").SetName("Date.toLocaleString");
        yield return new TestCaseData("new Date(0).toLocaleDateString(locales, options)", "locales.length, locales.0, options.localeMatcher, options.calendar, options.numberingSystem, options.hour12, options.hourCycle, options.timeZone, options.weekday, options.era, options.year, options.month, options.day, options.dayPeriod, options.hour, options.minute, options.second, options.fractionalSecondDigits, options.timeZoneName, options.formatMatcher, options.dateStyle, options.timeStyle").SetName("Date.toLocaleDateString");
        yield return new TestCaseData("new Date(0).toLocaleTimeString(locales, options)", "locales.length, locales.0, options.localeMatcher, options.calendar, options.numberingSystem, options.hour12, options.hourCycle, options.timeZone, options.weekday, options.era, options.year, options.month, options.day, options.dayPeriod, options.hour, options.minute, options.second, options.fractionalSecondDigits, options.timeZoneName, options.formatMatcher, options.dateStyle, options.timeStyle").SetName("Date.toLocaleTimeString");
        yield return new TestCaseData("\"a\".localeCompare(\"b\", locales, options)", "locales.length, locales.0, options.usage, options.localeMatcher, options.collation, options.numeric, options.caseFirst, options.sensitivity, options.ignorePunctuation").SetName("localeCompare");
        yield return new TestCaseData("(1n).toLocaleString(locales, options)", "locales.length, locales.0, options.localeMatcher, options.numberingSystem, options.style, options.currency, options.currencyDisplay, options.currencySign, options.unit, options.unitDisplay, options.notation, options.minimumIntegerDigits, options.minimumFractionDigits, options.maximumFractionDigits, options.minimumSignificantDigits, options.maximumSignificantDigits, options.roundingIncrement, options.roundingMode, options.roundingPriority, options.trailingZeroDisplay, options.compactDisplay, options.useGrouping, options.signDisplay").SetName("BigInt.toLocaleString");
        yield return new TestCaseData("[1].toLocaleString(locales, options)", "locales.length, locales.0, options.localeMatcher, options.numberingSystem, options.style, options.currency, options.currencyDisplay, options.currencySign, options.unit, options.unitDisplay, options.notation, options.minimumIntegerDigits, options.minimumFractionDigits, options.maximumFractionDigits, options.minimumSignificantDigits, options.maximumSignificantDigits, options.roundingIncrement, options.roundingMode, options.roundingPriority, options.trailingZeroDisplay, options.compactDisplay, options.useGrouping, options.signDisplay").SetName("Array.toLocaleString");
        yield return new TestCaseData("Temporal.PlainDate.from(\"2020-01-01\").toLocaleString(locales, options)", "locales.length, locales.0, options.localeMatcher, options.calendar, options.numberingSystem, options.hour12, options.hourCycle, options.timeZone, options.weekday, options.era, options.year, options.month, options.day, options.dayPeriod, options.hour, options.minute, options.second, options.fractionalSecondDigits, options.timeZoneName, options.formatMatcher, options.dateStyle, options.timeStyle").SetName("Temporal.PlainDate.toLocaleString");
        yield return new TestCaseData("Temporal.Duration.from(\"PT1H\").toLocaleString(locales, options)", "locales.length, locales.0, options.localeMatcher, options.numberingSystem, options.style, options.years, options.yearsDisplay, options.months, options.monthsDisplay, options.weeks, options.weeksDisplay, options.days, options.daysDisplay, options.hours, options.hoursDisplay, options.minutes, options.minutesDisplay, options.seconds, options.secondsDisplay, options.milliseconds, options.millisecondsDisplay, options.microseconds, options.microsecondsDisplay, options.nanoseconds, options.nanosecondsDisplay, options.fractionalDigits").SetName("Duration.toLocaleString");
    }

    /// <summary>
    /// The locale-sensitive methods build a service with the same <c>locales</c> and <c>options</c> and so owe the same order
    /// (minus <c>newTarget</c>, which they do not have).
    /// </summary>
    [TestCaseSource(nameof(LocaleSensitiveMethodOrders))]
    public void LocaleSensitiveMethodReadsLocalesBeforeOptions(string call, string expected)
    {
        Run("NumberFormat", "{}", call).Should().Be(expected);
    }

    private static readonly string[] ServiceConstructors =
    [
        "Collator", "NumberFormat", "DateTimeFormat", "DurationFormat", "RelativeTimeFormat", "PluralRules", "ListFormat", "DisplayNames", "Segmenter",
    ];

    /// <summary>
    /// When both arguments throw, the error of <c>locales</c> is the one the caller sees: <c>CanonicalizeLocaleList</c> runs
    /// before <c>options</c> is touched. Jint read <c>localeMatcher</c> (and for some constructors a further option) first, so
    /// the options error won.
    /// </summary>
    [TestCaseSource(nameof(ServiceConstructors))]
    public void ALocalesErrorWinsOverAnOptionsError(string name)
    {
        var engine = new Engine();
        var result = engine.Evaluate($$"""
            var locales = { get length() { throw new RangeError("locales"); } };
            var options = new Proxy({ type: "region" }, { get() { throw new TypeError("options"); } });
            try { new Intl.{{name}}(locales, options); "no error"; } catch (e) { e.name + ": " + e.message; }
            """).AsString();

        result.Should().Be("RangeError: locales");
    }

    [Test]
    public void ALocaleTagErrorWinsOverAnOptionsError()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            var tag = { toString() { throw new RangeError("tag"); } };
            var options = new Proxy({}, { get() { throw new TypeError("options"); } });
            try { new Intl.Locale(tag, options); "no error"; } catch (e) { e.name + ": " + e.message; }
            """).AsString();

        result.Should().Be("RangeError: tag");
    }

    /// <summary>
    /// <c>OrdinaryCreateFromConstructor</c> opens the algorithm, so a throwing <c>newTarget.prototype</c> getter beats a
    /// throwing <c>locales</c> one.
    /// </summary>
    [TestCaseSource(nameof(ServiceConstructors))]
    public void APrototypeErrorWinsOverALocalesError(string name)
    {
        var engine = new Engine();
        var result = engine.Evaluate($$"""
            var locales = { get length() { throw new RangeError("locales"); } };
            var newTarget = new Proxy(Intl.{{name}}, { get(t, k, r) { if (k === "prototype") throw new SyntaxError("prototype"); return Reflect.get(t, k, r); } });
            try { Reflect.construct(Intl.{{name}}, [locales, { type: "region" }], newTarget); "no error"; } catch (e) { e.name + ": " + e.message; }
            """).AsString();

        result.Should().Be("SyntaxError: prototype");
    }

    /// <summary>
    /// <see href="https://tc39.es/ecma402/#sec-Intl.Locale">Intl.Locale</see> step 12 coerces <c>options</c> before step 14
    /// tests the tag, so a tag that is not a language tag with an options value that cannot be coerced is a
    /// <c>TypeError</c>, and with a coercible one a <c>RangeError</c>.
    /// </summary>
    [TestCase("null", "TypeError")]
    [TestCase("{}", "RangeError")]
    public void LocaleCoercesOptionsBeforeItChecksTheTag(string options, string expected)
    {
        var engine = new Engine();
        var result = engine.Evaluate($$"""
            try { new Intl.Locale("!!", {{options}}); "no error"; } catch (e) { e.name; }
            """).AsString();

        result.Should().Be(expected);
    }

    /// <summary>
    /// <see href="https://tc39.es/ecma402/#sec-Intl.DisplayNames">Intl.DisplayNames</see> step 15 reads and validates
    /// <c>languageDisplay</c> for every type, and keeps it only for "language".
    /// </summary>
    [Test]
    public void DisplayNamesValidatesLanguageDisplayForEveryType()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            try { new Intl.DisplayNames("en", { type: "region", languageDisplay: "bad" }); "no error"; } catch (e) { e.name; }
            """).AsString();

        result.Should().Be("RangeError");
    }

    /// <summary>
    /// <see href="https://tc39.es/ecma402/#sup-date.prototype.tolocaledatestring">toLocaleDateString</see> and
    /// <see href="https://tc39.es/ecma402/#sup-date.prototype.tolocaletimestring">toLocaleTimeString</see> hand
    /// <c>required</c> and <c>defaults</c> to CreateDateTimeFormat, which applies them. A component of the other half is still
    /// formatted (Node writes the same), and a style of the other half is the <c>TypeError</c> CreateDateTimeFormat step 41 gives.
    /// </summary>
    [TestCase("new Date(0).toLocaleDateString('en', { hour: 'numeric', timeZone: 'UTC' })", "1/1/1970, 12 AM")]
    [TestCase("new Date(0).toLocaleTimeString('en', { year: 'numeric', timeZone: 'UTC' })", "1970, 12:00:00 AM")]
    [TestCase("new Date(0).toLocaleString('en', { hour: 'numeric', timeZone: 'UTC' })", "12 AM")]
    [TestCase("new Date(0).toLocaleDateString('en', { timeStyle: 'short', timeZone: 'UTC' })", "TypeError")]
    [TestCase("new Date(0).toLocaleTimeString('en', { dateStyle: 'short', timeZone: 'UTC' })", "TypeError")]
    public void DateLocaleStringMethodsApplyTheirRequiredAndDefaults(string call, string expected)
    {
        var engine = new Engine();
        var result = engine.Evaluate($$"""
            try { {{call}}; } catch (e) { e.name; }
            """).AsString();

        result.Should().Be(expected);
    }

    /// <summary>
    /// <see href="https://tc39.es/ecma402/#sec-Intl.DisplayNames">Intl.DisplayNames</see> calls ResolveOptions with
    /// « require-options » and no coerce-options, so <c>options</c> goes through GetOptionsObject: a primitive is a
    /// <c>TypeError</c> before any option is read, where a coercion would wrap it and read through its prototype.
    /// </summary>
    [TestCase("1")]
    [TestCase("'region'")]
    [TestCase("true")]
    [TestCase("null")]
    public void DisplayNamesRefusesAPrimitiveOptionsWithoutReadingAnOption(string options)
    {
        var engine = new Engine();
        var result = engine.Evaluate($$"""
            var log = [];
            for (var proto of [Number.prototype, String.prototype, Boolean.prototype]) {
                for (var key of ["localeMatcher", "style", "type", "fallback", "languageDisplay"]) {
                    Object.defineProperty(proto, key, { configurable: true, get() { log.push(key); return "region"; } });
                }
            }
            var outcome;
            try { new Intl.DisplayNames("en", {{options}}); outcome = "no error"; } catch (e) { outcome = e.name; }
            outcome + ":" + log.length;
            """).AsString();

        result.Should().Be("TypeError:0");
    }
}
