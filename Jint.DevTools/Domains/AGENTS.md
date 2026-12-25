# Agent instructions: the protocol domains

Governs `Domains/`: commands, events and handles. The thread rule, the manifest and what is absent on purpose are in
[`Jint.DevTools/AGENTS.md`](../AGENTS.md).

### Handles

A client gets an `objectId`, and `RemoteObjectTable` keeps the value for it.

- **Hold the value strongly, and mint a new identifier each time.** With a shared one, releasing a handle would break another
  that the client still holds.
- **Bill a handle to the group of its receiver.** `releaseObjectGroup` then frees the whole tree that the client opened.
- **Release a handle only for the attachment that asked for it.** Two clients both use the group `"console"`.
- **Detaching may run on a transport thread**, so it runs no engine code.

`RemoteObjectTests` and `TargetRuntimeTests` check this.

### Describing a value

- **Describing a value runs none of its code.** Read slots and descriptors, through `Jint.Diagnostics.ValueInspector`. Never
  call a getter or a proxy trap. A proxy lists no properties, and an accessor is reported as an accessor. A
  `RemoteObjectDescriber` keeps the same promise.
- **There are two exceptions.** `returnByValue` is `JSON.stringify`, so it runs `toJSON` and getters. The `stack` of an error
  may be an accessor, so it is read under `ResultLimits`.
- **The `description` of a function is its source text.** The front end reads the name from it. With a label such as `ƒ name()`
  it shows `undefined`.
- **A DOM node needs `subtype: "node"`.** Without it a client library makes a plain handle that cannot be clicked.
- **Send an internal property only when the engine holds it in a slot that it publishes.** The engine publishes neither the
  scopes of a closure nor the target of a proxy.

### Events

- **Send an event that no command asked for with `EmitDetached`.** It queues, so it cannot block the engine or throw into the
  host.
- **`RuntimeReplaced` tells a domain about a new engine.** `Debugger` keeps the client's breakpoints and settings and binds
  them again. `Profiler` throws its recording away.
- **One console sink serves one engine.** It passes every record to the host's own sink first.
- **The console journal belongs to the runtime** and goes with the engine. It is bounded, because its entries hold values.
- **A rejection is reported at the microtask checkpoint, as in V8.** One that is handled before is never reported. One that is
  handled later is revoked (`ExceptionSessionTests`).

### Scripts and breakpoints

- **Find a script by its `Program`, with `ScriptRegistry.For`.** Every script without a source name is `<anonymous>`, so a name
  can match the wrong one.
- **`ScriptRegistry.At` is only for a stack that is text**: a console frame, or the `stack` of an error. It has no program.
- **`ScriptUrl` turns a file path into a `file://` URL, and only here.** The engine keeps the name that the host gave. Compare
  with `ScriptUrl.Same`, because a client may send either form.
- **The engine keeps one breakpoint for each position.** Of two protocol breakpoints on one position, the last one stays.

### Pausing and evaluating

- **Do not filter pauses in the domain.** Every returned `StepMode` except `Unchanged` cancels a step that the client had
  started. Each state of `setPauseOnExceptions` has its own engine mode.
- **Set the exception mode back to `None` on disable and detach.** The host's engine would otherwise stop on every throw, with
  nobody to answer.
- **A `callFrameId` is valid for one pause.** Answer an old one with `Invalid call frame id`, not with the frame that now has
  that index.
- **Two differences from Chrome come from the engine.** A throw that leaves an async function counts as uncaught.
  `Promise.reject` does not pause, because nothing was thrown.

### Profiles and coverage

- **A recording uses the sampler.** When the host already samples, it uses the exact profiler, because an engine has one
  sampling session.
- **Coverage lists functions that never ran, with `count: 0`.** The engine reports only what ran; the rest comes from the
  syntax tree.
- **Taking coverage resets the engine's counters**, so the host loses its numbers. For that reason `UseDevTools` leaves coverage
  off.
- **Refuse an engine that was built without profiling or coverage, and name the option.** An empty report would say that nothing
  ran.

### A new command

Remove its row from `HandshakeReplayTests.Absent` when you implement it. The test names a row that is no longer true. A row
marked `page` stays: `Jint.Browser` answers that command, and an engine target does not.
