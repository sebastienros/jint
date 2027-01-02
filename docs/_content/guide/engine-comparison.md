---
title: "Engine comparison"
description: "How fast Jint is next to other JavaScript engines for .NET."
---
{%- assign scripts = comparison.groups[0] %}
{% if comparison.practice %}
:::caution[Practice run]
These numbers only show the layout of the page.
:::
{% endif %}
<div class="bench-tiles">
{%- for tile in comparison.tiles %}
<div class="bench-tile"><strong>{{ tile.value }}</strong><span>{{ tile.label }}</span><small>{{ tile.detail }}</small></div>
{%- endfor %}
</div>

{% for finding in comparison.findings %}- {{ finding | raw }}
{% endfor %}
Measure your own scripts and host objects before you choose. Standards support, limits, deployment and the host API
can matter more than speed.

## The scripts at a glance

Each cell says how an engine compares with Jint 5 on that script.

<div class="bench-legend"><span><i class="bench-tone--ahead-3"></i>10 times slower than Jint 5, or more</span><span><i class="bench-tone--ahead-2"></i>2 times slower</span><span><i class="bench-tone--ahead-1"></i>slower</span><span><i class="bench-tone--same"></i>within 10%</span><span><i class="bench-tone--behind-1"></i>faster</span><span><i class="bench-tone--behind-2"></i>2 times faster</span><span><i class="bench-tone--behind-3"></i>10 times faster, or more</span></div>

<table class="bench-matrix"><thead><tr><th>Script</th>{% for name in scripts.columns %}<th>{{ name }}</th>{% endfor %}</tr></thead><tbody>
{%- for script in scripts.scripts %}
<tr><th scope="row">{{ script.title }}</th>{% for cell in script.engines %}<td class="bench-tone--{{ cell.tone }}">{% if cell.engine == "Jint" %}{{ cell.time }}{% else %}{{ cell.comparison }}{% if cell.wrong %}*{% endif %}{% endif %}</td>{% endfor %}</tr>
{%- endfor %}
</tbody></table>

\* The engine gets a wrong result. The card of the script below says what is wrong.

## Scripts

{{ scripts.text }} Shorter is faster. Each card has its own scale.

<div class="bench-legend"><span><i class="bench-key--jint"></i>Jint 5</span><span><i class="bench-key--jint4x"></i>Jint 4.x</span><span><i class="bench-key--other"></i>Other engines without native code</span><span><i class="bench-key--native"></i>V8, native</span></div>

{% include "comparison", area: "scripts" %}

## The first run

{{ comparison.groups[1].text }} [Prepare a script](performance.md) that runs more than once, and only its first run
costs this.

{% include "comparison", area: "first" %}

## Scripts that use .NET objects

{{ comparison.groups[2].text }} ClearScript has two bars: ordinary host objects, and FastProxy, where you register each
member. Okojo is missing because the measured version has no public way to use .NET objects.

{% include "comparison", area: "interop" %}

## .NET calls a function

{{ comparison.groups[3].text }}

{% include "comparison", area: "calls" %}

## Memory

What the engines without native code allocate for each script. The memory of V8 is native and cannot be measured the same way.

<table class="bench-matrix"><thead><tr><th>Script</th>{% for cell in scripts.scripts[0].engines %}{% if cell.managed %}<th>{{ cell.name }}</th>{% endif %}{% endfor %}</tr></thead><tbody>
{%- for script in scripts.scripts %}
<tr><th scope="row">{{ script.title }}</th>{% for cell in script.engines %}{% if cell.managed %}<td{% if cell.engine == "Jint" %} class="bench-tone--jint"{% endif %}>{% if cell.time %}{{ cell.allocated }}{% else %}cannot run{% endif %}</td>{% endif %}{% endfor %}</tr>
{%- endfor %}
</tbody></table>

{% if comparison.aot %}
## Native AOT

{{ comparison.groups[4].text }}

{% include "comparison", area: "aot-start" %}

{{ comparison.groups[5].text }}

{% include "comparison", area: "aot-speed" %}

These engines are missing:

{% for reason in comparison.aot.missing %}- {{ reason | raw }}
{% endfor %}
What a .NET application has to do for its own types is on the page about [Native AOT](../reference/native-aot.md).
{% endif %}
## What each engine can do

