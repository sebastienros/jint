# Agent instructions: the engine assembly

Governs everything under `Jint/`. The folders below have their own files for their areas.

### What an embedder relies on

- **A public or protected member is a contract, and so is what it does.** A change that people who come from 4.x notice needs
  [a file in `docs/_data/changes/`](../docs/README.md#record-a-change-for-the-upgrade-guide) in the same pull request, even when
  everything still compiles. What counts is in
  [`Jint.Tests.PublicInterface/AGENTS.md`](../Jint.Tests.PublicInterface/AGENTS.md#what-counts-as-a-public-contract).
- **`process` in `Jint.NodeCompat` shows only what the host allowed.** What it does not support is absent, so that a script can test
  for it. Do not add a function that throws.
- **A new place where the debugger can stop is added to `StepLocationCollector` too.** `StepLocationTests` compares the two.

### Options

- **Every setting is a property.** Add an extension method on `Options` only for what an assignment cannot do. Its verb says what it
  does:

  | Verb | Use it to |
  | --- | --- |
  | `Use` | install a subsystem |
  | `Add`, `Remove` | change a list |
  | `Allow` | grant script a capability |
  | `Limit` | set a budget |
  | `Observe` | watch state of the host |
  | `Set` | replace a service |
  | `For` | apply a profile |
  | `Expose` | show script more |
  | `Catch` | route CLR exceptions into script |
  | `Configure` | run a callback on the engine being built |
  | `Validate`, `Ensure` | check, and change nothing |

- **A new option group** is created through `Options.Group` (a web API group: `Materialize`), has a `Clone()` that
  `CreateEngineOptions` calls, implements `IOptionsGroup` and joins both lists in `Options.ReadOnly.cs`. Its setters call
  `ThrowIfReadOnly()`, and its lists are `OptionsList<T>`. Engines share one `Options`, also while they are being built, and an
  engine freezes the options it has read.
- **While an engine is built, read a group through `Options.Configured…`.** The public property creates a group that the host
  never touched, and every engine with options of its own pays for it.
- **Reading an option does not write to it.** A setting that computes its value on the first read computes it in `SetReadOnly` too.
- **Read an option into a field of the engine only after `Options.Apply`.** That call runs the host's `Configure` callbacks, and a
  value read earlier misses what they set. The comments in the `Engine` constructor name the one group that is read twice.
- **Code that every engine runs does not name a subsystem that a host has to ask for.** The trimmer cannot evaluate
  `if (options.Enabled)`, so one direct call behind it keeps the whole subsystem, and what it uses of .NET, in every trimmed or
  Native AOT application: the web APIs cost 7 MB that way. Let the setter or `Use` method that turns it on store a delegate, and call
  that, as `Options.WebApiOptions.Registration` does. Add the type that is the way in to `OptInTypes` in
  `Jint.TrimmedExample/Program.cs`, which fails when the type is kept.

### Async entries, snapshots and jobs

- **An `*Async` entry throws only for wrong use:** a bad argument, or an engine that is busy or retired. Every other failure goes
  through the task. So check the arguments and reserve the engine first, then call `RunOnReservationAsync`.
  `HostAsyncFailureChannelTests` covers the entries that exist. `WaitForScheduledWorkAsync` waits while a host callback has the engine.
- **Work that can outlive the call takes `Engine.CaptureCancellation()` once, when it starts.** The token of the entry is gone when
  the entry ends.
- **`RestoreGlobalSnapshot` raises version counters and does not put one back.** With an old number, an old cache entry would count as
  valid again.
- **A new way to enqueue a job stamps the event loop's generation from when the work was registered**, not from when it finished.
  Otherwise work from before a restore writes into the restored engine.
- **"Is the engine busy" has three parts:** `_hostEntryDepth`, the execution contexts, and `_pendingAsyncOperations`. Only the last
  one sees an `EvaluateAsync` that waits.
- **A global that is installed after construction goes through `SetProperty`**, which raises the version that identifier caches check.

### Code patterns

- **Same logic, one helper.** When two places have to do the same thing, both call one shared method. Do not copy it.
- **No nested conditional expressions.** Use `if` or a `switch` expression instead of a `?:` inside a `?:`.
- **In code that script runs through, raise errors with the `Throw.*` helpers** (`Jint/Runtime/Throw.cs`). They keep the throw out of
  the method that is inlined.
- **Keep a small helper type in the file of the type it serves**, until it has several users or is public.
- **Guard an index that may be negative with `(uint) i < (uint) array.Length`.** One comparison covers both ends.
- **Default to `private` or `internal`.** Public API stays for years, and an internal member can be opened later.
- **Every public declaration has an XML `<summary>`.** Read [`docs/xml-doc-style.md`](../docs/xml-doc-style.md) before you write one.
- **Cite the section of the specification that the code implements**, with its URL, in a `<summary>` or a comment:

  | Subject | URL |
  | --- | --- |
  | merged language features | `https://tc39.es/ecma262/#sec-...` |
  | internationalization | `https://tc39.es/ecma402/#sec-...` |
  | a proposal | `https://tc39.es/proposal-<name>/#sec-...` |

  When a proposal is merged, its anchors get new names: change the citations. `SpecCitationTests` fails for an anchor that is not in
  `Jint.Tests/SpecAnchors.txt`. A run with `JINT_SPEC_ANCHORS=update` looks it up in the live document and adds it.

### Performance checklist

For a path that most scripts run:

- **Allocate nothing per operation.** Use a span, the stack, or a pool from `Jint.Pooling`.
- **Test a type with its `InternalTypes` flag** instead of a cast, and take a common property name from `KnownKeys`.
- **Mark only small leaf helpers `AggressiveInlining`.** More of it pushes other calls out of line in the caller. An exception filter
  that you add to a hot method can do the same ([#4317](https://github.com/sebastienros/jint/pull/4317)).
- **Copy a field to a local before a hot loop**, because the JIT reads the field again after each call.
- **Mark a class `sealed` unless something derives from it.**
- **Return several values as a `readonly record struct`**, not as a tuple, and pass it with `in`.
- **Measure** as [`Jint.Benchmark/AGENTS.md`](../Jint.Benchmark/AGENTS.md) says.
