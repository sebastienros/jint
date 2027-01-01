using System.Collections.Concurrent;
using Jint.Browser;

namespace Jint.Tests.Browser.Navigation;

using Browser = global::Jint.Browser.Browser;

/// <summary>
/// https://fetch.spec.whatwg.org/#port-blocking for the loads a page makes for itself (a navigation, a
/// subresource, a worker's <c>importScripts</c>), and the one switch that covers them and the page's script:
/// <c>Options.WebApi.Fetch.BlockBadPorts</c>, set through <c>BrowserOptions.ConfigureEngine</c>.
/// </summary>
/// <remarks>A route answers every request, so no socket is opened and nothing has to listen on a port.</remarks>
public sealed class BadPortTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private const string Page = "http://127.0.0.1:8080/";

    [Test]
    public async Task APageLoadsNothingFromABadPort()
    {
        await using var browser = new Browser();
        var (page, requested) = await OpenAsync(browser);

        var navigate = () => page.NavigateAsync("http://127.0.0.1:6000/");
        (await navigate.Should().ThrowAsync<NavigationFailedException>()).WithMessage("*Port 6000*BlockBadPorts*");

        await page.NavigateAsync(Page);
        (await page.WaitForAsync("window.worker !== undefined && window.fetched !== undefined", Wait)).Should().BeTrue();

        (await page.EvaluateAsync<string>("[String(window.classic), window.fetched, window.worker].join(' | ')"))
            .Should().Be("undefined | TypeError | NetworkError TypeError");
        requested.Should().NotContain(url => url.Contains(":25/") || url.Contains(":6000/"));

        // Each of them is listed as not fetched, with the reason: the navigation, the page's script, the worker's
        // import, and the fetch that both make.
        page.Requests.Where(r => r.NotFetchedReason is { } reason && reason.Contains("BlockBadPorts"))
            .Select(r => r.Url)
            .Should().BeEquivalentTo("http://127.0.0.1:6000/", "http://127.0.0.1:25/classic.js", "http://127.0.0.1:25/imported.js",
                "http://127.0.0.1:25/data", "http://127.0.0.1:25/data");
    }

    [Test]
    public async Task AHostThatTurnsItOffLoadsFromTheSamePorts()
    {
        await using var browser = new Browser(new BrowserOptions().ConfigureEngine(options => options.WebApi.Fetch.BlockBadPorts = false));
        var (page, requested) = await OpenAsync(browser);

        (await page.NavigateAsync("http://127.0.0.1:6000/"))!.Ok.Should().BeTrue();

        await page.NavigateAsync(Page);
        (await page.WaitForAsync("window.worker !== undefined && window.fetched !== undefined", Wait)).Should().BeTrue();

        (await page.EvaluateAsync<string>("[String(window.classic), window.fetched, window.worker].join(' | ')"))
            .Should().Be("ran | sent | ran sent");
        requested.Should().Contain("http://127.0.0.1:25/classic.js").And.Contain("http://127.0.0.1:25/imported.js");
    }

    /// <summary>
    /// A cause names the port, the switch and where a redirect led, so script reads none of it: it learns the URL it
    /// asked for, as it does from every browser, and the host learns the rest.
    /// </summary>
    [TestCase("Worker", "http://127.0.0.1:25/imported.js")]
    [TestCase("Worker", "/redirect.js")]
    [TestCase("SharedWorker", "http://127.0.0.1:25/imported.js")]
    [TestCase("SharedWorker", "/redirect.js")]
    public async Task ImportScriptsTellsScriptTheUrlItAskedForAndNoMore(string kind, string asked)
    {
        var post = kind == "Worker" ? "postMessage(outcome);" : "onconnect = e => e.ports[0].postMessage(outcome);";
        await using var fixture = await RedirectingAsync(
            "var outcome = 'imported'; try { importScripts('" + asked + "'); } catch (e) { outcome = e.name + ': ' + e.message; }" + post);

        await fixture.Page.EvaluateAsync(
            "globalThis.outcome = undefined; const w = new " + kind + "('/worker.js');"
            + (kind == "Worker" ? "w" : "w.port") + ".onmessage = e => globalThis.outcome = e.data;");
        (await fixture.Page.WaitForAsync("outcome !== undefined", Wait)).Should().BeTrue();

        var url = new Uri(new Uri(fixture.Url("/worker.js")), asked).AbsoluteUri;
        (await fixture.Page.EvaluateAsync<string>("outcome")).Should().Be($"NetworkError: The script at '{url}' failed to load.");

        await HostLearnsAsync(fixture.Page, PageErrorKind.WorkerError);
        if (kind == "Worker")
        {
            ListedWithTheReason(fixture.Page, url).Should().BeTrue();
        }
    }

    /// <summary>
    /// The <c>error</c> event of a worker whose own script never loaded is a plain <c>Event</c>, which carries nothing.
    /// A classic and a shared worker have to be same-origin, so only a redirect takes them to a bad port.
    /// </summary>
    [TestCase("Worker", "classic", "/redirect.js")]
    [TestCase("Worker", "module", "/redirect.js")]
    [TestCase("Worker", "module", "http://127.0.0.1:25/worker.js")]
    [TestCase("SharedWorker", "classic", "/redirect.js")]
    [TestCase("SharedWorker", "module", "/redirect.js")]
    public async Task AWorkersOwnScriptOnABadPortFiresAPlainError(string kind, string type, string asked)
    {
        await using var fixture = await RedirectingAsync("");

        await fixture.Page.EvaluateAsync(
            $"globalThis.failed = undefined; const w = new {kind}('{asked}', {{ type: '{type}' }});"
            + "w.onerror = e => { e.preventDefault(); failed = e.constructor.name + '|' + e.message; };");
        (await fixture.Page.WaitForAsync("failed !== undefined", Wait)).Should().BeTrue();

        (await fixture.Page.EvaluateAsync<string>("failed")).Should().Be("Event|undefined");

        await HostLearnsAsync(fixture.Page, PageErrorKind.WorkerError);
        if (kind == "Worker")
        {
            ListedWithTheReason(fixture.Page, new Uri(new Uri(fixture.Url("/worker.js")), asked).AbsoluteUri).Should().BeTrue();
        }
    }

    [TestCase("http://127.0.0.1:25/imported.js")]
    [TestCase("/redirect.js")]
    public async Task ImportInAWorkerTellsScriptNothingOfTheCause(string asked)
    {
        await using var fixture = await RedirectingAsync(
            "import('" + asked + "').then(() => postMessage('imported'), e => postMessage(e.name + ': ' + e.message));");

        await fixture.Page.EvaluateAsync(
            "globalThis.outcome = undefined; new Worker('/worker.js', { type: 'module' }).onmessage = e => outcome = e.data;");
        (await fixture.Page.WaitForAsync("outcome !== undefined", Wait)).Should().BeTrue();

        (await fixture.Page.EvaluateAsync<string>("outcome")).Should().EndWith(": Could not load module.");
    }

    [TestCase("http://127.0.0.1:25/nav")]
    [TestCase("/redirect.js")]
    public async Task TheNavigationApiTellsScriptNothingOfTheCause(string asked)
    {
        await using var fixture = await RedirectingAsync("");

        await fixture.Page.EvaluateAsync($$"""
            globalThis.committed = globalThis.finished = globalThis.heard = undefined;
            navigation.onnavigateerror = e => globalThis.heard = e.message + ' ' + e.error.message;
            const result = navigation.navigate('{{asked}}');
            result.committed.catch(e => globalThis.committed = e.name + ': ' + e.message);
            result.finished.catch(e => globalThis.finished = e.name + ': ' + e.message);
            """);
        (await fixture.Page.WaitForAsync("committed !== undefined && finished !== undefined", Wait)).Should().BeTrue();

        (await fixture.Page.EvaluateAsync<string>("committed + ' | ' + finished"))
            .Should().Be("NetworkError: The navigation failed. | NetworkError: The navigation failed.");
        (await fixture.Page.EvaluateAsync<string>("heard"))
            .Should().EndWith("The navigation failed.").And.NotContain("BlockBadPorts").And.NotContain(":25");

        await HostLearnsAsync(fixture.Page, PageErrorKind.ReportedError);
    }

    /// <summary>
    /// A page at <c>/index.html</c> whose <c>/worker.js</c> is <paramref name="worker"/> and whose <c>/redirect.js</c>
    /// answers with a redirect to port 25. The filter lets every loopback port through, so the port is what refuses.
    /// </summary>
    private static async Task<LoopbackPage> RedirectingAsync(string worker)
    {
        var fixture = await LoopbackPage.CreateAsync(
            server => server
                .MapHtml("/index.html", "<title>bad ports</title>")
                .Map("/worker.js", _ => LoopbackResponse.Script(worker))
                .Map("/redirect.js", _ => LoopbackResponse.Redirect(302, "http://127.0.0.1:25/target.js")),
            configureContext: context => context.UrlFilter = static uri => uri.IsLoopback);
        await fixture.Page.NavigateAsync(fixture.Url("/index.html"));
        return fixture;
    }

    /// <summary>
    /// Waits for the page error that says why, which names the port and the switch. A redirect's target is in it too.
    /// </summary>
    private static async Task HostLearnsAsync(Page page, PageErrorKind kind)
    {
        bool Said() => page.Errors.Any(e => e.Kind == kind && e.Message.Contains("BlockBadPorts") && e.Message.Contains(":25/"));

        var deadline = DateTime.UtcNow + Wait;
        while (!Said() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Said().Should().BeTrue("the page's errors were: {0}", string.Join(" | ", page.Errors));
    }

    /// <summary>
    /// Whether the request log has the URL with the reason: as not fetched when the first hop was refused, and as
    /// failed when a redirect was.
    /// </summary>
    private static bool ListedWithTheReason(Page page, string url)
        => page.Requests.Any(r => r.Url == url && (r.NotFetchedReason ?? r.FailureReason ?? "").Contains("BlockBadPorts"));

    /// <summary>
    /// A page whose classic script, <c>fetch</c> and worker each ask port 25 for something, and the addresses
    /// that reached the route.
    /// </summary>
    private static async Task<(Page Page, ConcurrentQueue<string> Requested)> OpenAsync(Browser browser)
    {
        var requested = new ConcurrentQueue<string>();
        var context = await browser.NewContextAsync();
        await context.RouteAsync(static _ => true, request =>
        {
            requested.Enqueue(request.Url.AbsoluteUri);

            var (body, type) = request.Url.AbsolutePath switch
            {
                "/classic.js" => ("window.classic = 'ran';", "text/javascript"),
                "/imported.js" => ("imported = 'ran';", "text/javascript"),
                "/worker.js" => ("""
                    var imported = 'refused';
                    try { importScripts('http://127.0.0.1:25/imported.js'); } catch (e) { imported = e.name; }
                    fetch('http://127.0.0.1:25/data').then(() => 'sent', e => e.name).then(fetched => postMessage(imported + ' ' + fetched));
                    """, "text/javascript"),
                "/data" => ("data", "text/plain"),
                _ => ("""
                    <!doctype html>
                    <script src="http://127.0.0.1:25/classic.js"></script>
                    <script>
                        new Worker('/worker.js').onmessage = e => window.worker = e.data;
                        fetch('http://127.0.0.1:25/data').then(() => 'sent', e => e.name).then(v => window.fetched = v);
                    </script>
                    """, "text/html"),
            };

            return request.FulfillAsync(body: body, contentType: type);
        });

        return (await context.NewPageAsync(), requested);
    }
}
