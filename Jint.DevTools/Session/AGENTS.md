# Agent instructions: sessions, targets and the engine thread

Governs `Session/`, `Transport/` and the targets (`DevToolsTarget`, `EngineTarget`, `TargetRuntime`). The thread rule is in
[`Jint.DevTools/AGENTS.md`](../AGENTS.md).

### How a command reaches the engine

`EngineDispatcher` is the only way from a transport thread to the engine. It queues the command, posts `Drain` with
`engine.Tasks.Post`, and the engine thread answers inside an ordinary job. Only the finished text goes back.

- **A command may not drain the engine.** It already runs inside a job, so `WaitForScheduledWork` and a blocking wait for a
  promise are refused. Attach reactions and complete from the job that runs them, as `Runtime.evaluate` does.
- **`Drain` never throws.** An exception would come out of the host's own `ProcessTasks`. Answer with it instead.
- **One drain answers one item.** A page's time budget would otherwise be spent by the commands that wait behind it.
- **A command that times out is answered, not cancelled.** It stays queued and still runs.
- **`CommandTimeout` does not end a command that waits for a promise of its engine.** Replacing the engine does
  (`TargetRuntimeTests`), and so does `Engine.Tasks.EvaluationCycleEnded` (`RuntimeExecutionStopTests`).
- **Do not call `MarkAwaitingScript` for a wait on host work.** `Page.navigate` waits for the new engine, and replacing the
  engine would end it.
- **Report an execution limit as that limit**, not as a timeout (`RuntimeExecutionStopTests`). Playwright reads a timeout as a
  destroyed page.
- **Keep the two timeout messages apart.** "Engine is not being pumped" means that no thread took the command. "Command timed
  out" means that it started and did not finish (`ThreadModeTests`).
- **Host work and commands share one queue, in order.** The exception is `WaitForDebuggerOnStart`: host work waits and commands
  do not, because a command ends that wait.

### Sessions

- **Only flattened sessions.** `flatten: false` is refused, and no recorded client sends `Target.sendMessageToTarget`.
- **The browser session touches no engine.** Do not create an engine to represent the browser.
- **`setAutoAttach` on an attached session attaches the children of that target.** Only a `tab` target of `Jint.Browser` has
  children. For any other target it answers success, because clients send it to every session.
- **An engine target has no browser contexts.** Without an `ITargetHost`, creating one is refused: an identifier that separates
  nothing would mislead the client.
- **Pass "wait for the debugger" in `TargetCreationRequest`**, not after the target exists. The first document would already
  have run.

### A target outlives its engine

A page gets a new engine with each navigation. `DevToolsTarget.Replace` installs it as a new `TargetRuntime`.

- **What belongs to one document goes on `TargetRuntime`. What the client keeps addressing goes on `DevToolsTarget`.**
- **A domain reads `target.Runtime` for each command.** A stored engine or table answers about the document before.
- **An identifier is never used again.** Context numbers are counted on the target, and tables start from a number that is
  unique in the process. An old identifier must fail, not name a new value.
- **A command queued for a replaced engine is refused, except `Input`.** An `Input` command names no document, so it goes to the
  new engine (`InputDuringNavigationTests` in `Jint.Tests.Browser`).
- **An isolated world is only a second name for the same realm.** It isolates nothing. A named one is made again after a
  navigation.

### The pause loop

While the debugger is paused, the engine thread is inside the `Break` or `Step` handler, and returning from it resumes the
script. `DebuggerDomain.RunPauseLoop` therefore answers commands on that thread, through `EngineDispatcher.DrainPaused`.

- **Nothing in the pause loop awaits onto another thread and then touches the engine.** No test finds this.
- **A pause always ends**: by a command, when the client goes away, or after `PauseTimeout`. Do not add an endless setting. The
  thread may be the host's own.
- **Answer almost every command while paused.** Only `Runtime.runScript` and `Profiler.*` are refused, because they start a new
  script. Evaluate through `DebugHandler.Evaluate`, not through a public entry of the engine.
- **Host work waits until the script runs again.** `DrainPaused` leaves it in the queue.
- **`Drain` does not enter itself, but `DrainPaused` runs inside it.** An evaluation can hit a breakpoint while its own command
  is being answered.
- **Keep reading the socket while a command is open.** `Debugger.resume` arrives on it, so replies may leave out of order.
- **Subscribe to `DebugHandler.Skip` only while a pause is requested.** Its return value sets the step mode, which would
  overwrite a step of the client.
