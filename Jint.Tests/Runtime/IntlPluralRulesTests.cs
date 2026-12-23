#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// <c>Intl.PluralRules</c> selects by CLDR 48's plural rules for every locale, cardinal and ordinal, and by its plural ranges,
/// with the operands read from the number as the digit options write it: https://tc39.es/ecma402/#sec-intl.pluralrules.prototype.select.
/// Every expected value is what Node 26 (ICU 78.3, CLDR 48) answers, unless the test says otherwise.
/// </summary>
public class IntlPluralRulesTests
{
    [TestCase("cardinal", "en", 1, "one")]
    [TestCase("cardinal", "en", 1.5, "other")]
    [TestCase("cardinal", "fr", 0, "one")]
    [TestCase("cardinal", "fr", 1.5, "one")]
    [TestCase("cardinal", "fr", 1000000, "many")]
    [TestCase("cardinal", "pt", 0, "one")]
    [TestCase("cardinal", "pt-PT", 0, "other")]
    [TestCase("cardinal", "cs", 2, "few")]
    [TestCase("cardinal", "cs", 5, "other")]
    [TestCase("cardinal", "cs", 1.5, "many")]
    [TestCase("cardinal", "lt", 2, "few")]
    [TestCase("cardinal", "lt", 0.5, "many")]
    [TestCase("cardinal", "lv", 0, "zero")]
    [TestCase("cardinal", "lv", 11, "zero")]
    [TestCase("cardinal", "lv", 21, "one")]
    [TestCase("cardinal", "cy", 0, "zero")]
    [TestCase("cardinal", "cy", 3, "few")]
    [TestCase("cardinal", "cy", 6, "many")]
    [TestCase("cardinal", "ga", 2, "two")]
    [TestCase("cardinal", "ga", 7, "many")]
    [TestCase("cardinal", "he", 2, "two")]
    [TestCase("cardinal", "hi", 0, "one")]
    [TestCase("cardinal", "ar", 11, "many")]
    [TestCase("cardinal", "ar", 100, "other")]
    [TestCase("cardinal", "ru", 5, "many")]
    [TestCase("cardinal", "ru", 21, "one")]
    [TestCase("cardinal", "ja", 1, "other")]
    [TestCase("cardinal", "ro", 101, "few")]
    [TestCase("cardinal", "mt", 11, "many")]
    [TestCase("ordinal", "en", 3, "few")]
    [TestCase("ordinal", "en", 11, "other")]
    [TestCase("ordinal", "en", 21, "one")]
    [TestCase("ordinal", "en", 1.5, "other")]
    [TestCase("ordinal", "fr", 1, "one")]
    [TestCase("ordinal", "it", 11, "many")]
    [TestCase("ordinal", "it", 800, "many")]
    [TestCase("ordinal", "cy", 7, "zero")]
    [TestCase("ordinal", "hi", 3, "two")]
    [TestCase("ordinal", "hi", 6, "many")]
    [TestCase("ordinal", "sv", 2, "one")]
    [TestCase("ordinal", "ka", 40, "many")]
    public void SelectsByTheLocalesCldrRules(string type, string locale, double value, string expected)
    {
        new Engine().Evaluate($"new Intl.PluralRules('{locale}', {{ type: '{type}' }}).select({value.ToString(System.Globalization.CultureInfo.InvariantCulture)})")
            .AsString().Should().Be(expected);
    }

    /// <summary>The operands are the number's as the digit options write it: 1 with two fraction digits is "1.00".</summary>
    [TestCase("en", "{ minimumFractionDigits: 2 }", 1, "other")]
    [TestCase("en", "{ maximumFractionDigits: 0 }", 1.4, "one")]
    [TestCase("en", "{ minimumSignificantDigits: 3 }", 1, "other")]
    [TestCase("ru", "{ minimumFractionDigits: 1 }", 1, "other")]
    [TestCase("fr", "{ notation: 'compact' }", 1200000, "many")]
    [TestCase("fr", "{ notation: 'compact' }", 1200, "other")]
    [TestCase("en", "{ minimumFractionDigits: 2, trailingZeroDisplay: 'stripIfInteger' }", 1, "one")]
    [TestCase("en", "{ minimumFractionDigits: 2, trailingZeroDisplay: 'stripIfInteger' }", 1.5, "other")]
    [TestCase("en", "{ minimumFractionDigits: 1 }", 1e30, "other")]
    [TestCase("pl", "{ minimumFractionDigits: 1 }", 1e30, "other")]
    public void ReadsTheOperandsFromTheNumberAsTheDigitOptionsWriteIt(string locale, string options, double value, string expected)
    {
        new Engine().Evaluate($"new Intl.PluralRules('{locale}', {options}).select({value.ToString(System.Globalization.CultureInfo.InvariantCulture)})")
            .AsString().Should().Be(expected);
    }

