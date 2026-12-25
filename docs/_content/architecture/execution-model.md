---
title: "Execution model"
description: "How a script runs, from the syntax tree to the result."
---
Jint is a tree-walking interpreter. It does not emit bytecode or use the Dynamic Language Runtime.

## From source to execution

1. Acornima parses JavaScript into an ECMAScript abstract syntax tree.
2. Jint prepares reusable, engine-neutral analysis for that tree.
3. Expression and statement handlers interpret the nodes.
4. Runtime objects implement ECMAScript realms, environments, values, intrinsics, and jobs.
5. Host APIs convert values and expose explicitly configured .NET capabilities.

`Execute` runs a script and returns the engine for chaining. `Evaluate` runs an expression or script and returns
its resulting `JsValue`. `Invoke` converts CLR arguments and calls a JavaScript function.

## Prepared code

```csharp
var script = Engine.PrepareScript(
    "function square(x) { return x * x; }",
    source: "math.js",
    strict: true);

var engine = new Engine();
engine.Execute(in script);
```

```mermaid title="What engines share, and what each one owns"
flowchart TD
  accDescr: One prepared script holds the syntax tree and its analysis and never changes. Several engines run it, also at the same time. Each engine has its own global object, objects, caches and queue of jobs.
  P["Prepared script<br>syntax tree, analysis"]
  P --> A["Engine A<br>globals, objects,<br>caches, job queue"]
  P --> B["Engine B<br>globals, objects,<br>caches, job queue"]
```

## One engine, one active operation

An engine is not thread-safe and admits one operation at a time. Host callbacks can re-enter synchronously on the
owning thread. Another thread hands over its work with `engine.Tasks.Post`.

Promises, timers, module continuations, and browser work all use the same queued-work model. Jint schedules jobs
but never starts a thread merely to run script.
