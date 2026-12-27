using System.Globalization;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using Jint.DevTools;

namespace Jint.Tests.DevTools.Transport;

/// <summary>
/// Who may reach the endpoint at all: the <c>Host</c> and <c>Origin</c> checks that keep a web page the user
/// has open from reading the discovery documents by DNS rebinding, or opening a socket straight to the port.
/// </summary>
/// <remarks>
/// Every request here is written by hand over a raw socket to <c>127.0.0.1</c>, because the headers are the
/// thing under test: an <c>HttpClient</c> writes the <c>Host</c> it was given a URL for, and a
/// <c>[::1]</c> or rebinding-shaped one is exactly what it cannot be made to send to an IPv4 listener.
/// </remarks>
[NonParallelizable]
public class RequestGateTests
{
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(120);

    private static readonly string[] DocumentPaths = ["/json", "/json/list", "/json/version", "/json/protocol", "/json/new"];

    [Test]
    public async Task AForeignHostIsRefusedOnEveryDocumentAndOnTheUpgrade()
    {
        await using var server = await StartedAsync(new DevToolsServerOptions { EngineFactory = () => new Engine() });
        var host = Authority("rebound.attacker.example", server);

        foreach (var path in DocumentPaths)
        {
            var (status, body) = await SendAsync(server, path, host);
            status.Should().Be(403, path);
            body.Should().Contain("Host header is specified and is not an IP address or localhost", path);
        }

        var (upgrade, _) = await SendAsync(server, BrowserPath(server), host, upgrade: true);
        upgrade.Should().Be(403);

        // /json/new was refused before it ran, so it minted nothing.
        server.Targets.Should().BeEmpty();
    }

    [TestCase("localhost:{0}")]
    [TestCase("LocalHost:{0}")]
    [TestCase("localhost")]
    [TestCase("127.0.0.1:{0}")]
    [TestCase("127.0.0.1")]
    [TestCase("[::1]:{0}")]
    [TestCase("[::1]")]
    [TestCase("10.1.2.3:{0}")]
    public async Task AnIpLiteralOrLocalhostIsAccepted(string format)
    {
        await using var server = await StartedAsync();
        var host = string.Format(CultureInfo.InvariantCulture, format, server.BoundPort);

        var (status, body) = await SendAsync(server, "/json/version", host);
        status.Should().Be(200);
        body.Should().Contain("webSocketDebuggerUrl");

        var (upgrade, _) = await SendAsync(server, BrowserPath(server), host, upgrade: true);
        upgrade.Should().Be(101);
    }

    [TestCase("attacker.example")]
    [TestCase("localhost.attacker.example:{0}")]
    [TestCase("127.0.0.1.attacker.example:{0}")]
    [TestCase("127.1:{0}")]
    [TestCase("2130706433:{0}")]
    [TestCase("::1")]
    [TestCase("[::1")]
    [TestCase("[127.0.0.1]:{0}")]
    [TestCase("127.0.0.1:port")]
    [TestCase("127.0.0.1:{0}/")]
    public async Task AnythingElseInTheHostHeaderIsRefused(string format)
    {
        await using var server = await StartedAsync();
        var host = string.Format(CultureInfo.InvariantCulture, format, server.BoundPort);

        var (status, _) = await SendAsync(server, "/json/list", host);
        status.Should().Be(403);
    }

    [Test]
    public async Task ARequestWithNoHostHeaderIsNotRefusedByTheHostCheck()
    {
        // Chrome refuses only a Host that is present and wrong; a browser always sends one.
        await using var server = await StartedAsync();

        var (status, _) = await SendAsync(server, "/json/version", host: null);
        status.Should().Be(200);
    }

    [Test]
    public async Task AConfiguredHostNameIsAcceptedAndNoOtherName()
    {
        await using var server = await StartedAsync(new DevToolsServerOptions { AllowedHostNames = { "devbox.internal" } });

        var (allowed, _) = await SendAsync(server, "/json/list", Authority("DEVBOX.internal", server));
        allowed.Should().Be(200);

        var (upgrade, _) = await SendAsync(server, BrowserPath(server), Authority("devbox.internal", server), upgrade: true);
        upgrade.Should().Be(101);

        var (other, _) = await SendAsync(server, "/json/list", Authority("devbox.internal.attacker.example", server));
        other.Should().Be(403);
    }

