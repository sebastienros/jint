---
title: "Console and timers"
description: "Give scripts console and timers, and run the work they schedule."
---
## Console

Enabling `console` alone does not write to standard output. Its default `ConsoleSink.Null` discards records.
Provide a text writer for the common case:

```csharp
var engine = new Engine(options => options.UseConsole(Console.Out));
engine.Execute("console.log('hello %s', 'world')");
```

Derive from `ConsoleSink` to route `ConsoleRecord` values to structured logging. A record identifies the
`ConsoleMethod`, raw arguments, log level, group depth, and trace frames. Read engine-owned `JsValue` arguments
during the callback rather than retaining them. Console formatting does not invoke script-visible getters.

To get the position of each call, override `WantsStackTrace` of the sink with `true` and read `record.StackTrace`.

`console` is not enumerable: `Object.keys(globalThis)` does not list it.

Uncaught promise rejections and errors escaping deferred callbacks use a separate `DiagnosticsSink`:

```csharp
var engine = new Engine(options =>
    options.UseWebApis().UseDiagnostics(diagnosticsSink));
```

Installing a sink changes callback failure handling: without one, the exception erupts from the pump; with one,
it is reported and pumping continues. Execution-limit exceptions always erupt. `DiagnosticsSink.Null` means
continue without host output, not the same behavior as no sink.

## Timers and the pump

```mermaid title="The loop of a host with timers"
flowchart TD
  accDescr: Wait until work is due, then call ProcessTasks. It runs the promise reactions, then one due timer, then the promise reactions again, until nothing is left.
  W[WaitForScheduledWork] -->|work is due| P[ProcessTasks]
  P --> M[Promise reactions]
  M -->|a timer is due| T[One timer]
  T --> M
  M -->|nothing left| W
```

Jint starts no thread or `System.Threading.Timer`. A timer fires on the first pump at or after its due time:

```csharp
var engine = new Engine(options => options.UseWebApis());

var value = await engine.EvaluateAsync("""
    new Promise(resolve => setTimeout(() => resolve(42), 20))
    """);
```

<div data-playground>

```js
setTimeout(() => console.log("timer"), 0);
queueMicrotask(() => console.log("microtask"));
console.log("script"); // script, microtask, timer
```

</div>

Promise reactions run before due timers, and each timer gets its own microtask checkpoint. Timers, delayed
scheduler tasks, idle-callback timeouts, and `AbortSignal.timeout` share the timer capacity;
`Options.WebApi.Timers.MaxActiveTimers` defaults to 1,000.

A timer calls its function with the global object as `this`, also in strict code. The callback of `queueMicrotask` gets
`undefined`.

Hosts that own a loop call `engine.Tasks.ProcessTasks()`. `TimeUntilNextScheduledWork` reports when to pump;
`WaitForScheduledWork` and `WaitForScheduledWorkAsync` wait but never process work.

`scheduler.postTask` adds priority and cancellation, while `scheduler.yield()` resumes in a fresh task.
`requestIdleCallback` runs only after higher-priority work; its default per-pump budget is controlled by
`Options.WebApi.Timers.IdleBudget`.

See [Thread safety](../thread-safety.md) before pumping from a dedicated thread.
