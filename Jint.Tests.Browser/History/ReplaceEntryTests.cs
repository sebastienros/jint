#nullable enable
using System.Text.Json;
using Jint.Browser;
using Jint.Tests.Browser.DevTools;
using Jint.Tests.Browser.Navigation;

namespace Jint.Tests.Browser.History;

/// <summary>
/// Whether a navigation that a script starts adds an entry to the session history or replaces the current one.
/// https://html.spec.whatwg.org/multipage/browsing-the-web.html#navigate decides it from what its callers ask for:
/// a <c>Location</c> and a form ask for "replace" while their document has not completely loaded, a link never does.
/// </summary>
/// <remarks>
/// Each test comes from <c>/start</c>, moves from <c>/app</c> to <c>/next</c> and goes back. An entry that was replaced leaves
/// two entries and leads back to <c>/start</c>, a new one leaves three and leads back to <c>/app</c>.
/// </remarks>
public sealed class ReplaceEntryTests
{
    private const string NavigationApi = "window.navigation.currentEntry;";
    private const string Replaced = "2 /start";
    private const string Added = "3 /app";

    private static readonly TimeSpan Ceiling = TimeSpan.FromSeconds(30);

    /// <summary>The document at <c>/app</c>. It moves only the first time, so that it stays when the test comes back to it.</summary>
    private static string App(string setup, string script) => $$"""
        <title>app</title>
        <button id=button onclick="window.clicked?.()">button</button>
        <a id=link href='/next'>next</a>
        <form id=get action='/next'><input name=q></form>
        <form id=post action='/next' method=post><input name=q></form>
        <script>
          {{setup}}
          function once(move) { if (top.name !== 'moved') { top.name = 'moved'; move(); } }
          {{script}}
        </script>
        """;

    private static void Map(LoopbackServer server, string app, string? frame = null)
    {
        server
            .MapHtml("/start", "<title>start</title>")
            .MapHtml("/app", app)
            .MapHtml("/next", "<title>next</title>");
        if (frame is not null) server.MapHtml("/frame", frame);
    }

    private static async Task<string> MovedAsync(string app, string? frame = null)
    {
        await using var fixture = await LoopbackPage.CreateAsync(server => Map(server, app, frame));
        await fixture.Page.NavigateAsync(fixture.Url("/start"));
        await fixture.Page.NavigateAsync(fixture.Url("/app"));
        return await EntriesAsync(fixture.Page);
    }

    /// <summary>Waits for <c>/next</c>, and answers the number of entries and where <c>history.back()</c> leads.</summary>
    private static async Task<string> EntriesAsync(Page page)
    {
        (await page.WaitForAsync("location.pathname === '/next' && document.readyState === 'complete'", Ceiling)).Should().BeTrue();
        var length = await page.EvaluateAsync<int>("history.length");
        (await page.GoBackAsync(Ceiling)).Should().BeTrue();
        page.Errors.Should().BeEmpty();
        return length + " " + new Uri(page.Url).AbsolutePath;
    }

    [Test]
    [Combinatorial]
    public async Task ALocationReplacesTheEntryBeforeTheLoad(
        [Values("", NavigationApi)] string setup,
        [Values("location = '/next'", "location.href = '/next'", "location.assign('/next')", "location.pathname = '/next'")] string move)
        => (await MovedAsync(App(setup, $"once(() => {{ {move} }})"))).Should().Be(Replaced);

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/document-lifecycle.html#completely-finish-loading comes after the listeners of
    /// <c>load</c> and <c>pageshow</c>, so they still replace the entry. A task that one of them queued does not.
    /// </summary>
    [TestCase("addEventListener('DOMContentLoaded', () => once(() => { location.href = '/next' }))", Replaced)]
    [TestCase("addEventListener('load', () => once(() => { location.href = '/next' }))", Replaced)]
    [TestCase("addEventListener('pageshow', () => once(() => { location.href = '/next' }))", Replaced)]
    [TestCase("addEventListener('pageshow', () => setTimeout(() => once(() => { location.href = '/next' })))", Added)]
    public async Task TheLoadEndsAfterItsListeners(string script, string entries)
        => (await MovedAsync(App("", script))).Should().Be(entries);

    /// <summary>https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#form-submission-algorithm</summary>
    [Test]
    [Combinatorial]
    public async Task AFormReplacesTheEntryBeforeTheLoad(
        [Values("", NavigationApi)] string setup,
        [Values("get.submit()", "post.submit()", "get.requestSubmit()", "post.requestSubmit()")] string move)
        => (await MovedAsync(App(setup, $"once(() => {move})"))).Should().Be(Replaced);

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/links.html#following-hyperlinks-2 and the window open steps say nothing about the
    /// load.
    /// </summary>
    [Test]
    [Combinatorial]
    public async Task ALinkAddsAnEntryBeforeTheLoad(
        [Values("", NavigationApi)] string setup,
        [Values("link.click()", "open('/next', '_self')", "navigation.navigate('/next')")] string move)
        => (await MovedAsync(App(setup, $"once(() => {move})"))).Should().Be(Added);

