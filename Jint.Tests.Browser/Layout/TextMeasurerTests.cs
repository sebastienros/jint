#nullable enable

using System.Text.Json;
using Jint.Browser;
using Jint.Tests.Browser.DevTools;

namespace Jint.Tests.Browser.Layout;

/// <summary>The contract of <see cref="TextMeasurer"/>: what it is asked, and what its answers and exceptions do.</summary>
public sealed class TextMeasurerTests
{
    /// <summary>A run has the text of one node, white space included, in the style of the element that holds it.</summary>
    [Test]
    public async Task ARunIsOneTextNodeInTheStyleOfItsElement()
    {
        var measurer = new FixedTextMeasurer();
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { TextMeasurer = measurer });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("""
            <style>
              #x { font: italic 14px/1.5 Arial, sans-serif; letter-spacing: .1em; word-spacing: 2px; direction: rtl }
              #x b { white-space: pre-wrap; text-transform: uppercase; line-height: 150% }
            </style>
            <div><span id=x>One <b>two</b><br>three</span></div>
            """);
        (await page.EvaluateAsync<double>("x.getBoundingClientRect().width")).Should().BePositive();

        // One paragraph on each side of the <br>, each asked for its widest width, which fits.
        measurer.Calls.Select(call => call.Available).Should().Equal(double.PositiveInfinity, double.PositiveInfinity);
        measurer.Calls[0].Runs.Select(run => run.Text).Should().Equal("One ", "two");
        measurer.Calls[1].Runs.Select(run => run.Text).Should().Equal("three");
        measurer.Calls[1].Runs[0].Style.Should().Be(measurer.Calls[0].Runs[0].Style, "styles compare by value");

        foreach (var (element, style) in new[] { ("x", measurer.Calls[0].Runs[0].Style), ("x.querySelector('b')", measurer.Calls[0].Runs[1].Style) })
        {
            (await page.EvaluateAsync<string>($$"""
                (() => { const s = getComputedStyle({{element}});
                  return [s.fontFamily, s.fontSize, s.fontWeight, s.fontStyle, s.lineHeight, s.letterSpacing, s.wordSpacing, s.whiteSpace, s.textTransform, s.direction].join('|'); })()
                """)).Should().Be(FormattableString.Invariant(
                $"{style.FontFamily}|{style.FontSize}px|{style.FontWeight}|{style.FontStyle}|{style.LineHeight}|{style.LetterSpacing}|{style.WordSpacing}|{style.WhiteSpace}|{style.TextTransform}|{style.Direction}"));
        }

