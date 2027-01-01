using Jint.HtmlParser.Css.Model;

namespace Jint.Tests.HtmlParser.Css.Model;

public sealed class CssInvalidDeclarationTests
{
    [TestCase("display", "none", "bogus")]
    [TestCase("display", "none", "blocK")]
    [TestCase("display", "none", "block block")]
    [TestCase("display", "none", "flex list-item")]
    [TestCase("display", "none", "'none'")]
    [TestCase("visibility", "hidden", "bogus")]
    [TestCase("position", "absolute", "bogus")]
    [TestCase("box-sizing", "border-box", "bogus")]
    [TestCase("width", "24px", "bogus")]
    [TestCase("width", "24px", "12")]
    [TestCase("width", "24px", "-12px")]
    [TestCase("height", "24px", "12seconds")]
    [TestCase("padding-left", "3px", "auto")]
    [TestCase("padding", "3px", "1px -2px")]
    [TestCase("margin", "3px", "1px 2px 3px 4px 5px")]
    [TestCase("font-size", "18px", "auto")]
    [TestCase("line-height", "2", "-1")]
    [TestCase("flex", "2 1 20px", "1 2 3 4")]
    [TestCase("flex-flow", "column wrap", "row column")]
    [TestCase("flex-grow", "2", "-1")]
    [TestCase("gap", "4px", "auto")]
    [TestCase("overflow", "hidden", "bogus")]
    [TestCase("border-width", "2px", "2%")]
    [TestCase("border-style", "solid", "bogus")]
    [TestCase("align-items", "center", "bogus")]
    [TestCase("justify-content", "space-between", "bogus")]
    [TestCase("white-space", "pre", "bogus")]
    [TestCase("white-space", "pre", "pre nowrap")]
    [TestCase("white-space", "pre", "collapse preserve")]
    [TestCase("white-space", "pre", "discard-inner")]
    [TestCase("white-space-collapse", "preserve", "bogus")]
    [TestCase("z-index", "2", "1.5")]
    // CSS Text 4 §8.2 and §8.1: normal | <length-percentage>.
    [TestCase("letter-spacing", "2px", "bogus")]
    [TestCase("letter-spacing", "2px", "auto")]
    [TestCase("letter-spacing", "2px", "none")]
    [TestCase("letter-spacing", "2px", "2")]
    [TestCase("letter-spacing", "2px", "2s")]
    [TestCase("letter-spacing", "2px", "1px 2px")]
    [TestCase("letter-spacing", "2px", "'normal'")]
    [TestCase("word-spacing", "1em", "bogus")]
    [TestCase("word-spacing", "1em", "-3")]
    [TestCase("word-spacing", "1em", "min-content")]
    [TestCase("word-spacing", "1em", "normal 1px")]
    [TestCase("word-spacing", "1em", "10deg")]
    // CSS Text 4 §2.1: none | [capitalize | uppercase | lowercase] || full-width || full-size-kana | math-auto.
    [TestCase("text-transform", "uppercase", "bogus")]
    [TestCase("text-transform", "uppercase", "uppercase lowercase")]
    [TestCase("text-transform", "uppercase", "full-width full-width")]
    [TestCase("text-transform", "uppercase", "full-size-kana full-width full-size-kana")]
    [TestCase("text-transform", "uppercase", "none lowercase")]
    [TestCase("text-transform", "uppercase", "math-auto full-width")]
    [TestCase("text-transform", "uppercase", "lowercase, full-width")]
    [TestCase("text-transform", "uppercase", "'lowercase'")]
    [TestCase("text-transform", "uppercase", "1px")]
    // CSS Fonts 4 §2.2, §2.3 and §2.4.
    [TestCase("font-weight", "bold", "bogus")]
    [TestCase("font-weight", "bold", "0")]
    [TestCase("font-weight", "bold", "1001")]
    [TestCase("font-weight", "bold", "-100")]
    [TestCase("font-weight", "bold", "100px")]
    [TestCase("font-weight", "bold", "bold 900")]
    [TestCase("font-style", "italic", "bogus")]
    [TestCase("font-style", "italic", "left")]
    [TestCase("font-style", "italic", "right")]
    [TestCase("font-style", "italic", "oblique 91deg")]
    [TestCase("font-style", "italic", "oblique -91deg")]
    [TestCase("font-style", "italic", "oblique 101grad")]
    [TestCase("font-style", "italic", "oblique 10")]
    [TestCase("font-style", "italic", "oblique 10px")]
    [TestCase("font-style", "italic", "italic 10deg")]
    [TestCase("font-style", "italic", "italic oblique")]
    [TestCase("font-style", "italic", "10deg")]
    [TestCase("font-stretch", "condensed", "bogus")]
    [TestCase("font-stretch", "condensed", "wider")]
    [TestCase("font-stretch", "condensed", "-1%")]
    [TestCase("font-stretch", "condensed", "100")]
    [TestCase("font-stretch", "condensed", "condensed expanded")]
    public void InvalidDeclarationsAndCssomWritesPreserveEarlierValidValues(string name, string valid, string invalid)
    {
        var block = CssDeclarationBlock.Parse($"{name}:{valid};{name}:{invalid}!important");
        block.GetPropertyValue(name).Should().Be(valid);
        block.GetPropertyPriority(name).Should().BeEmpty();
        block.SetProperty(name, invalid, "important");
        block.GetPropertyValue(name).Should().Be(valid);
        block.GetPropertyPriority(name).Should().BeEmpty();
        var sheet = CssStyleSheet.Parse($"div{{{name}:{valid};{name}:{invalid}}}");
        ((CssStyleRule) sheet.Rules[0]).Style.GetPropertyValue(name).Should().Be(valid);
    }

