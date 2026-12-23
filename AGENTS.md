# Agent Instructions for Jint

Jint is a JavaScript interpreter for .NET. It parses JavaScript using the Acornima library (AST), then interprets it directly — no bytecode generation or DLR usage. The pipeline is `Acornima parser → AST → interpreter → runtime → interop`, each AST node wrapped once in a `Jint*` interpreter class that `Engine` walks; the three stages, those wrapper classes and what they return — `Completion` for a statement, `JsValue` or `Reference` for an expression — are in [`Jint/Runtime/Interpreter/AGENTS.md`](Jint/Runtime/Interpreter/AGENTS.md#the-execution-pipeline).

This is the canonical instruction file for every agent working on this repository; `CLAUDE.md` imports it. Target and compare work against the **`main`** branch, which is also the PR target.

## How these instructions are laid out

This file is the entry point and is kept small: it holds what every agent needs before its first edit,
whatever that edit turns out to be. Everything else lives in an `AGENTS.md` beside the code it governs.
**Read the file on the row matching what you are about to do, before you touch that code**, unless your tool has
already loaded it: some do when they open a file beside it.

| If you are about to… | Read first | What is in it, and what a violation costs |
| --- | --- | --- |
| change a signature or observable behaviour under `Jint/`, or anything outliving one evaluation — `Prepared<T>`, `Options`, a snapshot, the event loop, an `*Async` entry | [`Jint/AGENTS.md`](Jint/AGENTS.md) | The key runtime types, the namespace map, the engine-source conventions (type co-location, the unsigned-cast bounds check, the code patterns, visibility), and where the frozen-contract table lives. Cost: a silent breaking change for embedders, or one engine's state leaking into another through a shared `Prepared<Script>`. |
| implement or change an ECMAScript built-in, intrinsic, coercion rule or new syntax | [`Jint/Native/AGENTS.md`](Jint/Native/AGENTS.md) | Which spec document is authoritative, and that test262 beats prose. Cost: implementing a dated snapshot or a compatibility table instead of the living spec — or un-gating a web API that must stay opt-in. |
| touch `ObjectInstance`, a property descriptor, a property-access lane, or anything a host subclasses | [`Jint/Native/Object/AGENTS.md`](Jint/Native/Object/AGENTS.md), and [`Jint/Runtime/Descriptors/AGENTS.md`](Jint/Runtime/Descriptors/AGENTS.md) for the descriptor itself | The subclassing cliff, `PropertyAccessSemantics`, host-contract verification, `ArrayLikeObject` and the host-object shapes one pointer on, who may reach a new fast lane. Cost: sorting every embedder into a slow path they cannot see or escape. |
| touch CLR interop — wrappers, converters, reference resolvers, dictionary-backed reads, a host `ProxyHandler`, a CLR exception crossing into script, `[JsAccessible]`, a trimming or AOT annotation | [`Jint/Runtime/Interop/AGENTS.md`](Jint/Runtime/Interop/AGENTS.md), plus [`Jint.AotExample/AGENTS.md`](Jint.AotExample/AGENTS.md) for the native leg | Which host registrations silently disable a compiled lane engine-wide, the immutable-crossing promise, why a generated accessor is a compile-time copy of the run-time compiled one, and which generic instantiations degrade rather than throw. Cost: an engine-wide deoptimisation nobody can see, stale reads, or an `IsAotCompatible` claim nothing runs. |
| change either Roslyn source generator, or an attribute one of them reads | [`Jint.SourceGenerators/AGENTS.md`](Jint.SourceGenerators/AGENTS.md) | Why there are two analyzer assemblies and only one may ever be packed, the consumer-facing Roslyn pin a bump breaks silently, the value-equality the incremental model rests on, and why accepting a snapshot is the only review the emitted C# gets. Cost: a package whose first build error is in code the consumer never wrote. |
| add or change a statement/expression handler, a fast path in one, coverage, or anything published onto the AST or a `Prepared<T>` | [`Jint/Runtime/Interpreter/AGENTS.md`](Jint/Runtime/Interpreter/AGENTS.md) | Engine-affine vs shareable state and the AST `UserData` invariant, why coverage counters cannot live on a handler node, and what a warmed call site retains. Cost: a fast path that silently stops being counted, or an engine pinning a host object for its lifetime. |
| touch module loading, linking, evaluation, or a module's location | [`Jint/Runtime/Modules/AGENTS.md`](Jint/Runtime/Modules/AGENTS.md) | The load phase, which failures become rejections and which must stay fatal, the three host entry points and which one deadlocks, `ModuleFactory.LocationOf`. Cost: a widened `catch` turns a constraint into a rejection that bounds nothing. |
| touch anything bounding execution — statements, time, memory, recursion, cancellation | [`Jint/Constraints/AGENTS.md`](Jint/Constraints/AGENTS.md) | How limits and CLR access are configured, what disarms the tight-loop lane, what a fan-out brackets, why the cancellation cadence is engine state, how `MaxRecursionDepth` counts, saturated sentinels. Cost: a limit that no longer limits. |
| write a call site needing an API `net472` / `netstandard2.0` / `netstandard2.1` lacks | [`Jint/Extensions/AGENTS.md`](Jint/Extensions/AGENTS.md) | The polyfill-downwards discipline and the ways a polyfill stops being one. Cost: `#if` scattered through spec algorithms, or a downlevel `OrderBy` that spins forever on a comparer JavaScript may legally supply. |
| touch anything under `Jint/WebApi/` or `Options.WebApi` | [`Jint/WebApi/AGENTS.md`](Jint/WebApi/AGENTS.md) | The four subtree conventions, the whole-file `net8.0` gate, WebIDL's property attributes (enumerable — the opposite of ECMAScript's rule), timer ordering, the diagnostics sink. Cost: a member shipped with the wrong attributes, or a build that breaks only on `net472`. |
| touch `fetch`, a cookie jar, a redirect hop, or `FetchObserver` | [`Jint/WebApi/Fetch/AGENTS.md`](Jint/WebApi/Fetch/AGENTS.md) | The five settings that make `fetch` a browsing position, per-hop recomputation, the engine-free observer. Cost: a `JsValue` on the transport thread. |
| write or change a test in the main suite, or read a failure from one of the tests that police this repository | [`Jint.Tests/AGENTS.md`](Jint.Tests/AGENTS.md) | The two assembly attributes seven test assemblies share, the rule that a wall-clock number is either the assertion or a wedge ceiling and never both, the helpers that replace xUnit's vocabulary, and the guardian tests no edit to what they check will satisfy. Cost: fixtures that silently share one engine, or a regression hidden by widening a timeout. |
| touch the vendored web-platform-tests corpus, its shim or its driver | [`Jint.Tests/Wpt/AGENTS.md`](Jint.Tests/Wpt/AGENTS.md) | The exclusion table is the artefact — an entry must match a failing test and no passing one — and a non-zero `NeedsTriage` count means the corpus found a defect somebody still owes the engine a fix for. Cost: five thousand green cases that mean nothing. |
| run a wpt suite in a real page — the browser lane, its overlay, its wrappers | [`Jint.Tests.Browser/Wpt/AGENTS.md`](Jint.Tests.Browser/Wpt/AGENTS.md) | One corpus and one pin shared with the lane above, upstream's real harness, the results overlay, the browser-only categories, the census ceiling. Cost: a document that reports nothing counted as a document that passed. |
| bump the pinned test262 SHA or triage a conformance failure | [`Jint.Tests.Test262/AGENTS.md`](Jint.Tests.Test262/AGENTS.md) | A bump is a code change, not a pin change; and the exclusion banners, one of which is deliberately not debt. Cost: an upstream normative change landing unread. |
| write a test proving a third party can reach an API, or read a run that died rather than failed | [`Jint.Tests.PublicInterface/AGENTS.md`](Jint.Tests.PublicInterface/AGENTS.md) | It has no `InternalsVisibleTo` grant, which is the whole reason a test there means anything; the table of what counts as a frozen public contract; and what a `TestPipelineException` naming no test actually means. |
| touch `Jint.DevTools/` — the server, the transport, the protocol pin, the manifest | [`Jint.DevTools/AGENTS.md`](Jint.DevTools/AGENTS.md) | Which thread may touch the engine, the protocol pin and regeneration, the manifest rule. Cost: a command run on the socket thread. |
| touch a session, a target, the mailbox, or the pause-time message loop | [`Jint.DevTools/Session/AGENTS.md`](Jint.DevTools/Session/AGENTS.md) | How a command crosses to the engine, why a target outlives its engine, what a swap tells each domain, the pause loop. Cost: a domain answering about a document that was replaced. |
| implement or change a `Jint.DevTools` domain — a command, an event, a handle | [`Jint.DevTools/Domains/AGENTS.md`](Jint.DevTools/Domains/AGENTS.md) | What a client is promised about a value it cannot see, and what may never run script. Cost: a preview that runs a getter. |
| touch `Jint.HtmlParser/`, parser corpora, generated lookups or its package contracts | [`Jint.HtmlParser/AGENTS.md`](Jint.HtmlParser/AGENTS.md) | Native ownership, inert parsing, defaults and cooperative limits, immutable-read threading, experimental version policy and verification recipes. Cost: Browser work during native parsing, torn reads, or an unverified stable package. |
| touch the DOM bindings or their generator | [`Jint.Browser/Dom/AGENTS.md`](Jint.Browser/Dom/AGENTS.md) | The explicit binding contract, native adapters, conversion rules, wrapper identity and shape discipline. Cost: a hand-edited `.g.cs`, a stale contract, or an adoption that changes a node's creation brand. |
| touch anything else under `Jint.Browser/` — the package's principle, an observer, accessibility or extraction, a page budget, what is public | [`Jint.Browser/AGENTS.md`](Jint.Browser/AGENTS.md) | Native parser versus browser ownership, parsing-performance hooks, the LightPanda parity target, generated versus hand-written, observer delivery and public seams. Cost: per-node Browser overhead during parsing, a second DOM store, or a seam published prematurely. |
| dispatch an event a page can hear, or touch activation, focus, the keyboard or the editor under `Jint.Browser/Events/` | [`Jint.Browser/Events/AGENTS.md`](Jint.Browser/Events/AGENTS.md) | Which algorithm point raises which event, what activation without a layout can be, why the handler content attributes need no notification, and the editor's string and two offsets. Cost: a second event bus, or an event nothing can hear. |
| touch a page target or a page-level domain under `Jint.Browser/DevTools/` | [`Jint.Browser/DevTools/AGENTS.md`](Jint.Browser/DevTools/AGENTS.md) | A domain reads the target's current runtime per command; the request log the protocol shares with `Page.Requests`. Cost: answering about a replaced document. |
| touch the accessibility tree or the text/markdown extractors under `Jint.Browser/Accessibility/` or `Extraction/` | [`Jint.Browser/Accessibility/AGENTS.md`](Jint.Browser/Accessibility/AGENTS.md) | html-aam roles and names without layout, what `hidden` means, what a snapshot promises. Cost: a role computed from a box that does not exist. |
| touch a page — its loop, a navigation, a form, history, storage, a worker, a budget, a box | [`Jint.Browser/Runtime/AGENTS.md`](Jint.Browser/Runtime/AGENTS.md) | The one thread that owns a page's engine and its DOM, why a navigation is a fetch off the loop and a new engine on it, what a turn is, the flat box model. Cost: a second thread in the DOM. |
| touch the parser driver — how a document, script, module or style sheet loads — or a child frame's window | [`Jint.Browser/Runtime/Parsing/AGENTS.md`](Jint.Browser/Runtime/Parsing/AGENTS.md) | Cooperative native parsing on the page loop, resource pumping, frame realms and scheduling divergences. Cost: script in a native mutation callback, or unrelated tasks inside a parser yield. |
| touch the `jint-browser` command line, or its tests | [`Jint.Browser.Tool/AGENTS.md`](Jint.Browser.Tool/AGENTS.md) | Why it may never take an `InternalsVisibleTo` grant, the seams that pressure promoted, the exit-code contract, how a tool package is packed. Cost: a seam reached around instead of published. |
| touch the Model Context Protocol server — a tool, its description, a result | [`Jint.Browser.Mcp/AGENTS.md`](Jint.Browser.Mcp/AGENTS.md) | Why a description is the product, why every tool answers rather than throws, and why stdio is the only transport. Cost: a failure an agent is told nothing about. |
| write, run, or quote a benchmark number | [`Jint.Benchmark/AGENTS.md`](Jint.Benchmark/AGENTS.md) | The measurement environment and its three modes, the paired comparison, one engine per row. Cost: a `--job short` number in a PR, or a row that depends on its siblings. |

