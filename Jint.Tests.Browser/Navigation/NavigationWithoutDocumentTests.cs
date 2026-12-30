using Jint.Browser;
using Jint.Tests.Browser.DevTools;

namespace Jint.Tests.Browser.Navigation;

/// <summary>
/// A navigation of the page whose answer is no document. The page stays as it is:
/// https://html.spec.whatwg.org/multipage/browsing-the-web.html#attempt-to-populate-the-history-entry's-document
/// </summary>
public sealed class NavigationWithoutDocumentTests
{
    // Longer than any test may take: a wait that only the timeout ends fails the test.
    private static readonly TimeSpan Forever = TimeSpan.FromHours(1);

    [TestCase("/204", "*answered 204*")]
    [TestCase("/205", "*answered 205*")]
    [TestCase("/download", "*is a download*")]
    public async Task ThePageKeepsItsDocument(string path, string message)
    {
        await using var fixture = await CreateAsync();

        var act = async () => await fixture.Page.NavigateAsync(fixture.Url(path));
        var failure = (await act.Should().ThrowAsync<NavigationFailedException>()).WithMessage(message).Which;

        failure.Url.Should().Be(fixture.Url(path));
        failure.TimedOut.Should().BeFalse();
        await AssertUnchangedAsync(fixture);
        fixture.Page.Errors.Should().BeEmpty();
        fixture.Page.Requests.Should().Contain(request => request.Url == fixture.Url(path) && !request.Failed);

        (await fixture.Page.NavigateAsync(fixture.Url("/next")))!.Status.Should().Be(200);
        (await fixture.Page.EvaluateAsync<int>("history.length")).Should().Be(2);
    }

    [Test]
    public async Task AScriptThatNavigatesLeavesAnErrorForADownloadOnly(
        [Values("/204", "/205", "/download")] string path,
        [Values("location = '{0}'", "navigation.navigate('{0}')", "document.getElementById('link').href = '{0}'; document.getElementById('link').click()")] string script)
    {
        await using var fixture = await CreateAsync();

        var navigated = fixture.Page.WaitForNavigationAsync(Forever);
        await fixture.Page.EvaluateAsync("void (() => { " + script.Replace("{0}", path, StringComparison.Ordinal) + " })()");

        (await navigated.WaitAsync(Jint.Tests.TestBudgets.WedgeCeiling)).Should().BeFalse();
        await AssertUnchangedAsync(fixture);
        if (path == "/download") fixture.Page.Errors.Should().ContainSingle().Which.Message.Should().Contain("is a download");
        else fixture.Page.Errors.Should().BeEmpty();
    }

    // As in a browser: neither fulfilled nor rejected, until the next navigation aborts it.
    [TestCase("/204")]
    [TestCase("/download")]
    public async Task ThePromisesOfTheNavigationApiStayPending(string path)
    {
        await using var fixture = await CreateAsync();

        var navigated = fixture.Page.WaitForNavigationAsync(Forever);
        await fixture.Page.EvaluateAsync($$"""
            void (() => {
                navigation.onnavigateerror = e => heard.push(e.error.name);
                const result = navigation.navigate('{{path}}');
                result.committed.then(() => heard.push('committed'), e => heard.push(e.name));
                result.finished.then(() => heard.push('finished'), e => heard.push(e.name));
            })()
            """);
        (await navigated.WaitAsync(Jint.Tests.TestBudgets.WedgeCeiling)).Should().BeFalse();

        (await fixture.Page.EvaluateAsync<string>("heard.join()")).Should().Be("beforeunload");
    }

