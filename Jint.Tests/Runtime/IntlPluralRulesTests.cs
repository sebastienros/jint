#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// <c>Intl.PluralRules</c> selects by CLDR 48's plural rules for every locale, cardinal and ordinal, and by its plural ranges,
/// with the operands read from the number as the digit options write it: https://tc39.es/ecma402/#sec-intl.pluralrules.prototype.select.
/// Every expected value is what Node 26 (ICU 78.3, CLDR 48) answers, unless the test says otherwise.
/// </summary>
public class IntlPluralRulesTests
{
    [Theory]
    [InlineData("cardinal", "en", 1, "one")]
    [InlineData("cardinal", "en", 1.5, "other")]
    [InlineData("cardinal", "fr", 0, "one")]
    [InlineData("cardinal", "fr", 1.5, "one")]
    [InlineData("cardinal", "fr", 1000000, "many")]
    [InlineData("cardinal", "pt", 0, "one")]
    [InlineData("cardinal", "pt-PT", 0, "other")]
    [InlineData("cardinal", "cs", 2, "few")]
    [InlineData("cardinal", "cs", 5, "other")]
    [InlineData("cardinal", "cs", 1.5, "many")]
    [InlineData("cardinal", "lt", 2, "few")]
    [InlineData("cardinal", "lt", 0.5, "many")]
    [InlineData("cardinal", "lv", 0, "zero")]
    [InlineData("cardinal", "lv", 11, "zero")]
    [InlineData("cardinal", "lv", 21, "one")]
    [InlineData("cardinal", "cy", 0, "zero")]
    [InlineData("cardinal", "cy", 3, "few")]
    [InlineData("cardinal", "cy", 6, "many")]
    [InlineData("cardinal", "ga", 2, "two")]
    [InlineData("cardinal", "ga", 7, "many")]
    [InlineData("cardinal", "he", 2, "two")]
    [InlineData("cardinal", "hi", 0, "one")]
    [InlineData("cardinal", "ar", 11, "many")]
    [InlineData("cardinal", "ar", 100, "other")]
    [InlineData("cardinal", "ru", 5, "many")]
    [InlineData("cardinal", "ru", 21, "one")]
    [InlineData("cardinal", "ja", 1, "other")]
    [InlineData("cardinal", "ro", 101, "few")]
    [InlineData("cardinal", "mt", 11, "many")]
    [InlineData("ordinal", "en", 3, "few")]
    [InlineData("ordinal", "en", 11, "other")]
    [InlineData("ordinal", "en", 21, "one")]
    [InlineData("ordinal", "en", 1.5, "other")]
    [InlineData("ordinal", "fr", 1, "one")]
    [InlineData("ordinal", "it", 11, "many")]
    [InlineData("ordinal", "it", 800, "many")]
    [InlineData("ordinal", "cy", 7, "zero")]
    [InlineData("ordinal", "hi", 3, "two")]
    [InlineData("ordinal", "hi", 6, "many")]
    [InlineData("ordinal", "sv", 2, "one")]
    [InlineData("ordinal", "ka", 40, "many")]
    public void SelectsByTheLocalesCldrRules(string type, string locale, double value, string expected)
    {
        new Engine().Evaluate($"new Intl.PluralRules('{locale}', {{ type: '{type}' }}).select({value.ToString(System.Globalization.CultureInfo.InvariantCulture)})")
            .AsString().Should().Be(expected);
    }

