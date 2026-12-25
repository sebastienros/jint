---
title: "Untrusted code"
description: "Run scripts that you do not control, with limits in the engine and isolation around the process."
---
Start with the hardened profile, and adjust its limits to your scripts:

```csharp
var limits = UntrustedCodeLimits.Default with
{
    TimeoutInterval = TimeSpan.FromSeconds(1),
    MaxStatements = 50_000,
    MemoryLimit = 16_000_000
};

var options = new Options().ForUntrustedCode(limits);
options.Strict = true;

using var engine = new Engine(options);

using (limits.BeginOperation(engine, requestAborted))
{
    var value = engine.Evaluate(source);
    return engine.ConvertResult(value, limits.ResultLimits);
}
```

Jint runs inside your process and is not a security boundary of the operating system. Protection comes in layers:

```mermaid title="Layers around a script"
flowchart TD
  accDescr: A process or container with few rights limits CPU, memory, files and network. Inside it, the engine limits time, statements, memory and recursion. The script runs in the engine. It has no access to .NET, only to the functions and objects that you expose.
  P["Process or container<br>CPU, memory, files, network"] --> E["Engine with ForUntrustedCode<br>time, statements, memory, recursion"]
  E --> S[Script]
  S -->|only what you expose| H["Your functions<br>and objects"]
  S -.-x|no access by default| N[".NET types,<br>files, network"]
```

## Hardened profile

`ForUntrustedCode` sets finite limits, keeps the guard against stack overflow, and turns these off:

- access to CLR namespaces and reflection, writes to CLR objects, live views of CLR arrays, and extension methods;
- loading modules from files, the debugger, `eval` and the `Function` constructor;
- `Atomics.wait` that blocks the thread.

`BeginOperation` adds one deadline and one memory budget for everything until it is disposed: several calls,
callbacks, the conversion of results and JSON. It needs a token that can be cancelled. Keep it open until an async
operation has finished. The limits on statements and time of a single call still start again with each call.

The profile wins over other options: it replaces your own limits, and turning one of these features on again has no
effect. To allow one of them, set the options yourself instead of using the profile.

It does **not** turn off Web APIs. `fetch`, sockets, storage and workers that you enabled stay enabled, with the policy
that you gave them.

## Validate a custom policy

If you set the options yourself, let Jint check them:

```csharp
options.EnsureSecurityConfiguration(
    SecurityConfigurationPolicy.UntrustedScripts);

var engine = new Engine(options);
var report = engine.Diagnostics.ValidateSecurityConfiguration(
    SecurityConfigurationPolicy.UntrustedScripts);
```

Each finding has a fixed `JINTSEC…` code. The check changes nothing, and it cannot see what your callbacks, loaders
and network clients do.

## Host responsibilities

- Expose as little as possible. Leave CLR access, writes and network APIs off unless the script needs them.
- Limit the [source](constraints.md#bound-parsing), the [module graph](modules.md#limit-a-module-graph), and the size of
  what you log or send.
- Read results with `ConvertResult`, not with `ToString()` or `ToObject()`: see
  [Bound what the host copies out of a result](constraints.md#bound-what-the-host-copies-out-of-a-result).
- Use one engine per trust domain. A global snapshot does not undo changes to prototypes, modules or CLR objects.
- Leave `AgentCanSuspend` off on threads that serve requests or a UI.
- Keep a deadline outside the engine: its limits cannot interrupt a host method.
- Run hostile code in a process with few rights that you can throw away.
