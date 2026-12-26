---
title: Jint 4.x
nav_title: Overview
description: The stable version of Jint, a JavaScript interpreter for .NET. Install it and run a first script.
---
```bash
dotnet add package Jint
```

<!-- snippet: v4-hello -->
```csharp
var engine = new Engine()
    .SetValue("log", new Action<string>(Console.WriteLine));

engine.Execute("log('Hello from JavaScript')");
```
<!-- endSnippet -->

The samples need `using Jint;`. Some also need `Jint.Constraints`, `Jint.Native`, `Jint.Runtime`, `Jint.Runtime.Interop` or `Jint.Runtime.Modules`.

These pages describe the newest 4.x. "(since 4.16)" marks what older releases do not have.

## Which version to use

| | Jint 4.x | Jint 5 |
|---|---|---|
| State | Stable. Use it in production | Preview, from a feed of its own |
| `dotnet add package Jint` | Installs it | Does not install it |
| .NET Framework | 4.6.2 and later | 4.7.2 and later |
| .NET Standard | 2.0 and 2.1 | 2.0 and 2.1 |
| .NET | 8 and later | 10 and later. .NET 8 and 9 use the .NET Standard 2.1 build |
| Next changes | Mostly fixes | New features and breaking changes |

Read [Upgrade from 4.x to 5](../upgrade/index.md) for what 5 changes. Many names differ, so do not copy samples from the pages of 5.

## Before you run a script

These defaults surprise many readers. All of them can be changed.

| By default | Consequence | Read |
|---|---|---|
| Scripts can write to your objects | `order.Total = 0` changes the .NET object, and a .NET array is shared, not copied | [Use .NET objects and types](guide/clr-interop.md#stop-scripts-from-writing) |
| There are no limits | An endless loop never ends, and an endless recursion ends your process | [Limits](guide/constraints.md) |
| Limits start again at each call | A loop of `Invoke` calls has no total limit | [Limit several calls together](guide/constraints.md#limit-several-calls-together) |
| An engine is not guarded | Two threads in one engine corrupt it without an error | [Thread safety](guide/thread-safety.md) |
| Jint writes only English (from 4.20) | `toLocaleString()` and `Intl` write other languages only with the package `Jint.Localization` | [Languages other than English](guide/internationalization.md#languages-other-than-english) |

Access to .NET namespaces, modules and the debugger are off until you turn them on.

## What a script can use

Jint has the JavaScript language and its built-in objects: see [ECMAScript support](reference/ecmascript.md). It has no `console`, `setTimeout`, `fetch`, `URL` or `process`. Those belong to browsers and Node.js. Add the functions that your scripts need with `SetValue`.

Jint interprets the script. It creates no .NET bytecode and does not use the DLR.

## Get help

- [API reference of 4.x](/4.x/api/)
- [Questions with the tag `jint`](https://stackoverflow.com/questions/tagged/jint) on Stack Overflow
- [Issues](https://github.com/sebastienros/jint/issues) on GitHub
- [Video: Sébastien Ros on Jint](https://learn.microsoft.com/shows/code-conversations/sebastien-ros-on-jint-javascript-interpreter-net)