    [Test]
    public async Task TheNameTheServerListensOnIsAcceptedBecauseItsDocumentsHandItOut()
    {
        await using var server = await StartedAsync(new DevToolsServerOptions { Host = "localhost" });

        server.BrowserWebSocketUrl.Should().StartWith("ws://localhost:");

        var (status, _) = await SendAsync(server, "/json/version", Authority("localhost", server));
        status.Should().Be(200);
    }

    [Test]
    public async Task AWebSocketUpgradeWithNoOriginIsAccepted()
    {
        // Puppeteer, Playwright, chromedp and ClientWebSocket send no Origin; refusing them would refuse every
        // protocol client there is.
        await using var server = await StartedAsync();

        var (upgrade, _) = await SendAsync(server, BrowserPath(server), Authority("127.0.0.1", server), upgrade: true);
        upgrade.Should().Be(101);
    }

    [Test]
    public async Task TheBundledFrontEndTheServerAdvertisesIsAcceptedWithNoConfiguration()
    {
        // Every devtoolsFrontendUrl the server hands out opens devtools://devtools/bundled/..., whose socket
        // carries that origin; no web page or extension can send it.
        await using var server = await StartedAsync();

        var (upgrade, _) = await SendAsync(server, BrowserPath(server), Authority("127.0.0.1", server), "devtools://devtools", upgrade: true);
        upgrade.Should().Be(101);
    }

    [Test]
    public void TheListeningNameIsTheOneTheServerStartsWithNotTheOneItWasBuiltWith()
    {
        // The listener and the discovery documents read Host when the server starts, so the gate must accept
        // the name they then advertise, even when it was set after construction. Driven on the gate itself:
        // a name other than localhost would have to resolve on every machine the suite runs on.
        var options = new DevToolsServerOptions();
        var gate = new Jint.DevTools.Transport.RequestGate(options);
        options.Host = "devbox.internal";

        gate.Refusal(new Jint.DevTools.Transport.HttpRequestHead("GET", "/json/version", null) { Host = "DEVBOX.internal:9222" })
            .Should().BeNull();
        gate.Refusal(new Jint.DevTools.Transport.HttpRequestHead("GET", "/json/version", null) { Host = "other.internal:9222" })
            .Should().NotBeNull();
    }

    [TestCase("https://attacker.example")]
    [TestCase("http://127.0.0.1:9222")]
    [TestCase("null")]
    [TestCase("")]
    public async Task AWebSocketUpgradeFromAnOriginNotAllowedIsRefused(string origin)
    {
        await using var server = await StartedAsync(new DevToolsServerOptions { AllowedOrigins = { "https://tooling.example" } });

        var (upgrade, body) = await SendAsync(server, BrowserPath(server), Authority("127.0.0.1", server), origin, upgrade: true);
        upgrade.Should().Be(403);
        body.Should().Contain("AllowedOrigins");
    }

    [Test]
    public async Task ADiscoveryDocumentFromAForeignOriginIsRefusedToo()
    {
        await using var server = await StartedAsync(new DevToolsServerOptions { EngineFactory = () => new Engine() });

        foreach (var path in DocumentPaths)
        {
            var (status, _) = await SendAsync(server, path, Authority("127.0.0.1", server), "https://attacker.example");
            status.Should().Be(403, path);
        }

        server.Targets.Should().BeEmpty();
    }

    [TestCase("rebound.attacker.example", null)]
    [TestCase("127.0.0.1", "https://attacker.example")]
    public async Task ActivatingAndClosingATargetAreRefusedToo(string hostName, string? origin)
    {
        await using var server = await StartedAsync(new DevToolsServerOptions { EngineFactory = () => new Engine() });
        var allowed = Authority("127.0.0.1", server);
        (await SendAsync(server, "/json/new", allowed)).Status.Should().Be(200);
        var target = server.Targets.Should().ContainSingle().Which;

        string[] paths = ["/json/activate/" + target.TargetId, "/json/close/" + target.TargetId];
        foreach (var path in paths)
        {
            var (status, _) = await SendAsync(server, path, Authority(hostName, server), origin);
            status.Should().Be(403, path);
        }

        server.Targets.Should().ContainSingle();

        // The same requests from an allowed caller succeed, so it was the gate that refused them.
        foreach (var path in paths)
        {
            (await SendAsync(server, path, allowed)).Status.Should().Be(200, path);
        }

        server.Targets.Should().BeEmpty();
    }

