#nullable enable

using System.Runtime.InteropServices;

namespace Jint.Tests.Runtime;

/// <summary>
/// The order <c>Intl.Collator</c> sorts in is the one of the collation it reports. test262 asks for German only.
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

    private static void AssertOrder(string locale, string collation, string expected, string withoutCollation)
    {
        var engine = new Engine();
        engine.SetValue("locale", locale);
        engine.SetValue("collation", collation);
        engine.SetValue("list", expected);
        engine.Execute("function sort(...args) { return list.split(',').reverse().sort(new Intl.Collator(...args).compare).join(); }");

        engine.Evaluate("sort(locale)").AsString().Should().Be(withoutCollation);
        engine.Evaluate("sort(locale, { collation })").AsString().Should().Be(expected);
        engine.Evaluate("sort(locale + '-u-co-' + collation)").AsString().Should().Be(expected);
        engine.Evaluate("new Intl.Collator(locale, { collation }).resolvedOptions().collation").AsString().Should().Be(collation);
    }
}
