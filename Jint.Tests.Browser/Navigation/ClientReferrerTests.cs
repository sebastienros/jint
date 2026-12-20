using Jint.Browser;

namespace Jint.Tests.Browser.Navigation;

/// <summary>
/// https://w3c.github.io/webappsec-referrer-policy/#determine-requests-referrer, "client": a script's request
/// starts from its document's own URL — not from <c>document.referrer</c>, the document it was reached from.
/// </summary>
/// <remarks>
/// Under the default <c>strict-origin-when-cross-origin</c> every request here is same-origin, so the whole URL
/// travels and the header names exactly which document the engine thought the request came from.
/// </remarks>
public sealed class ClientReferrerTests
{
    private const string Xhr =
        """
        (function (path) {
          return new Promise(function (resolve) {
            var request = new XMLHttpRequest();
            request.onloadend = function () { resolve('done'); };
            request.open('GET', path);
            request.send();
          });
        })
        """;

    [Test]
    public async Task AScriptRequestSendsItsOwnDocumentRatherThanThePreviousOne()
    {
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .Map("/api", _ => LoopbackResponse.Text("ok"))
            .MapHtml("/one.html", "<title>one</title>")
            .MapHtml("/two.html", "<title>two</title>"));

        await fixture.Page.NavigateAsync(fixture.Url("/one.html"));
        await fixture.Page.EvaluateAndAwaitAsync<string>("fetch('/api?from=fetch-one').then(function (r) { return r.text(); })");
        await fixture.Page.EvaluateAndAwaitAsync<string>(Xhr + "('/api?from=xhr-one')");

        await fixture.Page.NavigateAsync(fixture.Url("/two.html"));
        await fixture.Page.EvaluateAndAwaitAsync<string>("fetch('/api?from=fetch-two').then(function (r) { return r.text(); })");
        await fixture.Page.EvaluateAndAwaitAsync<string>(Xhr + "('/api?from=xhr-two')");

        RefererOf(fixture, "from=fetch-one").Should().Be(fixture.Url("/one.html"), "the first page was reached from nowhere, but it is still a document");
        RefererOf(fixture, "from=xhr-one").Should().Be(fixture.Url("/one.html"));
        RefererOf(fixture, "from=fetch-two").Should().Be(fixture.Url("/two.html"), "the document making the request, not the one before it");
        RefererOf(fixture, "from=xhr-two").Should().Be(fixture.Url("/two.html"));

        (await fixture.Page.EvaluateAsync<string>("document.referrer"))
            .Should().Be(fixture.Url("/one.html"), "document.referrer is still where the document came from");
        fixture.Page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task PushStateMovesTheReferrerWithTheDocumentsUrl()
    {
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .Map("/api", _ => LoopbackResponse.Text("ok"))
            .MapHtml("/one.html", "<title>one</title>"));

        await fixture.Page.NavigateAsync(fixture.Url("/one.html"));
        await fixture.Page.EvaluateAndAwaitAsync<string>(
            "history.pushState(null, '', '/moved.html'); fetch('/api?from=moved').then(function (r) { return r.text(); })");

        RefererOf(fixture, "from=moved").Should().Be(fixture.Url("/moved.html"));
    }

    /// <summary>
    /// An <c>EventSource</c> request keeps the default "client" referrer too, and asks for it per connection,
    /// so the reconnect after a <c>pushState</c> refers from where the document has moved.
    /// </summary>
    [Test]
    public async Task AnEventSourceRefersFromItsDocumentAndAReconnectFromWhereItMoved()
    {
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .Map("/events", _ => LoopbackResponse.Bytes("retry: 10\ndata: one\n\n", "text/event-stream"))
            .MapHtml("/one.html", "<title>one</title>"));

        await fixture.Page.NavigateAsync(fixture.Url("/one.html"));
        await fixture.Page.EvaluateAsync(
            """
            window.opened = 0;
            window.source = new EventSource('/events');
            source.onopen = function () { if (++opened === 1) history.pushState(null, '', '/moved.html'); };
            """);
        (await fixture.Page.WaitForAsync("opened >= 2", TimeSpan.FromSeconds(10))).Should().BeTrue();
        await fixture.Page.EvaluateAsync("source.close()");

        fixture.Server.Received.Where(received => received.Path == "/events").Take(2).Select(received => received.Header("Referer"))
            .Should().Equal(fixture.Url("/one.html"), fixture.Url("/moved.html"));
        fixture.Page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task ADocumentWithAnOpaqueOriginSendsNoReferrer()
    {
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .Map("/api", _ => LoopbackResponse.Text("ok"))
            .MapHtml("/one.html", "<title>one</title>"));

        // Reached from an http document, so a referrer computed from where it came from would be that one.
        await fixture.Page.NavigateAsync(fixture.Url("/one.html"));
        await fixture.Page.NavigateAsync("data:text/html,<title>opaque</title>");
        await fixture.Page.EvaluateAndAwaitAsync<string>(
            "fetch('" + fixture.Url("/api?from=opaque") + "').then(function () { return 'sent'; }, function () { return 'refused'; })");

        var request = fixture.Server.Received.Single(received => received.Query == "from=opaque");
        request.Header("Referer").Should().BeNull("a document with an opaque origin has no referrer to send");
    }

    [Test]
    public async Task AFrameSendsItsOwnDocumentAndASrcdocFrameItsContainers()
    {
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .Map("/api", _ => LoopbackResponse.Text("ok"))
            .MapHtml("/frames/child.html", "<p>child</p>")
            .MapHtml(
                "/a/page.html",
                """<iframe id="src" src="/frames/child.html"></iframe><iframe id="doc" srcdoc="<p>inline</p>"></iframe>"""));

        await fixture.Page.NavigateAsync(fixture.Url("/a/page.html"), new NavigationOptions { WaitUntil = WaitUntilState.Load });
        await fixture.Page.EvaluateAndAwaitAsync<string>(
            """
            Promise.all([
              document.getElementById('src').contentWindow.fetch('/api?from=src'),
              document.getElementById('doc').contentWindow.fetch('/api?from=srcdoc')
            ]).then(function () { return 'done'; })
            """);

        RefererOf(fixture, "from=src").Should().Be(fixture.Url("/frames/child.html"));
        RefererOf(fixture, "from=srcdoc").Should().Be(fixture.Url("/a/page.html"), "a srcdoc document refers as its container");
    }

    private static string? RefererOf(LoopbackPage fixture, string query)
        => fixture.Server.Received.Single(received => received.Path == "/api" && received.Query == query)
            .Header("Referer");
}
