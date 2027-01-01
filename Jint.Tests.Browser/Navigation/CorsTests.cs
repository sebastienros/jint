using System.Security.Cryptography;

namespace Jint.Tests.Browser.Navigation;

/// <summary>
/// The CORS protocol, https://fetch.spec.whatwg.org/#http-cors-protocol, between a page on one loopback origin
/// and a second loopback origin, over real sockets, for <c>fetch</c>, <c>XMLHttpRequest</c> and
/// <c>EventSource</c>.
/// </summary>
/// <remarks>
/// The two servers are both <c>127.0.0.1</c> on different ports, so they are two origins but one cookie host:
/// the jar is port-insensitive, so the page's credentialed request to the other origin really carries the
/// other origin's <c>HttpOnly</c> session — which is the shape of the defect. Before CORS was enforced the page
/// read that authenticated body whole.
/// </remarks>
public sealed class CorsTests
{
    private static async Task<(LoopbackPage Page, LoopbackServer Other)> CreateAsync(Action<LoopbackServer> other)
    {
        var otherServer = new LoopbackServer();
        other(otherServer);

        var page = await LoopbackPage.CreateAsync(
            server => server.MapHtml("/index.html", "<title>a</title>"),
            context => context.UrlFilter = uri => uri.IsLoopback && uri.Scheme == "http");

        await page.Page.NavigateAsync(page.Url("/index.html"));
        return (page, otherServer);
    }

    private static Task<string?> Run(LoopbackPage fixture, string script)
        => fixture.Page.EvaluateAndAwaitAsync<string>(script);

    [Test]
    public async Task ACredentialedCrossOriginReadIsRefusedWithoutTheOtherOriginsConsent()
    {
        var (fixture, other) = await CreateAsync(server => server
            .Map("/login", _ => LoopbackResponse.Text("in").With("Set-Cookie", "session=s3cret; Path=/; HttpOnly"))
            .Map("/account", r => LoopbackResponse.Json("{\"secret\":\"" + (r.Header("Cookie") ?? "") + "\"}")));
        await using var _ = fixture;
        using var __ = other;

        // The victim's session exists in the jar, as it would after the user logged in to the other site.
        fixture.Context.CookieJar.StoreResponseCookies(new Uri(other.Url("/")), ["session=s3cret; Path=/; HttpOnly"]);

        var seen = await Run(fixture, $$"""
            fetch('{{other.Url("/account")}}', { credentials: 'include' })
              .then(r => r.text(), e => 'refused:' + e.name)
            """);

        seen.Should().Be("refused:TypeError", "the other origin sent no Access-Control-Allow-Origin");
        var sent = other.Received.Single(r => r.Path == "/account");
        sent.Header("Origin").Should().Be(fixture.Server.Origin, "a cross-origin GET names its origin, which is what CORS checks against");
    }

    [Test]
    public async Task AnAllowedOriginCanReadAndOnlyTheExposedHeadersReachScript()
    {
        var (fixture, other) = await CreateAsync(server => server
            .Map("/public", r => LoopbackResponse.Json("{\"ok\":true}")
                .With("Access-Control-Allow-Origin", r.Header("Origin") ?? "")
                .With("Access-Control-Expose-Headers", "X-Exposed")
                .With("X-Exposed", "yes")
                .With("X-Hidden", "no")));
        await using var _ = fixture;
        using var __ = other;

        var seen = await Run(fixture, $$"""
            (async () => {
              const r = await fetch('{{other.Url("/public")}}');
              return [r.type, r.status, await r.text(), r.headers.get('content-type'), r.headers.get('x-exposed'),
                      r.headers.get('x-hidden'), r.headers.get('access-control-allow-origin')].join('|');
            })()
            """);

        seen.Should().Be("cors|200|{\"ok\":true}|application/json|yes||");
    }