    /// <summary>The operands are the number's as the digit options write it: 1 with two fraction digits is "1.00".</summary>
    [Theory]
    [InlineData("en", "{ minimumFractionDigits: 2 }", 1, "other")]
    [InlineData("en", "{ maximumFractionDigits: 0 }", 1.4, "one")]
    [InlineData("en", "{ minimumSignificantDigits: 3 }", 1, "other")]
    [InlineData("ru", "{ minimumFractionDigits: 1 }", 1, "other")]
    [InlineData("fr", "{ notation: 'compact' }", 1200000, "many")]
    [InlineData("fr", "{ notation: 'compact' }", 1200, "other")]
    [InlineData("en", "{ minimumFractionDigits: 2, trailingZeroDisplay: 'stripIfInteger' }", 1, "one")]
    [InlineData("en", "{ minimumFractionDigits: 2, trailingZeroDisplay: 'stripIfInteger' }", 1.5, "other")]
    [InlineData("en", "{ minimumFractionDigits: 1 }", 1e30, "other")]
    [InlineData("pl", "{ minimumFractionDigits: 1 }", 1e30, "other")]
    public void ReadsTheOperandsFromTheNumberAsTheDigitOptionsWriteIt(string locale, string options, double value, string expected)
    {
        new Engine().Evaluate($"new Intl.PluralRules('{locale}', {options}).select({value.ToString(System.Globalization.CultureInfo.InvariantCulture)})")
            .AsString().Should().Be(expected);
    }

    /// <summary>
    /// Under a notation the operands are those of the number it writes, with its exponent: 999999.9 is "1 M" in French, a
    /// "many", and 1.04 is "1" in compact notation.
    /// </summary>
    [Theory]
    [InlineData("fr", "{ notation: 'compact' }", 999999.9, "many")]
    [InlineData("fr", "{ notation: 'compact' }", 999499, "other")]
    [InlineData("fr", "{ notation: 'compact', compactDisplay: 'long' }", 1500000, "many")]
    [InlineData("fr", "{ notation: 'scientific' }", 1234567, "many")]
    [InlineData("fr", "{ notation: 'engineering' }", 1500000, "many")]
    [InlineData("fr", "{ notation: 'standard' }", 1500000, "other")]
    [InlineData("pt", "{ notation: 'compact' }", 999999, "many")]
    [InlineData("ru", "{ notation: 'compact' }", 1234, "many")]
    [InlineData("en", "{ notation: 'compact' }", 1000, "other")]
    [InlineData("en", "{ notation: 'compact' }", 1.04, "one")]
    [InlineData("en", "{ notation: 'compact', maximumFractionDigits: 2 }", 1.04, "other")]
    public void ReadsTheOperandsFromTheNumberTheNotationWrites(string locale, string options, double value, string expected)
    {
        new Engine().Evaluate($"new Intl.PluralRules('{locale}', {options}).select({value.ToString(System.Globalization.CultureInfo.InvariantCulture)})")
            .AsString().Should().Be(expected);
    }

    [Theory]
    [InlineData("en", "cardinal", "one,other")]
    [InlineData("fr", "cardinal", "one,many,other")]
    [InlineData("cs", "cardinal", "one,few,many,other")]
    [InlineData("cy", "cardinal", "zero,one,two,few,many,other")]
    [InlineData("ja", "cardinal", "other")]
    [InlineData("en", "ordinal", "one,two,few,other")]
    [InlineData("fr", "ordinal", "one,other")]
    [InlineData("it", "ordinal", "many,other")]
    [InlineData("hi", "ordinal", "one,two,few,many,other")]
    public void ListsTheLocalesCategoriesInCldrsOrder(string locale, string type, string expected)
    {
        new Engine().Evaluate($"new Intl.PluralRules('{locale}', {{ type: '{type}' }}).resolvedOptions().pluralCategories.join()")
            .AsString().Should().Be(expected);
    }

    /// <summary>A range's category is CLDR's for its two ends' categories, and other where CLDR gives the locale none (gv).</summary>
    [Theory]
    [InlineData("en", 1, 2, "other")]
    [InlineData("en", 0, 1, "other")]
    [InlineData("ru", 2, 5, "many")]
    [InlineData("ru", 1, 2, "few")]
    [InlineData("is", 2, 1, "one")]
    [InlineData("ar", 3, 11, "many")]
    [InlineData("gv", 1, 2, "other")]
    public void SelectsARangeByCldrsPluralRanges(string locale, double start, double end, string expected)
    {
        new Engine().Evaluate($"new Intl.PluralRules('{locale}').selectRange({start}, {end})").AsString().Should().Be(expected);
    }

