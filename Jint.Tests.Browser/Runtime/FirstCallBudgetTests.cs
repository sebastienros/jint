#nullable enable
using Jint.Browser;
using Jint.Browser.Runtime;
using Jint.Constraints;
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
        [Values("navigate", "commit", "content", "evaluate", "loop", "init script")] string call,
        [Values("time", "memory")] string limit,
        [Values] bool untrusted)
    {
        // No ConfigureEngine, and so no clock of the test: it makes the engine with the page. exhaust() ends the time of the turn.
        await using var fixture = await LoopbackPage.CreateAsync(server => server.MapHtml("/", Document), configureBrowser: options =>
        {
            if (limit == "time") options.MaxTaskDuration = Ceiling;
            else options.MemoryLimit = 32_000_000;
            if (!untrusted) return;

            // The server of the test is on the private network.
            options.BlockPrivateNetwork = false;
            options.ForUntrustedContent();
        });
        var page = fixture.Page;
        page.Observe(new ExhaustObserver(limit));

        var failure = await Caught.ExceptionAsync(() => (call switch
        {
            "navigate" => page.NavigateAsync(fixture.Url("/")),
            "commit" => page.NavigateAsync(fixture.Url("/"), new NavigationOptions { WaitUntil = WaitUntilState.Commit }),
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
        else if (call == "commit")
        {
            // The load goes on after the call, so its end is an error of the page. The call has it when both come at once.
            if (failure is null) SpinWait.SpinUntil(() => page.Errors.Count != 0, Ceiling).Should().BeTrue();
            else failure.Should().BeOfType<MemoryLimitExceededException>();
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

    // The time is real here: the document of a popup loads before the test can reach its page. A slow start must not use up
    // the limit, and the listener has to.
    [TestCase("time", "for (const start = performance.now(); performance.now() - start < 10000;) { }")]
    [TestCase("memory", "const all = []; for (let i = 0; i < 2000000; i++) all.push({ i });")]
    public async Task TheFirstDocumentOfAPopupHasTheLimits(string limit, string exhaust)
    {
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/", "<title>opener</title>")
            .MapHtml("/popup", "<title>popup</title><script>addEventListener('load', () => { " + exhaust + " window.escaped = true; })</script>"),
            configureBrowser: options =>
            {
                if (limit == "time") options.MaxTaskDuration = TimeSpan.FromSeconds(3);
                else options.MemoryLimit = 32_000_000;
            });
        await fixture.Page.NavigateAsync(fixture.Url("/"));
        var opened = new TaskCompletionSource<Page>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Page.Popup += (_, page) => opened.TrySetResult(page);

        await fixture.Page.EvaluateAsync("void open('/popup')");
        var popup = await opened.Task.WaitAsync(Ceiling);

        // The document has its URL before its load ends, and the call waits behind that load.
        SpinWait.SpinUntil(() => popup.Url == fixture.Url("/popup"), Ceiling).Should().BeTrue();
        (await popup.EvaluateAsync<bool>("window.escaped === undefined").WaitAsync(Ceiling)).Should().BeTrue();
        SpinWait.SpinUntil(() => popup.Errors.Count != 0, Ceiling).Should().BeTrue("nobody else hears of the limit");
        var error = popup.Errors.Should().ContainSingle().Subject;

        // The memory limit fails the load, and then there is no document, as in any page.
        if (limit == "memory") error.Message.Should().Contain("is limited to");
        else (await popup.TitleAsync()).Should().Be("popup");
    }

    /// <summary>Gives the page a function <c>exhaust()</c> that uses more than the limit, and returns when nothing stops it.</summary>
    private sealed class ExhaustObserver(string limit) : IPageObserver
    {
        public void DocumentCreated(PageRuntime runtime, string loaderId) => runtime.Engine.SetValue("exhaust", () =>
        {
            if (limit == "memory") GC.KeepAlive(new byte[64_000_000]);
            // Outside of a turn nothing limits the time, and starting it here would hide that.
            else if (runtime.Budget.Turn != 0)
            {
                runtime.Engine.Constraints.Find<OperationDeadlineConstraint>()!.Begin(TimeSpan.FromTicks(1));
                Thread.Sleep(1);
            }
            runtime.Engine.Constraints.Check();
        });
    }
}
