---
title: Upgrade from 4.x to 5
nav_title: Start here
description: Six steps from Jint 4.x to 5. Most applications rename some options and decide who may write to .NET objects.
---
> [!NOTE]
> Jint 5 is a preview. Stay on [4.18](/4.x/) in production until it is released.

## Can you upgrade?

| Your application runs on | Jint 5 |
|---|---|
| .NET 10 or later | Yes |
| .NET 8 or 9 | Yes, but it gets the slower .NET Standard 2.1 build, without web APIs. Move to .NET 10 |
| .NET Framework 4.7.2 or later | Yes |
| .NET Framework 4.6.2 to 4.7.1 | No. Stay on 4.x, which still gets fixes |
| Unity and other .NET Standard 2.0 or 2.1 runtimes | Yes |

## 1. Update to 4.18.2 first

More than 60 changes of Jint 5 are already in 4.18.2. Update to it, run your tests, and then go to 5. You then meet the changes in two small groups.

## 2. Install 5 and fix the compile errors

Most errors are renamed options. [Names](names.md) lists every old name with its new one.

| Error | What to do |
|---|---|
| `CS1061` `Options` has no `Strict`, `LimitRecursion`, `AllowClrWrite`, … | Set the [property](names.md#options) |
| `CS1061` `Options` has no `MaxStatements`, `TimeoutInterval`, `EnableModules`, … | Use the [new name](names.md#options) |
| `CS1061` `JsValue` has no `AsDate`, `IsPrimitive`, … | Add `using Jint.Native;` |
| `CS1061` `AdvancedOperations` has no `ProcessTasks`, … | Use [`engine.Tasks`](names.md#engine) |
| `CS0246` `IObjectConverter` or `ITypeConverter` not found | Derive from [`ObjectConverter` or `ClrTypeConverter`](clr.md) |
| `JINT0001`, `JINT0002` | The API may change in any release. [Accept it](errors.md) or avoid it |

## 3. Search for two calls the compiler accepts

`Call("name")` ran its text as JavaScript in 4.x. It now fails when it is called. `Skip` on arguments silently becomes the lazy method of LINQ.

```csharp
// 4.x
engine.Call("add", 1, 2);
var rest = arguments.Skip(1);
```

```csharp
// 5
engine.Invoke("add", 1, 2);
var rest = arguments.AsSpan(1).ToArray();
```

## 4. Decide about the new defaults

These change what your scripts can do, without an error in your C# code.

| In 5 | You notice | To get the old behavior |
|---|---|---|
| [Scripts cannot write to .NET objects](clr.md) | `host.Count = 5` does nothing, or throws a `TypeError` in strict mode | `options.Interop.AllowWrite = true;` |
| [.NET arrays are copied](clr.md) | A script changes its copy, not your array | `options.Interop.ArrayConversion = ArrayConversionMode.LiveView;` |
| [Only assemblies you name are searched](clr.md) | `importNamespace` finds nothing | `options.AllowClr(typeof(MyModel).Assembly);` |
| [Error details stay with the host](errors.md) | Scripts see a general message | `options.ExposeDetailedErrors();` |
| [Time limits count work, not waiting](limits.md) | A script that awaits is not stopped | Add an `OperationDeadlineConstraint` |

> [!WARNING]
> Do not set all of them back at once. The new defaults protect you from scripts that you did not write.

## 5. Update expected dates, numbers and currencies

`Intl`, `toLocaleString()` and similar methods now write what browsers write. Tests that compare such text will fail, and code that parses it can go wrong.

```js
new Intl.NumberFormat("en", { style: "currency", currency: "SEK" }).format(5)
// 4.x: "kr5.00"      5: "SEK 5.00"
```

[Dates, numbers and languages](intl.md) lists what changed.

## 6. Run your tests with the checks turned on

If your application has classes that derive from `ObjectInstance`, let Jint check them during your tests:

```csharp
AppContext.SetSwitch("Jint.EnableHostContractVerification", true);
```

Then read the pages for the parts of Jint that you use. Each starts with the changes that need a decision.

## All changes by area

- [Names](names.md)
- [.NET interop](clr.md)
- [Engine and options](setup.md)
- [Values and JSON](values.md)
- [Host objects](host-objects.md)
- [Limits](limits.md)
- [Errors and debugging](errors.md)
- [Async and modules](async.md)
- [Language and built-ins](language.md)
- [Dates, numbers and languages](intl.md)
