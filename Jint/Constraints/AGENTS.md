# Agent instructions: execution constraints

Governs everything that bounds a run: `Jint/Constraint.cs`, `Jint/Constraints/`, the stack guard, and every place that asks them. How
a host sets limits is in [the guide](../../docs/_content/guide/constraints.md).

### What one budget covers

- **One host entry is one budget.** `Engine.ExecuteWithConstraints` resets it on the way in and out. A nested entry shares the outer
  budget; otherwise `while (true) hostCallback()` would never end.
- **A chunk of a streamed answer that the host takes starts the memory budget over** (`RestartBudget`): the body has no
  end, and a `pull()` or a pipe keeps the budget it began with. So all reads of a body run under the operation that made
  its stream (`JoinForRead`). The first read starts it over, and so does each chunk, with the operation in progress and the
  one that made a chunk which waited. The limit is checked first, and nothing starts over while a window is armed. Nothing
  that script consumes may call it.
- **A new public entry that runs script goes through `ExecuteWithConstraints`.** Without it the clock stands still and no memory
  operation is open, so neither limit works.
- **An engine loop over callbacks takes that bracket once, around the loop.** Inside the loop, each callback would get a new budget.
  Test with several callbacks, because one cannot show the difference.
- **Script that runs outside an entry** is limited only because `EventLoop.RunAvailableContinuations` and
  `Engine.EnterExecutionContext` start the clock. A new way in has to pass one of them.
- **A new wait goes through `Engine.WaitForWork`**, which stops the clock while it waits, and takes its deadline from
  `Engine.GetWaitTimestamp`.
- **A wait for a promise or a load ends with its cycle**, because `LimitMemory` and a restored snapshot drop what is pending. Read
  `EventLoop.Generation` before the wait claims the engine, and call `EventLoop.ThrowIfCycleEnded` in its loop. A wait on another
  thread registers with `EventLoop.EndWithCycle`, and is completed also when its caller gives up. Code that sees only the public API
  subscribes to `Engine.Tasks.EvaluationCycleEnded`.
- **What an operation registers after it exceeded `LimitMemory` ends with it.** A host function can swallow the exception of a
  callback, so script runs on. New deferred work has to capture `Engine.CaptureMemoryLimitState` (`CaptureEventLoopRegistration`
  does), which makes `MemoryLimitConstraint` end the cycle again when the operation leaves. What captures only the
  generation, such as a `BroadcastChannel` or a `WebSocket`, does not, and stays when nothing else was registered.

### Bounding a host-driven sequence

A host that calls a function in a loop, `foreach (var row in rows) predicate.Call(row);`, gets a new budget for each call.
`Engine.Constraints.Check()` between the calls does not help, because the clock stands still there. Keep the reset: a reused engine
depends on it, and `HostCallLoopConstraintTests` pins it. The host has these choices:

| The host wants | It uses |
| --- | --- |
| a time limit, checked between calls | its own `Stopwatch` |
| all limits for the whole sequence | the loop in script, `rows.forEach(predicate)`, which is one entry |
| a time limit or a token inside the calls too | `OperationDeadlineConstraint`, with `Begin` and `End` around the sequence |
| a memory limit | `MemoryLimitConstraint.Begin` and `End` around the sequence |
| a budget of its own | a `Constraint` whose `Reset()` does nothing |

### A loop inside a built-in checks the limits itself

It runs no statement, so nothing else checks them.

| One step is | Call |
| --- | --- |
| cheap, such as reading an element | `Engine.CheckConstraintsPeriodically()` in each step; the steps of `IteratorInstance` count already |
| expensive by a known amount | `Constraints.Check()` at a smaller interval of its own, as `NonIsoCalendars.CalendarWalkCheckInterval` |
| as expensive as the script likes: a regular expression match, an `ICallable` that may be native | also `Engine.CheckAmortizedConstraintsAfterNativeStep()` after each step; `CallbackInvoker` and the `*WithTimeout` methods of `RegExpPrototype` do it already |

