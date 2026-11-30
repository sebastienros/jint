using Jint.Browser;
using Jint.WebApi;

namespace Jint.Tests.Browser.Navigation;

/// <summary>
/// A page's script is not the user: it may not set the headers only a user agent sets, and it may not read a
/// <c>Set-Cookie</c> — https://fetch.spec.whatwg.org/#forbidden-request-header and
/// https://fetch.spec.whatwg.org/#forbidden-response-header-name — over a real socket, for <c>fetch</c>,
/// <c>XMLHttpRequest</c> and a worker.
/// </summary>
/// <remarks>
/// Core fetch leaves both lists to its host, because server-side those headers are exactly what a script
/// needs; these pin that a page engine is held to them. Reading an <c>HttpOnly</c> cookie's value off
/// <c>response.headers</c> was the shape of the defect: the jar hid it from <c>document.cookie</c> while the
/// response handed it over.
/// </remarks>
public sealed class ForbiddenHeaderTests
{
    private const string Login = "session=s3cret; Path=/; HttpOnly";

    [Test]
    public async Task FetchNeverShowsScriptASetCookieButTheJarStillStoresIt()
    {
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/index.html", "<title>index</title>")
            .Map("/login", _ => LoopbackResponse.Text("in").With("Set-Cookie", Login).With("Set-Cookie2", "legacy=1").With("X-Visible", "yes"))
            .Map("/next", _ => LoopbackResponse.Text("next")));

        await fixture.Page.NavigateAsync(fixture.Url("/index.html"));

        var seen = await fixture.Page.EvaluateAndAwaitAsync<string>(
            """
            (async () => {
              const r = await fetch('/login');
              const names = [...r.headers].map(([n]) => n);
              return [r.headers.get('set-cookie'), r.headers.get('set-cookie2'), r.headers.getSetCookie().length,
                      r.headers.has('set-cookie'), names.some(n => n.startsWith('set-cookie')), r.headers.get('x-visible')].join('|');
            })()
            """);

        seen.Should().Be("||0|false|false|yes", "script never reads a Set-Cookie, HttpOnly or not");
        (await fixture.Page.EvaluateAsync<string>("document.cookie")).Should().NotContain("s3cret");

