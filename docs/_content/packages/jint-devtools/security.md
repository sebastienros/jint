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

A web page open in a browser on the same computer could try to reach the port, with a WebSocket or by DNS
rebinding. The server therefore checks every request as Chrome does, and answers `403 Forbidden` with the reason:

| Header | Accepted | Refused |
| --- | --- | --- |
| `Host` | None; an IP address; `localhost`; the name in `DevToolsServerOptions.Host`; a name in `AllowedHostNames` | Any other name, or a repeated header |
| `Origin` | None; `devtools://devtools`, the DevTools of Chrome; a value in `AllowedOrigins`; everything when the list has `*` | Any other value, `null` and an empty one included, or a repeated header |

Puppeteer, Playwright, chromedp, PuppeteerSharp and `ClientWebSocket` send no `Origin` and need no setting.

`/json/new` accepts only `PUT`; another method gets `405 Method Not Allowed`.

Allow a client that runs in a web page, or one that uses a host name:

```csharp
var options = new DevToolsServerOptions
{
    // A client that runs in a web page sends its page's origin.
    AllowedOrigins = { "https://tooling.example" },

    // Clients reach the server by a container's service name rather than an address.
    AllowedHostNames = { "jint-debug" },
};
```

Both lists are read when the server is created. An empty entry, or a host name with a port, throws
`ArgumentException`. No entry makes it safe to bind to `0.0.0.0`, which opens the endpoint to the network.

## Deployment guidance

- Start the server only when debugging is intentionally enabled.
- Keep it on loopback and rely on operating-system access controls around the process.
- Do not treat an ephemeral port as authentication.
- Do not log or publish the WebSocket URL to untrusted users.
- Dispose the server and targets when the debugging session ends.
- Leave `EngineFactory` unset unless clients must be allowed to create additional engines.
- Set Jint constraints and host capabilities according to the scripts being evaluated.

The [timeouts and size limits](hosting.md#lifetimes-and-timeouts) protect your process from a slow client. They do
not authenticate anyone.

## Engine authority

The protocol does not add CLR access by itself, but evaluation receives whatever authority the configured Jint
engine already has: host objects, CLR access, module loaders, network APIs, storage, and other extensions.
Treat connection access as equivalent to permission to use all of those capabilities.

For production systems, prefer disabling the endpoint entirely. If remote debugging is unavoidable, provide
network isolation and an authenticated transport boundary outside the process; never expose the package's raw
listener directly.
