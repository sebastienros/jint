namespace Jint.Tests.Browser.Events;

using System.Diagnostics;
using Jint.Browser;
using Jint.Tests.Browser.Navigation;
using Browser = global::Jint.Browser.Browser;

/// <summary>
/// The microtask checkpoint a callback returns to, on a page —
/// https://html.spec.whatwg.org/multipage/webappapis.html#clean-up-after-running-script.
/// </summary>
/// <remarks>
/// A page is where the distinction is visible from both sides at once. A click a protocol client drives
/// arrives from the page loop with nothing on the JavaScript execution context stack, so a promise reaction
/// the first listener queued runs before the second listener starts; <c>el.click()</c> from a script has
/// that script on the stack, so it does not. <c>Jint.Tests.Runtime.WebApi.ListenerMicrotaskCheckpointTests</c>
/// is the engine-level statement of the same rule.
/// </remarks>
public sealed class ListenerMicrotaskCheckpointTests
{
    private const string TwoListeners = """
        <!doctype html>
        <button id="go">go</button>
        <script>
          window.log = [];
          const go = document.getElementById('go');
          go.addEventListener('click', () => {
            log.push('first');
            Promise.resolve().then(() => log.push('microtask'));
          });
          go.addEventListener('click', () => log.push('second'));
        </script>
        """;

    [Test]
    public async Task AClickTheClientDrivesCheckpointsBetweenTwoListeners()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(TwoListeners);

        (await page.ClickAsync("#go")).Should().BeTrue();

        (await page.EvaluateAsync<string>("log.join('|')")).Should().Be("first|microtask|second");
    }

    [Test]
    public async Task AClickAScriptMakesIsNotCheckpointed()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(TwoListeners);

        await page.EvaluateAsync("document.getElementById('go').click()");

        // The script that called click() was on the stack, so both listeners ran before the reaction.
        (await page.EvaluateAsync<string>("log.join('|')")).Should().Be("first|second|microtask");
    }

    /// <summary>
    /// The <c>load</c> event the parse ends with is fired from the page loop, so it is checkpointed too.
    /// </summary>
    [Test]
    public async Task TheLoadEventTheParseFiresIsCheckpointed()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync("""
            <!doctype html>
            <script>
              window.log = [];
              window.addEventListener('load', () => {
                log.push('first');
                Promise.resolve().then(() => log.push('microtask'));
              });
              window.addEventListener('load', () => log.push('second'));
            </script>
            """);

        (await page.WaitForIdleAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();

        (await page.EvaluateAsync<string>("log.join('|')")).Should().Be("first|microtask|second");
    }

    /// <summary>A callback that a promise was waiting for, and that an exception of the host ends which script cannot catch.</summary>
    private const string Interrupted = """
        var interrupted = () => {
            let settle;
            new Promise(resolve => { settle = resolve; }).catch(() => record('reaction'));
            settle({ get then() { stop(); } });
        };

        """;

    private static void SetFunctions(Engine engine, Action<string> record)
    {
        engine.SetValue("record", record);
        engine.SetValue("stop", new Action(() => throw new InvalidOperationException("of the host")));
    }

    /// <summary>The exception ends the task of the callback, and the client has it before script hears of it.</summary>
    [TestCase("requestAnimationFrame(interrupted);")]
    [TestCase("new ResizeObserver(interrupted).observe(document.body);")]
    [TestCase("document.body.animate([], 1).onfinish = interrupted;")]
    [TestCase("navigation.onnavigate = interrupted; setTimeout(HTMLElement.prototype.click.bind(document.querySelector('a')));")]
    public async Task TheClientHearsOfAnInterruptedCallbackBeforeTheScript(string script)
    {
        var log = new List<string>();
        await using var fixture = await LoopbackPage.CreateAsync(
            server => server.MapHtml("/", "<a href='#there'>go</a>"),
            configureBrowser: browser => browser.ConfigureEngine(options => options.Configure(engine => SetFunctions(engine, log.Add))));
        await fixture.Page.NavigateAsync(fixture.Url("/"));

        await fixture.Page.RunOnLoopAsync(engine =>
        {
            Assert.Throws<InvalidOperationException>(() =>
            {
                engine.Execute(Interrupted + script);
                for (var start = Stopwatch.StartNew(); start.Elapsed < TimeSpan.FromSeconds(10); Thread.Sleep(1))
                {
                    engine.Tasks.ProcessTasks();
                }
            });
            log.Add("exception");
            engine.Execute("0");
            return true;
        });

        log.Should().Equal("exception", "reaction");
    }

    /// <summary>The page looks for changed cookies only between two requests, so here the exception is one of its errors.</summary>
    [Test]
    public async Task ThePageHearsOfAnInterruptedCookieEventBeforeTheScript()
    {
        var log = new List<string>();
        Page? page = null;
        await using var fixture = await LoopbackPage.CreateAsync(
            server => server.MapHtml("/", "<p>text</p>"),
            configureBrowser: browser => browser.ConfigureEngine(options => options.Configure(
                engine => SetFunctions(engine, entry => log.Add($"{entry} after {page!.Errors.Count} errors")))));
        page = fixture.Page;
        await page.NavigateAsync(fixture.Url("/"));

        await page.EvaluateAsync(Interrupted + "cookieStore.onchange = interrupted; document.cookie = 'a=b';");
        (await page.WaitForIdleAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
        await page.EvaluateAsync("0");

        log.Should().Equal("reaction after 1 errors");
    }

    /// <summary>The same for an animation in an engine without a page, whose events are tasks of the engine.</summary>
    [Test]
    public void TheHostHearsOfAnInterruptedAnimationEventBeforeTheScript()
    {
        using var fixture = DomTestFixture.Create("<p>text</p>");
        var log = new List<string>();
        SetFunctions(fixture.Engine, log.Add);

        Assert.Throws<InvalidOperationException>(() =>
        {
            fixture.Execute(Interrupted + """
                const animation = document.querySelector('p').animate([], 10);
                animation.onfinish = interrupted;
                animation.finish();
                """);
            fixture.Engine.Tasks.ProcessTasks();
        });
        log.Add("exception");
        fixture.Execute("0");

        log.Should().Equal("exception", "reaction");
    }

    /// <summary>
    /// HTML's <i>run the animation frame callbacks</i> invokes each callback the way it invokes a listener, so
    /// the whole batch being one job does not make the frame one uninterrupted turn of script.
    /// </summary>
    [Test]
    public async Task EachAnimationFrameCallbackReturnsToACheckpoint()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync("""
            <!doctype html>
            <script>
              window.log = [];
              requestAnimationFrame(() => {
                log.push('first');
                Promise.resolve().then(() => log.push('microtask'));
              });
              requestAnimationFrame(() => log.push('second'));
            </script>
            """);

        (await page.WaitForIdleAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();

        (await page.EvaluateAsync<string>("log.join('|')")).Should().Be("first|microtask|second");
    }
}
