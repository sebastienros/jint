---
title: "CLR interop"
description: "Let scripts use .NET objects, types and arrays, and decide what they may do."
---
```csharp
var person = new Person { Name = "Ada" };

var engine = new Engine()
    .SetValue("person", person)
    .SetValue("write", new Action<string>(Console.WriteLine));

engine.Execute("write(person.Name)");
```

Public properties and methods are available through the wrapper. Direct writes to CLR properties, fields,
indexers, dictionaries, lists, and live arrays are disabled by default:

```csharp
var engine = new Engine(options => options.Interop.AllowWrite = true)
    .SetValue("person", person);

engine.Execute("'use strict'; person.Name = 'Grace'");
```

`AllowWrite` does not make objects safe when false. Methods, delegates, and registered extension methods can
still mutate host state. Expose only intended capabilities to untrusted scripts.

## CLR namespaces and types

Namespace access is disabled by default. Prefer exporting individual values or types. If namespace lookup is
required, allow only the needed assemblies:

```csharp
var engine = new Engine(options =>
    options.AllowClr(typeof(MyPublicApi).Assembly));
```

An explicit type can be exported without enabling namespace lookup:

```csharp
engine.SetValue(
    "MyPublicApi",
    TypeReference.CreateTypeReference<MyPublicApi>(engine));
```

An assembly allowlist is not a complete sandbox. An allowed API may load assemblies, access files or networks,
start processes, or return more powerful objects. For untrusted code, leave CLR access off or combine a minimal
assembly list with a positive `TypeResolver.MemberFilter`, purpose-built capability objects, and process
isolation. Keep `AllowGetType` and `AllowSystemReflection` disabled unless they are explicitly required.

## Arrays

CLR arrays default to `ArrayConversionMode.Copy`: scripts receive an independent native JavaScript array.
Choose a connected, fixed-size wrapper explicitly:

```csharp
var engine = new Engine(options =>
{
    options.Interop.ArrayConversion = ArrayConversionMode.LiveView;
    options.Interop.AllowWrite = true;
});
```

`LiveView` makes CLR-side changes visible and, with `AllowWrite`, lets script change elements. It is not a native
JavaScript array and cannot be resized.

## Regular expressions

A `Regex` that you pass in matches with .NET, in .NET syntax. To make it an ordinary JavaScript `RegExp`, convert its
pattern:

```csharp
var engine = new Engine(options =>
    options.Interop.RegexConversion = RegexConversionMode.EcmaScript);

engine.SetValue("r", new Regex("^a.c$", RegexOptions.IgnoreCase | RegexOptions.Singleline));
engine.Evaluate("r.flags"); // "is"
```

A pattern without a JavaScript form, such as `(?i)a`, throws a `SyntaxError`. Others change their meaning: `\d`, `\w`
and `\b` match only ASCII, and `$` does not match before a final newline.

## Replace reflection with generated code

Mark a type with `[JsAccessible]`, and the generator in the `Jint` package writes its accessors at compile time:

```csharp
[JsAccessible]
public sealed class Player
{
    public int Score { get; set; }

    public JsValue Describe(JsValue prefix) => prefix + Score.ToString();
}

// Once, before the first engine uses the type
MyApp.JsAccessibleRegistration.RegisterAll();
```

`RegisterAll` is in the root namespace of your assembly. Scripts see no difference, and all interop options still
apply. The generator needs the .NET 8 SDK or later.

Some members still use reflection. The compiler reports them as information; raise the severity in `.editorconfig` if
that must not happen:

| Diagnostic | Not generated |
| --- | --- |
| `JINT030` | Abstract, static, generic, record or private nested types, and structs |
| `JINT031` | A type in which nothing is left to generate |
| `JINT032` | Overloaded methods |
| `JINT033` | Methods that are static or generic, or with a parameter that is optional or not a `JsValue` |
| `JINT034` | Properties with a non-public or `init` accessor |
| `JINT035` | Members typed as a pointer or ref struct |
| `JINT036` | Indexers. The other members of the type then use reflection too |

See [Errors and diagnostics](errors.md) for exceptions of .NET code, and [Native AOT](../reference/native-aot.md) for
trimmed applications.