    [TestCase("display", "inline flex")]
    [TestCase("display", "block flow-root list-item")]
    [TestCase("display", "ruby-base-container")]
    [TestCase("width", "20ch")]
    [TestCase("width", "10cqw")]
    [TestCase("width", "fit-content(50%)")]
    [TestCase("width", "calc(100% - 10px)")]
    [TestCase("width", "round(up, 50%, 1px)")]
    [TestCase("width", "env(safe-area-inset-left)")]
    [TestCase("flex-grow", "calc(1 + 2)")]
    [TestCase("overflow", "overlay")]
    [TestCase("display", "-webkit-box")]
    [TestCase("width", "clamp(10px, 50%, 100px)")]
    [TestCase("margin", "-1px auto")]
    [TestCase("font-size", "medium")]
    [TestCase("font-size", "smaller")]
    [TestCase("line-height", "1.2")]
    [TestCase("white-space", "preserve-breaks nowrap")]
    [TestCase("justify-items", "legacy center")]
    [TestCase("align-items", "safe center")]
    [TestCase("flex", "1 0 fit-content(50%)")]
    [TestCase("flex", "1 0 calc(50% - 1px)")]
    [TestCase("align-items", "anchor-center")]
    [TestCase("letter-spacing", "normal")]
    [TestCase("letter-spacing", "-0.1em")]
    [TestCase("letter-spacing", "10%")]
    [TestCase("letter-spacing", "calc(1px + 2%)")]
    [TestCase("letter-spacing", "var(--s)")]
    [TestCase("word-spacing", "normal")]
    [TestCase("word-spacing", "-2px")]
    [TestCase("word-spacing", "5%")]
    [TestCase("word-spacing", "clamp(1px, 2em, 3px)")]
    [TestCase("word-spacing", "var(--s, 1px)")]
    [TestCase("text-transform", "none")]
    [TestCase("text-transform", "capitalize")]
    [TestCase("text-transform", "uppercase")]
    [TestCase("text-transform", "lowercase")]
    [TestCase("text-transform", "full-width")]
    [TestCase("text-transform", "full-size-kana")]
    [TestCase("text-transform", "uppercase full-width")]
    [TestCase("text-transform", "full-size-kana full-width lowercase")]
    [TestCase("text-transform", "math-auto")]
    [TestCase("text-transform", "var(--t)")]
    [TestCase("font-weight", "normal")]
    [TestCase("font-weight", "bold")]
    [TestCase("font-weight", "bolder")]
    [TestCase("font-weight", "lighter")]
    [TestCase("font-weight", "1")]
    [TestCase("font-weight", "150.25")]
    [TestCase("font-weight", "1000")]
    [TestCase("font-weight", "calc(600 + 700)")]
    [TestCase("font-weight", "var(--w)")]
    [TestCase("font-style", "normal")]
    [TestCase("font-style", "italic")]
    [TestCase("font-style", "oblique")]
    [TestCase("font-style", "oblique 14deg")]
    [TestCase("font-style", "oblique -90deg")]
    [TestCase("font-style", "oblique 90deg")]
    [TestCase("font-style", "oblique 100grad")]
    [TestCase("font-style", "oblique 0.25turn")]
    [TestCase("font-style", "oblique calc(100deg)")]
    [TestCase("font-style", "oblique var(--a)")]
    [TestCase("font-stretch", "normal")]
    [TestCase("font-stretch", "ultra-condensed")]
    [TestCase("font-stretch", "semi-expanded")]
    [TestCase("font-stretch", "0%")]
    [TestCase("font-stretch", "95.5%")]
    [TestCase("font-stretch", "calc(50% + 10%)")]
    // The prefixed names of calc(), which no specification lists and pages still ship.
    [TestCase("width", "-webkit-calc(100% - 10px)")]
    [TestCase("margin", "-moz-calc(1px + 2px)")]
    [TestCase("letter-spacing", "-webkit-calc(1px)")]
    [TestCase("word-spacing", "-moz-calc(1px + 1em)")]
    [TestCase("font-weight", "-webkit-calc(100 + 100)")]
    [TestCase("font-style", "oblique -moz-calc(10deg)")]
    public void SupportedKeywordLengthAndFunctionTextSurvives(string name, string text)
    {
        var block = CssDeclarationBlock.Parse($"{name}:{text}");
        block.GetPropertyValue(name).Should().Be(text);
    }