        measurer.Calls[0].Runs[1].Style.Should().Be(new TextStyle
        {
            FontFamily = "Arial, sans-serif", FontSize = 14, FontWeight = "700", FontStyle = "italic", LineHeight = "21px",
            LetterSpacing = "1.4px", WordSpacing = "2px", WhiteSpace = "pre-wrap", TextTransform = "uppercase", Direction = "rtl",
        });
        page.Errors.Should().BeEmpty();
    }

    /// <summary>Equal text at one width is measured once for a read, however many boxes hold it or ask for it.</summary>
    [Test]
    public async Task OneReadMeasuresEqualTextOnce()
    {
        var measurer = new FixedTextMeasurer();
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { TextMeasurer = measurer });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<div style='display:flex'><b>Save</b><b>Save</b><b id=x>Save</b></div>");
        (await page.EvaluateAsync<double>("x.getBoundingClientRect().x")).Should().Be(80);
        measurer.Calls.Select(call => call.Available).Should().BeEquivalentTo([double.PositiveInfinity, 0d]);
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task AVeryLargeSizeIsClamped()
    {
        var measurer = new FixedTextMeasurer { Answer = () => new TextSize(double.MaxValue, double.MaxValue) };
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { TextMeasurer = measurer });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<span id=x>text</span>");
        (await page.EvaluateAsync<double>("x.getBoundingClientRect().width")).Should().Be(1 << 25);
        page.Errors.Should().BeEmpty();
    }

    /// <summary>A size that cannot be laid out ends the read, and the page answers the next one.</summary>
    [TestCase(-1, 20)]
    [TestCase(double.NaN, 20)]
    [TestCase(double.PositiveInfinity, 20)]
    [TestCase(40, -1)]
    [TestCase(40, double.NaN)]
    [TestCase(40, double.PositiveInfinity)]
    public async Task ASizeThatIsNegativeOrNotFiniteIsRefused(double width, double height)
    {
        var measurer = new FixedTextMeasurer { Answer = () => new TextSize(width, height) };
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { TextMeasurer = measurer });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<span id=x>text</span>");
        var read = () => page.EvaluateAsync<double>("x.getBoundingClientRect().width");
        await read.Should().ThrowAsync<InvalidOperationException>().WithMessage("The text measurer answered*");
        measurer.Answer = null;
        (await read()).Should().Be(32);
    }

    /// <summary>What a measurer throws reaches whoever reads the geometry, unwrapped, past a <c>catch</c> of the script.</summary>
    [Test]
    public async Task AnExceptionReachesAScriptAndAPageRead()
    {
        var measurer = new FixedTextMeasurer { Answer = () => throw new InvalidDataException("no font") };
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { TextMeasurer = measurer });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<span id=x>text</span>");

        var script = () => page.EvaluateAsync<string>("(() => { try { return '' + x.offsetWidth; } catch { return 'caught'; } })()");
        await script.Should().ThrowAsync<InvalidDataException>().WithMessage("no font");
        var box = () => page.BoundingBoxAsync("#x");
        await box.Should().ThrowAsync<InvalidDataException>().WithMessage("no font");

        measurer.Answer = null;
        (await script()).Should().Be("32");
        (await box())!.Value.Width.Should().Be(32);
    }

    /// <summary>
    /// The exceptions that any DOM member turns into script errors are errors here too: <c>ArgumentException</c> is a
    /// <c>TypeError</c> and <c>NotSupportedException</c> a <c>NotSupportedError</c>.
    /// </summary>
    [TestCase(true, "TypeError")]
    [TestCase(false, "NotSupportedError")]
    public async Task AnArgumentOrNotSupportedExceptionIsAScriptError(bool argument, string name)
    {
        var measurer = new FixedTextMeasurer { Answer = () => throw (argument ? new ArgumentException("no font") : new NotSupportedException("no font")) };
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { TextMeasurer = measurer });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<span id=x>text</span>");
        (await page.EvaluateAsync<string>("(() => { try { return '' + x.offsetWidth; } catch (e) { return e.name + ': ' + e.message.includes('no font'); } })()"))
            .Should().Be(name + ": true");
    }

    [Test]
    public async Task AnExceptionFailsTheProtocolCommandThatReads()
    {
        var measurer = new FixedTextMeasurer();
        await using var session = await PageSession.CreateAsync(options: new BrowserOptions { TextMeasurer = measurer });
        var attachment = await session.OpenPageAsync();
        await session.ResultAsync("Page.setDocumentContent", """{"frameId":"","html":"<span id=x>text</span>"}""", attachment);
        var node = await session.ResultAsync("Runtime.evaluate", """{"expression":"x"}""", attachment);
        var target = JsonSerializer.Serialize(new { objectId = node.GetProperty("result").GetProperty("objectId").GetString() });

        measurer.Answer = () => throw new InvalidDataException("no font");
        var error = await session.ErrorAsync("DOM.getBoxModel", target, attachment);
        error.GetProperty("message").GetString().Should().Contain("no font");

        measurer.Answer = null;
        (await session.ResultAsync("DOM.getBoxModel", target, attachment)).GetProperty("model").GetProperty("width").GetInt32().Should().Be(32);
    }

    [Test]
    public async Task AnExceptionWhileAnObserverMeasuresIsAnErrorOfThePage()
    {
        var measurer = new FixedTextMeasurer { Answer = () => throw new InvalidDataException("no font") };
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { TextMeasurer = measurer });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("""
            <span id=x>text</span>
            <script>window.widths = []; new ResizeObserver(e => widths.push(e[0].contentRect.width)).observe(x);</script>
            """);
        (await page.WaitForIdleAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
        page.Errors.Should().NotBeEmpty().And.OnlyContain(error => error.Message == "no font");

        measurer.Answer = null;
        await page.EvaluateAsync("x.textContent = 'text!'");
        (await page.WaitForIdleAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
        (await page.EvaluateAsync<string>("widths.join()")).Should().Be("40");
    }

    /// <summary>Widths without a measurer come from styles alone: the option is off by default.</summary>
    [Test]
    public void ThereIsNoMeasurerByDefault() => new BrowserOptions().TextMeasurer.Should().BeNull();
}
