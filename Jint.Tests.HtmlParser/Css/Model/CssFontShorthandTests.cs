#nullable enable

using Jint.HtmlParser.Css.Model;

namespace Jint.Tests.HtmlParser.Css.Model;

/// <summary>The font shorthand sets and resets its longhands, and is written from them.</summary>
/// <remarks>
/// https://drafts.csswg.org/css-fonts-4/#font-prop; most rows are those of the web-platform-tests
/// css/css-fonts/parsing/font-valid.html, font-invalid.html and css/css-fonts/font-shorthand-serialization-*.html.
/// </remarks>
[TestFixture]
public sealed class CssFontShorthandTests
{
    [Test]
    public void ComponentsBeforeTheSizeAreOrderFreeAndOmittedOnesReset()
    {
        var block = CssDeclarationBlock.Parse("font-kerning: none; font: CONDENSED oblique 25deg 753 12pt/1.5 \"Helvetica Neue\", Serif");
        block.GetPropertyValue("font-style").Should().Be("oblique 25deg");
        block.GetPropertyValue("font-variant").Should().Be("normal");
        block.GetPropertyValue("font-weight").Should().Be("753");
        block.GetPropertyValue("font-stretch").Should().Be("condensed");
        block.GetPropertyValue("font-size").Should().Be("12pt");
        block.GetPropertyValue("line-height").Should().Be("1.5");
        block.GetPropertyValue("font-family").Should().Be("\"Helvetica Neue\", Serif");
        block.GetPropertyValue("font-kerning").Should().Be("auto");
        block.GetPropertyValue("font").Should().Be("oblique 25deg 753 condensed 12pt / 1.5 \"Helvetica Neue\", Serif");
        block.CssText.Should().Be("font: oblique 25deg 753 condensed 12pt / 1.5 \"Helvetica Neue\", Serif;");
    }

    [TestCase("xx-small serif", "xx-small serif")]
    [TestCase("normal normal normal normal medium/normal sans-serif", "medium sans-serif")]
    [TestCase("ultra-expanded lighter small-caps italic 20%/1.2 FB Armada", "italic small-caps lighter ultra-expanded 20% / 1.2 FB Armada")]
    [TestCase("normal bold LARGER / calc(120% + 1.2em) fantasy", "bold larger / calc(120% + 1.2em) fantasy")]
    // CSSOM §6.7.2: a length of zero is written with its unit, a line height of zero is a number.
    [TestCase("100 0/0 x", "100 0px / 0 x")]
    [TestCase("400 12px x", "400 12px x")]
    [TestCase(".5em x", "0.5em x")]
    [TestCase("calc(30% - 40px) monospace", "calc(30% - 40px) monospace")]
    [TestCase("large menu", "large menu")]
    [TestCase("inherit", "inherit")]
    [TestCase("var(--f)", "var(--f)")]
    // CSS Fonts 4 §2.4: the styles of the longhand, with the ends of the range of an oblique angle.
    [TestCase("LEFT 12px x", "left 12px x")]
    [TestCase("right bold 12px x", "right bold 12px x")]
    [TestCase("oblique -90deg 12px x", "oblique -90deg 12px x")]
    [TestCase("oblique 100grad 12px x", "oblique 100grad 12px x")]
    // CSS Fonts 4 §2.7: a system font sets every longhand; no user preference is known here.
    [TestCase("caption", "16px system-ui")]
    [TestCase("Status-Bar", "16px system-ui")]
    public void ValidValuesAreWrittenInCanonicalOrder(string value, string expected)
    {
        var block = CssDeclarationBlock.Parse("font: " + value);
        block.GetPropertyValue("font").Should().Be(expected);
        CssDeclarationBlock.Parse(block.CssText).GetPropertyValue("font").Should().Be(expected);
    }

    [TestCase("menu icon")]
    [TestCase("italic oblique xx-small serif")]
    [TestCase("small-caps small-caps medium/normal sans-serif")]
    [TestCase("bold bolder xx-large/1.2 cursive")]
    [TestCase("ultra-condensed extra-condensed larger fantasy")]
    [TestCase("italic small-caps lighter condensed normal smaller monospace")]
    [TestCase("normal normal normal normal normal 20%/1.2 \"FB Armada\"")]
    [TestCase("italic small-caps lighter condensed smaller")]
    [TestCase("normal 100 semi-condensed oblique small-caps Menu")]
    [TestCase("100% larger / 2 fantasy")]
    [TestCase("oldstyle-nums medium serif")]
    [TestCase("petite-caps medium serif")]
    [TestCase("12px")]
    [TestCase("Arial")]
    [TestCase("12px Arial,")]
    [TestCase("12px/ Arial")]
    [TestCase("12px/auto Arial")]
    [TestCase("12px/-1 Arial")]
    [TestCase("-12px Arial")]
    [TestCase("12 Arial")]
    [TestCase("1001 12px Arial")]
    [TestCase("12px inherit")]
    [TestCase("oblique 91deg 12px x")]
    [TestCase("oblique -91deg 12px x")]
    public void InvalidValuesLeaveTheEarlierDeclaration(string value)
    {
        var block = CssDeclarationBlock.Parse("font: italic 10px serif; font: " + value);
        block.GetPropertyValue("font").Should().Be("italic 10px serif");
        block.SetProperty("font", value);
        block.GetPropertyValue("font").Should().Be("italic 10px serif");
    }

    [TestCase("font-family", "sans-serif", "16px sans-serif")]
    [TestCase("font-variant", "small-caps", "small-caps 16px serif")]
    [TestCase("font-stretch", "semi-expanded", "semi-expanded 16px serif")]
    [TestCase("line-height", "2", "16px / 2 serif")]
    [TestCase("font-size-adjust", "none", "16px serif")]
    [TestCase("font-variant", "all-small-caps", "")]
    [TestCase("font-stretch", "95%", "")]
    [TestCase("font-size-adjust", "0", "")]
    [TestCase("font-kerning", "normal", "")]
    [TestCase("font-feature-settings", "\"sinf\"", "")]
    [TestCase("font-optical-sizing", "none", "")]
    [TestCase("font-weight", "inherit", "")]
    public void ALonghandTheShorthandCannotNameLeavesItEmpty(string longhand, string value, string expected)
    {
        var block = CssDeclarationBlock.Parse("font: 16px serif");
        block.SetProperty(longhand, value);
        block.GetPropertyValue("font").Should().Be(expected);
        block.GetPropertyValue("font-family").Should().NotBeEmpty();
    }

    [Test]
    public void ImportanceAndRemovalReachEveryLonghand()
    {
        var block = CssDeclarationBlock.Parse("font: 16px serif !important; font-size: 10px");
        block.GetPropertyPriority("font").Should().Be("important");
        block.GetPropertyValue("font-size").Should().Be("16px");
        block.RemoveProperty("font").Should().Be("16px serif");
        block.Count.Should().Be(0);
    }

    [TestCase("auto")]
    [TestCase("min-content")]
    [TestCase("fit-content(10px)")]
    public void ALineHeightIsNoSizeOfABox(string value)
    {
        // CSS Inline 3 §4.3: normal | <number> | <length-percentage>.
        CssDeclarationBlock.Parse("line-height: 2; line-height: " + value).GetPropertyValue("line-height").Should().Be("2");
    }
}
