namespace Jint.DevTools;

/// <summary>
/// How a <see cref="DevToolsServer"/> listens, what it calls itself, and what it refuses.
/// </summary>
/// <remarks>
/// Read when the server is constructed, except <see cref="Host"/> and <see cref="Port"/>, which the listener
/// and the discovery documents read when it starts - and the request gate with them, so the name a server
/// listens on is always one it accepts. Changing an instance once the server has started changes nothing.
/// </remarks>
public sealed class DevToolsServerOptions
{
    /// <summary>The command timeout a target uses until a server tells it otherwise.</summary>
    internal static readonly TimeSpan DefaultCommandTimeout = TimeSpan.FromSeconds(30);

    /// <summary>The pause bound a target uses until a server tells it otherwise.</summary>
    internal static readonly TimeSpan DefaultPauseTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Creates a set of options, each at its default.</summary>
    public DevToolsServerOptions()
    {
    }

    /// <summary>Gets or sets the address to listen on. Defaults to <c>127.0.0.1</c>.</summary>
    /// <remarks>
    /// <b>The default is loopback, and that is a security decision rather than a convenience.</b> A DevTools
    /// endpoint is unauthenticated by design and evaluates arbitrary script in the host process; a host that
    /// binds it to a routable address has published a remote code execution endpoint.
    /// </remarks>
    public string Host { get; set; } = "127.0.0.1";

    /// <summary>
    /// Gets the host names, besides <c>localhost</c> and <see cref="Host"/>, that a request's <c>Host</c>
    /// header may name. Empty by default.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A request whose <c>Host</c> header is neither an IP address, <c>localhost</c>, the name
    /// <see cref="Host"/> was set to, nor a name listed here is answered <c>403</c> before anything else is
    /// read — Chrome's own remote-debugging check, and what stops a web page from reaching the endpoint by
    /// DNS rebinding, since such a page's <c>Host</c> is its own name. A request with no <c>Host</c> header
    /// is not refused by this check.
    /// </para>
    /// <para>
    /// Add a name here when clients reach the server through one that is not the listening address — a
    /// container's service name, a reverse proxy's. Names are compared without regard to case and carry no
    /// port. Binding <see cref="Host"/> to <c>0.0.0.0</c> needs nothing here for clients that connect by IP
    /// address, and still publishes the endpoint to the network.
    /// </para>
    /// </remarks>
    public IList<string> AllowedHostNames { get; } = [];

    /// <summary>
    /// Gets the origins a request carrying an <c>Origin</c> header may come from, or <c>*</c> for any.
    /// Empty by default.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Browsers send <c>Origin</c> on every WebSocket they open, and a WebSocket is not subject to CORS, so
    /// without this check any web page open on the machine could connect to the endpoint and evaluate script
    /// in the host process. A request — a discovery document or a WebSocket upgrade — whose <c>Origin</c> is
    /// not listed is answered <c>403</c>, as Chrome answers it without <c>--remote-allow-origins</c>.
    /// </para>
    /// <para>
    /// <b>A request with no <c>Origin</c> header is always accepted</b>: protocol clients — Puppeteer,
    /// Playwright, chromedp, PuppeteerSharp, .NET's <c>ClientWebSocket</c> — send none. Neither does
    /// <c>devtools://devtools</c>, the origin of Chrome's bundled front end that a <c>devtoolsFrontendUrl</c>
    /// opens, need listing: it is always accepted, since no web page or extension can send it. List an origin
    /// here only for a client that runs in a web page. Entries are compared without regard to case, in the serialized form a
    /// browser sends (<c>https://example.com:8443</c>); <c>*</c> accepts every origin and is, for anything
    /// reachable from a browser, the absence of this check.
    /// </para>
    /// </remarks>
    public IList<string> AllowedOrigins { get; } = [];

