using Jint.Browser;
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
        await using var fixture = await LoadedAsync(listener, options => options.MaxTaskDuration = TimeSpan.FromMilliseconds(100));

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

    private const string Exhaust = "function exhaust() { const kept = []; while (true) kept.push(new Array(4096).fill(0)); }";

    private static async Task FailsAsync(string page, string frame = "")
    {
        await using var fixture = await LoopbackPage.CreateAsync(server => server
                .MapHtml("/", page)
                .MapHtml("/frame", frame)
                .MapHtml("/next", "<!doctype html><title>next</title><style></style><iframe srcdoc=x></iframe>"),
            configureBrowser: static options => options.MemoryLimit = 32_000_000);

        var failure = await Caught.ExceptionAsync(() => fixture.Page.NavigateAsync(fixture.Url("/")).WaitAsync(TimeSpan.FromSeconds(30)));
        failure.Should().BeOfType<MemoryLimitExceededException>();

        await fixture.Page.NavigateAsync(fixture.Url("/next")).WaitAsync(Jint.Tests.TestBudgets.WedgeCeiling);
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