    /// <summary>
    /// Under a notation the operands are those of the number it writes, with its exponent: 999999.9 is "1 M" in French, a
    /// "many", and 1.04 is "1" in compact notation.
    /// </summary>
    [TestCase("fr", "{ notation: 'compact' }", 999999.9, "many")]
    [TestCase("fr", "{ notation: 'compact' }", 999499, "other")]
    [TestCase("fr", "{ notation: 'compact', compactDisplay: 'long' }", 1500000, "many")]
    [TestCase("fr", "{ notation: 'scientific' }", 1234567, "many")]
    [TestCase("fr", "{ notation: 'engineering' }", 1500000, "many")]
    [TestCase("fr", "{ notation: 'standard' }", 1500000, "other")]
    [TestCase("pt", "{ notation: 'compact' }", 999999, "many")]
    [TestCase("ru", "{ notation: 'compact' }", 1234, "many")]
    [TestCase("en", "{ notation: 'compact' }", 1000, "other")]
    [TestCase("en", "{ notation: 'compact' }", 1.04, "one")]
    [TestCase("en", "{ notation: 'compact', maximumFractionDigits: 2 }", 1.04, "other")]
    public void ReadsTheOperandsFromTheNumberTheNotationWrites(string locale, string options, double value, string expected)
    {
        new Engine().Evaluate($"new Intl.PluralRules('{locale}', {options}).select({value.ToString(System.Globalization.CultureInfo.InvariantCulture)})")
            .AsString().Should().Be(expected);
    }

    [TestCase("en", "cardinal", "one,other")]
    [TestCase("fr", "cardinal", "one,many,other")]
    [TestCase("cs", "cardinal", "one,few,many,other")]
    [TestCase("cy", "cardinal", "zero,one,two,few,many,other")]
    [TestCase("ja", "cardinal", "other")]
    [TestCase("en", "ordinal", "one,two,few,other")]
    [TestCase("fr", "ordinal", "one,other")]
    [TestCase("it", "ordinal", "many,other")]
    [TestCase("hi", "ordinal", "one,two,few,many,other")]
    public void ListsTheLocalesCategoriesInCldrsOrder(string locale, string type, string expected)
    {
        new Engine().Evaluate($"new Intl.PluralRules('{locale}', {{ type: '{type}' }}).resolvedOptions().pluralCategories.join()")
            .AsString().Should().Be(expected);
    }

    /// <summary>A range's category is CLDR's for its two ends' categories, and other where CLDR gives the locale none (gv).</summary>
    [TestCase("en", 1, 2, "other")]
    [TestCase("en", 0, 1, "other")]
    [TestCase("ru", 2, 5, "many")]
    [TestCase("ru", 1, 2, "few")]
    [TestCase("is", 2, 1, "one")]
    [TestCase("ar", 3, 11, "many")]
    [TestCase("gv", 1, 2, "other")]
    public void SelectsARangeByCldrsPluralRanges(string locale, double start, double end, string expected)
    {
        new Engine().Evaluate($"new Intl.PluralRules('{locale}').selectRange({start}, {end})").AsString().Should().Be(expected);
    }

