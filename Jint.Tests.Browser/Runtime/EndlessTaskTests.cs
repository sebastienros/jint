#nullable enable
using Jint.Browser;
using Jint.Browser.Runtime;
using Jint.Runtime;
using Jint.Tests.Browser.Navigation;

namespace Jint.Tests.Browser.Runtime;

/// <summary>
/// A page whose tasks queue the next one for ever. Each task is short and has a budget of its own, so the tasks that run at the
/// end of a host's call share one <see cref="BrowserOptions.MaxTaskDuration"/>, and the loop of the page runs the rest.
/// </summary>
public sealed class EndlessTaskTests
{
    private const string HashChange = "window.n = 0; onhashchange = () => { location.hash = 'd' + ++n; }; location.hash = 'd';";

    private static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan Ceiling = TimeSpan.FromSeconds(10);

    private static Task<LoopbackPage> LoadedAsync(Action<BrowserOptions>? configure = null)
        => LoadedAsync(Limit, configure);

    private static async Task<LoopbackPage> LoadedAsync(TimeSpan limit, Action<BrowserOptions>? configure = null)
    {
        var fixture = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/", "<title>endless</title>")
            .Map("/endless.js", _ => LoopbackResponse.Script(HashChange)), configureBrowser: options =>
        {
            options.MaxTaskDuration = limit;
            // The budget of a single task stands still. Otherwise a machine that is busy for the length of the limit ends a task,
            // and with it the call. What the tasks share runs in real time all the same.
            options.ConfigureEngine(o => o.UseTaskClock(new FrozenClock()));
            configure?.Invoke(options);
        });
        await fixture.Page.NavigateAsync(fixture.Url("/"));
        return fixture;
    }

    /// <summary>What the other tests rely on: here a task can be slower than the limit.</summary>
    [Test]
    public async Task ASlowTaskEndsNoCallOfTheseTests()
    {
        await using var fixture = await LoadedAsync();
        var slow = "const end = performance.now() + " + Limit.TotalMilliseconds * 2 + "; while (performance.now() < end); 7";

        (await fixture.Page.EvaluateAsync<int>(slow).WaitAsync(Ceiling)).Should().Be(7);
    }

    [TestCase(HashChange, TestName = "ACallReturnsWhileTheTasksGoOn(hashchange)")]
    [TestCase("window.n = 0; onmessage = () => { n++; postMessage(0, '*'); }; postMessage(0, '*');",
        TestName = "ACallReturnsWhileTheTasksGoOn(postMessage)")]
    [TestCase("window.n = 0; const { port1, port2 } = new MessageChannel(); port1.onmessage = () => { n++; port2.postMessage(0); }; port2.postMessage(0);",
        TestName = "ACallReturnsWhileTheTasksGoOn(MessageChannel)")]
    [TestCase("window.n = 0; history.pushState(1, ''); onpopstate = () => { history.go(n++ % 2 ? -1 : 1); }; history.back();",
        TestName = "ACallReturnsWhileTheTasksGoOn(popstate)")]
    [TestCase("window.n = 0; (function f() { n++; setTimeout(f, 0); const end = performance.now() + 8; while (performance.now() < end); })();",
        TestName = "ACallReturnsWhileTheTasksGoOn(setTimeout)")]
    public async Task ACallReturnsWhileTheTasksGoOn(string chain)
    {
        await using var fixture = await LoadedAsync();
        var page = fixture.Page;

        (await page.EvaluateAsync<int>(chain + " 7").WaitAsync(Ceiling)).Should().Be(7);

        // No request here: the loop has to be awake by itself.
        LetTheLoopTurn();
        var first = await page.EvaluateAsync<int>("n").WaitAsync(Ceiling);
        LetTheLoopTurn();
        var second = await page.EvaluateAsync<int>("n").WaitAsync(Ceiling);
        second.Should().BeGreaterThan(first);
        page.Errors.Should().BeEmpty();

        await page.CloseAsync().WaitAsync(Ceiling);

        void LetTheLoopTurn()
        {
            var turns = page.LoopTurns;
            SpinWait.SpinUntil(() => page.LoopTurns > turns + 5, Ceiling).Should().BeTrue();
        }
    }

    // Engine.Invoke is not here: it runs no task at its end.
    [TestCase("evaluate")]
    [TestCase("execute")]
    [TestCase("import")]
    public async Task EveryEntryOfTheEngineEnds(string entry)
    {
        await using var fixture = await LoadedAsync();

        (await fixture.Page.RunOnLoopAsync(engine =>
        {
            switch (entry)
            {
                case "evaluate":
                    engine.Evaluate(HashChange);
                    break;
                case "execute":
                    engine.Execute(HashChange);
                    break;
                default:
                    engine.Modules.Import("/endless.js");
                    break;
            }

            // A second entry of the same turn gets what the first one left, which is nothing but its first task.
            return ((IEventLoopTaskBudget) PageRuntime.Find(engine)!.Budget).DrainAllowance;
        }).WaitAsync(Ceiling)).Should().BeLessThanOrEqualTo(TimeSpan.Zero);
    }

    [Test]
    public async Task AClockThatStandsStillDoesNotKeepTheCall()
    {
        await using var fixture = await LoadedAsync(options => options.ConfigureEngine(o => o.WebApi.Timers.TimeProvider = new FrozenClock()));

        (await fixture.Page.EvaluateAsync<int>(HashChange + " 7").WaitAsync(Ceiling)).Should().Be(7);
    }

    [TestCase(0)]
    [TestCase(-1)]
    public async Task WithoutALimitTheTasksGetTheDefault(int milliseconds)
    {
        await using var fixture = await LoadedAsync(TimeSpan.FromMilliseconds(milliseconds));

        (await fixture.Page.RunOnLoopAsync(engine => ((IEventLoopTaskBudget) PageRuntime.Find(engine)!.Budget).DrainAllowance))
            .Should().Be(new BrowserOptions().MaxTaskDuration);
    }

    [Test]
    public async Task AChainThatEndsIsCompleteWhenTheCallReturns()
    {
        await using var fixture = await LoadedAsync(new BrowserOptions().MaxTaskDuration);

        await fixture.Page.EvaluateAsync("window.n = 0; onhashchange = () => { if (++n < 50) location.hash = 'd' + n; }; location.hash = 'd';");

        fixture.Page.Url.Should().EndWith("#d49");
    }

    private sealed class FrozenClock : TimeProvider
    {
        public override long GetTimestamp() => 1;
    }
}
