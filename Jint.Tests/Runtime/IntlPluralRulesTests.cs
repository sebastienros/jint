#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// <c>Intl.PluralRules</c> selects by CLDR 48's plural rules for every locale, cardinal and ordinal, and by its plural ranges,
/// with the operands read from the number as the digit options write it: https://tc39.es/ecma402/#sec-intl.pluralrules.prototype.select.
/// Every expected value is what Node 26 (ICU 78.3, CLDR 48) answers.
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
    [TestCase("en", "{ minimumFractionDigits: 1 }", 1e30, "other")]
    [TestCase("pl", "{ minimumFractionDigits: 1 }", 1e30, "other")]
    public void ReadsTheOperandsFromTheNumberAsTheDigitOptionsWriteIt(string locale, string options, double value, string expected)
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
}
