# Jint.DevTools

Debug and profile a running [Jint](https://github.com/sebastienros/jint) engine with Chrome DevTools, Puppeteer or
another client of the [Chrome DevTools Protocol](https://chromedevtools.github.io/devtools-protocol/).

```bash
dotnet add package Jint.DevTools --prerelease
```

```csharp
using Jint;
using Jint.DevTools;

var engine = new Engine(options => options.UseDevTools());

await using var target = new EngineTarget(engine);
await using var server = new DevToolsServer(new DevToolsServerOptions { Port = 9222 });
server.AddTarget(target);
server.Start();

// Your loop runs the engine and answers the client.
while (running)
{
    target.Pump();
    engine.Tasks.WaitForScheduledWork(TimeSpan.FromMilliseconds(50));
}
```

Open `chrome://inspect` in Chrome and add `127.0.0.1:9222`.

> **The endpoint has no password.** Anyone who reaches it can run scripts in your process. Keep the default host
> `127.0.0.1`, and read [Security](https://sebastienros.github.io/jint/packages/jint-devtools/security/).

## Documentation

- [Getting started](https://sebastienros.github.io/jint/packages/jint-devtools/getting-started/)
- [Hosting and threads](https://sebastienros.github.io/jint/packages/jint-devtools/hosting/)
- [Debugging](https://sebastienros.github.io/jint/packages/jint-devtools/debugging/) and [profiling](https://sebastienros.github.io/jint/packages/jint-devtools/profiling/)
- [Supported domains](https://sebastienros.github.io/jint/packages/jint-devtools/domains/)

[Jint.Browser](https://sebastienros.github.io/jint/packages/jint-browser/) adds pages and their domains, such as `Page` and `DOM`.

## Requirements

.NET 10 or later. Native AOT is supported.

Licensed under BSD-2-Clause.