    /// <summary>
    /// A BigInt and a string keep the digits a Number loses, https://tc39.es/ecma402/#sec-tointlmathematicalvalue, and
    /// are rounded with all of them: 18014398509481985 is the first integer after 2^54, which no Number is. Node 26 still
    /// converts to a Number first, so it throws for a BigInt.
    /// </summary>
    [TestCase("en", "{}", "1n", "one")]
    [TestCase("en", "{}", "Object(1n)", "one")]
    [TestCase("en", "{}", "{ valueOf: function () { return 1n; } }", "one")]
    [TestCase("ru", "{}", "18014398509481985", "few")]
    [TestCase("ru", "{}", "18014398509481985n", "many")]
    [TestCase("ru", "{}", "'18014398509481985'", "many")]
    [TestCase("ru", "{}", "'0x40000000000001'", "many")]
    [TestCase("en", "{}", "' 0b1 '", "one")]
    [TestCase("en", "{}", "'10e-1'", "one")]
    [TestCase("en", "{ roundingMode: 'ceil', maximumFractionDigits: 0 }", "'1.0000000000000001'", "other")]
    [TestCase("en", "{ roundingMode: 'ceil', maximumFractionDigits: 0 }", "'-1.0000000000000001'", "one")]
    [TestCase("en", "{ roundingMode: 'floor', maximumFractionDigits: 0 }", "'-1.0000000000000001'", "other")]
    [TestCase("en", "{ roundingMode: 'trunc', maximumFractionDigits: 0 }", "1.99999999999999", "one")]
    [TestCase("en", "{}", "'one'", "other")]
    [TestCase("en", "{}", "'-Infinity'", "other")]
    public void ReadsABigIntAndAStringExactly(string locale, string options, string value, string expected)
    {
        new Engine().Evaluate($"new Intl.PluralRules('{locale}', {options}).select({value})").AsString().Should().Be(expected);
    }

    /// <summary>
    /// The operands of a number with more digits than a <see cref="decimal"/> holds: 10^27 + 1 ends in twenty-six zeros and
    /// a one and is not 1, and a fraction thirty places down is still a fraction. The expected values are the CLDR rules';
    /// ICU keeps eighteen digits, so Node 26 answers "one" for the French one.
    /// </summary>
    [TestCase("en", "{}", "10n ** 27n + 1n", "other")]
    [TestCase("ru", "{}", "10n ** 30n + 3n", "few")]
    [TestCase("fr", "{}", "1e27", "many")]
    [TestCase("en", "{ minimumFractionDigits: 2 }", "1e30", "other")]
    [TestCase("es", "{ maximumFractionDigits: 40 }", "'1.0000000000000000000000000000000001'", "other")]
    public void ReadsTheOperandsOfANumberWithMoreDigitsThanADecimal(string locale, string options, string value, string expected)
    {
        new Engine().Evaluate($"new Intl.PluralRules('{locale}', {options}).select({value})").AsString().Should().Be(expected);
    }

    /// <summary>
    /// The fraction digits go to 100, https://tc39.es/ecma402/#sec-setnumberformatdigitoptions, as <c>Intl.NumberFormat</c>'s do.
    /// </summary>
    [TestCase("{ maximumFractionDigits: 100 }", "0,100")]
    [TestCase("{ minimumFractionDigits: 100 }", "100,100")]
    [TestCase("{ maximumFractionDigits: 101 }", "RangeError")]
    [TestCase("{ minimumFractionDigits: 101 }", "RangeError")]
    [TestCase("{ minimumFractionDigits: 21, maximumFractionDigits: 20 }", "RangeError")]
    public void TakesUpToAHundredFractionDigits(string options, string expected)
    {
        new Engine().Evaluate(
            $$"""
            (function () {
                try {
                    const resolved = new Intl.PluralRules('en', {{options}}).resolvedOptions();
                    return resolved.minimumFractionDigits + ',' + resolved.maximumFractionDigits;
                } catch (e) { return e.name; }
            })()
            """).AsString().Should().Be(expected);
    }

    [Test]
    public void SelectsARangeOfBigIntsAndStrings()
    {
        var engine = new Engine();
        engine.Evaluate("new Intl.PluralRules('ru').selectRange(1n, '2')").AsString().Should().Be("few");

        // both ends are converted before either is refused
        engine.Evaluate(
            """
            (function (ends) {
                return ends.map(function (end) {
                    try { new Intl.PluralRules('en').selectRange('x', end); } catch (e) { return e.name; }
                }).join();
            })([1n, Symbol()])
            """).AsString().Should().Be("RangeError,TypeError");
    }
}
