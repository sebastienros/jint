using System.Globalization;
using Jint.DevTools.Domains;
using Jint.DevTools.Protocol.Browser;
using Jint.DevTools.Session;
using Jint.DevTools.Transport;

namespace Jint.DevTools;

/// <summary>
/// A Chrome DevTools Protocol endpoint over the engines a host gives it.
/// </summary>
/// <remarks>
/// <para>
/// The host end of the package: it listens, answers the discovery documents a client reads before it
/// connects, and turns each accepted WebSocket into a conversation. What a client can then do is decided by
/// the domains, and where each command runs is decided by the target it addresses.
/// </para>
/// <para>
/// <b>The endpoint is unauthenticated, and that is the protocol's design rather than an omission.</b>
/// Anything that can reach it can evaluate arbitrary script in the host process, which is why
/// <see cref="DevToolsServerOptions.Host"/> defaults to loopback. Do not bind it to a routable address, and
/// do not run one in production without a reason.
/// </para>
/// <para>
/// A server may be built and used without ever being started: <see cref="Start"/> is what opens a socket,
/// and everything else works the same for a host embedding the protocol without a port.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// var engine = new Engine(options => options.UseDevTools());
///
/// await using var server = new DevToolsServer(new DevToolsServerOptions { Port = 9222 });
/// server.AddTarget(new EngineTarget(engine));
/// server.Start();
///
/// // …the host's own loop, which is what runs the engine and answers the protocol:
/// while (running)
/// {
///     engine.Tasks.ProcessTasks();
///     engine.Tasks.WaitForScheduledWork(TimeSpan.FromMilliseconds(50));
/// }
/// </code>
/// </example>
public sealed class DevToolsServer : IAsyncDisposable
{
    private readonly List<DevToolsTarget> _targets = [];
    private readonly List<DevToolsTarget> _owned = [];
    private readonly List<BrowserSession> _browserSessions = [];
    private readonly object _lock = new();

    private WebSocketServerTransport? _transport;
    private ITargetHost? _host;
    private int _disposed;

    /// <summary>Creates a server over <paramref name="options"/>.</summary>
    /// <param name="options">How to listen and what to call itself, or the defaults.</param>
    /// <exception cref="ArgumentException">
    /// <see cref="DevToolsServerOptions.AllowedHostNames"/> or <see cref="DevToolsServerOptions.AllowedOrigins"/>
    /// holds a blank entry, or a host name carries a port.
    /// </exception>
    public DevToolsServer(DevToolsServerOptions? options = null)
    {
        Options = options ?? new DevToolsServerOptions();
        Gate = new RequestGate(Options);
        Version = BrowserDomain.Version(Options.Product);
        BrowserId = Identifiers.New();
    }

    /// <summary>Gets the identifier the browser endpoint's path carries.</summary>
    public string BrowserId { get; }

    /// <summary>Gets the port the server is listening on, or <c>0</c> when it has not been started.</summary>
    /// <remarks>
    /// The answer to <see cref="DevToolsServerOptions.Port"/> being <c>0</c>: read this after
    /// <see cref="Start"/> for the ephemeral port the operating system chose.
    /// </remarks>
    public int BoundPort => _transport?.BoundPort ?? 0;

    /// <summary>Gets the address a client connects to for the browser endpoint.</summary>
    /// <exception cref="InvalidOperationException">The server has not been started.</exception>
    public string BrowserWebSocketUrl
    {
        get
        {
            if (_transport is null)
            {
                Throw.InvalidOperation("The server has no address until it is started.");
            }

            return string.Create(CultureInfo.InvariantCulture, $"ws://{Authority}/devtools/browser/{BrowserId}");
        }
    }

    /// <summary>Gets the HTTP address a client discovers this server at, e.g. <c>http://127.0.0.1:9222</c>.</summary>
    /// <remarks>
    /// The other half of <see cref="BrowserWebSocketUrl"/>, and the one some clients insist on: Playwright's
    /// <c>ConnectOverCDPAsync</c> and Puppeteer's <c>connect({ browserURL })</c> read
    /// <c>webSocketDebuggerUrl</c> out of <c>/json/version</c> here rather than being handed a socket address.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The server has not been started.</exception>
    public string BrowserHttpUrl
    {
        get
        {
            if (_transport is null)
            {
                Throw.InvalidOperation("The server has no address until it is started.");
            }

            return string.Create(CultureInfo.InvariantCulture, $"http://{Authority}");
        }
    }

    /// <summary>Gets the engine targets a client can list and attach to, oldest first.</summary>
    /// <remarks>
    /// The engine targets only. A package layered on this one publishes targets of its own — a page is one —
    /// and those are not <see cref="EngineTarget"/>s; a host that wants the whole list asks the package that
    /// added them, which is the one that knows what they are.
    /// </remarks>
    public IReadOnlyList<EngineTarget> Targets
    {
        get
        {
            lock (_lock)
            {
                return [.. _targets.OfType<EngineTarget>()];
            }
        }
    }

