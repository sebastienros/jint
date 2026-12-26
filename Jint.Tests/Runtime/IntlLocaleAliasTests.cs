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
    [Theory]
    [InlineData("no", "no")]
    [InlineData("no-NO", "no-NO")]
    [InlineData("nor", "no")]
    [InlineData("knn", "knn")]
    [InlineData("mnk", "mnk")]
    [InlineData("gom", "kok")]
    [InlineData("ajp", "apc")]
    [InlineData("sh", "sr-Latn")]
    [InlineData("sh-Cyrl", "sr-Cyrl")]
    [InlineData("cnr", "sr-ME")]
    [InlineData("cnr-Latn", "sr-Latn-ME")]
    public void ALanguageAliasIsCldr48s(string tag, string expected) => Canonical(tag).Should().Be(expected);

    /// <summary>
    /// CLDR 48.2's aliases for Bihari, Twi and Norwegian Sign Language, which Node 26, whose ICU carries CLDR 48.0
    /// (<c>process.versions.cldr</c>), does not apply. The value is the pinned data's, not Node's.
    /// </summary>
    [Theory]
    [InlineData("bh", "bho")]
    [InlineData("tw", "ak")]
    [InlineData("sgn-NO", "nsi")]
    public void AnAliasNewerThanNodesCldrIsTheOneThePinnedDataHas(string tag, string expected) => Canonical(tag).Should().Be(expected);

    [Theory]
    [InlineData("art-lojban", "jbo")]
    [InlineData("zh-guoyu-u-ca-chinese", "zh-u-ca-chinese")]
    [InlineData("sgn-BR", "bzs")]
    [InlineData("sgn-BR-u-nu-latn", "bzs-u-nu-latn")]
    [InlineData("no-bokmal", "nb")]
    [InlineData("und-arevela", "und")]
    [InlineData("de-arevela", "de")]
    [InlineData("hy-arevmda", "hyw")]
    [InlineData("de-aaland", "de-AX")]
    [InlineData("ja-Latn-hepburn-heploc", "ja-Latn-alalc97")]
    [InlineData("el-polytoni", "el-polyton")]
    [InlineData("und-Qaai", "und-Zinh")]
    [InlineData("en-Qaai-US", "en-Zinh-US")]
    public void ARuleOfSeveralFieldsAppliesToTheFieldsItNames(string tag, string expected) => Canonical(tag).Should().Be(expected);

    /// <summary>A territory that split into several becomes the one the language is likeliest in, else the first.</summary>
    [Theory]
    [InlineData("hy-SU", "hy-AM")]
    [InlineData("uz-SU", "uz-UZ")]
    [InlineData("und-Arab-SU", "und-Arab-RU")]
    [InlineData("und-Latn-SU", "und-Latn-RU")]
    [InlineData("en-172", "en-RU")]
    [InlineData("sr-CS", "sr-RS")]
    [InlineData("sr-Latn-CS", "sr-Latn-RS")]
    [InlineData("nl-530", "nl-CW")]
    [InlineData("en-200", "en-CZ")]
    [InlineData("de-DD", "de-DE")]
    public void ASplitTerritoryBecomesTheLanguagesLikeliestSuccessor(string tag, string expected) => Canonical(tag).Should().Be(expected);

    [Theory]
    [InlineData("en-t-iw", "en-t-he")]
    [InlineData("en-t-sh", "en-t-sr-latn")]
    [InlineData("en-t-hy-su", "en-t-hy-am")]
    [InlineData("en-t-no", "en-t-no")]
    public void ATransformedContentsLanguageIsCanonicalizedTheSameWay(string tag, string expected) => Canonical(tag).Should().Be(expected);

    [Theory]
    [InlineData("new Intl.Locale('sh', { script: 'Cyrl' })", "sr-Cyrl")]
    [InlineData("new Intl.Locale('en', { region: 'SU' })", "en-RU")]
    [InlineData("new Intl.Locale('hy', { region: 'SU' })", "hy-AM")]
    [InlineData("new Intl.Locale('uz', { region: '810' })", "uz-UZ")]
    [InlineData("new Intl.Locale('en', { region: '554' })", "en-NZ")]
    [InlineData("new Intl.Locale('und', { language: 'iw' })", "he")]
    [InlineData("new Intl.Locale('art-lojban')", "jbo")]
    [InlineData("new Intl.Locale('no')", "no")]
    public void IntlLocaleCanonicalizesItsTagAndOptionsAlike(string locale, string expected)
        => EveryLanguage.NewEngine().Evaluate($"{locale}.toString()").AsString().Should().Be(expected);

    /// <summary><c>no</c> is a locale of its own again, so every service resolves it as itself.</summary>
    [Fact]
    public void NoResolvesAsItself()
    {
        var engine = EveryLanguage.NewEngine();
        engine.Evaluate("new Intl.PluralRules('no').resolvedOptions().locale").AsString().Should().Be("no");
        engine.Evaluate("new Intl.DateTimeFormat('no').resolvedOptions().locale").AsString().Should().Be("no");
    }

    private static string Canonical(string tag) => EveryLanguage.NewEngine().Evaluate($"Intl.getCanonicalLocales('{tag}')[0]").AsString();
}
