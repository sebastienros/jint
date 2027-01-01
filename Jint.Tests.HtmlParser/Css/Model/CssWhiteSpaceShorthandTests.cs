using Jint.HtmlParser.Css.Model;

namespace Jint.Tests.HtmlParser.Css.Model;

/// <summary>The white-space shorthand sets its two longhands, and is written from them by the shortest name.</summary>
/// <remarks>https://drafts.csswg.org/css-text-4/#white-space-property</remarks>
public sealed class CssWhiteSpaceShorthandTests
{
    [TestCase("normal", "collapse", "wrap", "normal")]
    [TestCase("nowrap", "collapse", "nowrap", "nowrap")]
    [TestCase("PRE", "preserve", "nowrap", "pre")]
    [TestCase("pre-wrap", "preserve", "wrap", "pre-wrap")]
    [TestCase("pre-line", "preserve-breaks", "wrap", "pre-line")]
    [TestCase("break-spaces", "break-spaces", "wrap", "break-spaces")]
    [TestCase("collapse", "collapse", "wrap", "normal")]
    [TestCase("wrap", "collapse", "wrap", "normal")]
    [TestCase("preserve", "preserve", "wrap", "pre-wrap")]
    [TestCase("preserve nowrap", "preserve", "nowrap", "pre")]
    [TestCase("nowrap preserve", "preserve", "nowrap", "pre")]
    [TestCase("wrap preserve-breaks", "preserve-breaks", "wrap", "pre-line")]
    [TestCase("nowrap preserve-breaks", "preserve-breaks", "nowrap", "preserve-breaks nowrap")]
    [TestCase("preserve-spaces", "preserve-spaces", "wrap", "preserve-spaces")]
    [TestCase("inherit", "inherit", "inherit", "inherit")]
    public void TheShorthandSetsBothLonghands(string value, string collapse, string wrap, string expected)
    {
        var block = CssDeclarationBlock.Parse("white-space: " + value);
        block.GetPropertyValue("white-space-collapse").Should().Be(collapse);
        block.GetPropertyValue("text-wrap-mode").Should().Be(wrap);
        block.GetPropertyValue("white-space").Should().Be(expected);
    }

    [Test]
    public void ALaterLonghandChangesTheShorthand()
    {
        var block = CssDeclarationBlock.Parse("white-space: pre; text-wrap-mode: wrap");
        block.GetPropertyValue("white-space").Should().Be("pre-wrap");
        block.SetProperty("white-space", "nowrap");
        block.GetPropertyValue("white-space-collapse").Should().Be("collapse");
        block.SetProperty("text-wrap-mode", "inherit");
        block.GetPropertyValue("white-space").Should().BeEmpty();
    }
}