    /// <summary>Gets every published target, whatever kind, oldest first.</summary>
    internal IReadOnlyList<DevToolsTarget> AllTargets
    {
        get
        {
            lock (_lock)
            {
                return _targets.ToArray();
            }
        }
    }

    /// <summary>Gets what mints targets and browser contexts at a client's request, or <see langword="null"/>.</summary>
    internal ITargetHost? Host => _host;

    /// <summary>Gets how this server is configured.</summary>
    internal DevToolsServerOptions Options { get; }

    /// <summary>Gets which requests may reach the endpoint, snapshotted from <see cref="Options"/> at construction.</summary>
    internal RequestGate Gate { get; }

    /// <summary>Gets what <c>Browser.getVersion</c> and <c>/json/version</c> answer.</summary>
    internal GetVersionResponse Version { get; }

    /// <summary>Gets the host and port a discovery document names, which is only valid once started.</summary>
    internal string Authority => string.Create(CultureInfo.InvariantCulture, $"{Options.Host}:{BoundPort}");

    /// <summary>Starts listening.</summary>
    /// <exception cref="InvalidOperationException">The server is already started.</exception>
    /// <exception cref="ObjectDisposedException">The server has been disposed.</exception>
    public void Start()
    {
        ThrowIfDisposed();

        if (_transport is not null)
        {
            Throw.InvalidOperation("The server is already started.");
        }

        var transport = new WebSocketServerTransport(this);
        transport.Start();
        _transport = transport;
    }

