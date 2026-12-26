#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// https://tc39.es/ecma402/#sec-canonicalizeunicodelocaleid replaces a tag's aliases with CLDR 48's alias rules, applied
/// as UTS #35 Annex C applies them: language aliases (<c>no</c> stays <c>no</c>), rules of several fields (legacy and
/// grandfathered tags), territories that split into several (the language's likeliest successor), scripts and variants.
/// Every expected value is what Node 26 (ICU 78.3, CLDR 48.0) answers, but for three aliases of CLDR 48.2 Node does not
/// apply.
/// </summary>
public class IntlLocaleAliasTests
{
    [TestCase("no", "no")]
    [TestCase("no-NO", "no-NO")]
    [TestCase("nor", "no")]
    [TestCase("knn", "knn")]
    [TestCase("mnk", "mnk")]
    [TestCase("gom", "kok")]
    [TestCase("ajp", "apc")]
    [TestCase("sh", "sr-Latn")]
    [TestCase("sh-Cyrl", "sr-Cyrl")]
    [TestCase("cnr", "sr-ME")]
    [TestCase("cnr-Latn", "sr-Latn-ME")]
    public void ALanguageAliasIsCldr48s(string tag, string expected) => Canonical(tag).Should().Be(expected);

    /// <summary>
    /// CLDR 48.2's aliases for Bihari, Twi and Norwegian Sign Language, which Node 26, whose ICU carries CLDR 48.0
    /// (<c>process.versions.cldr</c>), does not apply. The value is the pinned data's, not Node's.
    /// </summary>
    [TestCase("bh", "bho")]
    [TestCase("tw", "ak")]
    [TestCase("sgn-NO", "nsi")]
    public void AnAliasNewerThanNodesCldrIsTheOneThePinnedDataHas(string tag, string expected) => Canonical(tag).Should().Be(expected);

    [TestCase("art-lojban", "jbo")]
    [TestCase("zh-guoyu-u-ca-chinese", "zh-u-ca-chinese")]
    [TestCase("sgn-BR", "bzs")]
    [TestCase("sgn-BR-u-nu-latn", "bzs-u-nu-latn")]
    [TestCase("no-bokmal", "nb")]
    [TestCase("und-arevela", "und")]
    [TestCase("de-arevela", "de")]
    [TestCase("hy-arevmda", "hyw")]
    [TestCase("de-aaland", "de-AX")]
    [TestCase("ja-Latn-hepburn-heploc", "ja-Latn-alalc97")]
    [TestCase("el-polytoni", "el-polyton")]
    [TestCase("und-Qaai", "und-Zinh")]
    [TestCase("en-Qaai-US", "en-Zinh-US")]
    public void ARuleOfSeveralFieldsAppliesToTheFieldsItNames(string tag, string expected) => Canonical(tag).Should().Be(expected);

    /// <summary>A territory that split into several becomes the one the language is likeliest in, else the first.</summary>
    [TestCase("hy-SU", "hy-AM")]
    [TestCase("uz-SU", "uz-UZ")]
    [TestCase("und-Arab-SU", "und-Arab-RU")]
    [TestCase("und-Latn-SU", "und-Latn-RU")]
    [TestCase("en-172", "en-RU")]
    [TestCase("sr-CS", "sr-RS")]
    [TestCase("sr-Latn-CS", "sr-Latn-RS")]
    [TestCase("nl-530", "nl-CW")]
    [TestCase("en-200", "en-CZ")]
    [TestCase("de-DD", "de-DE")]
    public void ASplitTerritoryBecomesTheLanguagesLikeliestSuccessor(string tag, string expected) => Canonical(tag).Should().Be(expected);

    [TestCase("en-t-iw", "en-t-he")]
    [TestCase("en-t-sh", "en-t-sr-latn")]
    [TestCase("en-t-hy-su", "en-t-hy-am")]
    [TestCase("en-t-no", "en-t-no")]
    public void ATransformedContentsLanguageIsCanonicalizedTheSameWay(string tag, string expected) => Canonical(tag).Should().Be(expected);

    [TestCase("new Intl.Locale('sh', { script: 'Cyrl' })", "sr-Cyrl")]
    [TestCase("new Intl.Locale('en', { region: 'SU' })", "en-RU")]
    [TestCase("new Intl.Locale('hy', { region: 'SU' })", "hy-AM")]
    [TestCase("new Intl.Locale('uz', { region: '810' })", "uz-UZ")]
    [TestCase("new Intl.Locale('en', { region: '554' })", "en-NZ")]
    [TestCase("new Intl.Locale('und', { language: 'iw' })", "he")]
    [TestCase("new Intl.Locale('art-lojban')", "jbo")]
    [TestCase("new Intl.Locale('no')", "no")]
    public void IntlLocaleCanonicalizesItsTagAndOptionsAlike(string locale, string expected)
        => EveryLanguage.NewEngine().Evaluate($"{locale}.toString()").AsString().Should().Be(expected);

    /// <summary><c>no</c> is a locale of its own again, so every service resolves it as itself.</summary>
    [Test]
    public void NoResolvesAsItself()
    {
        var engine = EveryLanguage.NewEngine();
        engine.Evaluate("new Intl.PluralRules('no').resolvedOptions().locale").AsString().Should().Be("no");
        engine.Evaluate("new Intl.DateTimeFormat('no').resolvedOptions().locale").AsString().Should().Be("no");
    }

    private static string Canonical(string tag) => EveryLanguage.NewEngine().Evaluate($"Intl.getCanonicalLocales('{tag}')[0]").AsString();
}
