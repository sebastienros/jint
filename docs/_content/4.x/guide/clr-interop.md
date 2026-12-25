---
title: Use .NET objects and types
description: Give scripts your objects, functions and types, and decide what they may change.
---
<!-- snippet: v4-expose-object -->
```csharp
var engine = new Engine().SetValue("order", order);

engine.Execute("order.Total = 50"); // changes your .NET object
```
<!-- endSnippet -->

A script sees the public instance fields, properties and methods of the object. It also finds `Total` as `order.total`.

:::danger[Scripts can change your objects]
By default, a script writes to properties, fields, lists, dictionaries and arrays of every object that it can reach. This includes objects behind properties and return values.
:::

## Stop scripts from writing

<!-- snippet: v4-read-only -->
```csharp
var engine = new Engine(options =>
{
    options.AllowClrWrite(false);
    options.Interop.ArrayConversion = ArrayConversionMode.Copy;
}).SetValue("order", order);
```
<!-- endSnippet -->

- A write then does nothing. In strict mode it throws a `TypeError`.
- **Methods still work.** `order.Tags.Add('x')` changes the list. Pass a simple object without such methods when that matters.
- `ArrayConversionMode.Copy` gives the script its own copy of each .NET array. Before 4.14, scripts always got a copy.

## Give scripts one type

<!-- snippet: v4-type -->
```csharp
var engine = new Engine();
engine.SetValue("Order", TypeReference.CreateTypeReference<Order>(engine));

engine.Execute("const order = new Order(); order.Total = 10;");
```
<!-- endSnippet -->

`engine.SetValue("Order", typeof(Order))` does the same. Scripts can use the constructors and the static members. Nothing else of .NET becomes visible.

## Open .NET namespaces

`AllowClr` adds `System` and `importNamespace` to the globals. It is off by default.

<!-- snippet: v4-allow-clr -->
```csharp
// Trusted scripts only.
var engine = new Engine(options => options.AllowClr(typeof(Order).Assembly));

var count = engine.Evaluate("""
    const StringList = System.Collections.Generic.List(System.String);
    const list = new StringList();
    list.Add('foo');

    const Samples = importNamespace('Documentation.Samples.V4');
    const order = new Samples.Order();

    list.Count
    """).AsNumber(); // 1
```
<!-- endSnippet -->

:::danger[AllowClr gives a script the rights of your process]
The list of assemblies is not a filter. Types of the core library, such as `System.IO.File` and `System.Environment`, are always found. Never use `AllowClr` for scripts that you do not trust.
:::

`GetType()` and `System.Reflection` stay blocked. `Interop.AllowGetType` and `Interop.AllowSystemReflection` open them.

## Hide members

<!-- snippet: v4-member-filter -->
```csharp
var engine = new Engine(options => options.SetTypeResolver(new TypeResolver
{
    MemberFilter = member => member.Name != "InternalNote"
}));
```
<!-- endSnippet -->

A hidden member is `undefined` in the script. Keep the `TypeResolver` in a static field when you create many engines, because it holds the cache of the members.

## Add extension methods

<!-- snippet: v4-extension-methods -->
```csharp
var engine = new Engine(options => options.AddExtensionMethods(typeof(Enumerable)))
    .SetValue("orders", orders);

var large = engine.Evaluate("orders.Where(x => x.Total > 100).Count()").AsNumber();
```
<!-- endSnippet -->

## More options

| Option | Default | Effect |
|---|---|---|
| `AllowOperatorOverloading()` | Off | `a + b` uses the operators of the .NET type |
| `Interop.ThrowOnUnresolvedMember` | `false` | An unknown member throws a `MissingMemberException` instead of giving `undefined` |
| `Interop.ExposeDetailedResolutionErrors` (since 4.10) | `false` | A call without a matching overload names the type and its signatures. Scripts can read this text |
| `Interop.TrackObjectWrapperIdentity` | `false` | One .NET object always gets the same wrapper. This keeps the objects alive |
| `PreferJsPrototypeMethods()` (since 4.9) | Off | `list.reverse()` is the JavaScript method, not `List<T>.Reverse` |
| `AddObjectConverter(…)` | None | Your `IObjectConverter` decides how a .NET type looks in scripts |
| `SetTypeConverter(…)` | Built-in | Your `ITypeConverter` decides how arguments become .NET types |

An argument that a script leaves out in a call of a delegate becomes the default value of its type: `add(1)` calls `add(1, 0)`.

## Watch or replace each access

Derive from `ProxyHandler` (since 4.13) to write the traps of a JavaScript `Proxy` in .NET. A trap that returns `null` passes the operation to the target.

<!-- snippet: v4-proxy-handler -->
```csharp
public sealed class LoggingHandler : ProxyHandler
{
    public override JsValue? Get(ObjectInstance target, JsValue property, JsValue receiver)
    {
        Console.WriteLine($"get {property}");
        return null; // continue with the target
    }
}
```
<!-- endSnippet -->

`SetWrapObjectHandler` can then wrap every .NET object:

<!-- snippet: v4-proxy-usage -->
```csharp
var engine = new Engine(options =>
    options.SetWrapObjectHandler((e, target, type) =>
        e.Advanced.CreateProxy(ObjectWrapper.Create(e, target, type), new LoggingHandler())));
```
<!-- endSnippet -->

`proxy.method()` calls the `Get` trap and then the function that it returned. The `Apply` trap runs only when the proxy itself is called. To intercept a method call, return your own function from `Get`. `CreateRevocableProxy` makes a proxy that you can turn off.
