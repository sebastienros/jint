# Agent instructions: the interpreter

Governs `Jint/Runtime/Interpreter/` and `Jint/Runtime/Coverage/`.

### The execution pipeline

1. Acornima parses the source into a syntax tree. A `Prepared<T>` holds such a tree, and many engines may run it at the same time.
2. `JintStatement.Build` and `JintExpression.Build` wrap each node in a handler. The handlers belong to one engine and hold its caches.
3. The engine walks the handlers. A statement returns a `Completion`; an expression returns a `JsValue`, or a `Reference` when it names
   a place that can be assigned.

### What engines may share

- **Put nothing that belongs to an engine on the syntax tree or in a static cache.** `Node.UserData` may hold constants, slot layouts
  and compiled patterns, but no handler with caches, no `Engine` and no object. Two engines may write the same node at once, so either
  value has to do. `GarbageCollectionTests`, `HandlerOwnershipTests` and `ParseOnlyPreparationRaceTests` cover what exists; add a
  case for what you add.
- **The key of a shared cache holds everything its value was built from**, engine options and argument values included. If it cannot,
  cache the step before: `JintBinaryExpression._operatorCandidates` keeps the candidates and chooses each time. Test with two engines,
  in both orders.

### Statement fast paths

- **A lane that skips `RunBeforeExecuteStatementChecks` owes three things:**
  1. It stands down while `ShouldRunPerStatementChecks` is set.
  2. It calls `RunAmortizedConstraintChecks` at a bounded rate, with the number of statements that run until the next call.
  3. It calls `ChargeStatement` once per statement.

  The first alone is not enough: with only a statement limit set, that flag is false. `LoopBody` is the model. A function body
  that runs through `ExecuteDirect` does not stand down: `ChargeStatement(statement)` runs the exact constraints as well.
- **A lane that gives a statement's result without running it also asks `BypassStatementFastPaths`**, or coverage and the debugger
  miss the statement.
- **Count on the engine, not in a field of the handler.** `ConstantStatement` is one instance for all engines.

### Suspension and resume

A generator or async function resumes by running its body again from the statement it stopped in. A mistake here shows as a side effect
that runs twice; usually nothing throws.

- **Test `context.IsSuspended()` after each operand, before you use its result.** A suspended `await` returns `undefined`, a `yield`
  its own operand. Test before `is not Reference`: a suspended key gives `Reference(base, undefined)`, and a Proxy or a getter can see
  that read.
- **A handler that evaluates several things parks what it has finished** on the suspendable, with itself as the key. It takes that back
  with `TryTake`, only while `IsResuming`: an entry that stays after a caught error is wrong for the next round of the loop. Do not park
  a placeholder, and do not use a field: other activations share the handler. `JintSequenceExpression` is the model.
- **Publish the place of a suspension through `ISuspendable.LastSuspensionNode`.** `if`, `switch`, `while`, `do`, `for` and `try` read
  only that to know that they should not evaluate their test again.
- **Do not suspend from a frame that has already suspended.** Its exception filters ask `IsSuspended` first.
- **Keep the handler you started with.** `DiscardInterpreterCaches` can drop a function's body before the resume.
- **A `return()` arrives as `GeneratorReturnException`.** A `catch` or `finally` in a handler treats it as a return, not as a throw.
- **Ask `SuspensionPoints.MaySuspend(node)` when the handler is built**, and give a node that cannot suspend a lane without any of
  this. Do not ask whether the *frame* can suspend: a loop in an async function is as hot as any other. The answer is a mark on the
  tree, made for the whole body before its handlers are built, so a new kind of body, or a new kind of suspension, belongs there too.
- **Add a case to `SuspensionAtEveryOperandTests` for what you add.** It suspends each operand in every kind of frame and
  compares with the same script without the suspension.

### Also

- **A `_slotNames` array is the layout that read sites are keyed on.** Do not write to one after it is built: a scope with other
  names takes a new array. Add a name to a scope that already exists with a binding method of `DeclarativeEnvironment` and not in its
  `_dictionary`: `AddBinding` then ends the paths that passed the scope while it lacked the name.
- **Slots do not say that an environment may be used again.** A block with a closure has slots, so that a site recognises its next
  scope, and needs a new environment for each entry: ask `BlockState.CanReuseEnvironment`, and keep none in debug mode.
- **What a script declares at its top level with `let`, `const` or `class` has a slot too**, in a `GlobalLexicalSegment` that no
  chain of environments contains: `SlotLocationCache` compares the global environment and hands out the segment. Such a binding
  never owns a string, because the host and later scripts read it. A segment is never resized; each script adds its own.
- **The names that a module declares have slots in its `ModuleEnvironment`.** An import has none, so a site that finds one is not
  remembered: its value is in the other module, whose slot the import remembers. A name known when the module is parsed, `*default*`
  included, belongs into the layout: a name that comes later marks the environment (`_hasInjectedBindings`).
- **A lane that enqueues its own `PromiseReaction` wraps the continuation in `PromiseOperations.MakeJobCallback`**, or a host's
  `JobCallbacks` hook misses it.
- **Re-raise a throw completion with `Throw.JavaScriptException(engine, value, in completion)`.** It marks the exception. Without the
  mark the debugger reports one throw once per frame.
- **Once it has the mark, a throw passes function bodies and blocks as an exception**, unless a debugger is attached
  (`JintStatementList.OnlyPasses`). So a statement that runs a block and has to do something after a throw either does it in a
  `finally`, or builds the block with `takesThrows` and gets a completion. `PassingThrowTests` has the statements; add yours.
- **`ReferencedGlobals` works the scopes out by itself, before the script runs.** When you change where a name is found, change
  `Jint/ReferencedGlobalsCollector.cs` as well, or a host that installs only the listed globals leaves one out.
- **A new cache of handler trees resets at `HandlerTreeCacheCeiling` and is emptied by `DiscardInterpreterCaches`**, unless a suspended
  frame finds its state through it.
- **A warmed read site keeps the prototypes up to the member alive, for up to two layouts.** It also keeps its last
  receiver, unless the shape can stand for it: the receiver is in shape mode, and its chain has only ordinary objects and
  built-in prototypes. The site lets go when it caches another receiver of the same kind or uses the entry of a
  layout, or when the host calls `DiscardInterpreterCaches`.
- **A leak test needs one `Prepared<Script>` run twice.** The caches fill from the second run on.
