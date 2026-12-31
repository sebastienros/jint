#nullable enable

using Jint.Browser;
using Jint.Browser.Runtime;
using Jint.Tests.Browser.Navigation;
using Jint.WebApi.Fetch;

namespace Jint.Tests.Browser.Runtime;

/// <summary>
/// A step at the end of a turn that throws costs an entry in <c>Page.Errors</c>, and the steps after it still run.
/// </summary>
/// <remarks>
/// The host callback that makes the rendering step throw is <see cref="CookieJar.GetCookieHeader"/>. The step reads the
/// jar for a page that listens to <c>cookieStore</c>'s <c>change</c> event.
/// </remarks>
public sealed class FailedLoopStepTests
{
    /// <summary>The timeout of the waits. The limit is the assertion: a wait must not outlive it.</summary>
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);

    private const string ObserveCookies = "<script>cookieStore.onchange = () => {}; window.observing = true;</script>";

    [Test]
    public async Task AWaitDuringTheParseIsAnsweredWhileTheCookieJarOfTheHostThrows()
    {
        var jar = new ThrowingJar();
        var hold = new ResponseHold();
        await using var fixture = await OpenAsync(jar, hold, ObserveCookies);
        var page = fixture.Page;
        var navigation = page.NavigateAsync(fixture.Url("/"));
        try
        {
            await hold.Reached.WaitAsync(TestBudgets.WedgeCeiling);
            (await page.WaitForAsync("window.observing", TestBudgets.WedgeCeiling)).Should().BeTrue();

            jar.Throws = true;
            // The turn that is running can have read the jar already, and would still answer the wait.
            SpinWait.SpinUntil(() => jar.Failures > 0, TestBudgets.WedgeCeiling).Should().BeTrue();
            (await page.WaitForSelectorAsync("#early", WaitTimeout).WaitAsync(WaitTimeout)).Should().BeTrue();
            navigation.IsCompleted.Should().BeFalse("the script still blocks the parser");
        }
        finally
        {
            jar.Throws = false;
            hold.Release();
        }

        await navigation;
        jar.Failures.Should().BePositive();
        page.Errors.Select(error => error.Message).Should().Equal(Enumerable.Repeat(ThrowingJar.Message, jar.Failures));
    }

    /// <summary>The host callback is a job of <c>Engine.Tasks.Post</c> that queues itself again and throws.</summary>
    [Test]
    public async Task AWaitDuringTheParseIsAnsweredWhileAJobOfTheHostThrows()
    {
        var failing = true;
        var failures = 0;
        var hold = new ResponseHold();
        await using var fixture = await OpenAsync(new ThrowingJar(), hold, "<script>startFailing()</script>", browser => browser.ConfigureEngine(options => options.Configure(engine =>
        {
            engine.SetValue("startFailing", () => engine.Tasks.Post(Fail));

            void Fail()
            {
                if (!Volatile.Read(ref failing)) return;
                engine.Tasks.Post(Fail);
                Interlocked.Increment(ref failures);
                throw new InvalidOperationException("The job failed.");
            }
        })));
        var page = fixture.Page;
        var navigation = page.NavigateAsync(fixture.Url("/"));
        try
        {
            await hold.Reached.WaitAsync(TestBudgets.WedgeCeiling);
            SpinWait.SpinUntil(() => Volatile.Read(ref failures) > 0, TestBudgets.WedgeCeiling).Should().BeTrue();

            (await page.WaitForSelectorAsync("#early", WaitTimeout).WaitAsync(WaitTimeout)).Should().BeTrue();
            navigation.IsCompleted.Should().BeFalse("the script still blocks the parser");
        }
        finally
        {
            Volatile.Write(ref failing, false);
            hold.Release();
        }

        await navigation;
        page.Errors.Should().NotBeEmpty().And.OnlyContain(error => error.Message == "The job failed.");
    }

    [Test]
    public async Task TitleChangesReachTheObserverWhileTheCookieJarOfTheHostThrows()
    {
        var jar = new ThrowingJar();
        await using var fixture = await OpenAsync(jar, hold: null, ObserveCookies);
        var page = fixture.Page;
        await page.NavigateAsync(fixture.Url("/"));
        var titles = new TitleObserver();
        await page.RunOnLoopAsync(_ => { page.Observe(titles); return true; });

        jar.Throws = true;
        await page.EvaluateAsync("document.title = 'first'");
        await page.EvaluateAsync("document.title = 'second'");
        await EndTurnAsync(page);

        // Read before the jar recovers: the next good turn would report the last title anyway.
        titles.Seen.Should().Equal("start", "first", "second");

        jar.Throws = false;
        await EndTurnAsync(page);
        jar.Failures.Should().BePositive();
        page.Errors.Select(error => error.Message).Should().Equal(Enumerable.Repeat(ThrowingJar.Message, jar.Failures));
    }

    [Test]
    public async Task EachFailingStepOfATurnIsRecordedOnce()
    {
        var jar = new ThrowingJar();
        await using var fixture = await OpenAsync(jar, hold: null, ObserveCookies);
        var page = fixture.Page;
        await page.NavigateAsync(fixture.Url("/"));
        var titles = new TitleObserver { FailsOn = "bad" };
        await page.RunOnLoopAsync(_ => { page.Observe(titles); return true; });

        jar.Throws = true;
        await page.EvaluateAsync("document.title = 'bad'");
        await EndTurnAsync(page);
        page.Errors.Count(error => error.Message == TitleObserver.Message).Should().Be(1, "the jar still throws");

        jar.Throws = false;
        await EndTurnAsync(page);

        var messages = page.Errors.Select(error => error.Message).ToArray();
        jar.Failures.Should().BePositive();
        messages.Count(message => message == ThrowingJar.Message).Should().Be(jar.Failures);
        messages.Count(message => message == TitleObserver.Message).Should().Be(1);
        messages.Should().HaveCount(jar.Failures + 1);
    }

    /// <summary>A second request, so that the turn of the one before it has ended.</summary>
    private static Task EndTurnAsync(Page page) => page.EvaluateAsync("1");

    private static Task<LoopbackPage> OpenAsync(ThrowingJar jar, ResponseHold? hold, string script, Action<BrowserOptions>? configure = null)
        => LoopbackPage.CreateAsync(
            server =>
            {
                server.MapHtml("/", "<title>start</title><p id=early>x</p>" + script + (hold is null ? "" : "<script src=/held.js></script>"));
                if (hold is not null)
                {
                    server.Map("/held.js", _ => LoopbackResponse.Script("1").HeldBy(hold));
                }
            },
            context => context.CookieJar = jar,
            configure);

    private sealed class ThrowingJar : CookieJar
    {
        internal const string Message = "The jar failed.";
        private volatile bool _throws;
        private int _failures;

        internal bool Throws { set => _throws = value; }

        internal int Failures => Volatile.Read(ref _failures);

        public override string? GetCookieHeader(Uri url)
        {
            if (!_throws) return null;
            Interlocked.Increment(ref _failures);
            throw new InvalidOperationException(Message);
        }

        public override void StoreResponseCookies(Uri url, IReadOnlyList<string> setCookieHeaders)
        {
        }
    }

    private sealed class TitleObserver : IPageObserver
    {
        internal const string Message = "The observer failed.";

        internal List<string> Seen { get; } = [];

        internal string? FailsOn { get; init; }

        public void TitleChanged(string title)
        {
            Seen.Add(title);
            if (title == FailsOn) throw new InvalidOperationException(Message);
        }
    }
}
