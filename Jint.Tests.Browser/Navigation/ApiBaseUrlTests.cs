using Jint.Browser;

namespace Jint.Tests.Browser.Navigation;

/// <summary>
/// https://html.spec.whatwg.org/multipage/webappapis.html#api-base-url: what a script's relative URL resolves
/// against is its document's <b>base</b> URL, not the URL the document was loaded from.
/// </summary>
/// <remarks>
/// A Blazor app mounted below a path base is the case that found it: from <c>/studio/sqlite/query</c> under
/// <c>&lt;base href="/studio/"&gt;</c>, <c>blazor.web.js</c> fetches <c>_blazor/initializers</c>, and resolving
/// that against the document's directory asked for a path that does not exist, so no circuit ever started.
/// </remarks>
public sealed class ApiBaseUrlTests
{
    [Test]
    public async Task EveryScriptLaneResolvesAgainstTheBaseElementRatherThanTheDocumentsDirectory()
    {
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .Map("/a/x", _ => LoopbackResponse.Text("from fetch"))
            .Map("/a/xhr", _ => LoopbackResponse.Text("from xhr"))
            .MapHtml(
                "/a/b/page",
                """
                <html><head><base href="/a/"></head><body>
                  <script>
                    window.results = {};
                    fetch('x').then(function (r) { return r.text(); }).then(function (t) { results.fetch = t; });
                    var request = new XMLHttpRequest();
                    request.onload = function () { results.xhr = request.responseText; };
                    request.open('GET', 'xhr');
                    request.send();
                  </script>
                </body></html>
                """));

        await fixture.Page.NavigateAsync(fixture.Url("/a/b/page"), new NavigationOptions { WaitUntil = WaitUntilState.Load });
        (await fixture.Page.WaitForAsync("results.fetch && results.xhr", TimeSpan.FromSeconds(10))).Should().BeTrue();

        (await fixture.Page.EvaluateAsync<string>("results.fetch + '|' + results.xhr")).Should().Be("from fetch|from xhr");
        var origin = fixture.Server.Origin;
        (await fixture.Page.EvaluateAsync<string>(
                """
                (function () {
                  var events = new EventSource('events');
                  var socket = new WebSocket('socket');
                  var urls = [document.baseURI, new Request('r', { referrer: 'ref' }).url, events.url, socket.url];
                  events.close();
                  socket.close();
                  return urls.join('|');
                })()
                """))
            .Should().Be(string.Join('|',
                origin + "/a/",
                origin + "/a/r",
                origin + "/a/events",
                origin.Replace("http:", "ws:", StringComparison.Ordinal) + "/a/socket"));

        fixture.Server.Received.Select(received => received.Path).Should().NotContain(["/a/b/x", "/a/b/xhr"]);
        fixture.Page.Errors.Should().BeEmpty();
    }

    /// <summary>A <c>Request</c> input parses no URL, so the referrer's parse is the only one that asks for the base.</summary>
    [Test]
    public async Task AReferrerInitResolvesAgainstTheBaseElementToo()
    {
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/a/b/page", """<html><head><base href="/a/"></head><body></body></html>"""));

        await fixture.Page.NavigateAsync(fixture.Url("/a/b/page"));

        (await fixture.Page.EvaluateAsync<string>("new Request(new Request('/r'), { referrer: 'ref' }).referrer"))
            .Should().Be(fixture.Url("/a/ref"));
    }

    [Test]
    public async Task PushStateMovesWhatARelativeFetchResolvesAgainst()
    {
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .Map("/two/x", _ => LoopbackResponse.Text("moved"))
            .MapHtml("/one/page", "<html><body></body></html>"));

        await fixture.Page.NavigateAsync(fixture.Url("/one/page"));

        (await fixture.Page.EvaluateAndAwaitAsync<string>(
                """
                (async function () {
                  history.pushState(null, '', '/two/page');
                  var response = await fetch('x');
                  return response.url + '|' + await response.text();
                })()
                """))
            .Should().Be(fixture.Url("/two/x") + "|moved");

        fixture.Server.Received.Select(received => received.Path).Should().NotContain("/one/x");
    }

    [Test]
    public async Task AFrameResolvesAgainstItsOwnDocumentRatherThanThePages()
    {
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .Map("/frames/y", _ => LoopbackResponse.Text("frame"))
            .MapHtml("/frames/child.html", "<p>frame</p>")
            .MapHtml("/a/b/page", """<html><head><base href="/a/"></head><body><iframe src="/frames/child.html"></iframe></body></html>"""));

        await fixture.Page.NavigateAsync(fixture.Url("/a/b/page"), new NavigationOptions { WaitUntil = WaitUntilState.Load });

        (await fixture.Page.EvaluateAndAwaitAsync<string>(
                """
                (async function () {
                  var frame = document.querySelector('iframe').contentWindow;
                  var response = await frame.fetch('y');
                  return response.url + '|' + await response.text() + '|' + new frame.Request('z').url;
                })()
                """))
            .Should().Be(fixture.Url("/frames/y") + "|frame|" + fixture.Url("/frames/z"));
    }
}
