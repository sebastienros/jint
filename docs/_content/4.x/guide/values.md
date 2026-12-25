---
title: Values between .NET and JavaScript
description: What a JavaScript value becomes in .NET, and what a .NET value becomes in a script.
---
<!-- snippet: v4-read-value -->
```csharp
JsValue value = new Engine().Evaluate("({ name: 'Ada', score: 9.5 })");

string name = "";
if (value.IsObject())
{
    name = value.AsObject().Get("name").AsString(); // "Ada"
}
```
<!-- endSnippet -->

`Evaluate` and `Invoke` return a `JsValue`. Check its type first: `AsString`, `AsNumber`, `AsBoolean`, `AsObject` and `AsArray` throw an `ArgumentException` when the type is wrong.

The checks are `IsString`, `IsNumber`, `IsBoolean`, `IsBigInt`, `IsSymbol`, `IsNull`, `IsUndefined`, `IsObject`, `IsArray`, `IsDate`, `IsRegExp`, `IsPromise` and `IsCallable`.

## From JavaScript to .NET

`ToObject()` converts a value and everything in it:

<!-- snippet: v4-convert -->
```csharp
var engine = new Engine();
var result = (IDictionary<string, object?>) engine
    .Evaluate("({ ok: true, items: [1, 2] })")
    .ToObject()!;

bool ok = (bool) result["ok"]!;
var items = (object[]) result["items"]!; // two doubles
```
<!-- endSnippet -->

| JavaScript | .NET |
|---|---|
| number | `double`, also for whole numbers |
| string | `string` |
| boolean | `bool` |
| `null`, `undefined` | `null` |
| BigInt | `BigInteger` |
| `Date` | `DateTime` in UTC |
| array | `object[]` |
| typed array | an array such as `byte[]` |
| object | `ExpandoObject`, which is an `IDictionary<string, object?>` |
| function | `Func<JsValue, JsValue[], JsValue>` |
| `RegExp` | `Regex` |
| `Map`, `Set`, `Promise` | an `ExpandoObject` without the entries |
| .NET object that you passed in | the same object |

An object that contains itself gives a `JavaScriptException`: `Cyclic reference detected.`

If you want text, let the script write JSON:

<!-- snippet: v4-json -->
```csharp
string json = new Engine()
    .Evaluate("JSON.stringify({ ok: true, items: [1, 2] })")
    .AsString();
```
<!-- endSnippet -->

:::caution[ToObject is not limited]
`ToObject()` and `ToString()` run outside every limit. Strings can share their characters in the engine, but each copy is complete. A script under a limit of 16 MB can return a value that needs 130 MB when you convert it. Read only the fields that you expect from an untrusted script.
:::

## From .NET to JavaScript

`SetValue`, arguments of `Invoke` and results of your functions are converted in the same way.

| .NET | JavaScript |
|---|---|
| `int`, `long`, `double`, `decimal`, … | number. A `long` above 2<sup>53</sup> and a `decimal` can lose digits |
| `string`, `char` | string |
| `bool` | boolean |
| `null` | `null` |
| enum | number. Use `options.Interop.EnumConversion = EnumConversionMode.String` (since 4.15) for names |
| `DateTime`, `DateTimeOffset` | `Date` |
| delegate | function |
| delegate that returns a `Task` | function that returns a [promise](async.md) |
| array | live view of the .NET array, with a fixed size. A copy before 4.14 |
| `List<T>` | live view that can grow |
| `Dictionary<string, T>` | object with the keys as properties |
| `IEnumerable<T>` | object for `for…of` and spread, without `length`. Set `Interop.EnumerableConversion` (since 4.16) to `Snapshot` for an array-like copy |
| other objects | wrapper around the [.NET object](clr-interop.md) |

- `Array.isArray` is `false` for a view, but methods such as `map` and `JSON.stringify` work. `push` on a view of a .NET array throws a `TypeError`.
- `ArrayConversionMode.Copy` in `options.Interop.ArrayConversion` gives scripts a real JavaScript array instead.
- A `BigInteger` is wrapped as an object. Pass `new JsBigInt(value)` to get a BigInt.
- `JsValue.FromObject(engine, value)` does the conversion by hand.

## Keep objects in their engine

A JavaScript object belongs to the engine that created it. Jint does not check this, and an object in a second engine leads to wrong results. Convert it to .NET data first, or share [prepared code](execution.md#prepare-code-that-runs-often).
