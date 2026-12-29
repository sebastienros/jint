---
title: "Async and promises"
description: "Run scripts that use promises and await, and let them wait for your own tasks."
---
Use the async methods when a script may return a promise:

```csharp
var engine = new Engine();

var value = await engine.EvaluateAsync("""
    (async () => {
        await Promise.resolve();
        return 42;
    })()
    """, cancellationToken: cancellationToken);

Console.WriteLine(value.AsNumber());
```

`ExecuteAsync`, `InvokeAsync` and `Modules.ImportAsync` work the same way. No thread is held while they wait.
Await the task before you use the engine again, return it to a pool or dispose it.

If you already have a value that may be a promise, unwrap it:

```csharp
var pending = engine.Invoke("computeAsync");
var result = await pending.UnwrapIfPromiseAsync(cancellationToken);
```

A value that is not a promise comes back at once. `Options.Constraints.PromiseTimeout` also bounds the wait.

## Handle failures

Put the `try` around the `await`: script errors, parsing errors, limits and rejected promises all arrive through
the task. A rejected promise gives a `PromiseRejectedException`. Only wrong use throws at the call itself, such as
an `InvalidOperationException` because the engine is in use.

A [limit](constraints.md) or an exception of your own function, which the script cannot catch, ends the call. A promise
that the interrupted code had to settle, such as that of an `async` function, is rejected:

| Who waits for it | Fails with |
| --- | --- |
| The interrupted call | The exception itself |
| Your code in a later call | `PromiseRejectedException`. `JintException.TryGetClrException` returns the exception |
| Script | An `Error`, in the next call. Script that catches it goes on there, with new limits |

Script gets the error already in the same call, and goes on with the limits of that call, when your own function:

- catches the exception, so that the call goes on. The error comes when the script has ended that called your function.
  Until then the engine keeps about 4 KB for each exception, which adds up in a function that catches many in a loop
- waits for a promise while the exception is on its way, for example in a `finally`

A callback of a [stream](web-apis/encoding-files-and-streams.md) that is interrupted fails the stream, as if the callback had
thrown. So the reads, writes and pipes that wait for it are rejected too.

`engine.Tasks.PromiseRejectionTracker` does not report a promise that waited for the interrupted code when the exception
came, directly or through other promises. Any other promise that fails because of it is reported, such as:

- one that starts to wait only later
- one that a function of the script settles

A promise that waited is not reported either when the call does not fail with that exception. Your own function can catch it,
or another exception can take its place. And when an error of the script closes an iterator, the engine drops an exception
of your function that comes out of `return()`, but never a limit.

## Cancel a call

A cancelled call fails with an `OperationCanceledException`. If the token is cancelled before the call, no script
runs.

| The token stops | It does not stop |
| --- | --- |
| The script, also after an `await` | A host method that does not return |
| Waits inside the call, such as `UnwrapIfPromise` | A host `Task` that the script awaits: cancel it yourself |
| Requests that the call started, also after it returned | Script that runs outside the call, such as a later timer: use `ObserveCancellation` |
| Modules that the call loads | |

Jobs, timers and loads that a cancelled call leaves behind run at the next call or pump. Before you reuse the
engine, discard them with `engine.Advanced.RestoreGlobalSnapshot(snapshot)`, or use a new engine.

## When the engine drops its pending work

`RestoreGlobalSnapshot`, `Retire` and a script that exceeds `LimitMemory` end everything the engine has pending: timers,
loads, and every `then` and `await` that has not run yet. A call of the engine that waits, such as `EvaluateAsync`, fails
then. When your own code waits on another thread, `engine.Tasks.EvaluationCycleEnded` tells it to stop:

```csharp
var answer = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
void Stop(object? sender, EvaluationCycleEndedEventArgs e) => answer.TrySetException(e.Reason);

engine.SetValue("done", new Action<string>(value => answer.TrySetResult(value)));
engine.Tasks.EvaluationCycleEnded += Stop;
try
{
    engine.Execute("load().then(done);");
    return await answer.Task;
}
finally
{
    engine.Tasks.EvaluationCycleEnded -= Stop;
}
```

The event comes on the thread that runs the engine. When you retire a busy engine, it comes once the current call returns.
A handler must not throw, run script or restore a snapshot: each restore raises the event again.

