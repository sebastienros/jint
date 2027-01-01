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
            .Should().Be("undefined | TypeError | refused TypeError");
        requested.Should().NotContain(url => url.Contains(":25/") || url.Contains(":6000/"));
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
                    try { importScripts('http://127.0.0.1:25/imported.js'); } catch (e) { }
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