    [Test]
    public async Task AWildcardDoesNotAllowACredentialedRead()
    {
        var (fixture, other) = await CreateAsync(server => server
            .Map("/star", _ => LoopbackResponse.Text("star").With("Access-Control-Allow-Origin", "*"))
            .Map("/creds", r => LoopbackResponse.Text("creds")
                .With("Access-Control-Allow-Origin", r.Header("Origin") ?? "")
                .With("Access-Control-Allow-Credentials", "true")));
        await using var _ = fixture;
        using var __ = other;

        var seen = await Run(fixture, $$"""
            (async () => {
              const read = (url, init) => fetch(url, init).then(r => r.text(), e => 'refused');
              return [await read('{{other.Url("/star")}}'),
                      await read('{{other.Url("/star")}}', { credentials: 'include' }),
                      await read('{{other.Url("/creds")}}', { credentials: 'include' })].join('|');
            })()
            """);

        seen.Should().Be("star|refused|creds");
    }

    /// <summary>
    /// An opaque response has no body anybody may read, so integrity metadata of any kind can only fail:
    /// https://fetch.spec.whatwg.org/#concept-main-fetch.
    /// </summary>
    [Test]
    public async Task IntegrityFailsForAnOpaqueResponse()
    {
        var (fixture, other) = await CreateAsync(server => server.Map("/data", _ => LoopbackResponse.Text("private")));
        await using var _ = fixture;
        using var __ = other;
        var digest = Convert.ToBase64String(SHA256.HashData("private"u8));

        var seen = await Run(fixture, $$"""
            (async () => {
              const read = integrity => fetch('{{other.Url("/data")}}', { mode: 'no-cors', integrity }).then(r => r.type, e => e.name);
              return [await read(''), await read('sha256-{{digest}}'), await read('md5-x')].join('|');
            })()
            """);

        seen.Should().Be("opaque|TypeError|TypeError");
    }

    [Test]
    public async Task ANoCorsResponseIsOpaque()
    {
        var (fixture, other) = await CreateAsync(server => server
            .Map("/data", _ => LoopbackResponse.Text("private").With("X-Hidden", "no")));
        await using var _ = fixture;
        using var __ = other;

        var seen = await Run(fixture, $$"""
            (async () => {
              const r = await fetch('{{other.Url("/data")}}', { mode: 'no-cors' });
              return [r.type, r.status, r.ok, r.url, [...r.headers].length, r.body === null, await r.text()].join('|');
            })()
            """);

        seen.Should().Be("opaque|0|false||0|true|");
    }

    [Test]
    public async Task ANoCorsRequestCarriesOnlySafelistedHeadersAndMethods()
    {
        var (fixture, other) = await CreateAsync(_ => { });
        await using var _ = fixture;
        using var __ = other;

        var seen = await Run(fixture, $$"""
            (() => {
              const r = new Request('{{other.Url("/x")}}', { mode: 'no-cors', headers: { 'x-custom': '1', 'content-type': 'text/plain', 'accept': 'text/html' } });
              let put;
              try { new Request('{{other.Url("/x")}}', { mode: 'no-cors', method: 'PUT' }); put = 'allowed'; } catch (e) { put = e.name; }
              return [r.headers.has('x-custom'), r.headers.get('content-type'), r.headers.get('accept'), put].join('|');
            })()
            """);

        seen.Should().Be("false|text/plain|text/html|TypeError");
    }

    [Test]
    public async Task ANoCorsRequestKeepsAnUnsafeContentTypeOrCopiedHeaderOffTheWire()
    {
        var (fixture, other) = await CreateAsync(server => server
            .Map("/sink", _ => LoopbackResponse.Text("ok")));
        await using var _ = fixture;
        using var __ = other;

        await Run(fixture, $$"""
            (async () => {
              // A Blob's type is appended through the request's guard, as a script's own Content-Type is.
              await fetch('{{other.Url("/sink")}}?blob', { mode: 'no-cors', method: 'POST', credentials: 'include',
                body: new Blob(['{}'], { type: 'application/json' }) });
              // A cors Request turned no-cors is re-appended through the no-cors guard.
              const cors = new Request('{{other.Url("/sink")}}?copied', { headers: { 'X-Token': 't', 'Accept': 'text/html' } });
              await fetch(new Request(cors, { mode: 'no-cors' }));
              return 'done';
            })()
            """);

        var blob = other.Received.Single(r => r.Query.Contains("blob", StringComparison.Ordinal));
        blob.Method.Should().Be("POST");
        blob.Header("Content-Type").Should().NotBe("application/json");
        var copied = other.Received.Single(r => r.Query.Contains("copied", StringComparison.Ordinal));
        copied.Header("X-Token").Should().BeNull();
        copied.Header("Accept").Should().Be("text/html");
        other.Received.Should().NotContain(r => r.Method == "OPTIONS", "a no-cors request is never preflighted");
    }

