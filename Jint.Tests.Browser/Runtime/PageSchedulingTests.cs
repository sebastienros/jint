using Jint.Browser;

namespace Jint.Tests.Browser.Runtime;

// The test namespace sits under Jint.Tests.Browser, so the bare name Browser binds to that namespace rather
// than to the type. The alias belongs inside the namespace declaration, where it wins that lookup.
using Browser = global::Jint.Browser.Browser;

/// <summary>
/// The page loop as a host loop: timers and animation frames run because the page's thread pumps the engine,
/// and what a callback got wrong is recorded rather than fatal.
/// </summary>
public sealed class PageSchedulingTests
{
    [Test]
    public async Task ATimerFiresWhenThePageIsPumped()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync("<script>window.fired = false; setTimeout(() => { window.fired = true }, 5)</script>");

        (await page.WaitForIdleAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
        (await page.EvaluateAsync<bool>("window.fired")).Should().BeTrue();
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/timers-and-user-prompts.html#timer-initialisation-steps: <c>this</c> is the
    /// window whose timer it is, also for a function that was made in another one.
    /// </summary>
    [TestCase("")]
    [TestCase("'use strict';")]
    public async Task ATimerCallsItsCallbackWithItsWindowAsThis(string directive)
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<iframe></iframe>");

        await page.EvaluateAsync($$"""
            window.log = [];
            const body = "{{directive}} top.log.push(name + ':' + (this === top ? 'page' : this === top.frames[0] ? 'frame' : String(this)))";
            const ofPage = new Function('name', body), ofFrame = new frames[0].Function('name', body);
            setTimeout(ofPage, 0, 'page in page');
            setTimeout(ofFrame, 0, 'frame in page');
            frames[0].setTimeout(ofPage, 0, 'page in frame');
            frames[0].setTimeout(ofFrame, 0, 'frame in frame');
            const id = setInterval(function (name) { {{directive}} clearInterval(id); ofPage.call(this, name); }, 0, 'interval');
            """);
        await page.WaitForIdleAsync(TimeSpan.FromSeconds(10));

        (await page.EvaluateAsync<string>("log.join('|')")).Should().Be(
            "page in page:page|frame in page:page|page in frame:frame|frame in frame:frame|interval:page");
    }

    [Test]
    public async Task AnAnimationFrameFiresWithATimestamp()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync(
            """
            <script>
              window.stamp = null;
              window.handle = requestAnimationFrame(t => { window.stamp = t });
            </script>
            """);

        (await page.EvaluateAsync<double>("window.handle")).Should().BeGreaterThan(0);
        (await page.WaitForIdleAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();

        (await page.EvaluateAsync<string>("typeof window.stamp")).Should().Be("number");
        (await page.EvaluateAsync<double>("window.stamp")).Should().BeGreaterThanOrEqualTo(0);
    }

    [Test]
    public async Task ACancelledAnimationFrameDoesNotFire()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync(
            """
            <script>
              window.hits = 0;
              const kept = requestAnimationFrame(() => { window.hits++ });
              const dropped = requestAnimationFrame(() => { window.hits += 10 });
              cancelAnimationFrame(dropped);
            </script>
            """);

        (await page.WaitForIdleAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
        (await page.EvaluateAsync<int>("window.hits")).Should().Be(1);
    }

