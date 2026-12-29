using System.Net.WebSockets;
using System.Text;
using Jint.DevTools;
using Jint.DevTools.Transport;

namespace Jint.Tests.DevTools.Transport;

/// <summary>
/// How a connection ends when its client does not do its part: it neither answers the server's close frame
/// nor closes its socket, or it reads nothing at all.
/// </summary>
/// <remarks>
/// The tests run beside each other, because each of them waits out the time a connection gives its client.
/// </remarks>
[Parallelizable(ParallelScope.All)]
public class ClosingHandshakeTests
{
    /// <summary>Only stops a test that hangs; the connection gives up long before.</summary>
    private static readonly TimeSpan Ceiling = TimeSpan.FromSeconds(120);

    private static readonly string MoreThanTheSocketTakes = new(' ', 16 * 1024 * 1024);

    [TestCase("a binary frame")]
    [TestCase("a message that is too big")]
    [TestCase("Browser.close")]
    public async Task TheServerStopsAlthoughAClientNeverAnswersItsCloseFrame(string reason)
    {
        await using var server = new DevToolsServer(new DevToolsServerOptions { MaxMessageBytes = 1024 });
        await server.StartAsync();
        await using var client = await DevToolsClient.ConnectAsync(server.BrowserWebSocketUrl);

        switch (reason)
        {
            case "a binary frame":
                await client.SendBinaryAsync();
                break;
            case "a message that is too big":
                await client.SendRawAsync(new string(' ', 4096));
                break;
            default:
                await client.ResultOfAsync("Browser.close");
                break;
        }

        // The client has read the close frame now, and does nothing more before the server has stopped.
        await client.WaitForCloseAsync();

        await EndsAsync(server.DisposeAsync().AsTask());
    }

    [Test]
    public async Task AClientThatAnswersTheCloseFrameFinishesTheHandshake()
    {
        await using var pair = await SocketPair.CreateAsync();
        var connection = new WebSocketConnection(pair.Server, maxMessageBytes: 1024);
        var running = connection.RunAsync(CancellationToken.None);

        using var bound = new CancellationTokenSource(Ceiling);
        await pair.Client.SendAsync(new byte[] { 1, 2, 3 }, WebSocketMessageType.Binary, endOfMessage: true, bound.Token);
        var received = await pair.Client.ReceiveAsync(new ArraySegment<byte>(new byte[128]), bound.Token);
        received.MessageType.Should().Be(WebSocketMessageType.Close);
        await pair.Client.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, statusDescription: null, bound.Token);

        await EndsAsync(running);
        pair.Server.State.Should().Be(WebSocketState.Closed, "the connection waits for the answer rather than dropping the client");
    }

    [Test]
    public async Task AConnectionEndsAlthoughItsClientReadsNothing()
    {
        await using var pair = await SocketPair.CreateAsync();
        var connection = new WebSocketConnection(pair.Server, maxMessageBytes: 1024);
        var running = connection.RunAsync(CancellationToken.None);

        await connection.SendAsync(MoreThanTheSocketTakes);
        await connection.SendAsync(MoreThanTheSocketTakes);

        using var bound = new CancellationTokenSource(Ceiling);
        await pair.Client.SendAsync(new byte[] { 1, 2, 3 }, WebSocketMessageType.Binary, endOfMessage: true, bound.Token);

        await EndsAsync(running);
    }

    [Test]
    public async Task DisposingAConnectionEndsAlthoughItsClientReadsNothing()
    {
        await using var pair = await SocketPair.CreateAsync();

        // Windows takes the whole message and then nothing more, and other systems take a part of it. The close
        // frame has to wait for the client either way.
        _ = pair.Server.SendAsync(Encoding.UTF8.GetBytes(MoreThanTheSocketTakes), WebSocketMessageType.Text, endOfMessage: true, CancellationToken.None);

        var connection = new WebSocketConnection(pair.Server, maxMessageBytes: 1024);
        await EndsAsync(connection.DisposeAsync().AsTask());
    }

    private static async Task EndsAsync(Task closing)
    {
        await Task.WhenAny(closing, Task.Delay(Ceiling));
        closing.IsCompletedSuccessfully.Should().BeTrue("a client that does not do its part must not hold the host");
    }
}
