---
title: "Advanced hosting"
description: "Choose fast ways to show your data to scripts, and give each request its own state."
---
## Keep engine-affine values inside their engine

`Prepared<Script>`, `Prepared<Module>`, and a configured `Options` may be shared
across engines. Object-valued `JsValue` instances may not: each JavaScript
object belongs to the engine and realm that created it.

Convert results to CLR values before crossing an engine boundary. Build
`JsObject`, `JsArray`, and other engine-owned values while their engine is idle
or owned by the current operation.

## Supply request state without capturing it

`Engine.HostDefined` is an opaque slot for host state. Jint does not inspect or
interpret it, so a shared options factory can remain static:

```csharp
var options = new Options()
    .AddLazyGlobal("user", static engine =>
        JsValue.FromObject(
            engine,
            ((RequestContext) engine.HostDefined!).User));

using var engine = new Engine(options)
{
    HostDefined = requestContext
};
```

`AddLazyGlobal` installs the property immediately but creates its value only on
the first read. The result is memoized for that engine. Use the engine overload
when adding a lazy global after construction.

For a host delegate, return `JsValue.FromDelegate` from the factory and pass
`PropertyFlag.NonEnumerable`. That yields the same function
`SetValue(string, Delegate)` installs; `JsValue.FromObject` would consult the
registered object converters first.

```csharp
engine.AddLazyGlobal("log", logDelegate,
    static (e, d) => JsValue.FromDelegate(e, d), PropertyFlag.NonEnumerable);
```

## Choose the narrowest projection

General `ObjectInstance` subclasses are flexible, but specialized projections
avoid descriptor allocation and keep property-access caches effective:

| Data shape | Preferred API |
| --- | --- |
| Fixed records with a shared shape | `JsObject.Create` with a shared `JsObjectLayout` |
| Live indexed collection | Derive from `ArrayLikeObject` |
| Live named record | Derive from `NamedPropertyObject` |
| Function with state | Derive from `HostFunction` |
| Text that is slow to produce | Derive from `LazyJsString` |
| Ordinary CLR object | Pass it through `SetValue` |

Copy a snapshot into `JsArray` when the collection does not need to stay
connected to its CLR source. CLR arrays use `ArrayConversionMode.Copy` by
default; opt into `LiveView` only when shared mutation is required.

## Let scripts write to your object

A `NamedPropertyObject` is read-only until you say which names can be written:

```csharp
internal sealed class Document : NamedPropertyObject
{
    // Keeps the order of the names. .NET 9 and later
    private readonly OrderedDictionary<string, JsValue> _values = new();

    public Document(Engine engine, string id) : base(engine) => _values["id"] = new JsString(id);

    public override int NameCount => _values.Count;
    public override string NameAt(int index) => _values.GetAt(index).Key;
    public override bool TryGetNamedValue(string name, out JsValue value) => _values.TryGetValue(name, out value!);

    protected override bool IsNameWritable(string name) => name != "id";
    protected override bool TrySetNamedValue(string name, JsValue value)
    {
        _values[name] = value;
        return true;
    }

    protected override bool TryDeleteName(string name) => _values.Remove(name);
}
```

- Return `false` to refuse. Strict code then gets a `TypeError`, other code continues.
- For a name that does not exist yet, `IsNameWritable` decides whether your object gets the value. If not, it becomes
  an ordinary property of the JavaScript object.
- `Object.defineProperty` on these names is always refused.
- `NameAt` sets the order of `Object.keys`. The order of a `Dictionary` is not stable after a name was removed.

`ArrayLikeObject` has the same members for names beside its indexes.

## Write a function as a class

```csharp
public sealed class Translate : HostFunction
{
    private readonly ILocalizer _localizer;

    public Translate(Engine engine, ILocalizer localizer) : base(engine, "t", length: 1)
        => _localizer = localizer;

    protected override JsValue Invoke(JsValue thisObject, JsValue[] arguments)
        => new JsString(_localizer[arguments.At(0).ToString()]);
}

engine.SetValue("t", new Translate(engine, localizer));
```

`At`, from `Jint.Runtime`, gives `undefined` for an argument that the script left out. Copy `arguments` if you need
them after the call: the engine uses the array again. For a function that works with `new`,
derive from `Constructor`.

## Imitate objects of a browser

| You need | Use |
| --- | --- |
| `length` on the prototype of an `ArrayLikeObject` | Override `OwnsLength` with `false`, and define the accessor |
| The same without a function call for each read | Also return that accessor from `PristineLengthGetter` |
| Assignment that ignores the read-only names of a collection | Override `IgnoreNamedPropertiesInSet` with `true` |
| A prototype with symbols, such as `Symbol.iterator` | `Method`, `Accessor` or `PerRealmSlot` of `JsObjectShape.Builder` |
| Code that runs in another realm of the engine | `engine.Advanced.WithRealm(realm, e => e.Evaluate("…"))`, for synchronous work |

## Reuse trusted engine configuration

A global snapshot resets the globals of an engine between trusted scripts. `HostDefined` survives, so replace it for
each request. See [Performance](performance.md#choose-the-right-lifetime) for the code and for what a snapshot does not
reset.

For scripts that you do not trust, see [Untrusted code](untrusted-code.md).
