---
title: "Native AOT and trimming"
description: "What works in a trimmed or Native AOT application, and what you must configure."
---
## Jint

The language, JSON, regular expressions, promises and modules work without any setup. .NET interop uses reflection:

| Works | Needs help |
| --- | --- |
| Properties, fields, indexers and methods of host objects | A `Func<double, Task<double>>` parameter, or another `Task<T>` over a value type |
| Arrays, lists and dictionaries, also as live views | A generic host method that a script calls with a number |
| Delegates, extension methods, `new` on an exposed type | An `IEnumerable<long>` or similar parameter that gets a JavaScript array |
| Generic host methods with a reference type | A generic type that a script closes over a value type |

The right column throws `NotSupportedException`. Avoid these shapes, or make the compiler see the exact type once, as
below. One shape fails without an exception: a type that implements `IReadOnlyList<double>`, or another value type, but
not `IList`. Scripts can read `list[0]`, but `list.length` and the array methods are missing.

```csharp
// Never called: it only has to be compiled
internal static void RootAotInstantiations()
{
    _ = new MyHost().Identity(0d);
    _ = new List<long>();
    _ = typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(typeof(double));
}
```

### Keep your types

A member that only scripts use is trimmed away. Script then reads `undefined`, and nothing warns you. Keep the assembly
of your host types:

```xml
<ItemGroup>
  <TrimmerRootAssembly Include="YourAssembly" />
</ItemGroup>
```

Without that, `SetValue<T>` keeps the public members of `T`. It does not keep members that exist only as an explicit
interface implementation, and an object passed as `object` keeps nothing.

### Handle the warnings

- Cast a delegate, to avoid warnings in your code:
  `engine.SetValue("f", (Delegate) new Func<int, int>(x => x * 2));`
- Warnings that point at files of Jint are expected. Set `IlcTreatWarningsAsErrors` to `false`. Fix those that point at
  your own files.

### Leave out what you do not enable

The [web APIs](../guide/web-apis.md) and the `node:` modules are removed from an application that never enables them, and
with the web APIs .NET's HTTP and cryptography code. Enabling one web API keeps all of them: about 7 MB in a Native AOT
application.

Setting `Options.Compilation.Enabled` does nothing in a Native AOT application, and the
[compiler](../guide/performance.md) is always removed from it.

### Remove reflection

If scripts get only `JsValue`, `ClrFunction` and your own `ObjectConverter`s, a trimmed application can leave out the
reflection code of Jint:

```xml
<ItemGroup>
  <RuntimeHostConfigurationOption Include="Jint.Runtime.Interop.ReflectionEnabled" Value="false" Trim="true" />
</ItemGroup>
```

Anything that needs reflection then throws `NotSupportedException`: `AllowClr`, extension methods and operator overloading
when you create the engine, and an unknown CLR object when you convert it. A delegate still works if no argument needs a
conversion and the result is a simple value. `SetValue(string, Type)` and `TypeReference.CreateTypeReference<T>` give
scripts the static members, but `new T()` throws.

## The other packages

| Package | Native AOT |
| --- | --- |
| [`Jint.Localization`](../packages/jint-localization/index.md) | Supported, and tested as a published application |
| `Jint.DevTools` | Supported |
| [`Jint.HtmlParser`](../packages/jint-htmlparser/index.md) | Supported. Each change is tested as a published application |
| `Jint.Browser`, `Jint.Browser.Mcp` | Not declared as compatible |
| [`jint-browser`](../packages/jint-browser-tool/installation.md) | Is itself a native executable for Linux, macOS and Windows, on x64 and arm64 |

To build the `jint-browser` executable from source:

```sh
dotnet publish Jint.Browser.Tool/Jint.Browser.Tool.csproj -c Release -f net10.0 -r <rid> -p:BrowserToolNative=true
```

Do not pass `PublishAot=true` instead. It also applies to projects for frameworks without Native AOT.