    /// <summary>Starts listening, for a host whose start-up path is asynchronous.</summary>
    /// <param name="cancellationToken">Cancelled before the listener is opened, nothing is opened.</param>
    /// <remarks>
    /// Binding a listener is synchronous, so this is <see cref="Start"/> with a task around it rather than a
    /// separate implementation; it exists so a host need not break its own <c>async</c> chain.
    /// </remarks>
    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Start();
        return Task.CompletedTask;
    }

    /// <summary>Adds a target, telling every connected client that it appeared.</summary>
    /// <param name="target">The engine to publish.</param>
    /// <remarks>
    /// A client that asked for discovery is told through <c>Target.targetCreated</c>, and one that asked for
    /// auto-attach is attached and told through <c>Target.attachedToTarget</c>, before this returns. Both
    /// events reach the connection's writer queue rather than a socket, so this does not block on the
    /// network.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="target"/> is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException">The server has been disposed.</exception>
    public void AddTarget(EngineTarget target) => AddTarget((DevToolsTarget?) target);

    /// <inheritdoc cref="AddTarget(EngineTarget)"/>
    internal void AddTarget(DevToolsTarget? target)
    {
        if (target is null)
        {
            Throw.ArgumentNull(nameof(target));
        }

        ThrowIfDisposed();

        BrowserSession[] sessions;
        lock (_lock)
        {
            if (_targets.Contains(target))
            {
                return;
            }

            _targets.Add(target);
            sessions = _browserSessions.ToArray();
        }

        // The bounds are the server's rather than the target's: a target may well have been built before the
        // server it ends up on.
        target.CommandTimeout = Options.CommandTimeout;
        target.PauseTimeout = Options.PauseTimeout;
        target.InfoChanged = OnTargetInfoChanged;

        foreach (var session in sessions)
        {
            Complete(session.TargetAddedAsync(target, CancellationToken.None));
        }
    }

    /// <summary>Registers what mints targets and browser contexts when a client asks for one.</summary>
    /// <param name="host">The package that owns them.</param>
    /// <remarks>
    /// One host per server, and registering one changes what <c>Target.createTarget</c>,
    /// <c>Target.closeTarget</c> and the two browser-context commands mean and nothing else.
    /// </remarks>
    internal void UseHost(ITargetHost host)
    {
        if (host is null)
        {
            Throw.ArgumentNull(nameof(host));
        }

        if (_host is not null && !ReferenceEquals(_host, host))
        {
            Throw.InvalidOperation("The server already has a target host; one server mints targets one way.");
        }

        _host = host;
    }

    /// <summary>Removes a target, telling every connected client that it went away.</summary>
    /// <param name="target">The engine to stop publishing.</param>
    /// <returns><see langword="true"/> when the target was published and now is not.</returns>
    /// <remarks>
    /// Every session attached to it is detached first, so a client is told the attachment ended before it is
    /// told the target did. The <see cref="EngineTarget"/> itself is not disposed: it is the host's.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="target"/> is <see langword="null"/>.</exception>
    public bool RemoveTarget(EngineTarget target) => RemoveTarget((DevToolsTarget?) target);

    /// <inheritdoc cref="RemoveTarget(EngineTarget)"/>
    internal bool RemoveTarget(DevToolsTarget? target)
    {
        if (target is null)
        {
            Throw.ArgumentNull(nameof(target));
        }

        BrowserSession[] sessions;
        lock (_lock)
        {
            if (!_targets.Remove(target))
            {
                return false;
            }

            sessions = _browserSessions.ToArray();
        }

        target.InfoChanged = null;

        foreach (var session in sessions)
        {
            Complete(session.TargetRemovedAsync(target, CancellationToken.None));
        }

        return true;
    }

    /// <summary>Tells every conversation that a target's title or location moved.</summary>
    private void OnTargetInfoChanged(DevToolsTarget target)
    {
        BrowserSession[] sessions;
        lock (_lock)
        {
            sessions = _browserSessions.ToArray();
        }

        foreach (var session in sessions)
        {
            Complete(session.TargetInfoChangedAsync(target, CancellationToken.None));
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_transport is { } transport)
        {
            await transport.DisposeAsync().ConfigureAwait(false);
        }

        DevToolsTarget[] owned;
        lock (_lock)
        {
            owned = _owned.ToArray();
            _owned.Clear();
            _targets.Clear();
            _browserSessions.Clear();
        }

        // Only the targets this server made: an engine the host handed over is still the host's, and
        // stopping its thread would be this package deciding the lifetime of something it does not own.
        foreach (var target in owned)
        {
            await target.CloseAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Finds a published target by the identifier a client addresses it with.</summary>
    internal DevToolsTarget? FindTarget(string targetId)
    {
        lock (_lock)
        {
            foreach (var target in _targets)
            {
                if (string.Equals(target.TargetId, targetId, StringComparison.Ordinal))
                {
                    return target;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Builds a target from <see cref="DevToolsServerOptions.EngineFactory"/> and publishes it.
    /// </summary>
    /// <remarks>
    /// The target is <see cref="ThreadMode.LibraryOwned"/> and its lifetime is the server's, because there
    /// is no host thread that ever agreed to pump it: a client asked for it, so the package runs it.
    /// </remarks>
    internal EngineTarget CreateTarget()
    {
        if (Options.EngineFactory is not { } factory)
        {
            return Throw.ServerError<EngineTarget>(
                "No engine factory is configured",
                "set DevToolsServerOptions.EngineFactory for a client to be able to create targets");
        }

        var target = new EngineTarget(factory(), new EngineTargetOptions { ThreadMode = ThreadMode.LibraryOwned });

        lock (_lock)
        {
            _owned.Add(target);
        }

        AddTarget(target);
        return target;
    }

    /// <summary>Removes a target at a client's request, closing it when this server is what made it.</summary>
    /// <remarks>
    /// A target a host registered goes back to that host to close, because the host is what knows how: a page
    /// has a loop to stop and a document to release, and the server knows about neither.
    /// </remarks>
    internal async ValueTask CloseTargetAsync(DevToolsTarget target, CancellationToken cancellationToken = default)
    {
        RemoveTarget(target);

        bool owned;
        lock (_lock)
        {
            owned = _owned.Remove(target);
        }

        if (owned)
        {
            await target.CloseAsync().ConfigureAwait(false);
            return;
        }

        if (_host is { } host)
        {
            await host.CloseTargetAsync(target, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Opens a conversation with the browser endpoint over <paramref name="connection"/>.</summary>
    internal BrowserSession OpenBrowserSession(IDevToolsConnection connection, Action? closeRequested = null)
    {
        var session = new BrowserSession(this, connection, closeRequested);

        lock (_lock)
        {
            _browserSessions.Add(session);
        }

        // Nothing is announced here, deliberately. A client is told about a target when it asks to be --
        // through setDiscoverTargets or setAutoAttach -- and both replay what already exists, so announcing
        // on connect would double every event for the client that then asks.
        return session;
    }

    /// <summary>Opens a conversation with one target over <paramref name="connection"/>, with no sessions in it.</summary>
    internal static TargetSession OpenTargetSession(IDevToolsConnection connection, DevToolsTarget target)
    {
        return TargetSession.Direct(new DevToolsSession(connection), target);
    }

    /// <summary>Forgets a conversation whose connection has gone, detaching everything it held.</summary>
    internal void CloseBrowserSession(BrowserSession session)
    {
        lock (_lock)
        {
            _browserSessions.Remove(session);
        }

        session.DetachAll();
    }

    /// <summary>
    /// Waits for an event that both shipped transports finish synchronously, so publishing a target is not
    /// an asynchronous operation a host has to await.
    /// </summary>
    private static void Complete(ValueTask task)
    {
        if (task.IsCompletedSuccessfully)
        {
            return;
        }

        task.AsTask().GetAwaiter().GetResult();
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
    }
}
