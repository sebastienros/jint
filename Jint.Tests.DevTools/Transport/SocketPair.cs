using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;

namespace Jint.Tests.DevTools.Transport;

/// <summary>Two ends of one real socket, already upgraded, which is where a connection starts.</summary>
internal sealed class SocketPair : IAsyncDisposable
{
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(30);

    private readonly TcpListener _listener;
    private readonly TcpClient _clientSocket;
    private readonly TcpClient _serverSocket;

    private SocketPair(TcpListener listener, TcpClient clientSocket, TcpClient serverSocket, WebSocket client, WebSocket server)
    {
        _listener = listener;
        _clientSocket = clientSocket;
        _serverSocket = serverSocket;
        Client = client;
        Server = server;
    }

    internal WebSocket Client { get; }

    internal WebSocket Server { get; }

    internal static async Task<SocketPair> CreateAsync()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();

        var clientSocket = new TcpClient();
        var connecting = clientSocket.ConnectAsync(IPAddress.Loopback, ((IPEndPoint) listener.LocalEndpoint).Port);
        var serverSocket = await listener.AcceptTcpClientAsync().WaitAsync(Bound).ConfigureAwait(false);
        await connecting.WaitAsync(Bound).ConfigureAwait(false);

        // The handshake belongs to the HTTP layer above; this is the socket as a connection receives it.
        var server = WebSocket.CreateFromStream(serverSocket.GetStream(), isServer: true, subProtocol: null, Timeout.InfiniteTimeSpan);
        var client = WebSocket.CreateFromStream(clientSocket.GetStream(), isServer: false, subProtocol: null, Timeout.InfiniteTimeSpan);

        return new SocketPair(listener, clientSocket, serverSocket, client, server);
    }

    internal async Task<string> ReceiveAsync()
    {
        var buffer = new byte[4096];
        var received = await Client.ReceiveAsync(buffer.AsMemory(), CancellationToken.None).ConfigureAwait(false);
        return Encoding.UTF8.GetString(buffer, 0, received.Count);
    }

    internal async Task CloseAsync()
    {
        try
        {
            if (Client.State == WebSocketState.Open)
            {
                await Client.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, statusDescription: null, CancellationToken.None).ConfigureAwait(false);
            }
        }
#pragma warning disable CA1031 // a socket that will not close politely closes rudely, which is fine here
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        await CloseAsync().ConfigureAwait(false);

        Client.Dispose();
        Server.Dispose();
        _clientSocket.Dispose();
        _serverSocket.Dispose();
        _listener.Stop();
    }
}
