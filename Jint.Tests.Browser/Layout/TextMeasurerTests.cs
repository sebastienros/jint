#nullable enable

using System.Text.Json;
using Jint.Browser;
using Jint.Browser.Layout;
using Jint.Browser.Runtime;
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

    /// <summary>A run of white space is left out at either end of its line only: between two words it is their space.</summary>
    [Test]
    public async Task WhiteSpaceAtTheEndsOfALineIsNoRun()
    {
        var measurer = new FixedTextMeasurer();
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { TextMeasurer = measurer });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<span id=x> <a>Home</a> <a>About</a> <br> <a>Help</a> <pre style='display:inline'> </pre></span>");
        (await page.EvaluateAsync<double>("x.offsetWidth")).Should().Be(80);
        measurer.Calls.Select(call => string.Join('|', call.Runs.Select(run => run.Text))).Should().Equal("Home| |About", "Help| | ");
        page.Errors.Should().BeEmpty();
    }

    /// <summary>Equal text at one width is measured once for a document, however many boxes and reads ask for it.</summary>
    [Test]
    public async Task ADocumentMeasuresEqualTextOnce()
    {
        var measurer = new FixedTextMeasurer();
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { TextMeasurer = measurer });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<div style='display:flex'><b>Save</b><b>Save</b><b id=x>Save</b></div>");
        (await page.EvaluateAsync<double>("x.getBoundingClientRect().x")).Should().Be(80);
        measurer.Calls.Select(call => call.Available).Should().BeEquivalentTo([double.PositiveInfinity, 0d]);

        measurer.Calls.Clear();
        (await page.EvaluateAsync<double>("x.getBoundingClientRect().x")).Should().Be(80);
        (await page.BoundingBoxAsync("#x"))!.Value.X.Should().Be(80);
        measurer.Calls.Should().BeEmpty();

        (await page.EvaluateAsync<double>("x.textContent = 'Undo it', x.offsetWidth")).Should().Be(70);
        measurer.Calls.Should().OnlyContain(call => call.Runs.Single().Text == "Undo it");
        page.Errors.Should().BeEmpty();
    }

    /// <summary>A document keeps a bounded number of answers, whatever its scripts make it measure.</summary>
    [Test]
    public async Task TheKeptAnswersAreBounded()
    {
        var measurer = new FixedTextMeasurer();
        // Some thousand measurements in one task, which takes a second alone and several beside the other tests.
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { TextMeasurer = measurer, MaxTaskDuration = TimeSpan.FromMinutes(1) });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<span id=x>text</span>");
        await page.EvaluateAsync($"for (let i = 0; i < {PageText.MaxEntries + 10}; i++) {{ x.firstChild.data = 't' + i; x.offsetWidth; }}");
        measurer.Calls.Should().HaveCount(PageText.MaxEntries + 10);
        (await page.RunOnLoopAsync(engine => PageRuntime.Find(engine)!.Layout.Text!.Count)).Should().Be(10);

        // A long text is asked for at two widths, so what is kept is full after every second one, and the fifth starts over.
        await page.EvaluateAsync($"for (let i = 0; i < 5; i++) {{ x.firstChild.data = i + 'a'.repeat({PageText.MaxCharacters / 5}); x.offsetWidth; }}");
        (await page.RunOnLoopAsync(engine => PageRuntime.Find(engine)!.Layout.Text!.Count)).Should().Be(2);
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// A call cannot be interrupted, so the budget of the task is checked right after it: no second paragraph is measured
    /// when the first has used the time.
    /// </summary>
    [Test]
    public async Task TheBudgetIsCheckedAroundEachCall()
    {
        var clock = new ManualClock();
        var measurer = new FixedTextMeasurer();
        var options = new BrowserOptions { TextMeasurer = measurer, MaxTaskDuration = TimeSpan.FromSeconds(1) };
        options.ConfigureEngine(engine => engine.UseTaskClock(clock));
        await using var browser = new global::Jint.Browser.Browser(options);
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<span id=x>One<br>Two</span>");
        var read = () => page.EvaluateAsync<double>("x.offsetWidth");
        measurer.Answer = () => { clock.Advance(TimeSpan.FromSeconds(2)); return new TextSize(10, 10); };
        await read.Should().ThrowAsync<TimeoutException>();
        measurer.Calls.Should().ContainSingle();
        measurer.Answer = null;
        (await read()).Should().Be(24);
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
        await read.Should().ThrowAsync<InvalidOperationException>().WithMessage("The text measurer *FixedTextMeasurer answered*");
        measurer.Answer = null;
        (await read()).Should().Be(32);
    }

    /// <summary>
    /// What a measurer throws reaches whoever reads the geometry as one kind of exception, past a <c>catch</c> of the
    /// script: not as the error that a DOM member makes of some exceptions, nor as the page's own time running out.
    /// </summary>
    [TestCase(typeof(InvalidDataException))]
    [TestCase(typeof(ArgumentException))]
    [TestCase(typeof(NotSupportedException))]
    [TestCase(typeof(TimeoutException))]
    [TestCase(typeof(OperationCanceledException))]
    public async Task AnExceptionReachesAScriptAndAPageRead(Type type)
    {
        var failure = (Exception) Activator.CreateInstance(type, "no font")!;
        var measurer = new FixedTextMeasurer { Answer = () => throw failure };
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { TextMeasurer = measurer });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<span id=x>text</span>");

        var script = () => page.EvaluateAsync<string>("(() => { try { return '' + x.offsetWidth; } catch { return 'caught'; } })()");
        var click = () => page.ClickAsync("#x");
        foreach (var read in new Func<Task>[] { script, click })
        {
            (await read.Should().ThrowAsync<InvalidOperationException>()).WithMessage(Failure)
                .Which.InnerException.Should().BeSameAs(failure);
        }

        measurer.Answer = null;
        (await script()).Should().Be("32");
        (await click()).Should().BeTrue();
        page.Errors.Should().BeEmpty();
    }

    /// <summary>In a task of the page the failure is an error of the page, which goes on.</summary>
    [TestCase("read()")]
    [TestCase("setTimeout(read)")]
    [TestCase("x.addEventListener('ping', read); x.dispatchEvent(new Event('ping'))")]
    public async Task AnExceptionInATaskOfThePageIsAnErrorOfThePage(string script)
    {
        var measurer = new FixedTextMeasurer { Answer = () => throw new InvalidDataException("no font") };
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { TextMeasurer = measurer });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync($$"""
            <span id=x>text</span>
            <script>window.read = () => { try { x.offsetWidth; } catch { window.caught = true; } window.after = true; };</script>
            <script>{{script}}</script>
            <script>window.next = true;</script>
            """);
        (await page.WaitForIdleAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
        page.Errors.Should().ContainSingle().Which.Message.Should().Match(Failure);
        (await page.EvaluateAsync<string>("[window.caught, window.after, window.next].join()")).Should().Be(",,true");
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
        error.GetProperty("message").GetString().Should().Match(Failure);
        error.GetProperty("code").GetInt32().Should().Be(-32000);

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
        page.Errors.Should().NotBeEmpty().And.OnlyContain(error => error.Message.EndsWith("no font"));

        measurer.Answer = null;
        await page.EvaluateAsync("x.textContent = 'text!'");
        (await page.WaitForIdleAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
        (await page.EvaluateAsync<string>("widths.join()")).Should().Be("40");
    }

    /// <summary>A failure in the callback of an observer loses that delivery and no later one.</summary>
    [Test]
    public async Task AnExceptionInAnObserverCallbackLosesThatDelivery()
    {
        var measurer = new FixedTextMeasurer { Answer = () => throw new InvalidDataException("no font") };
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { TextMeasurer = measurer });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("""
            <div style='display:flex'><div id=box style='flex:0 0 10px'></div></div><span id=x>text</span>
            <script>window.seen = []; new ResizeObserver(e => seen.push(e[0].contentRect.width + ':' + x.offsetWidth)).observe(box);</script>
            """);
        (await page.WaitForIdleAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
        page.Errors.Should().ContainSingle().Which.Message.Should().Match(Failure);

        measurer.Answer = null;
        await page.EvaluateAsync("box.style.flexBasis = '20px'");
        (await page.WaitForIdleAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
        (await page.EvaluateAsync<string>("seen.join()")).Should().Be("20:32");
        page.Errors.Should().ContainSingle();
    }

    /// <summary>
    /// A measurer that waits for its own page would wait for ever, so the call fails, and the page goes on after it. The wait
    /// of ten seconds ends the test when a call is not refused.
    /// </summary>
    [TestCase("evaluate")]
    [TestCase("wait")]
    [TestCase("navigate")]
    [TestCase("reload")]
    [TestCase("content")]
    [TestCase("close")]
    [TestCase("close context")]
    [TestCase("close browser")]
    public async Task ACallIntoThePageFails(string member)
    {
        var measurer = new FixedTextMeasurer();
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { TextMeasurer = measurer });
        var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        Func<Task> call = member switch
        {
            "evaluate" => () => page.EvaluateAsync("1"),
            "wait" => () => page.WaitForAsync("true", TimeSpan.FromSeconds(10)),
            "navigate" => () => page.NavigateAsync("about:blank"),
            "reload" => () => page.ReloadAsync(),
            "content" => () => page.SetContentAsync("other"),
            "close" => page.CloseAsync,
            "close context" => context.CloseAsync,
            _ => browser.CloseAsync,
        };
        measurer.Answer = () =>
        {
            call().WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
            return new TextSize(1, 1);
        };

        // The script measures while the navigation that loads it is under way, and the read below while none is.
        await page.SetContentAsync("<span id=x>text</span><script>x.offsetWidth</script>");
        page.Errors.Should().ContainSingle().Which.Message.Should().Match(CalledBack);
        var read = () => page.EvaluateAsync<double>("x.offsetWidth");
        (await read.Should().ThrowAsync<InvalidOperationException>()).WithMessage(CalledBack)
            .Which.InnerException.Should().BeOfType<InvalidOperationException>();

        measurer.Answer = null;
        (await read()).Should().Be(32);
        await browser.CloseAsync();
        await read.Should().ThrowAsync<ObjectDisposedException>();
    }

    /// <summary>Another page has a thread of its own, so a measurer can ask it.</summary>
    [Test]
    public async Task AMeasurerCanCallAnotherPage()
    {
        var measurer = new FixedTextMeasurer();
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { TextMeasurer = measurer });
        var page = await browser.NewPageAsync();
        var other = await browser.NewPageAsync();
        await page.SetContentAsync("<span id=x>text</span>");
        measurer.Answer = () => new TextSize(other.EvaluateAsync<double>("6 * 7").WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult(), 1);
        (await page.EvaluateAsync<double>("x.offsetWidth")).Should().Be(42);
        page.Errors.Should().BeEmpty();
    }

    /// <summary>The option is off by default, and a page without a measurer has nothing that would call one.</summary>
    [Test]
    public async Task ThereIsNoMeasurerByDefault()
    {
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions());
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<span id=x>text</span>");
        await page.EvaluateAsync("x.offsetWidth");
        (await page.RunOnLoopAsync(engine => PageRuntime.Find(engine)!.Layout.Text is null)).Should().BeTrue();
    }

    private const string Failure = "The text measurer *FixedTextMeasurer failed: no font";

    private const string CalledBack = "The text measurer *FixedTextMeasurer failed: A text measurer cannot call the page it measures for*";
}
