---
title: Upgrade from 4.x to 5
description: Six steps from Jint 4.x to 5. Most applications rename some options and decide who may write to .NET objects.
---
## Can you upgrade?

Stay on 4.x in production until 5 is released.

| Your application runs on | Jint 5 |
|---|---|
| .NET 10 or later | Yes |
| .NET 8 or 9 | Yes, but it gets the .NET Standard 2.1 build, which has no web APIs. Move to .NET 10 |
| .NET Framework 4.7.2 or later | Yes |
| .NET Framework 4.6.2 to 4.7.1 | No. Stay on 4.x, which still gets fixes |
| Unity and other .NET Standard 2.0 or 2.1 runtimes | Yes |

## 1. Update to the newest 4.x first

Many changes of Jint 5 are already in 4.x. Update to its newest release, run your tests, and then go to 5. You then meet the changes in two small groups.

## 2. Install 5 and fix the compile errors

Most errors are renamed options. [Names](names.md) lists every old name with its new one.

| Error | What to do |
|---|---|
| `CS1955` `Options.Strict`, `Culture` or `RetainFunctionSourceText` cannot be used like a method | Set the [property](names.md#options) |
| `CS1061` `Options` has no `LimitRecursion`, `AllowClrWrite`, … | Set the [property](names.md#options) |
| `CS1061` `Options` has no `MaxStatements`, `TimeoutInterval`, `EnableModules`, … | Use the [new name](names.md#options) |
| `CS1061` `JsValue` has no `AsDate`, `IsPrimitive`, … | Add `using Jint.Native;` |
| `CS1061` `AdvancedOperations` has no `ProcessTasks`, … | Use [`engine.Tasks`](names.md#engine) |
| `CS1501` `CatchClrExceptions(handler)` | Set the [property](names.md#options) |
| `CS1503` `Evaluate(code, parsingOptions)` or `Execute(…)` | [Name the argument](names.md#engine): `parsingOptions: options` |
| `CS0103` `JsValueExtensions` does not exist | Call the method on the value: `value.IsString()` |
| `CS0246`, `CS0738` `Module` in an `IModuleLoader` | Use [`ModuleRecord`](names.md#types-and-members) |
| `CS0246` `IObjectConverter` or `ITypeConverter` not found | Derive from [`ObjectConverter` or `ClrTypeConverter`](clr.md) |
| `JINT0001`, `JINT0002` | The API may change in any release. [Accept it](errors.md) or avoid it |

## 3. Search for three calls the compiler accepts

- `engine.Call("name")` and `engine.Construct("Name")` ran their text as JavaScript in 4.x. In 5 they throw an `ArgumentException`.
- `Skip` on arguments becomes the method of LINQ. It returns a lazy sequence, not an array.
- `Convert.ToInt32(value)` and similar calls with a `JsValue` throw an `InvalidCastException`.

```csharp
// 4.x
engine.Call("add", 1, 2);
var rest = arguments.Skip(1);
var count = Convert.ToInt32(value);
```

```csharp
// 5
engine.Invoke("add", 1, 2);
var rest = arguments.Skip(1).ToArray();
var count = (int) value.AsNumber();
```

## 4. Decide about the new defaults

These change what your scripts can do, without an error in your C# code.

| In 5 | You notice | To get the old behavior |
|---|---|---|
| [Scripts cannot write to .NET objects](clr.md) | `host.Count = 5` does nothing, or throws a `TypeError` in strict mode | `options.Interop.AllowWrite = true;` |
| [.NET arrays are copied](clr.md) | A script changes its copy, not your array | `options.Interop.ArrayConversion = ArrayConversionMode.LiveView;` and `AllowWrite` as above |
| [Only assemblies you name are searched](clr.md) | After `AllowClr(typeof(MyModel).Assembly)`, scripts no longer find `System` types | `options.AllowClr(typeof(MyModel).Assembly, typeof(object).Assembly);` |
| [Jint alone writes English](intl.md) | Dates, numbers and names are in English, also with a German `Options.Culture`. From 4.20, 4.x does this too | Add the package [`Jint.Localization`](../packages/jint-localization/index.md) and call `options.UseLocalization();` |
| [Error details stay with the host](errors.md) | Scripts see a general message | `options.ExposeDetailedErrors();` |
| [Scripts cannot block your thread](limits.md) | `Atomics.wait` throws a `TypeError` | `options.AgentCanSuspend = true;` |
| [Time limits count work, not waiting](limits.md) | A script that waits for your code can take longer than its time limit | Pass a `CancellationToken` to the `*Async` call, which limits the total time |

> [!WARNING]
> Do not set all of them back at once. The new defaults protect you from scripts that you did not write.

## 5. Update expected dates, numbers and currencies

From 4.20, `Intl`, `toLocaleString()` and similar methods write what browsers write. Tests that compare such text will fail, and code that parses it can go wrong.

```js
new Intl.NumberFormat("en", { style: "currency", currency: "SEK" }).format(5)
// Up to 4.19: "kr5.00"      From 4.20: "SEK 5.00"
```

[Dates, numbers and languages](intl.md) lists what changed.

## 6. Run your tests with the checks turned on

If your application has classes that derive from `ObjectInstance`, let Jint check them during your tests. Set the switch before you create the first `Engine`:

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
