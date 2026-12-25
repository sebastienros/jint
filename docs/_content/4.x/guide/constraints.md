---
title: Limits
description: Stop scripts that run too long, use too much memory or never end.
---
An engine has no limits by default. Set several, because each one covers something else:

<!-- snippet: v4-limits -->
```csharp
var engine = new Engine(options =>
{
    options.TimeoutInterval(TimeSpan.FromSeconds(2));
    options.MaxStatements(100_000);
    options.LimitMemory(16_000_000); // bytes
    options.LimitRecursion(64);
    options.MaxArraySize(100_000);
    options.RegexTimeoutInterval(TimeSpan.FromMilliseconds(250));
    options.Constraints.StackOverflowGuard = true;
});
```
<!-- endSnippet -->

| Limit | Default | When it is reached |
|---|---|---|
| `TimeoutInterval(time)` | None | `TimeoutException` |
| `MaxStatements(count)` | None | `StatementsCountOverflowException` |
| `LimitMemory(bytes)` | None | `MemoryLimitExceededException` |
| `LimitRecursion(depth)` | None | `RecursionDepthOverflowException` |
| `MaxArraySize(length)` | 4,294,967,295 | `MemoryLimitExceededException` |
| `RegexTimeoutInterval(time)` | 10 seconds for each match | `RegexMatchTimeoutException` |
| `CancellationToken(token)` | None | `ExecutionCanceledException` |
| `Constraints.StackOverflowGuard` (since 4.16) | `false` | JavaScript `RangeError` |
| `Constraints.PromiseTimeout` (since 4.4.1) | 10 seconds | `PromiseRejectedException` |
| `MaxJsonParseDepth(depth)` | 64 | JavaScript `SyntaxError` |

A script cannot catch the .NET exceptions in this table. It can catch the JavaScript errors.

:::caution[A very large number means no limit]
Zero, negative numbers, `int.MaxValue`, `long.MaxValue` and `TimeSpan.MaxValue` **remove** the time, statement and memory limits. `LimitRecursion()` without a number is the opposite: it allows no recursion at all.
:::

## Know what a limit does not cover

- **Your own code.** Jint checks the limits between steps of the script. It cannot interrupt a .NET method that does not return.
- **One large step.** `'x'.repeat(2**28)` allocates 536 MB under a limit of 16 MB, because memory is checked between steps. As the last step of a script it does not even throw.
- **Parsing.** The code is parsed before the limits start. Check the length of the text yourself.
- **Reading the result.** `ToObject()` and `ToString()` run [without limits](values.md#from-javascript-to-net).
- **Memory of the process.** `LimitMemory` counts what the current thread allocates during a call, also what is already free again. After an `await` continues on another thread, it counts nothing.
- **Short scripts and tokens.** Cancellation is checked every few dozen statements. A short script can finish although its token is cancelled.

For a hard limit, run the script in a process that you can stop.

## Limit several calls together

Every `Execute`, `Evaluate`, `Invoke` and `Call` starts all limits again. A loop of 1,000 calls with a limit of 2 seconds can run for 2,000 seconds.

`OperationDeadlineConstraint` (since 4.16) covers everything between `Begin` and `End`:

<!-- snippet: v4-operation-deadline -->
```csharp
var deadline = new OperationDeadlineConstraint(); // one for each engine
var engine = new Engine(options => options.Constraint(deadline));

deadline.Begin(TimeSpan.FromSeconds(2), cancellationToken);
try
{
    engine.Execute(script);
    foreach (var row in rows)
    {
        engine.Invoke("render", row);
    }
}
finally
{
    deadline.End();
}
```
<!-- endSnippet -->

- When the time is over, the running or next call throws a `TimeoutException`.
- When the token is cancelled, it throws an `OperationCanceledException` with this token.
- Outside `Begin` and `End` it does nothing, so it can stay in a pooled engine.
- You can use it together with `TimeoutInterval` as the limit of each single call.

For statements and memory there is no such limit. Move the loop into the script: then it is one call.

## Survive endless recursion

Without a guard, `function f() { return f() + 1 }` uses up the stack and **ends your process**. No `catch` helps.

| Setting | What it does |
|---|---|
| `Constraints.StackOverflowGuard = true` | Measures the free stack at each function call and throws a `RangeError`. The engine stays usable |
| `LimitRecursion(depth)` | Counts how often the same function is on the stack. Functions that are created again at each level are not found |
| `Constraints.MaxExecutionStackCount` | Continues on a new thread. It covers only direct calls and replaces the guard for them. Do not use it for untrusted code |

Use the first two together. The guard costs about 2% in scripts with much recursion.

The guard also covers long chains of modules that import each other while they are linked and evaluated. Loading them is not covered.

A tail call in strict mode needs no stack, but `LimitRecursion` counts it.

## Use a new token for each request

The token belongs to the options. In an engine that you reuse, replace it before each request:

<!-- snippet: v4-cancellation-reset -->
```csharp
var engine = new Engine(options => options.CancellationToken(firstToken));

// Before the next request
engine.Constraints.Find<CancellationConstraint>()!.Reset(requestAborted);
```
<!-- endSnippet -->

## Write your own limit

<!-- snippet: v4-custom-constraint -->
```csharp
public sealed class HeapConstraint(long maxBytes) : Constraint
{
    // Often, while the script runs
    public override void Check()
    {
        if (GC.GetTotalMemory(forceFullCollection: false) > maxBytes)
        {
            throw new InvalidOperationException("The process uses too much memory.");
        }
    }

    // At the start and the end of each call into the engine
    public override void Reset()
    {
    }
}
```
<!-- endSnippet -->

<!-- snippet: v4-custom-constraint-usage -->
```csharp
var engine = new Engine(options => options.Constraint(() => new HeapConstraint(500_000_000)));
```
<!-- endSnippet -->

Pass a function, as here, when several engines use the same `Options`. Each engine then gets its own object. `Constraint(new HeapConstraint(…))` shares one object between all of them.

`Check` runs very often, so keep it fast.
