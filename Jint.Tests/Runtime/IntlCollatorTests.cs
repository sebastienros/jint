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

    [Theory]
    [InlineData("de", "phonebk", "Ab,\u00c4,Af", "\u00c4,Ab,Af")]
    [InlineData("de-DE", "phonebk", "Ab,\u00c4,Af", "\u00c4,Ab,Af")]
    [InlineData("es", "trad", "cz,ch", "ch,cz")]
    public void SortsByTheRequestedCollation(string locale, string collation, string expected, string withoutCollation)
        => AssertOrder(locale, collation, expected, withoutCollation);

    [Theory(SkipUnless = nameof(SortsWithIcu), Skip = "Windows' own collation data does not have these collations")]
    [InlineData("de-AT", "phonebk", "Af,\u00c4", "\u00c4,Af")]
    [InlineData("es-MX", "trad", "cz,ch", "ch,cz")]
    [InlineData("ln", "phonetic", "mz,mb", "mb,mz")]
    [InlineData("si", "dict", "\u0da5,\u0da3", "\u0da3,\u0da5")]
    [InlineData("sv", "trad", "W,vb", "vb,W")]
    [InlineData("vi", "trad", "cz,ch", "ch,cz")]
    [InlineData("zh", "stroke", "\u4e00,\u4e01", "\u4e01,\u4e00")]
    [InlineData("zh-Hant", "pinyin", "\u4e01,\u4e00", "\u4e00,\u4e01")]
    [InlineData("en", "emoji", "\u2605,\u2600", "\u2600,\u2605")]
    public void SortsByTheRequestedCollationOfIcu(string locale, string collation, string expected, string withoutCollation)
        => AssertOrder(locale, collation, expected, withoutCollation);

    [Fact(SkipUnless = nameof(SortsWithIcu), Skip = "Windows' own collation data has no order for searching")]
    public void UsageSearchSortsByTheSearchCollationAndReportsTheDefault()
    {
        var engine = new Engine();

        engine.Evaluate("['AE', '\u00c4'].sort(new Intl.Collator('de').compare).join()").AsString().Should().Be("\u00c4,AE");
        engine.Evaluate("['AE', '\u00c4'].sort(new Intl.Collator('de', { usage: 'search' }).compare).join()").AsString().Should().Be("AE,\u00c4");
        engine.Evaluate("new Intl.Collator('de', { usage: 'search' }).resolvedOptions().collation").AsString().Should().Be("default");
    }

    /// <summary>A collation that is asked for by name counts for searching too.</summary>
    [Fact]
    public void UsageSearchKeepsTheRequestedCollation()
    {
        var engine = new Engine();

        engine.Evaluate("['ch', 'cz'].sort(new Intl.Collator('es-u-co-trad', { usage: 'search' }).compare).join()").AsString().Should().Be("cz,ch");
        engine.Evaluate("new Intl.Collator('es-u-co-trad', { usage: 'search' }).resolvedOptions().collation").AsString().Should().Be("trad");
    }

    /// <summary>
    /// The culture of a collation is cached beside the one of the plain locale, so neither may answer for the other.
    /// </summary>
    [Fact]
    public void ACollationDoesNotChangeTheOrderOfOtherCollators()
    {
        var engine = new Engine();
        engine.Execute("function sort(...args) { return ['Af', '\u00c4', 'Ab'].sort(new Intl.Collator(...args).compare).join(); }");

        engine.Evaluate("sort('de')").AsString().Should().Be("\u00c4,Ab,Af");
        engine.Evaluate("sort('de-u-co-phonebk')").AsString().Should().Be("Ab,\u00c4,Af");
        engine.Evaluate("sort('de')").AsString().Should().Be("\u00c4,Ab,Af");
        engine.Evaluate("sort('de', { collation: 'standard' })").AsString().Should().Be("\u00c4,Ab,Af");
    }

    [Theory]
    [InlineData("en", "r\u00e9sum\u00e9 1,resume 2,resume 10")]
    [InlineData("en", "A 2,a 10")]
    [InlineData("en", "1,a,a1,a02,a10,b")]
    [InlineData("en", "1.5,1.10")]
    [InlineData("en", "0,8,9,10,99,100,999999999,1000000000,9999999999")]
    [InlineData("en", "1,9223372036854775807,9223372036854775808,99999999999999999999,100000000000000000000")]
    [InlineData("en", "2,\u0661\u0660,11")]
    [InlineData("en", "2,\ud835\udfcf\ud835\udfce,11")]
    [InlineData("es-u-co-trad", "cz1,ch2,ch10")]
    public void NumericSortsNumbersByValue(string locale, string expected)
        => Sort(expected, locale, "{ numeric: true }").Should().Be(expected);

    [Theory]
    [InlineData("01", "1")]
    [InlineData("0", "000")]
    [InlineData("a-1", "a-01")]
    [InlineData("1", "\u0661")]
    public void NumericIgnoresHowANumberIsWritten(string x, string y)
        => Compare(x, y, "{ numeric: true }").Should().Be(0);

    [Fact]
    public void NumericComparesNumbersOfAnyLength()
    {
        Compare(new string('9', 300), "1" + new string('0', 300), "{ numeric: true }").Should().Be(-1);
        Compare("1" + new string('0', 300), new string('0', 300) + "2", "{ numeric: true }").Should().Be(1);
    }

    [Theory]
    [InlineData("upper", "A,a,AA,Aa,aA,aa,B,b")]
    [InlineData("lower", "a,A,aa,aA,Aa,AA,b,B")]
    [InlineData("false", "a,A,aa,aA,Aa,AA,b,B")]
    [InlineData("upper", "\u01c4,\u01c5,\u01c6")]
    [InlineData("upper", "\ud801\udc00,\ud801\udc28")]
    [InlineData("upper", "e,E\u0301,\u00e9")]
    public void CaseFirstOrdersStringsThatDifferInCase(string caseFirst, string expected)
    {
        Sort(expected, "en", $"{{ caseFirst: '{caseFirst}' }}").Should().Be(expected);
        Sort(expected, "en-u-kf-" + caseFirst, "{}").Should().Be(expected);
    }

    [Theory]
    [InlineData("A1", "a01", "{ caseFirst: 'upper', numeric: true }", -1)]
    [InlineData("\u00e9A", "ea", "{ caseFirst: 'upper', sensitivity: 'case' }", -1)]
    [InlineData("e\u0323\u0301a", "eA", "{ caseFirst: 'upper', sensitivity: 'case' }", 1)]
    [InlineData("-Ab", "aB", "{ caseFirst: 'upper', ignorePunctuation: true }", -1)]
    [InlineData("a", "A", "{ caseFirst: 'upper', sensitivity: 'accent' }", 0)]
    [InlineData("a", "A", "{ caseFirst: 'upper', sensitivity: 'base' }", 0)]
    public void CaseFirstWorksWithTheOtherOptions(string x, string y, string options, int expected)
    {
        Compare(x, y, options).Should().Be(expected);
        Compare(y, x, options).Should().Be(-expected);
    }

    /// <summary>Danish and Maltese sort capitals first unless a script asks for something else.</summary>
    [Theory(SkipUnless = nameof(SortsWithIcu), Skip = "Windows' own collation data has no such default")]
    [InlineData("da", "{}", "upper", "A,a,B,b")]
    [InlineData("mt", "{}", "upper", "A,a,B,b")]
    [InlineData("da", "{ caseFirst: 'lower' }", "lower", "a,A,b,B")]
    [InlineData("da", "{ caseFirst: 'false' }", "false", "a,A,b,B")]
    [InlineData("da-u-kf-lower", "{}", "lower", "a,A,b,B")]
    [InlineData("da", "{ usage: 'search' }", "false", "a,A,b,B")]
    [InlineData("en", "{}", "false", "a,A,b,B")]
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
