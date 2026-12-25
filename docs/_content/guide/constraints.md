---
title: "Execution constraints"
description: "Limit time, memory, statements and recursion. Use several limits together."
---
Configure several independent bounds; no single constraint is a complete sandbox:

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

Constraints are cooperative. They run at interpreter check points and cannot preempt a host callback or BCL
operation that does not return. Keep an outer request or worker deadline and use operating-system CPU and memory
limits for a hard boundary.

A single regular expression match is such an operation: only `RegexTimeout` ends it. A loop of matches inside one
built-in is not, and neither is a loop that calls a native function (`split`, `replace`, `array.map(re.test, re)`):
time, cancellation and memory limits are checked between its steps, at most once per tick of the system's coarse
clock (about 16 ms). `LimitStatements` and a custom constraint that is not `IsAmortizable` see such a loop once every
10,000 steps, so that what they count does not depend on the machine.

`LimitMemory` measures managed allocations while an engine operation is active, not retained heap, unmanaged
memory, or process memory. It bounds what the script allocates while it runs, not what the host copies out of
the result afterwards; see [Bound what the host copies out of a result](#bound-what-the-host-copies-out-of-a-result).
`LimitExecutionTime`, statement count, and memory normally reset around each top-level `Execute`, `Evaluate`,
`Invoke`, or `Call`.

`LimitExecutionTime` measures how long the engine works, not how long it waits. Its clock stands still while an
`await` waits for the host, while `Modules.Import` waits for a top-level `await`, and between two calls into the
engine. A host method called by script counts in full, including a wait inside it.

Script can also run without a call of its own: the continuation of an `await`, a timer, a callback, a getter the host
reads. All such work after a call shares one more interval, and one more statement count, until the next call. A host
that only pumps the engine gives each pump its own by calling `engine.Constraints.Reset()` right before
`engine.Tasks.ProcessTasks()`. To bound a whole operation with its waits, use `OperationDeadlineConstraint` or a
cancellation token.

A long `a + b` defers its copy, so it is charged when it is built, for the characters it appends, and a `+`
whose result alone would exceed the limit fails at once: no single string a script builds costs more than the
budget to read.

`MaxArraySize` bounds the arrays a script builds from a count: `Array(n)`, the element writes that grow an array,
and the built-ins and web APIs that hand script a list of what it stored. It also bounds the argument lists a count
chosen at run time makes longer: a spread, an array-like handed to `apply`, `Reflect.apply` or `Reflect.construct`,
and the bound arguments a chain of `bind` calls adds up. Past it the run ends with `MemoryLimitExceededException`.
A list written out in the source, such as `f(1, 2, 3)` or `[1, 2, 3]`, is no longer than the script, so it is not
counted. Neither is a list the host built and passes in, such as the arguments of `engine.Invoke` or a CLR
`ProxyHandler`'s keys. The exception is a bound function with arguments of its own: it counts them together with
the arguments it is called with, a host's included. Not every built-in is bounded yet:
`AsyncIterator.prototype.toArray` and `Array.prototype.toSorted` on an array-like are tracked in
[#4520](https://github.com/sebastienros/jint/issues/4520).

The native stack-overflow guard is enabled by default. It converts exhausted recursion headroom into a
catchable JavaScript `RangeError` while the engine can still unwind. `MaxRecursionDepth` is an additional,
configured recursion bound; it does not replace the native-stack guard for every recursion shape.

Non-positive or saturated values such as `int.MaxValue`, `long.MaxValue`, and `TimeSpan.MaxValue` disable the
corresponding built-in limit rather than creating an effectively large one.

## Bound a multi-entry host operation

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

Ordinary limits cover one engine entry, not a host loop that calls into the engine repeatedly. Bracket that
operation with `OperationDeadlineConstraint`:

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

The same two-second deadline spans the complete loop. A `MemoryLimitConstraint` can likewise be retrieved with
`engine.Constraints.Find<MemoryLimitConstraint>()` and bracketed with `Begin`/`End` to preserve one cumulative
allocation budget.

Alternatively, move the loop into one JavaScript evaluation or enforce the total budget in host code.

## Bound what the host copies out of a result

Strings can share characters: a long `slice` can be a view of the string it was cut from, and a long `a + b`
refers to its operands until something reads it. `LimitMemory` charges each such value only for what it adds,
yet `ToString()` and `ToObject()` copy every value in full, after the operation has ended and outside every
constraint. Under a 16 MB limit, 64 slices of one 1,048,576-character string cost the script about 2 MB, and
`ToObject()` on the array holding them then allocates more than 130 MB.

Read an untrusted result through `Engine.ConvertResult` with `ResultLimits`:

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

Both character limits are checked against a string's length before its characters are copied, and a slice
view or a deferred `a + b` knows its length without being flattened. `MaxStringLength` refuses any one string
or property name longer than it, and `MaxOutputCharacters` refuses the one that would take the running total
past it, so `MaxOutputCharacters` on its own bounds the characters one conversion copies: 2,000,000 under
`ResultLimits.Conservative`. A refusal throws `ResultLimitExceededException`, whose `Limit` names the bound
that was reached.

Called without limits, `ConvertResult` uses `Options.ResultLimits`: unlimited by default, and
`UntrustedCodeLimits.ResultLimits` (`ResultLimits.Conservative` unless changed) on an engine built with
`ForUntrustedCode`. Unlimited, it still runs under `LimitMemory` like any engine entry, and it checks a slice
view or a deferred `a + b` against what is left of the budget by its length before copying it: the 64 slices
above fail with `MemoryLimitExceededException` once about 15 MB has been copied.

## Bound parsing and results

Execution constraints begin after initial parsing. Limit source and AST size separately:

```csharp
options.Parsing.MaxSourceLength = 100_000;
options.Parsing.MaxNodeCount = 25_000;
options.ResultLimits = ResultLimits.Conservative;
```

Prepared code is parsed once and is not reparsed or rechecked on execution. Configure preparation limits when
accepting untrusted source. See [Running untrusted code](untrusted-code.md) for a complete starting profile.