    [Test]
    public async Task ARequestASimpleFormCouldNotSendIsPreflightedAndNeverSentWhenRefused()
    {
        var (fixture, other) = await CreateAsync(server => server
            .Map("/api", r => r.Method == "OPTIONS"
                ? LoopbackResponse.Text("").With("Access-Control-Allow-Origin", r.Header("Origin") ?? "")
                : LoopbackResponse.Text("deleted")));
        await using var _ = fixture;
        using var __ = other;

        var seen = await Run(fixture, $$"""
            fetch('{{other.Url("/api")}}', { method: 'DELETE', headers: { 'X-Token': '1' } })
              .then(r => r.text(), e => 'refused:' + e.name)
            """);

        seen.Should().Be("refused:TypeError");
        var received = other.Received.Where(r => r.Path == "/api").ToList();
        received.Should().ContainSingle("only the preflight reached the other origin");
        received[0].Method.Should().Be("OPTIONS");
        received[0].Header("Access-Control-Request-Method").Should().Be("DELETE");
        received[0].Header("Access-Control-Request-Headers").Should().Be("x-token");
        received[0].Header("Cookie").Should().BeNull("a preflight never carries credentials");
    }

    [Test]
    public async Task AnApprovedPreflightLetsTheRequestThrough()
    {
        var (fixture, other) = await CreateAsync(server => server
            .Map("/api", r => r.Method == "OPTIONS"
                ? LoopbackResponse.Text("")
                    .With("Access-Control-Allow-Origin", r.Header("Origin") ?? "")
                    .With("Access-Control-Allow-Methods", "PUT, DELETE")
                    .With("Access-Control-Allow-Headers", "x-token, content-type")
                : LoopbackResponse.Text(r.Method + ":" + r.Header("X-Token") + ":" + r.Body)
                    .With("Access-Control-Allow-Origin", r.Header("Origin") ?? "")));
        await using var _ = fixture;
        using var __ = other;

        var seen = await Run(fixture, $$"""
            fetch('{{other.Url("/api")}}', { method: 'PUT', headers: { 'X-Token': 't', 'Content-Type': 'application/json' }, body: '{}' })
              .then(r => r.text(), e => 'refused:' + e.message)
            """);

        seen.Should().Be("PUT:t:{}");
        other.Received.Where(r => r.Path == "/api").Select(r => r.Method).Should().Equal("OPTIONS", "PUT");
    }

    [Test]
    public async Task ASimpleRequestIsNotPreflighted()
    {
        var (fixture, other) = await CreateAsync(server => server
            .Map("/form", r => LoopbackResponse.Text("ok").With("Access-Control-Allow-Origin", "*")));
        await using var _ = fixture;
        using var __ = other;

        (await Run(fixture, $$"""
            fetch('{{other.Url("/form")}}', { method: 'POST', body: 'a=1', headers: { 'Content-Type': 'application/x-www-form-urlencoded' } }).then(r => r.text())
            """)).Should().Be("ok");

        other.Received.Where(r => r.Path == "/form").Select(r => r.Method).Should().Equal("POST");
    }

    [Test]
    public async Task ASameOriginRequestRedirectedToAnotherOriginIsCorsChecked()
    {
        var (fixture, other) = await CreateAsync(server => server
            .Map("/secret", _ => LoopbackResponse.Text("private")));
        await using var _ = fixture;
        using var __ = other;
        fixture.Server.Map("/hop", _ => LoopbackResponse.Redirect(302, other.Url("/secret")));

        (await Run(fixture, "fetch('/hop').then(r => r.text(), e => 'refused:' + e.name)"))
            .Should().Be("refused:TypeError");
    }

