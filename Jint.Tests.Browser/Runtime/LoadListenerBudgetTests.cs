using Jint.Browser;
using Jint.Browser.Runtime;
using Jint.Runtime;
using Jint.Tests.Browser.Navigation;

namespace Jint.Tests.Browser.Runtime;

/// <summary>
/// A listener at the end of a load that reaches a limit. The time limit ends that event, and the document still loads. The memory
/// limit drops the queued work of the engine, so it ends the load too.
/// </summary>
public sealed class LoadListenerBudgetTests
{
    [TestCase("document.addEventListener('readystatechange', () => { while (document.readyState === 'interactive') {} })")]
    [TestCase("document.addEventListener('readystatechange', () => { while (document.readyState === 'complete') {} })")]
    [TestCase("document.addEventListener('DOMContentLoaded', () => { while (true) {} })")]
    [TestCase("document.addEventListener('focusin', () => { while (true) {} })")]
    [TestCase("addEventListener('load', () => { while (true) {} })")]
    [TestCase("addEventListener('pageshow', () => { while (true) {} })")]
    public async Task ALimitInAListenerDoesNotEndTheLoad(string listener)
    {
        await using var fixture = await LoadedAsync(listener, static options => options.LimitTasksByWork());

        (await fixture.Page.EvaluateAsync<string>("heard.join()")).Should().Be("interactive,DOMContentLoaded,complete,load,pageshow");
        fixture.Page.Errors.Should().ContainSingle().Which.Kind.Should().Be(PageErrorKind.BudgetExceeded);
    }

    // The same exception as that of the memory limit, but nothing is dropped.
    [Test]
    public async Task AnArrayThatIsTooLargeInAListenerDoesNotEndTheLoad()
    {
        await using var fixture = await LoadedAsync("addEventListener('load', () => { new Array(100000).fill(0); })",
            options => options.ConfigureEngine(engine => engine.Constraints.MaxArraySize = 10_000));

        (await fixture.Page.EvaluateAsync<string>("heard.join()")).Should().Be("interactive,DOMContentLoaded,complete,load,pageshow");
        fixture.Page.Errors.Should().ContainSingle().Which.Kind.Should().Be(PageErrorKind.BudgetExceeded);
    }

    [Test, Combinatorial]
    public Task TheMemoryLimitInAListenerFailsTheNavigation(
        [Values("interactive", "DOMContentLoaded", "complete", "load", "pageshow")] string moment,
        [Values] bool inAFrame)
    {
        var listener = moment switch
        {
            "interactive" or "complete" => $"document.addEventListener('readystatechange', () => {{ if (document.readyState === '{moment}') exhaust(); }})",
            "DOMContentLoaded" => "document.addEventListener('DOMContentLoaded', exhaust)",
            _ => $"addEventListener('{moment}', exhaust)",
        };
        var document = $"<!doctype html><script>{Exhaust} {listener};</script>";
        return FailsAsync(inAFrame ? "<!doctype html><iframe src=/frame></iframe>" : document, document);
    }

    // The limit drops the task that would fire the event of the element, and the load waits for that.
    [Test, Combinatorial]
    public Task TheMemoryLimitInAScriptFailsALoadThatWaitsForAnEvent(
        [Values("<style>p { color: red }</style>", "<img src=/pixel.gif>")] string element,
        [Values("exhaust()", "document.addEventListener('DOMContentLoaded', exhaust)")] string script)
        => FailsAsync($"<!doctype html><body>{element}<script>{Exhaust} {script};</script>");

    // No task runs in the rest of the turn, whether it was queued before the limit or after it.
    [TestCase("<script>exhaust()</script><img src=/pixel.gif>")]
    [TestCase("<img src=/pixel.gif><script>setTimeout(exhaust, 50)</script><script src=/slow></script>")]
    [TestCase(WaitingModule)]
    [TestCase("<iframe src=/frame></iframe>")]
    public Task TheMemoryLimitFailsALoadThatStillWaits(string body)
        => FailsAsync($"<!doctype html><script>{Exhaust}</script><body>{body}", $"<!doctype html><script>{Exhaust}</script><body>{WaitingModule}");

