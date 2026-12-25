---
title: "Security"
description: "The server asks for no password. Keep it on your computer."
---
:::danger[Remote code execution endpoint]
Jint.DevTools has no authentication. Anyone who can connect can use `Runtime.evaluate` to run JavaScript in
your process with the capabilities granted to that engine.
:::

`DevToolsServerOptions.Host` defaults to `127.0.0.1` for this reason. Do not bind the server to `0.0.0.0`, a
LAN address, a public interface, or another routable address.

```csharp
var options = new DevToolsServerOptions
{
    Host = "127.0.0.1",
    Port = 0,
    MaxMessageBytes = 1024 * 1024,
    PauseTimeout = TimeSpan.FromSeconds(15),
    CommandTimeout = TimeSpan.FromSeconds(15)
};

await using var server = new DevToolsServer(options);
```

## Which requests are refused

A web page open in the user's own browser is the other way in. A WebSocket is not subject to CORS, so a
page can open one straight to the loopback port; and DNS rebinding points the page's own host name at
`127.0.0.1`, after which the discovery documents are same-origin and their `webSocketDebuggerUrl` readable.
The server applies Chrome's own remote-debugging checks to every request, discovery documents and the
WebSocket upgrade alike, and answers `403 Forbidden` before anything else is read:

- **`Host`.** A `Host` header must be an IP address (`127.0.0.1:9222`, `[::1]:9222`), `localhost`, the name
  `DevToolsServerOptions.Host` was set to, or a name in `AllowedHostNames`. A rebinding page's `Host` is its
  own name, so it is refused. A request with no `Host` header is not refused by this check.
- **`Origin`.** A request carrying an `Origin` header is refused unless that origin is in `AllowedOrigins`,
  or `AllowedOrigins` contains `*`. Browsers send `Origin` on every WebSocket they open. A request with
  **no** `Origin` header is accepted: Puppeteer, Playwright, chromedp, PuppeteerSharp and .NET's
  `ClientWebSocket` send none. Chrome's bundled front end — the `devtools://devtools/...` page a
  `devtoolsFrontendUrl` opens — is always accepted, since no web page or extension can send its origin.
  A front end served from anywhere else runs in an ordinary page, so it needs its origin — the one the
  `403` body names — in `AllowedOrigins`.
- **`PUT` for `/json/new`.** As in Chrome since version 111, `/json/new` answers only `PUT`; any other method
  is `405 Method Not Allowed`, so a cross-site `<img>`, form or no-cors `fetch` — which can send a `GET` or a
  simple `POST` with an IP-address `Host` and no `Origin` — cannot create a target.

```csharp
var options = new DevToolsServerOptions
{
    // A client that runs in a web page sends its page's origin.
    AllowedOrigins = { "https://tooling.example" },

    // Clients reach the server by a container's service name rather than an address.
    AllowedHostNames = { "jint-debug" },
};
```

Both lists are read once, when the server is constructed; `Host`, like the listener, is read when it
starts. `*` in `AllowedOrigins` turns the `Origin` check
off for anything a browser can reach; the `Host` check still applies. Binding `Host` to `0.0.0.0` needs no
entry for clients that connect by IP address — and publishes the endpoint to the network, which no check
here makes safe.

## Deployment guidance

- Start the server only when debugging is intentionally enabled.
- Keep it on loopback and rely on operating-system access controls around the process.
- Do not treat an ephemeral port as authentication.
- Do not log or publish the WebSocket URL to untrusted users.
- Dispose the server and targets when the debugging session ends.
- Leave `EngineFactory` unset unless clients must be allowed to create additional engines.
- Set Jint constraints and host capabilities according to the scripts being evaluated.

`MaxMessageBytes` limits one inbound WebSocket message. `CommandTimeout` bounds how long the client waits, but
a timed-out queued command can still execute when a host-owned engine is pumped later. `PauseTimeout` prevents
an abandoned debugging client from holding the engine thread indefinitely. None of these settings authenticate
or authorize a client.

## Engine authority

The protocol does not add CLR access by itself, but evaluation receives whatever authority the configured Jint
engine already has: host objects, CLR access, module loaders, network APIs, storage, and other extensions.
Treat connection access as equivalent to permission to use all of those capabilities.

For production systems, prefer disabling the endpoint entirely. If remote debugging is unavoidable, provide
network isolation and an authenticated transport boundary outside the process; never expose the package's raw
listener directly.