To start work again, a handler calls `engine.Tasks.Post`, unless the engine was retired. It does so each time: one call that
exceeds `LimitMemory` can raise the event more than once, and each one drops what was posted before.

A web stream that a script keeps across a restore or an exceeded `LimitMemory`:

- stays usable when it was idle and a script made it
- fails every use when your code made it from a CLR stream, because that one is closed
- fails every use with an `AbortError` when it was waiting for its source or its sink, was part of a pipe or of the upload
  of a `fetch`, or was transferred

A promise that script got before can stay pending when it came from `next()` of an iterator.

## Let a script wait for your code

```mermaid title="A script waits for your code"
sequenceDiagram
  accDescr: Your code calls EvaluateAsync. The script calls a host function, which returns a promise from RegisterPromise. While the script awaits, no thread is held. Your code resolves the promise from any thread. The engine converts the value, continues the script, and the task completes.
  participant H as Your .NET code
  participant E as Engine
  H->>E: EvaluateAsync(script)
  E->>H: calls loadRow()
  H-->>E: promise from RegisterPromise()
  Note over E: await: no thread is held
  H->>E: resolve(row), from any thread
  Note over E: converts the row and continues
  E-->>H: the task completes
```

`engine.Tasks.RegisterPromise()` returns the promise and two functions, to resolve and to reject it. Both take CLR
values. An exception that you pass to reject reaches the script as an `Error`
[without its details](errors.md#clr-exceptions).

Jint can also turn a returned `Task` or `ValueTask` into a promise. This is experimental:

```csharp
var engine = new Engine(options =>
    options.ExperimentalFeatures = ExperimentalFeature.TaskInterop);
```

When the task fails, the script gets an `Error` [without the details](errors.md#clr-exceptions).

To give the engine work from another thread, see
[Queuing from another thread](thread-safety.md#queuing-from-another-thread).

## Carry host state across await

With `JobCallbackHooks`, a host function knows which of several concurrent flows called it, also after an `await`:

<!-- snippet: guide-job-callback-hooks -->
```csharp
public sealed class FlowHooks : JobCallbackHooks
{
    public static readonly AsyncLocal<string?> Current = new();

    // HostMakeJobCallback: runs when script registers a callback (then, await, ...).
    protected override object? Capture(Engine engine) => Current.Value;

    // HostCallJobCallback: runs around the callback, restoring even if it throws.
    protected override object? Enter(Engine engine, object hostDefined)
    {
        var previous = Current.Value;
        Current.Value = (string) hostDefined;
        return previous;
    }

    protected override void Exit(Engine engine, object? token) => Current.Value = (string?) token;
}
```
<!-- endSnippet -->

<!-- snippet: guide-job-callback-usage -->
```csharp
var engine = new Engine(options => options.Host.JobCallbacks = new FlowHooks());

// Runs body inside a named flow; an async body returns at its first await.
engine.SetValue("scope", new Func<string, JsValue, JsValue>((name, body) =>
{
    var previous = FlowHooks.Current.Value;
    FlowHooks.Current.Value = name;
    try
    {
        return body.Call();
    }
    finally
    {
        FlowHooks.Current.Value = previous;
    }
}));

// Any host function can now ask which flow it was called from.
engine.SetValue("hostOperation", new Action<int>(item =>
    log.Add($"{item} belongs to {FlowHooks.Current.Value}")));

await engine.EvaluateAsync("""
    (async () => {
        await Promise.all([1, 2, 3].map(async (item) => {
            await scope(`Item ${item}`, async () => {
                await null;
                await hostOperation(item); // "2 belongs to Item 2", ...
            });
        }));
    })()
    """);
```
<!-- endSnippet -->

- `Capture` runs when script registers a callback with `then` or `await`. `Enter` and `Exit` run around that
  callback. All three run on the engine's thread and must not throw.
- If `Capture` returns `null`, the callback runs without `Enter` and `Exit`, under whatever state is current.
- A promise that never settles keeps the captured object alive.
- One instance can serve several engines.
- The hooks cover promise callbacks and `FinalizationRegistry`, not `setTimeout` or `queueMicrotask`.

Jint does not have the `AsyncContext` proposal. The
[design note](https://github.com/sebastienros/jint/blob/main/docs/design/async-context.md) says how these hooks relate
to it.