        await fixture.Page.EvaluateAndAwaitAsync<string>("fetch('/next').then(r => r.text())");
        fixture.Server.Received.Last(r => r.Path == "/next").Header("Cookie")
            .Should().Be("session=s3cret", "the response's cookie still reached the jar, and the wire still carries it");
    }

    [Test]
    public async Task AManualRedirectAndAClonedResponseShowNoSetCookieEither()
    {
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/index.html", "<title>index</title>")
            .Map("/hop", _ => LoopbackResponse.Redirect(302, "/index.html").With("Set-Cookie", Login))
            .Map("/login", _ => LoopbackResponse.Text("in").With("Set-Cookie", Login)));

        await fixture.Page.NavigateAsync(fixture.Url("/index.html"));

        var seen = await fixture.Page.EvaluateAndAwaitAsync<string>(
            """
            (async () => {
              const manual = await fetch('/hop', { redirect: 'manual' });
              const cloned = (await fetch('/login')).clone();
              return String(manual.headers.get('set-cookie')) + '|' + String(cloned.headers.get('set-cookie'));
            })()
            """);

        seen.Should().Be("null|null");
    }

    [Test]
    public async Task TheCacheApiNeverHandsScriptASetCookieEither()
    {
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/index.html", "<title>index</title>")
            .Map("/login", _ => LoopbackResponse.Text("in").With("Set-Cookie", Login)));

        await fixture.Page.NavigateAsync(fixture.Url("/index.html"));

        var seen = await fixture.Page.EvaluateAndAwaitAsync<string>(
            """
            (async () => {
              const cache = await caches.open('c');
              await cache.add('/login');
              await cache.put('/put', await fetch('/login'));
              const added = await cache.match('/login');
              const put = await cache.match('/put');
              return String(added.headers.get('set-cookie')) + '|' + String(put.headers.get('set-cookie'));
            })()
            """);

        seen.Should().Be("null|null");
    }

    [Test]
    public async Task ACacheEntryAHostStoredIsHeldToBothListsWhenScriptReadsIt()
    {
        // The provider is a host seam: a store shared with a server-side engine, or written before the lists
        // were enforced, can hold headers a page's script must neither read nor resend.
        var provider = new InMemoryCacheStorageProvider();
        await using var fixture = await LoopbackPage.CreateAsync(
            server => server.MapHtml("/index.html", "<title>index</title>"),
            configureContext: options => options.StoragePartition = new SingleCachePartition(provider));
        await fixture.Page.NavigateAsync(fixture.Url("/index.html"));

        provider.Open("c").Write(new CacheWrite(
            [],
            [
                new CacheEntry(
                    new CachedRequest(fixture.Url("/stored").ToString(), "GET", [new CachedHeader("cookie", "session=s3cret"), new CachedHeader("x-kept", "1")]),
                    new CachedResponse(200, "OK", [new CachedHeader("set-cookie", Login), new CachedHeader("x-visible", "yes")], null, fixture.Url("/stored").ToString(), false)),
            ]));

        var seen = await fixture.Page.EvaluateAndAwaitAsync<string>(
            """
            (async () => {
              const cache = await caches.open('c');
              const response = await cache.match('/stored');
              const [request] = await cache.keys();
              return [response.headers.get('set-cookie'), response.headers.get('x-visible'),
                      request.headers.get('cookie'), request.headers.get('x-kept')].map(String).join('|');
            })()
            """);

        seen.Should().Be("null|yes|null|1");
    }

    [Test]
    public async Task XmlHttpRequestNeverShowsScriptASetCookie()
    {
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/index.html", "<title>index</title>")
            .Map("/login", _ => LoopbackResponse.Text("in").With("Set-Cookie", Login).With("X-Visible", "yes")));

        await fixture.Page.NavigateAsync(fixture.Url("/index.html"));

        var seen = await fixture.Page.EvaluateAndAwaitAsync<string>(
            """
            new Promise(resolve => {
              const xhr = new XMLHttpRequest();
              xhr.open('GET', '/login');
              xhr.onload = () => resolve(String(xhr.getResponseHeader('Set-Cookie')) + '|' + xhr.getAllResponseHeaders());
              xhr.send();
            })
            """);

        seen.Should().StartWith("null|");
        seen.Should().NotContainEquivalentOf("set-cookie");
        seen.Should().NotContain("s3cret");
        seen.Should().Contain("x-visible: yes");
    }

    [Test]
    public async Task FetchCannotPutAForbiddenRequestHeaderOnTheWire()
    {
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/index.html", "<title>index</title>")
            .Map("/api", _ => LoopbackResponse.Text("ok")));

        await fixture.Page.NavigateAsync(fixture.Url("/index.html"));

        await fixture.Page.EvaluateAndAwaitAsync<string>(
            """
            fetch('/api', {
              method: 'POST',
              body: 'x',
              headers: {
                'Host': 'admin.internal',
                'Cookie': 'session=forged',
                'Origin': 'https://attacker.example',
                'Referer': 'https://attacker.example/',
                'Sec-Fetch-Site': 'same-origin',
                'Proxy-Authorization': 'Basic Zm9vOmJhcg==',
                'X-HTTP-Method-Override': 'TRACE',
                'X-Allowed': 'kept',
              },
            }).then(r => r.text())
            """);

        var sent = fixture.Server.Received.Single(r => r.Path == "/api");
        var origin = fixture.Server.Origin;

        sent.Header("Host").Should().Be(origin["http://".Length..], "Host is the user agent's, never the page's");
        sent.Header("Cookie").Should().BeNull("the page has no cookie, and it cannot forge one");
        sent.Header("Origin").Should().Be(origin, "the engine's own Origin, not the script's");
        sent.Header("Referer").Should().NotContain("attacker", "a Referer is the engine's to compute");
        sent.Header("Sec-Fetch-Site").Should().BeNull();
        sent.Header("Proxy-Authorization").Should().BeNull();
        sent.Header("X-HTTP-Method-Override").Should().BeNull("an override naming a forbidden method is itself forbidden");
        sent.Header("X-Allowed").Should().Be("kept");
    }

    [Test]
    public async Task TheRequestAndResponseGuardsDropForbiddenNamesWithoutAnError()
    {
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/index.html", "<title>index</title>"));

        await fixture.Page.NavigateAsync(fixture.Url("/index.html"));

        var seen = await fixture.Page.EvaluateAsync<string>(
            """
            (() => {
              const request = new Request('/x', { headers: { host: 'admin.internal', 'x-a': '1' } });
              request.headers.append('cookie', 'a=b');
              request.headers.set('sec-anything', '1');
              request.headers.append('x-http-method', 'GET');
              const response = new Response('', { headers: { 'set-cookie': 'a=b', 'x-b': '2' } });
              response.headers.append('set-cookie2', 'c=d');
              const free = new Headers({ host: 'h', 'set-cookie': 'a=b' });
              return [request.headers.has('host'), request.headers.has('cookie'), request.headers.has('sec-anything'),
                      request.headers.get('x-http-method'), request.headers.get('x-a'),
                      response.headers.has('set-cookie'), response.headers.has('set-cookie2'), response.headers.get('x-b'),
                      free.has('host'), free.has('set-cookie')].join('|');
            })()
            """);

        seen.Should().Be(
            "false|false|false|GET|1|false|false|2|true|true",
            "the request and response guards drop the forbidden names; a bare Headers has no guard to drop them");
    }

    [Test]
    public async Task XmlHttpRequestCannotPutAForbiddenRequestHeaderOnTheWire()
    {
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/index.html", "<title>index</title>")
            .Map("/api", _ => LoopbackResponse.Text("ok")));

        await fixture.Page.NavigateAsync(fixture.Url("/index.html"));

        await fixture.Page.EvaluateAndAwaitAsync<string>(
            """
            new Promise(resolve => {
              const xhr = new XMLHttpRequest();
              xhr.open('GET', '/api');
              xhr.setRequestHeader('Host', 'admin.internal');
              xhr.setRequestHeader('Cookie', 'session=forged');
              xhr.setRequestHeader('Sec-Fetch-Dest', 'document');
              xhr.setRequestHeader('X-Allowed', 'kept');
              xhr.onloadend = () => resolve('done');
              xhr.send();
            })
            """);

        var sent = fixture.Server.Received.Single(r => r.Path == "/api");
        sent.Header("Host").Should().Be(fixture.Server.Origin["http://".Length..]);
        sent.Header("Cookie").Should().BeNull();
        sent.Header("Sec-Fetch-Dest").Should().BeNull();
        sent.Header("X-Allowed").Should().Be("kept");
    }

    [Test]
    public async Task AWorkerIsHeldToTheSameLists()
    {
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .Map(
                "/worker.js",
                _ => LoopbackResponse.Bytes(
                    """
                    self.addEventListener('message', function () {
                      fetch('/api', { headers: { 'Host': 'admin.internal', 'X-Allowed': 'kept' } })
                        .then(function (r) { self.postMessage(String(r.headers.get('set-cookie')) + '|' + r.headers.getSetCookie().length); })
                        .catch(function (e) { self.postMessage('failed: ' + e.message); });
                    });
                    """,
                    "text/javascript"))
            .Map("/api", _ => LoopbackResponse.Text("ok").With("Set-Cookie", Login))
            .MapHtml(
                "/index.html",
                """
                <script>
                  window.replies = [];
                  var worker = new Worker('/worker.js', { type: 'module' });
                  worker.addEventListener('message', function (e) { window.replies.push(e.data); });
                  worker.postMessage('go');
                </script>
                """));

        await fixture.Page.NavigateAsync(fixture.Url("/index.html"));
        (await fixture.Page.WaitForAsync("() => window.replies.length > 0", null, TimeSpan.FromSeconds(10))).Should().BeTrue();

        (await fixture.Page.EvaluateAsync<string>("window.replies[0]")).Should().Be("null|0");

        var sent = fixture.Server.Received.Single(r => r.Path == "/api");
        sent.Header("Host").Should().Be(fixture.Server.Origin["http://".Length..]);
        sent.Header("X-Allowed").Should().Be("kept");
    }

    private sealed class SingleCachePartition(InMemoryCacheStorageProvider provider) : StoragePartitionProvider
    {
        public override StorageProvider? GetLocalStorage(string origin) => null;
        public override CacheStorageProvider? GetCacheStorage(string origin) => provider;
    }
}