A loop around another loop needs its own count, because the inner one may be too short to reach a check.
`HostNativeStepConstraintTests` has the existing loops; add yours.

### The native stack

A stack overflow ends the process. No `catch` sees it, and a test run dies instead of failing.

- **A recursion whose depth the script decides becomes a loop, or probes once per level** with
  `StackGuard.EnsureNativeStackHeadroom`:

  | The recursion is in | Probe |
  | --- | --- |
  | a `Function` that runs or forwards to other code | at the top of `Call` |
  | a generator | at the top of `GeneratorResume` and `GeneratorResumeAbrupt`; not every step calls `next` |
  | a built-in iterator over another one | at the top of `next`, `return` and `throw` |
  | a walk over objects | where it hands over to another object |
  | a walk over the syntax tree | with `SyntaxNesting.Enter` |

- **These probes stay on when `MaxExecutionStackCount` is set**: nothing else stops a deep native recursion. A call expression and the
  entry of a script function (`StackGuard.MayStayOnCurrentStack`) ask for `StackGuard.HopMargin` more stack than they do, so they move
  to a new thread before one of them throws.
- **A route that moves to a new thread has to count in `StackGuard.NestedCalls`**, or an endless recursion takes one thread after
  another. A coercion, a proxy trap and a direct `eval` push no frame on the call stack, so it reads the execution contexts too.
- **`Engine.CallNativeFunction` probes; `JintCallExpression` and `Engine.Invoke` do not.** Leave it so. Some built-ins have only the
  probe of the first one, and the callees of the other two probe themselves.
- **The second probe on an accessor read stays.** Removing it was measured and gained nothing
  ([#4013](https://github.com/sebastienros/jint/issues/4013)).
- **Do not throw from inside a `catch` on a recursive path**, also not with `throw;`. The frames below stay until the handler ends,
  so the error overflows the stack on its way up. Clean up in a `finally`, with a flag for whether the steps completed. When that has
  to know the exception, `Interruption.Note` is the filter that tells it.
- **What a filter noted need not happen.** It runs before the `finally` blocks further in, and one of a host function can replace the
  exception with an error that script catches. So a filter changes nothing but a local, and every way out of the `try` without an
  exception clears that again, a `return` too. Add a case to `HostReplacedInterruptionTests`, and see it fail without that line.
- **Record an exception and throw it after the handler only where few levels do it**, as `WrappedFunction.Call` does. Each level copies
  the stack trace, which took 1 GB at 1,000 levels. `HostInterruptionStackTests` measures stack and memory; add your recursion.

### Adding or changing a limit

- **The largest value of the type means no limit:** `int.MaxValue`, `TimeSpan.MaxValue`. Do not reject or clamp it.
  `ValidateSecurityConfiguration` tells the host, from the value as it was set.
- **What zero means depends on the limit.** For the statement, memory and time limits and the regular expression timeout, zero or less
  is no limit. `MaxRecursionDepth` and `MaxArraySize` take zero as a limit of zero. The module limits refuse it
  (`Engine.ValidateModuleOptions`).
- **A constraint factory captures the value, not the `Options`.** A worker runs the factory for its own engine, which has its own
  clock.
- **Take a regular expression's timeout from `RegexConversionOptions.ResolveTimeout`**, to compile it and for every match. Acornima's
  `ParserOptions.RegexTimeout` looks the same and is not the engine's. `null` means that the engine that runs it decides.
- **Code that clears the constraints puts back what is no budget**, as the untrusted profile does with the host's cancellation token.
- **Charge memory for a deferred value when it is built** (`MemoryLimitConstraint.ChargeDeferredConcatenation`). It may be read after
  the run.
- **`IsAmortizable` is `true` only for a constraint that observes and does not count.** Any other constraint switches off the
  tight-loop lane, except `MaxStatementsConstraint` when it is the only one that counts. Debug mode and coverage switch it off too, so
  do not measure with them on.
