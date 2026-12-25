---
title: Performance
description: Prepare scripts, reuse engines and pass data in a form that is cheap to read.
---
| Do this | Because |
|---|---|
| [Prepare scripts](execution.md#prepare-code-that-runs-often) that run more than once | They are parsed only once |
| Use strict mode | It runs faster |
| [Reuse an engine](#reuse-an-engine) for scripts that you trust | Its caches stay warm |
| [Create globals only when a script reads them](#create-globals-only-when-needed) | Most scripts use few of them |
| [Pass records as `JsObject`](#pass-many-records) | Scripts read them faster than your own `ObjectInstance` classes |

Measure with your own scripts. `StackOverflowGuard` (since 4.16) costs about 2% in scripts with much recursion and is worth it for code that you did not write.

## Reuse an engine

A snapshot (since 4.15.3) sets the globals back between two runs:

<!-- snippet: v4-snapshot -->
```csharp
var engine = new Engine().SetValue("log", new Action<string>(Console.WriteLine));
var snapshot = engine.Advanced.CaptureGlobalSnapshot();

// For each run. The globals are restored also when the script throws.
engine.Advanced.WithRestoredGlobals(snapshot, () => engine.Execute(in script));
```
<!-- endSnippet -->

`RestoreGlobalSnapshot(snapshot)` does it by hand. It throws an `InvalidOperationException` while a script or an `…Async` call is still running.

| Restored | Not restored |
|---|---|
| Global variables and functions, also `let`, `const` and `class` | Changes to `Object.prototype` and other built-in objects |
| Values that you set with `SetValue` | Changes inside your .NET objects and other objects |
| Waiting promises: they are dropped | Registered modules and `Symbol.for` |
| | `engine.Advanced.HostDefined` |

:::caution[A snapshot does not separate users]
A script can leave something in `Object.prototype` that the next script reads. Use a new engine for each user that you do not trust.
:::

An engine also remembers the last object that each call site used. Call `engine.Advanced.DiscardInterpreterCaches()` (since 4.17) after the restore when objects of a request must not stay in memory. The next run is then slower.

## Create globals only when needed

<!-- snippet: v4-lazy-global -->
```csharp
// Once: the function runs only if a script reads `user`.
var options = new Options()
    .AddLazyGlobal("user", static engine =>
        JsValue.FromObject(engine, engine.Advanced.HostDefined));

// For each request
var engine = new Engine(options);
engine.Advanced.HostDefined = user;
```
<!-- endSnippet -->

`HostDefined` is a place for your own object. Jint never reads it. `engine.Advanced.AddLazyGlobal` adds such a global to an existing engine. Both forms exist since 4.15.

To know which globals a script uses, prepare it with `new ScriptPreparationOptions { CollectReferencedGlobals = true }` and read `ReferencedGlobals` (since 4.15). If `ReferencedGlobals.HasDirectEvalCall` is `true`, the script can use any global.

## Pass many records

Objects with the same layout (since 4.15.1) share their structure, so scripts read them fast:

<!-- snippet: v4-records -->
```csharp
private static readonly JsObjectLayout RowLayout = JsObjectLayout.CreateBuilder()
    .Add("id")
    .Add("name")
    .Build();

public static JsObject CreateRow(Engine engine, int id, string name)
    => JsObject.Create(engine, RowLayout, [new JsNumber(id), new JsString(name)]);
```
<!-- endSnippet -->

| Your data | Use |
|---|---|
| Records with fixed fields | `JsObject.Create` with a `JsObjectLayout`. `AddLazy` adds a field that is computed at the first read |
| .NET objects | `SetValue`. Their members are cached for the whole process |
| A list that is computed or changes | A class that derives from `ArrayLikeObject` (since 4.15), with `Length` and `TryGetIndex` |
| Methods that many objects share | `JsObjectShape` (since 4.15), created once, with `Instantiate` for each engine |
| Anything else | A class that derives from `ObjectInstance`. This is the slowest way |

If you derive from `ObjectInstance`, override `TryGetOwnPropertyValue` and `ProbeOwnProperty` (since 4.15) for faster reads. They must agree with `GetOwnProperty`. Let your tests check this, before the first use of Jint:

```csharp
AppContext.SetSwitch("Jint.EnableHostContractVerification", true);
```

Do not turn it on in production, because it repeats the work.

## Read data with missing parts

<!-- snippet: v4-optional-data -->
```csharp
var engine = new Engine(options => options.SetReferencesResolver(
    NullPropagatingReferenceResolver.Instance,
    ReferenceResolverInterests.NullishPropertyBase));

engine.SetValue("input", new { Address = (object?) null });
JsValue city = engine.Evaluate("input.Address.City"); // null, not a TypeError
```
<!-- endSnippet -->

This needs 4.15 or later and is faster than an `IReferenceResolver` of your own. Only reads are covered: a method call on `null` still throws.

## Prepare faster

`StaticAnalysis = false` (since 4.16) in `ScriptPreparationOptions` or `ModulePreparationOptions` makes the preparation shorter and each engine a little slower. Use it only when a script runs in a few engines, for example during development.
