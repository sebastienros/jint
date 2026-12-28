---
title: "Hosting"
description: "Choose the thread that runs the engine and answers the client."
---
```mermaid title="Which thread runs a command"
sequenceDiagram
  accDescr: The client sends a command to the server. The server puts it in a queue on its own thread. The engine thread runs it when it is pumped, and the result goes back as text.
  participant C as Client
  participant S as DevToolsServer
  participant E as Engine
  C->>S: Command
  Note over S: Server thread
  S->>E: Put in the queue
  Note over E: Engine thread:<br>runs when pumped
  E-->>S: Result as text
  S-->>C: Result
```

`EngineTargetOptions.ThreadMode` decides whose thread the engine thread is: yours, or one of the target.

## HostOwned

`HostOwned` is the default. Use it when your application already owns the engine loop:

```csharp
var engine = new Engine(options => options.UseDevTools());
await using var target = new EngineTarget(engine);

while (!stopping)
{
    target.Pump(); // must run on the engine's owning thread
    engine.Tasks.WaitForScheduledWork(TimeSpan.FromMilliseconds(50));
}
```

Keep pumping after the first script ends. Otherwise a client gets `Engine is not being pumped` after
`CommandTimeout`, and timers and promises stand still.

If a `JavaScriptException` escapes host-owned scheduled work, call
`target.ReportUncaughtException(exception)` on the engine thread if attached clients should receive it.
Reporting does not handle or suppress the exception.

`EngineTargetOptions.Url` is the address that clients show for the target. An absolute file path is published as a
`file://` URL.

## LibraryOwned

`LibraryOwned` creates one background thread for the target. Submit all host work through the target; do not
access or pump the engine from another thread.

```csharp
var engine = new Engine(options => options.UseDevTools());
await using var target = new EngineTarget(engine, new EngineTargetOptions
{
    ThreadMode = ThreadMode.LibraryOwned
});

await target.PostAsync(engine =>
{
    engine.Execute("globalThis.answer = 6 * 7", "startup.js");
});
```

Convert results to CLR values inside a `PostAsync<T>` callback. Never return a `JsValue` to the awaiting thread.

## Wait for a debugger

`WaitForDebuggerOnStart` holds host work until a client sends `Runtime.runIfWaitingForDebugger`:

```csharp
await using var target = new EngineTarget(engine, new EngineTargetOptions
{
    WaitForDebuggerOnStart = true
});

server.AddTarget(target);
server.Start();

if (!target.WaitForDebugger(TimeSpan.FromMinutes(2)))
{
    throw new TimeoutException("No debugger attached.");
}
```

A host-owned target must call `WaitForDebugger`; it pumps while waiting so the release command can run.
A library-owned target pumps itself.

## Lifetimes and timeouts

The host owns the `Engine` lifetime. Disposing an `EngineTarget` stops its library-owned thread and protocol
access but does not dispose its engine.

`DevToolsServer.DisposeAsync` waits until its connections have ended. A client that does not answer the
server's close frame is dropped after 5 seconds.

| `DevToolsServerOptions` | Default | Effect |
| --- | --- | --- |
| `CommandTimeout` | 30 s | How long a client waits. The command can still run later. A command that waits for a promise has no timeout |
| `PauseTimeout` | 30 s | The engine continues after this time in a debugger pause, even when the client still sends commands |
| `MaxMessageBytes` | 16 MiB | Largest message that the server accepts |
| `AllowedHostNames`, `AllowedOrigins` | Empty | Which other requests are accepted; see [Security](security.md#which-requests-are-refused) |
