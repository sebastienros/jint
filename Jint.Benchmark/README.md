# Engine comparison benchmarks

This project compares Jint 5 and Jint 4.x with the other JavaScript engines for .NET:
[NiL.JS](https://github.com/nilproject/NiL.JS), [Okojo](https://github.com/akeit0/okojo),
[YantraJS](https://github.com/yantrajs/yantra), and Google's V8 through
[ClearScript](https://github.com/ClearFoundry/ClearScript). The
[engine comparison](https://sebastienros.github.io/jint/guide/engine-comparison/) of the site shows the results as charts.

> The rest of the project is Jint-only micro-benchmarks, which need no prose beyond their own XML doc comments — with one
> exception: [Web API rows](#web-api-rows), at the end.

## Results

<!-- comparison -->
* **All engines:** Jint 5 is the fastest, or within 10% of it, in 3 of 12 scripts: eval, Arrays, Regular expressions. V8 is in 7: Modern JavaScript, Queries, JSON, Strings, Base64, 3D cube, Long loop.
* **Engines without native code:** Jint 5 is the fastest, or within 10% of it, in 7 of 12, and allocates the least memory in 10.
* **Jint 5 and 4.x:** Jint 5 is faster in 7 of 12 scripts, slower in 1 and about the same in 4.
* **Scripts that use .NET objects:** V8 takes 11 to 12 times as long as Jint 5, because each access crosses into native code.

### Scripts

A new engine runs the script each time, from the form that the engine can keep between runs: a prepared script, bytecode or compiled code.

| | Jint 5 | Jint 4.x | NiL.JS | Okojo | YantraJS | V8 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Minimal script | 1.41 µs | 1.12 µs<br>1.3× faster | 109 ns<br>13× faster | 418 µs<br>297× slower | 120 µs<br>85× slower | 396 µs<br>281× slower |
| Small script | 5.44 µs | 4.96 µs<br>about the same | 1.3 µs<br>4.2× faster | 445 µs<br>82× slower | 128 µs<br>24× slower | 397 µs<br>73× slower |
| eval | 756 µs | 821 µs<br>about the same | 1.42 ms<br>1.9× slower | 3.67 ms<br>4.9× slower | 5.02 ms\*<br>6.6× slower | 1.17 ms<br>1.6× slower |
| Modern JavaScript | 19.4 ms | 27 ms<br>1.4× slower | — | 36.1 ms<br>1.9× slower | — | 3.91 ms<br>4.9× faster |
| Queries | 16.4 ms | 18.5 ms<br>1.1× slower | 19 ms<br>1.2× slower | 17.6 ms<br>about the same | 8.43 ms<br>1.9× faster | 3.04 ms<br>5.4× faster |
| JSON | 14.2 ms | 15.4 ms<br>about the same | 128 ms<br>9.0× slower | 23 ms<br>1.6× slower | 25.7 ms<br>1.8× slower | 11.4 ms<br>1.2× faster |
| Arrays | 7.67 ms | 14.5 ms<br>1.9× slower | 60.9 ms<br>7.9× slower | 40.3 ms<br>5.2× slower | 25.9 ms\*<br>3.4× slower | 15.3 ms<br>2.0× slower |
| Strings | 21.2 ms | 34.8 ms<br>1.6× slower | 339 ms<br>16× slower | 44.9 ms<br>2.1× slower | 343 ms\*<br>16× slower | 8.89 ms<br>2.4× faster |
| Regular expressions | 37.5 ms | 51.5 ms<br>1.4× slower | 297 ms\*<br>7.9× slower | 2,036 ms<br>54× slower | 552 ms<br>15× slower | 111 ms<br>3.0× slower |
| Base64 | 14.8 ms | 18.9 ms<br>1.3× slower | 31.3 ms<br>2.1× slower | 26.9 ms<br>1.8× slower | 38.3 ms<br>2.6× slower | 2.49 ms<br>6.0× faster |
| 3D cube | 3.76 ms | 4.17 ms<br>1.1× slower | 5.74 ms<br>1.5× slower | 6.08 ms<br>1.6× slower | 2.43 ms<br>1.5× faster | 1.81 ms<br>2.1× faster |
| Long loop | 80 ms | 82.7 ms<br>about the same | 201 ms<br>2.5× slower | 406 ms<br>5.1× slower | 47.9 ms<br>1.7× faster | 14.7 ms<br>5.5× faster |

* eval: YantraJS gets a wrong result: code in `eval` cannot assign an outer variable.
* Modern JavaScript: NiL.JS cannot run this script: no `super`, no generator methods and no nested destructuring.
* Modern JavaScript: YantraJS cannot run this script: a `Map` or an object with its own iterator gives no values.
* Arrays: YantraJS gets a wrong result: `unshift` leaves the array empty, so it does less work.
* Strings: YantraJS gets a wrong result: `substr` ignores the length.
* Regular expressions: NiL.JS gets a wrong result: `match` without a match gives `undefined`, and `split` loses an empty part.

### The first run

The same with nothing kept: the engine reads and compiles the source each time.

| | Jint 5 | Jint 4.x | NiL.JS | Okojo | YantraJS | V8 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Minimal script | 2.67 µs | 2.42 µs<br>1.1× faster | 3.85 µs<br>1.4× slower | 420 µs<br>157× slower | 1.84 ms<br>688× slower | 1.37 ms<br>511× slower |
| Small script | 15.6 µs | 14.1 µs<br>1.1× faster | 27.4 µs<br>1.8× slower | 455 µs<br>29× slower | 6.66 ms<br>427× slower | 1.4 ms<br>90× slower |
| Load a library | 1.32 ms | 1.32 ms<br>about the same | 4.09 ms<br>3.1× slower | 5.98 ms<br>4.5× slower | 69.5 ms<br>53× slower | 2.51 ms<br>1.9× slower |

### Scripts that use .NET objects

A script works with an object of the host in a loop.

| | Jint 5 | Jint 4.x | NiL.JS | YantraJS | V8 | V8 FastProxy |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Method calls | 1.19 ms | 1.48 ms<br>1.2× slower | 1.41 ms<br>1.2× slower | 1.97 ms<br>1.6× slower | 14.9 ms<br>12× slower | 4.9 ms<br>4.1× slower |
| Properties | 1.1 ms | 1.46 ms<br>1.3× slower | 1.74 ms<br>1.6× slower | 1.47 ms<br>1.3× slower | 12.4 ms<br>11× slower | 4.69 ms<br>4.2× slower |
| Strings | 380 µs | 426 µs<br>1.1× slower | 756 µs<br>2.0× slower | 575 µs<br>1.5× slower | 4.63 ms<br>12× slower | 2.57 ms<br>6.8× slower |
| Array | 957 µs | 1.33 ms<br>1.4× slower | 1.23 ms<br>1.3× slower | 3.64 ms<br>3.8× slower | 11.7 ms<br>12× slower | 8.63 ms<br>9.0× slower |

### .NET calls a function

One engine lives as long as the application, and .NET calls a JavaScript function on it. The time is for one call.

| | Jint 5 | Jint 4.x | NiL.JS | Okojo | YantraJS | V8 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| A rule | 375 ns | 398 ns<br>about the same | 223 ns<br>1.7× faster | 196 ns<br>1.9× faster | 285 ns<br>1.3× faster | 57.5 µs<br>153× slower |
| JSON in, JSON out | 2.25 µs | 2.42 µs<br>about the same | 9.27 µs<br>4.1× slower | 3.24 µs<br>1.4× slower | 4.49 µs<br>2.0× slower | 57.7 µs<br>26× slower |

### Native AOT: start and size

A program that has one engine and runs the small script once, as a command-line tool does. The time is from the start of the process to its end.

| | Jint 5 | Jint 4.x | Okojo | V8 |
| --- | ---: | ---: | ---: | ---: |
| Start as Native AOT | 11.9 ms | 11.5 ms<br>about the same | 10.4 ms<br>1.1× faster | 24.8 ms<br>2.1× slower |
| Start on .NET | 164 ms | 154 ms<br>about the same | 180 ms<br>1.1× slower | 94.7 ms<br>1.7× faster |
| Size of the Native AOT program | 12.7 MB | 11.3 MB<br>1.1× smaller | 7.56 MB<br>1.7× smaller | 49.8 MB<br>3.9× larger |

### Native AOT: speed

The same scripts as above. Each runs in a Native AOT program.

| | Jint 5 | Jint 4.x | Okojo | V8 |
| --- | ---: | ---: | ---: | ---: |
| Small script | 7.85 µs | 7.52 µs<br>about the same | 432 µs<br>55× slower | 435 µs<br>55× slower |
| Modern JavaScript | 32.1 ms | 43.9 ms<br>1.4× slower | 48.4 ms<br>1.5× slower | 4.45 ms<br>7.2× faster |
| Queries | 24.1 ms | 27.3 ms<br>1.1× slower | 24 ms<br>about the same | 3.19 ms<br>7.6× faster |
| JSON | 25.1 ms | 27.6 ms<br>about the same | 35.2 ms<br>1.4× slower | 12 ms<br>2.1× faster |
| 3D cube | 5.58 ms | 6.46 ms<br>1.2× slower | 8.83 ms<br>1.6× slower | 2.04 ms<br>2.7× faster |

Not available as Native AOT:

* NiL.JS: most scripts fail with an exception.
* YantraJS: it does not start, and it compiles scripts to .NET code while it runs, which Native AOT does not allow.

### Memory

What the engines without native code allocate for each script.

| | Jint 5 | Jint 4.x | NiL.JS | Okojo | YantraJS |
| --- | ---: | ---: | ---: | ---: | ---: |
| Minimal script | 9.49 KB | 10.2 KB | 456 B | 1.22 MB | 667 KB |
| Small script | 18.4 KB | 18.6 KB | 2.9 KB | 1.25 MB | 672 KB |
| eval | 262 KB | 295 KB | 1.56 MB | 4.52 MB | 33.9 MB |
| Modern JavaScript | 3.86 MB | 15.2 MB | — | 16.9 MB | — |
| Queries | 2.49 MB | 3.02 MB | 26.1 MB | 6.3 MB | 14.9 MB |
| JSON | 8.6 MB | 11.1 MB | 65.5 MB | 26.6 MB | 38.9 MB |
| Arrays | 5.9 MB | 8.87 MB | 17.4 MB | 6.84 MB | 211 MB |
| Strings | 18 MB | 19 MB | 1,326 MB | 32.7 MB | 1,604 MB |
| Regular expressions | 58.3 MB | 59.6 MB | 751 MB | 1,758 MB | 814 MB |
| Base64 | 1.37 MB | 1.78 MB | 31.1 MB | 42.7 MB | 723 MB |
| 3D cube | 1.3 MB | 1.35 MB | 5.05 MB | 2.27 MB | 4.92 MB |
| Long loop | 11.8 MB | 11.8 MB | 317 MB | 20.9 MB | 133 MB |

### Versions

Measured on January 2, 2027: AMD Ryzen 9 5950X, Windows 11, .NET 11.0.1, BenchmarkDotNet 0.16.0-preview.2, three processes for each row.

Jint 5 at `ce61e384e9`, Jint 4.x at `b273d1d760` (4.20.1), NiL.JS 2.6.1725, Okojo 0.1.2-preview.1, YantraJS.Core 1.2.515, Microsoft.ClearScript.V8 7.5.1.1.

[`engine-comparison-results.json`](engine-comparison-results.json) has every measured value.
<!-- endComparison -->

## What is compared

| Class | Each operation |
| --- | --- |
| `EngineComparisonBenchmark` | A new engine runs a script from the form that the engine can keep |
| `EngineComparisonFirstRunBenchmark` | A new engine runs a script from its source, and nothing is kept |
| `EngineComparisonInteropBenchmark` | A new engine runs a script that uses an object of the host in a loop |
| `EngineComparisonHostCallBenchmark` | .NET calls a JavaScript function on one engine that stays |

A new engine for each run is the way to embed one when runs must not see each other's state.

What each engine keeps between runs, and how it runs the code:

| Engine | Keeps | Runs |
| --- | --- | --- |
| Jint | `Prepared<Script>`: the syntax tree | Interprets the tree |
| NiL.JS | `Script`: the optimized syntax tree | Interprets the tree |
| Okojo | `JsProgram`: the syntax tree, because its bytecode belongs to one realm | Interprets bytecode |
| YantraJS | The compiled code, in a cache of the process that it fills by itself | Compiles to .NET code |
| V8 | `V8Script` and the isolate, with the machine code of hot functions | Interprets, and compiles on other threads |

### Rules

* **The same source for every engine, in strict mode.** Engines without a switch for it get a leading `"use strict"`.
* **The same work in every run.** A seeded generator replaces `Math.random` in the Dromaeo scripts.
* **A script checks its result** and throws when it is wrong. `comparison-deviations.json` names what an engine is known to
  get wrong, and the tables mark it. When an engine cannot run a script at all, its cell has a dash.
* **.NET 11 for all.** Jint 4.x and Okojo have no build for it and run the one for .NET 10.
* **Default options, except strict mode.** The interop rows of Jint 5 also set `Interop.AllowWrite`, because a script of
  Jint 5 cannot write to host objects without it.
* **One engine and one script per process.** The setup prepares nothing else.
* **Host members have lowercase names**, because YantraJS changes the case of the others.

### Limits

* `Allocated` counts managed memory. The memory of V8 is native, so its rows show only what ClearScript itself allocates.
* V8 compiles and collects garbage on other threads. The tables have the time of the calling thread, so the processor works more
  than they say.
* The array row of the interop scripts shows the default of each engine: Jint 5 copies the array once and
  reuses the copy, and Jint 4.x gives the script a live view.
* The tables show the median, because an interruption of the machine moves the mean. `engine-comparison-results.json` has
  both, and every measured value.
* Compare only within a table. Numbers of two sessions differ by more than many of the differences here.

## Running the comparison

`run-engine-comparison.ps1` builds the `4.x` branch under another assembly name, because both lines make an assembly
named `Jint`, and measures all engines in one session. From this directory, on an idle machine:

```powershell
git worktree add --detach <path> upstream/4.x
./run-engine-comparison.ps1 -Jint4xRoot <path> -Arguments '--smoke-comparison'    # every row once: does it work?
$env:JINT_BENCH_MODE = 'gate'; ./run-engine-comparison.ps1 -Jint4xRoot <path>     # measure, three processes for each row
./run-aot-comparison.ps1 -Jint4xRoot <path>                                       # optional: each engine as Native AOT
./collect-engine-comparison.ps1                                                   # every value into engine-comparison-results.json
./write-engine-comparison.ps1                                                     # the tables above and the page of the site
```

The last command reads only the collected file. Run it alone to try another text or layout.

To add a script, put it into `Scripts/`, its check into `ComparisonScripts.cs`, its name into the class, and its title into
`write-engine-comparison.ps1`.

## Running other benchmarks

```powershell
dotnet run -c Release -f net10.0 -- --filter "Jint.Benchmark.ForOfArrayBenchmark.*"
```

* Run from this directory, because the scripts are loaded relative to it. Results go to `BenchmarkDotNet.Artifacts/results/`.
* Name the framework, `net10.0` or `net11.0`. Do not add `--inProcess`: it drops the configured blocking GC and the
  isolation of the rows.
* For a CLR async comparison, run `--filter "*AsyncHostEntryBenchmark*"` on each framework. The suspended row includes a
  thread-pool round trip, and runtime comparisons also include JIT and BCL differences.

## What changed in the engine for 5.0

A round of work on the engine itself, in December 2026. It is measured against itself and not against the other engines:
the comparison above contains its gains, mixed with every other difference between 4.x and 5.

| Area | Examples | Main pull requests |
| --- | --- | --- |
| Loops in generators and async functions | `AsyncCpuLoop` −80%, `GeneratorCpuLoop` −79% | [#5180](https://github.com/sebastienros/jint/pull/5180), [#5262](https://github.com/sebastienros/jint/pull/5262) |
| Bindings of scripts and modules | `NamespaceReadLoop` −80%, `GlobalLetLoop` −76%, `ModuleTopLevelLoop` −60% | [#5214](https://github.com/sebastienros/jint/pull/5214), [#5292](https://github.com/sebastienros/jint/pull/5292) |
| Classes and private members | `ConstructDeepInheritance` −72%, `PrivateFieldRead` −54%, `ConstructSimple` −42% | [#5291](https://github.com/sebastienros/jint/pull/5291), [#5292](https://github.com/sebastienros/jint/pull/5292) |
| Functions that declare functions, and objects that hold them | `LargeNestingCall` −47%, `FactoryWithMethods` −41% | [#5292](https://github.com/sebastienros/jint/pull/5292) |
| Reads of names that an object does not have itself | `PairedLayoutAbsentRead` −47%, `TwoClassMethodCall` −12% | [#5160](https://github.com/sebastienros/jint/pull/5160), [#5292](https://github.com/sebastienros/jint/pull/5292) |
| Elements of arrays and typed arrays | `FloatWriteRead` −43%, `ElementAccessBenchmark.Write` −29% | [#5292](https://github.com/sebastienros/jint/pull/5292), [#5294](https://github.com/sebastienros/jint/pull/5294) |
| Promises, `await` and the event loop | `SeparateTaskQueue` −41%, `AwaitChainDepth50` −24%, `ThenChain1000` −12% | [#5158](https://github.com/sebastienros/jint/pull/5158), [#5291](https://github.com/sebastienros/jint/pull/5291), [#5292](https://github.com/sebastienros/jint/pull/5292) |
| Recursion | `Fib` −29%, `DeepSum` −26%, `Tak` −24% | [#5181](https://github.com/sebastienros/jint/pull/5181), [#5226](https://github.com/sebastienros/jint/pull/5226) |
| Sources that `eval` and `new Function` compile in turn | `EvalTwoSourcesAcrossEngines` −81%, `NewFunctionTwoSourcesInTurn` −79% | [#5169](https://github.com/sebastienros/jint/pull/5169) |
| Built-ins | `SqrtOfSum` −25%, `replace` with a function −21% | [#5294](https://github.com/sebastienros/jint/pull/5294) |

Two sets of rows were measured. The first has 84 rows, most of them for the last pull requests of this work. The second
has the 47 rows that were missing there: most of Dromaeo and SunSpider, iterators, `eval`, and three rows that an
earlier measurement had left open. Whole scripts gain too: `dromaeo-object-string-modern` −40%,
`dromaeo-object-array-modern` −37%, `access-nsieve` −30%.

| | Faster | No difference | Slower |
| --- | ---: | ---: | ---: |
| First set | 61 | 22 | 1 |
| Second set | 29 | 17 | 1 |

* **Slower: `ParseVaryingNamesInFullTree`, +12%, and 207 KB instead of 74 KB.** This is the price of a limit. An engine
  now keeps at most 16,384 layouts of data objects; before, names that keep changing grew its memory for as long as it
  lived. The row parses objects on an engine that has reached the limit, so they become dictionaries.
* **More memory: `ParamLocalCall`.** It is 19% faster and allocates 18 MB where it had 11.7 MB.
* **Slower: `SetValuesToArray`, +28%** (+14.6% to +32.6%, from eight rounds of its own).
  [#5243](https://github.com/sebastienros/jint/pull/5243), which keeps nested iterators from overflowing the stack,
  moved the reads of `done` and `value` into a method of their own. Most likely the JIT does not always inline it:
  processes of the same build run at two speeds. [#5313](https://github.com/sebastienros/jint/pull/5313) came after
  these measurements and repairs the row: the iterator helpers now step a built-in iterator without a result object for
  each value. Against the commit before it, `SetValuesToArray` is 74% faster (−75.9% to −71.6%), `ArrayValuesToArray`
  80% (−81.0% to −79.3%) and `HelperChainToArray` 18% (−40.8% to −9.9%).
* **No difference does not mean that there is none.** For 20 of the 39 rows the interval reaches +3% or more, for
  example `StringAppend` (−1.0% to +10.9%), `Constructor3Cached` (−15.3% to +7.3%) and `MapEntriesDestructure` (−15.1%
  to +31.6%).
* **Measured and not built:** a faster lane for a guard such as `if (test) continue;`. The loop with it was already as
  fast as the same loop with `if` and `else`.

The control is `StringDictionarySlim`, which runs no code of the engine: −0.2% (−0.6% to +0.5%) beside the first set and
+0.3% (−1.1% to +1.6%) beside the second. `EmptyLoop` was meant as a second one and is 14% faster. A trace over the
builds in between gives most of that to [#5181](https://github.com/sebastienros/jint/pull/5181), which changed how a
loop finds its variable, so it is a gain and no control.

<details>
<summary>The first set and the two controls: <code>1076a89a55</code> → <code>481b6b67e8</code></summary>

Both commits ran the benchmark project of the later one, in eight rounds with the order of the two exchanged each time.
A round counts for a row only when no other process used more than 0.2 of a core while the row was measured, or 1.0 for
the window of the application that ran the night; "Rounds" says how many counted. The change is the Hodges–Lehmann
middle of the ratios, the interval the 95% interval of the Wilcoxon signed-rank test. Time and allocation are medians.
The two rows marked as local are not part of the repository.

| Row | Change | 95% interval | Rounds | Time | Allocated |
| --- | ---: | ---: | ---: | ---: | ---: |
| `AsyncAwaitBenchmark.AsyncCpuLoop` | −80.0% | −80.4 to −79.5 | 8 | 8.44 ms → 1.69 ms | 2.43 MB → 2.65 KB |
| `ModuleBindingBenchmark.NamespaceReadLoop` | −79.8% | −80.3 to −79.2 | 7 | 22.1 ms → 4.45 ms | 14.6 MB → 75.2 KB |
| `GeneratorBenchmark.GeneratorCpuLoop` | −79.4% | −80.0 to −78.7 | 7 | 8.28 ms → 1.72 ms | 2.43 MB → 5.62 KB |
| `GlobalAccessBenchmarks.GlobalLetLoop` | −75.8% | −76.1 to −75.1 | 6 | 65.9 ms → 15.9 ms | 5.81 MB → 16.7 KB |
| `ClassBenchmark.ConstructDeepInheritance` | −71.8% | −73.0 to −71.3 | 7 | 134 ms → 37 ms | 186 MB → 18.9 MB |
| `ModuleBindingBenchmark.ModuleTopLevelLoop` | −59.6% | −61.1 to −58.6 | 6 | 15.9 ms → 6.41 ms | 27.6 KB → 29.7 KB |
| `ClassBenchmark.PrivateFieldRead` | −53.5% | −54.9 to −52.8 | 7 | 1.07 ms → 497 µs | 512 B → 456 B |
| `ClassBenchmark.PrivateFieldWrite` | −51.6% | −52.4 to −51.1 | 8 | 1.19 ms → 580 µs | 480 B → 424 B |
| `PrototypeChainReadBenchmark.PairedLayoutAbsentRead` | −46.8% | −51.8 to −44.7 | 6 | 2.58 ms → 1.37 ms | 424 B → 424 B |
| `ClosureCallBenchmarks.LargeNestingCall` | −46.7% | −48.1 to −45.3 | 7 | 29.7 ms → 15.7 ms | 76.6 MB → 27.2 MB |
| `PrototypeChainReadBenchmark.ManyInstanceAbsentRead` | −45.9% | −55.3 to −31.2 | 6 | 2.58 ms → 1.31 ms | 424 B → 424 B |
| `PrototypeChainReadBenchmark.AlternatingLayoutAbsentRead` | −45.2% | −52.0 to −34.5 | 6 | 2.58 ms → 1.32 ms | 424 B → 424 B |
| `TypedArrayElementBenchmark.FloatWriteRead` | −42.8% | −44.4 to −41.7 | 6 | 381 µs → 215 µs | 199 KB → 95.3 KB |
| `ClassBenchmark.ConstructSimple` | −41.9% | −44.3 to −38.9 | 6 | 118 ms → 67.5 ms | 113 MB → 73.2 MB |
| `PropertyAllocBenchmark.FactoryWithMethods` | −41.0% | −46.4 to −38.7 | 6 | 1.07 ms → 613 µs | 2.46 MB → 1.63 MB |
| `EventLoopBenchmark.SeparateTaskQueue` | −40.9% | −43.2 to −35.8 | 6 | 883 µs → 520 µs | 717 KB → 606 KB |
| `EventLoopBenchmark.CheckpointWithReactions` | −33.6% | −40.0 to −26.3 | 6 | 798 µs → 528 µs | 714 KB → 606 KB |
| `EventLoopBenchmark.CheckpointBehindATask` | −32.9% | −37.9 to −26.4 | 7 | 713 µs → 522 µs | 715 KB → 606 KB |
| `TypedArrayElementBenchmark.IntWriteRead` | −29.7% | −34.6 to −22.5 | 6 | 842 µs → 580 µs | 211 KB → 137 KB |
| `ElementAccessBenchmark.Write` | −29.0% | −30.8 to −27.7 | 7 | 84.5 ms → 60.3 ms | 30.2 MB → 30.2 MB |
| `RecursionBenchmark.Fib` | −29.0% | −30.2 to −27.0 | 6 | 442 ms → 314 ms | 144 MB → 175 KB |
| `ArgumentsObjectBenchmark.Control` | −29.0% | −31.5 to −27.5 | 7 | 7.46 ms → 5.34 ms | 1.8 MB → 1.6 MB |
| `GeneratorBenchmark.LargeBodyGenerators_500` | −28.2% | −29.9 to −23.5 | 6 | 2.18 ms → 1.55 ms | 1.28 MB → 950 KB |
| `ClassBenchmark.PrivateMethodCall` | −27.0% | −29.3 to −24.7 | 8 | 2.34 ms → 1.71 ms | 512 B → 456 B |
| `AsyncAwaitBenchmark.AwaitInBlock` | −26.7% | −32.6 to −20.4 | 7 | 1.12 ms → 835 µs | 1.38 MB → 876 KB |
| `WriteOddValues`, local row | −26.2% | −33.9 to −15.7 | 6 | 172 µs → 124 µs | 33.3 KB → 424 B |
| `AsyncAwaitBenchmark.AwaitInTry` | −26.1% | −33.1 to −22.0 | 8 | 1.07 ms → 786 µs | 1.43 MB → 876 KB |
| `RecursionBenchmark.DeepSum` | −26.0% | −29.2 to −24.3 | 6 | 197 ms → 144 ms | 176 MB → 128 MB |
| `MathHotPathBenchmarks.SqrtOfSum` | −25.2% | −27.9 to −22.4 | 7 | 161 ns → 120 ns | 129 B → 128 B |
| `AsyncAwaitBenchmark.AwaitChainDepth50` | −24.1% | −27.0 to −22.6 | 7 | 662 µs → 498 µs | 1.24 MB → 707 KB |
| `RecursionBenchmark.Tak` | −23.5% | −25.0 to −21.1 | 6 | 10.9 ms → 8.33 ms | 3.34 MB → 27.1 KB |
| `ColdConstructorBenchmark.ClassCtor_x1000` | −22.3% | −26.3 to −18.6 | 7 | 491 µs → 380 µs | 369 KB → 213 KB |
| `GeneratorBenchmark.InterleavedGenerators_500` | −21.5% | −24.9 to −18.4 | 6 | 1.01 ms → 787 µs | 1.01 MB → 773 KB |
| `SunSpiderBenchmark`, `access-nbody` | −21.4% | −23.3 to −19.6 | 6 | 42.8 ms → 33.2 ms | 23.6 MB → 13.3 MB |
| `AsyncAwaitBenchmark.AwaitResolvedLoop` | −21.3% | −27.5 to −20.0 | 7 | 512 µs → 396 µs | 353 KB → 291 KB |
| `WriteStringKey`, local row | −21.2% | −23.8 to −17.7 | 6 | 87.5 ms → 68.1 ms | 30.2 MB → 30.2 MB |
| `ArgumentsObjectBenchmark.CopyLoop` | −20.7% | −22.2 to −18.9 | 11 | 12 ms → 9.56 ms | 5.77 MB → 4.04 MB |
| `RegExpShapeBenchmark`, `function-replace-g` | −20.7% | −22.4 to −18.7 | 7 | 455 µs → 360 µs | 547 KB → 258 KB |
| `GeneratorBenchmark.SmallGenerators_1000` | −19.8% | −30.1 to −15.8 | 6 | 996 µs → 822 µs | 1.41 MB → 1.04 MB |
| `ClosureCallBenchmarks.CapturedVarReadWrite` | −19.3% | −20.3 to −18.3 | 8 | 32.5 ms → 26.3 ms | 2.74 MB → 2.17 KB |
| `ClosureCallBenchmarks.ParamLocalCall` | −19.0% | −22.7 to −14.8 | 8 | 61.1 ms → 50.3 ms | 11.7 MB → 18 MB |
| `ElementAccessBenchmark.AppendWrite` | −19.0% | −23.2 to −16.0 | 7 | 31.8 ms → 26 ms | 18.8 MB → 18.8 MB |
| `EventLoopBenchmark.ReactionChain` | −16.5% | −19.3 to −14.7 | 7 | 4.91 ms → 4.1 ms | 8.7 MB → 6.26 MB |
| `ObjectAccessBenchmark.UpdateObjectProperty` | −15.5% | −16.3 to −13.6 | 7 | 92.8 ms → 77.9 ms | 60.4 MB → 60.4 MB |
| `SunSpiderBenchmark`, `access-binary-trees` | −15.3% | −19.0 to −11.3 | 6 | 30 ms → 25 ms | 19.2 MB → 7.96 MB |
| `ClassBenchmark.ConstructWithParams` | −14.9% | −18.3 to −9.8 | 7 | 2.64 ms → 2.21 ms | 2.9 MB → 1.15 MB |
| `LoopDispatchBenchmarks.EmptyLoop` | −14.4% | −16.0 to −12.8 | 12 | 1.07 ms → 912 µs | 840 B → 808 B |
| `AsyncAwaitBenchmark.ReturnPromiseFromAsync` | −14.1% | −17.8 to −10.6 | 8 | 1.5 ms → 1.27 ms | 2.7 MB → 2.29 MB |
| `ClosureCallBenchmarks.ManyLocalCall` | −14.1% | −17.1 to −13.3 | 7 | 76.7 ms → 65.2 ms | 2.87 MB → 2.87 MB |
| `AsyncAwaitBenchmark.ThenChain1000` | −11.8% | −14.1 to −8.3 | 7 | 418 µs → 372 µs | 891 KB → 641 KB |
| `PrototypeChainReadBenchmark.TwoClassMethodCall` | −11.8% | −25.4 to −1.7 | 6 | 3.76 ms → 3.26 ms | 456 B → 456 B |
| `ConstrainedExecutionBenchmark.RecursionLimitedCall` | −11.3% | −24.7 to −0.5 | 7 | 198 ms → 174 ms | 30.2 MB → 30.2 MB |
| `PrototypeChainReadBenchmark.ManyInstanceGetterRead` | −11.0% | −24.3 to +2.2 | 6 | 3.24 ms → 2.91 ms | 456 B → 456 B |
| `ClassBenchmark.ReEvaluateClassDeclarations` | −10.8% | −11.9 to −9.7 | 7 | 292 ms → 258 ms | 395 MB → 345 MB |
| `PrototypeChainReadBenchmark.ManyInstanceMethodCall` | −9.1% | −15.0 to −7.1 | 7 | 3.44 ms → 2.99 ms | 456 B → 456 B |
| `ModuleBindingBenchmark.ImportedBindingLoop` | −8.8% | −11.9 to −5.7 | 7 | 8.49 ms → 7.75 ms | 3.01 MB → 3.01 MB |
| `ForOfArrayBenchmark.ForOfDenseArray` | −8.5% | −10.4 to −5.9 | 6 | 38.9 ms → 35.7 ms | 352 KB → 298 KB |
| `GlobalAccessBenchmarks.NestedGlobalReadLoop` | −8.5% | −10.4 to −3.7 | 6 | 21.8 ms → 20.1 ms | 752 B → 544 B |
| `ElementAccessBenchmark.Read` | −7.8% | −9.4 to −6.3 | 7 | 82.6 ms → 76.9 ms | 30.2 MB → 30.2 MB |
| `ObjectAccessBenchmark.WriteObjectProperty` | −7.7% | −16.1 to −4.4 | 6 | 66.9 ms → 61 ms | 30.2 MB → 30.2 MB |
| `LoopDispatchBenchmarks.GuardContinueLoop` | −7.0% | −17.4 to +0.6 | 6 | 12.8 ms → 12 ms | 3.18 KB → 3.01 KB |
| `RegExpShapeBenchmark`, `grouped-alternation-repeat` | −6.4% | −8.7 to −2.0 | 7 | 223 µs → 207 µs | 147 KB → 147 KB |
| `EventLoopBenchmark.ReactionBacklog` | −5.6% | −7.4 to −3.6 | 7 | 3.86 ms → 3.66 ms | 6.94 MB → 6.18 MB |
| `ColdConstructorBenchmark.ClassCtor_x8` | −4.8% | −7.0 to −3.3 | 8 | 11.2 µs → 10.7 µs | 27.6 KB → 26.8 KB |
| `AsyncFunctionExitBenchmark.PlainAsyncFunctionExit_1000` | −4.1% | −12.5 to +3.8 | 7 | 251 µs → 250 µs | 670 KB → 647 KB |
| `MethodCallBenchmark.FreeFunctionCall` | −3.7% | −12.8 to +1.1 | 6 | 167 ms → 159 ms | 30.2 MB → 30.2 MB |
| `TypedArrayElementBenchmark.DataViewMixed` | −3.4% | −10.4 to +3.9 | 6 | 542 µs → 520 µs | 211 KB → 195 KB |
| `MethodCallBenchmark.MethodCallThis` | −2.8% | −20.9 to +5.9 | 6 | 241 ms → 230 ms | 30.2 MB → 30.2 MB |
| `LoopDispatchBenchmarks.IfChainLoop` | −2.1% | −8.2 to +8.2 | 6 | 21.4 ms → 21.2 ms | 4.43 MB → 4.43 MB |
| `RegExpShapeBenchmark`, `uprop-match-g` | −1.4% | −3.4 to +2.1 | 7 | 58.8 µs → 57.3 µs | 472 B → 480 B |
| `PromiseCombinatorBenchmark.All` | −1.1% | −2.7 to +2.4 | 6 | 5.16 ms → 5.14 ms | 9.89 MB → 9.5 MB |
| `PropertyAllocBenchmark.Constructor3Cached` | −1.1% | −15.3 to +7.3 | 6 | 79.4 ms → 80.8 ms | 68.4 MB → 28.7 MB |
| `SunSpiderBenchmark`, `regexp-dna` | −0.6% | −2.3 to +1.9 | 6 | 5.7 ms → 5.67 ms | 16 MB → 16 MB |
| `PropertyDeleteChurnBenchmark.ScriptDeleteReAdd` | −0.4% | −12.3 to +9.4 | 6 | 284 µs → 279 µs | 73.4 KB → 73.3 KB |
| `ConstrainedExecutionBenchmark.UnlimitedCall` | −0.3% | −11.8 to +8.4 | 8 | 170 ms → 171 ms | 30.2 MB → 30.2 MB |
| `RegExpColdCompileBenchmark`, `classes-i` | −0.3% | −0.8 to +0.2 | 7 | 696 µs → 692 µs | 585 KB → 576 KB |
| `RegExpFreshEngineBenchmark.FreshEngineSource` | −0.2% | −4.6 to +3.2 | 6 | 26.1 µs → 25.8 µs | 36 KB → 36 KB |
| `AsyncAwaitBenchmark.MicrotaskFanout` | −0.2% | −3.8 to +5.2 | 7 | 488 µs → 485 µs | 891 KB → 844 KB |
| `DictionaryBenchmark.StringDictionarySlim` | −0.2% | −0.6 to +0.5 | 14 | 215 ns → 214 ns | 696 B → 696 B |
| `EventLoopBenchmark.CheckpointWithNothingToRun` | −0.1% | −2.1 to +1.6 | 7 | 185 µs → 186 µs | 301 KB → 301 KB |
| `RegExpExecLoopBenchmark.NamedGroupsAccess` | −0.1% | −2.4 to +4.2 | 7 | 188 µs → 188 µs | 374 KB → 374 KB |
| `DromaeoBenchmark.ObjectRegExp` | +0.7% | −1.0 to +2.8 | 7 | 37.4 ms → 38 ms | 58 MB → 58 MB |
| `LoopDispatchBenchmarks.CounterAdd` | +1.0% | −0.2 to +2.9 | 7 | 2.01 ms → 2.04 ms | 840 B → 808 B |
| `MathHotPathBenchmarks.Warm_Abs` | +2.6% | −1.2 to +6.4 | 6 | 112 ns → 115 ns | 96 B → 104 B |
| `LoopDispatchBenchmarks.StringAppend` | +8.2% | −1.0 to +10.9 | 6 | 2.62 ms → 2.86 ms | 208 KB → 208 KB |
| `JsonJsBenchmark.ParseVaryingNamesInFullTree` | +11.9% | +7.0 to +13.1 | 6 | 96.8 µs → 107 µs | 73.9 KB → 207 KB |

</details>

<details>
<summary>The second set and the two controls: the same commits</summary>

Measured like the first set, on other builds of the two commits, with exactly six counted rounds for each row. A row
that was slower by 3% or more got eight rounds more, and those alone decide: that is the +28% of `SetValuesToArray`
above.

| Row | Change | 95% interval | Time | Allocated |
| --- | ---: | ---: | ---: | ---: |
| `EvalCacheBenchmarks.EvalTwoSourcesAcrossEngines` | −81.2% | −84.2 to −80.7 | 27.8 µs → 5.28 µs | 44.6 KB → 16.4 KB |
| `EvalCacheBenchmarks.NewFunctionTwoSourcesInTurn` | −78.9% | −79.3 to −78.4 | 405 µs → 84.5 µs | 466 KB → 46.4 KB |
| `DromaeoBenchmark.ObjectString`, modern | −40.3% | −41.7 to −38.1 | 31.8 ms → 19.5 ms | 17.5 MB → 17.5 MB |
| `DromaeoBenchmark.ObjectArray`, modern | −37.3% | −39.9 to −35.3 | 12.7 ms → 7.85 ms | 5.89 MB → 5.9 MB |
| `SunSpiderBenchmark`, `access-nsieve` | −30.4% | −35.4 to −27.7 | 41.6 ms → 28.9 ms | 15.6 MB → 7.27 MB |
| `IterationBenchmark.TypedArrayIteration` | −27.5% | −29.3 to +5.7 | 60.5 µs → 43.6 µs | 94.7 KB → 776 B |
| `SunSpiderBenchmark`, `access-fannkuch` | −25.6% | −27.1 to −23.8 | 135 ms → 100 ms | 114 KB → 111 KB |
| `IterationBenchmark.MapValuesIteration` | −23.7% | −29.7 to −10.8 | 54.6 µs → 37.7 µs | 94.7 KB → 768 B |
| `IterationBenchmark.StringIteration` | −23.2% | −25.5 to −21.1 | 54.5 µs → 41.7 µs | 94.7 KB → 720 B |
| `SunSpiderBenchmark`, `controlflow-recursive` | −22.4% | −25.6 to −0.1 | 47.3 ms → 36.6 ms | 16.6 MB → 3.91 MB |
| `SunSpiderBenchmark`, `3d-morph` | −20.5% | −23.0 to −18.6 | 44.9 ms → 36.3 ms | 27.5 MB → 22.5 MB |
| `IterationBenchmark.SetIteration` | −20.3% | −29.6 to −19.3 | 47 µs → 37.5 µs | 94.7 KB → 768 B |
| `SunSpiderBenchmark`, `string-unpack-code` | −19.3% | −27.2 to −15.5 | 30.7 ms → 25.1 ms | 22.5 MB → 12.7 MB |
| `SunSpiderBenchmark`, `crypto-aes` | −18.2% | −20.1 to −16.2 | 37.9 ms → 30.8 ms | 4.38 MB → 4.36 MB |
| `DromaeoBenchmark.Cube`, modern | −17.8% | −23.4 to −14.2 | 4.6 ms → 3.82 ms | 1.35 MB → 1.29 MB |
| `LoopDispatchBenchmarks.EmptyLoop` | −16.3% | −17.3 to −10.6 | 1.04 ms → 927 µs | 840 B → 808 B |
| `DromaeoBenchmark.ObjectRegExp`, modern | −15.6% | −16.7 to −12.6 | 42.5 ms → 36.7 ms | 57.9 MB → 57.9 MB |
| `DromaeoBenchmark.StringBase64`, modern | −15.5% | −21.6 to −10.2 | 17 ms → 14.3 ms | 1.24 MB → 1.24 MB |
| `SunSpiderBenchmark`, `3d-cube` | −14.0% | −15.1 to +4.2 | 28.7 ms → 24.7 ms | 5.42 MB → 5.03 MB |
| `DromaeoBenchmark.Cube`, classic | −14.0% | −20.2 to −8.6 | 4.33 ms → 3.77 ms | 1.45 MB → 1.29 MB |
| `LoopDispatchBenchmarks.ModuloEqualTest` | −13.5% | −17.9 to −6.3 | 1.79 ms → 1.47 ms | 808 B → 776 B |
| `EvalExecutionBenchmarks.EvalFreshEngine` | −13.1% | −20.3 to +15.8 | 377 µs → 336 µs | 110 KB → 108 KB |
| `SunSpiderBenchmark`, `math-cordic` | −12.1% | −14.7 to −8.7 | 60.2 ms → 52.9 ms | 6.19 MB → 6.19 MB |
| `SunSpiderBenchmark`, `math-spectral-norm` | −11.7% | −15.4 to −2.0 | 27.7 ms → 25.2 ms | 3.94 MB → 3.94 MB |
| `SunSpiderBenchmark`, `crypto-sha1` | −8.9% | −14.3 to +2.0 | 29.5 ms → 27 ms | 9.04 MB → 8.9 MB |
| `IterationBenchmark.SetDestructure` | −8.3% | −16.7 to +0.9 | 209 µs → 188 µs | 368 KB → 180 KB |
| `SunSpiderBenchmark`, `string-tagcloud` | −8.3% | −10.9 to −5.8 | 27.1 ms → 25 ms | 15.8 MB → 15.8 MB |
| `SunSpiderBenchmark`, `bitops-bits-in-byte` | −8.2% | −13.0 to −5.6 | 41.6 ms → 38 ms | 40 KB → 39.6 KB |
| `SunSpiderBenchmark`, `bitops-3bit-bits-in-byte` | −8.1% | −11.0 to −4.2 | 37.5 ms → 34.8 ms | 44.5 KB → 44.2 KB |
| `SunSpiderBenchmark`, `crypto-md5` | −7.5% | −10.4 to −4.5 | 30.5 ms → 28.9 ms | 11.3 MB → 10.9 MB |
| `SunSpiderBenchmark`, `3d-raytrace` | −7.0% | −11.3 to +9.5 | 49.5 ms → 45.7 ms | 10.2 MB → 10.1 MB |
| `DromaeoBenchmark.CoreEval`, classic | −6.3% | −9.8 to +0.6 | 1.63 ms → 1.53 ms | 261 KB → 258 KB |
| `SunSpiderBenchmark`, `date-format-tofte` | −6.0% | −7.2 to −4.8 | 30.8 ms → 29 ms | 14.1 MB → 13.7 MB |
| `IterationBenchmark.MapEntriesDestructure` | −5.9% | −15.1 to +31.6 | 133 µs → 124 µs | 337 KB → 243 KB |
| `SunSpiderBenchmark`, `bitops-nsieve-bits` | −5.3% | −8.9 to −1.7 | 53.6 ms → 50.6 ms | 26 MB → 26 MB |
| `GlobalAccessBenchmarks.GlobalUpdateLoop` | −5.1% | −8.3 to −3.8 | 49.3 ms → 47.4 ms | 280 B → 160 B |
| `SunSpiderBenchmark`, `string-validate-input` | −5.0% | −7.0 to +0.1 | 18 ms → 17.1 ms | 10.3 MB → 10.3 MB |
| `SunSpiderBenchmark`, `math-partial-sums` | −4.9% | −6.9 to −2.8 | 32.5 ms → 31 ms | 19.1 MB → 19.1 MB |
| `SunSpiderBenchmark`, `string-fasta` | −4.2% | −7.4 to −0.5 | 45.6 ms → 44.6 ms | 9.32 MB → 9.32 MB |
| `SunSpiderBenchmark`, `string-base64` | −3.8% | −8.2 to +2.2 | 23.1 ms → 21.1 ms | 1.95 MB → 1.95 MB |
| `DromaeoBenchmark.CoreEval`, modern | −3.8% | −6.7 to +0.0 | 1.6 ms → 1.52 ms | 260 KB → 260 KB |
| `DromaeoBenchmark.ObjectString`, classic | −3.2% | −10.5 to +4.6 | 22.1 ms → 21.8 ms | 17.7 MB → 17.7 MB |
| `DromaeoBenchmark.ObjectArray`, classic | −2.8% | −12.7 to +2.5 | 8.82 ms → 8.77 ms | 5.89 MB → 5.89 MB |
| `SunSpiderBenchmark`, `date-format-xparb` | −2.6% | −5.2 to +0.0 | 21.8 ms → 21.3 ms | 6.18 MB → 6.18 MB |
| `SunSpiderBenchmark`, `bitops-bitwise-and` | −1.5% | −4.9 to +22.2 | 29.4 ms → 28.6 ms | 18 MB → 18 MB |
| `ElementAccessBenchmark.CharAtRead` | −1.1% | −15.9 to +2.7 | 1.13 ms → 1.15 ms | 2.42 KB → 2.42 KB |
| `DictionaryBenchmark.StringDictionarySlim` | +0.2% | −2.5 to +4.8 | 214 ns → 216 ns | 696 B → 696 B |
| `DromaeoBenchmark.StringBase64`, classic | +0.9% | −6.7 to +7.6 | 14.1 ms → 14.3 ms | 1.24 MB → 1.24 MB |
| `IteratorToArrayBenchmark.SetValuesToArray` | +26.3% | +15.1 to +74.7 | 1.93 ms → 2.27 ms | 9.96 MB → 9.96 MB |

</details>

## Web API rows

The opt-in WHATWG web APIs under `Jint/WebApi/` shipped with a strict no-cost-when-off discipline —
nothing is installed unless `Options.WebApi.Features` names it, and a default engine is byte-for-byte
the engine it was before they existed. That half was measured. The other half, what the surface costs
a host that *does* switch it on, had nothing tracking it release to release. These rows are that.

Run the whole category:

```
dotnet run -c Release -f net10.0 --project Jint.Benchmark -- --allCategories WebApi
```

Unlike the comparison suite, these rows load no files, so it does not matter which directory you run
them from. As everywhere else here, set `JINT_BENCH_MODE=gate` before quoting any number in a PR.

### Check the rows before measuring them

```
dotnet run -c Release -f net10.0 --project Jint.Benchmark -- --smoke-webapi
```

This runs every web-API class's `[GlobalSetup]` and then each of its rows three times, and reports
pass/fail per class in a few seconds. It measures nothing. Two failures it is there to catch, both of
which otherwise surface half an hour into a benchmark session:

* a row's script throwing — a built-in that moved, or a row asking for the wrong feature flag;
* a row that works once and **drifts afterwards**. Every deterministic row records what its own first
  run produced and compares every later run against it, because BenchmarkDotNet will happily average
  an operation that is doing more work each time it runs — state accumulating on the row's engine, a
  queue that is never emptied, a buffer that was detached last time and is not now. That check can
  only bite from the second operation onwards, which is why the smoke mode runs each row more than
  once.

### Which rows cover which feature

| Class | `WebApiFeatures` | Source | Rows |
| --- | --- | --- | --- |
| `WebApiUrlBenchmark` | `Url` | `Url/` | `ParseAbsolute`, `ParseRelative`, `ReadComponents`, `MutateAndSerialize`, `SearchParamsMutate`, `SearchParamsIterate` |
| `WebApiEncodingBenchmark` | `Encoding` | `Encoding/` | `RoundTripSmall`, `RoundTripLarge`, `DecodeStreaming`, `EncodeIntoSmall` |
| `WebApiStructuredCloneBenchmark` | `StructuredClone` | `StructuredClone/` | `CloneFlat`, `CloneNested`, `CloneTransfer` |
| `WebApiFetchObjectModelBenchmark` | `Fetch` (implies `Events`, `Url`, `Files`) | `Fetch/` | `HeadersAppendAndIterate`, `RequestConstruction`, `ResponseConstruction`, `RequestClone` |
| `WebApiStreamsBenchmark` | `Streams` | `Streams/` | `PumpWithReader`, `PumpWithAsyncIteration`, `PipeToSink`, `PipeThroughTransform` |
| `WebApiTimerBenchmark` | `Timers` | `Timers/` | `ScheduleAndCancel`, `FanOutFiring`, `IntervalFiring` |
| `EventLoopBenchmark` | `Messaging`, and `IndexedDb` for `SeparateTaskQueue` | `Jint/Runtime/EventLoop.cs` | `ReactionChain`, `ReactionBacklog`, `CheckpointWithReactions`, `CheckpointBehindATask`, `CheckpointWithNothingToRun`, `SeparateTaskQueue`, control `PlainCalls` |
| `WebApiStorageBenchmark` | `Storage` | `Storage/` | `GetItem`, `NamedProperty`, `MapGet` |
| `WebApiCryptoBenchmark` | `Crypto` | `Crypto/` | `RandomValuesSmall`, `RandomValuesLarge`, `RandomUuid` |
| `WebApiSubtleCryptoBenchmark` | `Crypto` | `Crypto/` | `DigestSha256`, `HmacSign`, `HmacVerify`, `RsaVerify`, `EcdsaVerify`, `AesGcmEncrypt` |

The `crypto.subtle` rows are the operations an embedder runs per request rather than a tour of the
interface — HS256 signing and verification, RS256 and ES256 token validation against fixed imported
keys, and AES-GCM-128 sealing — all over the same 115-byte JWS signing input, so they differ by
algorithm and by nothing else. Each measures **one call and its settlement**: the script is a single
`crypto.subtle` call and the row unwraps the promise it returns host-side, which costs no event-loop
turn (the operations are synchronous CPU work and the promise is already fulfilled) but does put the
host-side unwrap ceremony inside the number. Keys are imported in `[GlobalSetup]`, on the row's own
engine, and never in the measured script.

**No row covers `Console`, `Base64`, `Performance`, `Files`, `Navigator` or `Scheduler` yet**, and
`Events` is only reached incidentally, through the `AbortSignal` every `Request` carries. A PR
touching one of those has nothing here to move, and saying so is the point of this paragraph — the
alternative is a contributor running the category, seeing it flat, and reading that as evidence.

Three properties of these rows are load-bearing and should survive any edit to them:

* **One engine per row, warmed with that row's own workload and nothing else** — see
  `IsolatedScript`'s doc comment for the measurement defect that rule exists to prevent. It matters
  more here than elsewhere, because these globals are installed lazily and one row's touch is what
  materializes them.
* **Each engine carries only its own feature**, never `WebApiFeatures.Default`, so a change to one
  feature cannot move another feature's rows through shared installation cost.
* **The timer rows drive a manual `TimeProvider`.** On `TimeProvider.System` every `setTimeout` would
  pay a real clock read and a row whose timers fire would be measuring how long the machine took to
  reach a wall-clock instant. Nothing in these rows sleeps, waits or opens a socket — including the
  fetch rows, which build `Request`/`Response`/`Headers` and never call `fetch`.

### The pre-release regression pass

Seven rows are the ones to run alongside SunSpider and Dromaeo before a release — one per feature
area, each chosen as the row a regression in its area reaches first:

```
dotnet run -c Release -f net10.0 --project Jint.Benchmark -- --filter "*WebApiUrlBenchmark.ParseAbsolute" "*WebApiUrlBenchmark.SearchParamsMutate" "*WebApiEncodingBenchmark.RoundTripSmall" "*WebApiStructuredCloneBenchmark.CloneNested" "*WebApiFetchObjectModelBenchmark.RequestConstruction" "*WebApiStreamsBenchmark.PumpWithReader" "*WebApiTimerBenchmark.FanOutFiring"
```

* `WebApiUrlBenchmark.ParseAbsolute` — the URL parser is the largest hand-written state machine in
  the subtree, and `Request` construction runs it too.
* `WebApiUrlBenchmark.SearchParamsMutate` — the other half of `Url/`: the list, its serializer and
  the URL-object update the setters trigger.
* `WebApiEncodingBenchmark.RoundTripSmall` — dominated by per-call ceremony (WebIDL argument
  conversion, result-view allocation), which is the cost every one of these APIs shares, so it is the
  row a change to that shared layer moves.
* `WebApiStructuredCloneBenchmark.CloneNested` — the deepest recursive algorithm in the subtree, over
  a graph carrying a `Map`, a `Set`, a `Date`, a `RegExp`, a typed array and a cycle.
* `WebApiFetchObjectModelBenchmark.RequestConstruction` — one row crossing URL parsing, header-init
  conversion, body extraction and `AbortSignal` creation.
* `WebApiStreamsBenchmark.PumpWithReader` — promise and job-queue traffic, 256 chunks' worth.
* `WebApiTimerBenchmark.FanOutFiring` — the event loop's timer promotion, 500 timers per operation.

The last two are worth running for a change to the **engine's own** event loop as well, not only for
one under `Jint/WebApi/`: they are the densest promise-and-job workloads in the suite.

No baseline table is published here yet. The first `JINT_BENCH_MODE=gate` run of a release cycle
establishes one, and a number measured before that has nothing to be compared against.
