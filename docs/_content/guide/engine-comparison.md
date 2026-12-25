---
title: "Engine comparison"
description: "How fast Jint is next to other JavaScript engines for .NET."
---
:::note[Benchmark snapshot]
These results are for Jint 4.16.0, not for the Jint 5 preview.
:::

- **Short scripts:** Jint is the fastest of all on five workloads: small scripts, evaluation and regular expressions.
- **Managed engines:** Jint is the fastest on 10 of 12 script workloads. YantraJS wins the other two, which compute
  long enough to repay its compilation.
- **Long loops:** V8 is the fastest on most of them.
- **Memory:** Jint allocates the least managed memory on 10 of 12 script workloads.
- **Calls into .NET:** Jint is 3.4 to 11.2 times as fast as ClearScript.

Measure your own scripts and host objects before you choose. Standards support, limits, deployment and the host API
can matter more than speed.

## Compared engines

| Engine | Description |
| --- | --- |
| [Jint](https://github.com/sebastienros/jint) | A fully managed tree-walking interpreter that executes prepared JavaScript syntax trees in-process. |
| [NiL.JS](https://github.com/nilproject/NiL.JS) | A managed interpreter with an optimizing pass over its JavaScript syntax tree. |
| [Okojo](https://github.com/akeit0/okojo) | A managed engine that compiles JavaScript to bytecode and executes it on a virtual machine. |
| [YantraJS](https://github.com/yantrajs/yantra) | A managed compiler that emits .NET IL, which the CLR then compiles to native code. |
| [ClearScript with V8](https://github.com/ClearFoundry/ClearScript) | A .NET binding to V8, Google's native multi-tier optimizing JavaScript JIT. |

Interpreters start quickly. Compilers need more time to prepare the code, and then run hot loops faster.

## Script execution results

Mean time in microseconds; lower is better. The colors rank the engines in each row. Results that are statistically
tied share a color.

<div class="benchmark-rank-legend" aria-label="Benchmark rank color scale">
  <span><span class="benchmark-rank-swatch benchmark-rank-1"></span>Fastest</span>
  <span><span class="benchmark-rank-swatch benchmark-rank-2"></span>Second</span>
  <span><span class="benchmark-rank-swatch benchmark-rank-3"></span>Third</span>
  <span><span class="benchmark-rank-swatch benchmark-rank-4"></span>Fourth</span>
  <span><span class="benchmark-rank-swatch benchmark-rank-5"></span>Slowest</span>
</div>

| Workload | Jint prepared | NiL.JS | Okojo prepared | YantraJS | V8 compiled |
| --- | ---: | ---: | ---: | ---: | ---: |
| Minimal script | <span class="benchmark-result benchmark-rank-1">1.094</span> | <span class="benchmark-result benchmark-rank-2">2.883</span> | <span class="benchmark-result benchmark-rank-5">1,154.071</span> | <span class="benchmark-result benchmark-rank-3">126.579</span> | <span class="benchmark-result benchmark-rank-4">379.509</span> |
| Expression evaluation | <span class="benchmark-result benchmark-rank-1">4.651</span> | <span class="benchmark-result benchmark-rank-2">25.992</span> | <span class="benchmark-result benchmark-rank-5">1,437.314</span> | <span class="benchmark-result benchmark-rank-3">129.352</span> | <span class="benchmark-result benchmark-rank-4">374.891</span> |
| LINQ-style JavaScript | <span class="benchmark-result benchmark-rank-1">68.403</span> | <span class="benchmark-result benchmark-rank-4">3,865.936</span> | <span class="benchmark-result benchmark-rank-5">5,912.862</span> | <span class="benchmark-result benchmark-rank-2">316.724</span> | <span class="benchmark-result benchmark-rank-3">462.290</span> |
| Dromaeo core evaluation | <span class="benchmark-result benchmark-rank-1">886.665</span> | <span class="benchmark-result benchmark-rank-3">1,382.077</span> | <span class="benchmark-result benchmark-rank-5">6,731.548</span> | <span class="benchmark-result benchmark-rank-4">4,839.609</span> | <span class="benchmark-result benchmark-rank-2">933.105</span> |
| Array stress | <span class="benchmark-result benchmark-rank-2">2,212.058</span> | <span class="benchmark-result benchmark-rank-4">4,845.159</span> | <span class="benchmark-result benchmark-rank-5">5,546.651</span> | <span class="benchmark-result benchmark-rank-3">2,815.214</span> | <span class="benchmark-result benchmark-rank-1">2,035.717</span> |
| Dromaeo 3D cube | <span class="benchmark-result benchmark-rank-3">4,607.760</span> | <span class="benchmark-result benchmark-rank-5">7,095.742</span> | <span class="benchmark-result benchmark-rank-4">6,826.450</span> | <span class="benchmark-result benchmark-rank-2">2,299.281</span> | <span class="benchmark-result benchmark-rank-1">1,361.995</span> |
| JSON parsing | <span class="benchmark-result benchmark-rank-2">16,243.839</span> | <span class="benchmark-result benchmark-rank-5">126,595.546</span> | <span class="benchmark-result benchmark-rank-4">24,871.608</span> | <span class="benchmark-result benchmark-rank-3">24,030.128</span> | <span class="benchmark-result benchmark-rank-1">7,465.707</span> |
| Dromaeo object arrays | <span class="benchmark-result benchmark-rank-2">14,574.726</span> | <span class="benchmark-result benchmark-rank-5">52,137.758</span> | <span class="benchmark-result benchmark-rank-4">40,069.776</span> | <span class="benchmark-result benchmark-rank-3">26,468.928</span> | <span class="benchmark-result benchmark-rank-1">13,511.360</span> |
| Dromaeo regular expressions | <span class="benchmark-result benchmark-rank-1">71,958.764</span> | <span class="benchmark-result benchmark-rank-3">538,262.653</span> | <span class="benchmark-result benchmark-rank-5">1,873,094.293</span> | <span class="benchmark-result benchmark-rank-4">727,779.264</span> | <span class="benchmark-result benchmark-rank-2">105,206.432</span> |
| Dromaeo object strings | <span class="benchmark-result benchmark-rank-2">38,511.691</span> | <span class="benchmark-result benchmark-rank-4">143,285.835</span> | <span class="benchmark-result benchmark-rank-3">55,635.516</span> | <span class="benchmark-result benchmark-rank-5">176,114.896</span> | <span class="benchmark-result benchmark-rank-1">5,837.141</span> |
| Dromaeo Base64 strings | <span class="benchmark-result benchmark-rank-2">16,717.857</span> | <span class="benchmark-result benchmark-rank-4">32,092.329</span> | <span class="benchmark-result benchmark-rank-3">30,042.911</span> | <span class="benchmark-result benchmark-rank-5">35,415.762</span> | <span class="benchmark-result benchmark-rank-1">1,697.677</span> |
| Stopwatch | <span class="benchmark-result benchmark-rank-3">85,204.309</span> | <span class="benchmark-result benchmark-rank-5">209,122.986</span> | <span class="benchmark-result benchmark-rank-4">155,504.922</span> | <span class="benchmark-result benchmark-rank-2">56,498.545</span> | <span class="benchmark-result benchmark-rank-1">14,161.990</span> |

Each engine uses its cached form where it has one: `Prepared<Script>` for Jint, a parsed program for Okojo, and a
compiled `V8Script` on a shared runtime for ClearScript. Every run gets a new engine or context.

## Script-to-host interop results

The same scripts call methods, read properties, pass strings and walk through an `int[]` of the host. Mean time in
microseconds; lower is better.

| Workload | Jint | NiL.JS | YantraJS | V8 FastProxy | V8 reflection |
| --- | ---: | ---: | ---: | ---: | ---: |
| Collection traversal | <span class="benchmark-result benchmark-rank-1">1,251.0</span> | <span class="benchmark-result benchmark-rank-1">1,242.7</span> | <span class="benchmark-result benchmark-rank-3">3,685.3</span> | <span class="benchmark-result benchmark-rank-4">8,779.5</span> | <span class="benchmark-result benchmark-rank-5">11,691.8</span> |
| Method calls | <span class="benchmark-result benchmark-rank-2">1,440.0</span> | <span class="benchmark-result benchmark-rank-1">1,172.2</span> | <span class="benchmark-result benchmark-rank-3">2,102.4</span> | <span class="benchmark-result benchmark-rank-4">5,457.7</span> | <span class="benchmark-result benchmark-rank-5">16,108.5</span> |
| Property access | <span class="benchmark-result benchmark-rank-2">1,489.8</span> | <span class="benchmark-result benchmark-rank-3">1,702.0</span> | <span class="benchmark-result benchmark-rank-1">1,451.9</span> | <span class="benchmark-result benchmark-rank-4">5,111.8</span> | <span class="benchmark-result benchmark-rank-5">12,875.7</span> |
| String passing | <span class="benchmark-result benchmark-rank-1">522.4</span> | <span class="benchmark-result benchmark-rank-3">769.8</span> | <span class="benchmark-result benchmark-rank-2">577.5</span> | <span class="benchmark-result benchmark-rank-4">2,961.1</span> | <span class="benchmark-result benchmark-rank-5">5,263.2</span> |

ClearScript has two columns: its ordinary host objects, which use reflection, and FastProxy, where you register each
member. It has to cross from managed to native code for every call. Okojo is missing because the measured version has
no public way to enable CLR access.

## How it was measured

| | |
| --- | --- |
| Versions | Jint 4.16.0, NiL.JS 2.6.1722, Okojo 0.1.2-preview.1, YantraJS.Core 1.2.422, Microsoft.ClearScript.V8 7.5.1 |
| Machine | AMD Ryzen 9 5950X, .NET 10.0.11, otherwise idle |
| Tool | BenchmarkDotNet, all engines in one session |
| Scripts | The same source for every engine, in strict mode |
| Date | August 13, 2026 |

Compare times only within a table. The memory of V8 itself is not in the allocation figures, and V8 also compiles and
collects garbage on other threads.

The [complete report](https://github.com/sebastienros/jint/blob/main/Jint.Benchmark/README.md) has the deviations,
allocations, setup of each engine, older results and the commands to repeat it. To make your own scripts faster, see
[Performance](performance.md).
