# Agent instructions: the Chrome DevTools Protocol server

Governs `Jint.DevTools/`, `Jint.Tests.DevTools/` and `tools/devtools-protocol/`.

`Jint.DevTools` lets a DevTools client attach to any host's engine. It knows nothing about pages: those domains are in
`Jint.Browser`. Two more files belong to this one:

- [`Session/AGENTS.md`](Session/AGENTS.md): how a command reaches the engine, targets, and the pause loop. It also governs
  `Transport/` and the target files in this folder.
- [`Domains/AGENTS.md`](Domains/AGENTS.md): what a command, an event or a handle promises a client.

### The thread rule

**A `JsValue` never leaves the engine thread. A transport thread only moves strings.** The engine is not thread-safe, and no
test finds a break of this rule.

- **A domain method runs on the engine thread.** `DevToolsTarget.RunsOffThread` names the exceptions. Name a method there
  only if it reads no engine state, no `JsValue` and no DOM node.
- **Serialize on the engine thread**, because the values are there.
- **Do not store a `CommandContext`.** It is valid for its own command. A command that reserved memory for its reply gives the
  lease to `CommandContext.HoldUntilReplyWritten`, which releases it when the reply is sent (`TrackedSendTests`).

### Generated code and the manifest

- **Never edit a `.g.cs`.** A new command is an entry in `tools/devtools-protocol/manifest.json`, a regeneration and an
  override. `ProtocolManifestTests` and `GeneratedProtocolIsCurrentTests` fail when one of the three is missing.
- **A new protocol version is a code change.** Read the diff of `Protocol/Generated/` and fix what it broke in the same pull
  request.
- The command to regenerate, the format of the manifest and the reasons are in
  [`tools/devtools-protocol/README.md`](../tools/devtools-protocol/README.md).

### Replies

- **Every message gets exactly one reply**, also when a domain throws. A client that waits for a missing reply hangs.
- **The error codes and the text `'<Domain.method>' wasn't found` are Chrome's.** Clients compare them, so do not reword them
  (`InProcessProtocolTests`).
- **A command that is not in the manifest answers `-32601`**, before its parameters are read. Never answer success for
  something that did not happen.
- **Cite the protocol** as `https://chromedevtools.github.io/devtools-protocol/tot/<Domain>/#method-<name>`, or `#event-`,
  `#type-`. `ProtocolCitationTests` checks it against the copy in this repository.

### Visibility, and what is public

- **Public is only what a host needs to start the server.** The baseline in `Jint.Tests.DevTools/Verify/` shows it.
- **A domain uses only the public API of the engine.** When it needs more, make that public in `Jint`, with documentation.
  The one exception is `Engine.TryPrepareScriptVariant`, an optimization; the reason is in `Jint/AssemblyInfoExtras.cs`.
- **Do not put `[Experimental]` on the entry points.** Every host would have to suppress it. `JINTDT001` is for a member that
  publishes a type of the protocol.
- **No `#if` for a target framework** (`PublicApiTest.NoSourceFileIsGatedByTargetFramework`).

### What is absent on purpose

Do not add one of these without a decision. The commands answer `-32601` unless the table says otherwise
(`RuntimeSessionTests.TheCommandsThisPackageCannotAnswerAreMethodNotFound`).

| Absent | Why |
| --- | --- |
| `Runtime.terminateExecution` | Ending a script is the host's decision, through `Options.Constraints`. |
| `Runtime.queryObjects`, `HeapProfiler` | The heap is .NET's. |
| `Debugger.setScriptSource`, `restartFrame` | The interpreter is inside the tree that would be replaced. |
| `Debugger.setReturnValue` | `CallFrame.ReturnValue` is read-only. |
| `Debugger.getStackTrace` | It needs asynchronous call stacks, and the engine keeps none. |
| `Debugger.setBreakpointOnFunctionCall` | A breakpoint is a position; the engine has no hook for each call. |
| `throwOnSideEffect` | Refused with `-32000`: the engine cannot tell whether code has side effects. |
| A second debugger session | Refused with `-32000`: breakpoints and the step mode belong to the engine. |
| Asynchronous stacks, blackboxing | The commands answer success and do nothing, because clients send them while they connect. |
| `timeout`, `silent`, `replMode` and similar parameters | Ignored. Refusing them would fail an ordinary evaluation. |
| `console.profile` and its two events | The engine's console has no such method. Start in `Jint/WebApi/Console/`. |
| Source maps | The server sends `sourceMapURL`; the client reads the map. |
| The full `/json/protocol` | It lists only what this server answers. |
| HTTP beyond `/json` | `HttpRequestHead` is not an HTTP server: no bodies, no keep-alive. |

### The request gate

`Transport/RequestGate.cs` answers `403` when `Host` or `Origin` shows that a web page sent the request. This stops a page that
the user has open from reaching the port, directly or by DNS rebinding.

- **Accept a request without an `Origin`.** Protocol clients send none, and a browser always sends one with a WebSocket.
- **Put every new path behind the gate**, and add it to `RequestGateTests`. No second listener.
- **An endpoint that acts without an identifier answers only `PUT`.** An image or a form on another site can send `GET` and
  `POST` past the gate, but not `PUT`. `/json/new` is the example.

### Tests

- **Assert the text of the reply**, not objects: that is what a client reads. `Session/ProtocolSession.cs` helps.
- **Give every wait a limit.**
- **Use a socket test for the transport**: handshake, frames, order of closing, and reading while a command is open.
- **When the protocol surface changes**, also run [`tools/devtools-frontend-smoke`](../tools/devtools-frontend-smoke/README.md).
  It needs a browser and the network, so CI does not run it. [`docs/manual-checklist.md`](docs/manual-checklist.md) has the
  steps it cannot do.
- **Serialize only through the generated `System.Text.Json` context.** The native build in `Jint.AotExample` uses this package.