    [TestCase("initial")]
    [TestCase("inherit")]
    [TestCase("unset")]
    [TestCase("revert")]
    [TestCase("revert-layer")]
    [TestCase("revert-rule")]
    public void WideKeywordsRemainAccepted(string keyword)
    {
        var block = CssDeclarationBlock.Parse($"display:none;display:{keyword};padding:2px;padding:{keyword}");
        block.GetPropertyValue("display").Should().Be(keyword);
        block.GetPropertyValue("padding").Should().Be(keyword);
    }

    [TestCase("letter-spacing")]
    [TestCase("word-spacing")]
    [TestCase("text-transform")]
    [TestCase("font-weight")]
    [TestCase("font-style")]
    [TestCase("font-stretch")]
    public void TextAndFontPropertiesAcceptTheWideKeywords(string name)
    {
        foreach (var keyword in new[] { "initial", "inherit", "unset", "revert", "revert-layer" })
        {
            var block = CssDeclarationBlock.Parse($"{name}:{keyword.ToUpperInvariant()}");
            block.GetPropertyValue(name).Should().Be(keyword);
        }
    }

    // CSSOM §6.7.2: keywords are written in lowercase, and a length of zero with its unit.
    [TestCase("letter-spacing", "NORMAL", "normal")]
    [TestCase("letter-spacing", "0", "0px")]
    [TestCase("word-spacing", "0", "0px")]
    [TestCase("text-transform", "Uppercase FULL-WIDTH", "uppercase full-width")]
    [TestCase("font-weight", "BOLD", "bold")]
    [TestCase("font-style", "Italic", "italic")]
    [TestCase("font-style", "OBLIQUE 14deg", "oblique 14deg")]
    [TestCase("font-stretch", "Semi-Expanded", "semi-expanded")]
    public void TextAndFontPropertiesAreWrittenCanonically(string name, string declared, string expected)
    {
        CssDeclarationBlock.Parse($"{name}:{declared}").GetPropertyValue(name).Should().Be(expected);
    }

    [Test]
    public void KeywordEscapesCaseCommentsAndCustomTextKeepTheirDistinctSemantics()
    {
        var block = CssDeclarationBlock.Parse(@"display:block;display:N\4f NE/**/;visibility:HIDDEN;--display:bogus;--case:INITIAL;--empty:;padding:INITIAL");
        block.GetPropertyValue("display").Should().Be("none");
        block.GetPropertyValue("visibility").Should().Be("hidden");
        block.GetPropertyValue("padding").Should().Be("initial");
        block.GetPropertyValue("--display").Should().Be("bogus");
        block.GetPropertyValue("--case").Should().Be("INITIAL");
        block.GetPropertyValue("--empty").Should().Be(" ");
        block.SetProperty("display", @"N\4f NE");
        block.GetPropertyValue("display").Should().Be("none");
    }
}