    // The document left, which alone is no failure of its load. The page still goes where it was sent.
    [Test]
    public Task TheMemoryLimitInAListenerFailsALoadThatStopped()
        => FailsAsync($"<!doctype html><script>{Exhaust} document.addEventListener('readystatechange', exhaust); location = '/next'</script>", leaves: true);

    // The script is over, and nothing waits for what the limit dropped. The page needs its document when the next one does not come.
    [Test, Combinatorial]
    public async Task TheMemoryLimitInAScriptThatLeavesKeepsTheDocument([Values("/next", "/204")] string target, [Values] bool inATimer)
    {
        var leave = $"location = '{target}'; exhaust();";
        var body = inATimer ? $"<script>setTimeout(() => {{ {leave} }}, 50)</script><script src=/slow></script>" : $"<script>{leave}</script>";
        await using var fixture = await LoopbackPage.CreateAsync(server =>
            {
                server.MapHtml("/", $"<!doctype html><title>first</title><script>{Exhaust}</script><body>{body}")
                    .MapHtml("/slow", "")
                    .MapHtml("/next", "<!doctype html><title>next</title>")
                    .Map("/204", static _ => new LoopbackResponse { Status = 204, Reason = "No Content" });
                server.ResponseDelay = static request => request.Path == "/slow" ? TimeSpan.FromMilliseconds(500) : TimeSpan.Zero;
            },
            configureBrowser: static options => options.MemoryLimit = 32_000_000);
        var page = fixture.Page;

        var response = await page.NavigateAsync(fixture.Url("/")).WaitAsync(TimeSpan.FromSeconds(30));

        response!.Url.Should().Be(fixture.Url("/"));
        page.Errors.Should().ContainSingle().Which.Kind.Should().Be(PageErrorKind.BudgetExceeded);
        var title = target == "/next" ? "next" : "first";
        // The network counts as quiet before this request when the script ran for longer than the quiet period.
        SpinWait.SpinUntil(() => fixture.Server.Received.Any(request => request.Path == target), Jint.Tests.TestBudgets.WedgeCeiling).Should().BeTrue();
        (await page.WaitForNetworkIdleAsync(TimeSpan.FromSeconds(30))).Should().BeTrue();
        (await page.WaitForAsync($"document.title === '{title}' && document.readyState === 'complete'", TimeSpan.FromSeconds(30))).Should().BeTrue();
        fixture.Server.Received.Should().Contain(request => request.Path == target);
        page.Url.Should().Be(fixture.Url(target == "/next" ? "/next" : "/"));
    }

    // A job that arrives while the parser still waits is refused before it runs. That is no second error of the page.
    [Test]
    public async Task AJobThatArrivesAfterTheMemoryLimitIsNoErrorOfItsOwn()
    {
        using var refused = new ManualResetEventSlim();
        var observer = new LateJobObserver(refused);
        await using var fixture = await LoopbackPage.CreateAsync(server => server
                .MapHtml("/", $"<!doctype html><script>{Exhaust} setTimeout(exhaust, 50)</script><script src=/slow></script>")
                .Map("/slow", _ =>
                {
                    // The parser waits until the job has been there.
                    refused.Wait(Jint.Tests.TestBudgets.WedgeCeiling);
                    return new LoopbackResponse();
                }),
            configureBrowser: static options => options.MemoryLimit = 32_000_000);
        fixture.Page.Observe(observer);

        await Caught.ExceptionAsync(() => fixture.Page.NavigateAsync(fixture.Url("/")).WaitAsync(TimeSpan.FromSeconds(30)));

        observer.Stops.Should().BeGreaterThan(1, "the job arrived in the turn that was stopped");
        fixture.Page.Errors.Should().ContainSingle().Which.Kind.Should().Be(PageErrorKind.BudgetExceeded);
    }

