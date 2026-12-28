---
title: "Execution constraints"
description: "Limit time, memory, statements and recursion. Use several limits together."
---
Set several limits. None of them is a complete sandbox alone:

```csharp
var engine = new Engine(options =>
{
    options.LimitStatements(100_000);
    options.LimitMemory(16_000_000);
    options.LimitExecutionTime(TimeSpan.FromSeconds(2));
    options.ObserveCancellation(cancellationToken);

    options.Constraints.MaxRecursionDepth = 64;
    options.Constraints.MaxArraySize = 100_000;
    options.Constraints.RegexTimeout = TimeSpan.FromMilliseconds(250);
    options.Constraints.PromiseTimeout = TimeSpan.FromSeconds(2);
});
```

| Limit | What it bounds | Exception for the host |
| --- | --- | --- |
| `LimitStatements` | Statements | `StatementsCountOverflowException` |
| `LimitMemory` | Managed bytes allocated while the engine works, not the memory in use | `MemoryLimitExceededException` |
| `LimitExecutionTime` | Time the engine works, not time it waits | `TimeoutException` |
| `ObserveCancellation` | Until the token is cancelled | `ExecutionCanceledException` |
| `MaxRecursionDepth` | Nested calls of the same function; each function is counted separately | `RecursionDepthOverflowException` |
| `MaxArraySize` | Length of an array or argument list | `MemoryLimitExceededException` |
| `RegexTimeout`, 10 seconds by default | One match of a regular expression | `RegexMatchTimeoutException` |
| `PromiseTimeout`, 10 seconds by default | One wait for a promise | `PromiseRejectedException`; `TimeoutException` when `Modules.Import` waits for a loader |

Only the last two have a limit by default. In the three `Limit…` methods, zero, a negative value or the largest value
of the type means no limit.

A script cannot catch these exceptions. One case is different: with `CatchClrExceptions`, it can catch the timeout of a
promise that a host function waits for. Script that waits for a promise of the interrupted code gets
[an error in the next call](async.md#handle-failures).

Exceeding `LimitMemory` ends more than the call: the engine drops everything it has pending, also from earlier calls that
succeeded. Its timers, workers and module loads, and every `then` and `await` that has not run yet, are gone. A call that
waits for a promise at that moment, such as `EvaluateAsync`, fails with `MemoryLimitExceededException` too. Globals and
functions stay, so the engine can take new calls, but a long-lived engine has to start its pending work again. An action
from `Tasks.Post` is dropped too. Post again after the call has failed and its callbacks have returned.

No later call fails for what the failed call has started. When a `Task` that your function returned to it completes later,
or you settle a promise from `RegisterPromise`, nothing happens. One thing can stay: when your function catches the exception
of a callback, script goes on for a moment after the limit. A connection or an event listener that it adds then, such as a
`BroadcastChannel`, may still be there after the call.

The guard against stack overflow is on by default. It gives the script a `RangeError`, which it can catch.
Keep it on when you set `MaxRecursionDepth`: that limit does not see a recursion through `eval` or through functions
that are created again at each level.

For trusted scripts with a deep recursion, set `Constraints.MaxExecutionStackCount` to the number of nested calls to
allow. When the stack runs low, the script then continues on a new thread. A built-in that recurses by itself, such as
`JSON.stringify` of a deeply nested value, cannot do that, and the guard stops it. Do not set the option for untrusted
code: no limit counts the stacks of these threads.

## Know what the limits cannot stop

The engine checks its limits between steps. It cannot interrupt a host method or a .NET call that does not return.
For a hard bound, also limit the time, CPU and memory of the process.

- One match of a regular expression ends only through `RegexTimeout`.
- One large step can allocate far more than `LimitMemory` allows before it fails: `'x'.repeat(2**28)` takes 536 MB.
- In a long loop inside a built-in, such as `split`, time, memory and cancellation are checked about every 16 ms.
  `LimitStatements` is checked there once in 10,000 steps.
- `LimitExecutionTime` does not count an `await` that waits for the host. It does count a host method that waits.
- `MaxArraySize` ignores a list written out in the source, and one that the host passes in, except to a bound function
  with arguments of its own.

## Test with a clock of your own

`Options.Constraints.TimeProvider` replaces the clock of `LimitExecutionTime` and `PromiseTimeout`, so that a test does
not depend on the speed of the machine. While that clock stands still, `UnwrapIfPromise` and `Modules.Import` can wait
forever. `OperationDeadlineConstraint` takes its clock in its constructor.

## Bound several calls together

```mermaid title="What each limit covers"
sequenceDiagram
  accDescr: Time, statement and memory limits start at zero for each call into the engine. An OperationDeadlineConstraint between Begin and End covers all calls.
  participant H as Your code
  participant E as Engine
  Note over H,E: OperationDeadlineConstraint: Begin
  H->>E: Evaluate(first)
  Note over E: Time, statements and memory start at zero
  E-->>H: result
  H->>E: Invoke(second)
  Note over E: They start at zero again
  E-->>H: result
  Note over H,E: End: one deadline for both calls
```

```csharp
var deadline = new OperationDeadlineConstraint();
var engine = new Engine(options => options.AddConstraint(deadline));

deadline.Begin(TimeSpan.FromSeconds(2), cancellationToken);
try
{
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

This deadline includes the time spent waiting, but it ends the work only when script runs again. To end a wait too,
pass a `CancellationToken` to the `*Async` call. For one memory budget over all calls, use `Begin` and `End` of
`engine.Constraints.Find<MemoryLimitConstraint>()`.

Timers, callbacks and code after an `await` run without a call of their own. Together they get one more budget
until the next call. To give each pump its own, call `engine.Constraints.Reset()` before
`engine.Tasks.ProcessTasks()`.

## Bound what the host copies out of a result

`ToString()` and `ToObject()` run outside every limit. Strings share characters inside the engine, so a copy can be much
larger: 64 slices of a 1 MB string cost the script about 2 MB, and the host more than 130 MB. Use
`Engine.ConvertResult`:

<!-- snippet: guide-bounded-result -->
```csharp
var engine = new Engine(options => options.LimitMemory(16_000_000));
var value = engine.Evaluate(source);

// Unbounded: copies every string in full, whatever it shares.
var copied = value.ToObject();

// Bounded: checks each string's length before copying it.
var detached = engine.ConvertResult(value, ResultLimits.Conservative);
```
<!-- endSnippet -->

`ResultLimits.Conservative` allows 1,000,000 characters in one string and 2,000,000 in all. The length is checked
before the copy. A result over a limit throws `ResultLimitExceededException`, whose `Limit` names it.

Without the second argument, `ConvertResult` uses `Options.ResultLimits`. That is unlimited by default, and
`ResultLimits.Conservative` with `ForUntrustedCode`. `LimitMemory` applies to the conversion in both cases.

## Bound parsing

The limits above start after parsing. Limit the source separately:

```csharp
options.Parsing.MaxSourceLength = 100_000;
options.Parsing.MaxNodeCount = 25_000;
```

Source over a limit throws `ParsingLimitException`. Prepared code is not checked again when it runs, so set the
limits in the options of `Engine.PrepareScript` too. For module graphs, see [Modules](modules.md#limit-a-module-graph).

[Untrusted code](untrusted-code.md) has a complete set of limits to start from.
