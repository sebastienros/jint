# Agent instructions: the web APIs

Governs `Jint/WebApi/`, `Options.WebApi.cs`, `Engine.WebApi.cs` and `Intrinsics.WebApi.cs`.

These are host APIs, not part of the language, so nothing is installed unless the host asks for it. They use only the BCL.
Fetch, cookies and the observers have their own file, [`Fetch/AGENTS.md`](Fetch/AGENTS.md). Event dispatch is in
[`Events/event-dispatch.md`](Events/event-dispatch.md).

### Citing the living standard

Cite the document that defines the feature: `fetch` is WHATWG Fetch, `setTimeout` is HTML, `DOMException` is WebIDL. Never
cite MDN.

### For every file

- **Wrap the whole file in `#if NET8_0_OR_GREATER`**, also a test file that uses these types. Build the whole solution: only the
  older target frameworks show a mistake.
- **Install a global in `WebApiRegistration`, lazily.** It must not replace a global that the host set, and an ordinary
  `ShadowRealm` gets none. `[JsIntrinsicReference]` does not fit: it installs everywhere (`WebApiRegistrationTests`,
  `RealmWebApiInstallationTests`).
- **Members are enumerable, unlike built-ins of the language.** The generator's default is therefore wrong here. The summary of
  `WebIdlPropertyAttributeTests` lists the flags for each kind of member.
- **Leave the order of a prototype's names as the generator writes it.** The reason is at the sort in
  `Jint.SourceGenerators/Models.cs`.

### Features

- **Declare a flag in `WebApiFeatures` only when the feature exists.** Do not change the value of an existing flag: hosts store
  them.
- **`WebApiFeatures.Default` leaves out every capability that a host has to grant by name**: network, storage that persists,
  incoming requests and workers.
- **`DOMException` and `QuotaExceededError` come with any feature**, because the others report errors with them. When an
  algorithm gives both `quota` and `requested`, `requested` is not smaller.

### Timers and tasks

- **One due timer runs at a time, and only when the job queue is empty.** Every timer gets its own microtask checkpoint
  (`TimerTests`).
- **Any other task queue waits while `HasPendingEventLoopJobs`, with one pump for each feature.** Two instances that each wait
  for the other's job would never run.
- **There is no background thread.** Read the `TimeProvider`, never `CreateTimer`. An engine that nobody pumps fires no timer.
  Report the next due time through `Engine.TimeUntilNextPumpScheduledWork`, or a waiting host sleeps past it.
- **Set an interval again before its callback runs**, so that a throw does not stop it.
- **`RestoreGlobalSnapshot` clears the queues.** A job that is already on its way carries the `EventLoopGeneration` of its
  registration and is dropped. A callback that is no job, such as an abort algorithm, asks `Engine.HasCycleEnded` itself.
- **A stream that waits for its source or its sink when the cycle ends is errored, an idle one stays usable** (`JsStream`,
  `HostStreamCycleEndTests`). The engine knows only the streams that wait, so call an algorithm of a source, a sink or a
  transformer through `JsStream.WaitUpon`. A transferred stream counts as waiting until it has ended, and its
  port tells the stream at the other end (`JsMessagePort.ChannelLostHandler`). A new operation of the engine that locks a
  stream passes itself as the `IStreamLockHolder` when it acquires the reader or writer, and lets go of the stream in
  `EndWithCycle`.
- **Other steps that can call script while somebody waits, such as `size()`, go through `StreamPromises.Perform` or
  `PerformThen`.** Otherwise a limit or an exception of the host that ends them leaves promises pending
  (`HostStreamInterruptionTests`).
- **`Atomics.waitAsync` deadlines are checked once per pump pass**, not only when the queue is empty: a script that polls never
  empties it (`AtomicsWaitAsyncPumpTests`). They exist on every target framework, so they are not in `WebApiEngineState`.
- **`WebApiFeatures.IndexedDb` gives tasks and microtasks separate queues** from the moment it is enabled, not from the first use
  of a database.

### Events

- **A target gets an event path only when it overrides `IsNode` or `HasEventPath`.** An override of `GetParent` alone does nothing,
  silently.
- **A listener that throws**: with a `DiagnosticsSink` the error is reported and the next listener runs. Without one it leaves
  the dispatch. Both are tested; do not make them equal.

### Console and `ValueInspector`

- **They run no script.** Read internal slots, never a property: a script can replace `name`, `source` or `byteLength`. Unwrap a
  proxy first (`ConsoleTests.NeverRunsScriptWhileInspecting`).
- **Put a new slot read into `ValueSlotReader`**, which both use.
- **Output is bounded.** A function is named, never printed in full.
- **The console writes Node's text, the inspector writes Chrome's.**
- **Every console method makes one `ConsoleRecord`.** A method that prints nothing, such as `groupEnd`, has no `Message` and does
  not reach a sink that takes only strings (`WebApiConsoleRecordTests`).

### Web Locks

- **One `LockManager` is one group of engines and one origin.** Do not copy it into a worker; the host decides that.
- **State changes only inside its gate, and no script runs there.** Mark a stolen lock inside the gate too, before its job runs.
- **A grant is a task on the owning engine.** An engine that nobody pumps keeps its locks.

### Diagnostics and `reportError`

- **Without a sink, a script error leaves the pump. With one, it is reported and the run goes on.** The sink is read when the
  engine is built.
- **Report only what `ThrowCompletion.Is` accepts.** A limit is not a throw of the script, so it still ends the run
  (`WebApiDiagnosticsTests`).
- **`scheduler.postTask` rejects its promise and does not report to the sink.** Its specification says so.

### When a sequence conversion closes its iterator

**An element that fails to convert closes the iterator, and so does a refusal in the middle of the iteration, as for keyframes.
Nothing else does.** An algorithm that refuses the converted sequence does not close it, and neither does a `next` that throws.
Read the sequence with `IteratorRecord.ConvertAll`, or with `ForEach` when you keep no list, and do not write the loop yourself.
`WebIdlSequenceCloseMatrix` lists every site.

This is our decision, not the text of WebIDL. [whatwg/webidl#1662](https://github.com/whatwg/webidl/pull/1662) proposes it. If
that is rejected, change every site in one pull request, `Jint.Browser`'s too.
