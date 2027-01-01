#nullable enable

using System.Globalization;
using Jint.Browser;

namespace Jint.Tests.Browser.Layout;

/// <summary>
/// Each property of <see cref="TextStyle"/> is what <c>getComputedStyle</c> answers for the element, and a declaration
/// that is not valid never reaches the measurer.
/// </summary>
public sealed class TextStyleTests
{
    [TestCase("font-family", "Arial, \"Helvetica Neue\", sans-serif", "Arial, \"Helvetica Neue\", sans-serif")]
    [TestCase("font-size", "2em", "40px")]
    [TestCase("font-size", "50%", "10px")]
    [TestCase("font-weight", "bold", "700")]
    [TestCase("font-weight", "banana", "400")]
    [TestCase("font-style", "oblique 14deg", "oblique 14deg")]
    [TestCase("font-style", "banana", "normal")]
    [TestCase("line-height", "normal", "normal")]
    [TestCase("line-height", "1.5", "1.5")]
    [TestCase("line-height", "150%", "30px")]
    [TestCase("letter-spacing", ".1em", "2px")]
    [TestCase("letter-spacing", "banana", "normal")]
    [TestCase("word-spacing", "3px", "3px")]
    [TestCase("word-spacing", "banana", "0px")]
    [TestCase("white-space", "pre-line", "pre-line")]
    [TestCase("white-space", "preserve nowrap", "pre")]
    [TestCase("white-space", "nowrap break-spaces", "break-spaces nowrap")]
    [TestCase("text-transform", "uppercase", "uppercase")]
    [TestCase("text-transform", "banana", "none")]
    [TestCase("direction", "rtl", "rtl")]
    public async Task APropertyIsItsComputedValue(string property, string value, string expected)
    {
        var measurer = new FixedTextMeasurer();
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { TextMeasurer = measurer });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync($"<style>body {{ font-size: 20px }} #x {{ {property}: {value} }}</style><span id=x>text</span>");
        (await page.EvaluateAsync<double>("x.offsetWidth")).Should().BePositive();

        var style = measurer.Calls.Single().Runs.Single().Style;
        var measured = property switch
        {
            "font-family" => style.FontFamily,
            "font-size" => style.FontSize.ToString(CultureInfo.InvariantCulture) + "px",
            "font-weight" => style.FontWeight,
            "font-style" => style.FontStyle,
            "line-height" => style.LineHeight,
            "letter-spacing" => style.LetterSpacing,
            "word-spacing" => style.WordSpacing,
            "white-space" => style.WhiteSpace,
            "text-transform" => style.TextTransform,
            _ => style.Direction,
        };
        measured.Should().Be(expected);
        (await page.EvaluateAsync<string>($"getComputedStyle(x).getPropertyValue('{property}')")).Should().Be(expected);
        page.Errors.Should().BeEmpty();
    }

    /// <summary>The defaults of a style that a host builds are the computed values of an element without declarations.</summary>
    [Test]
    public async Task TheDefaultsAreTheInitialValues()
    {
        var measurer = new FixedTextMeasurer();
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { TextMeasurer = measurer });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<span id=x>text</span>");
        await page.EvaluateAsync("x.offsetWidth");
        measurer.Calls.Single().Runs.Single().Style.Should().Be(new TextStyle());
    }
}