    [Test]
    public async Task ACallThatNavigatesEnds([Values("/204", "/download")] string path, [Values("click", "tap", "key", "key on link", "mouse", "submit", "back")] string how)
    {
        await using var fixture = await CreateAsync(path);

        if (how == "back")
        {
            // The entry was a document when the page left it.
            await fixture.Page.NavigateAsync(fixture.Url("/changes"));
            await fixture.Page.NavigateAsync(fixture.Url("/next"));
            (await fixture.Page.GoBackAsync(Forever).WaitAsync(Jint.Tests.TestBudgets.WedgeCeiling)).Should().BeFalse();
            fixture.Page.Url.Should().Be(fixture.Url("/next"));
            (await fixture.Page.EvaluateAsync<int>("history.length")).Should().Be(3);
            return;
        }

        await fixture.Page.EvaluateAsync($"document.getElementById('link').href = document.forms[0].action = '{path}'");
        if (how == "submit")
        {
            var act = async () => await fixture.Page.SubmitFormAsync("form").WaitAsync(Jint.Tests.TestBudgets.WedgeCeiling);
            await act.Should().ThrowAsync<NavigationFailedException>();
        }
        else
        {
            // The input has happened, whatever the server answers.
            (await InputAsync(fixture.Page, how).WaitAsync(Jint.Tests.TestBudgets.WedgeCeiling)).Should().BeTrue();
        }

        await AssertUnchangedAsync(fixture);
        fixture.Page.Errors.Should().HaveCount(how != "submit" && path == "/download" ? 1 : 0);
    }

    private static async Task<bool> InputAsync(Page page, string how)
    {
        switch (how)
        {
            case "click":
                return await page.ClickAsync("#link");
            case "tap":
                return await page.TapAsync("#link");
            case "key":
                // Enter in the only field of the form submits it.
                await page.FocusAsync("input");
                return await page.PressAsync("Enter");
            case "key on link":
                await page.FocusAsync("#link");
                return await page.PressAsync("Enter");
            default:
                var box = (await page.BoundingBoxAsync("#link"))!.Value;
                await page.MouseMoveAsync(box.X + (box.Width / 2), box.Y + (box.Height / 2));
                await page.MouseDownAsync();
                await page.MouseUpAsync();
                return true;
        }
    }

    [TestCase("/204")]
    [TestCase("/download")]
    public async Task AClientHearsThatTheNavigationWasAborted(string path)
    {
        using var server = new LoopbackServer();
        Map(server);
        await using var session = await PageSession.CreateAsync(new BrowserContextOptions { UrlFilter = server.Owns });
        var attachment = await session.OpenPageAsync();
        await session.EnablePageAsync(attachment);

        var result = await session.ResultAsync("Page.navigate", $$"""{"url":"{{server.Url(path)}}"}""", attachment);

        result.GetProperty("errorText").GetString().Should().Be("net::ERR_ABORTED");
    }

    private static async Task<LoopbackPage> CreateAsync(string changesTo = "/204")
    {
        // The download is over the limit: its body is not read.
        var fixture = await LoopbackPage.CreateAsync(server => Map(server, changesTo), configureBrowser: options => options.MaxDocumentBytes = 2000);
        await fixture.Page.NavigateAsync(fixture.Url("/"));
        return fixture;
    }

    private static void Map(LoopbackServer server, string changesTo = "/204")
    {
        var asked = 0;
        server
            .Map("/204", static _ => Answer("/204"))
            .Map("/205", static _ => Answer("/205"))
            .Map("/download", static _ => Answer("/download"))
            .Map("/changes", _ => asked++ == 0 ? LoopbackResponse.Html("first") : Answer(changesTo))
            .MapHtml("/next", "next")
            .MapHtml("/", """
                <!doctype html><title>start</title>
                <script>
                    const heard = [];
                    for (const type of ['beforeunload', 'pagehide', 'unload']) addEventListener(type, () => heard.push(type));
                </script>
                <a id=link href="/">link</a><form><input name=a></form>
                """);
    }

    private static LoopbackResponse Answer(string path) => path switch
    {
        "/204" => new LoopbackResponse { Status = 204, Reason = "No Content" },
        "/205" => new LoopbackResponse { Status = 205, Reason = "Reset Content" },
        _ => LoopbackResponse.Html(new string('a', 5000)).With("Content-Disposition", "attachment; filename=a.html"),
    };

    private static async Task AssertUnchangedAsync(LoopbackPage fixture)
    {
        fixture.Page.Url.Should().Be(fixture.Url("/"));
        fixture.Page.Response!.Status.Should().Be(200);
        (await fixture.Page.EvaluateAsync<string>("[document.title, location.pathname, history.length, heard].join()"))
            .Should().Be("start,/,1,beforeunload");
    }
}