    private sealed class LateJobObserver(ManualResetEventSlim refused) : IPageObserver
    {
        private Engine? _engine;

        public int Stops { get; private set; }

        public void DocumentCreated(PageRuntime runtime, string loaderId) => _engine = runtime.Engine;

        public void TaskStopped(Exception exception)
        {
            if (++Stops == 1) _engine!.Tasks.Post(static () => { });
            else refused.Set();
        }
    }

    private const string WaitingModule = "<script>const module = document.createElement('script'); module.type = 'module'; "
        + "module.textContent = 'await new Promise(() => {})'; document.body.append(module); setTimeout(exhaust, 50)</script>";

    [Test]
    public async Task ADocumentOpenedAfterTheMemoryLimitLoads()
    {
        await using var fixture = await LoopbackPage.CreateAsync(server => server.MapHtml("/", $"<!doctype html><script>{Exhaust}</script><body>"),
            configureBrowser: static options => options.MemoryLimit = 32_000_000);
        await fixture.Page.NavigateAsync(fixture.Url("/"));

        // The event of the style sheet is lost.
        var failure = await Caught.ExceptionAsync(() => fixture.Page.EvaluateAsync(
            "const style = document.createElement('style'); style.textContent = 'p {}'; document.body.append(style); exhaust()"));
        failure.Should().BeOfType<MemoryLimitExceededException>();

        (await fixture.Page.EvaluateAndAwaitAsync<string>("""
            new Promise(resolve => {
                document.open();
                addEventListener('load', () => resolve(document.readyState));
                document.write('<p>opened');
                document.close();
            })
            """).WaitAsync(TimeSpan.FromSeconds(30))).Should().Be("complete");
    }

    private const string Exhaust = "function exhaust() { const kept = []; while (true) kept.push(new Array(4096).fill(0)); }";

    private static async Task FailsAsync(string page, string frame = "", bool leaves = false)
    {
        await using var fixture = await LoopbackPage.CreateAsync(server =>
            {
                server.MapHtml("/", page)
                    .MapHtml("/frame", frame)
                    .MapHtml("/slow", "")
                    .MapHtml("/next", "<!doctype html><title>next</title><style></style><iframe srcdoc=x></iframe>");
                server.ResponseDelay = static request => request.Path == "/slow" ? TimeSpan.FromMilliseconds(500) : TimeSpan.Zero;
            },
            configureBrowser: static options => options.MemoryLimit = 32_000_000);

        var failure = await Caught.ExceptionAsync(() => fixture.Page.NavigateAsync(fixture.Url("/")).WaitAsync(TimeSpan.FromSeconds(30)));
        failure.Should().BeOfType<MemoryLimitExceededException>();

        if (leaves) (await fixture.Page.WaitForAsync("location.pathname === '/next' && document.readyState === 'complete'", TimeSpan.FromSeconds(30))).Should().BeTrue();
        else await fixture.Page.NavigateAsync(fixture.Url("/next")).WaitAsync(Jint.Tests.TestBudgets.WedgeCeiling);
        (await fixture.Page.EvaluateAsync<string>("document.title + ' ' + document.readyState")).Should().Be("next complete");
    }

    private static async Task<LoopbackPage> LoadedAsync(string listener, Action<BrowserOptions> configure)
    {
        var fixture = await LoopbackPage.CreateAsync(server => server
                .MapHtml("/", $$"""
                    <!doctype html><script>
                        const heard = [];
                        document.addEventListener('readystatechange', () => heard.push(document.readyState));
                        document.addEventListener('DOMContentLoaded', () => heard.push('DOMContentLoaded'));
                        addEventListener('load', () => heard.push('load'));
                        addEventListener('pageshow', () => heard.push('pageshow'));
                        {{listener}};
                    </script><input autofocus>
                    """),
            configureBrowser: configure);

        var response = await fixture.Page.NavigateAsync(fixture.Url("/")).WaitAsync(Jint.Tests.TestBudgets.WedgeCeiling);

        response!.Status.Should().Be(200);
        return fixture;
    }
}