    [TestCase("GET")]
    [TestCase("POST")]
    [TestCase("HEAD")]
    public async Task NewAnswersOnlyPutSoACrossSiteImageOrFormCannotMintATarget(string method)
    {
        // A cross-site <img>, form or no-cors fetch carries an IP-address Host and no Origin, so the gate lets
        // it through; what it cannot send without a CORS preflight is a PUT.
        await using var server = await StartedAsync(new DevToolsServerOptions { EngineFactory = () => new Engine() });

        var (status, body) = await SendAsync(server, "/json/new", Authority("127.0.0.1", server), method: method);
        status.Should().Be(405);
        if (method != "HEAD")
        {
            body.Should().Contain("supports only PUT");
        }

        server.Targets.Should().BeEmpty();

        var (put, created) = await SendAsync(server, "/json/new", Authority("127.0.0.1", server), method: "PUT");
        put.Should().Be(200);
        created.Should().Contain("webSocketDebuggerUrl");
        server.Targets.Should().ContainSingle();
    }

    [Test]
    public async Task AnAllowedOriginIsAcceptedWhateverItsCaseAndTrailingSlash()
    {
        await using var server = await StartedAsync(new DevToolsServerOptions { AllowedOrigins = { "https://Tooling.example:8443/" } });

        var (upgrade, _) = await SendAsync(server, BrowserPath(server), Authority("127.0.0.1", server), "https://tooling.example:8443", upgrade: true);
        upgrade.Should().Be(101);

        var (document, _) = await SendAsync(server, "/json/list", Authority("127.0.0.1", server), "https://tooling.example:8443");
        document.Should().Be(200);

        var (otherPort, _) = await SendAsync(server, BrowserPath(server), Authority("127.0.0.1", server), "https://tooling.example:8444", upgrade: true);
        otherPort.Should().Be(403);
    }

    [Test]
    public async Task TheWildcardAcceptsEveryOriginButNotAForeignHost()
    {
        await using var server = await StartedAsync(new DevToolsServerOptions { AllowedOrigins = { "*" } });

        var (upgrade, _) = await SendAsync(server, BrowserPath(server), Authority("127.0.0.1", server), "https://anything.example", upgrade: true);
        upgrade.Should().Be(101);

        var (rebound, _) = await SendAsync(server, BrowserPath(server), Authority("anything.example", server), "https://anything.example", upgrade: true);
        rebound.Should().Be(403);
    }

    [TestCase("Host")]
    [TestCase("Origin")]
    public async Task ARepeatedHostOrOriginHeaderIsRefused(string header)
    {
        await using var server = await StartedAsync(new DevToolsServerOptions { AllowedOrigins = { "*" } });

        var extra = header + ": 127.0.0.1\r\n";
        var (status, _) = await SendAsync(server, "/json/version", Authority("127.0.0.1", server), header == "Origin" ? "http://127.0.0.1" : null, extraHeaders: extra);
        status.Should().Be(403);
    }

    [Test]
    public async Task AClientWebSocketThatSendsAForeignOriginCannotConnect()
    {
        await using var server = await StartedAsync();

        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Origin", "https://attacker.example");
        using var connecting = new CancellationTokenSource(Bound);

        var connect = () => socket.ConnectAsync(new Uri(server.BrowserWebSocketUrl), connecting.Token);
        await connect.Should().ThrowAsync<WebSocketException>();
    }

    [Test]
    public async Task AClientWebSocketFromAnAllowedOriginConnectsAndIsAnswered()
    {
        await using var server = await StartedAsync(new DevToolsServerOptions { AllowedOrigins = { "devtools://devtools" } });

        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Origin", "devtools://devtools");
        using var bound = new CancellationTokenSource(Bound);
        await socket.ConnectAsync(new Uri(server.BrowserWebSocketUrl), bound.Token);

        await socket.SendAsync(Encoding.UTF8.GetBytes("""{"id":1,"method":"Browser.getVersion"}"""), WebSocketMessageType.Text, endOfMessage: true, bound.Token);

        var buffer = new byte[64 * 1024];
        var received = await socket.ReceiveAsync(buffer, bound.Token);
        Encoding.UTF8.GetString(buffer, 0, received.Count).Should().Contain("\"id\":1").And.Contain("Jint/");
    }