    [Test]
    [Combinatorial]
    public async Task EveryWayAddsAnEntryAfterTheLoad(
        [Values("", NavigationApi)] string setup,
        [Values("location = '/next'", "location.assign('/next')", "location.pathname = '/next'", "get.submit()", "post.submit()",
            "link.click()")] string move)
        => (await MovedAsync(App(setup, $"addEventListener('load', () => setTimeout(() => once(() => {{ {move} }})))"))).Should().Be(Added);

    /// <summary>
    /// A form replaces the entry of its own document only, and that of a frame is another one. A <c>Location</c> is asked for
    /// its own document, whoever uses it.
    /// </summary>
    [TestCase("<form id=f action='/next' target=_top></form><script>if (top.name !== 'moved') { top.name = 'moved'; f.submit() }</script>", Added)]
    [TestCase("<script>if (top.name !== 'moved') { top.name = 'moved'; top.location.href = '/next' }</script>", Replaced)]
    public async Task AFrameMovesThePageBeforeTheLoad(string frame, string entries)
        => (await MovedAsync(App("", "") + "<iframe src='/frame'></iframe>", frame)).Should().Be(entries);

    [TestCase("location.hash = 'x'", Replaced)]
    [TestCase("location.href = '#x'", Replaced)]
    [TestCase("link.href = '#x'; link.click()", Added)]
    public async Task AMoveToAFragmentFollowsTheSameRule(string move, string entries)
    {
        await using var fixture = await LoopbackPage.CreateAsync(server => Map(server, App("", $"once(() => {{ {move} }})")));
        await fixture.Page.NavigateAsync(fixture.Url("/start"));
        await fixture.Page.NavigateAsync(fixture.Url("/app"));

        fixture.Page.Url.Should().Be(fixture.Url("/app#x"));
        var length = await fixture.Page.EvaluateAsync<int>("history.length");
        (await fixture.Page.GoBackAsync(Ceiling)).Should().BeTrue();
        (length + " " + new Uri(fixture.Page.Url).AbsolutePath).Should().Be(entries);
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/browsing-the-web.html#navigate: the URL that the document has already replaces its
    /// entry, also when a form posts to it.
    /// </summary>
    [Test]
    [Combinatorial]
    public async Task AFormThatPostsToItsOwnUrlReplacesTheEntry([Values("", NavigationApi)] string setup, [Values("/app", "/next")] string action)
    {
        await using var fixture = await LoopbackPage.CreateAsync(server => Map(server, App(setup, "")));
        await fixture.Page.NavigateAsync(fixture.Url("/start"));
        await fixture.Page.NavigateAsync(fixture.Url("/app"));

        await fixture.NavigateByScriptAsync($"post.action = '{action}'; post.submit()");

        fixture.Server.Received.Last(r => r.Path == action).Method.Should().Be("POST");
        (await fixture.Page.EvaluateAsync<int>("history.length")).Should().Be(action == "/app" ? 2 : 3);
        (await fixture.Page.GoBackAsync(Ceiling)).Should().BeTrue();
        fixture.Page.Url.Should().Be(fixture.Url(action == "/app" ? "/start" : "/app"));
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/nav-history-apis.html#location-object-navigate: a user who has just used the page
    /// gets an entry, also when the handler navigates later. A form has no such exception, and a link needs none.
    /// </summary>
    /// <remarks>Over the protocol, because its input runs while the document loads. That of a <see cref="Page"/> waits.</remarks>
    [TestCase("", "location.href = '/next'", Replaced)]
    [TestCase("mouse", "location.href = '/next'", Added)]
    [TestCase("press", "location.href = '/next'", Added)]
    [TestCase("touch", "location.href = '/next'", Added)]
    [TestCase("key", "location.href = '/next'", Added)]
    [TestCase("Escape", "location.href = '/next'", Replaced)]
    [TestCase("move", "location.href = '/next'", Replaced)]
    [TestCase("script", "location.href = '/next'", Replaced)]
    [TestCase("mouse", "post.submit()", Replaced)]
    [TestCase("mouse", "link.click()", Added)]
    public async Task AUserWhoUsedThePageBeforeTheLoadGetsAnEntry(string input, string move, string entries)
        => (await WithInputAsync(input, async session => await session.Evaluate(move + "; 0"))).Should().Be(entries);

    /// <remarks>The command of the client ends after a navigation that its input starts, so the page lets its load go on.</remarks>
    [TestCase("() => { fetch('/release'); location.href = '/next' }")]
    [TestCase("() => setTimeout(() => { fetch('/release'); location.href = '/next' }, 1)")]
    public async Task AClickHandlerBeforeTheLoadAddsAnEntry(string handler)
        => (await WithInputAsync("mouse", static _ => Task.CompletedTask, before: "window.clicked = " + handler)).Should().Be(Added);

    /// <summary>https://html.spec.whatwg.org/multipage/interaction.html#transient-activation ends after a few seconds.</summary>
    [TestCase(2000, Added)]
    [TestCase(5000, Replaced)]
    public async Task TheUseOfThePageCountsForFiveSeconds(int milliseconds, string entries)
    {
        var clock = new MovableClock();
        (await WithInputAsync("mouse", async session =>
        {
            clock.Advance(TimeSpan.FromMilliseconds(milliseconds));
            await session.Evaluate("location.href = '/next'; 0");
        }, options: new BrowserOptions().ConfigureEngine(o => o.WebApi.Timers.TimeProvider = clock))).Should().Be(entries);
    }

    /// <summary>Opens <c>/app</c>, holds its load at a script, and lets a client use the page before <paramref name="move"/>.</summary>
    private static async Task<string> WithInputAsync(
        string input, Func<Client, Task> move, string? before = null, BrowserOptions? options = null)
    {
        using var server = new LoopbackServer();
        var hold = new ResponseHold();
        Map(server, App("", "") + "<script src='/held.js'></script>");
        server.Map("/held.js", _ => LoopbackResponse.Script("").HeldBy(hold, headers: true));
        server.Map("/release", _ =>
        {
            hold.Release();
            return LoopbackResponse.Script("");
        });

        await using var session = await PageSession.CreateAsync(new BrowserContextOptions { UrlFilter = server.Owns }, options);
        var page = await session.NewPageAsync();
        var client = new Client(session, await session.AttachAsync(await session.TargetForAsync(page)));
        await page.NavigateAsync(server.Url("/start"));

        var loading = page.NavigateAsync(server.Url("/app"));
        await hold.Reached.WaitAsync(Ceiling);
        if (before is not null) await client.Evaluate(before + "; 0");
        (await client.Evaluate("document.readyState")).Should().NotBe("complete", "the script holds the load");
        await client.UseAsync(input);
        await move(client);
        hold.Release();
        await loading;

        return await EntriesAsync(page);
    }

    private sealed class Client(PageSession session, string attachment)
    {
        internal async Task<string> Evaluate(string expression)
            => (await session.EvaluateAsync(expression, attachment)).GetProperty("value").ToString();

        internal async Task UseAsync(string input)
        {
            var point = (await Evaluate(
                "(() => { const r = button.getBoundingClientRect(); return `\"x\":${r.x + r.width / 2},\"y\":${r.y + r.height / 2}` })()"));
            switch (input)
            {
                case "mouse":
                    await MouseAsync("mousePressed", "left");
                    await MouseAsync("mouseReleased", "left");
                    break;
                case "press":
                    await MouseAsync("mousePressed", "left");
                    break;
                case "move":
                    await MouseAsync("mouseMoved", "none");
                    break;
                case "touch":
                    await SendAsync("Input.dispatchTouchEvent", $$"""{"type":"touchStart","touchPoints":[{{{point}}}]}""");
                    await SendAsync("Input.dispatchTouchEvent", """{"type":"touchEnd","touchPoints":[]}""");
                    break;
                case "key":
                    await KeyAsync("a");
                    break;
                case "Escape":
                    await KeyAsync(input);
                    break;
                case "script":
                    await Evaluate("button.click(); 0");
                    break;
            }

            Task MouseAsync(string type, string button)
                => SendAsync("Input.dispatchMouseEvent", $$"""{"type":"{{type}}",{{point}},"button":"{{button}}","clickCount":1}""");

            async Task KeyAsync(string key)
            {
                foreach (var type in new[] { "rawKeyDown", "keyUp" })
                    await SendAsync("Input.dispatchKeyEvent", $$"""{"type":"{{type}}","key":{{JsonSerializer.Serialize(key)}}}""");
            }
        }

        private Task SendAsync(string method, string parameters) => session.ResultAsync(method, parameters, attachment);
    }

    /// <summary>The clock of the system, which a test can move on. It never stands still, so what waits on it goes on.</summary>
    private sealed class MovableClock : TimeProvider
    {
        private long _moved;

        public override long GetTimestamp() => System.GetTimestamp() + Volatile.Read(ref _moved);

        internal void Advance(TimeSpan time) => Interlocked.Add(ref _moved, (long) (time.TotalSeconds * TimestampFrequency));
    }
}
