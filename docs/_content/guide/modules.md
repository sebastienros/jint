---
title: "Modules"
description: "Import ES modules from files or from your own code."
---
Set a base path, then import a file:

```csharp
var engine = new Engine(options => options.UseModules("/app/scripts"));
var module = engine.Modules.Import("./main.js");
var value = module.Get("value").AsString();
```

By default, files outside the base path are refused. To find packages in `node_modules`, use
[`NodeStyleModuleLoader`](node-compatibility.md#package-resolution-and-built-ins).

```mermaid title="From import to a running module"
flowchart TD
  accDescr: The loader resolves the specifier. If the engine already has that module, it is used again. Otherwise it comes from Modules.Add or from the loader, and is parsed. The same happens for each module it imports. When all are there, the engine links them and evaluates each one once.
  S["import './main.js'"] --> R["Loader resolves<br>the specifier"]
  R --> K{Already loaded?}
  K -->|yes| M[Module record]
  K -->|no| L["Source from Modules.Add<br>or from the loader"]
  L --> M
  M -->|its own imports| R
  M -->|all loaded| E["Link, then evaluate<br>each module once"]
```

Each engine loads and evaluates its own modules. Only [prepared code](performance.md#prepare-repeated-programs) is
shared.

## Programmatic modules

Modules that you add yourself do not need `UseModules`:

```csharp
var engine = new Engine();

engine.Modules.Add("settings", builder => builder
    .ExportValue("mode", "production")
    .ExportType<MyPublicApi>());
engine.Modules.Add("math", "export const twice = x => x * 2;");

var module = engine.Modules.Import("settings");
```

## Asynchronous loaders

Derive from `AsyncModuleLoader`, or implement `IAsyncModuleLoader`, when the source comes from a network or a database:

```csharp
var engine = new Engine(options => options.UseModules(myAsyncLoader));
var module = await engine.Modules.ImportAsync("./main.js");
```

`ImportAsync` does not hold the thread. Do not call `Import` on a thread that the loader needs to finish: it can
deadlock.

A UI or game loop can start the import and give the engine its turns:

```csharp
var import = engine.Modules.StartImport("./main.js");

engine.Tasks.ProcessTasks();
if (import.IsCompleted)
{
    var module = import.GetResult();
}
```

An import that has not finished ends when the engine
[drops its pending work](async.md#when-the-engine-drops-its-pending-work). Import the module again then. A module that was
waiting in a top-level `await` runs again from its beginning; modules that had finished do not.

See [Async and promises](async.md) for failures and cancellation.

## When a module fails

A module runs once. If it throws, every later import of it fails with the same error, and so does a module that imports it.

A [limit](constraints.md) or an exception of your own function, which the script cannot catch, ends the module in the same way:

| Import | Fails with |
| --- | --- |
| The first one | The exception itself |
| Later ones | `JavaScriptException`, or `PromiseRejectedException` from `ImportAsync` and `StartImport`. `JintException.TryGetClrException` returns the first exception |

To run such a module again, restore a [global snapshot](performance.md#choose-the-right-lifetime) or use a new engine. After a
restore, a module that threw by itself keeps its error.

## Limit a module graph

Nothing is limited by default. For code you do not trust, set these options of `Options.Modules`:

| Option | Limits |
| --- | --- |
| `MaxModuleCount` | Modules in the life of an engine |
| `MaxTotalModuleSourceBytes` | Size of all sources together |
| `MaxModuleGraphDepth` | Depth of the imports |
| `MaxModuleResolutionHops` | Specifiers that one import may resolve |
| `LoadPolicy` | Which modules may load, with a `ModuleAllowlistPolicy` |

The first four throw `ModuleGraphLimitException`, which a script cannot catch. A module that `LoadPolicy` refuses fails
its import with `ModuleResolutionException`; a script can catch the failure of a dynamic `import()`.

- The check of file paths does not follow symbolic links. Keep links to other places out of the base path.
- A loader that uses the network must check every redirect itself.
- Scripts can see `ModuleRecord.Location`, for example in stack traces. Keep secrets out of it.
