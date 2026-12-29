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

    private static async Task<LoopbackPage> LoadedAsync(string setup, string body)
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
            """));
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

    /// <summary>A listener that moves without an end fails as any endless recursion does, and the page goes on.</summary>
    [TestCase("")]
    [TestCase(NavigationApi)]
    public async Task APopstateListenerThatMovesWithoutEndDoesNotEndThePage(string setup)
    {
        await using var fixture = await LoadedAsync(setup);

        await fixture.Page.EvaluateAsync("let n = 0; addEventListener('popstate', () => { location.hash = 'n' + n++; }); try { location.hash = 'x'; } catch { }");
        await fixture.Page.WaitForIdleAsync(TimeSpan.FromSeconds(10));

        (await fixture.Page.EvaluateAsync<double>("1 + 1")).Should().Be(2);
    }
}