    /// <summary>Gets or sets the port to listen on, or <c>0</c> for an ephemeral one. Defaults to <c>0</c>.</summary>
    /// <remarks>
    /// Chrome's own default is 9222, which is what a client with no configuration looks for; the default
    /// here is an ephemeral port, so that starting a server never collides with one already running. Read
    /// <see cref="DevToolsServer.BoundPort"/> afterwards for what was chosen.
    /// </remarks>
    public int Port { get; set; }

    /// <summary>Gets or sets what the server calls itself. Defaults to <c>Jint/</c> and the engine version.</summary>
    /// <remarks>
    /// It is what <c>Browser.getVersion</c> and <c>/json/version</c> answer, and therefore what a client
    /// believes it is driving. Naming Jint rather than a Chrome build is deliberate: a client that branches
    /// on the product should take its "unknown browser" path.
    /// </remarks>
    public string? Product { get; set; }

    /// <summary>
    /// Gets or sets how long a client waits for one command before it is told the engine is not being
    /// pumped. Defaults to 30 seconds.
    /// </summary>
    /// <remarks>
    /// It bounds the client's wait, not the command: a command that times out still runs when the engine is
    /// next pumped. See <see cref="ThreadMode.HostOwned"/>. It does not bound a command the engine has
    /// already run and that is waiting on a promise — <c>Runtime.evaluate</c> with <c>awaitPromise</c> —
    /// because that engine is being pumped, which is all the timeout diagnoses; such a command waits for as
    /// long as the promise takes, as it does in Chrome, and is answered when the engine is replaced under it.
    /// </remarks>
    public TimeSpan CommandTimeout { get; set; } = DefaultCommandTimeout;

    /// <summary>
    /// Gets or sets how long a client's command may wait while the engine is paused in the debugger.
    /// Defaults to 30 seconds.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>It is what stops a debugger pause from being a wedged host.</b> A pause blocks the thread that runs
    /// the engine — the host's own, for a <see cref="ThreadMode.HostOwned"/> target — inside the debugger's
    /// handler, and only a client can end it. When this elapses the engine resumes as though the client had
    /// sent <c>Debugger.resume</c>, and every attached client is told through <c>Log.entryAdded</c>.
    /// </para>
    /// <para>
    /// The clock runs from the pause rather than from the last command, so a client that keeps asking
    /// questions about a paused engine still reaches the bound. Raise it for interactive debugging; lower it
    /// for a host that must not be held up by a client that walked away.
    /// </para>
    /// </remarks>
    public TimeSpan PauseTimeout { get; set; } = DefaultPauseTimeout;

    /// <summary>Gets or sets the largest message the server will accept. Defaults to 16 MiB.</summary>
    /// <remarks>
    /// A frame over the limit closes the connection with the WebSocket <c>1009</c> status rather than being
    /// buffered, because the alternative is letting one client decide how much of the host's memory the
    /// protocol may hold.
    /// </remarks>
    public int MaxMessageBytes { get; set; } = 16 * 1024 * 1024;

    /// <summary>
    /// Gets or sets whether <c>Browser.close</c> closes the client's connection rather than the host.
    /// Defaults to <see langword="true"/>.
    /// </summary>
    /// <remarks>
    /// Every client sends <c>Browser.close</c> on the way out, and a browser would exit. Jint is embedded in
    /// somebody's process, so the default reads it as "this client is done": the connection closes and the
    /// host keeps running. Set it to <see langword="false"/> for a host whose whole purpose is the endpoint
    /// — a debugging tool — and stop the server yourself when the command arrives.
    /// </remarks>
    public bool CloseIsDisconnect { get; set; } = true;

    /// <summary>
    /// Gets or sets what builds an engine for <c>Target.createTarget</c> and <c>PUT /json/new</c>, or
    /// <see langword="null"/> to refuse both.
    /// </summary>
    /// <remarks>
    /// <b>The factory runs on a transport thread</b>, so it must build an engine and nothing else; the
    /// engine is not touched again until the target that owns it runs it. Without a factory both entry
    /// points answer that no engine factory is configured, which is a truthful refusal rather than a
    /// pretence that a client's <c>newPage</c> worked.
    /// </remarks>
    public Func<Engine>? EngineFactory { get; set; }
}
