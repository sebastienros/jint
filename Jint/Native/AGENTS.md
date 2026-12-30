# Agent instructions: ECMAScript built-ins

Governs `Jint/Native/`: what the ECMAScript specification defines. Objects and properties have
[their own file](Object/AGENTS.md).

### The specification

- **Read the normative text first, from the document that owns the feature:** <https://tc39.es/ecma262/> for the language,
  <https://tc39.es/ecma402/> for internationalization, `https://tc39.es/proposal-<name>/` for a proposal that is not merged. A dated
  edition or a compatibility table is out of date.
- **Where the text and test262 at the pinned commit disagree, test262 wins.** The `info:` block of a test often quotes the algorithm.
- **Keep to the order of the steps.** Script sees the order in which arguments are checked and converted.
- **Built-ins of a TC39 proposal are always registered.** There is no option for them. The web APIs under `Jint/WebApi/` are the
  opposite: a host has to ask for them.
- **An intrinsic is public only when a host calls it from C#**, as `new JavaScriptException(intrinsic, message)` does. A host that only
  hands it to script uses `engine.GetValue("Name")`.

### Arguments and callbacks

- **Do not call `arguments.AsSpan()`.** A host can call with an array of a narrower element type, such as `JsString[]`, and `AsSpan`
  then throws `ArrayTypeMismatchException`. Index the array, or copy the rest with `Arguments.Slice`.
- **Take a callback with `GetCallable(realm)`, then use its `Call`.** The extension method `JsValue.Call` is for hosts: for a value
  that is not callable it throws a CLR `ArgumentException`, which script cannot catch, instead of a `TypeError`.
- **Catch what a callback threw with `catch (Exception e) when (ThrowCompletion.Is(e) && ExceptionFilter.Keep(e, ref thrown))`, and
  take `ThrowCompletion.ValueOf(thrown, realm)`.** `JavaScriptException` alone misses the errors that are raised where no engine is at
  hand, such as `ToNumber` of a symbol, and `e` can be [an exception that the filter declined](../Runtime/ExceptionFilter.cs).
- **A job that has to settle a promise also does it when an [`Interruption`](Promise/Interruption.cs) ends the job**, a limit or an
  exception of the host. Otherwise a later wait for the promise never ends. Call `PromiseCapability.RejectInterrupted` in a `finally`,
  with `Interruption.Note` as the exception filter, or `ThrowCompletion.Is(e, out interruption, ref thrown)` where throw completions are
  caught too ([why no `catch`](../Constraints/AGENTS.md#the-native-stack)). Nothing there may run
  script or probe the native stack: what can call script goes to `Interruption.HoldBack`, which queues it once the exception is
  not on its way any more. The queue itself can run before that, from a listener that `return()` calls, for example.
- **A reaction of the engine names what it settles in the end**, as `IPromiseWaiter`. Without that, the promise is reported as an
  unhandled rejection beside the exception that the host got. Derive the reaction from `StepsContinuation`: an interruption that
  ends it then settles a waiter that is an `IInterruptedWaiter`, as every `PromiseCapability` is.
- **A promise job runs in the realm of its handler**, so `engine.Realm` is right there. An `IPromiseContinuation` starts in the realm
  of the pump: enter your own with a `RealmScope` before you create anything.

### Weak keys

- **When script chooses the keys and what the values refer to, use `InvertedWeakTable`, not `ConditionalWeakTable`.** A chain in which
  each value is the next key makes every collection of the second one quadratic, and no constraint can stop a collection. A table whose
  values lead to no key, as in `JsWeakSet`, can stay as it is.

### Closing an iterator after a throw

- **Step an `IteratorRecord`, and call its `CloseIfNotDone(CompletionType.Throw, interruption)` in a `finally` around the loop.** The
  record knows whether there is anything to close. A `catch` that throws again
  [overflows the stack](../Constraints/AGENTS.md#the-native-stack), so `Interruption.Note` beside the `finally` is what sets
  `interruption`: a limit or an exception of the host that is leaving already. The host gets that one, unless it is
  an exception of the host and `return()` reaches a limit.
- **When you throw the error after the close, call `Close(CompletionType.Throw)`.**
- **Put no `catch` around a close.** It drops by itself the errors that script could catch. What still comes out is for the host: a
  limit, a cancellation or the exception of a host function, and a `catch` would hide it.
- **A close written by hand has `IteratorInstance.CloseDiscards` as its filter**, for the same reason.
  `HostIteratorCloseConstraintTests` covers both; add your site there.

### `MaxArraySize`

- **Check the size before you allocate.** `ArrayCreate`, `CreateArrayFromList`, `ConstructFast` and `ConstructFromBuilder` check it.
  `new JsArray(engine, items)` takes the array as it is, so call `ArrayConstructor.ValidateElementCount` before you create `items`.
- **A list that grows with an iterator is checked at each step**, as `Array.from` does. A check at the end comes too late for an
  iterator that never ends.
- **An argument list is checked where it is built**, not where it is received: a new path that builds one from a count known only at
  run time calls `ArrayInstance.ValidateListLength`, behind `Engine._hasMaxArraySize`. A list that the host built needs no check.
- **Keep the check out of `CreateListFromArrayLike` and `ArrayOperations.GetAll`.** Any change there moved the inlining in
  `JsProxy.ValidateOwnKeysTrapResult` and made it slower. The checked variants stand beside them.
