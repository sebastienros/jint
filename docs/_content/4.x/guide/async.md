---
title: Asynchronous code
description: Run scripts that use promises and await, and let them wait for your .NET tasks.
---
<!-- snippet: v4-async -->
```csharp
var engine = new Engine();

// A delegate that returns a Task gives the script a promise.
engine.SetValue("loadName", new Func<int, Task<string>>(async id =>
{
    await Task.Delay(10); // your database or HTTP call
    return $"user {id}";
}));

JsValue result = await engine.EvaluateAsync("""
    (async () => {
        const name = await loadName(7);
        return name.toUpperCase();
    })()
    """);

string text = result.AsString(); // "USER 7"
```
<!-- endSnippet -->

`EvaluateAsync`, `ExecuteAsync`, `InvokeAsync` (since 4.6) and `Modules.ImportAsync` (since 4.16) wait for the promise that the script returns. No thread is held while they wait.

Wait for the task before you use the engine again. Jint does not stop a second call that comes too early.

## Await .NET methods

| What the script calls | `await` in the script |
|---|---|
| A delegate that returns a `Task`, as above | Works |
| A method of an object that returns a `Task` or `ValueTask` | Needs `TaskInterop`. Without it, `await` gives the `Task` object at once and its error is lost |

<!-- snippet: v4-task-interop -->
```csharp
var engine = new Engine(options =>
    options.ExperimentalFeatures = ExperimentalFeature.TaskInterop);

engine.SetValue("store", store);

JsValue name = await engine.EvaluateAsync("store.LoadNameAsync(7)");
```
<!-- endSnippet -->

`TaskInterop` is marked as experimental.

:::caution[Scripts see the exception of a failed task]
When the task fails, `catch` in the script gets the .NET `AggregateException`, with its message and stack trace. It is not a JavaScript `Error`. Catch the exception in your delegate and return a result without details if the script is not trusted.
:::

## Stop a script that waits

<!-- snippet: v4-async-cancel -->
```csharp
var engine = new Engine(options =>
{
    options.CancellationToken(requestAborted); // while the script runs
    options.TimeoutInterval(TimeSpan.FromSeconds(5));
    options.Constraints.PromiseTimeout = TimeSpan.FromSeconds(5);
});

JsValue result = await engine.EvaluateAsync(
    script, cancellationToken: requestAborted); // while it waits for a promise
```
<!-- endSnippet -->

You need both tokens. The token of `EvaluateAsync` is only checked while the call waits for a promise. It does not stop `while (true) {}`.

| Limit | Covers |
|---|---|
| `options.CancellationToken(token)` | Running JavaScript code |
| Token of the `…Async` method | Waiting for the promise |
| `Constraints.PromiseTimeout` (since 4.4.1), 10 seconds | Waiting for the promise. Raise it for long tasks |
| `TimeoutInterval` | The call from its start, **including the time it waits** |

None of them stops your own task. Pass the token to it as well.

## Unwrap a promise that you have

<!-- snippet: v4-unwrap -->
```csharp
JsValue pending = engine.Invoke("computeAsync", 7);
JsValue result = await pending.UnwrapIfPromiseAsync();
```
<!-- endSnippet -->

A value that is not a promise comes back unchanged. `UnwrapIfPromise()` does the same but blocks the thread, for at most 10 seconds. It ignores `PromiseTimeout`; pass a `TimeSpan` for another limit.

## Handle failures

| Failure | Exception |
|---|---|
| A promise is rejected | `PromiseRejectedException`. `RejectedValue` is the reason |
| The wait takes longer than `PromiseTimeout` | `PromiseRejectedException`: `Timeout of … reached` |
| The token of the call is cancelled while it waits | `OperationCanceledException` |
| Syntax error, or an error outside a promise | `JavaScriptException` |

`EvaluateAsync` and `InvokeAsync` throw a `JavaScriptException` directly, not through the task. Put the call and the `await` into the same `try` block.

A rejected promise that nobody waits for gives no error. Listen to `engine.Advanced.PromiseRejectionTracker` (since 4.6) to find them.

## Create a promise yourself

`engine.Advanced.RegisterPromise()` returns a promise with a `Resolve` and a `Reject` function. Call them on the thread that uses the engine.

:::caution[Do not resolve from another thread]
Up to 4.18.2, `EvaluateAsync` can miss a promise that another thread resolves, and then it ends with a timeout. Return a `Task` from a delegate instead: that is safe.
:::

Promise callbacks run at the end of each call into the engine. When you wait outside such a call, for example in a game loop, run them with `engine.Advanced.ProcessTasks()`.

## Carry your own state across await

Several flows can run in one engine, and a .NET function may need to know which one called it. State that you set around a call is gone after the first `await`. `JobCallbackHooks` (since 4.17) carries it:

<!-- snippet: v4-job-hooks -->
```csharp
public sealed class FlowHooks : JobCallbackHooks
{
    public static readonly AsyncLocal<string?> Current = new();

    // The script registers a callback: then, await, …
    protected override object? Capture(Engine engine) => Current.Value;

    // Before the callback runs
    protected override object? Enter(Engine engine, object hostDefined)
    {
        var previous = Current.Value;
        Current.Value = (string) hostDefined;
        return previous;
    }

    // After it, also when it throws
    protected override void Exit(Engine engine, object? token) => Current.Value = (string?) token;
}
```
<!-- endSnippet -->

<!-- snippet: v4-job-hooks-usage -->
```csharp
var engine = new Engine(options => options.Host.JobCallbacks = new FlowHooks());
```
<!-- endSnippet -->

- `Capture` runs once for each `then`, `await` and `FinalizationRegistry`. Return `null` to carry nothing.
- `Enter` and `Exit` run around the callback, on the thread of the engine. None of the three should throw.
- The captured object lives as long as the promise does.
- One instance can serve all engines of the same `Options`.
