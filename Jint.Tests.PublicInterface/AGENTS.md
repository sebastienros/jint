# Agent instructions: the public surface

Governs the public API, behaviour that an embedder can see, and runs that end without naming a failed test.

### Tests for embedders

**This project cannot see internals, so a test here proves that others can reach an API.** Do not give it access:
`InternalAccessTests` fails. Name the file after the capability, as in `Host*Tests.cs`, not after one customer. A
`protected internal` member is overridden as `protected override` from here.

### The public API baselines

`Verify/PublicApiTest_<framework>.verified.txt` is the public surface of Jint, one file for each target framework. Nothing else
finds an unintended change.

- **When the test fails, read the diff.** If the change is not intended, the diff is the fault.
- **If it is intended**, copy the `*.received.txt` over the `*.verified.txt`, and record the change for the upgrade guide.
- **Do not edit a baseline by hand.** Nothing would check the line.
- **They run on one target framework only**, `RunsPublicApiBaselines` in the project file. The reasons are there.
- `[Experimental]` shows only in the baselines of `net10.0` and `net11.0`. For the older frameworks the attribute is an internal
  copy. Do not make it public.

### Documentation of the public API

- **Every public declaration has a `<summary>`**, in the style of [`docs/xml-doc-style.md`](../docs/xml-doc-style.md).
- **`UndocumentedPublicApi.txt` only gets shorter.** `JINT_PUBLIC_API_DOCS=update` rewrites it; do not add a line by hand.
- A comment inside `#if NET8_0_OR_GREATER` is missing for the older frameworks, and a test finds it.

### When a run dies

- **A run is good only when its exit code is 0.** The summary of a run that died also says `Failed: 0`.
- `JINT_TEST_TRACE=1` prints one line when a test starts and one when it ends. The last start without an end is the test that
  was running.
- Exit code 134 is an abort, which a stack overflow causes. 139 is an access violation. 137 means that the system killed the
  process, usually for memory.
- **A test must not depend on the size of the runner's stack.** Use `DedicatedThread` to choose one.

### What counts as a public contract

**A change to any of these is [a file in `docs/_data/changes/`](../docs/README.md#record-a-change-for-the-upgrade-guide), in the
same pull request.** That includes a change that still compiles: another default, a narrower fast path, a shorter message. No
compiler finds those.

| Surface | What is promised | Where |
| --- | --- | --- |
| `Options.AddLazyGlobal`, `Engine.AddLazyGlobal` | The overload with `TState` lets a `static` factory work without a closure. | `Jint/Options.Extensions.cs`, `Jint/Engine.Globals.cs` |
| `Engine.HostDefined` | A value that the engine never reads. It belongs to the principal realm and does not change inside a `ShadowRealm`. | `Jint/Engine.Globals.cs`, `Jint/Runtime/Realm.cs` |
| `ReferencedGlobals`, `Prepared<T>.ReferencedGlobals`, `CollectReferencedGlobals` | Which globals a script reads. | `Jint/ReferencedGlobals.cs`, `Jint/PreparationOptions.cs` |
| `Engine.PrepareScript(Script, ...)`, `PrepareModule(Module, ...)` | Who owns the tree, which options are refused, limits and sharing. | `Jint/Engine.Ast.cs`, `HostAstPreparationTests` |
| `StaticAnalysis` of the preparation options | Without the analysis, the result can still be shared between engines. | `Jint/PreparationOptions.cs` |
| `GlobalSnapshot`, `CaptureGlobalSnapshot`, `RestoreGlobalSnapshot`, `WithRestoredGlobals` | What a restore brings back, and what it leaves. | `Jint/Engine.GlobalSnapshot.cs`, `GlobalSnapshotTests` |
| `Engine.Advanced.Retire`, `Engine.IsRetired` | The current script may finish. New entries and imports are refused. | `Jint/Engine.Advanced.cs`, `EngineRetirementTests` |
| `ResultLimits`, `ResultLimitExceededException`, `Engine.ConvertResult`, the `JsonSerializer` constructor that takes them, `JavaScriptException.GetJavaScriptErrorString` | How a result is bounded. | `Jint/ResultLimits.cs` |
| The `*Async` methods | Which failures the task carries, and which are thrown from the call. | `Jint/Engine.Async.cs`, `HostAsyncFailureChannelTests` |
| `Engine.Options` | The frozen options that the engine runs with. They may be a copy of what the host passed. | `Jint/Engine.cs`, `HostEngineConfigurationTests` |
| `Engine.Invoke(string)`, `InvokeAsync(string)` | The string names one property of the global object. It is never parsed as code. | `Jint/Engine.cs`, `HostCallableResolutionTests` |
| `Engine.Tasks.Post` | Any thread may call it. It only queues; the action runs on the thread that pumps. Do not add the check for host calls to it. | `Jint/Engine.Tasks.cs`, `HostPostedWorkTests` |
| `Engine.IsDisposed`, `Engine.Disposed`, `Dispose` | The event fires once, before anything is released. A handler that throws does not stop the release. A `Dispose` that is refused changes nothing, and can be repeated. | `Jint/Engine.cs`, `HostEngineDisposalTests` |
| `Options.Host.JobCallbacks`, `JobCallbackHooks` | When `Capture`, `Enter` and `Exit` are called. A new path for promise reactions must call them. | `Jint/Runtime/JobCallbackHooks.cs`, `HostJobCallbackTests` |

The table is not complete: every public or protected member is a contract, and so is what the area files promise to a host.

### What is not a contract

Such a member carries `[Experimental]`, so a host has to accept it in code. The baselines show which ones do.

- **`JINT0001` marks an answer about how the engine works inside.** It may change in any release, and a host must not build on
  it. To ask whether an object shares its layout, use `Engine.Advanced.HasSharedShape`, which is a contract.
- **`JINT0002` marks a preview.** Its purpose is settled, and its shape is not.
- **A new area gets its own identifier** in `Jint/JintDiagnosticIds.cs`.
- **`GetMemoryReport` changes nothing by reading, and adds no field to `Engine`.** A new number in it must keep both. Read
  storage and flags; do not call `Get`, `GetOwnProperty` or `descriptor.Value`.