    [Test]
    public async Task ANoCorsRequestCannotCarryAStreamBody()
    {
        var (fixture, other) = await CreateAsync(_ => { });
        await using var _ = fixture;
        using var __ = other;

        // A no-cors request is never preflighted, and a streamed upload is a shape no form could send.
        var seen = await Run(fixture, $$"""
            (async () => {
              try {
                new Request('{{other.Url("/upload")}}', { method: 'POST', mode: 'no-cors', body: new ReadableStream(), duplex: 'half' });
                return 'built';
              } catch (e) {
                return e.name;
              }
            })()
            """);

        seen.Should().Be("TypeError");
    }

    [Test]
    public async Task AnXmlHttpRequestWithUploadListenersIsPreflightedEvenWhenSimple()
    {
        // The preflight answers without Access-Control-Allow-Origin, so the POST itself must never be sent.
        var (fixture, other) = await CreateAsync(server => server
            .Map("/upload", r => r.Method == "OPTIONS"
                ? LoopbackResponse.Text("")
                : LoopbackResponse.Text("stored").With("Access-Control-Allow-Origin", r.Header("Origin") ?? "")));
        await using var _ = fixture;
        using var __ = other;

        var seen = await Run(fixture, $$"""
            new Promise(resolve => {
              const xhr = new XMLHttpRequest();
              xhr.open('POST', '{{other.Url("/upload")}}');
              xhr.upload.onprogress = () => {};
              xhr.onload = () => resolve('loaded:' + xhr.responseText);
              xhr.onerror = () => resolve('refused');
              xhr.send('a=1');
            })
            """);

        seen.Should().Be("refused");
        var received = other.Received.Where(r => r.Path == "/upload").ToList();
        received.Should().ContainSingle("only the preflight reached the other origin");
        received[0].Method.Should().Be("OPTIONS");
        received[0].Header("Access-Control-Request-Method").Should().Be("POST");
    }

    [Test]
    public async Task ACrossOriginModuleScriptNeedsTheOtherOriginsConsent()
    {
        var (fixture, other) = await CreateAsync(server => server
            .Map("/closed.js", _ => LoopbackResponse.Script("export default 'closed';"))
            .Map("/open.js", r => LoopbackResponse.Script("export default 'open';")
                .With("Access-Control-Allow-Origin", r.Header("Origin") ?? "")));
        await using var _ = fixture;
        using var __ = other;

        // A module script is a cors-mode fetch: without that, a type: 'text' import would hand the page another
        // origin's source.
        var seen = await Run(fixture, $$"""
            (async () => {
              const load = url => import(url).then(m => m.default, () => 'refused');
              return (await load('{{other.Url("/closed.js")}}')) + '|' + (await load('{{other.Url("/open.js")}}'));
            })()
            """);

        seen.Should().Be("refused|open");
        other.Received.Single(r => r.Path == "/closed.js").Header("Origin").Should().Be(fixture.Server.Origin);
    }

    [Test]
    public async Task ABaseElementDoesNotMakeAModuleScriptsOriginThePagesToChoose()
    {
        // The CORS origin is the document's: a <base href> naming the other origin moves where a relative
        // specifier resolves, not whose consent the import needs.
        var (fixture, other) = await CreateAsync(server => server
            .Map("/closed.js", _ => LoopbackResponse.Script("export default 'closed';")));
        await using var _ = fixture;
        using var __ = other;

        fixture.Server.MapHtml("/based.html", $$"""
            <base href="{{other.Url("/")}}"><title>based</title>
            <script type="module">
              import('./closed.js').then(m => { window.seen = m.default; }, () => { window.seen = 'refused'; });
            </script>
            """);
        await fixture.Page.NavigateAsync(fixture.Url("/based.html"));
        (await fixture.Page.WaitForAsync("() => window.seen !== undefined", null, TimeSpan.FromSeconds(10))).Should().BeTrue();

        (await fixture.Page.EvaluateAsync<string>("window.seen")).Should().Be("refused");
        other.Received.Single(r => r.Path == "/closed.js").Header("Origin").Should().Be(fixture.Server.Origin);
    }

