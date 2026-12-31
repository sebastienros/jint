using Jint.Browser;
using Jint.Tests.Browser.Navigation;

namespace Jint.Tests.Browser.History;

/// <summary>
/// The events of a move to a fragment: https://html.spec.whatwg.org/multipage/browsing-the-web.html#navigate-fragid ends in
/// "update document for history step application", which fires <c>popstate</c> before the navigation returns and queues a
/// task for <c>hashchange</c>.
/// </summary>
/// <remarks>
/// Each test runs with and without the Navigation API in use, because a page that has read <c>navigation</c> commits the
/// move through it.
/// </remarks>
public sealed class FragmentNavigationTests
{
    private const string NavigationApi = "window.navigation.currentEntry;";

    private static Task<LoopbackPage> LoadedAsync(string setup)
        => LoadedAsync(setup, "<a id=link href='#x'>x</a>");

    private static async Task<LoopbackPage> LoadedAsync(string setup, string body, Action<BrowserOptions>? configureBrowser = null)
    {
        var fixture = await LoopbackPage.CreateAsync(server => server.MapHtml("/app", $$"""
            <title>fragments</title>
            {{body}}
            <script>
              {{setup}}
              window.seen = [];
              addEventListener('popstate', e => seen.push(['popstate', location.hash, JSON.stringify(e.state), history.state, e.hasUAVisualTransition, e.isTrusted].join(':')));
              addEventListener('hashchange', e => seen.push('hashchange:' + new URL(e.oldURL).hash + '>' + new URL(e.newURL).hash));
            </script>
            """), configureBrowser: configureBrowser);
        await fixture.Page.NavigateAsync(fixture.Url("/app"));
        return fixture;
    }

    private static async Task<string> SeenAsync(LoopbackPage fixture)
    {
        await fixture.Page.WaitForIdleAsync(TimeSpan.FromSeconds(10));
        fixture.Page.Errors.Should().BeEmpty();
        return await fixture.Page.EvaluateAsync<string>("seen.join('|')") ?? "";
    }

    [Test]
    [Combinatorial]
    public async Task EachWayToAFragmentFiresPopstateAtOnceAndHashchangeLater(
        [Values("", NavigationApi)] string setup,
        [Values("location.hash = '#x'", "location = '#x'", "location.href = '#x'", "location.assign('#x')", "location.replace('#x')",
            "link.click()", "open('#x', '_self')")] string move)
    {
        await using var fixture = await LoadedAsync(setup);

        await fixture.Page.EvaluateAsync("window.before = history.length; " + move + "; seen.push('returned:' + location.hash)");

        (await SeenAsync(fixture)).Should().Be("popstate:#x:null::false:true|returned:#x|hashchange:>#x");
        (await fixture.Page.EvaluateAsync<double>("history.length - before"))
            .Should().Be(move.Contains("replace", StringComparison.Ordinal) ? 0 : 1);
        fixture.Server.Received.Count(r => r.Path == "/app").Should().Be(1, "the document stays");
    }

    [TestCase("")]
    [TestCase(NavigationApi)]
    public async Task ANavigationOfTheHostFiresBothEventsBeforeItReturns(string setup)
    {
        await using var fixture = await LoadedAsync(setup);

        await fixture.Page.NavigateAsync(fixture.Url("/app#x"));

        (await fixture.Page.EvaluateAsync<string>("seen.join('|')")).Should().Be("popstate:#x:null::false:true|hashchange:>#x");
    }