| | Jint 5 | NiL.JS | Okojo | YantraJS | V8 (ClearScript) |
| --- | --- | --- | --- | --- | --- |
| .NET | .NET Framework 4.7.2, .NET 10 | .NET Framework 4.6.1, .NET 8 | .NET 10 | .NET Standard 2.0, .NET 8 | .NET Framework 4.6.2, .NET 5 |
| Native library | No | No | No | No | One for each platform |
| Language | [99.9% of test262](../reference/ecmascript.md) | ES2015 | Without direct `eval`, `with` and legacy features | Strict mode only | As in Chrome |
| `Intl`, `Temporal` | Both | Neither | `Intl` | Part of `Intl` | `Intl` |
| .NET objects | [Any](clr-interop.md) | Any | In a package of its own | Any | Any |
| ES modules | [Yes](modules.md) | Yes | Yes | Yes, and CommonJS | Yes, and CommonJS |
| Limits | [Time, statements, memory, recursion](constraints.md) | Time | Time, instructions | None found | Memory and stack; the host can interrupt |
| Debugger | [API and Chrome DevTools](debugging.md) | A callback for each statement | API | In progress | Chrome DevTools |
| Web APIs, such as `fetch` | [Opt-in](web-apis.md) | No | In a package of its own | Timers, simple `fetch` | No |
| Native AOT | [Yes](../reference/native-aot.md) | Most scripts fail | Yes | No | Yes |
| License | BSD-2-Clause | BSD-3-Clause | MIT | Apache-2.0 | MIT |

The .NET versions are the oldest that each engine supports. The rows come from the documentation of the engines at the
measured versions; the rows for `Intl`, `Temporal` and Native AOT were tried out. The percentage is of the
[test262](https://github.com/tc39/test262) cases that Jint runs.

Jint 4.x is like Jint 5 in this table, but it also runs on .NET Framework 4.6.2 and has no Web APIs and no connection to
Chrome DevTools.

## How each engine runs code

| Engine | How it runs JavaScript |
| --- | --- |
| [Jint](https://github.com/sebastienros/jint) 5 and 4.x | Interprets the syntax tree |
| [NiL.JS](https://github.com/nilproject/NiL.JS) | Interprets an optimized syntax tree |
| [Okojo](https://github.com/akeit0/okojo) | Interprets bytecode |
| [YantraJS](https://github.com/yantrajs/yantra) | Compiles to .NET code |
| [V8](https://v8.dev/) through [ClearScript](https://github.com/ClearFoundry/ClearScript) | Native: interprets bytecode, and compiles hot functions to machine code |

Interpreters start quickly. Compilers need more time to prepare the code, and then run hot loops faster.

## How it was measured

| | |
| --- | --- |
| Jint | 5 at commit [{{ comparison.jint.commit }}](https://github.com/sebastienros/jint/commit/{{ comparison.jint.commit }}), 4.x at commit [{{ comparison.jint4x.commit }}](https://github.com/sebastienros/jint/commit/{{ comparison.jint4x.commit }}) ({{ comparison.jint4x.version }}) |
| Other engines | NiL.JS {{ comparison.versions.niljs }}, Okojo {{ comparison.versions.okojo }}, YantraJS.Core {{ comparison.versions.yantrajs }}, Microsoft.ClearScript.V8 {{ comparison.versions.clearscript }} |
| Machine | {{ comparison.machine }}. Jint 4.x and Okojo have no build for .NET 11 and run the one for .NET 10 |
| Tool | {{ comparison.tool }}, all engines in one session. Times are medians |
| Scripts | The same source for every engine, in strict mode, with a check of the result |
| Equal | A difference below 10% counts as none: two runs of the same code can differ by that much |
| Date | {{ comparison.date }} |

Compare times only within a card. V8 also compiles and collects garbage on other threads, which these times leave out.

The [complete report](https://github.com/sebastienros/jint/blob/main/Jint.Benchmark/README.md) has the setup of each
engine and the commands to repeat it, and
[one file](https://github.com/sebastienros/jint/blob/main/Jint.Benchmark/engine-comparison-results.json) has every measured
value. To make your own scripts faster, see [Performance](performance.md).
