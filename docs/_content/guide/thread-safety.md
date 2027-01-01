---
title: "Thread safety"
description: "Use an engine from one thread at a time, and give it work from other threads."
---
An engine serves one operation at a time. A call from another thread fails with `InvalidOperationException` while the
engine is in use.

```csharp
var value = await engine.EvaluateAsync(script);
pool.Return(engine); // only after the operation has completed
```

Keep one engine exclusively assigned to one request or operation. Await `EvaluateAsync`, `ExecuteAsync`,
`InvokeAsync`, `Modules.ImportAsync`, and `UnwrapIfPromiseAsync` before returning the engine to a pool or
disposing it. `Dispose` also fails while an operation owns the engine. It has then released nothing, so call it again
when the operation has completed.

Same-thread synchronous re-entry from a host callback is supported. Starting an async engine API from inside an
active engine call is not; the callback must return before ownership can transfer.

A JavaScript callback converted to a CLR delegate may be invoked on another host thread while the operation
that exposed it is still open, while an async engine operation or blocking event-loop drain is outstanding, or
while the host is waiting for scheduled work. Outside those admission windows, the call runs if nothing is using
the engine, and otherwise fails rather than silently racing or deadlocking it.

## Waiting while a callback runs

`UnwrapIfPromise`, `Tasks.WaitForScheduledWork` and their `Async` forms wait for such a callback, so it does not
matter which of the two reaches the engine first:

```csharp
var promise = engine.Evaluate("new Promise(resolve => startWork(resolve))");
// startWork may call resolve from another thread at any moment from here on
var value = promise.UnwrapIfPromise(TimeSpan.FromSeconds(5));
```

- A wait that finds a callback in the engine lets it finish. That counts toward the timeout of the wait and ends
  with its cancellation token.
- A callback that arrives while a wait is starting or ending waits for its turn.
- A promise from `Tasks.RegisterPromise` that is settled on another thread behaves like a callback here.

`Tasks.ProcessTasks` lets a callback finish as well, for at most `Options.Constraints.PromiseTimeout`, and then
fails. It is not a wait, though: a callback that arrives while it runs is refused. Hand such work to the engine with
[`Tasks.Post`](#queuing-from-another-thread) instead.

`Evaluate`, `Invoke`, `Modules.Import` and every other entry fail at once while a callback has the engine, and
nothing waits for one of those.

Do not let a callback block on the thread that waits for it, for example by calling a host method that posts to that
thread and waits for the answer. Neither can continue until the wait gives up, and a wait without a timeout gives up
only when its token is cancelled.

## Queuing from another thread

```mermaid title="Two threads and one engine"
sequenceDiagram
  accDescr: While one thread runs a script, a call from another thread fails at once. Tasks.Post from the other thread is only queued. The action runs when the first thread calls ProcessTasks.
  participant A as Another thread
  participant O as Thread of the engine
  participant E as Engine
  O->>E: Evaluate(script)
  A-xE: Evaluate(…) fails: engine in use
  A->>E: Tasks.Post(action), only queued
  E-->>O: result
  O->>E: Tasks.ProcessTasks()
  Note over E: runs the action
```

`Tasks.Post` is the deliberate cross-thread exception. It only enqueues and never runs script on the caller:

```csharp
engine.Tasks.Post(() => engine.Invoke("onMessage", payload));
```

The action runs on whichever thread next calls `engine.Tasks.ProcessTasks()`. Background task and module
completions may likewise enqueue work, but they do not grant permission for unrelated host calls while an async
operation owns the engine.

`engine.Advanced.Retire()` is another cross-thread entry. It permanently stops new script and queued work,
wakes a pending promise or scheduled-work wait, and releases transient resources once the current engine
entry returns. It does not preempt a script already running. Dispose the engine after that entry and
any outstanding `*Async` task complete.

## Values and construction

JavaScript objects are engine-affine. Build `JsObject`, `JsArray`, and other engine-owned values on the thread
that owns the engine, or while it is idle. Passing an object-valued `JsValue` to another engine is unsupported.

Jint does not check this by default. In your tests, let it throw when one thread builds an object while another thread
uses the engine. An object built while the engine is idle is not reported:

```csharp
// Before the first use of a type of Jint
AppContext.SetSwitch("Jint.EnableHostContractVerification", true);
```

A primitive `JsValue` (a string, number, boolean or BigInt) never changes once an engine has produced it. Script
that appends to the variable or property a string came from produces a new string and leaves the one the host
holds as it was. So reading a primitive from several threads at once is safe, even while the engine that
produced it keeps running. Some strings produce their text on first read, such as a long concatenation, a slice or
a `LazyJsString`. Those first reads may race, and every reader still gets the complete text.

A primitive may also be passed to another engine. Two engines can append to the same string at once, and each
builds its own result.

`Prepared<Script>` and `Prepared<Module>` are different: they are reusable, thread-safe, and may execute
concurrently on separate engines. A configured `Options` may also be shared by engines being constructed
concurrently, but finish configuring it before construction begins.

For a dedicated host loop, use `TimeUntilNextScheduledWork`, `WaitForScheduledWork`, and `ProcessTasks` as
described in [Web APIs](web-apis.md). There must still be only one drainer per engine.
