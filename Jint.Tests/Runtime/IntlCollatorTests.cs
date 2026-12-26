#nullable enable

using System.Runtime.InteropServices;

namespace Jint.Tests.Runtime;

/// <summary>
/// The order <c>Intl.Collator</c> sorts in is the one of the options it reports. test262 checks the options, and the
/// order for German only. The expected orders are those of Node 26.15 (ICU 78.3).
/// </summary>
public class IntlCollatorTests
{
    /// <summary>
    /// .NET Framework sorts with Windows' own data, NLS, which has few of CLDR's collations and none for "search".
    /// </summary>
    public static bool SortsWithIcu => !RuntimeInformation.FrameworkDescription.StartsWith(".NET Framework", StringComparison.Ordinal);

    [TestCase("de", "phonebk", "Ab,\u00c4,Af", "\u00c4,Ab,Af")]
    [TestCase("de-DE", "phonebk", "Ab,\u00c4,Af", "\u00c4,Ab,Af")]
    [TestCase("es", "trad", "cz,ch", "ch,cz")]
    public void SortsByTheRequestedCollation(string locale, string collation, string expected, string withoutCollation)
        => AssertOrder(locale, collation, expected, withoutCollation);

    [IgnoreUnless(nameof(SortsWithIcu), "Windows' own collation data does not have these collations")]
    [TestCase("de-AT", "phonebk", "Af,\u00c4", "\u00c4,Af")]
    [TestCase("es-MX", "trad", "cz,ch", "ch,cz")]
    [TestCase("ln", "phonetic", "mz,mb", "mb,mz")]
    [TestCase("si", "dict", "\u0da5,\u0da3", "\u0da3,\u0da5")]
    [TestCase("sv", "trad", "W,vb", "vb,W")]
    [TestCase("vi", "trad", "cz,ch", "ch,cz")]
    [TestCase("zh", "stroke", "\u4e00,\u4e01", "\u4e01,\u4e00")]
    [TestCase("zh-Hant", "pinyin", "\u4e01,\u4e00", "\u4e00,\u4e01")]
    [TestCase("en", "emoji", "\u2605,\u2600", "\u2600,\u2605")]
    public void SortsByTheRequestedCollationOfIcu(string locale, string collation, string expected, string withoutCollation)
        => AssertOrder(locale, collation, expected, withoutCollation);

    [IgnoreUnless(nameof(SortsWithIcu), "Windows' own collation data has no order for searching")]
    [Test]
    public void UsageSearchSortsByTheSearchCollationAndReportsTheDefault()
    {
        var engine = new Engine();

        engine.Evaluate("['AE', '\u00c4'].sort(new Intl.Collator('de').compare).join()").AsString().Should().Be("\u00c4,AE");
        engine.Evaluate("['AE', '\u00c4'].sort(new Intl.Collator('de', { usage: 'search' }).compare).join()").AsString().Should().Be("AE,\u00c4");
        engine.Evaluate("new Intl.Collator('de', { usage: 'search' }).resolvedOptions().collation").AsString().Should().Be("default");
    }

    /// <summary>A collation that is asked for by name counts for searching too.</summary>
    [Test]
    public void UsageSearchKeepsTheRequestedCollation()
    {
        var engine = new Engine();

        engine.Evaluate("['ch', 'cz'].sort(new Intl.Collator('es-u-co-trad', { usage: 'search' }).compare).join()").AsString().Should().Be("cz,ch");
        engine.Evaluate("new Intl.Collator('es-u-co-trad', { usage: 'search' }).resolvedOptions().collation").AsString().Should().Be("trad");
    }

    /// <summary>
    /// The culture of a collation is cached beside the one of the plain locale, so neither may answer for the other.
    /// </summary>
    [Test]
    public void ACollationDoesNotChangeTheOrderOfOtherCollators()
    {
        var engine = new Engine();
        engine.Execute("function sort(...args) { return ['Af', '\u00c4', 'Ab'].sort(new Intl.Collator(...args).compare).join(); }");

        engine.Evaluate("sort('de')").AsString().Should().Be("\u00c4,Ab,Af");
        engine.Evaluate("sort('de-u-co-phonebk')").AsString().Should().Be("Ab,\u00c4,Af");
        engine.Evaluate("sort('de')").AsString().Should().Be("\u00c4,Ab,Af");
        engine.Evaluate("sort('de', { collation: 'standard' })").AsString().Should().Be("\u00c4,Ab,Af");
    }

    [TestCase("en", "r\u00e9sum\u00e9 1,resume 2,resume 10", TestName = "NumericSortsByValueBeforeAccents")]
    [TestCase("en", "A 2,a 10", TestName = "NumericSortsByValueBeforeCase")]
    [TestCase("en", "1,a,a1,a02,a10,b", TestName = "NumericSortsTextAndNumbers")]
    [TestCase("en", "1.5,1.10", TestName = "NumericReadsEachPartOfADecimal")]
    [TestCase("en", "0,8,9,10,99,100,999999999,1000000000,9999999999", TestName = "NumericSortsNumbersOfEachLength")]
    [TestCase("en", "1,9223372036854775807,9223372036854775808,99999999999999999999,100000000000000000000", TestName = "NumericSortsNumbersAboveInt64")]
    [TestCase("en", "2,\u0661\u0660,11", TestName = "NumericReadsArabicDigits")]
    [TestCase("en", "2,\ud835\udfcf\ud835\udfce,11", TestName = "NumericReadsDigitsOutsideTheBasicPlane")]
    [TestCase("es-u-co-trad", "cz1,ch2,ch10", TestName = "NumericKeepsTheLetterPairsOfACollation")]
    public void NumericSortsNumbersByValue(string locale, string expected)
        => Sort(expected, locale, "{ numeric: true }").Should().Be(expected);

