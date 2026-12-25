---
title: "Native AOT"
description: "Publish an application with Jint.DevTools as Native AOT."
---
`Jint.DevTools` works in a Native AOT application without extra settings:

```csharp
var engine = new Engine(options => options.UseDevTools());
await using var target = new EngineTarget(engine, new EngineTargetOptions
{
    ThreadMode = ThreadMode.LibraryOwned
});
await using var server = new DevToolsServer();

server.AddTarget(target);
server.Start();

await target.PostAsync(engine =>
{
    engine.Execute("globalThis.ready = true", "startup.js");
});
```

A typical project enables AOT in its project file:

```xml
<PropertyGroup>
  <TargetFramework>net10.0</TargetFramework>
  <PublishAot>true</PublishAot>
</PropertyGroup>
```

Then publish for the required runtime:

```bash
dotnet publish -c Release -r linux-x64
```

Native AOT does not change the [threading requirements](hosting.md) or the
[unauthenticated endpoint risk](security.md). Keep the listener on loopback and submit library-owned engine
work through `Post` or `PostAsync`.
