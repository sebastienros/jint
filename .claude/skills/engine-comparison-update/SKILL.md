---
name: engine-comparison-update
description: Measure Jint 5 and Jint 4.x against the other JavaScript engines for .NET, and write the results into Jint.Benchmark/README.md and the engine comparison page of the website. Use when asked to refresh the engine comparison numbers, to add or update a compared engine or script, or to sync benchmark results to the site.
---

# Updating the engine comparison

`collect-engine-comparison.ps1` keeps what a run measured in `Jint.Benchmark/engine-comparison-results.json`, every value and
nothing about its looks. `write-engine-comparison.ps1` makes three places from that file alone: the tables in `Jint.Benchmark/README.md`, the
findings in the root `README.md`, and the page `docs/_content/guide/engine-comparison.md`, through
`docs/_data/comparison.json`. Never edit a number, or a sentence with a number, by hand.

Read [`Jint.Benchmark/AGENTS.md`](../../../Jint.Benchmark/AGENTS.md) for what may be quoted, and
[`Jint.Benchmark/README.md`](../../../Jint.Benchmark/README.md#running-the-comparison) for the rules of the comparison and
its commands. This is the order of the work. For a before and after of one change, use `measure-paired.ps1` instead.

## 1. Prepare

1. Fetch, and work on the newest `main`. `Jint/` must have no uncommitted change, because the page names the commit.
2. Check out the newest `4.x` in a worktree of its own. Both lines are measured in the same session.
3. Look for new versions of the other engines in `Directory.Packages.props`. Read their release notes for a new way to keep a
   prepared script: each engine is measured in the best form that it offers.
4. Run every row once with `--smoke-comparison`. It must end with `0 failed`.
   - A wrong result or an exception: find out whether the engine or our setup is at fault. Only a fault of the engine goes
     into `comparison-deviations.json`, with a reason that a reader of the page understands.
   - "runs now": the engine was repaired. Remove its entry.

## 2. Try the whole way

Run with `-Arguments '--allCategories', 'EngineComparison', '--job', 'short'` and an `-Artifacts` folder outside the
repository, with `JINT_BENCH_SKIP_IDLE_CHECK=1`. Then run
`collect-engine-comparison.ps1 -Artifacts <folder>` and
`write-engine-comparison.ps1 -Results <folder>/engine-comparison-results.json -SiteOnly`, and look at the page (step 4). This finds a failed row or a broken page before the long run does. The page shows a warning while it
holds such numbers: never commit them.

## 3. Measure

**Ask before you start, and wait for the answer.** The run needs the whole machine for hours. On a shared machine, follow its
rules for locks.

- Set `JINT_BENCH_MODE=gate`, and use a new `-Artifacts` folder. Start it as a background job, and do nothing else on the
  machine until it ends.
- **BenchmarkDotNet exits with 0 when rows fail.** Search the log for `Benchmarks with issues`.
- To repeat a failed or disturbed row, repeat its whole class into the same folder, with
  `-Arguments '--filter', 'Jint.Benchmark.EngineComparisonInteropBenchmark.*'`. A single row would replace the report of the class,
  and rows of one table must come from one session. Both checkouts must still be at the same commits.

- After it, run `run-aot-comparison.ps1` with the same mode and folder, in the same session. It publishes each engine as a
  Native AOT program and needs the C++ build tools. An engine that fails gets an entry for the script `native-aot` in
  `comparison-deviations.json`.

## 4. Write and check

1. Run `collect-engine-comparison.ps1 -Artifacts <folder>`, then `write-engine-comparison.ps1`. It stops when a row is missing
   without a reason.
2. Compare with the numbers before (`git diff`). Explain a row that moved a lot, or a rank that changed, before you publish it:
   a new engine version, a change in Jint, or a disturbed run.
3. Read the generated sentences. They must be true, also where Jint is slower. Fix a wrong one in the script.
4. Run `dotnet douze serve -s docs` and look at `/jint/guide/engine-comparison/` in light and dark and at the width of a phone.
   The warning about a practice run must be gone.
5. Run the check of [`docs/README.md`](../../../docs/README.md#check).
6. Check that the hand-written sentences still hold: those around the findings in the root `README.md`, and "Starts in
   microseconds" in `docs/_content/index.md`.

Commit both README files, `comparison.json`, `engine-comparison-results.json` and any change of versions or deviations together. The site shows them after the merge.
Then remove the worktree of 4.x.

## Change only the page

No run is needed. The texts, groups and comparisons are in `write-engine-comparison.ps1`, the charts in
`docs/_includes/comparison.liquid` and `docs/_content/guide/engine-comparison.md`, their looks in `site.css`. Run
`write-engine-comparison.ps1` after a change of the first, and look at the page. For a new kind of chart, add what it needs from
`engine-comparison-results.json` to the script.

## Add an engine or a script

- **An engine:** the package, also in the group of `.github/dependabot.yml`; a method in each of the four
  `EngineComparison*Benchmark` classes; its entry in `$engines` of `write-engine-comparison.ps1`; its package in
  `collect-engine-comparison.ps1`; its rows in the tables of the README and of the page, with what it can do.
- **A script:** the README says which files. It does the same work in every run and has a check, and the smoke run passes for
  every engine or has a reason.
