using System.Globalization;
using System.Text.Json;
using Jint.Browser;
using Jint.Tests.Browser.Navigation;

namespace Jint.Tests.Browser.DevTools;

/// <summary>
/// The <c>Network</c> domain over a real page and a real origin: what a client is told about every request.
/// </summary>
/// <remarks>
/// <para>
/// <b>A real socket, deliberately.</b> Everything here is about what the transport did — the order the events
/// came in, the redirect chain, the bytes the body turned out to be, the header the server received — and a
/// stub in front of <see cref="System.Net.Http.HttpClient"/> would be testing the stub.
/// </para>
/// <para>
/// <b>Every wait is bounded</b>, generously: the bound stops a hang rather than asserting a speed.
/// </para>
/// </remarks>
[NonParallelizable]
public class NetworkDomainTests
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task DisablingTheCachePreservesPostBodiesThroughHeaderOnlyRewrites(bool intercept)
    {
        using var server = new LoopbackServer();
        server.MapHtml("/page", "<title>post</title>");
        server.Map("/submit", request => LoopbackResponse.Text(request.Body));
        await using var fixture = await NetworkFixture.OpenAsync(server);
        await fixture.NavigateAsync("/page");
        await fixture.Session.ResultAsync("Network.setCacheDisabled", "{\"cacheDisabled\":true}", fixture.Attachment);
        if (intercept) await fixture.Session.ResultAsync("Fetch.enable", "{}", fixture.Attachment);

        var pending = fixture.Page.EvaluateAndAwaitAsync<string>(
            "fetch('/submit', {method: 'POST', body: 'name=jint'}).then(r => r.text())");
        if (intercept)
        {
            var paused = await fixture.EventAsync("Fetch.requestPaused");
            await fixture.Session.ResultAsync("Fetch.continueRequest",
                $$"""{"requestId":"{{paused.GetProperty("requestId").GetString()}}","headers":[]}""", fixture.Attachment);
        }

        (await pending).Should().Be("name=jint");
        server.Received.Single(request => request.Path == "/submit").Body.Should().Be("name=jint");
    }

    [Test]
    public async Task CacheHitsAreObservableInterceptableAndCanBeDisabledOrCleared()
    {
        using var server = new LoopbackServer();
        server.MapHtml("/page", "<title>cache</title>");
        server.Map("/body", _ => LoopbackResponse.Text("cached").With("Cache-Control", "max-age=60"));
        await using var fixture = await NetworkFixture.OpenAsync(server,
            configureContext: o => o.HttpCache.Storage = BrowserHttpCacheStorage.Memory);
        await fixture.NavigateAsync("/page");
        await fixture.Page.EvaluateAndAwaitAsync("fetch('/body').then(r => r.text())");
        await fixture.Session.ResultAsync("Fetch.enable", "{}", fixture.Attachment);
        var pending = fixture.Page.EvaluateAndAwaitAsync<string>("fetch('/body').then(r => r.text())");
        var paused = await fixture.EventAsync("Fetch.requestPaused");
        await fixture.Session.ResultAsync("Fetch.continueRequest",
            $$"""{"requestId":"{{paused.GetProperty("requestId").GetString()}}"}""", fixture.Attachment);
        (await pending).Should().Be("cached");
        await fixture.Session.ResultAsync("Fetch.disable", "{}", fixture.Attachment);
        var served = await fixture.EventAsync("Network.requestServedFromCache");
        var requestId = served.GetProperty("requestId").GetString();
        var finished = await fixture.WaitForCountAsync("Network.loadingFinished", 3);
        finished.Single(e => e.GetProperty("requestId").GetString() == requestId)
            .GetProperty("encodedDataLength").GetInt64().Should().Be(0);
        var lifecycle = fixture.Session.Sent.Select(message =>
        {
            using var json = JsonDocument.Parse(message);
            var root = json.RootElement;
            return root.TryGetProperty("method", out var method)
                && root.TryGetProperty("params", out var parameters)
                && parameters.TryGetProperty("requestId", out var id) && id.GetString() == requestId
                    ? method.GetString() : null;
        }).Where(method => method is not null).ToArray();
        lifecycle.Should().ContainInOrder("Network.requestWillBeSent", "Network.requestServedFromCache",
            "Network.responseReceived", "Network.dataReceived", "Network.loadingFinished");
        server.Received.Count(r => r.Path == "/body").Should().Be(1);
        await fixture.Session.ResultAsync("Network.setCacheDisabled", "{\"cacheDisabled\":true}", fixture.Attachment);
        await fixture.Session.ResultAsync("Fetch.enable", "{}", fixture.Attachment);
        pending = fixture.Page.EvaluateAndAwaitAsync<string>("fetch('/body').then(r => r.text())");
        paused = (await fixture.WaitForCountAsync("Fetch.requestPaused", 2)).Last();
        await fixture.Session.ResultAsync("Fetch.continueRequest",
            $$"""{"requestId":"{{paused.GetProperty("requestId").GetString()}}","headers":[]}""", fixture.Attachment);
        (await pending).Should().Be("cached");
        await fixture.Session.ResultAsync("Fetch.disable", "{}", fixture.Attachment);
        server.Received.Count(r => r.Path == "/body").Should().Be(2);
        await fixture.Session.ResultAsync("Network.setCacheDisabled", "{\"cacheDisabled\":false}", fixture.Attachment);
        await fixture.Session.ResultAsync("Network.clearBrowserCache", "{}", fixture.Attachment);
        await fixture.Page.EvaluateAndAwaitAsync("fetch('/body').then(r => r.text())");
        server.Received.Count(r => r.Path == "/body").Should().Be(3);
    }

    /// <summary>
    /// <c>request.url</c> carries no fragment and <c>request.urlFragment</c> carries it with its <c>#</c>, as in
    /// Chromium's <c>NetworkHandler::ExtractFragment</c>; a URL with none has no <c>urlFragment</c> key.
    /// </summary>
    [Test]
    public async Task ARequestReportsItsFragmentSeparately()
    {
        using var server = new LoopbackServer();
        server.Map("/data", _ => LoopbackResponse.Text("payload"));
        server.Map("/plain", _ => LoopbackResponse.Text("payload"));
        server.MapHtml("/page", """
            <html><body><script>
              fetch('/data?q=1#frag');
              fetch('/plain');
            </script></body></html>
            """);

        await using var fixture = await NetworkFixture.OpenAsync(server);
        await fixture.NavigateAsync("/page");
        await fixture.Page.WaitForIdleAsync(TimeSpan.FromSeconds(10));

        var sent = await fixture.WaitForCountAsync("Network.requestWillBeSent", 3);
        var byPath = sent.ToDictionary(
            entry => new Uri(entry.GetProperty("request").GetProperty("url").GetString()!).AbsolutePath,
            entry => entry.GetProperty("request"),
            StringComparer.Ordinal);

        byPath["/data"].GetProperty("url").GetString().Should().Be(server.Url("/data?q=1"));
        byPath["/data"].GetProperty("urlFragment").GetString().Should().Be("#frag");
        byPath["/plain"].TryGetProperty("urlFragment", out _).Should().BeFalse();
        byPath["/page"].TryGetProperty("urlFragment", out _).Should().BeFalse();
    }

    [Test]
    public async Task EveryKindOfRequestIsReportedWithChromesOwnResourceType()
    {
        using var server = new LoopbackServer();
        server.Map("/style.css", _ => LoopbackResponse.Css("body { color: red }"));
        server.Map("/app.js", _ => LoopbackResponse.Script("globalThis.__ran = true;"));
        server.Map("/data.json", _ => LoopbackResponse.Json("""{"ok":true}"""));
        server.Map("/rows.txt", _ => LoopbackResponse.Text("one"));
        server.MapHtml("/page", """
            <html><head>
              <link rel="stylesheet" href="/style.css">
              <script src="/app.js"></script>
            </head><body>
              <script>
                fetch('/data.json');
                var request = new XMLHttpRequest();
                request.open('GET', '/rows.txt');
                request.send();
              </script>
            </body></html>
            """);

        await using var fixture = await NetworkFixture.OpenAsync(server);
        await fixture.NavigateAsync("/page");
        await fixture.Page.WaitForIdleAsync(TimeSpan.FromSeconds(10));

        var sent = await fixture.WaitForCountAsync("Network.requestWillBeSent", 5);
        var byPath = sent.ToDictionary(
            entry => new Uri(entry.GetProperty("request").GetProperty("url").GetString()!).AbsolutePath,
            entry => entry,
            StringComparer.Ordinal);

        byPath["/page"].GetProperty("type").GetString().Should().Be("Document");
        byPath["/style.css"].GetProperty("type").GetString().Should().Be("Stylesheet");
        byPath["/app.js"].GetProperty("type").GetString().Should().Be("Script");
        byPath["/data.json"].GetProperty("type").GetString().Should().Be("Fetch");
        byPath["/rows.txt"].GetProperty("type").GetString().Should().Be("XHR");

        // The document is always first, and its own request is addressed by the loaderId — which is how a
        // client recognises the navigation among everything else the page fetched.
        var document = sent[0];
        document.GetProperty("request").GetProperty("url").GetString().Should().Be(server.Url("/page"));
        document.GetProperty("requestId").GetString().Should().Be(document.GetProperty("loaderId").GetString());
        document.GetProperty("initiator").GetProperty("type").GetString().Should().Be("other");
        document.GetProperty("frameId").GetString().Should().Be(fixture.FrameId);

        // A resource the markup referenced is the parser's, and names the document it was found in.
        byPath["/style.css"].GetProperty("initiator").GetProperty("type").GetString().Should().Be("parser");
        byPath["/style.css"].GetProperty("initiator").GetProperty("url").GetString().Should().Be(server.Url("/page"));

        // And a fetch is the script's.
        byPath["/data.json"].GetProperty("initiator").GetProperty("type").GetString().Should().Be("script");
    }

    [Test]
    public async Task OneRequestIsSentThenAnsweredThenFinished()
    {
        using var server = new LoopbackServer();
        server.MapHtml("/page", "<html><head><title>Order</title></head><body>hello</body></html>");

        await using var fixture = await NetworkFixture.OpenAsync(server);
        await fixture.NavigateAsync("/page");

        await fixture.WaitForCountAsync("Network.loadingFinished", 1);

        var requestId = fixture.Session.EventsOf("Network.requestWillBeSent", fixture.Attachment)[0]
            .GetProperty("params").GetProperty("requestId").GetString();

        fixture.Session.Ordinal("Network.requestWillBeSent")
            .Should().BeLessThan(fixture.Session.Ordinal("Network.responseReceived"));
        fixture.Session.Ordinal("Network.responseReceived")
            .Should().BeLessThan(fixture.Session.Ordinal("Network.loadingFinished"));

        // The document's requestWillBeSent precedes the frameNavigated that announces the same document, and
        // not by arrangement: the fetch happens off the page loop and the commit cannot run until it answers.
        fixture.Session.Ordinal("Network.requestWillBeSent")
            .Should().BeLessThan(fixture.Session.Ordinal("Page.frameNavigated"));

        var response = (await fixture.EventAsync("Network.responseReceived")).GetProperty("response");
        response.GetProperty("status").GetInt32().Should().Be(200);
        response.GetProperty("mimeType").GetString().Should().Be("text/html");
        response.GetProperty("charset").GetString().Should().Be("utf-8");
        response.GetProperty("url").GetString().Should().Be(server.Url("/page"));

        // Both extra-info halves arrive, because a client that waits for one of them otherwise hangs.
        fixture.Session.EventsOf("Network.requestWillBeSentExtraInfo", fixture.Attachment).Should().NotBeEmpty();
        fixture.Session.EventsOf("Network.responseReceivedExtraInfo", fixture.Attachment).Should().NotBeEmpty();

        var finished = await fixture.EventAsync("Network.loadingFinished");
        finished.GetProperty("requestId").GetString().Should().Be(requestId);
        finished.GetProperty("encodedDataLength").GetDouble().Should().BeGreaterThan(0);
    }

    [Test]
    public async Task AResponseCarriesTheOneIntervalTheTransportMeasuredAndMinusOneForEveryPhaseItDidNot()
    {
        using var server = new LoopbackServer();
        server.MapHtml("/page", "<html><head><title>Timing</title></head><body>hello</body></html>");

        await using var fixture = await NetworkFixture.OpenAsync(server);
        await fixture.NavigateAsync("/page");

        var received = await fixture.EventAsync("Network.responseReceived");
        received.GetProperty("response").TryGetProperty("timing", out var timing)
            .Should().BeTrue("a response the network produced carries the timing the transport measured");

        // requestTime is the baseline every other field is relative to, and it has to be on the clock the
        // event's own timestamp is on — a client works out where the request sits in the page's life by
        // subtracting the two, which is arithmetic on two clocks unless they are one clock.
        var requestTime = timing.GetProperty("requestTime").GetDouble();
        var timestamp = received.GetProperty("timestamp").GetDouble();
        requestTime.Should().BeGreaterThan(0);
        requestTime.Should().BeLessThanOrEqualTo(timestamp);
        (timestamp - requestTime).Should().BeLessThan(120, "the hop and the event it produced are seconds apart on one clock, not epochs apart on two");

        // The send began at the baseline and its end is inside the handler, so both name that instant; the
        // headers are the one later instant this process can see, and they cannot precede the send.
        timing.GetProperty("sendStart").GetDouble().Should().Be(0);
        timing.GetProperty("sendEnd").GetDouble().Should().Be(0);

        var headersStart = timing.GetProperty("receiveHeadersStart").GetDouble();
        headersStart.Should().BeGreaterThanOrEqualTo(0);
        timing.GetProperty("receiveHeadersEnd").GetDouble().Should().Be(headersStart);

        // And -1, never 0, for every phase that happens behind the host's own HttpClient: zero would tell a
        // client the phase happened instantly, where -1 is the protocol's own "this did not happen here".
        string[] unmeasured =
        [
            "proxyStart", "proxyEnd",
            "dnsStart", "dnsEnd",
            "connectStart", "connectEnd",
            "sslStart", "sslEnd",
            "workerStart", "workerReady", "workerFetchStart", "workerRespondWithSettled",
            "pushStart", "pushEnd",
        ];

        foreach (var phase in unmeasured)
        {
            timing.GetProperty(phase).GetDouble()
                .Should().Be(-1, $"'{phase}' is a phase this browser cannot see, and a zero would read as one that took no time");
        }
    }

    [Test]
    public async Task ARedirectIsOneRequestWithTheHopBeforeItAttached()
    {
        using var server = new LoopbackServer();
        server.Map("/start", _ => LoopbackResponse.Redirect(302, "/end"));
        server.MapHtml("/end", "<html><head><title>End</title></head><body>arrived</body></html>");

        await using var fixture = await NetworkFixture.OpenAsync(server);
        await fixture.NavigateAsync("/start");

        var sent = await fixture.WaitForCountAsync("Network.requestWillBeSent", 2);

        sent[0].GetProperty("request").GetProperty("url").GetString().Should().Be(server.Url("/start"));
        sent[1].GetProperty("request").GetProperty("url").GetString().Should().Be(server.Url("/end"));

        // One request, two hops: the identifier is the same and the redirect rides the hop it caused.
        sent[1].GetProperty("requestId").GetString().Should().Be(sent[0].GetProperty("requestId").GetString());
        sent[1].GetProperty("redirectResponse").GetProperty("status").GetInt32().Should().Be(302);

        // And a redirect is never a responseReceived of its own, which is what Chrome does too.
        fixture.Session.EventsOf("Network.responseReceived", fixture.Attachment).Should().HaveCount(1);
    }

    [Test]
    public async Task AResponseBodyComesBackAsTextOrAsBase64()
    {
        using var server = new LoopbackServer();
        server.Map("/data.json", _ => LoopbackResponse.Json("""{"answer":42}"""));
        server.Map("/blob.bin", _ => LoopbackResponse.Raw([1, 2, 3, 250], "application/octet-stream"));
        server.MapHtml("/page", """
            <html><body><script>
              fetch('/data.json').then(r => r.text());
              fetch('/blob.bin').then(r => r.arrayBuffer());
            </script></body></html>
            """);

        await using var fixture = await NetworkFixture.OpenAsync(server);
        await fixture.NavigateAsync("/page");
        await fixture.Page.WaitForIdleAsync(TimeSpan.FromSeconds(10));
        await fixture.WaitForCountAsync("Network.loadingFinished", 3);

        var json = await fixture.BodyAsync("/data.json");
        json.GetProperty("base64Encoded").GetBoolean().Should().BeFalse();
        json.GetProperty("body").GetString().Should().Be("""{"answer":42}""");

        var binary = await fixture.BodyAsync("/blob.bin");
        binary.GetProperty("base64Encoded").GetBoolean().Should().BeTrue();
        Convert.FromBase64String(binary.GetProperty("body").GetString()!).Should().Equal(new byte[] { 1, 2, 3, 250 });

        // And the document's own body, which is what a client's response.text() after a goto reads.
        var document = await fixture.BodyAsync("/page");
        document.GetProperty("body").GetString().Should().Contain("fetch('/data.json')");
    }

    [Test]
    public async Task ABodyLargerThanThePagesWholeCaptureBudgetIsNotKept()
    {
        using var server = new LoopbackServer();
        server.Map("/big.txt", _ => LoopbackResponse.Text(new string('x', 4096)));
        server.MapHtml("/page", "<html><body><script>fetch('/big.txt').then(r => r.text());</script></body></html>");

        await using var fixture = await NetworkFixture.OpenAsync(server, new BrowserOptions { MaxCapturedResponseBytes = 512 });
        await fixture.NavigateAsync("/page");
        await fixture.Page.WaitForIdleAsync(TimeSpan.FromSeconds(10));
        await fixture.WaitForCountAsync("Network.loadingFinished", 2);

        var requestId = await fixture.RequestIdAsync("/big.txt");
        var error = await fixture.Session.ErrorAsync(
            "Network.getResponseBody",
            $$"""{"requestId":"{{requestId}}"}""",
            fixture.Attachment);

        error.GetProperty("code").GetInt32().Should().Be(-32000);
        error.GetProperty("message").GetString().Should().Be("No data found for resource with given identifier");
    }

    [Test]
    public async Task OverlappingBodiesShareTheBudgetWithoutTruncatingPageResponses()
    {
        using var server = new LoopbackServer();
        var first = new ResponseHold();
        var second = new ResponseHold();
        server.MapHtml("/page", "<body>ready</body>");
        server.Map("/first.txt", _ => LoopbackResponse.Text("aaaaaaaaaa").HeldBy(first, sent: 8));
        server.Map("/second.txt", _ => LoopbackResponse.Text("bbbbbbbbbb").HeldBy(second, sent: 8));

        await using var fixture = await NetworkFixture.OpenAsync(server, new BrowserOptions { MaxCapturedResponseBytes = 10 });
        await fixture.NavigateAsync("/page");
        try
        {
            await fixture.Page.EvaluateAsync("globalThis.firstBody = null; fetch('/first.txt').then(r => r.text()).then(t => firstBody = t); void 0");
            await fixture.WaitForDataAsync("/first.txt", 8);
            await fixture.Page.EvaluateAsync("globalThis.secondBody = null; fetch('/second.txt').then(r => r.text()).then(t => secondBody = t); void 0");
            await fixture.WaitForDataAsync("/second.txt", 8);

            first.Release();
            await fixture.Page.WaitForAsync("firstBody !== null", TimeSpan.FromSeconds(30));
            (await fixture.Page.EvaluateAsync<string>("firstBody")).Should().Be("aaaaaaaaaa");

            // The newer response is still unfinished: its prefix already spends the shared budget.
            var requestId = await fixture.RequestIdAsync("/first.txt");
            var error = await fixture.Session.ErrorAsync(
                "Network.getResponseBody", $$"""{"requestId":"{{requestId}}"}""", fixture.Attachment);
            error.GetProperty("code").GetInt32().Should().Be(-32000);
            error.GetProperty("message").GetString().Should().Be("No data found for resource with given identifier");

            second.Release();
            await fixture.Page.WaitForAsync("secondBody !== null", TimeSpan.FromSeconds(30));
            (await fixture.Page.EvaluateAsync<string>("secondBody")).Should().Be("bbbbbbbbbb");
            var body = await fixture.BodyAsync("/second.txt");
            body.GetProperty("body").GetString().Should().Be("bbbbbbbbbb");
        }
        finally
        {
            first.Release();
            second.Release();
        }
    }

    [Test]
    public async Task ABlockedUrlIsRefusedBeforeASocketIsOpened()
    {
        using var server = new LoopbackServer();
        server.Map("/tracker.js", _ => LoopbackResponse.Script("globalThis.__tracked = true;"));
        server.MapHtml("/page", "<html><head><script src=\"/tracker.js\"></script></head><body>ok</body></html>");

        await using var fixture = await NetworkFixture.OpenAsync(server);
        await fixture.Session.ResultAsync("Network.setBlockedURLs", """{"urls":["*/tracker.js"]}""", fixture.Attachment);

        await fixture.NavigateAsync("/page");
        await fixture.Page.WaitForIdleAsync(TimeSpan.FromSeconds(10));

        var failed = await fixture.EventAsync("Network.loadingFailed");
        failed.GetProperty("errorText").GetString().Should().Be("net::ERR_BLOCKED_BY_CLIENT");
        failed.GetProperty("blockedReason").GetString().Should().Be("inspector");
        failed.GetProperty("type").GetString().Should().Be("Script");

        server.Received.Should().NotContain(request => request.Path == "/tracker.js",
            because: "a blocked URL is refused before the transport opens a socket");
    }

    private const string FilteredUrl = "http://blocked.test/asked?q=1";
    private const string BadPortUrl = "http://127.0.0.1:25/asked?q=1";

    /// <summary>
    /// A request of the page's script that the host refuses never reaches the transport. The log and a client still
    /// see it, as they see a refused subresource, and a client gets Chrome's code for what refused it.
    /// </summary>
    [TestCase("fetch('{0}', {{ method: 'PUT', body: 'asked', headers: {{ 'X-Asked': 'yes' }} }}).catch(() => {{}})", "Fetch", "PUT", FilteredUrl, "net::ERR_BLOCKED_BY_CLIENT", "other")]
    [TestCase("const x = new XMLHttpRequest(); x.open('PUT', '{0}'); x.setRequestHeader('X-Asked', 'yes'); x.send('asked')", "XHR", "PUT", FilteredUrl, "net::ERR_BLOCKED_BY_CLIENT", "other")]
    [TestCase("new EventSource('{0}')", "EventSource", "GET", FilteredUrl, "net::ERR_BLOCKED_BY_CLIENT", "other")]
    [TestCase("fetch('{0}', {{ method: 'PUT', body: 'asked', headers: {{ 'X-Asked': 'yes' }} }}).catch(() => {{}})", "Fetch", "PUT", BadPortUrl, "net::ERR_UNSAFE_PORT", null)]
    [TestCase("const x = new XMLHttpRequest(); x.open('PUT', '{0}'); x.setRequestHeader('X-Asked', 'yes'); x.send('asked')", "XHR", "PUT", BadPortUrl, "net::ERR_UNSAFE_PORT", null)]
    [TestCase("new EventSource('{0}')", "EventSource", "GET", BadPortUrl, "net::ERR_UNSAFE_PORT", null)]
    public async Task ARefusedRequestOfScriptIsListedAndReported(
        string script, string type, string method, string url, string errorText, string? blockedReason)
    {
        using var server = new LoopbackServer();
        server.MapHtml("/page", "<title>refused</title>");

        await using var fixture = await NetworkFixture.OpenAsync(server, urlFilter: static uri => uri.IsLoopback);
        await fixture.NavigateAsync("/page");
        await fixture.Page.EvaluateAsync(string.Format(CultureInfo.InvariantCulture, script, url) + "; void 0");

        var failed = await fixture.FailureOfAsync(url);
        failed.GetProperty("errorText").GetString().Should().Be(errorText);
        failed.GetProperty("type").GetString().Should().Be(type);
        failed.GetProperty("canceled").GetBoolean().Should().BeFalse();
        (failed.TryGetProperty("blockedReason", out var reason) ? reason.GetString() : null).Should().Be(blockedReason);

        var sent = fixture.Session.EventsOf("Network.requestWillBeSent", fixture.Attachment)
            .Select(entry => entry.GetProperty("params"))
            .Single(entry => entry.GetProperty("requestId").GetString() == failed.GetProperty("requestId").GetString());
        sent.GetProperty("type").GetString().Should().Be(type);
        sent.GetProperty("loaderId").GetString().Should().NotBeNullOrEmpty();
        sent.GetProperty("documentURL").GetString().Should().Be(server.Url("/page"));

        var request = sent.GetProperty("request");
        request.GetProperty("method").GetString().Should().Be(method);
        if (method == "PUT")
        {
            request.GetProperty("hasPostData").GetBoolean().Should().BeTrue();
            request.TryGetProperty("postData", out _).Should().BeFalse("nothing slows down a script that repeats such a request");
            request.GetProperty("headers").GetProperty("x-asked").GetString().Should().Be("yes");
        }

        var listed = fixture.Page.Requests.Single(entry => entry.Url == url);
        listed.Method.Should().Be(method);
        listed.Initiator.Should().Be(RequestInitiator.Script);
        listed.NotFetchedReason.Should().Contain(url);
        listed.Failed.Should().BeFalse("it was never sent, so it is not a request that failed");
    }

    /// <summary>
    /// https://fetch.spec.whatwg.org/#concept-main-fetch: a <c>no-cors</c> request to another origin has to follow
    /// redirects. The transport refuses it before the first hop, so it is no different from the refusals above.
    /// </summary>
    [Test]
    public async Task ANoCorsRequestThatMayNotFollowRedirectsIsListedToo()
    {
        using var server = new LoopbackServer();
        using var other = new LoopbackServer();
        server.MapHtml("/page", "<title>refused</title>");

        await using var fixture = await NetworkFixture.OpenAsync(server, urlFilter: static uri => uri.IsLoopback);
        await fixture.NavigateAsync("/page");
        (await fixture.Page.EvaluateAndAwaitAsync<string>(
            $"fetch('{other.Url("/asked")}', {{ mode: 'no-cors', redirect: 'error', cache: 'no-store' }}).then(() => 'went', e => e.name)")).Should().Be("TypeError");

        var failed = await fixture.FailureOfAsync(other.Url("/asked"));
        failed.GetProperty("errorText").GetString().Should().Be("net::ERR_FAILED", "the rules of CORS refused it, and nobody blocked it");
        failed.TryGetProperty("blockedReason", out _).Should().BeFalse();
        fixture.Session.EventsOf("Network.requestWillBeSent", fixture.Attachment)
            .Select(entry => entry.GetProperty("params").GetProperty("request"))
            .Single(request => request.GetProperty("url").GetString() == other.Url("/asked"))
            .GetProperty("headers").EnumerateObject().Should().BeEmpty("script set none, and no hop was composed");
        fixture.Page.Requests.Single(entry => entry.Url == other.Url("/asked")).NotFetchedReason.Should().Contain("no-cors");
        other.Received.Should().BeEmpty();
    }

    /// <summary>
    /// A refused request costs a script nothing, so it can make any number of them while another one runs. That one
    /// leaves the list, which is bounded, and a client still learns how it ended.
    /// </summary>
    [Test]
    public async Task ARunningRequestEndsForAClientAfterTheListDroppedIt()
    {
        var hold = new ResponseHold();
        using var server = new LoopbackServer();
        server.MapHtml("/page", "<title>refused</title>");
        server.Map("/held", _ => LoopbackResponse.Text("answer").HeldBy(hold, headers: true));

        await using var fixture = await NetworkFixture.OpenAsync(server, new BrowserOptions { MaxRecordedEvents = 3 });
        await fixture.NavigateAsync("/page");
        await fixture.Page.EvaluateAsync("globalThis.held = fetch('/held').then(r => r.text()); void 0");
        await hold.Reached;

        await fixture.Page.EvaluateAsync($"for (let i = 0; i < 5; i++) fetch('{FilteredUrl}').catch(() => {{}}); void 0");
        fixture.Page.Requests.Should().HaveCount(3).And.OnlyContain(request => request.NotFetchedReason != null);
        (await fixture.Page.WaitForNetworkIdleAsync(TimeSpan.FromSeconds(1))).Should().BeFalse("one request still runs");

        hold.Release();
        (await fixture.Page.EvaluateAndAwaitAsync<string>("held")).Should().Be("answer");

        var requestId = await fixture.RequestIdAsync("/held");
        var finished = await fixture.WaitForCountAsync("Network.loadingFinished", 2);
        finished.Select(entry => entry.GetProperty("requestId").GetString()).Should().Contain(requestId);
        var body = await fixture.Session.ResultAsync("Network.getResponseBody", $$"""{"requestId":"{{requestId}}"}""", fixture.Attachment);
        body.GetProperty("body").GetString().Should().Be("answer");
        (await fixture.Page.WaitForNetworkIdleAsync(TimeSpan.FromSeconds(30))).Should().BeTrue();
    }

    /// <summary>A body over the limit is never read to its end, and the request has ended all the same.</summary>
    [Test]
    public async Task ASubresourceThatIsTooLargeEndsItsRequest()
    {
        using var server = new LoopbackServer();
        server.MapHtml("/page", "<title>large</title><script src='/large.js'></script>");
        server.Map("/large.js", _ => LoopbackResponse.Script("globalThis.ran = true; //" + new string('x', 5000)));

        await using var fixture = await NetworkFixture.OpenAsync(server, new BrowserOptions { MaxSubresourceBytes = 1000 });
        await fixture.NavigateAsync("/page");

        await fixture.FailureOfAsync(server.Url("/large.js"));
        fixture.Page.Requests.Single(request => request.Url == server.Url("/large.js")).Failed.Should().BeTrue();
        (await fixture.Page.EvaluateAsync<string>("typeof ran")).Should().Be("undefined");
        (await fixture.Page.WaitForNetworkIdleAsync(TimeSpan.FromSeconds(30))).Should().BeTrue();
    }

    /// <summary>
    /// A port is refused with the same code wherever the request met it: on a redirect, and in a navigation. The reason
    /// names the URL, and what a URL says is not what went wrong.
    /// </summary>
    [Test]
    public async Task ABadPortHasItsOwnCodeOnARedirectAndInANavigation()
    {
        const string BadPortWithACodeInItsPath = "http://127.0.0.1:25/net::ERR_ABORTED";
        using var server = new LoopbackServer();
        server.MapHtml("/page", "<title>refused</title>");
        server.Map("/redirect", _ => LoopbackResponse.Redirect(302, BadPortWithACodeInItsPath));

        await using var fixture = await NetworkFixture.OpenAsync(server, urlFilter: static uri => uri.IsLoopback);
        await fixture.NavigateAsync("/page");
        await fixture.Page.EvaluateAsync("fetch('/redirect').catch(() => {}); void 0");

        (await fixture.FailureOfAsync(server.Url("/redirect"))).GetProperty("errorText").GetString().Should().Be("net::ERR_UNSAFE_PORT");

        foreach (var url in new[] { BadPortWithACodeInItsPath, server.Url("/redirect") })
        {
            var reply = await fixture.Session.ResultAsync("Page.navigate", $$"""{"url":"{{url}}"}""", fixture.Attachment);
            reply.GetProperty("errorText").GetString().Should().Be("net::ERR_UNSAFE_PORT");
        }
    }

    /// <summary>
    /// A navigation that the filter or the port stops is refused before a request goes out. The log and a client still
    /// see it, under the <c>loaderId</c> that the client was told the navigation has.
    /// </summary>
    [Test]
    public async Task ARefusedNavigationIsListedAndReported(
        [Values("NavigateAsync", "Page.navigate", "link", "form")] string by,
        [Values(FilteredUrl, BadPortUrl)] string url)
    {
        using var server = new LoopbackServer();
        server.MapHtml("/page", $"<title>stays</title><a href='{url}'>go</a><form method='post' action='{url}'><input name='a' value='b'></form>");

        await using var fixture = await NetworkFixture.OpenAsync(server, urlFilter: static uri => uri.IsLoopback);
        await fixture.NavigateAsync("/page");

        var (errorText, blockedReason) = url == FilteredUrl ? ("net::ERR_BLOCKED_BY_CLIENT", "other") : ("net::ERR_UNSAFE_PORT", null);
        string? answered = null;
        switch (by)
        {
            case "NavigateAsync":
                await fixture.Page.Awaiting(page => page.NavigateAsync(url)).Should().ThrowAsync<NavigationFailedException>();
                break;
            case "Page.navigate":
                var reply = await fixture.Session.ResultAsync("Page.navigate", $$"""{"url":"{{url}}"}""", fixture.Attachment);
                reply.GetProperty("errorText").GetString().Should().Be(errorText);
                answered = reply.GetProperty("loaderId").GetString();
                break;
            case "link":
                await fixture.Page.EvaluateAsync("document.querySelector('a').click()");
                break;
            default:
                await fixture.Page.EvaluateAsync("document.forms[0].submit()");
                break;
        }

        var failed = await fixture.FailureOfAsync(url);
        failed.GetProperty("errorText").GetString().Should().Be(errorText);
        failed.GetProperty("type").GetString().Should().Be("Document");
        failed.GetProperty("canceled").GetBoolean().Should().BeFalse();
        (failed.TryGetProperty("blockedReason", out var reason) ? reason.GetString() : null).Should().Be(blockedReason);

        var requestId = failed.GetProperty("requestId").GetString();
        var sent = fixture.Session.EventsOf("Network.requestWillBeSent", fixture.Attachment)
            .Select(entry => entry.GetProperty("params"))
            .Single(entry => entry.GetProperty("request").GetProperty("url").GetString() == url);
        sent.GetProperty("requestId").GetString().Should().Be(requestId);
        sent.GetProperty("loaderId").GetString().Should().Be(requestId, "that is how a client knows the request of a navigation");
        sent.GetProperty("documentURL").GetString().Should().Be(url);
        if (answered is not null)
        {
            answered.Should().Be(requestId);
        }

        var method = by == "form" ? "POST" : "GET";
        sent.GetProperty("request").GetProperty("method").GetString().Should().Be(method);
        (sent.GetProperty("request").TryGetProperty("hasPostData", out var hasPostData) && hasPostData.GetBoolean()).Should().Be(by == "form");

        var listed = fixture.Page.Requests.Single(entry => entry.Url == url);
        listed.Method.Should().Be(method);
        listed.Initiator.Should().Be(RequestInitiator.Document);
        listed.NotFetchedReason.Should().Contain(url == FilteredUrl ? "URL filter" : "BlockBadPorts");
        listed.Failed.Should().BeFalse("it was never sent, so it is not a request that failed");
        (await fixture.Page.EvaluateAsync<string>("document.title")).Should().Be("stays");
    }

    /// <summary>A path made of the words that the codes used to be read from.</summary>
    private const string MisleadingPath = "/net::ERR_ACCESS_DENIED/abort/cancel/filter";

    /// <summary>
    /// The code of a failure comes from what happened. The message names the URL, and a URL can hold the words of any
    /// other failure.
    /// </summary>
    [TestCase("filter on a redirect", "net::ERR_BLOCKED_BY_CLIENT")]
    [TestCase("route", "net::ERR_CONNECTION_RESET")]
    [TestCase("connection", "net::ERR_CONNECTION_REFUSED")]
    [TestCase("too many redirects", "net::ERR_FAILED")]
    public async Task TheUrlDoesNotChooseTheCodeOfAFailure(string what, string errorText)
    {
        using var server = new LoopbackServer();
        server.MapHtml("/page", "<title>codes</title>");
        server.Map(MisleadingPath, _ => LoopbackResponse.Redirect(302, what == "filter on a redirect" ? "http://blocked.test" + MisleadingPath : MisleadingPath));

        var url = server.Url(MisleadingPath);
        if (what == "connection")
        {
            using var closed = new LoopbackServer();
            url = closed.Url(MisleadingPath);
        }

        await using var fixture = await NetworkFixture.OpenAsync(server, urlFilter: static uri => uri.IsLoopback);
        await fixture.NavigateAsync("/page");
        if (what == "route")
        {
            await fixture.Page.RouteAsync(static uri => uri.AbsolutePath == MisleadingPath, static request => request.AbortAsync("connectionreset"));
        }

        await fixture.Page.EvaluateAsync($"fetch('{url}', {{ mode: 'no-cors' }}).catch(() => {{}}); void 0");

        var failed = await fixture.FailureOfAsync(url);
        failed.GetProperty("errorText").GetString().Should().Be(errorText);
        failed.GetProperty("canceled").GetBoolean().Should().BeFalse();

        var reply = await fixture.Session.ResultAsync("Page.navigate", $$"""{"url":"{{url}}"}""", fixture.Attachment);
        reply.GetProperty("errorText").GetString().Should().Be(errorText);
    }

    /// <summary>
    /// A cancellation behind a failure says how an attempt of the host's client ended, as with a handler that retries or
    /// has a timeout of its own. Nobody gave the request up, and a client takes a cancelled one for deliberate.
    /// </summary>
    [Test]
    public async Task ACancellationBehindAFailureIsNoCancelledRequest()
    {
        using var server = new LoopbackServer();
        server.MapHtml("/page", "<title>retries</title>");
        using var client = new HttpClient(new GivesUpHandler { InnerHandler = new SocketsHttpHandler { AllowAutoRedirect = false } });

        await using var fixture = await NetworkFixture.OpenAsync(server, configureContext: options => options.HttpClient = client);
        await fixture.NavigateAsync("/page");
        await fixture.Page.EvaluateAsync("fetch('/fails').catch(() => {}); void 0");

        var failed = await fixture.FailureOfAsync(server.Url("/fails"));
        failed.GetProperty("errorText").GetString().Should().Be("net::ERR_FAILED");
        failed.GetProperty("canceled").GetBoolean().Should().BeFalse();

        var reply = await fixture.Session.ResultAsync("Page.navigate", $$"""{"url":"{{server.Url("/fails")}}"}""", fixture.Attachment);
        reply.GetProperty("errorText").GetString().Should().Be("net::ERR_FAILED");
    }

    private sealed class GivesUpHandler : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => request.RequestUri!.AbsolutePath == "/fails"
                ? throw new HttpRequestException("Every attempt failed.", new TaskCanceledException("The attempt took too long."))
                : base.SendAsync(request, cancellationToken);
    }

    /// <summary>The origin that does not share its answer refused nothing for the client, whatever its URL says.</summary>
    [Test]
    public async Task AnAnswerThatCorsKeepsFromScriptIsAPlainFailure()
    {
        using var server = new LoopbackServer();
        using var other = new LoopbackServer();
        server.MapHtml("/page", "<title>cors</title>");
        other.Map(MisleadingPath, _ => LoopbackResponse.Text("secret"));

        await using var fixture = await NetworkFixture.OpenAsync(server, urlFilter: static uri => uri.IsLoopback);
        await fixture.NavigateAsync("/page");
        await fixture.Page.EvaluateAsync($"fetch('{other.Url(MisleadingPath)}').catch(() => {{}}); void 0");

        var failed = await fixture.FailureOfAsync(other.Url(MisleadingPath));
        failed.GetProperty("errorText").GetString().Should().Be("net::ERR_FAILED");
        failed.GetProperty("canceled").GetBoolean().Should().BeFalse();
    }

    /// <summary>A request that script gives up is a cancelled one, before its answer and in the middle of it.</summary>
    [TestCase("const c = new AbortController(); fetch('{0}', {{ signal: c.signal }}).catch(() => {{}}); window.stopIt = () => c.abort()", false)]
    [TestCase("const c = new AbortController(); fetch('{0}', {{ signal: c.signal }}).then(r => r.text()).catch(() => {{}}); window.stopIt = () => c.abort()", true)]
    [TestCase("const x = new XMLHttpRequest(); x.open('GET', '{0}'); x.send(); window.stopIt = () => x.abort()", false)]
    [TestCase("const s = new EventSource('{0}'); window.stopIt = () => s.close()", false)]
    public async Task ARequestThatScriptGivesUpIsCancelled(string script, bool answered)
    {
        var hold = new ResponseHold();
        using var server = new LoopbackServer();
        server.MapHtml("/page", "<title>gives up</title>");
        server.Map("/slow", _ => LoopbackResponse.Text("slow").HeldBy(hold, headers: !answered));

        await using var fixture = await NetworkFixture.OpenAsync(server);
        await fixture.NavigateAsync("/page");
        await fixture.Page.EvaluateAsync(string.Format(CultureInfo.InvariantCulture, script, server.Url("/slow")) + "; void 0");
        await fixture.RequestIdAsync("/slow");
        if (answered)
        {
            await fixture.WaitForCountAsync("Network.responseReceived", 2);
        }

        await fixture.Page.EvaluateAsync("stopIt()");

        var failed = await fixture.FailureOfAsync(server.Url("/slow"));
        failed.GetProperty("errorText").GetString().Should().Be("net::ERR_ABORTED");
        failed.GetProperty("canceled").GetBoolean().Should().BeTrue();
    }

    /// <summary>
    /// <c>urlPatterns</c> are URLPattern constructor strings, and a page's own <c>fetch</c> to a URL one matches
    /// fails with the <c>blockedReason</c> Chrome reports for it —
    /// https://chromedevtools.github.io/devtools-protocol/tot/Network/#method-setBlockedURLs.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Chromium's renderer (<c>InspectorNetworkAgent::ShouldBlockRequest</c>) matches each entry with
    /// <c>SimpleUrlPatternMatcher</c>, component by component and case-sensitively, so <c>:file</c> is one path
    /// segment — which the older <c>*</c> glob cannot say — and <c>*.example.com</c> names a subdomain.
    /// </para>
    /// <para>
    /// The hosts are not the loopback origin, so the context's client answers them in-process: a blocked request
    /// that slipped through would be answered there rather than reach the network, which is also what the test
    /// reads to prove that none did.
    /// </para>
    /// </remarks>
    [Test]
    public async Task AUrlPatternBlocksWhatUrlPatternMatches()
    {
        using var server = new LoopbackServer();
        using var hosts = new InProcessHosts(server);
        await using var fixture = await OpenBlockingFixtureAsync(server, hosts);

        await fixture.Session.ResultAsync(
            "Network.setBlockedURLs",
            BlockPatterns(Block("*://*.example.com/*"), Block("https://example.org/:file"), Block("https://example.net/data")),
            fixture.Attachment);

        (await FetchAsync(fixture, "https://example.org/data")).Should().Be("refused");
        var failed = await fixture.FailureOfAsync("https://example.org/data");
        failed.GetProperty("errorText").GetString().Should().Be("net::ERR_BLOCKED_BY_CLIENT");
        failed.GetProperty("blockedReason").GetString().Should().Be("inspector");

        (await FetchAsync(fixture, "http://cdn.example.com/tracker.js")).Should().Be("refused");
        (await FetchAsync(fixture, "http://example.com/data")).Should().Be("went", "*.example.com names a subdomain, and URLPattern reads it so");
        (await FetchAsync(fixture, "https://example.org/a/b")).Should().Be("went", "a named group matches one path segment");
        (await FetchAsync(fixture, "http://example.org/data")).Should().Be("went", "the pattern names https and nothing else");
        (await FetchAsync(fixture, "https://example.net/Data")).Should().Be("went", "a pattern is matched case-sensitively");
        (await FetchAsync(fixture)).Should().Be("went", "the origin is on no pattern");

        hosts.Answered.Should().Equal(
            ["http://example.com/data", "https://example.org/a/b", "http://example.org/data", "https://example.net/Data"],
            "a blocked request is refused before any connection is opened");
    }

    /// <summary>
    /// The first of the <c>urlPatterns</c> that matches decides, allowing as well as blocking, and the deprecated
    /// <c>urls</c> are read only when none of them matched.
    /// </summary>
    /// <remarks>
    /// That is the protocol's word — <c>block: false</c> lets a request through "even if it matches a later
    /// <c>BlockPattern</c>", and the patterns "take precedence over any wildcard patterns defined in <c>urls</c>" —
    /// and Chromium's <c>ShouldBlockRequest</c> returns on the first pattern that matches, whichever its flag.
    /// </remarks>
    [Test]
    public async Task TheFirstMatchingPatternDecidesBeforeAnyGlobIsRead()
    {
        using var server = new LoopbackServer();
        using var hosts = new InProcessHosts(server);
        await using var fixture = await OpenBlockingFixtureAsync(server, hosts);

        await fixture.Session.ResultAsync(
            "Network.setBlockedURLs",
            BlockPatternsAndUrls(["example"], Block("http://example.com/data", block: false), Block("*://example.com/*")),
            fixture.Attachment);

        (await FetchAsync(fixture, "http://example.com/data")).Should().Be("went",
            "an allowance is not overridden by a later pattern, nor by a glob that matches the same URL");
        (await FetchAsync(fixture, "http://example.com/other")).Should().Be("refused", "the second pattern matches");
        (await FetchAsync(fixture, "http://example.net/data")).Should().Be("refused",
            "no pattern matches, so the globs are read, and 'example' is anywhere in the URL");
        (await FetchAsync(fixture, "http://other.test/data")).Should().Be("went");

        hosts.Answered.Should().Equal(["http://example.com/data", "http://other.test/data"]);
    }

    /// <summary>
    /// The deprecated <c>urls</c> are still honoured, as Chromium's own glob reads them: literal text, <c>*</c>
    /// for any run of characters, and an implicit <c>*</c> at either end.
    /// </summary>
    /// <remarks>
    /// Chromium's <c>Matches</c> in <c>inspector_network_agent.cc</c> finds each piece between the stars in order,
    /// each after the last, and nothing anchors the first or the last — so a glob with no star at all blocks every
    /// URL that contains it. It is a case-sensitive search over the URL's serialization.
    /// </remarks>
    [Test]
    public async Task AGlobIsMatchedAnywhereInTheUrlAsChromeMatchesIt()
    {
        using var server = new LoopbackServer();
        using var hosts = new InProcessHosts(server);
        await using var fixture = await OpenBlockingFixtureAsync(server, hosts);

        await fixture.Session.ResultAsync("Network.setBlockedURLs", """{"urls":["tracker.js"]}""", fixture.Attachment);
        (await FetchAsync(fixture, "http://cdn.other.test/tracker.js?v=2")).Should().Be("refused",
            "a glob with no star matches wherever it occurs");
        (await FetchAsync(fixture, "http://cdn.other.test/TRACKER.js")).Should().Be("went", "a glob is matched case-sensitively");

        await fixture.Session.ResultAsync("Network.setBlockedURLs", """{"urls":["http://*.other.test/*.js"]}""", fixture.Attachment);
        (await FetchAsync(fixture, "http://cdn.other.test/app.js?x=1")).Should().Be("refused");
        (await FetchAsync(fixture, "https://cdn.other.test/app.js")).Should().Be("went", "the text between the stars is literal");

        // A command naming nothing clears the block.
        await fixture.Session.ResultAsync("Network.setBlockedURLs", "{}", fixture.Attachment);
        (await FetchAsync(fixture, "http://cdn.other.test/tracker.js?v=2")).Should().Be("went");

        hosts.Answered.Should().Equal(
            ["http://cdn.other.test/TRACKER.js", "https://cdn.other.test/app.js", "http://cdn.other.test/tracker.js?v=2"]);
    }

    /// <summary>
    /// A pattern that is not an absolute URLPattern this browser can match is refused in Chrome's words, and the
    /// refusal changes nothing — neither the block in force nor the rest of the same command.
    /// </summary>
    /// <remarks>
    /// Chromium's <c>InspectorNetworkAgent::setBlockedURLs</c> compiles every entry with
    /// <c>SimpleUrlPatternMatcher</c> before it clears anything, and answers the first that fails with
    /// <c>-32602 Pattern "…" failed to parse as a URLPattern.</c>: a relative pattern (there is no base URL), an
    /// empty one, one with a regexp group, which that matcher refuses, and one that does not parse at all.
    /// </remarks>
    [Test]
    public async Task APatternThatIsNotOneIsRefusedAndChangesNothing()
    {
        using var server = new LoopbackServer();
        using var hosts = new InProcessHosts(server);
        await using var fixture = await OpenBlockingFixtureAsync(server, hosts);

        await fixture.Session.ResultAsync(
            "Network.setBlockedURLs", BlockPatternsAndUrls(["other.test"], Block(server.Url("/data"))), fixture.Attachment);
        (await FetchAsync(fixture)).Should().Be("refused");
        (await FetchAsync(fixture, "http://other.test/data")).Should().Be("refused");

        foreach (var refused in new[] { "/other", "", @"https://example.com/(\d+)", @"https://example.com/:id(\d+)", "https://example.com/(" })
        {
            var error = await fixture.Session.ErrorAsync(
                "Network.setBlockedURLs", BlockPatternsAndUrls(["*"], Block("*://*:*/*"), Block(refused)), fixture.Attachment);
            error.GetProperty("code").GetInt32().Should().Be(-32602, "'{0}' is not an absolute pattern without a regexp group", refused);
            error.GetProperty("message").GetString().Should().Be($"Pattern \"{refused}\" failed to parse as a URLPattern.");
        }

        (await FetchAsync(fixture, "/other")).Should().Be("went", "neither the pattern beside a refused one nor the globs were applied");
        (await FetchAsync(fixture)).Should().Be("refused", "a refused command leaves the block in force as it was");
        (await FetchAsync(fixture, "http://other.test/data")).Should().Be("refused", "and the globs in force with it");
        hosts.Answered.Should().BeEmpty();
    }

    /// <summary>
    /// A page at <c>/page</c> on the loopback origin, and a <c>/data</c> and an <c>/other</c> to fetch, in the
    /// browser's default context with <paramref name="hosts"/> sending its requests.
    /// </summary>
    private static async Task<NetworkFixture> OpenBlockingFixtureAsync(LoopbackServer server, InProcessHosts hosts)
    {
        server.MapHtml("/page", "<html><body>ok</body></html>");
        server.Map("/data", _ => LoopbackResponse.Text("went"));
        server.Map("/other", _ => LoopbackResponse.Text("went"));

        var fixture = await NetworkFixture.OpenOnDefaultContextAsync(server, hosts.Client);
        await fixture.NavigateAsync("/page");
        return fixture;
    }

    /// <summary>One <c>Network.BlockPattern</c>.</summary>
    private static string Block(string urlPattern, bool block = true)
        => $$"""{"urlPattern":{{JsonSerializer.Serialize(urlPattern)}},"block":{{(block ? "true" : "false")}}}""";

    /// <summary><c>setBlockedURLs</c>' parameters: these <c>urlPatterns</c>, and no <c>urls</c>.</summary>
    private static string BlockPatterns(params string[] patterns) => $$"""{"urlPatterns":[{{string.Join(",", patterns)}}]}""";

    /// <summary><c>setBlockedURLs</c>' parameters: these <c>urlPatterns</c>, and the deprecated <paramref name="urls"/> beside them.</summary>
    private static string BlockPatternsAndUrls(string[] urls, params string[] patterns)
        => $$"""{"urlPatterns":[{{string.Join(",", patterns)}}],"urls":{{JsonSerializer.Serialize(urls)}}}""";

    /// <summary>
    /// A handler that sends what is addressed to the loopback origin over a real socket and answers every other
    /// host in-process, recording the URLs it answered — so a test can name hosts on the internet and reach none.
    /// </summary>
    private sealed class InProcessHosts : DelegatingHandler
    {
        private readonly LoopbackServer _origin;
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _answered = new();

        internal InProcessHosts(LoopbackServer origin)
            : base(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            _origin = origin;
            Client = new HttpClient(this, disposeHandler: false);
        }

        /// <summary>The client a context sends its requests with.</summary>
        internal HttpClient Client { get; }

        /// <summary>Every URL answered in-process, in the order it was asked for.</summary>
        internal IReadOnlyList<string> Answered => [.. _answered];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri is { } uri && _origin.Owns(uri))
            {
                return base.SendAsync(request, cancellationToken);
            }

            _answered.Enqueue(request.RequestUri!.AbsoluteUri);
            var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("went"),
                RequestMessage = request,
            };
            response.Headers.Add("Access-Control-Allow-Origin", "*");
            return Task.FromResult(response);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Client.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    [Test]
    public async Task ExtraHeadersReachTheServerOnEveryRequest()
    {
        using var server = new LoopbackServer();
        server.Map("/probe.js", _ => LoopbackResponse.Script("globalThis.__probed = true;"));
        server.MapHtml("/page", "<html><head><script src=\"/probe.js\"></script></head><body>ok</body></html>");

        await using var fixture = await NetworkFixture.OpenAsync(server);
        await fixture.Session.ResultAsync(
            "Network.setExtraHTTPHeaders",
            """{"headers":{"X-Jint":"present","Accept-Language":"fi-FI"}}""",
            fixture.Attachment);

        await fixture.NavigateAsync("/page");
        await fixture.Page.WaitForIdleAsync(TimeSpan.FromSeconds(10));

        var document = server.Received.Single(request => request.Path == "/page");
        document.Header("X-Jint").Should().Be("present");
        document.Header("Accept-Language").Should().Be("fi-FI");

        var script = server.Received.Single(request => request.Path == "/probe.js");
        script.Header("X-Jint").Should().Be("present");
    }

    [Test]
    public async Task AUserAgentOverrideIsWhatTheServerSees()
    {
        using var server = new LoopbackServer();
        server.MapHtml("/page", "<html><body>ok</body></html>");

        await using var fixture = await NetworkFixture.OpenAsync(server);
        await fixture.Session.ResultAsync(
            "Network.setUserAgentOverride",
            """{"userAgent":"JintProbe/1.0","acceptLanguage":"sv-SE","platform":"Linux x86_64"}""",
            fixture.Attachment);

        await fixture.NavigateAsync("/page");

        var document = server.Received.Single(request => request.Path == "/page");
        document.Header("User-Agent").Should().Be("JintProbe/1.0");
        document.Header("Accept-Language").Should().Be("sv-SE");
    }

    [Test]
    public async Task GoingOfflineFailsEveryRequestWithChromesOwnCode()
    {
        using var server = new LoopbackServer();
        server.MapHtml("/page", "<html><body>ok</body></html>");

        await using var fixture = await NetworkFixture.OpenAsync(server);
        await fixture.Session.ResultAsync(
            "Network.emulateNetworkConditions",
            """{"offline":true,"latency":0,"downloadThroughput":-1,"uploadThroughput":-1}""",
            fixture.Attachment);

        var reply = await fixture.Session.ResultAsync(
            "Page.navigate",
            $$"""{"url":"{{server.Url("/page")}}"}""",
            fixture.Attachment);

        reply.GetProperty("errorText").GetString().Should().Be("net::ERR_INTERNET_DISCONNECTED");

        var failed = await fixture.EventAsync("Network.loadingFailed");
        failed.GetProperty("errorText").GetString().Should().Be("net::ERR_INTERNET_DISCONNECTED");

        server.Received.Should().BeEmpty("offline means no socket is opened at all");
    }

    /// <summary>
    /// <c>Network.overrideNetworkState</c> is what <c>navigator.onLine</c> answers, and it fails no request —
    /// https://chromedevtools.github.io/devtools-protocol/tot/Network/#method-overrideNetworkState.
    /// </summary>
    /// <remarks>
    /// Chrome splits what <c>emulateNetworkConditions</c> did in two, and PuppeteerSharp 25.14 sends both halves:
    /// this command is what the page <i>believes</i>, and <c>emulateNetworkConditionsByRule</c> is what the
    /// transport does. Each change fires HTML's <c>offline</c> or <c>online</c> event at the window, once per
    /// change rather than once per command.
    /// </remarks>
    [Test]
    public async Task OverridingTheNetworkStateIsWhatTheNavigatorAnswersAndFailsNoRequest()
    {
        using var server = new LoopbackServer();
        await using var fixture = await OpenOfflineFixtureAsync(server);

        (await OnLineAsync(fixture)).Should().BeTrue();

        await fixture.Session.ResultAsync("Network.overrideNetworkState", NetworkState(offline: true), fixture.Attachment);
        await fixture.Session.ResultAsync("Network.overrideNetworkState", NetworkState(offline: true), fixture.Attachment);

        (await OnLineAsync(fixture)).Should().BeFalse();
        (await FetchAsync(fixture)).Should().Be("went", "the navigator's state is not the transport's");

        // Turning it back off is the same command.
        await fixture.Session.ResultAsync("Network.overrideNetworkState", NetworkState(offline: false), fixture.Attachment);

        (await OnLineAsync(fixture)).Should().BeTrue();
        (await fixture.Page.EvaluateAsync<string>("heard.join()")).Should().Be("offline,online");
    }

    /// <summary>
    /// <c>Network.emulateNetworkConditionsByRule</c> with a global entry — an empty <c>urlPattern</c> — fails
    /// every request as offline, and an empty list lifts it —
    /// https://chromedevtools.github.io/devtools-protocol/tot/Network/#method-emulateNetworkConditionsByRule.
    /// </summary>
    [Test]
    public async Task AGlobalRuleFailsEveryRequestAndAnEmptyListLiftsIt()
    {
        using var server = new LoopbackServer();
        await using var fixture = await OpenOfflineFixtureAsync(server);

        var result = await fixture.Session.ResultAsync(
            "Network.emulateNetworkConditionsByRule", Rules(Rule(offline: true), Rule(offline: false)), fixture.Attachment);

        var ruleIds = result.GetProperty("ruleIds").EnumerateArray().Select(id => id.GetString()).ToArray();
        ruleIds.Should().HaveCount(2, "there is one identifier per entry").And.OnlyHaveUniqueItems();

        // The first entry that matches wins, and both match: offline.
        (await FetchAsync(fixture)).Should().Be("refused");
        var failed = await fixture.EventAsync("Network.loadingFailed");
        failed.GetProperty("errorText").GetString().Should().Be("net::ERR_INTERNET_DISCONNECTED");
        server.Received.Should().NotContain(request => request.Path == "/data", "offline means no socket is opened at all");

        (await OnLineAsync(fixture)).Should().BeTrue("a rule shapes the transport and leaves the navigator alone");

        // The same two entries the other way round: the first one is online, so nothing is refused.
        await fixture.Session.ResultAsync(
            "Network.emulateNetworkConditionsByRule", Rules(Rule(offline: false), Rule(offline: true)), fixture.Attachment);
        (await FetchAsync(fixture)).Should().Be("went");

        await fixture.Session.ResultAsync(
            "Network.emulateNetworkConditionsByRule", Rules(Rule(offline: true)), fixture.Attachment);
        (await FetchAsync(fixture)).Should().Be("refused");

        // Turning it back off: a list with no entries is a transport with no conditions.
        (await fixture.Session.ResultAsync("Network.emulateNetworkConditionsByRule", Rules(), fixture.Attachment))
            .GetProperty("ruleIds").GetArrayLength().Should().Be(0);
        (await FetchAsync(fixture)).Should().Be("went");
    }

    /// <summary>
    /// The deprecated top-level <c>offline</c> of <c>emulateNetworkConditionsByRule</c> is read the way Chrome
    /// reads it: it overrides every entry's own, and with no entries there is nothing for it to apply to.
    /// </summary>
    [Test]
    public async Task TheDeprecatedTopLevelOfflineOverridesEveryEntry()
    {
        using var server = new LoopbackServer();
        await using var fixture = await OpenOfflineFixtureAsync(server);

        await fixture.Session.ResultAsync(
            "Network.emulateNetworkConditionsByRule",
            $$"""{"offline":true,"matchedNetworkConditions":[{{Rule(offline: false)}}]}""",
            fixture.Attachment);
        (await FetchAsync(fixture)).Should().Be("refused");

        await fixture.Session.ResultAsync(
            "Network.emulateNetworkConditionsByRule",
            """{"offline":true,"matchedNetworkConditions":[]}""",
            fixture.Attachment);
        (await FetchAsync(fixture)).Should().Be("went", "Chrome matches requests against entries, and there are none");

        // PuppeteerSharp's BlockList sends exactly this: the top-level offline beside one offline entry per pattern.
        // The override reaches the requests an entry matches and no others.
        await fixture.Session.ResultAsync(
            "Network.emulateNetworkConditionsByRule",
            $$"""{"offline":true,"matchedNetworkConditions":[{{Rule(offline: false, urlPattern: server.Url("/data"))}}]}""",
            fixture.Attachment);
        (await FetchAsync(fixture)).Should().Be("refused", "the top-level offline overrides the entry's own");
        (await FetchAsync(fixture, "/other")).Should().Be("went", "no entry matches it, so nothing is there to override");
    }

    /// <summary>
    /// An entry scoped to a URL pattern fails the requests it matches and no others —
    /// https://chromedevtools.github.io/devtools-protocol/tot/Network/#type-NetworkConditions.
    /// </summary>
    /// <remarks>
    /// The pattern is the URLPattern constructor-string syntax the protocol names, compiled on the page loop and
    /// matched on the transport thread that decides the request; nothing about it may wait for the loop.
    /// </remarks>
    [Test]
    public async Task AUrlScopedRuleFailsOnlyTheRequestsItMatches()
    {
        using var server = new LoopbackServer();
        await using var fixture = await OpenOfflineFixtureAsync(server);

        var result = await fixture.Session.ResultAsync(
            "Network.emulateNetworkConditionsByRule",
            Rules(Rule(offline: true, urlPattern: server.Url("/data")), Rule(offline: true, urlPattern: "*://*.evil.test/*")),
            fixture.Attachment);
        result.GetProperty("ruleIds").GetArrayLength().Should().Be(2);

        (await FetchAsync(fixture)).Should().Be("refused");
        var failed = await fixture.EventAsync("Network.loadingFailed");
        failed.GetProperty("errorText").GetString().Should().Be("net::ERR_INTERNET_DISCONNECTED");
        server.Received.Should().NotContain(request => request.Path == "/data", "offline means no socket is opened at all");

        (await FetchAsync(fixture, "/other")).Should().Be("went", "the pattern names /data and nothing else");
        (await FetchAsync(fixture, "/data?q=1")).Should().Be("refused", "a pattern that names no search matches any search");
        (await OnLineAsync(fixture)).Should().BeTrue("a rule shapes the transport and leaves the navigator alone");

        // The same command with no entries lifts it.
        await fixture.Session.ResultAsync("Network.emulateNetworkConditionsByRule", Rules(), fixture.Attachment);
        (await FetchAsync(fixture)).Should().Be("went");
    }

    /// <summary>
    /// The first entry that matches a request decides it, whatever later entries say —
    /// https://chromedevtools.github.io/devtools-protocol/tot/Network/#method-emulateNetworkConditionsByRule.
    /// </summary>
    /// <remarks>
    /// PuppeteerSharp's <c>Allowlist</c> is the first shape below: an online entry per allowed pattern, then a
    /// global offline entry for everything else. Chromium's network service keeps the order exactly, because it
    /// mints a distinct rule identifier per entry and so never merges two entries with the same conditions.
    /// </remarks>
    [Test]
    public async Task TheFirstMatchingEntryDecides()
    {
        using var server = new LoopbackServer();
        await using var fixture = await OpenOfflineFixtureAsync(server);
        var data = server.Url("/data");
        const string Everything = "*://*:*/*";

        // The allow-list shape: /data is let through, everything else is offline.
        await fixture.Session.ResultAsync(
            "Network.emulateNetworkConditionsByRule", Rules(Rule(offline: false, urlPattern: data), Rule(offline: true)), fixture.Attachment);
        (await FetchAsync(fixture)).Should().Be("went");
        (await FetchAsync(fixture, "/other")).Should().Be("refused");

        // A global entry first matches everything, so the allowance after it is never read.
        await fixture.Session.ResultAsync(
            "Network.emulateNetworkConditionsByRule", Rules(Rule(offline: true), Rule(offline: false, urlPattern: data)), fixture.Attachment);
        (await FetchAsync(fixture)).Should().Be("refused");

        // Two patterns that both match /data: whichever comes first wins, in both orders.
        await fixture.Session.ResultAsync(
            "Network.emulateNetworkConditionsByRule",
            Rules(Rule(offline: true, urlPattern: data), Rule(offline: false, urlPattern: Everything)),
            fixture.Attachment);
        (await FetchAsync(fixture)).Should().Be("refused");
        (await FetchAsync(fixture, "/other")).Should().Be("went");

        await fixture.Session.ResultAsync(
            "Network.emulateNetworkConditionsByRule",
            Rules(Rule(offline: false, urlPattern: Everything), Rule(offline: true, urlPattern: data)),
            fixture.Attachment);
        (await FetchAsync(fixture)).Should().Be("went");

        // An online entry, an offline one and another online one with the same conditions as the first: grouping
        // the two online entries together would put the offline entry last and let /data through.
        await fixture.Session.ResultAsync(
            "Network.emulateNetworkConditionsByRule",
            Rules(
                Rule(offline: false, urlPattern: server.Url("/other")),
                Rule(offline: true, urlPattern: data),
                Rule(offline: false, urlPattern: Everything)),
            fixture.Attachment);
        (await FetchAsync(fixture)).Should().Be("refused");
        (await FetchAsync(fixture, "/other")).Should().Be("went");
    }

    /// <summary>
    /// A redirect into a URL-scoped rule fails at the hop that enters it, because every hop is a request the
    /// rules are asked about — the same per-hop rule a <c>UrlFilter</c> keeps.
    /// </summary>
    [Test]
    public async Task ARedirectIntoAUrlScopedRuleFailsAtTheHopThatEntersIt()
    {
        using var server = new LoopbackServer();
        server.Map("/hop", _ => LoopbackResponse.Redirect(302, "/data"));
        await using var fixture = await OpenOfflineFixtureAsync(server);

        await fixture.Session.ResultAsync(
            "Network.emulateNetworkConditionsByRule", Rules(Rule(offline: true, urlPattern: server.Url("/data"))), fixture.Attachment);

        (await FetchAsync(fixture, "/hop")).Should().Be("refused");
        server.Received.Should().Contain(request => request.Path == "/hop", "the first hop matches nothing and goes out");
        server.Received.Should().NotContain(request => request.Path == "/data", "the hop into the pattern never opens a socket");
    }

    /// <summary>
    /// A pattern this browser cannot match is refused in Chrome's words, and the refusal changes nothing —
    /// neither the conditions already in force nor the other entries of the same command.
    /// </summary>
    /// <remarks>
    /// Chrome answers <c>-32602 Pattern "…" failed to parse as a URLPattern.</c> for a string that is not an
    /// absolute pattern, and for one with a regexp group, which its network service refuses because the body of
    /// one is a user-written regular expression. Here the body is JavaScript regular-expression source, which only
    /// the engine can read, and a request is decided where the engine is out of reach.
    /// </remarks>
    [Test]
    public async Task APatternThatCannotBeMatchedIsRefusedAndChangesNothing()
    {
        using var server = new LoopbackServer();
        await using var fixture = await OpenOfflineFixtureAsync(server);

        await fixture.Session.ResultAsync(
            "Network.emulateNetworkConditionsByRule", Rules(Rule(offline: true, urlPattern: server.Url("/data"))), fixture.Attachment);
        (await FetchAsync(fixture)).Should().Be("refused");

        const string RegexpGroup = @"https://example.com/(\d+)";
        var error = await fixture.Session.ErrorAsync(
            "Network.emulateNetworkConditionsByRule",
            Rules(Rule(offline: true), Rule(offline: true, urlPattern: RegexpGroup)),
            fixture.Attachment);
        error.GetProperty("code").GetInt32().Should().Be(-32602);
        error.GetProperty("message").GetString().Should().Be($"Pattern \"{RegexpGroup}\" failed to parse as a URLPattern.");
        error.GetProperty("data").GetString().Should().Contain("Regexp groups");

        // A named group with a regexp body is a regexp group too.
        (await fixture.Session.ErrorAsync(
            "Network.emulateNetworkConditionsByRule", Rules(Rule(offline: true, urlPattern: @"https://example.com/:id(\d+)")), fixture.Attachment))
            .GetProperty("code").GetInt32().Should().Be(-32602);

        // The protocol says a pattern must be absolute, and there is no base URL to resolve one against.
        var relative = await fixture.Session.ErrorAsync(
            "Network.emulateNetworkConditionsByRule", Rules(Rule(offline: true, urlPattern: "/other")), fixture.Attachment);
        relative.GetProperty("code").GetInt32().Should().Be(-32602);
        relative.GetProperty("data").GetString().Should().Contain("base URL");

        (await fixture.Session.ErrorAsync(
            "Network.emulateNetworkConditionsByRule", Rules(Rule(offline: true, urlPattern: "https://example.com/(")), fixture.Attachment))
            .GetProperty("code").GetInt32().Should().Be(-32602);

        (await FetchAsync(fixture)).Should().Be("refused", "a refused command leaves the conditions in force as they were");
        (await FetchAsync(fixture, "/other")).Should().Be("went", "the global offline entry beside the refused one was never applied");
    }

    /// <summary>
    /// The deprecated <c>emulateNetworkConditions</c> and the pair that replaced it write the same two states,
    /// so whichever form a client clears through, nothing stays set through the other — Chrome's arrangement.
    /// </summary>
    /// <remarks>
    /// In Chrome the old command is both halves at once: one global rule for the transport, and the navigator
    /// override. Each command replaces what it writes rather than merging into it, so the last writer of each
    /// half wins — which is also why clearing through only one half of the pair leaves the other half set.
    /// </remarks>
    [Test]
    public async Task TheOldCommandAndTheNewPairClearEachOther()
    {
        using var server = new LoopbackServer();
        await using var fixture = await OpenOfflineFixtureAsync(server);

        // Set through the old command, cleared through the new pair.
        await fixture.Session.ResultAsync("Network.emulateNetworkConditions", NetworkState(offline: true), fixture.Attachment);
        (await OnLineAsync(fixture)).Should().BeFalse("the old command is the navigator's state as well");
        (await FetchAsync(fixture)).Should().Be("refused");

        await fixture.Session.ResultAsync("Network.overrideNetworkState", NetworkState(offline: false), fixture.Attachment);
        await fixture.Session.ResultAsync("Network.emulateNetworkConditionsByRule", Rules(), fixture.Attachment);
        (await OnLineAsync(fixture)).Should().BeTrue();
        (await FetchAsync(fixture)).Should().Be("went");

        // Set through the new pair, which is what PuppeteerSharp 25.14 sends, cleared through the old command.
        await fixture.Session.ResultAsync("Network.overrideNetworkState", NetworkState(offline: true), fixture.Attachment);
        await fixture.Session.ResultAsync("Network.emulateNetworkConditionsByRule", Rules(Rule(offline: true)), fixture.Attachment);
        (await OnLineAsync(fixture)).Should().BeFalse();
        (await FetchAsync(fixture)).Should().Be("refused");

        await fixture.Session.ResultAsync("Network.emulateNetworkConditions", NetworkState(offline: false), fixture.Attachment);
        (await OnLineAsync(fixture)).Should().BeTrue();
        (await FetchAsync(fixture)).Should().Be("went");

        // Each half of the pair clears only its own half of what the old command set.
        await fixture.Session.ResultAsync("Network.emulateNetworkConditions", NetworkState(offline: true), fixture.Attachment);
        await fixture.Session.ResultAsync("Network.emulateNetworkConditionsByRule", Rules(), fixture.Attachment);
        (await FetchAsync(fixture)).Should().Be("went");
        (await OnLineAsync(fixture)).Should().BeFalse("no rule touches the navigator");

        await fixture.Session.ResultAsync("Network.overrideNetworkState", NetworkState(offline: false), fixture.Attachment);
        (await OnLineAsync(fixture)).Should().BeTrue();
        (await fixture.Page.EvaluateAsync<string>("heard.join()")).Should().Be("offline,online,offline,online,offline,online");
    }

    /// <summary>
    /// A page at <c>/page</c> listening for <c>offline</c> and <c>online</c>, and a <c>/data</c> and an <c>/other</c>
    /// to fetch.
    /// </summary>
    private static async Task<NetworkFixture> OpenOfflineFixtureAsync(LoopbackServer server)
    {
        server.MapHtml("/page", "<html><body>ok</body></html>");
        server.Map("/data", _ => LoopbackResponse.Text("went"));
        server.Map("/other", _ => LoopbackResponse.Text("went"));

        var fixture = await NetworkFixture.OpenAsync(server);
        await fixture.NavigateAsync("/page");
        await fixture.Page.EvaluateAsync(
            "window.heard = []; addEventListener('offline', () => heard.push('offline')); addEventListener('online', () => heard.push('online'));");

        return fixture;
    }

    private static async Task<bool> OnLineAsync(NetworkFixture fixture)
        => await fixture.Page.EvaluateAsync<bool>("navigator.onLine");

    /// <summary>Fetches <paramref name="path"/> from the page, answering its body or <c>refused</c>.</summary>
    private static async Task<string?> FetchAsync(NetworkFixture fixture, string path = "/data")
        => await fixture.Page.EvaluateAndAwaitAsync<string>(
            $"fetch({JsonSerializer.Serialize(path)}, {{cache: 'no-store'}}).then(r => r.text(), () => 'refused')");

    /// <summary>The parameters <c>emulateNetworkConditions</c> and <c>overrideNetworkState</c> share.</summary>
    private static string NetworkState(bool offline)
        => $$"""{"offline":{{(offline ? "true" : "false")}},"latency":0,"downloadThroughput":-1,"uploadThroughput":-1}""";

    /// <summary>One <c>Network.NetworkConditions</c> entry, global unless a pattern is named.</summary>
    private static string Rule(bool offline, string urlPattern = "")
        => $$"""{"urlPattern":{{JsonSerializer.Serialize(urlPattern)}},"offline":{{(offline ? "true" : "false")}},"latency":0,"downloadThroughput":-1,"uploadThroughput":-1}""";

    private static string Rules(params string[] rules) => $$"""{"matchedNetworkConditions":[{{string.Join(",", rules)}}]}""";

    /// <summary>
    /// <c>Network.setUserAgentOverride</c>'s three parameters all reach the document that is <b>already
    /// loaded</b>, with no navigation in between —
    /// https://chromedevtools.github.io/devtools-protocol/tot/Network/#method-setUserAgentOverride.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>This is the claim that was wrong rather than the code</b>
    /// (<see href="https://github.com/sebastienros/jint/issues/3701">#3701</see> item 5). The command's own
    /// documentation said <c>platform</c> reached the <i>next</i> document because "navigator.platform is
    /// installed when a page engine is built" — but it is not installed as a value, it is an accessor over
    /// the page's own <c>EmulationState</c>, so it has always answered on the next read. A client that
    /// believed the comment would have reloaded a page for nothing.
    /// </para>
    /// <para>
    /// <c>EmulationDomainTests.TheUserAgentOverrideIsWhatTheNavigatorAnswers</c> is the same assertion for
    /// the <c>Emulation</c> spelling of the command; the two write one field, and only that one was covered.
    /// </para>
    /// </remarks>
    [Test]
    public async Task TheNetworkCommandsPlatformReachesTheDocumentAlreadyLoaded()
    {
        using var server = new LoopbackServer();
        server.MapHtml("/page", "<html><body>ok</body></html>");

        await using var fixture = await NetworkFixture.OpenAsync(server);
        await fixture.NavigateAsync("/page");

        (await fixture.Page.EvaluateAsync<string>("navigator.platform")).Should().BeEmpty();

        await fixture.Session.ResultAsync(
            "Network.setUserAgentOverride",
            """{"userAgent":"ViaNetwork/1.0","acceptLanguage":"sv-SE","platform":"Win32"}""",
            fixture.Attachment);

        // No navigation between the command and the read: this is the document the command arrived on.
        (await fixture.Page.EvaluateAsync<string>("navigator.platform")).Should().Be("Win32");
        (await fixture.Page.EvaluateAsync<string>("navigator.userAgent")).Should().Be("ViaNetwork/1.0");
        (await fixture.Page.EvaluateAsync<string>("navigator.language")).Should().Be("sv-SE");

        // And it outlives the document, because the override is the page's rather than the engine's.
        await fixture.NavigateAsync("/page");

        (await fixture.Page.EvaluateAsync<string>("navigator.platform")).Should().Be("Win32");
        (await fixture.Page.EvaluateAsync<string>("navigator.userAgent")).Should().Be("ViaNetwork/1.0");
    }

    /// <summary>
    /// A <c>WebSocket</c> reaches a client as the <c>Network</c> domain's own four events rather than as a
    /// request — https://chromedevtools.github.io/devtools-protocol/tot/Network/#event-webSocketCreated.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A socket is deliberately not in the request log.</b> It stays open for as long as the page wants
    /// it, so an entry would leave a request outstanding for that whole time and a client waiting for the
    /// network to go quiet would wait for ever
    /// (<see href="https://github.com/sebastienros/jint/issues/3701">#3701</see> item 2).
    /// </para>
    /// <para>
    /// The URL here is one the context's own filter refuses, which is what lets this run with no WebSocket
    /// server: a refused socket is still created and still closes, which is the pair that proves the whole
    /// chain — the engine's observer, the recorder, the listener, the target, the domain, the client.
    /// <see cref="ASocketToTheOriginPutsItsHandshakeRequestOnTheWire"/> is the same chain with a real socket
    /// on a real origin, which adds the handshake request; what the handshake <i>response</i> carries is
    /// pinned one level down, in <c>Jint.Tests/Runtime/WebApi/WebSocketTests</c>, because raising it needs a
    /// server that answers <c>101</c> and the loopback server does not speak the upgrade.
    /// </para>
    /// </remarks>
    [Test]
    public async Task ASocketReachesAClientAsTheFourWebSocketEventsAndNotAsARequest()
    {
        using var server = new LoopbackServer();
        server.MapHtml("/page", "<html><body>ok</body></html>");

        await using var fixture = await NetworkFixture.OpenAsync(server);
        await fixture.NavigateAsync("/page");

        await fixture.Page.EvaluateAsync("new WebSocket('wss://elsewhere.invalid/socket');");

        var created = await fixture.Session.EventAsync("Network.webSocketCreated", sessionId: fixture.Attachment, timeoutSeconds: 30);
        created.GetProperty("url").GetString().Should().Be("wss://elsewhere.invalid/socket");

        var socketId = created.GetProperty("requestId").GetString();
        socketId.Should().StartWith("ws-", "a socket identifier is not a request identifier");

        var closed = await fixture.Session.EventAsync("Network.webSocketClosed", sessionId: fixture.Attachment, timeoutSeconds: 30);
        closed.GetProperty("requestId").GetString().Should().Be(socketId);

        // And nothing about it is in the request log, which is what keeps the network able to go quiet.
        fixture.Page.Requests.Should().NotContain(
            request => request.Url.StartsWith("wss:", StringComparison.Ordinal),
            "a socket is not a request and must not be one that never finishes");
    }

    /// <summary>
    /// The same chain with a socket that really goes out: the handshake request a page's <c>WebSocket</c>
    /// puts on the wire reaches a client as
    /// https://chromedevtools.github.io/devtools-protocol/tot/Network/#event-webSocketWillSendHandshakeRequest.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The filter is widened to the loopback port rather than to a scheme</b>, because the context's
    /// <c>UrlFilter</c> is shown the <c>ws:</c> URL and <see cref="LoopbackServer.Owns"/> requires
    /// <c>http</c>. One policy covers a document, its subresources and its sockets, which is the property
    /// being relied on here.
    /// </para>
    /// <para>
    /// The server answers an ordinary response rather than a <c>101</c>, so the connection fails — and by
    /// then every event but <c>webSocketHandshakeResponseReceived</c> has already been raised. Raising that
    /// one needs a server that speaks the upgrade, which this one deliberately does not; what it carries is
    /// pinned over a connection double in <c>Jint.Tests/Runtime/WebApi/WebSocketTests</c>.
    /// </para>
    /// </remarks>
    [Test]
    public async Task ASocketToTheOriginPutsItsHandshakeRequestOnTheWire()
    {
        using var server = new LoopbackServer();
        server.MapHtml("/page", "<html><body>ok</body></html>");

        await using var fixture = await NetworkFixture.OpenAsync(
            server,
            urlFilter: uri => uri.IsLoopback && uri.Port == server.Port);

        await fixture.NavigateAsync("/page");

        var url = string.Create(CultureInfo.InvariantCulture, $"ws://127.0.0.1:{server.Port}/socket");
        await fixture.Page.EvaluateAsync($"new WebSocket('{url}');");

        var created = await fixture.EventAsync("Network.webSocketCreated");
        created.GetProperty("url").GetString().Should().Be(url);
        var socketId = created.GetProperty("requestId").GetString();

        var handshake = await fixture.EventAsync("Network.webSocketWillSendHandshakeRequest");
        handshake.GetProperty("requestId").GetString().Should().Be(socketId);

        // The one header the connection sets for itself, and the page's own: a socket goes out claiming to
        // be the same browser the document's requests claim to be.
        var agent = await fixture.Page.EvaluateAsync<string>("navigator.userAgent");
        handshake.GetProperty("request").GetProperty("headers").GetProperty("user-agent").GetString().Should().Be(agent);

        var closed = await fixture.EventAsync("Network.webSocketClosed");
        closed.GetProperty("requestId").GetString().Should().Be(socketId);

        // And the origin really was asked to upgrade, which is what makes the events above a report of
        // something rather than a report of nothing.
        var received = server.Received.Single(request => request.Path == "/socket");
        received.Header("Upgrade").Should().Be("websocket");
        received.Header("User-Agent").Should().Be(agent);
    }

    [Test]
    public async Task CookiesRoundTripThroughTheContextsJar()
    {
        using var server = new LoopbackServer();
        server.MapHtml("/page", "<html><body>ok</body></html>");

        await using var fixture = await NetworkFixture.OpenAsync(server);
        await fixture.NavigateAsync("/page");

        var url = server.Url("/page");
        (await fixture.Session.ResultAsync(
            "Network.setCookie",
            $$"""{"name":"session","value":"abc","url":"{{url}}"}""",
            fixture.Attachment))
            .GetProperty("success").GetBoolean().Should().BeTrue();

        var cookies = (await fixture.Session.ResultAsync("Network.getCookies", "{}", fixture.Attachment)).GetProperty("cookies");
        cookies.EnumerateArray().Select(cookie => cookie.GetProperty("name").GetString()).Should().Contain("session");

        // The page sees the same jar, which is the whole point of the context owning it.
        (await fixture.Page.EvaluateAsync<string>("document.cookie")).Should().Contain("session=abc");

        await fixture.Session.ResultAsync("Network.deleteCookies", $$"""{"name":"session","url":"{{url}}"}""", fixture.Attachment);
        (await fixture.Page.EvaluateAsync<string>("document.cookie")).Should().NotContain("session=abc");

        await fixture.Session.ResultAsync("Network.setCookie", $$"""{"name":"other","value":"x","url":"{{url}}"}""", fixture.Attachment);
        await fixture.Session.ResultAsync("Network.clearBrowserCookies", null, fixture.Attachment);

        (await fixture.Session.ResultAsync("Network.getAllCookies", null, fixture.Attachment))
            .GetProperty("cookies").GetArrayLength().Should().Be(0);
    }

    [Test]
    public async Task StorageAnswersTheCookieCommandsEveryClientActuallySends()
    {
        using var server = new LoopbackServer();
        server.MapHtml("/page", "<html><body>ok</body></html>");

        await using var fixture = await NetworkFixture.OpenAsync(server);
        await fixture.NavigateAsync("/page");

        await fixture.Session.ResultAsync(
            "Storage.setCookies",
            $$"""{"cookies":[{"name":"visits","value":"3","url":"{{server.Url("/page")}}"}]}""",
            fixture.Attachment);

        var cookies = (await fixture.Session.ResultAsync("Storage.getCookies", "{}", fixture.Attachment)).GetProperty("cookies");
        cookies.EnumerateArray().Select(cookie => cookie.GetProperty("name").GetString()).Should().Contain("visits");

        await fixture.Session.ResultAsync("Storage.clearCookies", "{}", fixture.Attachment);
        (await fixture.Session.ResultAsync("Storage.getCookies", "{}", fixture.Attachment))
            .GetProperty("cookies").GetArrayLength().Should().Be(0);
    }

    [Test]
    public async Task ARequestBodyIsReadableBack()
    {
        using var server = new LoopbackServer();
        server.Map("/submit", _ => LoopbackResponse.Text("done"));
        server.MapHtml("/page", """
            <html><body><script>
              fetch('/submit', { method: 'POST', body: 'name=jint' });
            </script></body></html>
            """);

        await using var fixture = await NetworkFixture.OpenAsync(server);
        await fixture.NavigateAsync("/page");
        await fixture.Page.WaitForIdleAsync(TimeSpan.FromSeconds(10));
        await fixture.WaitForCountAsync("Network.requestWillBeSent", 2);

        var requestId = await fixture.RequestIdAsync("/submit");
        var post = await fixture.Session.ResultAsync(
            "Network.getRequestPostData",
            $$"""{"requestId":"{{requestId}}"}""",
            fixture.Attachment);

        post.GetProperty("postData").GetString().Should().Be("name=jint");
    }

    [Test]
    public async Task NothingIsReportedBeforeAClientEnablesTheDomain()
    {
        using var server = new LoopbackServer();
        server.MapHtml("/page", "<html><body>ok</body></html>");

        await using var session = await PageSession.CreateAsync(new BrowserContextOptions { UrlFilter = server.Owns });
        var page = await session.NewPageAsync();
        var target = await session.TargetForAsync(page);
        var attachment = await session.AttachAsync(target);

        await page.NavigateAsync(server.Url("/page"), new NavigationOptions { WaitUntil = WaitUntilState.Load });

        session.EventsOf("Network.requestWillBeSent", attachment).Should().BeEmpty(
            "a domain that has not been enabled says nothing, which is what keeps a page nobody is driving free of the cost");
    }

    /// <summary>A page, its target, an attachment with <c>Network</c> enabled, and an origin to load from.</summary>
    private sealed class NetworkFixture : IAsyncDisposable
    {
        private readonly LoopbackServer _server;

        private NetworkFixture(LoopbackServer server, PageSession session, Page page, string attachment, string frameId)
        {
            _server = server;
            Session = session;
            Page = page;
            Attachment = attachment;
            FrameId = frameId;
        }

        internal PageSession Session { get; }

        internal Page Page { get; }

        internal string Attachment { get; }

        internal string FrameId { get; }

        /// <param name="server">The origin the page loads from.</param>
        /// <param name="options">The browser's own options, or <see langword="null"/> for the defaults.</param>
        /// <param name="urlFilter">
        /// The context's policy, or <see langword="null"/> for <see cref="LoopbackServer.Owns"/>. A test that
        /// opens a socket passes one, because <c>Owns</c> requires the <c>http</c> scheme and the filter is
        /// shown the <c>ws:</c> URL.
        /// </param>
        internal static async Task<NetworkFixture> OpenAsync(
            LoopbackServer server,
            BrowserOptions? options = null,
            Func<Uri, bool>? urlFilter = null,
            Action<BrowserContextOptions>? configureContext = null)
        {
            var contextOptions = new BrowserContextOptions { UrlFilter = urlFilter ?? server.Owns };
            configureContext?.Invoke(contextOptions);
            return await AttachAsync(server, await PageSession.CreateAsync(contextOptions, options));
        }

        /// <summary>
        /// A fixture in the browser's <i>default</i> context, whose requests <paramref name="client"/> sends — so a
        /// test can name hosts other than the loopback origin and have them answered in-process.
        /// </summary>
        internal static async Task<NetworkFixture> OpenOnDefaultContextAsync(LoopbackServer server, HttpClient client)
            => await AttachAsync(server, await PageSession.CreateAsync(options: new BrowserOptions().ConfigureContext(o => o.HttpClient = client)));

        private static async Task<NetworkFixture> AttachAsync(LoopbackServer server, PageSession session)
        {
            var page = await session.NewPageAsync();
            var target = await session.TargetForAsync(page);
            var attachment = await session.AttachAsync(target);

            await session.EnablePageAsync(attachment);
            await session.ResultAsync("Network.enable", "{}", attachment);

            return new NetworkFixture(server, session, page, attachment, target.TargetId);
        }

        internal Task NavigateAsync(string path)
            => Page.NavigateAsync(_server.Url(path), new NavigationOptions { WaitUntil = WaitUntilState.Load });

        internal Task<JsonElement> EventAsync(string method) => Session.EventAsync(method, sessionId: Attachment, timeoutSeconds: 30);

        /// <summary>Waits for at least <paramref name="count"/> of one event and answers their parameters.</summary>
        internal async Task<JsonElement[]> WaitForCountAsync(string method, int count)
        {
            var deadline = Environment.TickCount64 + 30_000L;

            while (Environment.TickCount64 < deadline)
            {
                var events = Session.EventsOf(method, Attachment);
                if (events.Count >= count)
                {
                    return [.. events.Select(entry => entry.GetProperty("params"))];
                }

                await Task.Delay(10);
            }

            Assert.Fail($"only {Session.EventsOf(method, Attachment).Count} of {count} '{method}' events arrived within 30 seconds.");
            return [];
        }

        /// <summary>The identifier the client would address the request for <paramref name="path"/> by.</summary>
        internal async Task<string> RequestIdAsync(string path)
        {
            var url = _server.Url(path);
            var deadline = Environment.TickCount64 + 30_000L;

            while (Environment.TickCount64 < deadline)
            {
                foreach (var entry in Session.EventsOf("Network.requestWillBeSent", Attachment))
                {
                    var parameters = entry.GetProperty("params");
                    if (string.Equals(parameters.GetProperty("request").GetProperty("url").GetString(), url, StringComparison.Ordinal))
                    {
                        return parameters.GetProperty("requestId").GetString()!;
                    }
                }

                await Task.Delay(10);
            }

            Assert.Fail($"no requestWillBeSent named '{url}' arrived within 30 seconds.");
            return "";
        }

        /// <summary>The <c>loadingFailed</c> parameters of the request for <paramref name="url"/>.</summary>
        internal async Task<JsonElement> FailureOfAsync(string url)
        {
            var deadline = Environment.TickCount64 + 30_000L;

            while (Environment.TickCount64 < deadline)
            {
                var requestIds = Session.EventsOf("Network.requestWillBeSent", Attachment)
                    .Select(entry => entry.GetProperty("params"))
                    .Where(parameters => parameters.GetProperty("request").GetProperty("url").GetString() == url)
                    .Select(parameters => parameters.GetProperty("requestId").GetString())
                    .ToHashSet(StringComparer.Ordinal);

                foreach (var entry in Session.EventsOf("Network.loadingFailed", Attachment))
                {
                    var parameters = entry.GetProperty("params");
                    if (requestIds.Contains(parameters.GetProperty("requestId").GetString()))
                    {
                        return parameters;
                    }
                }

                await Task.Delay(10);
            }

            Assert.Fail($"no loadingFailed for '{url}' arrived within 30 seconds.");
            return default;
        }

        internal async Task WaitForDataAsync(string path, int bytes)
        {
            var requestId = await RequestIdAsync(path);
            var deadline = Environment.TickCount64 + 30_000L;
            while (Environment.TickCount64 < deadline)
            {
                var received = Session.EventsOf("Network.dataReceived", Attachment)
                    .Select(entry => entry.GetProperty("params"))
                    .Where(entry => entry.GetProperty("requestId").GetString() == requestId)
                    .Sum(entry => entry.GetProperty("dataLength").GetInt32());
                if (received >= bytes)
                {
                    return;
                }

                await Task.Delay(10);
            }

            Assert.Fail($"fewer than {bytes} response bytes arrived for '{path}' within 30 seconds");
        }

        internal async Task<JsonElement> BodyAsync(string path)
        {
            var requestId = await RequestIdAsync(path);
            return await Session.ResultAsync("Network.getResponseBody", $$"""{"requestId":"{{requestId}}"}""", Attachment);
        }

        public ValueTask DisposeAsync() => Session.DisposeAsync();
    }
}
