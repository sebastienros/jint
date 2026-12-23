# Agent instructions: benchmarks

> **Read this when:** You are writing, running, or quoting a benchmark number.
>
> This is one of the co-located instruction files indexed from the repository-root
> [`AGENTS.md`](../AGENTS.md). Read that first — it carries the build and test commands, the branch to
> target, and the conventions that apply to every file in the repository. Nothing below is
> repeated there.

## Benchmarks

Benchmarks use [BenchmarkDotNet](https://benchmarkdotnet.org/) and live in `Jint.Benchmark/`.

```bash
# List, then run a class, a method, or a wildcard match
dotnet run -c Release -f net10.0 --project Jint.Benchmark\Jint.Benchmark.csproj -- --list flat
dotnet run -c Release -f net10.0 --project Jint.Benchmark\Jint.Benchmark.csproj -- --filter "Jint.Benchmark.EngineConstructionBenchmark"
dotnet run -c Release -f net10.0 --project Jint.Benchmark\Jint.Benchmark.csproj -- --filter "*EngineConstructionBenchmark.BuildEngine"
dotnet run -c Release -f net10.0 --project Jint.Benchmark\Jint.Benchmark.csproj -- --filter "*Array*"
```

Running everything is slow — filter unless you need the full set.

> **Do not report or compare numbers from `--job short`.** It reduces warmup and iteration counts to ~3, so its run-to-run variance (~10%) exceeds most of the wins we measure. It is a smoke-test that a benchmark *runs*; use the default job for any figure that reaches a README, PR, or commit message.
>
> A job named on the command line **replaces** this project's configured job rather than joining it. That is a deliberate behaviour of `JintBenchmarkConfig.Create(args)` and not BenchmarkDotNet's own: BDN merges `--job short` into the config it is handed, so before the replacement a "smoke test" ran the row **twice** — once short and once in full — and cost more than the measurement it was standing in for. The replacement also drops the affinity, GC and power-plan settings the configured job carries, which is why the run announces that nothing is pinned and no number from it may be quoted.

The cross-engine comparison (`EngineComparisonBenchmark`) has its own notes and published results in [`Jint.Benchmark/README.md`](README.md). Run it from the `Jint.Benchmark` directory so the `Scripts/*.js` files resolve: `dotnet run -c Release -f net10.0 -- --allCategories EngineComparison`.

### The measurement environment

Every benchmark runs under `JintBenchmarkConfig` (`Jint.Benchmark/JintBenchmarkConfig.cs`), applied globally from `Program.cs`. It exists because the suite previously ran on BenchmarkDotNet's bare `DefaultJob` — and almost everything needed here was already in BenchmarkDotNet and merely unused: `LaunchCount`, `WithAffinity`, `WithPowerPlan`, `WithGcConcurrent`, `WithEnvironmentVariable`, `AnalyzeLaunchVariance`, and the `MValue` column. BDN was already computing the multimodality statistic that marks a row as untrustworthy, and this project was throwing it away.

**Keep the two error terms apart.** *Within-run noise* is what `StdDev` describes; BDN resamples it up to 100 iterations and the mean converges. *Between-run offset* — code layout, heap placement, tiered-compilation outcome, starting core — is constant within a process and varies between them, so with `LaunchCount = 1` **none of it reaches the reported error**. That is the shape of an A/B pair that looks decisive and then will not reproduce. More iterations cannot fix an offset; only more launches can.

Three modes, selected by `JINT_BENCH_MODE`:

| Mode | What it adds | Use it for |
| --- | --- | --- |
| `stable` (default) | machine-idle check, affinity, fixed-clock plan, blocking GC | day-to-day development |
| `gate` | the above plus `LaunchCount=3` and launch-variance analysis | **an absolute number quoted in a PR**; a before/after comparison goes through `measure-paired.ps1`, which sets `stable` itself |
| `legacy` | nothing — bare `DefaultJob` | measuring the old environment for comparison |

The machine-specific pieces all fail safe. The **affinity mask is derived, never hard-coded** (`BenchmarkTopology`): it picks the last-level-cache domain containing CPU 0 and drops physical core 0, falling back to no pinning on non-Windows, on multi-group machines and on anything too small to pin. On the gating 5950X that is CPU 2–15 — one 32 MB L3 domain, so a thread cannot migrate across the CCD boundary and lose its last-level working set.

**What each control actually costs**, measured one factor at a time against `legacy` on a machine verified idle (medians over six `GuardComparisonBenchmark` rows, three launches each):

| control | cost | variance benefit |
| --- | --- | --- |
| blocking GC | +1.1% | none that survives the noise |
| affinity | +3.2% (+1.6% excluding one bimodal row) | none that survives the noise |
| **fixed-clock power plan** | **+47%** | **none** |

So pinning and GC mode are kept because they are free and have a principled rationale, not because this experiment proved they help. The **fixed clock is opt-in** and needs *both* `JINT_BENCH_FIXED_CLOCK=1` and `JINT_BENCH_POWERPLAN`: the GUID tends to live in a user-level environment variable forever, and applying it implicitly would silently cost ~47% on every run thereafter. It does buy one thing the numbers support — it removes boost as a free variable (measured 3,375 MHz with peak equal to mean, against 4,744 MHz peak), so absolute figures become comparable across sessions. Create the plan once with `Jint.Benchmark/setup-benchmark-machine.ps1` (elevated).

> **`MachineStateValidator` refuses to start on a busy machine**, naming the offending processes. BDN has no such notion and will happily format a beautiful table from a contaminated run — the failure is otherwise completely silent. `CompatTelRunner.exe` (Microsoft Compatibility Telemetry) is a repeat offender here and starts on its own schedule; it was caught taking 65% of a core. Override with `JINT_BENCH_SKIP_IDLE_CHECK=1` only when the numbers do not need to be gate-quality.

> **After any interrupted run, `./setup-benchmark-machine.ps1 -Restore`.** BDN restores the power plan only on a clean exit. A killed run leaves the fixed-clock plan active *and* can leave an orphaned `Jint.Benchmark` process that re-applies it, so whatever runs next silently runs at nominal frequency.
>
> **`-Restore` sweeps only the working tree it is run from.** It used to kill every `Jint.Benchmark` process on the machine, which on a box where several worktrees are in flight means killing somebody else's measurement — and they see a load flake rather than a kill, because a killed BDN run looks exactly like a contended one. It now matches on the process image path and warns about a stray from another tree instead of stopping it. Reach for it when your *own* run was interrupted; it is not a way to clear the machine.

**Tiered compilation and dynamic PGO stay at production defaults, and nothing works around them.** Turning tiering off does tighten the spread, but it measures code no embedder runs and forfeits PGO's devirtualization — most of the win for a tree-walking interpreter. Two mitigations were built and measured against a verified-idle baseline on `TypeofStringGuard` over ten launches, and **neither shipped**:

| config | StdDev | MValue |
| --- | --- | --- |
| production defaults | **0.783 ms** | 2.000 (unimodal) |
| run to JIT quiescence (`JitInfo.GetCompiledMethodCount`) | 1.224 ms | 2.000 |
| `DOTNET_TC_QuickJitForLoops=0` + `DOTNET_TC_CallCountingDelayMs=0` | 1.275 ms | 2.795 (and ~13% slower) |

The same row measured StdDev 1.946 ms and looked bimodal on a machine that was quietly busy. **The "bistable slow mode" that looked like a tiering artifact was mostly contention** — which is the strongest argument for the idle check above, and a warning against diagnosing the runtime from numbers taken on a shared machine.

**No machine control reduced the between-process offset**, which is the term that actually breaks reproducibility. Only sampling it helps, which is what `LaunchCount` and the paired comparison below are for.

**Comparing two builds:** BDN runs all of job A then all of job B, so anything that drifts between those two windows becomes a systematic between-arm bias (BDN issue #2004 is that symptom). `Jint.Benchmark/measure-paired.ps1` interleaves the two worktrees round by round, alternating order, and reports the per-round *difference* with a percentile bootstrap CI — the paired ("duet") design, reported in the literature as 2.3–12.5× more accurate than measuring the two separately. **A row is a regression only when its CI excludes zero.** It also **fails loudly**, because the failure mode that actually happens is silent: BenchmarkDotNet writes microseconds with a Greek mu and its CSV carries ~40 job-characteristic and ratio columns, either of which can make every row fail to parse or fail to pair while the script still prints a table and exits 0. So a round whose side parsed nothing aborts naming the artifacts directory, and the run exits non-zero when a row paired in fewer than half the rounds, was seen on only one side, or the table came out empty. `./measure-paired.ps1 -SelfTest` runs the parser and the pairing/statistics pipeline against inline CSV fixtures — no worktrees, no benchmarks — and is the check to run after touching the script.

**The standard PR gate is `./measure-paired.ps1 -Baseline <main worktree> -Candidate <change worktree> -Suite SunSpider,Dromaeo -Rounds 6`** (add `AsyncAwait` for promise/async work). `-Suite` maps each name to an exact class filter (`Jint.Benchmark.DromaeoBenchmark.*`); keep `-Filter` for one-off rows. **Never gate on a raw glob such as `'*Dromaeo*'`: BenchmarkDotNet's glob matches `[Params]` values too**, so it also selected every `EngineComparisonBenchmark` row whose script is `dromaeo-*`, for every engine — a gate that should have taken two hours took six, and nothing said so until it ended. The same property is useful on purpose: `-Filter '*SunSpiderBenchmark.Run*access-nbody*'` is exactly one row. So before round 1 the script asks both worktrees which rows the filters select (`Program.cs --list-cases`; BDN's own `--list flat` prints methods only and hides the parameter rows), prints them by class, and stops when the sides disagree or a class was reached only through a parameter value (`-Force` overrides; `-PreflightOnly` stops there). After each round it prints the projected total and ETA, and after round 1 it aborts when that exceeds `-MaxHours` (default 3). Both worktrees are built and run for `-Framework` (default `net10.0`, as in the commands above): `Jint.Benchmark` also targets `net11.0`, and `dotnet run` refuses a multi-targeted project without one.

Validated with an A/A run (the same worktree as both sides, six rounds), which correctly reported *no change* on both rows and calibrates the detection floor:

| row | median Δ | 95% CI |
| --- | --- | --- |
| `NullCheckBenchmark.LooseEqualNull` | −0.49% | [−2.37, +0.59] |
| `NullCheckBenchmark.LooseNotEqualNull` | −0.23% | [−1.03, +0.71] |

So six rounds resolves roughly a 1–2.5% effect on these rows; add rounds rather than reading the median on its own when the interval is too wide to decide.

> **Three rounds is not enough to believe a small result, and it will not tell you so.** The percentile bootstrap over three paired observations is barely more than their range, and it reports a 95% CI like any other. Measured on one pull request ([#4048](https://github.com/sebastienros/jint/pull/4048)) in a single afternoon, a 3-round run produced a CI **excluding zero with full sign agreement** on three separate rows that the change could not affect — `OwnPropertyRead` +2.78% [+0.84, +3.60] 3/3 (it reads `this.value` from its own shape slot and never reaches the diff), `Dromaeo.StringBase64[False,False]` +11.07% [+3.75, +12.06] 3/3, and `SunSpider.math-partial-sums` +2.63% [+1.66, +3.60] 3/3. At six rounds all three read no change, and `math-partial-sums` turned out to be **faster**.
>
> So: **three rounds to confirm an effect that is already large, six or more before believing a small one** — and especially before believing a *regression*, where a false positive sends a reviewer hunting through a diff that cannot contain it. Across a 50-row wide gate at three rounds, some spurious exclusions of zero are close to certain, so read such a table in two stages: treat a row as a candidate only when it agrees in sign across every round **and** exceeds this machine's ±3–5% same-binary spread, then re-measure just those rows at six rounds before acting. Fix that bar before you look at the table. **This is also why the old flat "1% blocks" rule cannot work as stated** — on many rows 1% is below what the measurement can resolve, so it manufactures re-runs rather than catching regressions.

### A measured NO-GO: the double native-stack probe

Kept because it is what the two rules above look like when they decide a real change, and because the next person to read a profile will find the same redundancy. A host accessor read — every DOM property read — probes the native stack twice, once in `Engine.CallNativeFunction` and once at the top of `ClrFunction.Call`; an Ultra capture on [#4013](https://github.com/sebastienros/jint/issues/4013) put `ObjectInstance.UnwrapFromGetter`'s subtree at 29.1% of the page-loop thread and `StackGuard.ProbeStackHeadroom` at 17.0% of that subtree. A flag on `Function` let the dispatcher skip its probe for a callee that probes for itself, preserving the guard on every route. Six rounds, paired, alternating order, verified idle, `DefaultJob`:

| row | median Δ | 95% CI | sign agreement | |
| --- | ---: | --- | ---: | --- |
| `HostAccessorReadBenchmark.AccessorRead` | −1.35% | [−3.65, +2.07] | 1/6 | subject |
| `HostAccessorReadBenchmark.MethodCall` | −1.27% | [−4.13, +12.92] | 2/6 | control |
| `HostAccessorReadBenchmark.DataPropertyRead` | **+1.19%** | **[+0.65, +3.48]** | **6/6** | floor — cannot execute the change |
| `BrowserPropertyReadBenchmark.NodeName` | −2.55% | [−4.65, +6.09] | 2/6 | |
| `BrowserPropertyReadBenchmark.TagName` | −1.72% | [−5.52, +0.93] | 2/6 | |
| `BrowserPropertyReadBenchmark.NodeType` | −3.72% | [−15.43, +2.64] | 2/6 | |
| `BrowserPropertyReadBenchmark.ParentNode` | −0.61% | [−5.37, +2.33] | 3/6 | |
| `BrowserPropertyReadBenchmark.PlainProperty` | −0.72% | [−1.65, +2.35] | 1/6 | control |

**Removing one of the two probes is below what a six-round paired benchmark on this hardware can resolve**, so the change did not ship; what the probes are and why neither is deletable is in [`Jint/Constraints/AGENTS.md`](../Jint/Constraints/AGENTS.md#gotchas). Two things to take from the table beyond that verdict. `DataPropertyRead` is a plain data-property read that never reaches the changed method, and it read **slower, 6/6, with an interval excluding zero** — the second such artefact this campaign caught on a row that provably cannot execute the change, so a full-sign-agreement exclusion of zero at six rounds is still not proof on its own. And it was only visible *because* the class carried a floor row that cannot execute the change: without it the same offset would have been read off the subject row as a result. **Put a control row in every class you add**, sized like the others, and pick it so that the change under test cannot reach it.

### Diffing generated code

When a result moves and the cause may be codegen (inlining, loop placement), diff the disassembly of the measured method before and after. These are diagnostic switches and work with the shipped runtime:

| Variable | Effect |
| --- | --- |
| `DOTNET_JitDisasm="<method>"` | Print the method's code; accepts `Type:Method` and `*` wildcards. |
| `DOTNET_JitDisasmDiffable=1` | Stable output without addresses, so two runs diff cleanly. |
| `DOTNET_JitDisasmOnlyOptimized=1` | Only Tier1 and FullOpts code. |
| `DOTNET_JitStdOutFile=<path>` | Write to a file instead of stdout. |
| `DOTNET_JitDisasmSummary=1` | List every jitted method with its tier. |

A method is compiled several times as it tiers up: judge the final tier (`; Tier1 code` or `; FullOpts code`), never `; Tier0 code`. Set the variables only for the measured process, not for `dotnet run`, which would also dump the SDK's own methods. A method that gets inlined has no listing of its own.

Outside reference for profiling on Linux (`dotnet-counters`, `dotnet-trace`, `perf` flame graphs): [EgorBo/BlazingFastDotnet](https://github.com/EgorBo/BlazingFastDotnet). Its runtime "magic knobs" are host settings, and a gate must never use them, because gates run the default job.

### Adding a new benchmark

1. Create a class in `Jint.Benchmark/` with `[MemoryDiagnoser]`.
2. For script-file benchmarks, extend `SingleScriptBenchmark` and override `FileName` to point at a file in `Scripts/`. The base class handles loading, parsing and the `Execute` / `Execute_ParsedScript` methods.
3. For standalone benchmarks, add `[Benchmark]` methods directly, using `Engine.PrepareScript()` to separate parsing from execution.
4. Put required JS files in `Jint.Benchmark/Scripts/`; they are copied to the output directory automatically.

### Never warm one engine with more than one row's workload

**`[GlobalSetup]` may only touch the engine a row is measured on with that row's own work.** A class that builds one `Engine` and warms it by evaluating *every* `[Benchmark]` row's script hands each row an engine carrying its siblings' state: their globals on the shared global object (nearly every micro-script here declares `var i`, `var s` or `function f`, so they collide outright), their entries in the engine-owned handler-tree caches (`Engine._functionDefinitions`, `_scriptStatementLists`), their per-call-site monomorphic caches, and the environment-reuse and constructor-shape state behind them. A row's number then depends on which sibling rows exist and on what a change did to *them*. This is not theoretical: a call-path change that a single-workload reproduction showed to be 2.5–3.0% **faster** was reported by `MethodCallBenchmark` as +5.6…+9.2% **slower** on three rows, reproducibly and in both A/B orderings.

The default fix is **one engine per row**, built in `[GlobalSetup]` and warmed with that row's script and nothing else — `IsolatedScript` (`Jint.Benchmark/IsolatedScript.cs`) is the helper, `MethodCallBenchmark` and `ClosureCallBenchmarks` the worked examples, and `InteropMethodDispatchBenchmark` the pre-existing precedent for doing it with plain `Engine` fields when a row's workload is not a `Prepared<Script>`. It keeps each row's *warm* dispatch character — several of these classes exist specifically to measure warm dispatch, and making them cold would silently change what the suite is for — and keeps engine construction and warm-up out of the measurement.

Two things this rule does **not** forbid. A shared *fixture* every row needs (`engine.Execute("var testArray = [...]")`) is fine, as long as each row still gets its own engine. And re-evaluating one row's own script many times on one engine is fine where that is the point. Where a benchmark genuinely wants cold-start behaviour, build the engine **inside the benchmark method** so BenchmarkDotNet can auto-scale `InvocationCount` — see `DromaeoBenchmark`, `SunSpiderBenchmark` and `SingleScriptBenchmark`. **Never reach for `[IterationSetup]`**: it forces `InvocationCount=1`, which leaks tiered-JIT warmup into the measured iterations and made identical code report 2.489 ms and 9.811 ms in different runs (the full account is in `DromaeoBenchmark`'s comment).

Document the choice in the class's XML doc comment, including whether engine construction now enters the measurement and roughly what it costs relative to the op.

### A row through `Page.EvaluateAsync` must amortise the mailbox round trip

Every `Jint.Browser` benchmark measures a `Page` call rather than a bare `Engine.Evaluate`, and `Page.EvaluateAsync` is a mailbox request: it crosses to the page loop thread and back, which is a real, additive per-invocation cost with its own scheduling jitter. **A row whose script runs its query once measures that round trip, not the query**, whenever the query itself is cheap — and the round trip does not cancel against a baseline row the way a multiplicative cost (clock speed, thermal state) does, because it is additive and independently noisy per invocation.

This is not a theoretical risk. `BrowserSelectorBenchmark`'s first cut ran each query once per `[Benchmark]` invocation, and a paired run against unrelated code — three of its rows (`Control`, `DefaultButton`, `Valid`) whose cost that specific change could not touch at all — swung +4.7%, +19.5% and +18.6% between two builds with identical selector code, purely from round-trip jitter. The two rows whose single pass already cost a millisecond or more (`TargetMissing`, `Indeterminate`) were fine (−99.2% and +1.5%, the first a real 123× improvement and the second real noise-floor agreement): the round trip was a rounding error against real work, so it told the truth.

**The fix is the one `BrowserNodeListBenchmark` already uses** (`Passes = "100"`; `BrowserHtmlCollectionBenchmark` and `BrowserSelectorBenchmark` size theirs per row): loop the query inside the script and sum a value that depends on every pass, so the round trip is amortised over many passes and nothing in the loop is optimised away. **Size the pass count per row, not once for the whole class** — a class can easily contain rows whose single-pass cost differs by three orders of magnitude (a cheap selector over a small subtree versus one that walks the whole document), and one shared pass count either leaves the cheap rows round-trip-dominated or makes the expensive ones absurdly slow. Say what each row's number was chosen for in the doc comment — "already above the round trip, needs no loop" or "cheap enough that it must be looped" — so the next person does not "simplify" two deliberately different constants into one.

### Benchmarking host-object shapes

`Jint.Benchmark` **does** have `InternalsVisibleTo`, so a "host object" written there can accidentally use members no real embedder could reach. Restrict such types to the public surface deliberately and say so in the type's doc comment — the existing host types in that project do, and record where the restriction bites. Measurement must be serial on an otherwise idle machine; treat a small delta on an untouched control row as the cross-process floor rather than as a result.
