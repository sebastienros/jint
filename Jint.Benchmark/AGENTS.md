# Agent instructions: benchmarks

[`README.md`](README.md) has the comparison with other engines. A script writes its tables and the page of the site; to refresh them,
follow [the skill](../.claude/skills/engine-comparison-update/SKILL.md).

`Get-Help ./Jint.Benchmark/measure-paired.ps1 -Full` has the procedure of a paired measurement and
how to read its table.

### Measure

```powershell
# one class, for a first look
dotnet run -c Release -f net10.0 --project Jint.Benchmark/Jint.Benchmark.csproj -- --filter "Jint.Benchmark.ForOfArrayBenchmark.*"

# before and after: the comparison a pull request quotes (add AsyncAwait for promise work)
./Jint.Benchmark/measure-paired.ps1 -Baseline <main worktree> -Candidate <change worktree> -Suite SunSpider,Dromaeo -Rounds 6
```

- **For a difference, quote only `measure-paired.ps1`.** Two separate runs differ by several percent with the same code, and no error
  bar shows it. For an absolute number, run with `JINT_BENCH_MODE=gate`.
- **Do not quote `--job short`.** It only shows that a benchmark runs.
- **A row has changed when its interval excludes zero after six rounds or more.** With three rounds, rows that the change cannot reach
  pass that test. In a wide table, measure the suspicious rows again before you act.
- **Filter by class name.** A pattern such as `*Dromaeo*` also matches parameter values and selects hours of extra rows.
  `-PreflightOnly` lists what would run.
- **Measure on an idle machine, one run at a time.** `gate` refuses to start on a busy one. The paired script runs in `stable`, which
  only prints a warning, so read its log. `JINT_BENCH_SKIP_IDLE_CHECK=1` is for numbers nobody will quote.
- **After an interrupted run, call `./Jint.Benchmark/setup-benchmark-machine.ps1 -Restore`**, or the slow power plan stays.
- **When inlining may be the cause**, compare the output of `DOTNET_JitDisasm` with `DOTNET_JitDisasmDiffable=1` before and after. Look
  only at the final tier.

### Write

- **One engine per row, warmed only with that row's script** (`IsolatedScript`). Otherwise a row depends on the caches and globals of
  its neighbours. For a cold start, build the engine inside the benchmark method, not in `[IterationSetup]`.
- **Add a control row that the change cannot reach.** It shows the error of the machine.
- **A row that goes through `Page.EvaluateAsync` repeats its work inside the script** until the work outweighs the trip to the page
  thread. Choose the count per row and say why in the comment.
- **A host object uses public API only.** This project sees internals; an embedder does not.
