using Jint.Browser;
using Jint.Tests.Browser.Navigation;

namespace Jint.Tests.Browser.History;

/// <summary>
/// The three buttons above the page: back, forward and reload, over the session history a page's own
/// <c>history</c> object moves.
/// </summary>
public sealed class PageHistoryTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    [Test]
    public async Task BackAndForwardMoveAcrossDocuments()
    {
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/one", "<!doctype html><title>One</title>")
            .MapHtml("/two", "<!doctype html><title>Two</title>"));

        await fixture.Page.NavigateAsync(fixture.Url("/one"));
        await fixture.Page.NavigateAsync(fixture.Url("/two"));

        (await fixture.Page.GoBackAsync(Patience)).Should().BeTrue();
        (await fixture.Page.TitleAsync()).Should().Be("One");

        (await fixture.Page.GoForwardAsync(Patience)).Should().BeTrue();
        (await fixture.Page.TitleAsync()).Should().Be("Two");
    }

    [Test]
    public async Task AStepWithNowhereToGoIsFalseAtOnce()
    {
        await using var fixture = await LoopbackPage.CreateAsync(
            server => server.MapHtml("/one", "<!doctype html><title>One</title>"));

        await fixture.Page.NavigateAsync(fixture.Url("/one"));

        // A generous ceiling, because what is being asserted is that it does not wait it out: an answer that
        // took the whole timeout would still be false and the test would still pass on the value alone.
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        (await fixture.Page.GoForwardAsync(Patience)).Should().BeFalse();

        System.Diagnostics.Stopwatch.GetElapsedTime(started).Should().BeLessThan(TimeSpan.FromSeconds(5));
    }

    [Test]
    public async Task BackAcrossAPushStateStaysInTheDocument()
    {
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/app", """
                <!doctype html><title>App</title>
                <script>
                  window.pops = 0;
                  addEventListener('popstate', () => window.pops++);
                  history.pushState({}, '', '/app/second');
                </script>
                """));

        await fixture.Page.NavigateAsync(fixture.Url("/app"));
        fixture.Page.Url.Should().EndWith("/app/second");

        (await fixture.Page.GoBackAsync(Patience)).Should().BeTrue();

        fixture.Page.Url.Should().EndWith("/app");
        (await fixture.Page.EvaluateAsync<double>("window.pops")).Should().Be(1, "a step inside one document is a popstate, not a fetch");
    }

    /// <summary>
    /// The start of a move is a task of the document that shows, and here another navigation commits before the turn of that task.
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task AMoveSurvivesANavigationThatCommitsBeforeItStarts(bool script)
    {
        await using var fixture = await CreateAsync();
        var page = fixture.Page;
        await page.NavigateAsync(fixture.Url("/one"));
        await page.NavigateAsync(fixture.Url("/two"));
        await LeaveAsync(fixture);

        Task<bool>? moving = null;
        if (script)
        {
            await FillQueueAsync(page, "history.back()");
        }
        else
        {
            await FillQueueAsync(page);
            moving = page.GoBackAsync(Patience);
            await page.Loop.PostAsync(static _ => true);
        }

        fixture.Next.Release();

        if (moving is not null) (await moving).Should().BeTrue();
        else (await page.WaitForUrlAsync(fixture.Url("/one"), Patience)).Should().BeTrue();
        page.Url.Should().Be(fixture.Url("/one"));
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task AMoveWhoseEntryANavigationRemovedIsFalse()
    {
        await using var fixture = await CreateAsync();
        var page = fixture.Page;
        await page.NavigateAsync(fixture.Url("/one"));
        await page.NavigateAsync(fixture.Url("/two"));
        (await page.GoBackAsync(Patience)).Should().BeTrue();
        await LeaveAsync(fixture);

        await FillQueueAsync(page);
        var moving = page.GoForwardAsync(Patience);
        await page.Loop.PostAsync(static _ => true);
        fixture.Next.Release();

        (await moving).Should().BeFalse();
        page.Url.Should().Be(fixture.Url("/next"));
    }

    [Test]
    public async Task AMoveThatAnotherNavigationReplacesIsFalse()
    {
        await using var fixture = await CreateAsync();
        var page = fixture.Page;
        await page.NavigateAsync(fixture.Url("/one"));
        await page.NavigateAsync(fixture.Url("/two"));
        var one = new ResponseHold();
        fixture.Server.Map("/one", _ => LoopbackResponse.Html("").HeldBy(one, headers: true));
        fixture.Next.Release();

        var moving = page.GoBackAsync(Patience);
        await one.Reached.WaitAsync(Patience);
        await page.EvaluateAsync("location.href = '/next'");

        (await moving).Should().BeFalse();
        (await page.WaitForUrlAsync(fixture.Url("/next"), Patience)).Should().BeTrue();
        one.Release();
    }

    /// <summary>
    /// Both are asked for in one turn, and the loop is busy after it. The navigation still has to ask the loop for its
    /// <c>navigate</c> event, and the move has not.
    /// </summary>
    [Test]
    public async Task AMoveDoesNotOvertakeTheNavigationThatWasAskedForBeforeIt()
    {
        await using var fixture = await CreateAsync();
        var page = fixture.Page;
        fixture.Next.Release();
        await page.NavigateAsync(fixture.Url("/one"));
        await page.NavigateAsync(fixture.Url("/two"));

        await LeaveAndMoveAsync(page, "history.back()");

        (await page.WaitForAsync("location.pathname === '/one' && history.length === 3", Patience)).Should().BeTrue();
        fixture.Server.Received.Select(request => request.Path).Should().Equal("/one", "/two", "/next", "/one");
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task AMoveWhoseEntryGoesWhileItWaitsForItsTurnDoesNothing()
    {
        await using var fixture = await CreateAsync();
        var page = fixture.Page;
        fixture.Next.Release();
        await page.NavigateAsync(fixture.Url("/one"));
        await page.NavigateAsync(fixture.Url("/two"));
        (await page.GoBackAsync(Patience)).Should().BeTrue();

        await LeaveAndMoveAsync(page, "history.forward()");

        (await page.WaitForUrlAsync(fixture.Url("/next"), Patience)).Should().BeTrue();
        // A navigation of the host waits for the move, so that one has ended after it.
        await page.NavigateAsync(fixture.Url("/one"));
        fixture.Server.Received.Select(request => request.Path).Should().Equal("/one", "/two", "/one", "/next", "/one");
        (await page.EvaluateAsync<double>("history.length")).Should().Be(3);
        page.Errors.Should().BeEmpty();
    }

    /// <summary>Asks for <c>/next</c> and then for a move, and keeps the loop busy until the move has had time to overtake.</summary>
    private static Task LeaveAndMoveAsync(Page page, string move)
        => page.Loop.PostAsync(engine =>
        {
            engine.Evaluate("location.href = '/next'; " + move);
            Thread.Sleep(200);
            return true;
        });

    /// <summary>Starts the navigation to <c>/next</c>, which the server holds.</summary>
    private static async Task LeaveAsync(HeldNext fixture)
    {
        await fixture.Page.EvaluateAsync("location.href = '/next'");
        await fixture.Next.Reached.WaitAsync(Patience);
    }

    /// <summary>
    /// Puts ten seconds of tasks into the queue of the document, so that one posted behind them has no turn before the held
    /// navigation commits. The page looks for a commit between two tasks, and the commit drops the rest. Do not evaluate a script
    /// between this and the commit: the end of an evaluation runs queued tasks. <paramref name="script"/> is a task in front.
    /// </summary>
    private static async Task FillQueueAsync(Page page, string? script = null)
    {
        var ran = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await page.Loop.PostAsync(engine =>
        {
            engine.Tasks.Post(() =>
            {
                if (script is not null) engine.Evaluate(script);
                ran.TrySetResult();
            });
            for (var i = 0; i < 2000; i++) engine.Tasks.Post(static () => Thread.Sleep(5));
            return true;
        });
        await ran.Task.WaitAsync(Patience);
    }

    private static async Task<HeldNext> CreateAsync()
    {
        var next = new ResponseHold();
        var fixture = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/one", "<!doctype html><title>One</title>")
            .MapHtml("/two", "<!doctype html><title>Two</title>")
            .Map("/next", _ => LoopbackResponse.Html("<!doctype html><title>Next</title>").HeldBy(next, headers: true)));
        return new HeldNext(fixture, next);
    }

    private sealed class HeldNext(LoopbackPage fixture, ResponseHold next) : IAsyncDisposable
    {
        internal Page Page => fixture.Page;

        internal LoopbackServer Server => fixture.Server;

        internal ResponseHold Next => next;

        internal string Url(string path) => fixture.Url(path);

        public async ValueTask DisposeAsync()
        {
            next.Release();
            await fixture.DisposeAsync();
        }
    }

    [Test]
    public async Task AReloadFetchesAgainAndDoesNotLengthenTheHistory()
    {
        await using var fixture = await LoopbackPage.CreateAsync(
            server => server.MapHtml("/page", "<!doctype html><title>Page</title>"));

        await fixture.Page.NavigateAsync(fixture.Url("/page"));
        var before = await fixture.Page.EvaluateAsync<double>("history.length");

        var response = await fixture.Page.ReloadAsync();

        response.Should().NotBeNull();
        fixture.Server.Received.Count(r => r.Path == "/page").Should().Be(2);
        (await fixture.Page.EvaluateAsync<double>("history.length")).Should().Be(before);
    }
}