## Build & Test

```powershell
# Build (solution, or a single project)
dotnet build -c Release
dotnet build -c Release Jint/Jint.csproj

# Run all tests
dotnet test -c Release

# A specific project (no --timeout: MTP's --timeout bounds the WHOLE run, not one test, and a full
# Jint.Tests run takes minutes per framework - a 30 s cap ends it early while still printing "Passed!")
dotnet test --project Jint.Tests\Jint.Tests.csproj -c Release
# A class or a single test, where a whole-run cap is a sane wedge ceiling
dotnet test --project Jint.Tests\Jint.Tests.csproj -c Release --filter "FullyQualifiedName~Jint.Tests.Runtime.EngineTests" --timeout 30s
dotnet test --project Jint.Tests\Jint.Tests.csproj -c Release --filter "FullyQualifiedName~Jint.Tests.Runtime.EngineTests.CanAccessCLR" --timeout 30s

# Test262 conformance suite
dotnet test -c Release --project Jint.Tests.Test262\Jint.Tests.Test262.csproj
```

Always build and test in **Release** — it is the faster feedback loop and the configuration performance claims are about. Never pass `--no-build`; always work against freshly compiled code. `TreatWarningsAsErrors` is on, so every warning must be fixed. Packages are managed centrally through `Directory.Packages.props`.

