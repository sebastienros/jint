---
title: "Performance"
description: "Make scripts run faster: prepare them once, and choose how long an engine lives."
---
Measure with your own scripts and host objects. The [engine comparison](engine-comparison.md) has results for Jint and
other engines.

## Prepare repeated programs

Parse and analyze repeated source once:

```csharp
var prepared = Engine.PrepareScript(
    "items.reduce((sum, x) => sum + x, 0)",
    source: "sum.js",
    strict: true);

foreach (var items in batches)
{
    engine.SetValue("items", items);
    var total = engine.Evaluate(in prepared).AsNumber();
}
```

Prepare a module with `Engine.PrepareModule`. Prefer strict mode: it can be faster.

```mermaid title="Parse once, run on many engines"
flowchart TD
  accDescr: PrepareScript parses the source once. The prepared script can run on many engines at the same time. A new engine starts with empty caches. An engine from a pool has warm caches, but also keeps its old state.
  S[Source] -->|PrepareScript, once| P["Prepared script<br>thread-safe"]
  P --> N["New engine per request<br>isolated, cold caches"]
  P --> W["Engine from a pool<br>warm caches, old state"]
```

## Choose the right lifetime

Use a new engine for each request when scripts must not affect each other. An engine from a pool runs a script faster
the second time, but it keeps globals, modules, changes to prototypes and references to host objects.

Global snapshots can cheaply reset global bindings between trusted evaluations:

```csharp
var snapshot = engine.Advanced.CaptureGlobalSnapshot();

engine.Advanced.WithRestoredGlobals(snapshot, () =>
{
    engine.Evaluate(in prepared);
});
```

Always restore on failure as well as success. A snapshot is a configuration-reuse primitive, not isolation:
prototype mutations, reachable object graphs, CLR state, symbols, and modules survive. It also keeps the engine
and captured values alive.

Restoring ends the previous event-loop cycle: queued work is discarded, and a promise registered before the
restore cannot later resume against the restored globals. Restore only after every owned async operation has
completed.

A restore keeps the warmed interpreter caches, and with them the last callee and receiver each warmed call
or member-read site served. When those are host objects that must not outlive a request — a delegate closing
over a request's `IServiceProvider`, a wrapped `HttpContext` — release them as well:

```csharp
engine.Advanced.RestoreGlobalSnapshot(snapshot);
engine.Advanced.DiscardInterpreterCaches();
```

The engine, its realm, the prepared scripts and CLR member resolution stay warm; the next run of each script
rebuilds its handler tree, roughly a first run on a new engine minus building the engine. Discarding on every
return gives up the warm trees, so a pool that keeps busy engines warm can discard only when an engine goes
idle. A function expression held only by another object, module code and computed property keys are not
reached.

## Project data efficiently

`SetValue` wraps CLR objects and uses cached member resolution. CLR arrays default to
`ArrayConversionMode.Copy`, producing native JavaScript arrays; `LiveView` avoids the initial copy but exposes a
fixed-size wrapper and requires a separate `AllowWrite` grant for mutation.

For high-volume host-defined data, prefer built-in projection types over general `ObjectInstance` subclasses:
`JsObject.Create` with a shared `JsObjectLayout` for fixed records, `ArrayLikeObject` for live indexed
collections, and `NamedPropertyObject` for named records.

## Compile functions that run often

Jint interprets scripts. With this option it compiles functions that were called often to .NET code:

```csharp
#pragma warning disable JINT0002 // a preview

var engine = new Engine(options => options.Compilation.Enabled = true);
```

It is a preview and off by default. For now it covers functions that calculate with their own parameters and variables, with `if` and loops.
All others are interpreted as before. Results, errors and limits stay the same. Measure your own scripts before you turn it on:
compiling takes time and memory once per function, so it pays only for functions that run often. Engines that run the same
[prepared script](#prepare-repeated-programs) share the code.

A time limit includes the time that compiling takes, which is longest for the first function of a process, so leave room for it. A memory limit does not count what the compiler allocates.

Nothing is compiled in an engine with the debugger, code coverage or operator overloading, or under Native AOT.

Code that you evaluate through `engine.Debugger` while a compiled function runs does not see the parameters and variables of that
function. Set `options.Debugger.Enabled = true` if you need them: then nothing is compiled.

## Instrumentation changes execution cost

Statement coverage and exact custom constraints disable tight-loop optimizations. The evented profiler records
every call and adds per-call cost. Do not compare an instrumented run directly with an ordinary one; use
[Profiling](profiling.md) to diagnose script time and a CLR profiler for time inside host callbacks.
