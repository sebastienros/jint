---
title: "Create an engine"
description: "Configure an engine, use its options again, and end its life."
---
```csharp
using Jint;

var engine = new Engine(options =>
{
    options.Strict = true;
    options.Culture = CultureInfo.GetCultureInfo("en-US");
    options.TimeZone = TimeZoneInfo.Utc;
});
```

Strict mode is usually preferable and can execute faster. CLR namespace access, module loading, web APIs,
and Node compatibility are disabled until explicitly installed.

## Reusable options

Configure an `Options` instance completely before constructing engines:

```csharp
var options = new Options
{
    Strict = true
};

var first = new Engine(options);
var second = new Engine(options);
```

The configured instance may be shared by engines being constructed concurrently. Construction freezes the
options; later setters and registrations throw. Each engine still receives its own constraint state and
JavaScript realm.

## Expose host values

```csharp
var engine = new Engine()
    .SetValue("log", new Action<string>(Console.WriteLine))
    .SetValue("answer", 42);

engine.Execute("log(String(answer))");
```

`SetValue` adds a global. Exposing a CLR object grants scripts access to its public members under the
[interop policy](clr-interop.md).

## Read the options of an engine

A component that only receives an `Engine` can check what it allows. `engine.Options` is read-only:

```csharp
if (engine.Options.Interop.AllowWrite)
{
    throw new InvalidOperationException("This engine may write to host objects.");
}
```

With `ForUntrustedCode` you read the hardened values, not the ones you set. Read the property again after
`engine.WebApi.Enable`, which replaces the options of that engine.

## Engine lifetime

An engine serves one operation at a time and is not [thread-safe](thread-safety.md). Await an async call before you use
the engine again or dispose it.

| To | Use |
| --- | --- |
| Release the engine | `Dispose()`. Calling it twice is safe |
| Know that it is gone | `IsDisposed`, or the event `Disposed`, raised once at the start on the thread that calls `Dispose`. A handler must not run script or post work |
| End its work for good, from any thread | `engine.Advanced.Retire()`, then `Dispose()` when the current call has returned |
| Know that it is retired | `IsRetired` |
| Reset the globals of a trusted engine | `CaptureGlobalSnapshot` and `RestoreGlobalSnapshot`: see [Performance](performance.md#choose-the-right-lifetime) |

`Retire` lets the current script finish, wakes waits, and releases timers, requests and locks. Later calls throw
`InvalidOperationException`. After `Dispose`, `Tasks.Post` throws `ObjectDisposedException`.

A snapshot does not isolate scripts from each other. Use separate engines for that.
