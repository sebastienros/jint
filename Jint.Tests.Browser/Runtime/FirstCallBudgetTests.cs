#nullable enable
using System.Diagnostics;
using Jint.Browser;
using Jint.Browser.Runtime;
using Jint.Runtime;
using Jint.Tests.Browser.Navigation;

namespace Jint.Tests.Browser.Runtime;

/// <summary>
/// A new page has no engine until a call needs one. The call that makes it has the limits of every later one.
/// </summary>
public sealed class FirstCallBudgetTests
{
    private const string Document = "<title>first</title><script>addEventListener('load', () => { exhaust(); window.escaped = true; })</script>";

    private static readonly TimeSpan Ceiling = TimeSpan.FromSeconds(30);

    [Test, Combinatorial]
    public async Task TheFirstCallHasTheLimits(
        [Values("navigate", "content", "evaluate", "loop", "init script")] string call,
        [Values("time", "memory")] string limit)
    {
        // No ConfigureEngine: it makes the engine with the page.
        await using var fixture = await LoopbackPage.CreateAsync(server => server.MapHtml("/", Document), configureBrowser: options =>
        {
            if (limit == "time") options.MaxTaskDuration = TimeSpan.FromSeconds(1);
            else options.MemoryLimit = 32_000_000;
        });
        var page = fixture.Page;
        page.Observe(new ExhaustObserver(limit));

        var failure = await Caught.ExceptionAsync(() => (call switch
        {
            "navigate" => page.NavigateAsync(fixture.Url("/")),
            "content" => page.SetContentAsync(Document),
            "evaluate" => page.EvaluateAsync("exhaust(); window.escaped = true"),
            "loop" => page.RunOnLoopAsync(engine => engine.Execute("exhaust(); window.escaped = true")),
            _ => InitScriptAsync(),
        }).WaitAsync(Ceiling));

        if (call == "init script" || limit == "time" && call is "navigate" or "content")
        {
            // The time limit ends the listener of load and not the load. The init script ran in the first about:blank, which is
            // not what the call is about.
            failure.Should().BeNull();
            page.Errors.Should().ContainSingle().Which.Kind.Should().Be(PageErrorKind.BudgetExceeded);
        }
        else
        {
            failure.Should().BeOfType(limit == "time" ? typeof(TimeoutException) : typeof(MemoryLimitExceededException));
        }

        (await page.EvaluateAsync<int>("history.length")).Should().Be(1);
        (await page.EvaluateAsync<bool>("window.escaped === undefined")).Should().BeTrue();

        async Task InitScriptAsync()
        {
            await page.AddInitScriptAsync("addEventListener('load', () => { exhaust(); window.escaped = true; })");
            await page.EvaluateAsync("1");
        }
    }

    /// <summary>Gives the page a function <c>exhaust()</c> that uses more than the limit, and returns when nothing stops it.</summary>
    private sealed class ExhaustObserver(string limit) : IPageObserver
    {
        public void DocumentCreated(PageRuntime runtime, string loaderId) => runtime.Engine.SetValue("exhaust", () =>
        {
            if (limit == "memory") GC.KeepAlive(new byte[64_000_000]);
            var started = Stopwatch.GetTimestamp();
            do
            {
                Thread.Sleep(10);
                runtime.Engine.Constraints.Check();
            }
            while (limit == "time" && Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(4));
        });
    }
}