`global.json` selects Microsoft Testing Platform v2 for all NUnit test projects.
Use `--project` for a project path and pass runner options directly, without VSTest's
`--` separator. Local runner, filtering and parallelism details are in
[`Jint.Tests/AGENTS.md`](Jint.Tests/AGENTS.md#local-microsoft-testing-platform-runs).

For a quick manual run before a test exists there is `Jint.Repl`, and **always pass `-t`** so a runaway script
cannot hang the session; anything worth keeping becomes a test — in one of eight projects, and the one a
change needs is often not the one it edits: a conformance failure is never "fixed" in `Jint.Tests.Test262`,
and a test only proves a third party can reach an API in `Jint.Tests.PublicInterface`. What each project holds
and the `Jint.Repl` invocations are in
[`Jint.Tests/AGENTS.md`](Jint.Tests/AGENTS.md#the-eight-test-projects-and-which-one-a-test-belongs-in).

### What to run for a change

While you work, run the fixtures of what you change. When the change is finished, run what its rows name, once.
The pull request then runs every test project on Linux, Windows and macOS, so a suite no row names is left to CI,
and a run that passed needs no repeat.

| The change touches | Run before the pull request |
| --- | --- |
| anything under `Jint/` | `Jint.Tests` and `Jint.Tests.PublicInterface` |
| what the language defines: a built-in, a coercion, a statement or expression handler, the parser package | `Jint.Tests.Test262` as well |
| `ObjectInstance`, or a hook a host overrides | the first row a second time with `JINT_HOST_CONTRACT_VERIFICATION=1`, the configuration an embedder is told to use |
| `Jint.Browser` (its tool and MCP server included), `Jint.DevTools`, `Jint.HtmlParser` or a source generator | that package's own test project, and `Jint.Tests.Browser` for a parser or protocol change the browser uses |
| a reflection lane, or a trimming or AOT annotation | the native leg in [`Jint.AotExample/AGENTS.md`](Jint.AotExample/AGENTS.md), which no pull request runs |
| code that sits behind a target-framework condition | a build of the whole solution |
| a path most scripts run, or anything claimed to be faster | the paired comparison in [`Jint.Benchmark/AGENTS.md`](Jint.Benchmark/AGENTS.md); no other change needs a benchmark |
| only instruction files or documentation | `AgentInstructionFileTests`, `MigrationGuideTests` for the migration guide, and the checks in [`docs/README.md`](docs/README.md#validate-documentation-changes) for a page of the site |

Go further, and repeat runs, where one green run proves little: a race, state shared between engines or threads,
an execution constraint, suspension and resume, a failure that comes and goes.

## Third-party integration surface

Jint is not only an engine to work on, it is an engine that gets **embedded**. Integrators host it in-process, project host-supplied objects into script, and bound execution. A significant part of the public API exists only to serve them, and for everything in this section **changing observable behaviour is breaking even when the signature is untouched**. Assume an embedder depends on it before simplifying or "optimising" it.

Its rules are split across the files in the index above, and every one of them is in one of those. Four stay here, because they are the ones an agent breaks *before* it knows which file to open — each looks like an ordinary internal refactor right up to the moment an embedder's bounded execution stops being bounded.

### Gotchas

Each of these cost a real integrator or a real bug.

- **Constraints bound one entry into the engine, never a host-driven sequence of them.** Every public entry that runs script — `Execute`, `Evaluate`, `Invoke`, `Engine.Call`, the `JsValue.Call` extension helpers — funnels through `Engine.ExecuteWithConstraints` (`Jint/Engine.cs`), which calls `ResetConstraints()` before the callback and again in its `finally` for any entry that is not nested. So `foreach (var row in rows) predicate.Call(row);` — the single most common embedding shape — hands every element a fresh statement budget, a fresh allocation budget and, worst, a **freshly armed timeout deadline**. Measured: `LimitStatements(100)` does not stop 1000 host `Call`s, `LimitExecutionTime(200ms)` does not fire across 3 s of continuous host-driven execution, and `LimitMemory` never sees more than one call's allocations — while the identical work inside one `Execute` throws in every case. What no embedder expects is that a single function call is a **run**. `Engine.Constraints.Check()` from the host loop does not close the gap either. **What an embedder must do instead — the host-side bound, the in-script loop, and the two in-box constraints that survive the per-entry reset — is [`Jint/Constraints/AGENTS.md`](Jint/Constraints/AGENTS.md#bounding-a-host-driven-sequence), which is also the file to read before changing any of it.**
- **`DefineOwnPropertyUnchecked` / `DefineOwnDataPropertyUnchecked` always create an *own* property.** They shadow anything of that name on the prototype chain, invoke no inherited setter, and run no `[[DefineOwnProperty]]` validation (so they can never raise `TypeError`) — and storing a raw descriptor under a string key deoptimizes an ordinary hidden-shape receiver, forfeiting its shape inline cache. When to reach for them, and the three cases a shared built-in shape can keep, are in [`Jint/Native/Object/AGENTS.md`](Jint/Native/Object/AGENTS.md#the-unchecked-defines-when-to-reach-for-them).
- **The enumeration hook is `GetOwnPropertyKeys`, and it is the only one.** `GetOwnProperties` was a second `virtual` whose name read like the hook, and a real integrator overrode only that and shipped an object whose keys were invisible to every script-visible enumeration; since [#3461](https://github.com/sebastienros/jint/pull/3461) it is derived from `GetOwnPropertyKeys` + `GetOwnProperty` and non-virtual, so a host declares its keys once. Which consumers read it, and what a host overrides instead, are in [`Jint/Native/Object/AGENTS.md`](Jint/Native/Object/AGENTS.md#the-enumeration-hook-what-a-host-overrides-instead).
- **Sharing a `JsValue` across engines is unsupported**, and nothing validates or guards it. An `ObjectInstance` holds a hard reference to its creating engine and realm. Where that *is* written down, and what a fix owes, are in [`Jint/AGENTS.md`](Jint/AGENTS.md#gotchas).

The rest are in the files indexed above. **Do not add a new gotcha here.** Add it to the file for the area it governs; if none fits, say so in the pull request rather than growing this one.

## Conventions

Keep the diff to what was asked. Other work worth doing, a defect you noticed on the way included, goes in a
list at the end of your report or pull request.

A review comment, from a person or from an agent, is a claim to check against the code, the specification or a
test. Fix what holds, and answer what does not with the reason.

Global usings for Acornima and `Acornima.Ast` are defined in `Directory.Build.props`. Nullable reference types are enabled across the codebase, unsafe code is allowed for performance-critical paths, and the latest analyzers run with `EnforceCodeStyleInBuild`.

### Performance is critical, and the conventions live beside the engine

Performance is a first-class concern; every change must consider its impact. The checklist that answers it
— inlining on hot paths, `readonly struct`, `Span<T>` and stack allocation, the `Jint.Pooling` pools,
`sealed`, `internal`, caching `Prepared<Script>` — sits with the rest of the code patterns (lazy
initialization, the `Throw.*` helpers, XML docs, type flags, spec references), the data-structure rule and
the internal-first visibility ladder in [`Jint/AGENTS.md`](Jint/AGENTS.md#code-patterns). Two of those bind
before that file is open: cite the spec section a change implements, and default every new member to the
narrowest visibility that compiles.

## The size budget, and which agents load what

Keep this file under **24 KiB** and every co-located file under **32 KiB**: above that, some agents silently
receive only the start of a file, so `AgentInstructionFileTests` fails. Anything an agent must obey *before* it
knows which area it is in has to stay in this file, because some tools reach a co-located file only through the
index above. Before you change an instruction file, read
[`docs/agent-instruction-files.md`](docs/agent-instruction-files.md): which agent loads which file, where the
caps come from, and what to cut when a file has to shrink.