    [Test]
    public async Task AWorkersModuleImportOfAnotherOriginsJsonNeedsItsConsent()
    {
        var (fixture, other) = await CreateAsync(server => server
            .Map("/closed.json", _ => LoopbackResponse.Json("{\"secret\":1}"))
            .Map("/open.json", r => LoopbackResponse.Json("{\"shared\":2}")
                .With("Access-Control-Allow-Origin", r.Header("Origin") ?? "")));
        await using var _ = fixture;
        using var __ = other;

        fixture.Server.Map("/worker.js", _ => LoopbackResponse.Script($$"""
            const load = url => import(url, { with: { type: 'json' } }).then(m => JSON.stringify(m.default), () => 'refused');
            onmessage = async () => {
              postMessage((await load('{{other.Url("/closed.json")}}')) + '|' + (await load('{{other.Url("/open.json")}}')));
            };
            """));

        var seen = await Run(fixture, """
            new Promise((resolve, reject) => {
              const worker = new Worker('/worker.js', { type: 'module' });
              worker.onmessage = e => { resolve(e.data); worker.terminate(); };
              worker.onerror = e => { reject(e.message); worker.terminate(); };
              worker.postMessage('go');
            })
            """);

        seen.Should().Be("refused|{\"shared\":2}");
    }

    [Test]
    public async Task ASameOriginReadIsUntouched()
    {
        var (fixture, other) = await CreateAsync(_ => { });
        await using var _ = fixture;
        using var __ = other;
        fixture.Server.Map("/own", _ => LoopbackResponse.Text("mine").With("X-Own", "1"));

        (await Run(fixture, "fetch('/own').then(async r => [r.type, await r.text(), r.headers.get('x-own')].join('|'))"))
            .Should().Be("basic|mine|1");
    }

    [Test]
    public async Task XmlHttpRequestIsHeldToTheSameCheck()
    {
        var (fixture, other) = await CreateAsync(server => server
            .Map("/private", _ => LoopbackResponse.Text("private"))
            .Map("/public", r => LoopbackResponse.Text("public")
                .With("Access-Control-Allow-Origin", r.Header("Origin") ?? "")
                .With("X-Hidden", "no")));
        await using var _ = fixture;
        using var __ = other;

        var seen = await Run(fixture, $$"""
            (async () => {
              const send = url => new Promise(resolve => {
                const xhr = new XMLHttpRequest();
                xhr.open('GET', url);
                xhr.onload = () => resolve(xhr.status + ':' + xhr.responseText + ':' + String(xhr.getResponseHeader('x-hidden')) + ':' + xhr.getAllResponseHeaders().includes('x-hidden'));
                xhr.onerror = () => resolve('error:' + xhr.status);
                xhr.send();
              });
              return (await send('{{other.Url("/private")}}')) + '|' + (await send('{{other.Url("/public")}}'));
            })()
            """);

        seen.Should().Be("error:0|200:public:null:false");
    }

    [Test]
    public async Task EventSourceIsHeldToTheSameCheck()
    {
        var (fixture, other) = await CreateAsync(server => server
            .Map("/stream", _ => LoopbackResponse.Bytes("data: secret\n\n", "text/event-stream")));
        await using var _ = fixture;
        using var __ = other;

        var seen = await Run(fixture, $$"""
            new Promise(resolve => {
              const source = new EventSource('{{other.Url("/stream")}}');
              source.onmessage = e => { source.close(); resolve('read:' + e.data); };
              source.onerror = () => { source.close(); resolve('error'); };
            })
            """);

        seen.Should().Be("error");
    }

    [Test]
    public async Task AHostRouteThatFulfilsIsNotCorsCheckedButIsStillFiltered()
    {
        var (fixture, other) = await CreateAsync(_ => { });
        await using var _ = fixture;
        using var __ = other;

        await fixture.Page.RouteAsync(
            uri => uri.Port == other.Port,
            request => request.FulfillAsync(body: "from the host", contentType: "text/plain"));

        (await Run(fixture, $$"""
            fetch('{{other.Url("/mocked")}}').then(async r => r.type + '|' + await r.text())
            """)).Should().Be("cors|from the host", "the host answering is not the other origin answering");
    }
}