    [TestCase(" ")]
    [TestCase("devbox.internal:9222")]
    [TestCase("[::1]")]
    public void AHostNameThatIsNotOneIsRefusedAtConstruction(string name)
    {
        var options = new DevToolsServerOptions { AllowedHostNames = { name } };
        Assert.Throws<ArgumentException>(() => _ = new DevToolsServer(options));
    }

    [Test]
    public void ABlankOriginIsRefusedAtConstruction()
    {
        var options = new DevToolsServerOptions { AllowedOrigins = { "" } };
        Assert.Throws<ArgumentException>(() => _ = new DevToolsServer(options));
    }

    [Test]
    public async Task TheListsAreReadOnceWhenTheServerIsBuilt()
    {
        var options = new DevToolsServerOptions();
        await using var server = await StartedAsync(options);
        options.AllowedOrigins.Add("*");
        options.AllowedHostNames.Add("late.example");

        var (origin, _) = await SendAsync(server, "/json/version", Authority("127.0.0.1", server), "https://attacker.example");
        origin.Should().Be(403);

        var (host, _) = await SendAsync(server, "/json/version", Authority("late.example", server));
        host.Should().Be(403);
    }

    private static async Task<DevToolsServer> StartedAsync(DevToolsServerOptions? options = null)
    {
        var server = new DevToolsServer(options ?? new DevToolsServerOptions());
        await server.StartAsync();
        return server;
    }

    private static string Authority(string name, DevToolsServer server)
    {
        return string.Create(CultureInfo.InvariantCulture, $"{name}:{server.BoundPort}");
    }

    private static string BrowserPath(DevToolsServer server) => "/devtools/browser/" + server.BrowserId;

    /// <summary>
    /// Writes one request head by hand and reads the status line and, for anything but an upgrade, the body.
    /// </summary>
    private static async Task<(int Status, string Body)> SendAsync(
        DevToolsServer server,
        string path,
        string? host,
        string? origin = null,
        bool upgrade = false,
        string? extraHeaders = null,
        string? method = null)
    {
        using var bound = new CancellationTokenSource(Bound);
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", server.BoundPort, bound.Token);

        var request = new StringBuilder();
        // /json/new answers PUT alone, so a refusal of it proves something only when it would otherwise have run.
        method ??= path == "/json/new" ? "PUT" : "GET";
        request.Append(host is null ? $"{method} {path} HTTP/1.0\r\n" : $"{method} {path} HTTP/1.1\r\n");
        if (host is not null)
        {
            request.Append("Host: ").Append(host).Append("\r\n");
        }

        if (origin is not null)
        {
            request.Append("Origin: ").Append(origin).Append("\r\n");
        }

        if (upgrade)
        {
            request.Append("Upgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Version: 13\r\n");
            request.Append("Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\r\n");
        }

        request.Append(extraHeaders).Append("\r\n");

        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(request.ToString()), bound.Token);

        // Read to the end of the head, then — the server always closes after a document — to the end of the
        // stream; an upgrade that succeeded leaves the socket open, so it stops at the head.
        var received = new List<byte>();
        var buffer = new byte[4096];
        var headEnd = -1;
        while (true)
        {
            var read = await stream.ReadAsync(buffer, bound.Token);
            if (read == 0)
            {
                break;
            }

            received.AddRange(buffer.AsSpan(0, read));
            headEnd = IndexOfHeadEnd(received);
            if (headEnd >= 0 && received.Count > 12 && Encoding.ASCII.GetString([.. received.GetRange(9, 3)]) == "101")
            {
                break;
            }
        }

        var text = Encoding.UTF8.GetString([.. received]);
        var status = int.Parse(text.AsSpan(9, 3), CultureInfo.InvariantCulture);
        var body = headEnd >= 0 ? text.Substring(headEnd + 4) : "";
        return (status, body);
    }

    private static int IndexOfHeadEnd(List<byte> bytes)
    {
        for (var i = 3; i < bytes.Count; i++)
        {
            if (bytes[i - 3] == '\r' && bytes[i - 2] == '\n' && bytes[i - 1] == '\r' && bytes[i] == '\n')
            {
                return i - 3;
            }
        }

        return -1;
    }
}
