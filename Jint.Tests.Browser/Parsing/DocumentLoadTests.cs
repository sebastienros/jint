using Jint.Browser;
using Jint.Tests.Browser.Navigation;

namespace Jint.Tests.Browser.Parsing;

/// <summary>
/// What a load is once the parser driver owns it: the readiness transitions, the subresources it fetches and
/// the ones it deliberately does not, and what runs while the parser waits.
/// </summary>
public class DocumentLoadTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    [Test]
    public async Task ADetachedEmbedSourceIsRecordedOnlyWhenReconnected()
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server.MapHtml("/",
            "<embed id='plugin' src='/initial.dat'>"));
        await loopback.Page.NavigateAsync(loopback.Url("/"));
        await loopback.Page.RunOnLoopAsync(engine =>
        {
            var runtime = global::Jint.Browser.Runtime.PageRuntime.Find(engine)!;
            var element = global::Jint.Browser.Dom.DomDocumentReads.ById(runtime.Dom, runtime.Document!, "plugin")!;
            element.ParentNode!.RemoveChild(element);
            element.SetAttribute("src", "/changed.dat");
            runtime.Parser!.CompleteNativeMutation(element);
            engine.SetValue("detachedPlugin", runtime.Dom.WrapNode(element));
            return true;
        });
        loopback.Page.Requests.Should().NotContain(request => request.Url == "/changed.dat");
        await loopback.Page.EvaluateAsync("document.body.append(detachedPlugin)");
        loopback.Page.Requests.Should().ContainSingle(request => request.Url == "/changed.dat"
            && request.NotFetchedReason != null);
        await loopback.Page.EvaluateAsync("document.body.append(detachedPlugin)");
        loopback.Page.Requests.Should().ContainSingle(request => request.Url == "/changed.dat");
        loopback.Server.Received.Should().NotContain(request => request.Path.EndsWith(".dat", StringComparison.Ordinal));
        loopback.Page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task ReadinessMovesFromLoadingToInteractiveToComplete()
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .Map("/d.js", _ => LoopbackResponse.Script("window.states.push('defer@' + document.readyState);"))
            .MapHtml("/", """
                <!doctype html><html><head>
                <script>
                  window.states = ['script@' + document.readyState];
                  document.addEventListener('readystatechange', () => window.states.push('change@' + document.readyState));
                </script>
                <script defer src="/d.js"></script>
                </head><body>done</body></html>
                """));

        await loopback.Page.NavigateAsync(loopback.Url("/"));

        // https://html.spec.whatwg.org/multipage/parsing.html#the-end: "interactive" is set before the
        // deferred scripts run, and "complete" before load fires.
        (await loopback.Page.EvaluateAsync<string>("window.states.join(',')"))
            .Should().Be("script@loading,change@interactive,defer@interactive,change@complete");

        (await loopback.Page.EvaluateAsync("document.readyState")).Should().Be("complete");
    }

    [Test]
    public async Task TimersFireWhileAParserBlockingScriptIsOnItsWay()
    {
        using var ticked = new ManualResetEventSlim();
        await using var loopback = await LoopbackPage.CreateAsync(
            server => server
                .Map("/slow.js", _ =>
                {
                    // The answer waits for the timer rather than for a time, so no machine is too slow for it.
                    // Without a tick it still comes, before the page gives up on the script, and finds none.
                    ticked.Wait(TimeSpan.FromSeconds(20));
                    return LoopbackResponse.Script("window.ticksWhenSlowRan = window.ticks;");
                })
                .MapHtml("/", """
                    <!doctype html><html><head>
                    <script>
                      window.ticks = 0;
                      setInterval(() => { window.ticks++; ticked(); }, 5);
                    </script>
                    <script src="/slow.js"></script>
                    </head><body>done</body></html>
                    """),
            configureBrowser: options => options.ConfigureEngine(
                o => o.Configure(engine => engine.SetValue("ticked", new Action(ticked.Set)))));

        await loopback.Page.NavigateAsync(loopback.Url("/"));

        // First, because a script that never ran leaves no count, which reads as 0 below.
        loopback.Page.Errors.Should().BeEmpty();

        // The loop pumped while the parser waited for the fetch, so the interval ran, as it does in a browser.
        (await loopback.Page.EvaluateAsync<int>("window.ticksWhenSlowRan"))
            .Should().BeGreaterThan(0, "the page loop must keep running timers while a script is fetched");
    }

    [Test]
    public async Task AnExternalStyleSheetIsFetchedAndGetComputedStyleAnswersFromIt()
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .Map("/site.css", _ => LoopbackResponse.Css("#p { color: rgb(1, 2, 3); font-size: 33px; }"))
            .MapHtml("/", """
                <!doctype html><html><head>
                <link rel="stylesheet" href="/site.css">
                </head><body><p id="p">styled</p></body></html>
                """));

        await loopback.Page.NavigateAsync(loopback.Url("/"));

        (await loopback.Page.EvaluateAsync<string>("getComputedStyle(document.getElementById('p')).fontSize"))
            .Should().Be("33px");

        // What matters here is that the sheet was fetched and cascaded at all.
        (await loopback.Page.EvaluateAsync<string>("getComputedStyle(document.getElementById('p')).color"))
            .Should().Contain("1, 2, 3");

        loopback.Page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task TheRequestLogNamesEveryReferenceIncludingTheOnesThePageWouldNotFetch()
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .Map("/app.js", _ => LoopbackResponse.Script("window.ok = true;"))
            .Map("/site.css", _ => LoopbackResponse.Css("body { color: rgb(4, 5, 6); }"))
            .MapHtml("/frame.html", "<!doctype html><html><body>framed</body></html>")
            .Map("/logo.png", _ => LoopbackResponse.Raw(ImageBytes.Png(8, 4), "image/png"))
            .MapHtml("/", """
                <!doctype html><html><head>
                <link rel="stylesheet" href="/site.css">
                <script src="/app.js"></script>
                </head><body>
                <img src="/logo.png">
                <iframe src="/frame.html"></iframe>
                <embed src="/plugin.dat">
                </body></html>
                """));

        await loopback.Page.NavigateAsync(loopback.Url("/"));

        var requests = loopback.Page.Requests;

        loopback.Page.Errors.Should().BeEmpty();
        requests.Should().ContainSingle(r => r.Url.EndsWith("/", StringComparison.Ordinal) && r.Initiator == RequestInitiator.Document);
        requests.Should().ContainSingle(r => r.Url.EndsWith("/app.js", StringComparison.Ordinal)
            && r.Initiator == RequestInitiator.Subresource
            && r.NotFetchedReason == null
            && r.Status == 200);
        requests.Should().ContainSingle(r => r.Url.EndsWith("/site.css", StringComparison.Ordinal)
            && r.Initiator == RequestInitiator.Subresource
            && r.NotFetchedReason == null);

        // An <embed> is still a reference nothing follows: there is no plugin to hand it to. The recorded
        // URL is the raw attribute rather than the resolved one, because the former DOM integration hands the resource
        // loader `new Url(Source)` for this element -- see Jint.Browser/Dom/divergences.md.
        requests.Should().ContainSingle(r => r.Url.EndsWith("plugin.dat", StringComparison.Ordinal)
            && r.NotFetchedReason != null);

        // A frame's document is fetched like any other subresource, because a frame has a document here
        // (#3771); an image is too, because HTML 4.8.4.3's image request is what complete, naturalWidth
        // and the load event are answers about.
        requests.Should().ContainSingle(r => r.Url.EndsWith("/frame.html", StringComparison.Ordinal)
            && r.Initiator == RequestInitiator.Subresource
            && r.NotFetchedReason == null
            && r.Status == 200);
        requests.Should().ContainSingle(r => r.Url.EndsWith("/logo.png", StringComparison.Ordinal)
            && r.Initiator == RequestInitiator.Subresource
            && r.NotFetchedReason == null
            && r.Status == 200);

        // What is recorded as not fetched really was not: the server never saw it.
        loopback.Server.Received.Should().NotContain(request => request.Path == "/plugin.dat");
        loopback.Server.Received.Should().Contain(request => request.Path == "/frame.html");
        loopback.Server.Received.Should().Contain(request => request.Path == "/logo.png");
    }

    [Test]
    public async Task WaitingForDomContentLoadedReturnsAfterTheDeferredScripts()
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .Map("/d.js", _ => LoopbackResponse.Script("window.deferred = true;"))
            .MapHtml("/", """
                <!doctype html><html><head>
                <script defer src="/d.js"></script>
                </head><body>done</body></html>
                """));

        await loopback.Page.NavigateAsync(
            loopback.Url("/"),
            new NavigationOptions { WaitUntil = WaitUntilState.DomContentLoaded });

        // HTML's order, pinned: DOMContentLoaded fires after every deferred script, so a caller that waited
        // for it can read what they did.
        (await loopback.Page.EvaluateAsync<bool>("window.deferred === true")).Should().BeTrue();
        loopback.Page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task ANavigationAScriptStartsDuringTheParseReplacesTheDocumentCleanly()
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/second", "<!doctype html><html><body><p id='second'>second</p></body></html>")
            .MapHtml("/", """
                <!doctype html><html><head>
                <script>location.href = '/second';</script>
                </head><body><p id="first">first</p></body></html>
                """));

        await loopback.Page.NavigateAsync(loopback.Url("/"));

        // The navigation the script asked for waits behind the one that is committing, and then replaces it.
        var arrived = await WaitForAsync(loopback.Page, "document.getElementById('second') !== null");
        arrived.Should().BeTrue("the navigation the parse started should have committed");

        loopback.Page.Url.Should().Be(loopback.Url("/second"));
        loopback.Page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task ThePageSurvivesAScriptThatCannotBeReachedAtAll()
    {
        await using var loopback = await LoopbackPage.CreateAsync(
            server => server.MapHtml("/", """
                <!doctype html><html><head>
                <script src="http://blocked.example/evil.js"></script>
                </head><body><p id="p">still here</p></body></html>
                """));

        await loopback.Page.NavigateAsync(loopback.Url("/"));

        (await loopback.Page.EvaluateAsync("document.getElementById('p').textContent")).Should().Be("still here");
        loopback.Page.Errors.Should().ContainSingle(error => error.Message.Contains("evil.js", StringComparison.Ordinal));
        loopback.Page.Requests.Should().ContainSingle(r => r.Url.Contains("evil.js", StringComparison.Ordinal)
            && r.NotFetchedReason != null);
    }

    private static async Task<bool> WaitForAsync(Page page, string condition)
    {
        var deadline = DateTime.UtcNow + Timeout;

        while (DateTime.UtcNow < deadline)
        {
            if (await page.EvaluateAsync<bool>(condition).ConfigureAwait(false))
            {
                return true;
            }

            await Task.Delay(20).ConfigureAwait(false);
        }

        return false;
    }
}