    [TestCase("01", "1")]
    [TestCase("0", "000")]
    [TestCase("a-1", "a-01")]
    [TestCase("1", "\u0661")]
    public void NumericIgnoresHowANumberIsWritten(string x, string y)
        => Compare(x, y, "{ numeric: true }").Should().Be(0);

    [Test]
    public void NumericComparesNumbersOfAnyLength()
    {
        Compare(new string('9', 300), "1" + new string('0', 300), "{ numeric: true }").Should().Be(-1);
        Compare("1" + new string('0', 300), new string('0', 300) + "2", "{ numeric: true }").Should().Be(1);
    }

    [TestCase("upper", "A,a,AA,Aa,aA,aa,B,b")]
    [TestCase("lower", "a,A,aa,aA,Aa,AA,b,B")]
    [TestCase("false", "a,A,aa,aA,Aa,AA,b,B")]
    [TestCase("upper", "\u01c4,\u01c5,\u01c6", TestName = "CaseFirstPutsTitlecaseInTheMiddle")]
    [TestCase("upper", "\ud801\udc00,\ud801\udc28", TestName = "CaseFirstReadsLettersOutsideTheBasicPlane")]
    [TestCase("upper", "e,E\u0301,\u00e9", TestName = "CaseFirstComesAfterAccents")]
    public void CaseFirstOrdersStringsThatDifferInCase(string caseFirst, string expected)
    {
        Sort(expected, "en", $"{{ caseFirst: '{caseFirst}' }}").Should().Be(expected);
        Sort(expected, "en-u-kf-" + caseFirst, "{}").Should().Be(expected);
    }

    [TestCase("A1", "a01", "{ caseFirst: 'upper', numeric: true }", -1)]
    [TestCase("\u00e9A", "ea", "{ caseFirst: 'upper', sensitivity: 'case' }", -1)]
    [TestCase("e\u0323\u0301a", "eA", "{ caseFirst: 'upper', sensitivity: 'case' }", 1)]
    [TestCase("-Ab", "aB", "{ caseFirst: 'upper', ignorePunctuation: true }", -1)]
    [TestCase("a", "A", "{ caseFirst: 'upper', sensitivity: 'accent' }", 0)]
    [TestCase("a", "A", "{ caseFirst: 'upper', sensitivity: 'base' }", 0)]
    public void CaseFirstWorksWithTheOtherOptions(string x, string y, string options, int expected)
    {
        Compare(x, y, options).Should().Be(expected);
        Compare(y, x, options).Should().Be(-expected);
    }

    /// <summary>Danish and Maltese sort capitals first unless a script asks for something else.</summary>
    [IgnoreUnless(nameof(SortsWithIcu), "Windows' own collation data has no such default")]
    [TestCase("da", "{}", "upper", "A,a,B,b")]
    [TestCase("mt", "{}", "upper", "A,a,B,b")]
    [TestCase("da", "{ caseFirst: 'lower' }", "lower", "a,A,b,B")]
    [TestCase("da", "{ caseFirst: 'false' }", "false", "a,A,b,B")]
    [TestCase("da-u-kf-lower", "{}", "lower", "a,A,b,B")]
    [TestCase("da", "{ usage: 'search' }", "false", "a,A,b,B")]
    [TestCase("en", "{}", "false", "a,A,b,B")]
    public void CaseFirstStartsFromTheOrderOfTheLocale(string locale, string options, string reported, string expected)
    {
        Sort(expected, locale, options).Should().Be(expected);
        new Engine().Evaluate($"new Intl.Collator('{locale}', {options}).resolvedOptions().caseFirst").AsString().Should().Be(reported);
    }

    private static string Sort(string list, string locale, string options)
    {
        var engine = new Engine();
        engine.SetValue("list", list);
        return engine.Evaluate($"list.split(',').reverse().sort(new Intl.Collator('{locale}', {options}).compare).join()").AsString();
    }

    private static double Compare(string x, string y, string options)
    {
        var engine = new Engine();
        engine.SetValue("x", x);
        engine.SetValue("y", y);
        return engine.Evaluate($"new Intl.Collator('en', {options}).compare(x, y)").AsNumber();
    }

    private static void AssertOrder(string locale, string collation, string expected, string withoutCollation)
    {
        var options = $"{{ collation: '{collation}' }}";

        Sort(expected, locale, "{}").Should().Be(withoutCollation);
        Sort(expected, locale, options).Should().Be(expected);
        Sort(expected, locale + "-u-co-" + collation, "{}").Should().Be(expected);
        new Engine().Evaluate($"new Intl.Collator('{locale}', {options}).resolvedOptions().collation").AsString().Should().Be(collation);
    }
}