    [Test]
    public async Task AFrameRunsNoSoonerThanTheHostsFrameInterval()
    {
        await using var browser = new Browser(new BrowserOptions { AnimationFrameInterval = TimeSpan.FromMilliseconds(80) });
        var page = await browser.NewPageAsync();

        await page.SetContentAsync(
            """
            <script>
              window.waited = null;
              const requested = performance.now();
              requestAnimationFrame(() => { window.waited = performance.now() - requested });
            </script>
            """);

        (await page.WaitForIdleAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
        // A timer never fires early; the slack is the clock's millisecond rounding.
        (await page.EvaluateAsync<double>("window.waited")).Should().BeGreaterThanOrEqualTo(78);
    }

    [Test]
    public async Task AZeroFrameIntervalRunsTheFrameAheadOfALaterTimer()
    {
        await using var browser = new Browser(new BrowserOptions { AnimationFrameInterval = TimeSpan.Zero });
        var page = await browser.NewPageAsync();

        await page.SetContentAsync(
            """
            <script>
              window.order = [];
              setTimeout(() => window.order.push('timeout'), 10);
              requestAnimationFrame(() => window.order.push('frame'));
            </script>
            """);

        (await page.WaitForIdleAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
        (await page.EvaluateAsync<string>("window.order.join()")).Should().Be("frame,timeout");
    }

    [Test]
    public void TheFrameIntervalIsSixteenMillisecondsAndNeverNegative()
    {
        var options = new BrowserOptions();
        options.AnimationFrameInterval.Should().Be(TimeSpan.FromMilliseconds(16));
        Caught.Exception(() => options.AnimationFrameInterval = TimeSpan.FromMilliseconds(-1))
            .Should().BeOfType<ArgumentOutOfRangeException>();
    }

    [Test]
    public async Task AFrameCancelledFromInsideTheFrameDoesNotRun()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync(
            """
            <script>
              window.ran = [];
              let second;
              requestAnimationFrame(() => { window.ran.push('first'); cancelAnimationFrame(second) });
              second = requestAnimationFrame(() => window.ran.push('second'));
            </script>
            """);

        (await page.WaitForIdleAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();

        // The two were requested for the same frame, and the first cancels the second while that frame is
        // running: the specification skips a cancelled id even then.
        (await page.EvaluateAsync<string>("window.ran.join(',')")).Should().Be("first");
    }

    [Test]
    public async Task AnUncaughtErrorInATimerIsRecordedAndThePageSurvives()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync(
            "<script>setTimeout(() => { throw new Error('boom') }, 1); setTimeout(() => { window.after = 'ran' }, 2)</script>");

        (await page.WaitForIdleAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();

        page.Errors.Should().ContainSingle();
        page.Errors[0].Kind.Should().Be(PageErrorKind.UncaughtCallbackError);
        page.Errors[0].Message.Should().Be("Error: boom");
        page.Errors[0].Source.Should().Be("Timer");

        (await page.EvaluateAsync<string>("window.after")).Should().Be("ran");
        (await page.EvaluateAsync<int>("1 + 1")).Should().Be(2);
    }

    [Test]
    public async Task AnErrorInAnInlineScriptEndsTheScriptAndNotTheParse()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync(
            "<script>throw new Error('early')</script><p id='after'>parsed</p><script>window.later = 'ran'</script>");

        page.Errors.Should().ContainSingle();
        page.Errors[0].Kind.Should().Be(PageErrorKind.ScriptError);
        page.Errors[0].Message.Should().Be("Error: early");

        (await page.EvaluateAsync<string>("document.getElementById('after').textContent")).Should().Be("parsed");
        (await page.EvaluateAsync<string>("window.later")).Should().Be("ran");
    }

    [Test]
    public async Task AnUnhandledRejectionIsRecorded()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync("<script>Promise.reject(new Error('nobody caught this'))</script>");

        (await page.WaitForIdleAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();

        page.Errors.Should().ContainSingle();
        page.Errors[0].Kind.Should().Be(PageErrorKind.UnhandledPromiseRejection);
        page.Errors[0].Message.Should().Be("Error: nobody caught this");
    }

    [Test]
    public async Task ConsoleOutputReachesThePage()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync("<script>console.log('hello', 42); console.warn('careful')</script>");

        page.ConsoleMessages.Should().Equal("hello 42", "careful");
    }

    [Test]
    public async Task APageWithNothingToDoGoesIdle()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();

        (await page.WaitForIdleAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
    }

    [Test]
    public async Task APageWithARepeatingTimerNeverGoesIdle()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync("<script>window.ticks = 0; setInterval(() => { window.ticks++ }, 1)</script>");

        (await page.WaitForIdleAsync(TimeSpan.FromMilliseconds(200))).Should().BeFalse();
        (await page.EvaluateAsync<int>("window.ticks")).Should().BeGreaterThan(0);
    }

    /// <summary>
    /// <c>Page.LoopTurns</c> counts the loop's own turns and nothing else: a request the page is given costs
    /// it one, and a page nobody is asking anything of costs it none.
    /// </summary>
    /// <remarks>
    /// The long park is what makes the second half assertable at all. A page's loop wakes every
    /// <c>BrowserOptions.PumpIdle</c> to drain whatever came due, so a default page turns twenty times a
    /// second with nothing to do; this one is given a park it will not wake from on its own, and what the
    /// counter reports over a quiet window is then exactly what was posted to it.
    /// </remarks>
    [Test]
    public async Task TheLoopTurnCountRisesWhenTheLoopTurnsAndNotOtherwise()
    {
        await using var browser = new Browser(new BrowserOptions { PumpIdle = TimeSpan.FromMinutes(5) });
        var page = await browser.NewPageAsync();

        // Whatever opening the page cost the loop, spent before anything is measured: this request is a
        // turn, the drain behind it is another, and then the loop parks.
        await page.EvaluateAsync("1");
        await Task.Delay(TimeSpan.FromMilliseconds(250));

        var parked = page.LoopTurns;
        parked.Should().BeGreaterThan(0, "opening a page and evaluating in it are turns");

        await Task.Delay(TimeSpan.FromMilliseconds(250));
        page.LoopTurns.Should().Be(parked, "a parked loop turns for nobody");

        await page.EvaluateAsync("1");
        page.LoopTurns.Should().BeGreaterThan(parked, "a mailbox request is a turn");
    }

    [Test]
    public async Task TheRecordingsAreBounded()
    {
        var options = new BrowserOptions { MaxRecordedEvents = 3 };
        await using var browser = new Browser(options);
        var page = await browser.NewPageAsync();

        await page.SetContentAsync("<script>for (let i = 0; i < 10; i++) console.log('line ' + i)</script>");

        page.ConsoleMessages.Should().Equal("line 7", "line 8", "line 9");
    }
}
