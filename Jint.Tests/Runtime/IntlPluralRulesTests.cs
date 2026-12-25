#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// <c>Intl.PluralRules</c> selects by CLDR 48's plural rules for every locale, cardinal and ordinal, and by its plural ranges,
/// with the operands read from the number as the digit options write it: https://tc39.es/ecma402/#sec-intl.pluralrules.prototype.select.
/// Every expected value is what Node 26 (ICU 78.3, CLDR 48) answers.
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
    public void ReadsTheOperandsFromTheNumberAsTheDigitOptionsWriteIt(string locale, string options, double value, string expected)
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
}
