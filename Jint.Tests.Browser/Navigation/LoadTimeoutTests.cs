#nullable enable
using Jint.Browser;

namespace Jint.Tests.Browser.Navigation;

/// <summary><see cref="NavigationOptions.Timeout"/> also ends the load of a document that never finishes.</summary>
public sealed class LoadTimeoutTests
{
    /// <summary>Each <c>load</c> event of a style sheet adds the next one before the document has given up waiting for it.</summary>
    private const string Endless = """
        <title>endless</title>
        <script>
          function next() { const style = document.createElement('style'); style.textContent = 'p {}'; style.onload = () => { style.remove(); next(); }; document.head.append(style); }
          next();
          window.log = [];
          addEventListener('load', () => log.push('load'));
        </script>
        """;

    /// <summary>Each <c>load</c> event of the style sheet changes its text, which makes it load again.</summary>
    private const string EndlessText = """
        <title>endless</title>
        <style>p {}</style>
        <script>
          const style = document.querySelector('style');
          let changes = 0;
          style.onload = () => { style.textContent = 'p { order: ' + ++changes + ' }'; };
          style.onload();
          window.log = [];
          addEventListener('load', () => log.push('load'));
        </script>
        """;

    // Also covers the fetch and the start of the document, on a slow machine too.
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan Ceiling = TimeSpan.FromSeconds(30);

    private static async Task<LoopbackPage> CreateAsync(string html = Endless)
    {
        var fixture = await LoopbackPage.CreateAsync(server => server.MapHtml("/", html).MapHtml("/fine", "<title>fine</title>"));

        // The first navigation of a process takes longest, so it is not the one with the limit.
        await fixture.Page.NavigateAsync(fixture.Url("/fine"));
        return fixture;
    }

    [TestCase(Endless, TestName = "TheCallFailsAndLaterCallsRun(the next style)")]
    [TestCase(EndlessText, TestName = "TheCallFailsAndLaterCallsRun(the text of the style)")]
    public async Task TheCallFailsAndLaterCallsRun(string html)
    {
        await using var fixture = await CreateAsync(html);
        var page = fixture.Page;

        var loading = page.NavigateAsync(fixture.Url("/"), new NavigationOptions { Timeout = Limit });
        SpinWait.SpinUntil(() => page.Url == fixture.Url("/"), Ceiling).Should().BeTrue();
        var behind = page.EvaluateAsync<string>("document.title + document.readyState + log");

        (await Caught.ExceptionAsync(() => loading.WaitAsync(Ceiling)))
            .Should().BeOfType<NavigationFailedException>().Which.TimedOut.Should().BeTrue();
        (await behind.WaitAsync(Ceiling)).Should().Be("endlesscomplete");
        page.Url.Should().Be(fixture.Url("/"));
        await page.NavigateAsync(fixture.Url("/fine")).WaitAsync(Ceiling);
        (await page.TitleAsync()).Should().Be("fine");
        page.Errors.Should().BeEmpty();
    }

    [TestCase(WaitUntilState.Commit)]
    [TestCase(WaitUntilState.DomContentLoaded)]
    public async Task ALoadThatGoesOnAfterTheCallStopsToo(WaitUntilState until)
    {
        await using var fixture = await CreateAsync();
        var page = fixture.Page;

        await page.NavigateAsync(fixture.Url("/"), new NavigationOptions { Timeout = Limit, WaitUntil = until }).WaitAsync(Ceiling);

        (await page.EvaluateAsync<string>("document.readyState + log").WaitAsync(Ceiling)).Should().Be("complete");
        SpinWait.SpinUntil(() => page.Errors.Count != 0, Ceiling).Should().BeTrue();
        page.Errors.Should().ContainSingle().Which.Message.Should().Contain("did not finish loading in time");
    }

    /// <summary>The page has left before the limit, and the script that navigates runs until after it.</summary>
    [Test]
    public async Task ALoadThatThePageHasLeftDoesNotTimeOut()
    {
        await using var fixture = await CreateAsync($$"""
            <script>
              location.href = '/fine';
              for (const start = performance.now(); performance.now() - start < {{Limit.TotalMilliseconds + 200}};) { }
            </script>
            <script src=/never.js></script>
            """);
        var page = fixture.Page;

        await page.NavigateAsync(fixture.Url("/"), new NavigationOptions { Timeout = Limit }).WaitAsync(Ceiling);

        (await page.WaitForAsync("document.title === 'fine'", Ceiling)).Should().BeTrue();
        fixture.Server.Received.Should().NotContain(request => request.Path == "/never.js");
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task ACallThatStillWaitsForItsPhaseFails()
    {
        var hold = new ResponseHold();
        await using var fixture = await CreateAsync();
        fixture.Server
            .MapHtml("/held", "<title>held</title><script src=/script></script>")
            .Map("/script", _ => LoopbackResponse.Script("").HeldBy(hold, headers: true));
        try
        {
            var options = new NavigationOptions { Timeout = Limit, WaitUntil = WaitUntilState.DomContentLoaded };

            (await Caught.ExceptionAsync(() => fixture.Page.NavigateAsync(fixture.Url("/held"), options).WaitAsync(Ceiling)))
                .Should().BeOfType<NavigationFailedException>().Which.TimedOut.Should().BeTrue();

            (await fixture.Page.TitleAsync()).Should().Be("held");
        }
        finally
        {
            hold.Release();
        }
    }
}