    [TestCase("")]
    [TestCase(NavigationApi)]
    public async Task AUserClickOnALinkFiresPopstateBeforeHashchange(string setup)
    {
        await using var fixture = await LoadedAsync(setup);

        await fixture.Page.ClickAsync("#link");

        (await SeenAsync(fixture)).Should().Be("popstate:#x:null::false:true|hashchange:>#x");
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/browsing-the-web.html#navigate: a navigation to the URL that the document has
    /// already replaces the entry. It is still a navigation, so it fires <c>popstate</c>, but its fragment did not change.
    /// </summary>
    [Test]
    [Combinatorial]
    public async Task TheSameFragmentAgainFiresOnlyPopstateAndAddsNoEntry(
        [Values("", NavigationApi)] string setup,
        [Values("link.click()", "location.href = '#x'", "location.assign('#x')")] string move)
    {
        await using var fixture = await LoadedAsync(setup);

        await fixture.Page.EvaluateAsync("history.replaceState({ n: 1 }, ''); " + move + "; window.before = history.length; " + move);

        (await SeenAsync(fixture)).Should().Be("popstate:#x:null::false:true|popstate:#x:null::false:true|hashchange:>#x");
        (await fixture.Page.EvaluateAsync<double>("history.length - before")).Should().Be(0);
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/nav-history-apis.html#dom-location-hash: the setter returns before it navigates
    /// when the fragment is the same, so no event fires at all.
    /// </summary>
    [TestCase("")]
    [TestCase(NavigationApi)]
    public async Task TheHashSetterWithTheSameFragmentFiresNothing(string setup)
    {
        await using var fixture = await LoadedAsync(setup);

        await fixture.Page.EvaluateAsync("location.hash = 'x'; window.before = history.length; seen.length = 0; location.hash = '#x'; seen.push('returned')");

        (await SeenAsync(fixture)).Should().Be("returned|hashchange:>#x", "the one hashchange belongs to the first assignment");
        (await fixture.Page.EvaluateAsync<double>("history.length - before")).Should().Be(0);
    }

    [TestCase("")]
    [TestCase(NavigationApi)]
    public async Task PushStateAndReplaceStateFireNothing(string setup)
    {
        await using var fixture = await LoadedAsync(setup);

        await fixture.Page.EvaluateAsync("history.pushState({ n: 1 }, '', '#x'); history.replaceState({ n: 2 }, '', '#y')");

        (await SeenAsync(fixture)).Should().BeEmpty();
    }

    /// <summary>The entry of a move has no state, and the state of the entry before it comes back with a traversal.</summary>
    [TestCase("")]
    [TestCase(NavigationApi)]
    public async Task ATraversalBackFromAFragmentRestoresTheState(string setup)
    {
        await using var fixture = await LoadedAsync(setup);

        await fixture.Page.EvaluateAsync("history.replaceState('kept', ''); location.hash = 'x'; history.back(); seen.push('returned:' + location.hash)");

        (await SeenAsync(fixture)).Should().Be(
            "popstate:#x:null::false:true|returned:#x|hashchange:>#x|popstate::\"kept\":kept:false:true|hashchange:#x>");
    }

    /// <summary>A listener that moves on runs inside the first move, and each move keeps its own <c>hashchange</c>.</summary>
    [TestCase("")]
    [TestCase(NavigationApi)]
    public async Task APopstateListenerCanMoveAgain(string setup)
    {
        await using var fixture = await LoadedAsync(setup);

        await fixture.Page.EvaluateAsync("addEventListener('popstate', () => { if (location.hash === '#x') location.hash = 'y'; }); location.hash = 'x'; seen.push('returned:' + location.hash)");

        (await SeenAsync(fixture)).Should().Be(
            "popstate:#x:null::false:true|popstate:#y:null::false:true|returned:#y|hashchange:#x>#y|hashchange:>#x");
    }

    /// <summary>
    /// A listener that moves without an end fails as any endless recursion does, and the page goes on. The stack ends it after
    /// thousands of moves, which a busy computer does not finish within the default budget of a task.
    /// </summary>
    [TestCase("")]
    [TestCase(NavigationApi)]
    public async Task APopstateListenerThatMovesWithoutEndDoesNotEndThePage(string setup)
    {
        await using var fixture = await LoadedAsync(setup, "", options => options.MaxTaskDuration = TestBudgets.WedgeCeiling);

        await fixture.Page.EvaluateAsync("let n = 0; addEventListener('popstate', () => { location.hash = 'n' + n++; }); try { location.hash = 'x'; } catch { }");
        await fixture.Page.WaitForIdleAsync(TimeSpan.FromSeconds(10));

        (await fixture.Page.EvaluateAsync<double>("1 + 1")).Should().Be(2);
    }

    /// <summary>
    /// A page that moves often has a long history. A move that looks at all of it makes the page slower with each one, and an
    /// endless recursion of moves ran out of time that way before it ran out of stack.
    /// </summary>
    [TestCase("")]
    [TestCase(NavigationApi)]
    public async Task AMoveCostsNoMoreWhenTheHistoryIsLong(string setup)
    {
        await using var fixture = await LoadedAsync(setup);

        await MoveAsync(100);
        var atShort = await MoveAsync(50);
        for (var i = 0; i < 10; i++) await MoveAsync(200);
        var atLong = await MoveAsync(50);

        (await fixture.Page.EvaluateAsync<int>("history.length")).Should().BeGreaterThan(2000);
        atLong.Should().BeLessThan(2 * atShort, "a move allocates for itself and not for the entries of the history");

        Task<long> MoveAsync(int count) => fixture.Page.RunOnLoopAsync(engine =>
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            engine.Execute("for (let i = 0; i < " + count + "; i++) location.hash = location.hash === '#a' ? 'b' : 'a';");
            return GC.GetAllocatedBytesForCurrentThread() - before;
        });
    }

    /// <summary>A host waits for the navigation to read what a router rendered, and routers render on <c>hashchange</c>.</summary>
    [TestCase("")]
    [TestCase(NavigationApi)]
    public async Task TheWaitForANavigationEndsAfterHashchange(string setup)
    {
        await using var fixture = await LoadedAsync(setup);

        Task<bool>? navigated = null;
        var endedBefore = new List<bool>();
        await fixture.Page.RunOnLoopAsync(engine =>
        {
            engine.SetValue("look", () =>
            {
                // Long enough for a wait that ended at the commit to complete on its own thread.
                Thread.Sleep(200);
                endedBefore.Add(navigated!.IsCompleted);
            });
            return true;
        });
        await fixture.Page.EvaluateAsync("addEventListener('popstate', () => look()); addEventListener('hashchange', () => look()); void 0");

        navigated = fixture.Page.WaitForNavigationAsync(TimeSpan.FromSeconds(20));
        await fixture.Page.EvaluateAsync("location.hash = 'x'");

        (await navigated).Should().BeTrue();
        endedBefore.Should().Equal([false, false], "the wait ends after popstate and hashchange");
    }

    [Test]
    [Combinatorial]
    public async Task TheWaitForANavigationEndsWhateverTheListenersDo(
        [Values("", NavigationApi)] string setup,
        [Values("addEventListener('popstate', () => { throw new Error('x') })", "addEventListener('hashchange', () => { throw new Error('x') })",
            "addEventListener('popstate', () => { for (;;) { } })", "addEventListener('hashchange', () => { for (;;) { } })",
            "addEventListener('popstate', () => { location.href = '/next' })")] string listener)
    {
        await using var fixture = await LoopbackPage.CreateAsync(
            server => server.MapHtml("/app", "<title>app</title>").MapHtml("/next", "<title>next</title>"),
            configureBrowser: static options => options.LimitTasksByWork());
        await fixture.Page.NavigateAsync(fixture.Url("/app"));
        await fixture.Page.EvaluateAsync(setup + listener + "; void 0");

        var navigated = fixture.Page.WaitForNavigationAsync(TimeSpan.FromSeconds(20));
        // A listener that a limit stops can fail this request as well.
        await Caught.ExceptionAsync(() => fixture.Page.EvaluateAsync("setTimeout(() => { location.hash = 'x' }); void 0"));

        (await navigated).Should().BeTrue();
    }

    /// <summary>
    /// Every move fires <c>popstate</c> inside the call, so a listener that moves again nests. A limit that stops it deep down has
    /// to unwind without a handler per level that keeps the stack.
    /// </summary>
    [Test]
    [Combinatorial]
    public async Task ALimitStopsAListenerThatMovesAgainAndAgain([Values("", NavigationApi)] string setup, [Values] bool statements)
    {
        await using var fixture = await LoopbackPage.CreateAsync(
            server => server.MapHtml("/app", "<title>app</title>"),
            configureBrowser: options =>
            {
                if (statements) options.ConfigureEngine(o => o.LimitStatements(3000));
                else options.LimitTasksByWork();
            });
        await fixture.Page.NavigateAsync(fixture.Url("/app"));
        await fixture.Page.EvaluateAsync(setup + "window.n = 0; window.again = () => { location.hash = 'd' + ++n }; addEventListener('popstate', again); void 0");

        var navigated = fixture.Page.WaitForNavigationAsync(TimeSpan.FromSeconds(20));
        await Caught.ExceptionAsync(() => fixture.Page.EvaluateAsync("again()"));

        (await navigated).Should().BeTrue();
        (await fixture.Page.EvaluateAsync<int>("removeEventListener('popstate', again); n")).Should().BeGreaterThan(20);
        await fixture.NavigateByScriptAsync("location.hash = 'usable'");
        fixture.Page.Url.Should().Be(fixture.Url("/app#usable"));
    }

    /// <summary>The <c>hashchange</c> of a move does not end a wait that began after the move.</summary>
    [TestCase("")]
    [TestCase(NavigationApi)]
    public async Task AWaitThatBeginsAfterTheMoveDoesNotEndWithItsHashchange(string setup)
    {
        await using var fixture = await LoadedAsync(setup);

        var navigated = await fixture.Page.RunOnLoopAsync(engine =>
        {
            engine.Evaluate("location.hash = 'x'");
            return fixture.Page.WaitForNavigationAsync(TimeSpan.FromMilliseconds(500));
        });

        (await navigated).Should().BeFalse();
        (await fixture.Page.EvaluateAsync<string>("seen.at(-1)")).Should().Be("hashchange:>#x");
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/browsing-the-web.html#navigate returns while the unload counter of the document is
    /// above zero.
    /// </summary>
    [Test]
    [Combinatorial]
    public async Task ADocumentThatIsLeftDoesNotMoveToAFragment(
        [Values("", NavigationApi)] string setup,
        [Values("beforeunload", "pagehide", "unload")] string type,
        [Values("location.hash = '#x'", "link.click()")] string move)
    {
        await using var fixture = await LoadedAsync(setup);
        fixture.Server.MapHtml("/next", "<title>next</title>");
        await fixture.Page.EvaluateAsync($"addEventListener('{type}', () => {{ {move}; sessionStorage.setItem('hash', '[' + location.hash + ']') }}); void 0");

        await fixture.Page.NavigateAsync(fixture.Url("/next"));

        (await fixture.Page.EvaluateAsync<string>("sessionStorage.getItem('hash') + history.length")).Should().Be("[]2");
        (await fixture.Page.GoBackAsync(TimeSpan.FromSeconds(10))).Should().BeTrue();
        fixture.Page.Url.Should().Be(fixture.Url("/app"));
    }

    [Test]
    [Combinatorial]
    public async Task ADocumentThatIsLeftStartsNoNavigation(
        [Values("", NavigationApi)] string setup,
        [Values("beforeunload", "pagehide", "unload")] string type,
        [Values("location.href = '/other'", "location.assign('/other')", "location.reload()", "get.submit()", "post.submit()", "other.click()")] string move)
    {
        await using var fixture = await LoadedAsync(setup,
            "<a id=other href='/other'>other</a><form id=get action='/other'></form><form id=post action='/other' method=post></form>");
        fixture.Server.MapHtml("/next", "<title>next</title>").MapHtml("/other", "<title>other</title>");
        await fixture.Page.EvaluateAsync($"addEventListener('{type}', () => {{ {move} }}); void 0");

        await fixture.Page.NavigateAsync(fixture.Url("/next"));
        (await fixture.Page.WaitForNavigationAsync(TimeSpan.FromMilliseconds(300))).Should().BeFalse();

        fixture.Page.Url.Should().Be(fixture.Url("/next"));
        fixture.Server.Received.Should().NotContain(r => r.Path == "/other");
        fixture.Server.Received.Count(r => r.Path == "/app").Should().Be(1);
        fixture.Page.Errors.Should().BeEmpty();
    }

    /// <summary>A document that stays, because its <c>beforeunload</c> asked for that, moves again.</summary>
    [Test]
    public async Task ADocumentThatStaysMovesToAFragmentAgain()
    {
        await using var fixture = await LoadedAsync("");
        await fixture.Page.EvaluateAsync("onbeforeunload = e => { e.preventDefault() }; void 0");
        (await Caught.ExceptionAsync(() => fixture.Page.NavigateAsync(fixture.Url("/next"), new NavigationOptions { AllowCancel = true })))
            .Should().BeOfType<NavigationFailedException>();

        await fixture.Page.EvaluateAsync("location.hash = 'x'");

        fixture.Page.Url.Should().Be(fixture.Url("/app#x"));
    }

    [TestCase("")]
    [TestCase(NavigationApi)]
    public async Task ANavigationOfTheHostToTheSameFragmentAddsNoEntry(string setup)
    {
        await using var fixture = await LoadedAsync(setup);

        await fixture.Page.NavigateAsync(fixture.Url("/app#x"));
        await fixture.Page.NavigateAsync(fixture.Url("/app#x"));

        (await fixture.Page.EvaluateAsync<int>("history.length")).Should().Be(2);
    }
}