    /// <summary>
    /// A BigInt and a string keep the digits a Number loses, https://tc39.es/ecma402/#sec-tointlmathematicalvalue, and
    /// are rounded with all of them: 18014398509481985 is the first integer after 2^54, which no Number is. Node 26 still
    /// converts to a Number first, so it throws for a BigInt.
    /// </summary>
    [Theory]
    [InlineData("en", "{}", "1n", "one")]
    [InlineData("en", "{}", "Object(1n)", "one")]
    [InlineData("en", "{}", "{ valueOf: function () { return 1n; } }", "one")]
    [InlineData("ru", "{}", "18014398509481985", "few")]
    [InlineData("ru", "{}", "18014398509481985n", "many")]
    [InlineData("ru", "{}", "'18014398509481985'", "many")]
    [InlineData("ru", "{}", "'0x40000000000001'", "many")]
    [InlineData("en", "{}", "' 0b1 '", "one")]
    [InlineData("en", "{}", "'10e-1'", "one")]
    [InlineData("en", "{ roundingMode: 'ceil', maximumFractionDigits: 0 }", "'1.0000000000000001'", "other")]
    [InlineData("en", "{ roundingMode: 'ceil', maximumFractionDigits: 0 }", "'-1.0000000000000001'", "one")]
    [InlineData("en", "{ roundingMode: 'floor', maximumFractionDigits: 0 }", "'-1.0000000000000001'", "other")]
    [InlineData("en", "{ roundingMode: 'trunc', maximumFractionDigits: 0 }", "1.99999999999999", "one")]
    [InlineData("en", "{}", "'one'", "other")]
    [InlineData("en", "{}", "'-Infinity'", "other")]
    public void ReadsABigIntAndAStringExactly(string locale, string options, string value, string expected)
    {
        new Engine().Evaluate($"new Intl.PluralRules('{locale}', {options}).select({value})").AsString().Should().Be(expected);
    }

    /// <summary>
    /// The operands of a number with more digits than a <see cref="decimal"/> holds: 10^27 + 1 ends in twenty-six zeros and
    /// a one and is not 1, and a fraction thirty places down is still a fraction. The expected values are the CLDR rules';
    /// ICU keeps eighteen digits, so Node 26 answers "one" for the French one.
    /// </summary>
    [Theory]
    [InlineData("en", "{}", "10n ** 27n + 1n", "other")]
    [InlineData("ru", "{}", "10n ** 30n + 3n", "few")]
    [InlineData("fr", "{}", "1e27", "many")]
    [InlineData("en", "{ minimumFractionDigits: 2 }", "1e30", "other")]
    [InlineData("es", "{ maximumFractionDigits: 40 }", "'1.0000000000000000000000000000000001'", "other")]
    public void ReadsTheOperandsOfANumberWithMoreDigitsThanADecimal(string locale, string options, string value, string expected)
    {
        new Engine().Evaluate($"new Intl.PluralRules('{locale}', {options}).select({value})").AsString().Should().Be(expected);
    }

    /// <summary>
    /// The fraction digits go to 100, https://tc39.es/ecma402/#sec-setnumberformatdigitoptions, as <c>Intl.NumberFormat</c>'s do.
    /// </summary>
    [Theory]
    [InlineData("{ maximumFractionDigits: 100 }", "0,100")]
    [InlineData("{ minimumFractionDigits: 100 }", "100,100")]
    [InlineData("{ maximumFractionDigits: 101 }", "RangeError")]
    [InlineData("{ minimumFractionDigits: 101 }", "RangeError")]
    [InlineData("{ minimumFractionDigits: 21, maximumFractionDigits: 20 }", "RangeError")]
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

    [Fact]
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
