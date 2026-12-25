# Migrating from Jint 4.16 to Jint 5

Jint 5 is under development on `main`. This document is the running record of every change a
4.16.x embedder has to react to; it is written for someone upgrading, so it says what broke and
what to type instead, and leaves the rationale to the linked pull requests.

**v5 is not released yet.** `main` is a moving target and rows may still be added, amended or
withdrawn before it ships. Anything not listed here is intended to keep working unchanged.

- [1. Target frameworks](#1-target-frameworks)
- [2. Removed API](#2-removed-api)
- [3. Renamed and reshaped API](#3-renamed-and-reshaped-api)
- [4. Breaking without a signature change](#4-breaking-without-a-signature-change)
- [5. New in v5](#5-new-in-v5)
- [6. AOT and trimming](#6-aot-and-trimming)
- [Keeping this document current](#keeping-this-document-current)

## 1. Target frameworks

| Target | 4.16.x | 5.x |
| --- | --- | --- |
| `net462` | yes | **dropped** |
| `net472` | — | **added** |
| `netstandard2.0` | yes | yes |
| `netstandard2.1` | yes | yes |
| `net8.0` | yes | **dropped** |
| `net10.0` | yes | yes |
| `net11.0` | — | **added** |

> **Status: landed** ([#3296](https://github.com/sebastienros/jint/pull/3296)). `Jint/Jint.csproj`
> targets `net472;netstandard2.0;netstandard2.1;net10.0;net11.0`.

The dedicated `net8.0` asset is removed as .NET 8 leaves support. Modern libraries and their tests
target .NET 10 and .NET 11; Jint retains its .NET Standard assets for downlevel embedders.
Building the repository requires the .NET 11 SDK selected by `global.json` (11.0.100 or a later feature band).

The .NET 11 asset also tightens `DecompressionStream` to the Compression Standard: truncated input,
trailing bytes, and concatenated gzip members now error both sides with a `TypeError`. Supply one complete
member per stream and handle rejection from the writable and readable sides. The .NET 10 asset retains its
previous lenient stream-based decoder; valid compressed input works on both targets.

The `netstandard` and modern .NET targets are deliberately kept. `netstandard2.0` in particular is
what game engines and other embedded runtimes resolve against, and it costs far more to drop than
raising the .NET Framework floor does.

A consumer pinned to `net462`, `net47` or `net471` stays on the **4.16.x** line, which continues to
receive correctness and conformance fixes on the `4.x` branch.

.NET Framework support is expected to end with **v6**; treat v5 as the last major version that
carries a `net4x` target.

## 2. Removed API

This table is filled by the pull request that removes the member. A member that merely became
*less* accessible is listed here too: it breaks the same callers a deletion does.

| Removed | Replacement | PR |
| --- | --- | --- |
| `Options.StringCompilationAllowed` | `Options.Host.StringCompilationAllowed` — the property it already forwarded to | [#3304](https://github.com/sebastienros/jint/pull/3304) |
| `ExperimentalFeature.Generators` | nothing; generators are unconditional. The flag was `[Obsolete(error: true)]`, so nothing compiled against it. Bit 1 is not reused, so any other persisted `ExperimentalFeature` value keeps its meaning | [#3304](https://github.com/sebastienros/jint/pull/3304) |
| `TypeConverter.CheckObjectCoercible(Engine, JsValue)` | `TypeConverter.RequireObjectCoercible(Engine, JsValue)` — same behaviour, spec name | [#3304](https://github.com/sebastienros/jint/pull/3304) |
| `DeclarationBindingType` (enum) | nothing. It was public, had no members that anything read, and had exactly one reference in the repository: its own declaration | [#3304](https://github.com/sebastienros/jint/pull/3304) |
| `JsValue`'s `System.IConvertible` implementation | nothing. It was an explicit implementation, so `jsValue.ToInt32(...)` never compiled; only `((IConvertible) jsValue)` did, and 9 of its 17 members threw `NotImplementedException`. Use `JsValue.ToObject()`, or the `AsNumber()` / `AsString()` / `AsBoolean()` extension helpers | [#3304](https://github.com/sebastienros/jint/pull/3304) |
| `Realm()` (public parameterless constructor) | nothing. A `Realm` only makes sense as the one an `Engine` built; get it from `Engine.HostDefined` or `Host.InitializeShadowRealm`. It was `public` only inside `#if DEBUG`, plus the implicit constructor in Release, so the shipped package's surface differed from a source build's | [#3304](https://github.com/sebastienros/jint/pull/3304) |
| `Engine.ModuleOperations(Engine, IModuleLoader)` → `internal` | nothing. `Engine.Modules`' setter is `internal`, so an instance a host constructed could never be installed | [#3304](https://github.com/sebastienros/jint/pull/3304) |
| `JsMap(Engine, Realm)` → `internal` | nothing. It required a `Realm`, which a host has no supported way to obtain; `JsSet`'s equivalent was already `internal` | [#3304](https://github.com/sebastienros/jint/pull/3304) |
| The `Options` extension methods that mirrored a property — `Strict`, `Culture`, `LocalTimeZone`, `DebugMode`, `AllowClrWrite`, `LimitRecursion`, `SetTypeResolver` and sixteen more | the property they set — the full table is in [3.3](#3-3-options-is-configured-through-its-properties-3310) | [#3310](https://github.com/sebastienros/jint/pull/3310) |
| `JsValueExtensions.AsInstance<TInstance>(JsValue)` | `value as TInstance` for the answer that may be absent, `(TInstance) value` for the one that must not be — see [2.4](#2-4-the-four-spellings-of-as-are-gone) | [#3319](https://github.com/sebastienros/jint/pull/3319) |
| `JsValueExtensions.As<T>(JsValue)` (`where T : ObjectInstance`) | `value as T`. The `IsObject()` test it ran first is implied by the constraint, so the two are the same question | [#3319](https://github.com/sebastienros/jint/pull/3319) |
| `JsValueExtensions.TryCast<T>(JsValue)` | `value as T` — the body was exactly that, and it is not the `Try` pattern: no `bool`, no `out` | [#3319](https://github.com/sebastienros/jint/pull/3319) |
| `JsValueExtensions.TryCast<T>(JsValue, Action<JsValue> fail)` | `value is T t`, with the failure written where it happens — see [2.4](#2-4-the-four-spellings-of-as-are-gone) | [#3319](https://github.com/sebastienros/jint/pull/3319) |
| `Arguments.From(params JsValue[] o)` | nothing. It returned its own argument unchanged, so `Arguments.From(a, b)` and `new[] { a, b }` were the same array | [#3320](https://github.com/sebastienros/jint/pull/3320) |
| `Arguments.Skip(this JsValue[] args, int count)` | a slice copy — `args.AsSpan(count).ToArray()`, guarded for an argument list shorter than `count` — or `System.Linq.Enumerable.Skip`, which the same source text now binds to. See [2.5](#2-5-arguments-skip-no-longer-shadows-linq-s-skip) | [#3320](https://github.com/sebastienros/jint/pull/3320) |
| `AstExtensions` (the whole class, with its two `GetKey` overloads) → `internal` | nothing. `GetKey` extracts a property key from an Acornima expression and needs a live execution context to do it for a computed one, so it was never callable from host code at a meaningful moment; it appeared in IntelliSense for every host with `using Jint;` and an `Expression` in scope | [#3320](https://github.com/sebastienros/jint/pull/3320) |
| `GlobalSymbolRegistry()` (public parameterless constructor) → `internal` | nothing. The well-known symbols on it are `static` and still readable — `GlobalSymbolRegistry.Iterator` and its fourteen siblings are unchanged. The *instance* half holds the symbols one engine's `Symbol.for` created, and `Engine.GlobalSymbolRegistry` is `internal`, so a host-constructed registry could never be installed | [#3320](https://github.com/sebastienros/jint/pull/3320) |
| `ManualPromise(JsValue, Action<JsValue>, Action<JsValue>)` → `internal` | `Engine.Tasks.RegisterPromise()`, the only thing that ever returned one. Settling requires the resolving functions the engine built for that particular promise, so a hand-constructed handle settled nothing. The properties, `with` and `var (promise, resolve, reject) = …` are unchanged | [#3320](https://github.com/sebastienros/jint/pull/3320) |
| `ICldrProvider.SelectPluralCategory` (and `DefaultCldrProvider`'s override) | nothing. It took a `double`, which cannot carry the CLDR plural operands — `1` and `1.00` are different categories in most languages and the same `double` — so it could not implement plural selection correctly even if the engine had asked. `Intl.PluralRules`, `Intl.NumberFormat`, `Intl.RelativeTimeFormat` and `Intl.DurationFormat` all use the engine's own operand-aware rules | [#3336](https://github.com/sebastienros/jint/issues/3336) |
| `ICldrProvider.GetLikelySubtags` (and `DefaultCldrProvider`'s override) | nothing. It expressed only the *maximize* half of the Unicode Add/Remove Likely Subtags algorithm, and `Intl.Locale.prototype.minimize` needs both halves plus subtag-level lookups the signature has no room for. The table is a Unicode constant, not a locale opinion | [#3336](https://github.com/sebastienros/jint/issues/3336) |
| `WeekInfo.MinimalDays` | nothing. ECMA-402 removed `minimalDays` from `getWeekInfo()`'s result, and test262 asserts the keys are exactly `firstDay` and `weekend`, so no caller could ever have reached it | [#3336](https://github.com/sebastienros/jint/issues/3336) |
| `ICldrProvider.GetCompactPatterns` and the `CompactPatterns` type (with `DefaultCldrProvider`'s override) | nothing. `CompactPatterns` is a magnitude-to-pattern map with no plural dimension and no digit count, so it cannot express what compact notation actually needs: CLDR keys these patterns by plural category as well as by power of ten (`ru` long is `0 тысяча` / `0 тысячи` / `0 тысяч`), and the zero count in a CLDR pattern (`00 Tsd.`) is the rounding. Compact abbreviations come from the CLDR patterns embedded in the engine ([4.309](#4-309-compact-and-scientific-notation-are-the-locale-s-in-every-language)) | [#3354](https://github.com/sebastienros/jint/issues/3354) |
| `ICldrProvider.GetDateTimePatterns` and the `DateTimePatterns` type (with `DefaultCldrProvider`'s override) | nothing. It never had an implementation — the only one in the tree returned `null` unconditionally — so the syntax of its three pattern strings was never fixed, and .NET custom format strings and LDML skeletons disagree on the letters that matter (`yyyy` vs `y`, `tt` vs `a`, `ddd` vs `E`). Wiring it would have meant inventing that contract, and for the `dateStyle`/`timeStyle` pair alone: ECMA-402 resolves both out of the same `availableFormats` skeleton data the component options use, which three strings cannot carry | [#3354](https://github.com/sebastienros/jint/issues/3354) |
| `JsonSerializer.SerializeWithLimits(JsValue, ResultLimits)` | `new JsonSerializer(engine, limits).Serialize(value)` — the limits are the serializer's, the way `JsonParser`'s depth already was. See [2.6](#2-6-a-json-serializer-s-limits-are-its-own-not-an-argument-to-every-call) | [#3459](https://github.com/sebastienros/jint/pull/3459) |
| `JsonSerializer.Serialize(JsValue, JsValue, JsValue, ResultLimits)` | `new JsonSerializer(engine, limits).Serialize(value, replacer, space)` — see [2.6](#2-6-a-json-serializer-s-limits-are-its-own-not-an-argument-to-every-call) | [#3459](https://github.com/sebastienros/jint/pull/3459) |
| `JsonSerializer.Serialize(JsValue, IBufferWriter<byte>, ResultLimits)` | `new JsonSerializer(engine, limits).Serialize(value, writer)` — see [2.6](#2-6-a-json-serializer-s-limits-are-its-own-not-an-argument-to-every-call) | [#3459](https://github.com/sebastienros/jint/pull/3459) |
| `JsonSerializer.Serialize(JsValue, JsValue, JsValue, IBufferWriter<byte>, ResultLimits)` | `new JsonSerializer(engine, limits).Serialize(value, replacer, space, writer)` — see [2.6](#2-6-a-json-serializer-s-limits-are-its-own-not-an-argument-to-every-call) | [#3459](https://github.com/sebastienros/jint/pull/3459) |
| `ObjectInstance.GetOwnProperties()` → **no longer `virtual`** | nothing to call instead — the method is still there, and still public. What is gone is the ability to *override* it: it is derived from `GetOwnPropertyKeys` + `GetOwnProperty` now. A host that overrode it declares the same properties by overriding `GetOwnPropertyKeys` (and `ProbeOwnProperty` beside it), which is what every script-visible enumeration already read — see [2.6](#2-7-getownproperties-is-derived-not-overridden-3461) | [#3461](https://github.com/sebastienros/jint/pull/3461) |
| `ICldrProvider.GetSupportedCalendars` (and `DefaultCldrProvider`'s override) | `ICalendarProvider.GetSupportedCalendars`. ECMA-402 has one list of calendars, not two, and defines it as the calendars the implementation can format — which in Jint means the ones it can *convert*, because that is what formatting a non-ISO calendar goes through. A calendar with conversions and no names still formats numerically; one with names and no conversions cannot be formatted at all. Adding a calendar was already three overrides on `ICalendarProvider`, and it now reaches `Intl` as well as `Temporal` | [#3404](https://github.com/sebastienros/jint/issues/3404) |
| `JsRegExp.Value` (the `System.Text.RegularExpressions.Regex` behind a `RegExp`) | nothing for a pattern written in script: it runs on Jint's own ECMAScript engine, and .NET `Regex` is not one, so there is no equivalent to hand out. A `Regex` the host supplied still round-trips — `ToObject()` on it returns that `Regex` — and a script `RegExp` now converts to the `JsRegExp` itself. See [4.161](#4-161-every-regular-expression-runs-on-one-ecmascript-engine) | [#4300](https://github.com/sebastienros/jint/pull/4300) |
| `JsRegExp.ParseResult` (Acornima's `RegExpParseResult`) | `JsRegExp.Source` and `JsRegExp.Flags`. The parse result was where the .NET adaptation lived; with the adaptation gone it carried nothing a host could use | [#4300](https://github.com/sebastienros/jint/pull/4300) |
| `IParsingOptions.CompileRegex`, `ScriptParsingOptions.CompileRegex`, `ModuleParsingOptions.CompileRegex` | nothing. They chose between interpreted and `RegexOptions.Compiled` .NET regexes, and no pattern written in script is a .NET regex any more; compiled patterns are cached process-wide whatever the options say | [#4300](https://github.com/sebastienros/jint/pull/4300) |

### 2.1 Sealed types

`Options` and all nineteen of its nested option groups are now `sealed`. None had a virtual member, so a
subclass overrode nothing — and `Options.Clone()` is `MemberwiseClone`-based, so it silently sliced one.

```c#
// 4.16.x — compiled, and Clone() returned an Options, not a MyOptions
class MyOptions : Options { }

// 5.x — configure through the options object instead of subclassing it
var engine = new Engine(options => { options.Strict = true; /* … */ });
```

The sealed groups: `CacheOptions`, `ConsoleOptions`, `ConstraintOptions`, `CoverageOptions`,
`DebuggerOptions`, `DiagnosticsOptions`, `FetchOptions`, `HostOptions`, `InteropOptions`, `IntlOptions`,
`JsonOptions`, `MessagingOptions`, `ModuleOptions`, `ProfilingOptions`, `StorageOptions`, `TemporalOptions`,
`TimerOptions`, `WebApiOptions`, `WorkerOptions` (`ParsingOptions` already was).

`Engine`'s facets — `Engine.AdvancedOperations`, `Engine.ConstraintOperations`,
`Engine.ModuleOperations`, and the three [§3.13](#3-13-engine-advanced-is-split-by-concern-3351) adds
(`Engine.TaskOperations`, `Engine.WebApiOperations`, `Engine.DiagnosticOperations`) — are `sealed`
([#3320](https://github.com/sebastienros/jint/pull/3320)). Each one's only constructor is `internal` and each
is handed out by an `Engine` that built it, so nothing outside the assembly could have derived from one; they
were the last nested public classes left unsealed.

### 2.2 The declared non-contracts now say so to the compiler

`Jint/AGENTS.md` has always said that a few public types are diagnostics rather than contracts — what they
report names an internal representation, so the answer may change in any release and the types may gain
members. Nothing in the type system said so. They now carry
`[Experimental("JINT0001")]`, which is a compiler **error** at the call site until it is acknowledged:

| Marked | |
| --- | --- |
| `ObjectRepresentation`, `Engine.Diagnostics.GetObjectRepresentation` | to *assert* an object is shaped, use `Engine.Advanced.HasSharedShape`, which **is** a contract and is not marked |
| `Engine.Diagnostics.GetMemoryReport` and the `Jint.Diagnostics` records (`EngineMemoryReport`, `HandlerTreeCacheReport`, `InteropCacheReport`, `PoolReport`, `ObjectCensusReport`) | |
| `InteropConversionDiagnostics`, `Engine.Diagnostics.GetInteropConversionDiagnostics` | |

```c#
#pragma warning disable JINT0001 // Jint diagnostic API, deliberately outside the compatibility contract
    var report = engine.Diagnostics.GetMemoryReport();
#pragma warning restore JINT0001
```

or, for a host that logs one on every request, `<NoWarn>$(NoWarn);JINT0001</NoWarn>` once in the project
file. The identifier is stable: a member marked `JINT0001` keeps that identifier for as long as it is marked,
so the suppression does not have to be revisited.

**`JINT0002` is the second identifier, and it means something different.** A member marked with it is
*preview*: the capability is settled and the shape of it is not, so its types may gain members, its enums may
gain values and the text it produces may change in any release. `Diagnostics.ValueInspector` and the
description types it answers with, the sampling profiler (`Engine.Diagnostics.StartSampling`,
`SamplingOptions`, `SampledProfile`) and `Options.WebApi.Fetch.Observer` carry it today. It is acknowledged
exactly as `JINT0001` is — a `#pragma warning disable` at the call site, or
`<NoWarn>$(NoWarn);JINT0002</NoWarn>` once in the project file — and the two are separate identifiers on
purpose, so suppressing the preview area does not also suppress the non-contract one.

Two things this deliberately does *not* mark. `Engine.Tasks.ProcessTasks` is the canonical host loop —
every host with timers, promises or workers must call it — so its stale "this API may break and change
behavior!" line was corrected rather than promoted to an attribute. `Engine.Tasks.RegisterPromise` is a
real capability rather than a report about an internal representation, so its equally stale
"EXPERIMENTAL! Subject to change." banner was removed for the same reason: once the attribute exists, the
word has to mean one thing.

### 2.3 `UnwrapIfPromise()` honours the configured promise timeout

`JsValueExtensions.UnwrapIfPromise()` — the overload with no arguments — hard-coded ten seconds instead of
reading `Options.Constraints.PromiseTimeout`, whose default is also ten seconds. A host that configured a
different value was silently ignored. It now reads the promise's own engine. Nothing changes for a host that
left the default, and the `TimeSpan` and `CancellationToken` overloads are untouched.

### 2.4 The four spellings of `as` are gone

`JsValueExtensions` carried four ways to narrow a `JsValue` to a concrete runtime type — `As<T>()`,
`AsInstance<TInstance>()` and two `TryCast<T>()` overloads — and each was C#'s own `as` with a method name
around it. Narrowing goes back to the language: `value as JsArray` for the answer that may be absent,
`value is JsArray array` for the checked binding, `(JsArray) value` for the one that must not be absent.

One of the four was also wrong. `AsInstance<TInstance>()` was declared to return a **non-nullable**
`TInstance` and returned `null` whenever the value was not one, so the caller's nullable flow analysis was
told the result could not be null, no check was written, and the `NullReferenceException` surfaced somewhere
else entirely:

```c#
// 4.16.x — compiled with no warning, and threw at the second line, not the first
JsArray array = engine.Evaluate("({ a: 1 })").AsInstance<JsArray>();
var first = array.Get(0);

// 5.x — the compiler types the answer JsArray? and will not let the second line past a check
var array = engine.Evaluate("({ a: 1 })") as JsArray;
var first = array?.Get(0);
```

Note that the two failure modes it had are now one. `AsInstance<TInstance>()` threw `ArgumentException` for a
non-object and returned `null` for an object of the wrong type; `(TInstance) value` throws
`InvalidCastException` for both, and `value as TInstance` answers `null` for both.

The `Action<JsValue> fail` overload of `TryCast<T>()` is the least obvious replacement, because it was a
"Try" that invoked a failure **callback** and then returned `null` — a control-flow idiom with no precedent
in the BCL. Write the failure where it happens:

```c#
// 4.16.x
private UuidInstance EnsureUuidInstance(JsValue thisObject)
{
    return thisObject.TryCast<UuidInstance>(
        value => throw new JavaScriptException(Engine.Realm.Intrinsics.TypeError, "Invalid Uuid"));
}

// 5.x
private UuidInstance EnsureUuidInstance(JsValue thisObject)
{
    if (thisObject is not UuidInstance instance)
    {
        throw new JavaScriptException(Engine.Realm.Intrinsics.TypeError, "Invalid Uuid");
    }

    return instance;
}
```

That is the actual before/after of a prototype in this repository's own test suite, which was the only caller
of the overload anywhere in the tree.
### 2.5 `Arguments.Skip` no longer shadows LINQ's `Skip`

`Arguments.Skip(this JsValue[], int)` was an extension method on `JsValue[]`, and `JsValue[]` is a more
specific receiver than `IEnumerable<TSource>`. So in any file with both `using System.Linq;` and
`using Jint.Runtime;` — which is what a host function's file looks like — overload resolution preferred it,
and `args.Skip(1)` meant Jint's eager, array-allocating copy rather than LINQ's lazy one. Same source text,
different method, no diagnostic; the allocation was per host-function call.

```c#
// inside a host function, with both `using System.Linq;` and `using Jint.Runtime;` in scope

// 4.16.x
var rest = args.Skip(1);                                            // JsValue[], eagerly copied

// 5.x — the same text, now Enumerable.Skip
var rest = args.Skip(1);                                            // IEnumerable<JsValue>, deferred
JsValue[] copy = args.Length > 1 ? args.AsSpan(1).ToArray() : [];   // what 4.16.x handed back
```

The length test in that last line is not decoration: a script may call a host function with fewer arguments
than it reads, `Arguments.Skip` answered an empty array for that, and `AsSpan(start)` throws when `start`
is past the end.

A call site that needed the array is a compile error wherever an array is expected, which is most of them.
Where the result flows straight into something taking an `IEnumerable<JsValue>` it keeps compiling and
becomes lazy instead — so grep for `.Skip(` in code that also has `using Jint.Runtime;`. `Arguments.At`,
the other extension on that class, is unaffected and stays: it has no LINQ counterpart to collide with.

### 2.6 A JSON serializer's limits are its own, not an argument to every call

`JsonSerializer` had eight ways to serialize: four that used `Options.ResultLimits`, three that took a
`ResultLimits` as a trailing argument, and `SerializeWithLimits`, which is the three-argument overload with
its replacer and space omitted. The trailing argument had to be repeated at every call site that wanted it,
and forgetting it silently fell back to the engine's limits — which default to unlimited.

The limits are now constructor state, the way `JsonParser`'s `maxDepth` already was, and the eight collapse
to four:

```c#
// 4.16.x
var serializer = new JsonSerializer(engine);
var a = serializer.SerializeWithLimits(value, limits);
var b = serializer.Serialize(value, replacer, space, limits);
var c = serializer.Serialize(value, writer, limits);
var d = serializer.Serialize(value, replacer, space, writer, limits);

// 5.x
var serializer = new JsonSerializer(engine, limits);
var a = serializer.Serialize(value);
var b = serializer.Serialize(value, replacer, space);
var c = serializer.Serialize(value, writer);
var d = serializer.Serialize(value, replacer, space, writer);
```

`new JsonSerializer(engine)` is unchanged and still takes `Options.ResultLimits`; the instance now reads it
once, at construction, instead of once per call. That is not observable — an engine's `Options` are frozen
by the time anything can serialize through it — but it is why one instance can no longer serve two policies.
A host that used the trailing argument to vary limits per call holds one serializer per policy instead, or
constructs one per call as `JSON.stringify` does.
### 2.7 `GetOwnProperties` is derived, not overridden ([#3461](https://github.com/sebastienros/jint/pull/3461))

`ObjectInstance.GetOwnProperties()` used to be a `virtual` that a host could override to declare the
properties it projects out of native state. It was the wrong one to reach for, and its name is why:
**nothing script-visible ever called it.** `Object.keys` / `values` / `entries`, `for..in`, object spread
and rest, `Object.assign`, `JSON.stringify` and `JsonSerializer` list keys through `GetOwnPropertyKeys` and
filter them with `ProbeOwnProperty`. A host that overrode `GetOwnProperties` alone therefore shipped an
object whose properties script could not enumerate — and a host that did the right thing and overrode the
key hooks alone shipped one that `GetOwnProperties`' own consumers could not see, of which the CLR
conversion behind `ToObject()` and the debugger are the two an embedder meets.

It is now non-virtual and derived: the keys come from `GetOwnPropertyKeys`, each descriptor from
`GetOwnProperty`, and a key whose descriptor is absent is skipped. One pair of overrides answers everything.

```c#
// 4.16.x — two independent declarations of the same fact, and only one of them was read by script
public override IEnumerable<KeyValuePair<JsValue, PropertyDescriptor>> GetOwnProperties()
{
    foreach (var field in _fields)
    {
        yield return new KeyValuePair<JsValue, PropertyDescriptor>(
            new JsString(field.Key),
            new PropertyDescriptor(field.Value, PropertyFlag.ConfigurableEnumerableWritable));
    }
}

// 5.x — declare the keys; GetOwnProperties, the CLR conversion and the debugger all follow
public override List<JsValue> GetOwnPropertyKeys(Types types = Types.String | Types.Symbol)
{
    var keys = new List<JsValue>();
    if ((types & Types.String) != Types.Empty)
    {
        foreach (var field in _fields)
        {
            keys.Add(new JsString(field.Key));
        }
    }

    keys.AddRange(base.GetOwnPropertyKeys(types));
    return keys;
}

// and, so existence and enumerability cost no descriptor
protected override OwnPropertyProbe ProbeOwnProperty(JsValue property) => /* ... */;
```

Better still, do not write either: `NamedPropertyObject` (a named record) and `ArrayLikeObject` (a live
indexed collection) derive the whole coherence matrix from two or three members and seal the rest.

The in-box overrides are gone with it — `ArrayInstance`, `Function`, `JsRegExp`, `StringInstance`,
`ObjectWrapper`, `ArrayLikeObject`, `NamedPropertyObject` and six others each declared their keys twice, and
now declare them once. Two of those pairs did not agree; see [4.45](#4-45-getownproperties-reports-what-the-key-enumerations-report-3461).

### 2.8 `Jint.Browser.Playwright` is gone; drive the page over CDP instead

The preview package `Jint.Browser.Playwright` — a direct implementation of Microsoft.Playwright's public
browser interfaces over `Jint.Browser`, entered through `JintPlaywright.BrowserType` — is removed and will
not ship in 5.0. It was never released outside the preview feed.

**Why.** Playwright for .NET's interfaces are not an extension point. Its own code casts them straight to
the concrete implementation types, so an object that is not Playwright's own cannot be passed back in:
`Assertions.Expect(ILocator)` constructs a `LocatorAssertions` whose constructor runs `(Locator)locator`,
`Assertions.Expect(IPage)` a `PageAssertions` whose constructor runs `(Page)page`, and
`IBrowserContext.NewCDPSessionAsync(IPage)` reads `((Page)page).Guid`. And `IPlaywright` names exactly three
browsers — `Chromium`, `Firefox` and `Webkit`, with `PlaywrightImpl`'s indexer throwing
`ArgumentException("Unknown browser type: …")` for a fourth — so the thing the package was for, pointing
existing Playwright code at Jint, was never reachable.

**What to use instead.** Real Microsoft.Playwright, over the Chrome DevTools Protocol. `Jint.Browser` serves
the protocol for a page it is already running, and Playwright attaches to it the same way it attaches to a
Chrome you did not launch:

```csharp
using Microsoft.Playwright;

// The endpoint: the jint-browser tool, or a DevToolsServer your own process starts.
//   jint-browser serve --host 127.0.0.1 --port 9222
using var playwright = await Playwright.CreateAsync();
await using var browser = await playwright.Chromium.ConnectOverCDPAsync("http://127.0.0.1:9222");

// connectOverCDP adopts the browser's existing contexts rather than making one.
var page = await browser.Contexts[0].NewPageAsync();
try
{
    await page.SetContentAsync("""
        <button id="save" onclick="document.querySelector('#saved').hidden = false">
          Save
        </button>
        <p id="saved" hidden>Saved</p>
        """);
    await Assertions.Expect(page.Locator("#saved")).ToBeHiddenAsync();
    await page.Locator("#save").ClickAsync();
    await Assertions.Expect(page.Locator("#saved")).ToBeVisibleAsync();
}
finally
{
    await page.CloseAsync();
}
```

That path is real Playwright throughout — its locators, its waiting, its assertions — and it is the one the
`browser clients` CI leg exercises on every run. No browser executable and no `playwright install` step is
involved; the driver is Playwright's own Node process, talking to Jint. See
[Serve CDP](../packages/jint-browser-tool/serve-cdp.md). Anything that needs pixels — screenshots, PDF,
video — was outside the removed package as well, because this browser has no renderer.

## 3. Renamed and reshaped API

### 3.1 The `string` overloads of `Engine.Call` and `Engine.Construct` are gone ([#3309](https://github.com/sebastienros/jint/pull/3309))

`Engine.Call(string)` and `Engine.Construct(string)` passed their argument to `Evaluate`, so they compiled
and ran it as JavaScript. Their XML docs said "the name of the callable" and "the name of the constructor to
call", and the identically documented `Engine.Invoke(string)` beside them did a literal property lookup on
the global object — so `engine.Call(name)` with a host-supplied `name` was an arbitrary-execution sink that
nothing in the API said was one ([#3289](https://github.com/sebastienros/jint/issues/3289)).

A `string` now names **one property of the global object** wherever it reaches an invocation entry, which is
the same name `SetValue(string, …)` writes, and `Invoke` is the only entry that takes one.

```c#
// 4.16.x — the string was parsed and executed
engine.Call("add", 1, 2);
engine.Construct("MyCtor", arg);

// 5.x — a property of the global object, by that name
engine.Invoke("add", 1, 2);
engine.Construct(engine.GetValue("MyCtor"), arg);
```

For a nested callable, read the value and call it — `Invoke("api.add")` looks for a global literally called
`api.add`, in v5 as in 4.16:

```c#
// 4.16.x — worked, because the string was evaluated
engine.Call("api.add", 1, 2);

// 5.x
var add = engine.GetValue(engine.GetValue("api"), "add");
engine.Invoke(add, 1, 2);
```

A `class`, `let` or `const` declaration is a **lexical binding of the global environment**, not a property
of the global object, so `GetValue` cannot read one — evaluate the identifier instead. `var` and `function`
declarations, and anything `SetValue` installed, are properties and `GetValue` reads them:

```c#
// 4.16.x
engine.Construct("MyClass", arg);

// 5.x
engine.Construct(engine.Evaluate("MyClass"), arg);
```

And if evaluating source really was the intent, say so:

```c#
// 5.x
engine.Evaluate("api.add").Call(1, 2);
```

**A call site that is not updated is not necessarily a compile error.** `JsValue` has an implicit conversion
from `string`, so `engine.Call("add", 1, 2)` still compiles and binds to
`Call(JsValue, params JsValue[])` — where the callable is the *string* `"add"`, which is not callable, so it
throws `ArgumentException` on the first execution instead of running anything. Grep for `.Call("` and
`.Construct("` rather than relying on the compiler.

### 3.2 `Evaluate` and `Execute` are one overload each, plus the prepared form ([#3309](https://github.com/sebastienros/jint/pull/3309))

Each family had four overloads for what is one operation with two optional arguments. `source` and
`parsingOptions` are now optional parameters of a single method, so eight public overloads become four.
Only the call passing parsing options without a source name has to change:

```c#
// 4.16.x
engine.Evaluate(code, parsingOptions);
engine.Execute(code, parsingOptions);

// 5.x
engine.Evaluate(code, parsingOptions: parsingOptions);
engine.Execute(code, parsingOptions: parsingOptions);
```

`Evaluate(code)`, `Evaluate(code, source)`, `Evaluate(code, source, parsingOptions)` and the
`Prepared<Script>` overload are unchanged, and so are their `Execute` counterparts.

`EvaluateAsync` and `ExecuteAsync` deliberately take no parsing options: prepare the source once with
`Engine.PrepareScript` and pass the result to the `Prepared<Script>` overload, which is also the cheaper
thing to do when the same source runs more than once. `ExecuteAsync(in Prepared<Script>, CancellationToken)`
is new in v5 — `EvaluateAsync` already had it.
### 3.3 `Options` is configured through its properties ([#3310](https://github.com/sebastienros/jint/pull/3310))

`Options` and its groups carry every setting as a property. Through 4.16.x about twenty extension methods
mirrored one of those properties one for one, so most settings had two spellings and the class that held
them described itself as a "compatibility layer to allow fluent syntax". Those mirrors are gone: **assign
the property**.

```c#
// 4.16.x
var engine = new Engine(options => options
    .Strict()
    .AllowClrWrite()
    .LimitRecursion(64));

// 5.x
var engine = new Engine(options =>
{
    options.Strict = true;
    options.Interop.AllowWrite = true;
    options.Constraints.MaxRecursionDepth = 64;
});
```

Every deleted method and the property that replaces it:

| 4.16.x | 5.x |
| --- | --- |
| `options.Strict(v)` | `options.Strict = v;` |
| `options.RetainFunctionSourceText(v)` | `options.RetainFunctionSourceText = v;` |
| `options.Culture(c)` | `options.Culture = c;` |
| `options.LocalTimeZone(tz)` | `options.TimeZone = tz;` |
| `options.DebugMode(v)` | `options.Debugger.Enabled = v;` |
| `options.InitialStepMode(m)` | `options.Debugger.InitialStepMode = m;` |
| `options.DebuggerStatementHandling(h)` | `options.Debugger.StatementHandling = h;` |
| `options.DisableStringCompilation(v)` | `options.Host.StringCompilationAllowed = !v;` |
| `options.AllowClrWrite(v)` | `options.Interop.AllowWrite = v;` |
| `options.AllowOperatorOverloading(v)` | `options.Interop.AllowOperatorOverloading = v;` |
| `options.PreferJsPrototypeMethods(v)` | `options.Interop.PreferJsPrototypeMethods = v;` |
| `options.ChainClrExceptions(v)` | `options.Interop.ChainClrExceptionAsInnerException = v;` |
| `options.SetWrapObjectHandler(h)` | `options.Interop.WrapObjectHandler = h;` |
| `options.SetBuildCallStackHandler(h)` | `options.Interop.BuildCallStackHandler = h;` |
| `options.SetMemberAccessor(a)` | `options.Interop.MemberAccessor = a;` |
| `options.SetTypeResolver(r)` | `options.Interop.TypeResolver = r;` |
| `options.DecorateClrExceptionErrors(d)` | `options.Interop.ClrExceptionErrorDecorator = d;` |
| `options.DecorateClrResolutionErrors(d)` | `options.Interop.ClrResolutionErrorDecorator = d;` |
| `options.CatchClrExceptions(handler)` | `options.Interop.ExceptionHandler = handler;` |
| `options.LimitRecursion(n)` | `options.Constraints.MaxRecursionDepth = n;` |
| `options.RegexTimeoutInterval(t)` | `options.Constraints.RegexTimeout = t;` |
| `options.MaxArraySize(n)` | `options.Constraints.MaxArraySize = n;` |
| `options.MaxJsonParseDepth(n)` | `options.Json.MaxParseDepth = n;` |

`options.CatchClrExceptions()` — the parameterless one — stays: it is the preset every host writes,
`Interop.ExceptionHandler = static _ => true`.

Note that a property assignment is an expression, so a one-setting configuration callback still fits on one
line (`new Engine(o => o.Strict = true)`); a chain of two or more becomes a statement block.

### 3.4 The surviving extension methods have one verb per intent ([#3310](https://github.com/sebastienros/jint/pull/3310))

What is left on `Options` is only what an assignment cannot do — install a subsystem, append to a registry,
register a factory, set two coupled values at once, apply a profile — and the verb now says which:

| verb | intent |
| --- | --- |
| `Use*` | installs a subsystem the engine otherwise does not have |
| `Add*` / `Remove*` | appends to, or prunes, a registry that holds many |
| `Allow*` | grants script a capability that is denied by default |
| `Limit*` | registers a built-in budget constraint |
| `Observe*` | registers a built-in constraint that watches host state |
| `Set*` | replaces one host-supplied service an assignment cannot express |
| `For*` | applies a named profile |
| `Expose*` | widens what script may see, across more than one group |
| `Catch*` | routes CLR exceptions into script |
| `Configure` | runs a callback against the engine being built |
| `Validate*` / `Ensure*` | inspects configuration; never changes it |

The renames that follow from it:

| 4.16.x | 5.x |
| --- | --- |
| `options.EnableModules(path)` / `(loader)` | `options.UseModules(path)` / `(loader)` |
| `options.MaxStatements(n)` | `options.LimitStatements(n)` |
| `options.TimeoutInterval(t)` | `options.LimitExecutionTime(t)` |
| `options.CancellationToken(token)` | `options.ObserveCancellation(token)` |
| `options.Constraint(c)` / `(factory)` | `options.AddConstraint(c)` / `(factory)` |
| `options.WithoutConstraint(predicate)` | `options.RemoveConstraints(predicate)` |

```c#
// 4.16.x
var options = new Options()
    .EnableModules(loader)
    .MaxStatements(100_000)
    .TimeoutInterval(TimeSpan.FromSeconds(2))
    .CancellationToken(requestAborted)
    .Constraint(static () => new OperationDeadlineConstraint());

// 5.x
var options = new Options()
    .UseModules(loader)
    .LimitStatements(100_000)
    .LimitExecutionTime(TimeSpan.FromSeconds(2))
    .ObserveCancellation(requestAborted)
    .AddConstraint(static () => new OperationDeadlineConstraint());
```

`LimitStatements` additionally lost its parameter default. `MaxStatements()` written with no argument passed
`0`, which the helper reads as *no limit* — the opposite of what it looked like. Say the number.

### 3.5 A reference resolver and its interests are one registration ([#3310](https://github.com/sebastienros/jint/pull/3310))

`Options.ReferenceResolver` and `Options.ReferenceResolverInterests` are read-only now, and
`SetReferencesResolver` is `SetReferenceResolver` with the interests defaulted. The two values were always
one registration — an interest set describes one particular resolver — and while both were settable, the
resolver's setter silently reset the interests to `All`, so the same two assignments meant different things
depending on the order they were written in.

```c#
// 4.16.x — this narrows nothing: assigning the resolver reset the interests afterwards
options.ReferenceResolverInterests = ReferenceResolverInterests.NullishPropertyBase;
options.ReferenceResolver = new MyResolver();

// 5.x — one call, so the order cannot be got wrong
options.SetReferenceResolver(new MyResolver(), ReferenceResolverInterests.NullishPropertyBase);

// and with no interests named, the resolver is consulted for everything, as before
options.SetReferenceResolver(new MyResolver());
```

### 3.6 `Options.Json` is read-only, like every other group ([#3310](https://github.com/sebastienros/jint/pull/3310))

Every option group — including `Options.Json`, which was the only one with a public setter — is now a
read-only property materialized on first access. A host that replaced the whole group assigns into it
instead:

```c#
// 4.16.x
options.Json = new Options.JsonOptions { MaxParseDepth = 32 };

// 5.x
options.Json.MaxParseDepth = 32;
```

Two things follow that are not visible in a signature. A default `Options` now allocates **no** group at all,
where it used to allocate ten eagerly; and `ForUntrustedCode`'s private snapshot copies every group rather
than the six it happened to name, so a group added later cannot silently escape the profile.

### 3.7 `ShadowRealm.SetValue` is `Engine.SetValue`, mirrored ([#3321](https://github.com/sebastienros/jint/pull/3321))

The two are the same API pointed at different global objects, and they had drifted. `ShadowRealm` was
missing three overloads, disagreed about `null`, and — the part that mattered — carried its trimming
annotation on the wrong overload. All of it now matches, member for member:

| | 4.16.x | 5.x |
| --- | --- | --- |
| `SetValue(string, Delegate)` | `[RequiresUnreferencedCode("User supplied delegate")]` | no annotation, as on the engine |
| `SetValue(string, object)` | no annotation | `SetValue(string, object?)`, `[RequiresUnreferencedCode]` with the engine's message |
| `SetValue(string, string)` | throws `ArgumentNullException` on `null` | `SetValue(string, string?)`; `null` registers as JavaScript `null` |
| `SetValue(string, Type)` | — | added |
| `SetValue<T>(string, T)` | — | added |
| `SetValue<T>(string, T[])` | — | added |

The annotation swap is the reason to read this section. A delegate registration reflects over nothing a
trimmer can remove, so the warning was noise; the `object` overload is the one that resolves members from a
runtime type, and it was silent. A trimming host projecting a host object into a shadow realm therefore got
no diagnostic, and a trimmed-away member read as `undefined` at run time. See
[§6.3](#6-3-apis-that-now-warn) for what the message says and what to do about it.

Two consequences worth knowing. Passing a typed variable now picks `SetValue<T>` rather than
`SetValue(string, object)`, which is an improvement — `[DynamicallyAccessedMembers]` preserves what Jint
reflects over — but it also means a delegate registration wants the same cast the engine's does
(`(Delegate) new Func<int, int>(…)`, see [§6.4](#6-4-what-you-owe-your-own-project)). And every overload now
takes the engine's host-call reservation for the duration of the write, exactly as
`ShadowRealm.Evaluate` already did, so registering a value from another thread while the engine is running
is rejected with `InvalidOperationException` instead of racing the global object.
### 3.8 The option registries are `OptionsList<T>` ([#3327](https://github.com/sebastienros/jint/pull/3327))

Six registries changed type from `List<T>` to `OptionsList<T>`, so that they can refuse a change after an
engine has read them — see [4.16](#4-16-options-is-configuration-until-an-engine-reads-it-and-frozen-afterwards-3327),
which is the reason. `OptionsList<T>` is an `IList<T>` and an `IReadOnlyList<T>` with `AddRange`, `RemoveAll`
and `ToArray`, so the calls a host already writes compile unchanged:

```c#
// compiles in both
options.Interop.ExtensionMethodTypes.Add(typeof(StringExtensions));
options.Interop.AllowedAssemblies.AddRange(assemblies);
foreach (var converter in options.Interop.ObjectConverters) { /* … */ }
```

What does not compile is **replacing** one wholesale. `Options.Interop.AllowedAssemblies` was the only one
with a public setter, and lost it:

```c#
// 4.16.x
options.Interop.AllowedAssemblies = new List<Assembly> { typeof(Foo).Assembly };

// 5.x
options.Interop.AllowedAssemblies.Clear();
options.Interop.AllowedAssemblies.Add(typeof(Foo).Assembly);
```

The six are `Interop.ExtensionMethodTypes`, `Interop.ObjectConverters`, `Interop.ImmutableCrossingTypes`,
`Interop.AllowedAssemblies`, `Constraints.Constraints` and `WebApi.Fetch.AllowedSchemes`. A variable or
parameter declared `List<T>` and assigned from one needs its type changed; `IList<T>`, `IReadOnlyList<T>`,
`IEnumerable<T>` and `var` are unaffected.


### 3.9 `ManualPromise` settles with a CLR value ([#3329](https://github.com/sebastienros/jint/issues/3329))

`Engine.Tasks.RegisterPromise()`'s resolve and reject callbacks took a `JsValue`. They now take an
`object?`, and the conversion runs inside the enqueued settlement job — on the engine's thread — rather than
wherever the callback was invoked.

```c#
var manual = engine.Tasks.RegisterPromise();

// 4.16.x - the conversion is on whatever thread the completion landed on
_ = Task.Run(async () => manual.Resolve(JsValue.FromObject(engine, await FetchAsync(url))));

// 5.x - hand over the CLR value; the engine converts it on its own turn
_ = Task.Run(async () => manual.Resolve(await FetchAsync(url)));
```

Most code needs no edit. `JsValue` converts to `object?` implicitly and `JsValue.FromObject` returns a
`JsValue` unchanged, so every `resolve(someJsValue)` call site compiles and behaves as before, and
`var (promise, resolve, reject) = engine.Tasks.RegisterPromise();` still deconstructs. What does need an
edit is a callback stored in an explicitly typed `Action<JsValue>` local, field or parameter — change it to
`Action<object?>`.

One behaviour is newly defined rather than changed: `Resolve(null)` settles with `JsValue.Null`, where it
used to put a null reference into a non-nullable `JsValue` parameter.

The reason for the change is that the old signature had no safe call site. A host settling from a `Task`
continuation holds a CLR value, and a `JsValue` belongs to the engine that built it — so converting where the
callback runs is a write into an engine another thread may be inside. Jint had the safe shape internally all
along (`RegisterPromiseWithClrValue`, used by `ExperimentalFeature.TaskInterop` for exactly this reason);
both registrations are now one.
### 3.10 `ArrayLikeObject` seals the three members a named getter used to override ([#3338](https://github.com/sebastienros/jint/pull/3338))

`ArrayLikeObject` derives a whole property model from `Length` and `TryGetIndex` and seals almost all of
it, so a subclass cannot make the parts disagree. Three members were left open, and the type's own
documentation told a host wanting a **named** member to override them:

```c#
// 4.16.x / early 5.0 previews — no longer compiles
public override PropertyDescriptor GetOwnProperty(JsValue property) { /* answer "last", else base */ }
public override List<JsValue> GetOwnPropertyKeys(Types types = Types.String | Types.Symbol) { /* add "last" */ }
public override IEnumerable<KeyValuePair<JsValue, PropertyDescriptor>> GetOwnProperties() { /* …and here too */ }
```

That was a trap with the same shape as the one `NamedPropertyObject` was created to close. The three had to
be kept mutually consistent by hand, and `GetOwnProperties` is **not** the enumeration hook — the key
enumerations go through `GetOwnPropertyKeys` — so the natural two-member version was visible to
`Object.keys` and invisible to `GetOwnProperties`' real consumers. Measured against this repository's own
worked example: `Object.keys(list)` answered `0,1,2,last` while `list.ToObject()` answered `0,1,2`. And
`ProbeOwnProperty` was already sealed with nothing to answer a named key from, so every `in`,
`hasOwnProperty` and `Object.keys` about `last` materialized a `PropertyDescriptor`.

All three are `sealed override` in v5. Declare the named member instead — the same hooks
`NamedPropertyObject` publishes, here with empty defaults so a collection with no named state declares
nothing:

```c#
protected override int NameCount => _items.Count == 0 ? 0 : 1;

protected override string NameAt(int index) => "last";

protected override bool TryGetNamedValue(string name, out JsValue value)
{
    if (_items.Count > 0 && name == "last") { value = _items[^1]; return true; }
    value = JsValue.Undefined;
    return false;
}
```

The base class derives `GetOwnProperty`, `TryGetOwnPropertyValue`, `ProbeOwnProperty`, both key
enumerations, `Set`, `Delete` and `DefineOwnProperty` from those, so the named key is now visible to every
enumeration including the CLR conversion, and reaches the probe lane it could not reach before. See
[§5.3](#5-3-host-objects-one-hook-set-for-named-properties-3338) for the whole hook set. A collection whose named
member genuinely needs to intercept reads that resolve on its *prototype* was never served by this class —
`Get` has always been sealed — and stays on plain `ObjectInstance`.

### 3.11 The two converters are abstract classes, and a registration says what it converts ([#3346](https://github.com/sebastienros/jint/pull/3346))

`IObjectConverter` is now `ObjectConverter` and `ITypeConverter` is now `ClrTypeConverter`, both public
abstract classes. The rename of the second one avoids an ambiguity that an interface never had: `TypeConverter`
would have collided with `Jint.Runtime.TypeConverter`, which is public and which hosts do call.

```c#
// 4.16.x
public sealed class MyConverter : IObjectConverter
{
    public bool TryConvert(Engine engine, object value, out JsValue? result) { … }
}

// 5.0
public sealed class MyConverter : ObjectConverter
{
    public override bool TryConvert(Engine engine, object value, out JsValue? result) { … }
}
```

Same shape for `ITypeConverter` → `ClrTypeConverter` (`Convert` and `TryConvert` become `override`), and for
anything typed as one of them: `Engine.TypeConverter`, `Options.Interop.ObjectConverters`,
`AddObjectConverter`, `SetTypeConverter`. A converter deriving from `DefaultTypeConverter` — the recommended
way to adjust one conversion — needs no change at all. If your converter already has a base class, wrap it: an
`ObjectConverter` subclass that forwards to it is four lines, and it is what `AddObjectConverter`'s typed
overload does internally.

What the classes buy is a member the interfaces could not carry, because the target frameworks include ones
without default interface members:

```c#
public sealed class TimeSpanConverter : ObjectConverter
{
    protected override Type[]? HandledTypes => [typeof(TimeSpan)];

    public override bool TryConvert(Engine engine, object value, out JsValue? result) { … }
}
```

**Why it matters, and this is the part that has no compile error.** A converter that declares nothing is
entitled to see every value, so registering one turns off compiled interop lanes engine-wide. The gate on the
type-converter side used to be `converter.GetType() == typeof(DefaultTypeConverter)` — an *exact* type test —
so `class Mine : DefaultTypeConverter`, written to change one conversion and inherit the rest, silently cost
the compiled member-write lane, the compiled method-invoker lane, and the engine's share of the process-wide
accessor cache. It no longer does, provided the converter says what it converts:

```c#
options.SetTypeConverter(engine => new MoneyConverter(engine), typeof(Money));
```

The declaration is a promise that for every *other* target type the converter produces exactly what
`DefaultTypeConverter` produces. Because a `ClrTypeConverter` is handed the target `Type` rather than a value,
the question is exact: a declared type claims itself and its subtypes and nothing above them. Run with
host-contract verification (`AppContext.SetSwitch("Jint.EnableHostContractVerification", true)`, set before the
first use of any Jint type) on to have the promise checked — the stock conversion
is run beside yours for every undeclared target, and a disagreement is reported instead of being silently
bypassed. `AddObjectConverter(converter, handledTypes)` is the same idea for the other direction and is
unchanged; its filter has to guess about a runtime value, so a member typed `object` can never be excluded
from it.

`Engine.TypeConverter` still hands back exactly the instance your factory produced, verification on or off.
`SetTypeConverter` now also raises `JINTSEC052` from `ValidateSecurityConfiguration`, as every other host CLR
callback already did.
### 3.12 The five members that took a `Realm` take an `Engine` (or are gone) ([#3345](https://github.com/sebastienros/jint/pull/3345))

`Realm` is a public type, but **no public member has ever returned one**: `Engine.Realm` is `internal`, and
`Realm`'s own constructor became `internal` in
[#3304](https://github.com/sebastienros/jint/pull/3304). Five signatures nevertheless asked a host for one,
which made them unreachable from outside the assembly — a compile error, not a subtle one:

```text
error CS1061: 'Engine' does not contain a definition for 'Realm'
error CS1729: 'Realm' does not contain a constructor that takes 0 arguments
```

Three of them are useful and now take the `Engine` a host actually holds. They are pure re-signatures:
same algorithm, same behaviour, and the realm they use is the engine's running one, which is what a host
calling from a callback wants.

| 4.16.x / early 5.0 previews | v5 |
| --- | --- |
| `TypeConverter.ToObject(Realm, JsValue)` | `TypeConverter.ToObject(Engine, JsValue)` |
| `TypeConverter.ToIndex(Realm, JsValue)` | `TypeConverter.ToIndex(Engine, JsValue)` |
| `PropertyDescriptor.ToPropertyDescriptor(Realm, JsValue)` | `PropertyDescriptor.ToPropertyDescriptor(Engine, JsValue)` |

```c#
// v5
var o = TypeConverter.ToObject(engine, value);
var i = TypeConverter.ToIndex(engine, value);
var d = PropertyDescriptor.ToPropertyDescriptor(engine, descriptorObject);
```

The other two are gone rather than re-signatured, because neither is something a host has a reason to do:

- **`BindFunction`'s public constructor is `internal`.** The way to bind a function is
  `Function.prototype.bind`, or `JsValue.Call` with the receiver you want; hand-assembling a bound-function
  exotic object is engine work. The **class** stays public with `BoundTargetFunction`, `BoundThis` and
  `BoundArguments` unchanged — those are what a host does with a bound function it is *handed*.
- **`protected Function(Engine, Realm, JsString?)` is gone.** It was the only accessible constructor on
  `Function`, so `Function` advertised `Call` as an extension point that no third party could reach. The
  replacement is [`HostFunction`](#5-5-a-host-function-is-a-class-you-can-derive-3345), which resolves the
  realm itself.

After this change `Realm` appears in exactly six places in the public surface, and a host can satisfy every
one of them: five `Host` virtuals, where the engine *hands* the realm to the host (`CreateRealm` is the only
one that has to produce one, and `base.CreateRealm()` produces it), and the `protected` `ModuleRecord._realm`
field, on a class whose only constructor is `internal` and which therefore cannot be derived from outside
Jint at all.

### 3.13 `engine.Advanced` is split by concern ([#3351](https://github.com/sebastienros/jint/pull/3351))

`Engine.Advanced` had grown to about forty members covering nine unrelated things, and the one that hurt is
the host loop. Jint never starts a thread, so `ProcessTasks` is the **only** way a `setTimeout` callback, a
settled `Atomics.waitAsync` or a worker message ever runs — a host using timers has no choice about calling
it — and it was item twenty-two of a facet whose name reads as *"you probably should not"*.

The members are unchanged: same signatures, same semantics, same exceptions. Only the address moved, and
every move is mechanical — this is a find-and-replace, not a redesign.

**The host loop is `engine.Tasks`.**

| 4.16.x / early 5.0 previews | v5 |
| --- | --- |
| `engine.Advanced.ProcessTasks()` | `engine.Tasks.ProcessTasks()` |
| `engine.Advanced.TimeUntilNextScheduledWork` | `engine.Tasks.TimeUntilNextScheduledWork` |
| `engine.Advanced.WaitForScheduledWork(…)` | `engine.Tasks.WaitForScheduledWork(…)` |
| `engine.Advanced.WaitForScheduledWorkAsync(…)` | `engine.Tasks.WaitForScheduledWorkAsync(…)` |
| `engine.Advanced.RegisterPromise()` | `engine.Tasks.RegisterPromise()` |
| `engine.Advanced.PromiseRejectionTracker` | `engine.Tasks.PromiseRejectionTracker` |

```c#
// v5 — the canonical host loop, and now it is called that on the engine too
while (running)
{
    engine.Tasks.ProcessTasks();
    engine.Tasks.WaitForScheduledWork(TimeSpan.FromMilliseconds(50), token);
}
```

**The web-platform bridge is `engine.WebApi`**, and, like everything else under `Jint.WebApi`, the whole
facet exists only on `net8.0` and later. Two members are renamed as well as moved, because
`engine.WebApi.WebApiFeatures` and `engine.WebApi.EnableWebApis` stutter — and `EnableWebApis` was a second
spelling of `options.UseWebApis` under a different verb and a different return type.

| 4.16.x / early 5.0 previews | v5 |
| --- | --- |
| `engine.Advanced.EnableWebApis()` | `engine.WebApi.Enable()` |
| `engine.Advanced.EnableWebApis(features, configure)` | `engine.WebApi.Enable(features, configure)` |
| `engine.Advanced.WebApiFeatures` | `engine.WebApi.Features` |
| `engine.Advanced.HasFetchHandler` | `engine.WebApi.HasFetchHandler` |
| `engine.Advanced.SetFetchHandler(…)` | `engine.WebApi.SetFetchHandler(…)` |
| `engine.Advanced.InvokeFetchHandler(…)` | `engine.WebApi.InvokeFetchHandler(…)` |
| `engine.Advanced.InvokeFetchHandlerAsync(…)` | `engine.WebApi.InvokeFetchHandlerAsync(…)` |
| `engine.Advanced.CreateMessagePortPair(other)` | `engine.WebApi.CreateMessagePortPair(other)` |
| `engine.Advanced.CreateAbortSignal(token)` | `engine.WebApi.CreateAbortSignal(token)` |
| `engine.Advanced.CreateReadableStream(…)` | `engine.WebApi.CreateReadableStream(…)` |
| `engine.Advanced.CreateWritableStream(…)` | `engine.WebApi.CreateWritableStream(…)` |
| `engine.Advanced.StartReadableStreamCopy(…)` | `engine.WebApi.StartReadableStreamCopy(…)` |
| `engine.Advanced.CopyReadableStreamAsync(…)` | `engine.WebApi.CopyReadableStreamAsync(…)` |

`options.WebApi.Features` is unrelated and unchanged: it still reads back exactly what the host asked for,
where `engine.WebApi.Features` reports the expanded closure the engine actually carries.

**The reports and the instruments that produce them are `engine.Diagnostics`.** Nothing on it changes what a
script computes, which is the line between it and what stays on `Advanced`.

| 4.16.x / early 5.0 previews | v5 |
| --- | --- |
| `engine.Advanced.StackTrace` | `engine.Diagnostics.StackTrace` |
| `engine.Advanced.ValidateSecurityConfiguration(…)` | `engine.Diagnostics.ValidateSecurityConfiguration(…)` |
| `engine.Advanced.IsProfiling` | `engine.Diagnostics.IsProfiling` |
| `engine.Advanced.StartProfiling()` | `engine.Diagnostics.StartProfiling()` |
| `engine.Advanced.StopProfiling()` | `engine.Diagnostics.StopProfiling()` |
| `engine.Advanced.GetCoverage()` | `engine.Diagnostics.GetCoverage()` |
| `engine.Advanced.ResetCoverage()` | `engine.Diagnostics.ResetCoverage()` |
| `engine.Advanced.GetMemoryReport(…)` | `engine.Diagnostics.GetMemoryReport(…)` |
| `engine.Advanced.GetObjectRepresentation(…)` | `engine.Diagnostics.GetObjectRepresentation(…)` |
| `engine.Advanced.GetInteropConversionDiagnostics()` | `engine.Diagnostics.GetInteropConversionDiagnostics()` |

The last three are still the declared non-contracts and still carry `[Experimental("JINT0001")]`; see
[§2.2](#2-2-the-declared-non-contracts-now-say-so-to-the-compiler).

**Three members are on `Engine` itself**, because none of them is advanced and each is a peer of something
already there. `HostDefined` is the host's own slot on this engine, next to `Global` and `Intrinsics`;
`AddLazyGlobal` is the lazy `SetValue`, and belongs beside it; and `ConvertResult` is the **bounded** way to
get a CLR object out of the engine, while the unbounded `JsValue.ToObject()` is a method on every value a
host holds — a host that never found the bounded one was taking the unbounded route by default.

| 4.16.x / early 5.0 previews | v5 |
| --- | --- |
| `engine.Advanced.HostDefined` | `engine.HostDefined` |
| `engine.Advanced.AddLazyGlobal(name, factory, flags)` | `engine.AddLazyGlobal(name, factory, flags)` |
| `engine.Advanced.AddLazyGlobal(name, state, factory, flags)` | `engine.AddLazyGlobal(name, state, factory, flags)` |
| `engine.Advanced.ConvertResult(value, limits)` | `engine.ConvertResult(value, limits)` |

**What stays on `Advanced` is what the name should always have meant**: operations with no counterpart in the
ECMAScript object model. `ResetCallStack`, `CreateProxy`, `CreateRevocableProxy`, `HasSharedShape`,
`GetPropertyAccessSemantics`, `CaptureGlobalSnapshot`, `RestoreGlobalSnapshot` and `WithRestoredGlobals` are
unchanged and stay where they are.

One thing that is not observable but worth knowing if you build engines in a tight loop: `Advanced`, `Tasks`,
`WebApi` and `Diagnostics` are each materialized on first access, so an engine that never touches one never
allocates it. `engine.Constraints` and `engine.Modules` are unchanged.
### 3.14 `JsValue`'s vocabulary is on `JsValue`, and `JsValueExtensions` moved to `Jint.Native` ([#3353](https://github.com/sebastienros/jint/pull/3353))

`JsValue` is in `Jint.Native`. The extension methods that gave it its vocabulary were in `Jint`, so a file
that imported the namespace the type lives in and nothing else dotted a `JsValue` and saw `Get`, `Set`,
`ToObject` and `Type` — but not `IsString()`. Both halves are in `Jint.Native` now.

**The one thing to type.** A file that used the vocabulary and imported only `Jint` needs one more using:

```c#
using Jint;
using Jint.Native;   // <- add this
```

The compiler finds every site: `error CS1061: 'JsValue' does not contain a definition for 'AsInt32Array'`.
A file whose own namespace is nested under `Jint.Native` needs nothing at all.

**Twenty-five members moved onto the type itself** and no longer need any using:

| | |
| --- | --- |
| predicates | `IsUndefined`, `IsNull`, `IsString`, `IsNumber`, `IsBoolean`, `IsObject`, `IsArray`, `IsCallable`, `IsPromise`, `IsDate`, `IsRegExp`, `IsSymbol`, `IsBigInt` |
| accessors | `AsString`, `AsNumber`, `AsBoolean`, `AsObject`, `AsArray` |
| `TryGet` (new) | `TryGetString`, `TryGetNumber`, `TryGetBoolean`, `TryGetObject`, `TryGetArray` |
| promise | `UnwrapIfPromise()` and its two overloads, `UnwrapIfPromiseAsync` |

An instance member wins over an extension method, so a call site that compiled before compiles now and
binds to the same implementation. Two callers do change:

- an explicit static call — `JsValueExtensions.IsString(value)` becomes `value.IsString()`;
- a host's own extension method named after one of them, which the instance member now shadows. Rename it,
  or call it as a static.

**A `TryGet` for each promoted accessor** is the new part. `IsX()` followed by `AsX()` is two type tests and
a throw waiting to happen; one call answers both questions:

```c#
// 4.16.x
if (value.IsString())
{
    Use(value.AsString());
}

// 5.x
if (value.TryGetString(out var text))
{
    Use(text);
}
```

**What stayed an extension method**, and is reached by the same one using: the typed-array,
`ArrayBuffer` and `DataView` accessors, `AsDate`, `AsRegExp`, `AsFunctionInstance`, `IsPrimitive`,
`IsPrivateName`, `IsConstructor` and the six `Call` overloads. The line is what a value *is* in JavaScript's
own vocabulary versus what a value is in Jint's — the first is on the type, the second is beside it.

### 3.15 The module record is `ModuleRecord`, and `Module` is Acornima's AST node alone ([#3311](https://github.com/sebastienros/jint/issues/3311))

`Jint.Runtime.Modules.Module` is ECMA-262's
[Abstract Module Record](https://tc39.es/ecma262/#sec-abstract-module-records) — the loaded, linkable,
evaluatable module a loader hands the engine. Under its old name it collided with two types host code
imports as a matter of course: `Acornima.Ast.Module`, which is what `Engine.PrepareModule` returns inside a
`Prepared<>`, and `System.Reflection.Module`. Either import turned a bare `Module` into
`error CS0104: 'Module' is an ambiguous reference`, so a host had no way to name the type but to alias one
of the three. This repository carried seventeen such aliases plus a global one in `Directory.Build.props`,
and nine of the seventeen were in `Jint.Tests.PublicInterface` — the one suite without `InternalsVisibleTo`,
and so the one that sees what an integrator sees. All of them are gone.

| 4.16.x | 5.x |
| --- | --- |
| `Jint.Runtime.Modules.Module` | `Jint.Runtime.Modules.ModuleRecord` |
| `Jint.Runtime.Modules.CyclicModule` | `Jint.Runtime.Modules.CyclicModuleRecord` |

```c#
// 4.16.x — the alias is what makes the file compile
using Acornima.Ast;
using Jint.Runtime.Modules;
using Module = Jint.Runtime.Modules.Module;

sealed class MyLoader : IModuleLoader
{
    private readonly Dictionary<string, Prepared<AstModule>> _cache = new();  // ...and a second alias

    public Module LoadModule(Engine engine, ResolvedSpecifier resolved) => /* ... */;
    public ResolvedSpecifier Resolve(string? referencingModuleLocation, ModuleRequest moduleRequest) => /* ... */;
}

// 5.x — no alias, and `Module` means what Acornima means by it
using Acornima.Ast;
using Jint.Runtime.Modules;

sealed class MyLoader : IModuleLoader
{
    private readonly Dictionary<string, Prepared<Module>> _cache = new();

    public ModuleRecord LoadModule(Engine engine, ResolvedSpecifier resolved) => /* ... */;
    public ResolvedSpecifier Resolve(string? referencingModuleLocation, ModuleRequest moduleRequest) => /* ... */;
}
```

Every `ModuleFactory.Build*Module` overload, `IModuleLoader.LoadModule`, `ModuleLoader.LoadModule`,
`ModuleLoadCompletion.SetModule`, `ModuleRecord.GetModuleNamespace`, and the `Host.GetImportMetaProperties`
/ `Host.FinalizeImportMeta` parameters move with it — the last two were already *named* `moduleRecord`.
The concept keeps its own word: `ModuleFactory`, `ModuleBuilder`, `IModuleLoader`, `ModuleRequest` and
`ResolvedSpecifier` are unchanged, and so is `Engine.PrepareModule`, which still returns
`Prepared<Acornima.Ast.Module>` — that type belongs to the parser, and renaming it is not Jint's to do.

**Nothing but the name changed.** Both types' only constructors were already `internal`, so no host has ever
derived from either; there is no override signature, no `base` call and no behaviour in the diff.

**If you would rather not touch your call sites**, one line keeps them all compiling — an alias beats a
namespace import, so it also settles the `System.Reflection` collision if you had one:

```c#
// GlobalUsings.cs
global using Module = Jint.Runtime.Modules.ModuleRecord;
```

That is the shim, not the recommendation: a file that spells `Module` for the record cannot also spell
`Module` for Acornima's AST node, which is the whole reason the type was renamed.

### 3.16 `UntrustedCodeLimits` and `ResultLimits` are named properties, and a preset is something you adjust ([#3459](https://github.com/sebastienros/jint/pull/3459))

This is [3.3](#3-3-options-is-configured-through-its-properties-3310)'s rule — optional configuration is a
property, never a positional argument — applied to the two limit bags that still ignored it.

`UntrustedCodeLimits` took **fifteen constructor parameters, eight of them required and positional, four of
those adjacent `TimeSpan`s**. Every call site was a column of unlabelled values in an order nobody
remembers, and `regexTimeout` and `promiseTimeout` could be swapped without a diagnostic. Both types are now
records with `init` properties:

```c#
// 4.16.x — position is the only thing that says which TimeSpan is which
var limits = new UntrustedCodeLimits(
    TimeSpan.FromSeconds(1),
    100_000,
    16_000_000,
    64,
    10_000,
    TimeSpan.FromMilliseconds(250),
    TimeSpan.FromSeconds(1),
    TimeSpan.FromSeconds(2));

// 5.x — every value names the dimension it bounds
var limits = new UntrustedCodeLimits
{
    TimeoutInterval = TimeSpan.FromSeconds(1),
    MaxStatements = 100_000,
    MemoryLimit = 16_000_000,
    MaxRecursionDepth = 64,
    MaxArraySize = 10_000,
    RegexTimeout = TimeSpan.FromMilliseconds(250),
    PromiseTimeout = TimeSpan.FromSeconds(1),
    MaxOperationDuration = TimeSpan.FromSeconds(2),
};

// ...or start from Jint's own conservative profile
var tuned = UntrustedCodeLimits.Default with { MaxStatements = 5_000 };
```

**The eight that were required are still required**, now as C# `required` members: omitting one is
`CS9035` at the call site rather than a weaker limit nobody notices. **The seven that had defaults keep the
same defaults** — `MaxSourceLength` 1,000,000, `MaxNodeCount` 250,000, `MaxModuleCount` 100,
`MaxTotalModuleSourceBytes` 10,000,000, `MaxModuleGraphDepth` 32, `MaxModuleResolutionHops` 1,000,
`ResultLimits` `ResultLimits.Conservative`. Nothing became looser: no dimension a host used to state
acquired a default, and no default moved. `UntrustedCodeLimits.Default` is new API, so nothing can regress
through it; it is the one place Jint picks the eight itself, and it is a starting point to measure against
rather than a value to accept unread.

`ResultLimits` gets the same treatment, and its five optional parameters become five `init` properties with
the same unlimited defaults:

```c#
// 4.16.x
var limits = new ResultLimits(maxDepth: 16, maxStringLength: 100_000);

// 5.x
var limits = new ResultLimits { MaxDepth = 16, MaxStringLength = 100_000 };
var tighter = ResultLimits.Conservative with { MaxStringLength = 4_096 };
```

Three consequences worth stating. Validation moved from the constructor to the property, so the
`ArgumentOutOfRangeException` a bad value raises now names the **property** (`MaxStatements`) rather than
the parameter (`maxStatements`) — and it still runs for a dimension a `with` expression changes. Both types
are records, so they have value equality and a `ToString` that prints every dimension. And
`UntrustedCodeLimits.BeginOperation` still requires the **instance** the engine was configured with: a
`with` expression produces a value-equal but different object, so configure the engine with the one the
scope will use.
### 3.17 The two raw-write helpers say what they do ([#3461](https://github.com/sebastienros/jint/pull/3461))

| 4.16.x | 5.x |
| --- | --- |
| `ObjectInstance.FastSetProperty(string, PropertyDescriptor)` | `ObjectInstance.DefineOwnPropertyUnchecked(string, PropertyDescriptor)` |
| `ObjectInstance.FastSetProperty(JsValue, PropertyDescriptor)` | `ObjectInstance.DefineOwnPropertyUnchecked(JsValue, PropertyDescriptor)` |
| `ObjectInstance.FastSetDataProperty(string, JsValue)` | `ObjectInstance.DefineOwnDataPropertyUnchecked(string, JsValue)` |

Same bodies, same behaviour — a mechanical rename, and the compiler finds every call site.

The old names claimed a speed the methods do not have and hid the four things they actually do. They are
`[[DefineOwnProperty]]` with the checks taken out, which is what the new names say:

- the write always creates an **own** property, so it *shadows* anything of that name on the prototype chain;
- no inherited setter runs, so a data write can end up shadowing an inherited accessor
  (`Error.prototype.stack` is the concrete one);
- no `[[DefineOwnProperty]]` validation runs — extensibility, an existing property's configurable/writable
  flags and the data/accessor compatibility rules are all ignored, so the call always succeeds and can never
  raise a `TypeError`;
- and storing a raw descriptor under a string key is a dictionary-mode operation, so a shape-mode receiver is
  permanently deoptimized and forfeits the shape inline cache.

"Fast" was the opposite of that last point: a loop of `FastSetDataProperty` calls is the *slow* way to project
a batch of host records, because every object gets its own descriptors and its own property dictionary and the
script reading them never keeps a monomorphic inline cache. `JsObject.Create` and `JsObject.CreateFromEntries`
are the fast ones, and they were already what the doc comment pointed at.

Use these for setup-time writes on an object you fully control; use `Set` for steady-state mutation.

### 3.18 `JavaScriptException.Location` returns the location by value ([#3549](https://github.com/sebastienros/jint/issues/3549))

```c#
// 4.16.x
public ref readonly SourceLocation Location { get; }

// 5.x
public SourceLocation Location { get; }
```

Reading the location is unchanged, so `ex.Location`, `ex.Location.Start.Line` and `ex.Location != default`
all keep compiling. The one spelling that does not is binding the reference:

```c#
// 4.16.x
ref readonly var location = ref ex.Location;

// 5.x
var location = ex.Location;
```

A public property of an exception is not only called by name: every renderer of a failed run reads it
reflectively — a test runner, a structured logger, an error page. .NET Framework answers
`PropertyInfo.GetValue` on a by-ref-returning property with
`NotSupportedException: ByRef return value not supported in reflection invocation` rather than dereferencing
it the way .NET Core does, so on `net472` the reflection message replaced the failure the reader came for —
and under NUnit it took the test host down with every test still queued behind it.

## 4. Breaking without a signature change

This is the section that matters most, because a compiler cannot find any of it. Every row below
compiles exactly as it did in 4.16 and behaves differently at run time.

### 4.1 Changed defaults, at a glance

| PR | Setting | 4.16.x | 5.x | Restore the 4.16 behaviour |
| --- | --- | --- | --- | --- |
| [#3054](https://github.com/sebastienros/jint/pull/3054) | `Interop.AllowWrite` | `true` | `false` | `options.Interop.AllowWrite = true;` |
| [#3056](https://github.com/sebastienros/jint/pull/3056) | `Interop.ArrayConversion` | `LiveView` | `Copy` | `options.Interop.ArrayConversion = ArrayConversionMode.LiveView;` |
| [#3057](https://github.com/sebastienros/jint/pull/3057) | `Constraints.StackOverflowGuard` | `false` | `true` | `options.Constraints.StackOverflowGuard = false;` |
| [#3058](https://github.com/sebastienros/jint/pull/3058) | `AgentCanSuspend` | `true` | `false` | `options.AgentCanSuspend = true;` |
| [#3051](https://github.com/sebastienros/jint/pull/3051) | script-visible CLR / module error text | detailed | redacted | `options.ExposeDetailedErrors()` |
| [#3052](https://github.com/sebastienros/jint/pull/3052) | namespace type discovery | implicit assembly search | closed allow-list | `options.AllowClr(typeof(YourType).Assembly)` |

Each is expanded below.

### 4.2 Projected CLR writes are disabled by default ([#3054](https://github.com/sebastienros/jint/pull/3054))

Script can no longer write through a wrapped CLR object — fields, properties, indexers, dictionary
entries, list and array elements. In sloppy mode the write is silently ignored; in strict mode it
raises a `TypeError`. Calling a CLR method or extension method that mutates host state is
unaffected: that is a capability the host handed out, not a projected write.

```c#
// 4.16.x — `host.Count = 5` wrote through
var engine = new Engine().SetValue("host", host);

// 5.x — the same engine now refuses that write; opt back in explicitly
var engine = new Engine(options => options.Interop.AllowWrite = true)
    .SetValue("host", host);
```

### 4.3 CLR array projection defaults to isolated copies ([#3056](https://github.com/sebastienros/jint/pull/3056))

`T[]` crossing into script is snapshotted into a real JavaScript array instead of being exposed as a
live, fixed-size view. Script-side mutations affect only the copy, and CLR-side mutations after the
conversion are not visible through it. (`LiveView` had itself only been the default since 4.14.)

Two consequences a script can see directly: `Array.isArray` now answers `true` where the view
answered `false`, and `push`, `pop` and `length` writes now succeed on the copy where the fixed-size
view threw `TypeError`.

```c#
// 5.x — opt back into the live view; write-through additionally needs Interop.AllowWrite
var engine = new Engine(options =>
{
    options.Interop.ArrayConversion = ArrayConversionMode.LiveView;
    options.Interop.AllowWrite = true;
});
```

A copy costs per element on the crossing where a view cost a single wrapper, so a host projecting
large arrays on a hot path should measure before accepting the default.

### 4.4 CLR type and member resolution is contained ([#3052](https://github.com/sebastienros/jint/pull/3052))

`Interop.AllowedAssemblies` is now a **closed** allow-list for namespace resolution. 4.16 fell back
to `Assembly.GetCallingAssembly()`, `Assembly.GetExecutingAssembly()` and `Type.GetType(name)`, so
`importNamespace` could reach types the host never named. Namespace lookup also admits only public
top-level types and nested types whose complete declaring-type chain is public, and the type-widening
`clrHelper` operations now require `Interop.AllowGetType`.

```c#
// 4.16.x — the host assembly was searched implicitly
var engine = new Engine(options => options.AllowClr());

// 5.x — name the assemblies whose namespaces script may resolve
var engine = new Engine(options => options.AllowClr(typeof(MyModel).Assembly));
```

`AllowClr()` with no arguments adds the assembly containing `object`, so `System.*` keeps working.
CLR objects, delegates and `TypeReference` values the host exports explicitly are capabilities in
their own right and are not subject to this policy.

### 4.5 The stack-overflow guard is enabled by default ([#3057](https://github.com/sebastienros/jint/pull/3057))

`Options.Constraints.StackOverflowGuard` defaults to `true`, so an unbounded script recursion raises
`RangeError: Maximum call stack size exceeded` — an ordinary JavaScript error, catchable by the
script and by `catch (JavaScriptException)`, with the engine still usable — instead of exhausting the
native stack and ending the host process with no exception at all.

It measures the remaining native stack rather than counting calls, which is what lets it cover the
routes a frame count cannot: `new`, a getter, a coercion, a Proxy trap, a host delegate calling back
in, and a recursion whose every level is a *different* function (`eval`, `new Function`).
`LimitRecursion(n)` answers a different question and takes precedence where it is configured.

Measured cost: recursion-heavy workloads roughly 1.5–3% slower, hot shallow calls within run-to-run
noise. Turn it off only for trusted, independently bounded scripts:

```c#
var engine = new Engine(options => options.Constraints.StackOverflowGuard = false);
```

See [Execution constraints](constraints.md).

### 4.6 Atomics agent suspension is disabled by default ([#3058](https://github.com/sebastienros/jint/pull/3058))

`Atomics.wait` on a default engine throws a JavaScript `TypeError` before registering a waiter.
`Atomics.waitAsync` is unaffected and remains available. A script can call `Atomics.wait` with no
timeout, so on a request, UI or event-loop thread the previous default let a script block that
thread indefinitely.

```c#
// worker-like host where blocking is acceptable
var engine = new Engine(options => options.AgentCanSuspend = true);
```

### 4.7 Concurrent `Engine` use is rejected ([#3035](https://github.com/sebastienros/jint/pull/3035))

Concurrent use of one `Engine` was always unsupported; it now fails fast with
`InvalidOperationException` instead of racing or appearing to work. Public host entries — execution,
mutation, modules, debugger state, conversion, the event loop — check ownership, and an engine stays
reserved for the whole lifetime of a returned async `Task`.

What a host has to change:

- **await before reuse.** `EvaluateAsync`, `ExecuteAsync`, `InvokeAsync`, `Modules.ImportAsync` and
  `UnwrapIfPromiseAsync` must complete before the engine is returned to a pool, reused, or disposed.
  `Dispose` fails fast while an operation owns the engine, which is observable during exception
  unwinding — a `using` scope must not outlive an async engine operation.
- **no nested async entry.** Starting an async engine API from inside an active engine callback is
  rejected before any work starts.
- **same-thread re-entry still works**, and a JavaScript callback converted to a CLR delegate may
  still be dispatched from another thread inside one of the four callback-admission windows.

The full contract, including those windows, is in
[Thread safety](thread-safety.md).

### 4.8 Memory is accounted across async continuations ([#3036](https://github.com/sebastienros/jint/pull/3036))

`LimitMemory` now charges managed allocations to the engine operation across promise reactions,
event-loop jobs and asynchronous module completions, including ones that resume on a different
thread. A budget that only ever saw one synchronous segment in 4.16 can therefore trip where it
previously did not. `MemoryLimitAccuracy` reports what the accounting can and cannot see, and
`MemoryLimitConstraint.Begin`/`End` brackets one budget across a multi-entry host operation.

### 4.9 Script-visible error text is redacted ([#3051](https://github.com/sebastienros/jint/pull/3051))

Host exception messages, module-loader failure messages and CLR resolution details are replaced with
generic text, because they routinely carry filesystem paths, URLs, connection strings and CLR type
names. Nothing host-side is lost: `JintException.TryGetClrException`, `TryGetClrType`,
`TryGetClrMemberName` and the CLR error decorators still see everything.

```c#
// 5.x — restore the 4.16 development-friendly messages on all three surfaces
var engine = new Engine(options => options
    .CatchClrExceptions()
    .UseModules(loader)
    .ExposeDetailedErrors());
```

Narrower opt-ins: `Interop.ExposeDetailedExceptionMessages`, `Interop.ExposeDetailedResolutionErrors`
(which already existed and already defaulted to `false`), `Modules.ExposeDetailedLoadErrors`. See
[Errors and diagnostics](errors.md).

Under `CatchClrExceptions`, a JavaScript error raised in host code now keeps its kind: a `TypeError` thrown as a
`JavaScriptException`, or by a conversion such as `TypeConverter.ToNumber`, is a `TypeError` for the script too.
4.x made a plain `Error` of it.

### 4.10 `*Async` entries have one deterministic failure channel ([#3252](https://github.com/sebastienros/jint/pull/3252))

`EvaluateAsync` and `InvokeAsync` used to report parse errors, script throws and constraint failures
by throwing out of the call; `ExecuteAsync` and `Modules.ImportAsync` reported the identical failure
through the returned `Task`. Which one you got could even depend on thread scheduling, because a
host callback on another thread is charged to the same memory budget. A host could not write a
`catch` against that.

The rule now, for the whole family:

| Failure | Where it arrives |
| --- | --- |
| parse error, script throw, constraint tripping, promise rejection | the returned `Task` |
| `null` argument, a `Prepared<Script>` not from `PrepareScript`, engine already in use | thrown out of the call |

```c#
// 5.x — the catch goes around the await, wherever you await it
var pending = engine.EvaluateAsync(untrustedScript);   // never throws the script's failure
try
{
    var result = await pending;
}
catch (MemoryLimitExceededException) { }
catch (JavaScriptException) { }
```

Two smaller consequences: `ExecuteAsync` and `Modules.ImportAsync` now throw the concurrent-use
`InvalidOperationException` **synchronously** rather than faulting the task, and a `null` source now
raises `ArgumentNullException` where 4.16 raised `NullReferenceException` from inside the parser. No
constraint is weakened — same exception type, same message, same aborted run. See
[Errors and diagnostics](errors.md).

### 4.11 Array-like `length` above 2^32−1 ([#3248](https://github.com/sebastienros/jint/pull/3248))

`ArrayOperations` carried the array-like length in two widths and only the `ulong` one clamped, so
an out-of-range `double`→integer conversion saturated on .NET and was unspecified on .NET Framework:
a `length` of 2^53 read as `4294967295` on `net10.0` and as `0` on `net472`, from the same script.
The `uint` overload is deleted rather than clamped, so every caller now implements
[*LengthOfArrayLike*](https://tc39.es/ecma262/#sec-lengthofarraylike) over its real `[0, 2^53−1]` range.

`ArrayOperations` is internal, so nothing to recompile. What a script sees changes:

```js
Array.from({ length: 2 ** 53 })
// 4.16: allocated a 4294967295-length array
// 5.x:  RangeError, from ArrayCreate

new Uint8Array(4).set([1], 1e20)
// 4.16 on net472: silently succeeded, wrote nothing
// 5.x:            RangeError on every target framework
```

### 4.12 A limit that cannot be reached is not a limit ([#3310](https://github.com/sebastienros/jint/pull/3310))

One rule now governs every built-in bound, where 4.16 had two that disagreed. A *constraint* that could
never fail is not registered — which is what `LimitStatements`, `LimitMemory` and `LimitExecutionTime`
already did for a saturated or non-positive value — and a *value* setting that could never be reached no
longer arms its check either. Two settings change behaviour because of it:

| Setting | 4.16.x | 5.x |
| --- | --- | --- |
| `Constraints.MaxRecursionDepth = int.MaxValue` | armed the call-stack depth tracking, which then never fired | identical to `-1`: nothing is tracked, nothing can fire |
| `Constraints.RegexTimeout = TimeSpan.MaxValue` (or any non-positive interval, or anything above `Regex`'s own ~24.8-day ceiling) | untimed inside Jint's regex engine, `ArgumentOutOfRangeException` out of the .NET `Regex` constructor | untimed on both paths |

Neither weakens anything: both spellings already meant "no limit" to a script, and both are still reported
as configuration errors by `options.ValidateSecurityConfiguration()`, which reads back the value the host
assigned rather than the normalized one — so `JINTSEC010` (recursion limit disabled) and `JINTSEC011`
(recursion limit saturated) still tell the two mistakes apart.

`LimitStatements` also lost the parameter default that made `MaxStatements()` mean "no limit"; see
[3.4](#3-4-the-surviving-extension-methods-have-one-verb-per-intent-3310).

### 4.13 New limits, all defaulting to unlimited

These add controls rather than change behaviour: a host that configures nothing gets the 4.16
behaviour. They are listed here because a host running untrusted code should now configure them.

| PR | What it bounds | Options | Default |
| --- | --- | --- | --- |
| [#3037](https://github.com/sebastienros/jint/pull/3037) | parser source length and AST size | `Parsing.MaxSourceLength`, `Parsing.MaxNodeCount` | `null` (unlimited) |
| [#3045](https://github.com/sebastienros/jint/pull/3045) | module graph size, depth, resolution hops, and destination | `Modules.MaxModuleCount`, `MaxTotalModuleSourceBytes`, `MaxModuleGraphDepth`, `MaxModuleResolutionHops`, `Modules.LoadPolicy` | `int.MaxValue` / `long.MaxValue` / `null` |
| [#3046](https://github.com/sebastienros/jint/pull/3046) | host-side result conversion, JSON serialization, error rendering | `Options.ResultLimits`, `Engine.ConvertResult` | `ResultLimits.Unlimited` |

Crossing a parser limit throws `ParsingLimitException`, a module-graph limit throws
`ModuleGraphLimitException` and a result limit throws `ResultLimitExceededException`. None is
converted into a catchable JavaScript error — they bound the host, not the script.

Two further additions in the same stack are entirely opt-in and change nothing on their own:

- [#3059](https://github.com/sebastienros/jint/pull/3059) — the `JINTSEC*` configuration diagnostics,
  read through `options.ValidateSecurityConfiguration()` or enforced with
  `options.EnsureSecurityConfiguration()`. See
  [Running untrusted code](untrusted-code.md).
- [#3060](https://github.com/sebastienros/jint/pull/3060) — the hardened `ForUntrustedCode(limits)`
  profile and its `UntrustedCodeLimits.BeginOperation(engine, token)` scope, which spans one
  cumulative deadline and allocation budget across every entry an operation makes. See
  [Running untrusted code](untrusted-code.md).

The supported boundaries and the residual risks are in the
[threat model](https://github.com/sebastienros/jint/blob/main/.github/THREAT_MODEL.md).

### 4.14 `Engine.Constraints.Find<T>()` matches derived constraints ([#3309](https://github.com/sebastienros/jint/pull/3309))

The match was `constraint.GetType() == typeof(T)` — an exact type identity, documented nowhere. It is
`constraint is T` in v5, so a base type matches. Two shapes that used to answer `null` now answer:

```c#
// 4.16.x: null on an engine that has constraints, because Constraint is never the exact type
// 5.x:    the first registered constraint
engine.Constraints.Find<Constraint>();

// 4.16.x: null, because the registered instance is MyDerivedBudget
// 5.x:    the registered instance
class MyBudget : Constraint { /* … */ }
class MyDerivedBudget : MyBudget { /* … */ }
engine.Constraints.Find<MyBudget>();
```

Asking for an exact type still answers the same instance it always did, and where several constraints match
the one registered first is returned — ask for the most derived type you know when that matters.

### 4.15 `ObjectInstance.Extensible` is no longer virtual ([#3322](https://github.com/sebastienros/jint/pull/3322))

The getter was `virtual` over an `internal` setter, so a subclass could override it to a constant and keep a
setter that no longer fed it. `Object.preventExtensions(host)` then returned the object,
`Object.isExtensible(host)` went on answering `true` — in strict mode too, with nothing thrown — and
`Object.seal` / `Object.freeze` became no-ops on it. Reading `Extensible` is unchanged for every caller;
only an override of it stops compiling.

Say the same thing through `PreventExtensions`, which is still `virtual`. Returning `false` is an answer
`[[PreventExtensions]]` is allowed to give, and it makes `Object.preventExtensions` raise a `TypeError`
rather than report a success that did not happen:

```c#
// 4.16.x — compiled, and made Object.preventExtensions a silent no-op
public sealed class ContentDataObject : ObjectInstance
{
    public override bool Extensible => true;
}

// 5.x — the same intent, said where the spec puts it
public sealed class ContentDataObject : ObjectInstance
{
    public override bool PreventExtensions() => false;
}
```

A host that overrode nothing needs no change. A host that overrides `PreventExtensions` and returns `true`
now owes the object `Extensible == false` afterwards — call `base.PreventExtensions()`; host-contract
verification reports an override that does not.
### 4.16 `Options` is configuration until an engine reads it, and frozen afterwards ([#3327](https://github.com/sebastienros/jint/pull/3327))

An `Engine` keeps the very `Options` instance it was handed — `CreateEngineOptions` returns `this` unless a
hardened profile made a private clone — and reads about thirty of its settings **live**, on hot paths.
So this compiled, and granted CLR writes to a running engine:

```c#
// 4.16.x: the engine reads Interop.AllowWrite on every projected write, so this reaches it
var engine = new Engine(options);
options.Interop.AllowWrite = true;
engine.Execute("host.Balance = 0");   // writes through

// 5.x
options.Interop.AllowWrite = true;
// InvalidOperationException: Options.Interop.AllowWrite cannot be changed: these options are read-only
// because an engine has been built from them.
```

Six other properties did the opposite — read once at construction, and documented with *changing it
afterwards has no effect*. Which of the two behaviours a given property had was discoverable only by reading
its XML documentation. Now there is one rule: the `Engine` constructor calls `MakeReadOnly()` on the options
when it has finished reading them, and every setter and every registry on the instance and on its groups
throws an `InvalidOperationException` naming the setting from that point. Those six documentation paragraphs
are gone; the exception says it instead. The model is `JsonSerializerOptions.MakeReadOnly()` / `IsReadOnly`,
and the two members are spelled the same way.

Nothing about *building* engines changes. Sharing one configured `Options` between engines — including
concurrently constructed ones — is exactly as supported as before, because a second freeze is a no-op:

```c#
var options = new Options();
options.Strict = true;
var first = new Engine(options);
var second = new Engine(options);   // still fine
options.IsReadOnly;                 // true
```

A configuration callback still runs before the freeze, so both documented ways of configuring at construction
time are unaffected:

```c#
options.Configure(engine => { /* runs during construction; may still write to options */ });
new Engine(o => o.Interop.AllowWrite = true);
```

**What to change.** Configure the options fully before constructing the engine, or give the second engine its
own `Options`. Three shapes need rewriting:

```c#
// 1. Reconfiguring between evaluations. Build a second engine from a second Options instead.
var engine = new Engine(options);
options.Modules.ExposeDetailedLoadErrors = true;   // now throws

// 2. Swapping a handler mid-run. Put the mutable part in an object you own.
options.Interop.WrapObjectHandler = SomeOtherHandler;   // now throws
// instead:
var mode = Mode.First;
options.Interop.WrapObjectHandler = (e, target, type) => Wrap(mode, e, target, type);
mode = Mode.Second;                                     // your field, not the engine's configuration

// 3. Swapping the console sink. Same shape: a sink of your own that forwards.
options.WebApi.Console.Sink = second;                   // now throws
sealed class ForwardingSink : ConsoleSink
{
    public ConsoleSink Target { get; set; } = Null;
    public override void Write(ConsoleLogLevel level, string message) => Target.Write(level, message);
}
```

`Options.WebApi.Console.Sink` is the one member whose documentation used to *invite* the post-construction
write ("read afresh on every emit, so a host may swap it between evaluations"). The forwarding sink above is
its replacement, and it is strictly better: the option write reached every other engine that happened to
share the same `Options`, and a sink you own does not.

Three details worth knowing:

- **`Engine.WebApi.Enable(features, configure)` still works.** Its callback is the one sanctioned
  write to an engine's own options after construction, and it is the only place the freeze is suspended. The
  suspension covers that engine's own web-API group and its sub-groups, on the calling thread, for the
  duration of the callback — no other `Options` instance, no other group, and not the registries: a live
  enable sets a value, it never grows an `OptionsList<T>`. What it writes to is a copy of the web-API settings
  the engine takes for itself, so nothing the callback writes reaches another engine — see
  [§4.19](#4-21-webapi-enable-s-callback-configures-one-engine-not-every-engine-3359).
- **A group is allocated on first touch, and one materialized after the freeze is born frozen.** So
  `options.Intl.CldrProvider = …` on an engine's options throws even though nothing had ever touched
  `Intl`.
- **`MakeReadOnly()` is public and idempotent**, so a host that builds a configured `Options` in one place
  and hands it around can freeze it itself, before any engine exists.

### 4.17 `JsonParser.Parse` takes the engine's host-call reservation ([#3330](https://github.com/sebastienros/jint/issues/3330))

All three `Parse` overloads now claim the engine for the duration of the parse, so a second thread reaching
one while the engine is in use is rejected with `InvalidOperationException` instead of building objects and
arrays into that engine's realm concurrently.

It was the last conversion entry that did not. `JsonSerializer.Serialize` — its sibling, same namespace, same
`(Engine)` constructor shape — has always been bracketed, and so is `JsValue.FromObject`, so a host had no way
to guess that this one was different. It is also the wrong half to have left open: serializing walks a graph
the host already holds, while parsing *creates* engine-owned state.

Nothing changes for a host that parses on the engine's own thread, which includes every use from inside
script (`JSON.parse`), from a JSON module, from `response.json()` and from a JWK import — the guard takes its
re-entrant branch there. A host parsing while the engine is *idle* is unaffected too: the reservation claims
an unowned engine rather than refusing it. What changes is a parse issued from a background thread while the
engine is busy, which now fails loudly instead of corrupting quietly.

### 4.18 A host `Constructor` is now a `Function` ([#3345](https://github.com/sebastienros/jint/pull/3345))

`Constructor`'s host-facing constructor, `protected Constructor(Engine, string)`, never assigned the
object's `[[Prototype]]`, so it kept the one every `ObjectInstance` starts with — `Object.prototype`.
Every one of Jint's own constructors goes through a different, internal constructor and sets
`Function.prototype` itself, so the defect was reachable only by a host, and only by the shape this
repository's own `ConstructorTests` uses:

```js
// 4.16.x, for `engine.SetValue("Box", new BoxConstructor(engine))`
typeof Box                                         // "function"   — correct
Box instanceof Function                            // false        — wrong
Object.getPrototypeOf(Box) === Function.prototype  // false        — wrong
typeof Box.call                                    // "undefined"  — no call, apply or bind
```

`new Box()` worked, which is why this survived: the `[[Construct]]` path never consults the prototype
chain. Everything a script does to a constructor *as a function object* did not. It now inherits from the
principal realm's `Function.prototype`, the same rule `ClrFunction` and the new `HostFunction` follow, so
all four lines above answer as they do for a built-in.

**What could break:** a host that noticed and compensated — by calling `Object.setPrototypeOf` from script,
or by assigning `Prototype` after construction — is now doing it twice, harmlessly. A host that put its own
methods on the constructor object as own properties is unaffected: this changes what the object *inherits*,
never what it owns. A script asserting `Box instanceof Function === false` was asserting the bug.

### 4.19 An `Array.prototype` generic over a host collection with no index answers instead of throwing ([#3356](https://github.com/sebastienros/jint/pull/3356))

A wrapped CLR collection is array-like when it has a `Count`, and `ICollection` is a count-and-copy
contract with no index in it. `Queue<T>`, `Stack<T>`, `LinkedList<T>`, `SortedSet<T>` and an embedder's own
`ICollection` therefore have a `length` and no element at index 0. Applying an `Array.prototype` generic to
one, or destructuring it, threw a raw `System.InvalidCastException` out of `Engine.Evaluate` — not a
`JavaScriptException`, so neither a host `catch` nor a script `try`/`catch` could see it:

```js
// 4.16.x, for engine.SetValue("q", new Queue<int>([1, 2, 3]))
q.length                            // 3
Array.prototype.join.call(q, '-')   // InvalidCastException: ... to type 'System.Collections.IList'
Array.prototype.indexOf.call(q, 2)  // InvalidCastException
var [...r] = q;                     // InvalidCastException
```

The indexed lane is now entered only for a target that actually has an indexer, so those collections behave
as `HashSet<T>` always has — it reaches the engine through the generic `ICollection<T>` and was never
admitted to that lane:

```js
// 5.x
Array.prototype.join.call(q, '-')   // "--"     — length honoured, three absent indices
Array.prototype.indexOf.call(q, 2)  // -1
[...q].join('-')                    // "1-2-3"  — iteration is unaffected
var [...r] = q; r.join('-')         // "1-2-3"
Array.prototype.push.call(q, 4)     // TypeError — "length" forwards to a read-only Count
```

A collection that *does* have an integer indexer keeps its elements, including a host `ICollection` that is
not an `IList`: `join` over one answers `"1-2-3"`, where 4.16 threw.

**What could break:** a `catch (InvalidCastException)` around `Evaluate` written to absorb this no longer
fires, and script that reached one of these generics now gets an answer where it used to abort. Array
destructuring of a `HashSet<T>` changes too — `var [...r] = set` yielded `[undefined, undefined, undefined]`
while `[...set]` yielded the elements, and both now yield the elements. Destructuring is *GetIterator* in
the specification, so an index-reading fast path may only stand in for the iterator where the two agree.
### 4.20 `AsArray()` and `IsArray()` are the same question ([#3353](https://github.com/sebastienros/jint/pull/3353))

`AsArray()` guarded with the *specification's* `IsArray` — which is true for `Array.prototype` and follows a
`Proxy` to its target — and then cast to `JsArray`, which neither of those is. The guard passed and the cast
threw:

```c#
// 4.16.x
engine.Evaluate("Array.prototype").AsArray();      // System.InvalidCastException
engine.Evaluate("new Proxy([], {})").AsArray();    // System.InvalidCastException

// 5.x
engine.Evaluate("Array.prototype").AsArray();      // ArgumentException: The value is not an array
engine.Evaluate("new Proxy([], {})").AsArray();    // ArgumentException: The value is not an array
```

`IsArray()` answers `false` for both, which it always did, and `TryGetArray` declines. A host that wants the
proxy-following answer asks script for it — `Array.isArray(value)` is unchanged, and still `true` for both.
### 4.21 `WebApi.Enable`'s callback configures one engine, not every engine ([#3359](https://github.com/sebastienros/jint/pull/3359))

`Engine.WebApi.Enable(features, configure)` used to hand the callback the very `Options`
instance the engine was built from. That instance is shared with every other engine built from it,
and an engine built by `new Engine()` shares one Jint keeps process-wide — so this, the sample from
the method's own documentation, set the tenant's client on every default-built engine in the process,
those built before the call included:

```csharp
var engine = new Engine();
engine.WebApi.Enable(WebApiFeatures.Fetch, w => w.Fetch.HttpClient = tenantClient);
```

The engine now takes a copy of the web-API settings for itself before the callback runs. The copy
starts as a copy, so whatever the host configured on the options up front is still in force, and what
the callback writes reaches that one engine.

**What could break:** a host that used the callback to configure a *pool* — writing through one
engine and expecting its siblings to pick the setting up — and a host reading a setting back off its
own `Options` afterwards, which now answers what the host put there rather than what the callback
wrote. Shared configuration is spelled by configuring the options before building:

```csharp
var options = new Options().UseWebApis(WebApiFeatures.Fetch);
options.WebApi.Fetch.HttpClient = sharedClient;   // every engine built from this
```

### 4.22 `Intl` reads the CLDR provider for currency symbols and week info ([#3336](https://github.com/sebastienros/jint/issues/3336))

`Intl.NumberFormat`'s currency symbols came from a hardcoded switch inside the engine, and
`Intl.Locale.prototype.getWeekInfo` read the embedded CLDR week data directly. Both now go through
`Options.Intl.CldrProvider` — `GetCurrencyData` and `GetWeekInfo` — so overriding either reaches script:

```c#
// 5.x — one override, and Intl.NumberFormat().format() shows it
sealed class MyCurrencies : DefaultCldrProvider
{
    public override CurrencyData? GetCurrencyData(string locale, string currencyCode)
        => currencyCode == "XCD"
            ? new CurrencyData { Symbol = "EC$", NarrowSymbol = "$", DisplayName = "East Caribbean dollars" }
            : base.GetCurrencyData(locale, currencyCode);
}
```

An engine that configures no provider, or one that derives from `DefaultCldrProvider`, has CLDR's symbols and names for
every locale ([4.310](#4-310-a-currency-amount-is-written-with-the-locale-s-pattern-symbol-and-name)).

**What could break:** a host implementing `ICldrProvider` from scratch rather than deriving from
`DefaultCldrProvider`. Its `GetCurrencyData` and `GetWeekInfo` were dead code and are now read, so whatever
they return is what script sees. Returning `null` from `GetCurrencyData` formats the currency *code*
(`"USD 12.50"`), which is what `currencyDisplay: "code"` has always produced; returning `null` from
`GetWeekInfo` keeps the embedded week data. `currencyDisplay: "code"` never consults the provider, because
the specification fixes that display to the currency code.
### 4.23 A value registered on a `ShadowRealm` belongs to that realm ([#3325](https://github.com/sebastienros/jint/issues/3325))

`ShadowRealm.SetValue` built its value against whichever realm the host called from — the principal one —
and then installed it on the shadow realm's global object. The wrapper therefore carried the principal
realm's `Object.prototype`, so script inside the realm saw an object that was not `instanceof Object`:

```csharp
var shadowRealm = engine.Intrinsics.ShadowRealm.Construct();
shadowRealm.SetValue("company", new Company("acme"));

// 4.16.x: false — the wrapper's prototype came from a realm this script cannot reach
// 5.x:    true
shadowRealm.Evaluate("company instanceof Object");
```

Every overload now registers with the shadow realm as the running realm, so the prototype comes from that
realm's intrinsics: an object gets its `Object.prototype`, a delegate its `Function.prototype`, a projected
array its `Array.prototype`, and a `Type` a prototype object chained to its `Object.prototype`.

**What could break:** a host comparing such a value's prototype against `engine.Intrinsics` — that is the
principal realm's, and it is no longer what the value inherits from. `Engine.SetValue` is unchanged, and so
is a `JsValue` the host built itself and passed to the `JsValue` overload: only what `SetValue` converts
moves.

### 4.24 `ShadowRealm.ImportValue` takes the engine's host-call reservation ([#3324](https://github.com/sebastienros/jint/issues/3324))

It loads, links and evaluates a module graph, and it used to claim the engine for none of that — only for
the continuation drain at the end, and then only for the length of the drain. A second thread reaching the
engine during a load was served instead of refused. It now claims the engine for the whole call, the same
way `ShadowRealm.Evaluate` and `ShadowRealm.SetValue` do.

Nothing changes for a host importing on the engine's own thread, or into an idle engine: the reservation
takes its re-entrant branch in the first case and claims an unowned engine in the second. What changes is an
import issued while the engine is busy elsewhere, which now fails with `InvalidOperationException` instead
of running concurrently.

### 4.25 A host-issued `JsonParser.Parse` is one run, with its own budget ([#3342](https://github.com/sebastienros/jint/issues/3342))

`JsonParser`'s scanner observes execution constraints, so a long document is interruptible. But `Parse` was
not itself a bracketed entry, and `ExecuteWithConstraints` re-arms a time limit as a run *ends* — so a
direct `Parse` was measured against a deadline belonging to whatever ran last, however long ago:

```csharp
var engine = new Engine(o => o.LimitExecutionTime(TimeSpan.FromMilliseconds(200)));
var json = "{\"a\":\"" + new string('x', 60_000) + "\"}";

new JsonParser(engine).Parse(json);          // 4.16.x: fine, on a never-used engine
engine.Evaluate("1 + 1"); Thread.Sleep(1000);
new JsonParser(engine).Parse(json);          // 4.16.x: TimeoutException
engine.Evaluate("JSON.parse(doc).a.length"); // 4.16.x: fine — the Evaluate is the bracket
```

The same document, the same engine, the same limit, and the answer depended on what the engine had done
earlier and how long ago. A `MemoryLimitConstraint` had the mirror-image hole: with no entry to attach to, a
host-issued parse was accounted against no operation at all, so `LimitMemory` did not bound it.

All three overloads now take the bracket their sibling `JsonSerializer.Serialize` has always taken. A parse
issued by the host is one run: this engine's constraints are armed on the way in and rewound on the way out,
and its allocations are charged.

**What could break:** a parse reached from *inside* script — `JSON.parse`, a JSON module, `response.json()`,
a JWK import — is unchanged, and deliberately so. It takes the nested branch, arms nothing, and goes on
spending the surrounding evaluation's budget, which is what bounds a large document a script hands to
`JSON.parse`. What changes is a parse the host issues itself: it now gets a budget instead of an arbitrary
one, and a `LimitMemory` that had never applied to it now does. A host relying on `Parse` being
unaccounted — parsing a document larger than its own `LimitMemory` between evaluations — has to raise the
limit or bracket the parse in a `MemoryLimitConstraint.Begin`/`End` window of its own.

### 4.26 A deep recursion no longer refuses the host that started it ([#3343](https://github.com/sebastienros/jint/issues/3343))

`Options.Constraints.MaxExecutionStackCount` selects a lane that continues a deep call chain on a fresh
thread while the calling thread blocks. That hop did not transfer engine ownership, so
`Engine._ownerThreadId` went on naming the thread parked below it and every public entry made from the far
side took the wrong-owner path:

```csharp
var engine = new Engine(o => o.Constraints.MaxExecutionStackCount = 1_000_000);
engine.SetValue("probe", new Func<int, int>(d => { engine.Evaluate("1 + 1"); return d; }));
engine.Execute("function recurse(n) { return n === 0 ? probe(n) : recurse(n - 1) + 0; }");

engine.Evaluate("recurse(10)");    // 4.16.x: fine
engine.Evaluate("recurse(2000)");  // 4.16.x: InvalidOperationException, "already in use by another thread"
```

One host thread, one script, no concurrency — the engine refused itself, and the exception escaped the
callback and killed the evaluation. `JsValue.FromObject`, `JsonParser.Parse` and anything else behind the
ownership check failed the same way. Combining the setting with `LimitMemory` was worse still: the memory
constraint checks ownership on every statement, so a *plain* script with no host callback at all died at the
first hop.

The hop now hands ownership over for its duration and takes it back afterwards, carrying the memory-limit
segment with it so allocations are charged to the thread that makes them. It is a transfer, not a release: an
unrelated thread reaching a public entry mid-hop is refused exactly as it was before the hop started.

**What could break:** nothing an embedder configured. A test asserting that the exception is thrown was
asserting the bug. An engine left at the default `MaxExecutionStackCount` (`-1`) never took this lane and is
unaffected — `Options.Constraints.StackOverflowGuard`, the default, throws a `RangeError` without hopping
threads.

### 4.27 A long `+` returns a deferred string ([#3350](https://github.com/sebastienros/jint/issues/3350))

`s += x` and `s = s + x` mean the same thing and did not cost the same thing: the compound form builds into a
`StringBuilder`-backed value and is amortised linear, while a plain `+` produced a flat string per operation
and so copied the whole accumulated left operand on every iteration. Prepending (`s = x + s`) had no fast
path at all. From v5 a `+` whose result is at least 512 characters returns an *immutable* two-operand node
instead, and materializes the text on the first read that needs characters.

**What could break:** nothing a script can see — the value is the string it stands for, for equality,
hashing, property keys, `length`, every `String.prototype` method and `JSON.stringify`. Three things a host
might notice:

- `engine.Evaluate("a + b")` may hand back a `JsString` **subclass**. It always could — `+=` has returned one
  since long before v5 — so `is JsString`, `AsString()`, `ToString()` and `ToObject()` are unaffected, but an
  exact-type test (`result.GetType() == typeof(JsString)`) now fails for one more shape.
- The result keeps its two operands alive until something reads its text. A host that concatenates a large
  string and holds only the result, expecting the operands to become collectable immediately, gets that back
  by reading the result once (`AsString()` is enough) — the node then drops both references.
- Under `LimitMemory` the node is charged when it is built, for its shorter operand, rather than for the full
  copy 4.16 made ([#4162](https://github.com/sebastienros/jint/issues/4162)). `s = s + x` is therefore charged
  linearly — a loop 4.16 refused at 16 MB passes at about 6 MB — while one large `+` the script also reads is
  charged up to 1.5 times what 4.16 charged. A `+` whose result alone exceeds the whole budget throws
  `MemoryLimitExceededException` before the value exists, and `MemoryLimitConstraint.AllocatedBytes` counts
  characters charged but not yet allocated. A host copying out many values that share characters should read
  them through `Engine.ConvertResult` under `ResultLimits`, which also checks each such copy against the budget
  before making it ([#4175](https://github.com/sebastienros/jint/issues/4175)); `ToString()` and `ToObject()`
  are not bounded.
### 4.28 A read-only host collection refuses script with a JavaScript error ([#3382](https://github.com/sebastienros/jint/issues/3382))

A wrapped collection that declares itself read-only — `ReadOnlyCollection<T>`, `ImmutableList<T>`,
`ImmutableArray<T>`, `ArrayList.ReadOnly(…)`, a host `IList<T>` whose `IsReadOnly` is `true`, or anything
reaching the engine as `IReadOnlyList<T>` — raised the CLR's own `NotSupportedException` out of
`Engine.Evaluate` when script tried to change it. Not a `JavaScriptException`, so neither a script
`try`/`catch` nor a host `catch (JavaScriptException)` could see it:

```js
// 4.16.x, for engine.SetValue("ro", new ReadOnlyCollection<int>([1, 2, 3]))
//         with options.Interop.AllowWrite = true
ro.push(4)        // NotSupportedException: Collection is read-only.
ro.pop()          // NotSupportedException
ro.length = 5     // NotSupportedException
delete ro[0]      // NotSupportedException
```

Each of those now gets the answer the specification gives for the same operation on a frozen array-like,
which is not the same answer for all of them. `push`, `pop`, `splice`, `sort` and `reverse` are specified in
terms of `Set(O, k, v, true)` and `DeletePropertyOrThrow`, so they raise a `TypeError` in either mode; a bare
assignment is an ordinary `[[Set]]` returning `false`, which is a `TypeError` only in strict mode:

```js
// 5.x
ro.push(4)        // TypeError: Cannot assign to read only property '3' of object '#<Object>'
ro.length = 5     // sloppy: silently ignored;  strict: TypeError
ro[0] = 9         // sloppy: silently ignored;  strict: TypeError
delete ro[0]      // sloppy: false;             strict: TypeError
```

The collection is left untouched in every case, which it was not before: `pop` and `splice` reached the
target and mutated it part-way before the CLR refused.

`ArraySegment<T>` moves in the same change and to a different place. It reports
`ICollection<T>.IsReadOnly` as `true` to mean *cannot grow* — the same thing `T[]` reports through that
interface — so it is treated as **fixed-size**: length changes are refused with the `TypeError` a `T[]` live
view already gave, and element writes keep working.

**What could break:** a `catch (NotSupportedException)` around `Evaluate` written to absorb this no longer
fires. Script that relied on a length change silently succeeding never existed — it threw. Nothing changes
for a growable collection, for `Options.Interop.AllowWrite = false` (which refused these writes already), or
for a `T[]` exposed under `ArrayConversionMode.LiveView`.

### 4.29 `Intl` reads the CLDR provider for date names and numbering-system digits ([#3354](https://github.com/sebastienros/jint/issues/3354))

`Intl.DateTimeFormat` took its month, weekday and day-period names straight from .NET's `CultureInfo`, and
every formatter transliterated digits by looking the numbering system up in an embedded table. Both now go
through `Options.Intl.CldrProvider` — `GetMonthNames`, `GetWeekdayNames`, `GetDayPeriods` and
`GetNumberingSystemDigits` — so overriding any of them reaches script:

```c#
// 5.x — one override, and Intl.DateTimeFormat().format() shows it
sealed class MyMonths : DefaultCldrProvider
{
    public override string[]? GetMonthNames(string locale, string style, string? calendar)
        => style == "long" && locale.StartsWith("fr")
            ? ["Nivose", "Pluviose", "Ventose", "Germinal", "Floreal", "Prairial",
               "Messidor", "Thermidor", "Fructidor", "Vendemiaire", "Brumaire", "Frimaire"]
            : base.GetMonthNames(locale, style, calendar);
}
```

`GetNumberingSystemDigits` is now also what makes a numbering system *usable*: `Intl.NumberFormat`,
`Intl.RelativeTimeFormat` and `Intl.DurationFormat` accept exactly the systems it answers for, and
`Intl.DateTimeFormat` accepts those plus whatever `GetSupportedNumberingSystems` advertises. Before this,
a host could advertise a system through `Intl.supportedValuesOf('numberingSystem')` that every constructor
then rejected, with nothing able to transliterate it. The provider is asked once, while the formatter is
being constructed; `format()` reads the resolved digits and never calls the provider.

An engine that configures no provider — or one whose provider derives from `DefaultCldrProvider` — formats
exactly as it did before. The names `DefaultCldrProvider` answers with are read out of the same
`CultureInfo` the formatter would otherwise have used, and a provider whose names match .NET's writes
nothing at all.

**What could break:** a host implementing `ICldrProvider` from scratch rather than deriving from
`DefaultCldrProvider`. Its `GetMonthNames`, `GetWeekdayNames`, `GetDayPeriods` and
`GetNumberingSystemDigits` were dead code and are now read. The fallback is per member and per style:
`null`, or an array of the wrong length, keeps .NET's data, so a provider that answers only for `"long"`
months keeps .NET's abbreviated ones. Two lanes stayed out of reach when this shipped and are reached in
4.33: `month: "narrow"` / `weekday: "narrow"`, and the day period a `timeStyle` writes.

### 4.30 A calendar `ICalendarProvider` claims is a calendar `Temporal` accepts ([#3355](https://github.com/sebastienros/jint/issues/3355))

`ICalendarProvider` could correct one of the eleven non-ISO calendars Jint implements, and nothing more.
*Adding* one was documented as four overrides and was in fact impossible at any number: every `Temporal`
entry point canonicalizes the identifier through a fixed table of eighteen before a provider is consulted,
so `withCalendar('mayan')` was a `RangeError` that no provider could prevent. `ICalendarProvider.GetSupportedCalendars`
had no caller at all — `Intl.supportedValuesOf('calendar')` reads `ICldrProvider.GetSupportedCalendars`,
which is a different provider.

Three things changed, none of which an unconfigured engine can observe:

- **Canonicalization asks the provider.** An identifier Jint's own table does not name, that is a
  well-formed Unicode calendar type and that the configured provider claims, is now a valid calendar
  identifier — in `withCalendar`, in a `calendar` field and in a `[u-ca=…]` annotation.
- **`DefaultCalendarProvider.IsSupported` answers from `GetSupportedCalendars()`** instead of from its own
  hardcoded list, so the two cannot disagree and adding a calendar is three overrides rather than four. The
  two lists held exactly the same eleven identifiers, so the answer is unchanged for every input.
- **An unknown calendar reaching a conversion is a `RangeError`, not a `NotSupportedException`.** That
  applies to a provider that names a calendar and then hands its conversion back to the base class, and to
  calendar arithmetic — `add`, `subtract`, `until`, `since` — which is implemented per calendar inside the
  engine and is not routed through the provider. Both used to throw a CLR exception out of
  `Engine.Evaluate`, where neither script nor an embedder's `catch (JintException)` could see it.

```c#
// 5.x — three overrides, and Temporal accepts the identifier everywhere
sealed class WithMayan : DefaultCalendarProvider
{
    public override IReadOnlyCollection<string> GetSupportedCalendars() => [.. base.GetSupportedCalendars(), "mayan"];
    public override CalendarFields IsoToCalendarFields(string calendar, int isoYear, int isoMonth, int isoDay) => …;
    public override IsoDateFields? CalendarFieldsToIso(string calendar, int year, string? monthCode, int month, int day, string overflow) => …;
}
```

**What could break:** a provider whose `IsSupported` and `GetSupportedCalendars` disagreed. `IsSupported` is
now the list's answer for anything deriving from `DefaultCalendarProvider` without overriding it, and it is
the question the engine asks — so a calendar in the list is now claimed, and one absent from it is not.
A provider implementing `ICalendarProvider` from scratch is unaffected: both members are still its own.
Second, a host calendar reaches construction, the field accessors, `with`, `toString` and the
`PlainYearMonth`/`PlainMonthDay` conversions, but neither arithmetic nor `Intl.DateTimeFormat`; both refused
it with a `RangeError` when this shipped.
[§4.40](#4-38-one-list-of-calendars-and-icalendarprovider-owns-it-3404) gives it `Intl`, and
[§4.44](#4-44-calendar-arithmetic-is-answered-by-whoever-answers-for-the-calendar-3403) gives it arithmetic.

### 4.31 A module graph too deep to link raises an error instead of ending the process ([#3401](https://github.com/sebastienros/jint/issues/3401))

`CyclicModuleRecord.InnerModuleLinking` and `InnerModuleEvaluation` descend once per module, the way the
spec writes them. The load phase does not — it drives a work queue — so the depth of a graph an engine
can *load* is `Options.Modules.MaxModuleGraphDepth`, while the depth it can *link and evaluate* was the
calling thread's stack. Exceeding that is a native stack overflow: no exception, nothing in a `catch`,
no log, and the process gone. Measured at roughly 700 bytes of stack per module, a thousand-module import
needed 640–768 KB on `net8.0` and 768–896 KB on `net10.0` — inside a factor of two of an ordinary thread's
stack, which is why [#3308](https://github.com/sebastienros/jint/issues/3308) killed one CI leg and passed
on four.

Both algorithms now probe for headroom, under the same `Options.Constraints.StackOverflowGuard` that covers
script recursion ([4.5](#4-5-the-stack-overflow-guard-is-enabled-by-default-3057)), and raise
`RangeError: Maximum call stack size exceeded while linking module '…'` — or `while evaluating module '…'` —
naming the module the walk gave up on. It is an ordinary JavaScript error: a rejection for `import()`, a
`JavaScriptException` out of `Engine.Modules.Import`, and an engine that still runs script afterwards. A
graph that fails during evaluation is left *errored* — every module the walk had reached is marked evaluated
with that error — so importing the same root again fails the same way rather than handing back a namespace
for a graph whose bodies never ran.

Unlike the script lane, this half is **not** displaced by `Options.Constraints.MaxExecutionStackCount`: that
limit's own probe sits at the call expression, which no part of the module pipeline reaches, so honouring the
precedence there would leave nothing in its place.

**What could break:** a host that already sized its threads for its deepest graph sees no change — the probe
fires only where the process would otherwise have died. What changes is that "too deep" is now an outcome you
can observe, so a graph near the limit surfaces as a failed import rather than as an occasional lost process.
This is a catchable *failure*, not a raised ceiling: how deep a graph an engine can import is still decided by
the thread's stack rather than by `MaxModuleGraphDepth`. Making the two algorithms iterative, the way loading
already is, is tracked in [#3401](https://github.com/sebastienros/jint/issues/3401).

### 4.32 A host operator that throws reports what it threw ([#3408](https://github.com/sebastienros/jint/issues/3408))

With `Options.Interop.AllowOperatorOverloading = true`, an exception raised inside a host `operator` reached
the embedder as something else. Every other interop call site normalizes what it catches with
`e as TargetInvocationException ?? new TargetInvocationException(e)`; the operator path wrapped
`e.InnerException`, and by the time it catches, the invoke has already been unwrapped — so it reported the
host exception's *cause*, or, when there was none, an empty `TargetInvocationException`:

```csharp
// 4.16.x, for a host type whose operator+ throws InvalidOperationException("HOST BOOM")
//         and whose operator- throws NotSupportedException("…", new ArgumentException("nested cause"))
engine.Evaluate("a.Add(b)");   // InvalidOperationException: HOST BOOM
engine.Evaluate("a + b");      // TargetInvocationException: Exception has been thrown by the
                               //                            target of an invocation.  ← message gone
engine.Evaluate("a.Sub(b)");   // NotSupportedException: metres do not subtract
engine.Evaluate("a - b");      // ArgumentException: nested cause                       ← the cause, not the error
```

```csharp
// 5.x — the operator and the ordinary method are the same exception
engine.Evaluate("a + b");      // InvalidOperationException: HOST BOOM
engine.Evaluate("a - b");      // NotSupportedException: metres do not subtract
```

`Options.CatchClrExceptions()` moves with it: the `JavaScriptException` is now built from the host
exception, so `JintException.TryGetClrException` hands back that exception rather than a placeholder, and
`Options.Interop.ExposeDetailedExceptionMessages = true` shows the host's message rather than the
placeholder's.

**What could break:** a `catch` written around `Evaluate` to absorb the placeholder — `catch
(TargetInvocationException)`, or a `catch` for the exception type that happened to be the host exception's
`InnerException`. Catch the exception the host actually raises instead. There is no option to restore the
old shape; the old shape reported an exception nothing threw.

### 4.33 An overload the argument cannot bind to is no longer selected ([#3407](https://github.com/sebastienros/jint/issues/3407))

Overload scoring rates each argument against each parameter and had no verdict for a plain type mismatch:
anything it did not recognize scored "will rarely succeed", and a *positive* score is a match. So a candidate
the argument could never bind to was selected whenever it was the only one, and the call then died converting
the argument. Two places take the first match and stop, and both were affected.

**Operators.** For a host type whose only `+` is `(T, T)`, four spec-defined expressions threw instead of
evaluating. There is no overload for those operand pairs, so `ApplyStringOrNumericBinaryOperator` applies:
`ToPrimitive` both operands and, one of them being a string, concatenate.

```js
// 4.16.x, for engine.SetValue("v", new Vector2D(1, 2)) with AllowOperatorOverloading = true
'text ' + v        // InvalidCastException: Invalid cast from 'System.String' to 'Vector2D'
v + ' text'        // InvalidCastException
1 + v              // InvalidCastException: Invalid cast from 'System.Double' to 'Vector2D'
true + v           // InvalidCastException: Invalid cast from 'System.Boolean' to 'Vector2D'
```

```js
// 5.x
'text ' + v        // "text (1, 2)"
v + ' text'        // "(1, 2) text"
1 + v              // "1(1, 2)"
true + v           // "true(1, 2)"
```

An overload that *does* accept the pair still wins: declare `(T, double)`, `(double, T)` or `(string, T)`
and those expressions are operator calls exactly as before.

**Constructors.** `new Boxed('text')`, where the only constructor takes a type no string converts to, raised
the CLR's `InvalidCastException` out of `Evaluate` — not a `JavaScriptException`, so no script `catch` and no
host `catch (JavaScriptException)` could see it. It is now the resolution failure it always was, a `TypeError`
reading `Could not resolve a constructor for the specified arguments.`

Method calls are unchanged: `MethodInfoFunction` already asked the converter per candidate and moved on when
it declined, so a hopeless candidate was proposed and then rejected. It is no longer proposed.

**What could break:** a `catch (InvalidCastException)` around `Evaluate` written to absorb either shape no
longer fires — catch `JavaScriptException`, or stop writing the expression that threw. A host relying on
`'s' + v` throwing as a type check has to test explicitly instead. Nothing changes for
`AllowOperatorOverloading = false`, which took the concatenating path already.
### 4.34 A narrow date name is narrow, and a `timeStyle` day period is the locale's ([#3398](https://github.com/sebastienros/jint/issues/3398), [#3399](https://github.com/sebastienros/jint/issues/3399))

Two lanes of `Intl.DateTimeFormat` wrote something other than the locale data the specification names, and
both are the ones 4.29 could not reach.

**`month: "narrow"` and `weekday: "narrow"` rendered the abbreviated name.** Both options mapped onto the
abbreviated .NET pattern letter — `MMM`, `ddd` — because .NET has no narrow one. The narrow names now go
into that formatter's own `DateTimeFormatInfo`, so the same pattern letter writes them:

```js
// 5.0
new Intl.DateTimeFormat('en', { month: 'narrow' }).format(Date.UTC(2024, 0, 15));   // "Jan"
new Intl.DateTimeFormat('en', { weekday: 'narrow' }).format(Date.UTC(2024, 0, 15)); // "Mon"

// 5.x — what every browser writes
new Intl.DateTimeFormat('en', { month: 'narrow' }).format(Date.UTC(2024, 0, 15));   // "J"
new Intl.DateTimeFormat('en', { weekday: 'narrow' }).format(Date.UTC(2024, 0, 15)); // "M"
```

`ICldrProvider.GetMonthNames` and `GetWeekdayNames` are asked for `"narrow"` for the first time, and unlike
the other styles the shared `DefaultCldrProvider.Instance` is asked too, because .NET has nowhere to read
either answer from directly. Narrow **weekdays** start from `ShortestDayNames`, a slot no pattern letter
reaches and whose contents are a *platform* difference rather than a locale one: for `en` it holds CLDR's
narrow names on Windows (`S`, `M`, `T`, …) and its short ones on Linux (`Su`, `Mo`, `Tu`, …), so an array in
which no entry is a single text element is narrowed entry by entry and `Intl` writes the same seven either
way. Narrow **months** .NET does not carry at all, so they are derived the same way, from the first text
element of the abbreviated name, upper-cased in the locale's own casing rules. Both reproduce CLDR for
locales whose narrow form is an initial — Latin, Cyrillic and Greek — and neither does where it is not, such
as the numeric narrow months of `ja`, `ko`, `cs` and `he`; a host that needs those exactly overrides the one
member.

**`timeStyle` wrote English `AM`/`PM`.** The component lane (`hour` with `hour12`) rendered the locale's
designators and the `timeStyle` lane wrote two literals, so one formatter's two lanes disagreed:

```js
// 5.0
new Intl.DateTimeFormat('ar', { timeStyle: 'short' }).format(Date.UTC(2024, 0, 15, 15, 30));            // "3:30 PM"
new Intl.DateTimeFormat('ar', { hour: 'numeric', hour12: true }).format(Date.UTC(2024, 0, 15, 15, 30)); // "3 م"

// 5.x — both lanes, one source
new Intl.DateTimeFormat('ar', { timeStyle: 'short' }).format(Date.UTC(2024, 0, 15, 15, 30));            // "3:30 م"
```

**What could break:** any output containing a narrow month or weekday, and any `timeStyle` output in a
12-hour locale whose designators are not `AM`/`PM`. `en` is unchanged in both: its designators are those two
letters, and its narrow names are what the derivation produces. Formatting that asks for neither a narrow
style nor a day period is untouched, and so is the cost of constructing it — the narrow names are read only
when a narrow style was actually requested.
### 4.35 `Intl.DurationFormat` formats in the numbering system it reports ([#3400](https://github.com/sebastienros/jint/issues/3400))

`Intl.DurationFormat` resolved a numbering system, reported it from `resolvedOptions()`, and then wrote
Latin digits anyway. Its three siblings — `Intl.NumberFormat`, `Intl.DateTimeFormat`,
`Intl.RelativeTimeFormat` — all transliterated their output; this one stored the value and nothing read it.

```js
// 5.0
new Intl.DurationFormat('en', { numberingSystem: 'arab' }).resolvedOptions().numberingSystem; // "arab"
new Intl.DurationFormat('en', { numberingSystem: 'arab' }).format({ hours: 12, minutes: 30 }); // "12 hr, 30 min"

// 5.x
new Intl.DurationFormat('en', { numberingSystem: 'arab' }).format({ hours: 12, minutes: 30 }); // "١٢ hr, ٣٠ min"
new Intl.DurationFormat('en', { numberingSystem: 'arab', style: 'digital' }).format({ hours: 1, minutes: 2, seconds: 3 }); // "١:٠٢:٠٣"
```

Digits only: a unit name is not a number, so `hr` and `min` keep their own characters, which is what
`formatToParts` already said by giving them a `unit` type rather than an `integer` one. `format()` and
`formatToParts()` agree, because the specification defines the first as the concatenation of the second.

**What could break:** a duration formatted with an explicit `numberingSystem`, or a `-u-nu-` extension, that
is not `latn`. Nothing else moves — a formatter that resolves to `latn`, which is every formatter that does
not ask for something else, writes exactly what it wrote before.
### 4.37 A host collection exposed as `IList<T>` refuses a growing generic with a `TypeError` ([#3394](https://github.com/sebastienros/jint/issues/3394))

A host object handed to script under a collection *interface* — `ObjectWrapper.Create(engine, target,
typeof(IList<int>))`, which is what a `WrapObjectDelegate` writes — gets a plain wrapper whose `length` is
the target's read-only `Count`. `Array.prototype` generics read it through a reflected indexer, and one that
had to write past the end took the index straight to the collection:

```js
// 4.16.x, for engine.SetValue("host", ObjectWrapper.Create(engine, items, typeof(IList<int>)))
Array.prototype.push.call(host, 4)        // ArgumentOutOfRangeException out of Evaluate
Array.prototype.unshift.call(host, 0)     // ArgumentOutOfRangeException
```

Both are `Set(O, k, v, true)` over a position the view cannot hold, so both are now the `TypeError` that a
`false` `[[Set]]` raises — the same answer `Array.prototype.splice.call(host, 0, 0)` already gave for the
`length` write it makes. The collection is left untouched.

**What could break:** a `catch (ArgumentOutOfRangeException)` around `Evaluate` written to absorb this no
longer fires. Nothing changes for a target exposed under its own type or under a type that implements
`IList<T>` (both get a typed, growable wrapper), for reads, or for any generic that stays inside the
collection's bounds.
### 4.38 One list of calendars, and `ICalendarProvider` owns it ([#3404](https://github.com/sebastienros/jint/issues/3404))

Jint held the calendar identifiers in three places — `TemporalHelpers.CanonicalizeCalendar`,
`DateTimeFormatConstructor`'s own table and alias map, and `DefaultCldrProvider.GetSupportedCalendars` —
plus a fourth membership scan inside `Intl.DisplayNames`. They agreed on the sixteen for a default engine
and on nothing else: two different alias tables, and only one of them could be extended, so a calendar a
host added existed for `Temporal` and was invisible to `Intl`.

[AvailableCalendars](https://tc39.es/ecma402/#sec-availablecalendars) is one list, defined as the calendars
the implementation can format, and read by `Intl.supportedValuesOf('calendar')`, by `Intl.DateTimeFormat`'s
`calendar` option and — as its literal first step — by
[Temporal's `CanonicalizeCalendar`](https://tc39.es/proposal-temporal/#sec-temporal-canonicalizecalendar).
All four sites now read one internal `AvailableCalendars`, whose alias handling is the engine's existing
`CanonicalizeUValue("ca", …)` and whose extension point is `ICalendarProvider.GetSupportedCalendars`.

```js
// with a provider that adds "mayan" — 5.0 answered "gregory", false, and "gregory"
new Intl.DateTimeFormat('en', { calendar: 'mayan' }).resolvedOptions().calendar; // "mayan"
Intl.supportedValuesOf('calendar').includes('mayan');                            // true
new Intl.DateTimeFormat('en', { calendar: 'mayan', year: 'numeric', timeZone: 'UTC' })
    .format(Date.UTC(2024, 2, 5));                                               // "5138"
```

`islamic` and `islamic-rgsa` are the one place the two services still part, and they part because the two
specifications ask for different things: `Temporal` refuses both unless a host's provider claims them, while
[CreateDateTimeFormat](https://tc39.es/proposal-intl-era-monthcode/#sec-createdatetimeformat) resolves `islamic`
to `islamic-tbla` and ignores `islamic-rgsa`, which leaves the locale's own calendar. In 4.x a formatter resolved
both to `islamic-civil`, one day apart from `islamic-tbla`; ask for `islamic-civil` by name to keep it.

Nothing else an unconfigured engine does changes: the sixteen and the aliases behave exactly as the four tables
made them behave.

**What could break:** a host overriding `ICldrProvider.GetSupportedCalendars`. See [2. Removed API](#2-removed-api).
### 4.39 A host object's `Symbol.dispose`, `Symbol.asyncDispose` and `toJSON` belong to its own realm ([#3365](https://github.com/sebastienros/jint/issues/3365))

`ObjectWrapper` builds three members eagerly — `Symbol.dispose` for an `IDisposable` target,
`Symbol.asyncDispose` for an `IAsyncDisposable` one, and `toJSON` for a type that has one — and built them
as functions of the engine's **principal** realm. Every other member of the same object is resolved lazily
and takes the realm that is running, so inside a `ShadowRealm` the two disagreed on the same object:

```js
// 4.16.x, for shadowRealm.SetValue("handle", new Handle())  — a sealed class : IDisposable
handle.Dispose instanceof Function            // true
typeof handle[Symbol.dispose]                 // "function"
handle[Symbol.dispose] instanceof Function    // false
```

All three are now functions of the realm the wrapper is created in — the same realm its own prototype comes
from, and the one `ShadowRealm.SetValue` enters deliberately ([§4.23](#4-23-a-value-registered-on-a-shadowrealm-belongs-to-that-realm-3325)).

**What could break:** nothing that worked. Calling the member never consulted its prototype, so `using` and
`JSON.stringify` behaved correctly throughout; what changes is that a feature detection
(`x instanceof Function`), a reach for `call`/`apply`/`bind`, or an `Object.getPrototypeOf` inside a shadow
realm now gets the answer the realm's own intrinsics give. A host function the embedder builds itself
through `new ClrFunction(engine, …)` is unaffected and still belongs to the principal realm.
### 4.40 An index on a host collection is one property, however it is spelled ([#3384](https://github.com/sebastienros/jint/issues/3384))

`x[3]` and `x["3"]` are one property key, and a wrapped CLR collection answered them from two different
places: a number key went to the array-like view, a string key to the reflected indexer, which took whatever
index it parsed out of the key straight to the collection. So on a `List<int>` of three elements:

```js
// 4.16.x, for engine.SetValue("x", new List<int> { 1, 2, 3 })
//         with options.Interop.AllowWrite = true
x[3] = 9                    // ArgumentOutOfRangeException out of Evaluate
x["3"] = 9                  // ArgumentOutOfRangeException
x["3"]                      // ArgumentOutOfRangeException — a read
Object.assign(x, { 3: 9 })  // ArgumentOutOfRangeException
delete x[3]                 // ArgumentOutOfRangeException
x[-1] = 9                   // ArgumentOutOfRangeException
x.length = 5                // grows the list to 1,2,3,0,0
```

None of those is a `JavaScriptException`, so neither a script `try`/`catch` nor a host
`catch (JavaScriptException)` could see them. The view now answers every index-shaped key itself:

```js
// 5.x
x[3] = 9                    // 1,2,3,9  — what x.length = 4 already did
x["3"] = 9                  // 1,2,3,9
x[5] = 9                    // 1,2,3,0,0,9 — exactly what x.length = 6; x[5] = 9 gives
x["3"]                      // undefined
Object.assign(x, { 3: 9 })  // 1,2,3,9
delete x[3]                 // true, list untouched
x[-1] = 9                   // sloppy: silently ignored;  strict: TypeError
```

**A growable collection grows.** An index at or past the end is `CreateDataProperty` on an extensible
ordinary object, so it succeeds and makes room the way the `length` write does — including the default-valued
slots in between. A **fixed-size** target (`T[]` under `ArrayConversionMode.LiveView`, `ArraySegment<T>`,
`ArrayList.FixedSize`) keeps the `TypeError` #3381 gave it, and a **read-only** one keeps the refusal #3382
gave it.

**An index the view can never hold is refused, not handed to the collection.** A negative index, a
non-canonical one (`"08"`, `"+3"`), and one past what the target can address are all ordinary `[[Set]]`
refusals: silent outside strict mode, a `TypeError` inside it. `x[-1]` already read `undefined` and
`-1 in x` was already `false`, so there was no position to write to.

**A read-only exposed contract is now honoured by the view itself.** An array or list handed to script as
`IReadOnlyList<T>` refused element writes only when the index was string-spelled, because the refusal came
from that interface's get-only indexer rather than from the wrapper. It now refuses both spellings.

**What could break**, in each case only where the two spellings used to disagree:

- a `catch (ArgumentOutOfRangeException)` around `Evaluate` written to absorb an out-of-range index write no
  longer fires — the write succeeds on a growable collection and is refused on any other;
- `Object.freeze(list); list["0"] = 9` outside strict mode was a `TypeError` and is now silent, which is what
  `list[0] = 9` always did and what a frozen JavaScript array gives. `Reflect.set(list, "0", 9)` returns
  `false` instead of throwing, which is what `Reflect.set` is specified to do;
- `delete list["0"]` resets the slot instead of being refused, matching `delete list[0]`;
- a `T[]` live view accepts `x["2"] = 9`, which used to raise `ArgumentException` because the reflected
  indexer for an array is the `object`-typed `IList` one and bypassed item-type coercion.

Nothing changes for `Options.Interop.AllowWrite = false`, for a non-extensible or frozen wrapper, for a
dictionary-shaped target such as `JObject` (string keys still answer from its own keys), or for the
`Array.prototype` generics, which reached the view rather than the indexer already.

### 4.41 Two holes in the freeze, closed ([#3360](https://github.com/sebastienros/jint/issues/3360))

[§4.16](#4-16-options-is-configuration-until-an-engine-reads-it-and-frozen-afterwards-3327) says an `Options`
stops accepting changes once an engine has read it. Two things did not obey that, and both matter more now
that [§5.7](#5-7-a-host-can-read-back-the-configuration-of-an-engine-it-was-handed-3360) hands the frozen
instance to a host.

**`UseNodeBuiltinModules` on a frozen `Options` used to succeed silently.** It was the only public
configuration method that wrote a bare field rather than a guarded property, so it neither reached the engine
that already existed nor said so — while still changing every engine built from that instance afterwards,
including the process-wide instance behind `new Engine()`. It now throws
`InvalidOperationException` reading `Options.UseNodeBuiltinModules cannot be called…`, exactly as
`UseModules`, `AddLazyGlobal` and the rest already did.

**`Options.TimeSystem` memoized after the freeze.** The default `ITimeSystem` — a `DefaultTimeSystem` over
`Options.TimeZone` and `Options.Culture` — was built by the property's own getter and memoized into its
backing field with a plain `??=`. The engine's first read of it comes from `DateConstructor`, which is built
the first time a script touches `Date`, so the memoization landed *after* `MakeReadOnly`: reading a member of
a frozen `Options` wrote to it, and threads racing that read could be handed a clock each.

`MakeReadOnly()` now resolves it before it sets the flag, and the getter publishes with
`Interlocked.CompareExchange` for the unfrozen case. A frozen `Options` therefore has exactly one clock, and
reading it is a read — which is what makes §5.7 handing the instance back safe. Both instances were equal by
construction, so what `Date`, `Temporal.Now` and `Intl.DateTimeFormat` answer is unchanged.

**What could break:** code that called `UseNodeBuiltinModules` after building an engine now gets an exception
where it used to get silence — move the call before the first `new Engine(options)`. And freezing an
`Options`, which every engine build does, now allocates one `DefaultTimeSystem` even when nothing ever asks
for the clock, once per instance rather than once per engine; the default is built from `TimeZone` and
`Culture` as they stand at the freeze rather than at the first read, which on a frozen instance is the same
pair. Assigning `TimeSystem = null` before the freeze still gets the default back on the next read, as before.

**What is *not* closed, and is not a hole:** the freeze covers this object's settings, not the objects they
name. A `TypeResolver` (whose `Default` is a process-wide singleton with unguarded `MemberFilter`), a
`CultureInfo`, a module loader, an `HttpClient`, a storage or worker provider, and a `Constraint` instance the
host registered are all still the host's own mutable objects, reachable exactly as they were before they were
handed to Jint.

### 4.42 A regex built at run time is bounded by the configured `RegexTimeout` ([#3431](https://github.com/sebastienros/jint/issues/3431))

`Options.Constraints.RegexTimeout` reached only the regular expressions Jint's parser saw. A pattern built
while the script was running — `new RegExp(...)`, `RegExp(...)`, `RegExp.prototype.compile`, the coercion
behind `"x".match("...")`, and the sticky splitter `@@split` rebuilds even from a literal — was adapted
outside the parser and picked up the parser package's own default (5 seconds) instead, the same value for
every engine in the process.

```csharp
var engine = new Engine(options => options.Constraints.RegexTimeout = TimeSpan.FromMilliseconds(50));

// 4.16.x: RegexMatchTimeoutException after ~5 s, MatchTimeout == 00:00:05
// 5.x:    RegexMatchTimeoutException after ~50 ms, MatchTimeout == 00:00:00.05
engine.Evaluate("'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa!'.match(new RegExp('^(a+)+$'))");
```

It moved in both directions: an engine that raised the timeout to 30 seconds was cut off at 5, and an
engine that lowered it — the reason a host sets it at all — ran for 5 seconds. An engine that never set
it was silently tightened from Jint's 10-second default to 5.

**What could break:** a run-time-built pattern that used to complete inside 5 seconds now has whatever
budget the engine was configured with, so an engine with a deliberately short `RegexTimeout` can raise
`RegexMatchTimeoutException` where it did not before. That is the setting doing what it says; raise
`Constraints.RegexTimeout`, or set `RegexTimeout` on the parsing options of the script in question, which
still outranks the constraint. A prepared script applies its budget to the regexes it builds as well as the
ones it declares; which budget that is became a question of its own in
[4.67](#4-67-a-prepared-script-s-regexes-run-under-the-executing-engine-s-regextimeout-3442).
### 4.43 A locale's own numbering system is what every `Intl` formatter resolves to ([#3418](https://github.com/sebastienros/jint/issues/3418))

Four formatters carry a `[[NumberingSystem]]`. Two of them asked `ICldrProvider.GetDefaultNumberingSystem`
when the caller named no system, and two returned `"latn"` unconditionally — so one engine gave one locale
two answers to the same question. All four now ask, through one helper, and the locale's default sits below
the locale's `-u-nu-` extension and below the `numberingSystem` option, where
[ResolveLocale](https://tc39.es/ecma402/#sec-resolvelocale) step 13 puts it.

```js
// 5.0 — with a CLDR-backed provider installed
new Intl.NumberFormat('ar-EG').resolvedOptions().numberingSystem;       // "arab"
new Intl.DurationFormat('ar-EG').resolvedOptions().numberingSystem;     // "latn"
new Intl.DurationFormat('ar-EG').format({ hours: 12 });                 // "12 hr"
new Intl.NumberFormat('ar-EG-u-nu-latn').resolvedOptions().numberingSystem;      // "arab"
new Intl.NumberFormat('ar-EG', { numberingSystem: 'nope' }).resolvedOptions().numberingSystem; // "latn"

// 5.x
new Intl.DurationFormat('ar-EG').resolvedOptions().numberingSystem;     // "arab"
new Intl.DurationFormat('ar-EG').format({ hours: 12 });                 // "١٢ hr"
new Intl.NumberFormat('ar-EG-u-nu-latn').resolvedOptions().numberingSystem;      // "latn"
new Intl.NumberFormat('ar-EG', { numberingSystem: 'nope' }).resolvedOptions().numberingSystem; // "arab"
```

The last two lines are `Intl.NumberFormat`'s half of the same defect: it read the locale's default into the
slot the `numberingSystem` option had just been read into, so the default outranked the `-u-nu-` extension
that must beat it, and a well-formed request for a system nothing can write dropped to Latin instead of
leaving the locale's default in place.

**What could break:** nothing on a default engine. The shipped `DefaultCldrProvider` has no per-locale
numbering data and answers `null` for every locale, so every formatter still resolves to `latn` and writes
exactly what it wrote before. It moves for an embedder who has installed a CLDR-backed
`ICldrProvider` — `Intl.RelativeTimeFormat` and `Intl.DurationFormat` now write that provider's digits for a
locale whose default is not Latin, the way `Intl.NumberFormat` and `Intl.DateTimeFormat` already did. To keep
Latin digits for such a locale, ask for them: `{ numberingSystem: 'latn' }`, or a `-u-nu-latn` subtag.
### 4.44 Calendar arithmetic is answered by whoever answers for the calendar ([#3403](https://github.com/sebastienros/jint/issues/3403))

`ICalendarProvider` supplies two conversions, ISO ↔ calendar fields, and the engine consulted them for the
field accessors, `from`, `with`, `toString` and the `PlainYearMonth`/`PlainMonthDay` conversions — but not
for `add`, `subtract`, `until` or `since`, which were written per calendar against the BCL. So a host that
**corrected** a calendar corrected half of it, and the two halves disagreed about the same date; a host that
**added** one got `RangeError: Calendar arithmetic is not implemented for 'mayan'`.

For a calendar the configured provider answers for, the year-and-month walk is now expressed in the two
conversions themselves: the same monthCode placed in the target year, ordinal months stepped across year
boundaries by the month count the conversion reports, and the day clamped to the month length it reports.
Weeks and days were always ISO days and still are.

```js
// with a provider that adds "mayan" — 5.0 raised RangeError for all of these
Temporal.PlainDate.from('2024-03-05').withCalendar('mayan').add({ months: 1 }).toString(); // "2024-04-05[u-ca=mayan]"
Temporal.PlainDate.from('2024-01-31').withCalendar('mayan').add({ months: 1 }).toString(); // "2024-02-29[u-ca=mayan]"
Temporal.PlainDate.from('2024-03-05').withCalendar('mayan')
    .until(Temporal.PlainDate.from('2025-07-19').withCalendar('mayan'), { largestUnit: 'month' }).toString(); // "P16M14D"
```

An engine that configures no provider reaches the per-calendar implementation it always did — proved, not
asserted: 774,158 `CalendarDateAdd` results over the eleven built-in calendars are byte-identical before and
after.

**What could break:** an engine that installs a provider for one calendar and relies on the engine's own
arithmetic for another. The provider is asked for every calendar it claims, and a derived
`DefaultCalendarProvider` claims all eleven by inheritance — which is the point, since its inherited
conversions are already what every field accessor reads. Over the same 774,158-case sweep the two paths
agree on 100.000% of cases within the BCL calendars' ranges. The 1.7% that differ are all `chinese` and
`dangi` dates whose arithmetic leaves `ChineseLunisolarCalendar`'s 1901–2101 or `KoreanLunisolarCalendar`'s
2051 ceiling, and out there the two part in kind rather than in detail:
[#3452](https://github.com/sebastienros/jint/pull/3452) made the engine's own arithmetic **refuse** a result
it cannot represent, while the provider path — which is written in the two conversions, and those still
answer — goes on answering. So
`Temporal.PlainDate.from('1950-01-01').withCalendar('chinese').subtract({ years: 100 })` is a `RangeError`
on a default engine and a date under any provider that claims `chinese`. To keep a calendar on the engine's
own arithmetic, do not claim it: override `IsSupported` to return `false` for it, or drop it from
`GetSupportedCalendars`.

What that answering path answers *with* changed after this section was written:
[4.50](#4-50-a-date-past-a-lunisolar-calendar-s-table-is-still-reckoned-in-that-calendar-3451) gave `chinese`
and `dangi` a real reckoning past the end of their tables, where the conversions used to fall back to
ISO-like fields. The subtraction above was `1849-11-13` — the ninth month, day 29, from a date in the
eleventh month, day 13 — and is now `1849-12-26`, which is the eleventh month, day 13.

A host provider is also free to clamp where the engine no longer does, and a conversion that answers with
its own boundary date every time is what made the month walk stand still forever. The walk keeps a
no-progress guard for that: a step that adds a month and does not move the date raises the same `RangeError`
an out-of-range addition raises, so a difference measured in a calendar the host supplied cannot hang the
engine either.

Two refusals that used to escape as CLR exceptions are now `RangeError`s a script can catch:
`DifferenceISODateTime` reached `CalendarDateUntil` with no realm to report against, and an out-of-range
difference threw out of `Engine.Evaluate`.


### 4.45 `GetOwnProperties` reports what the key enumerations report ([#3461](https://github.com/sebastienros/jint/pull/3461))

Deriving `GetOwnProperties` from `GetOwnPropertyKeys` ([2.6](#2-7-getownproperties-is-derived-not-overridden-3461))
makes it agree with every other enumeration, and for three object shapes the two used to differ. Nothing in
script changes; what changes is what a host reading `GetOwnProperties`, converting an object with
`ToObject()`, or inspecting a scope in the debugger sees.

| Object | `GetOwnProperties()` in 4.16.x | in 5.x |
| --- | --- | --- |
| a function | `prototype`, `length`, `name`, [`arguments`, `caller`], own keys | `length`, `name`, `prototype`, [`arguments`, `caller`], own keys — the order `Object.getOwnPropertyNames` always reported, and the order the specification creates them in |
| a `String` object | own keys, symbols, `length` | `"0"`…`"n-1"`, `length`, own keys, symbols — the character indices are own properties of a `String` object, and every script-visible enumeration already listed them |
| a host object overriding only `GetOwnPropertyKeys` | the engine's own (usually empty) property tables | the keys the host declares |

A plain object with integer-like keys is also reported in `[[OwnPropertyKeys]]` order now — integer indices
ascending, then strings in insertion order, then symbols — rather than in storage order. Again, that is the
order `Object.keys` already used.

One in-box object gained a key rather than reordering its own: a lazily created `f.prototype` keeps
`constructor` in a field and used to declare it to `GetOwnProperties` alone, so
`Object.getOwnPropertyNames(f.prototype)` and `Reflect.ownKeys(f.prototype)` answered `[]` for a property
`hasOwnProperty` and `Object.getOwnPropertyDescriptor` both reported. Both now answer `["constructor"]`. It
stays non-enumerable, so `Object.keys` and `for..in` are unchanged.

Two smaller consequences of the same derivation, both debugger-only:

- `DebugScope.BindingNames` lists string keys only. A symbol-keyed own property of the binding object used to
  appear in that list as its `Symbol(...)` description; a symbol is not a binding name.
- A `with` scope over a host object whose properties live outside the engine's tables is no longer reported as
  an empty scope and dropped from `DebugInformation.CurrentScopeChain`.

### 4.46 `Intl` writes the numbering system's digits in the parts lane, and only in the number ([#3455](https://github.com/sebastienros/jint/issues/3455), [#3456](https://github.com/sebastienros/jint/issues/3456))

[FormatNumeric](https://tc39.es/ecma402/#sec-formatnumber) is defined as the concatenation of exactly the
parts [FormatNumericToParts](https://tc39.es/ecma402/#sec-formatnumbertoparts) returns — both of them
[PartitionNumberPattern](https://tc39.es/ecma402/#sec-partitionnumberpattern) — so the two lanes cannot
legally disagree. `format` transliterated into `[[NumberingSystem]]` and `formatToParts` did not, and
`Intl.RelativeTimeFormat.prototype.formatToParts` inherited the Latin digits by copying those parts:

```js
const nf = new Intl.NumberFormat('en', { numberingSystem: 'arab' });
// 4.16.x / earlier 5.0
nf.format(1234.5);                                       // "١,٢٣٤٫٥"
nf.formatToParts(1234.5).map(p => p.value).join('');     // "1,234.5"
nf.formatRangeToParts(1, 5).map(p => p.value).join('');  // "1 - 5", against formatRange's "١-٥"

// 5.x — one number, one set of digits
nf.formatToParts(1234.5).map(p => p.value).join('');     // "١,٢٣٤٫٥"
nf.formatRangeToParts(1, 5).map(p => p.value).join('');  // "١-٥"
```

The same rewrite now applies to the number and not to the pattern it sits in.
`Intl.RelativeTimeFormat.prototype.format` transliterated its assembled string, so a `style: "short"`
abbreviation's full stop became the numbering system's decimal separator, and `Intl.NumberFormat.prototype.format`
did the same to a compact suffix in any locale whose own separator is not a full stop:

```js
// 4.16.x / earlier 5.0
new Intl.RelativeTimeFormat('en', { style: 'short', numberingSystem: 'arab' }).format(3, 'second');
// "in ٣ sec٫"  - U+066B ARABIC DECIMAL SEPARATOR, where the abbreviation's full stop belongs
new Intl.NumberFormat('de-DE', { numberingSystem: 'arab', notation: 'compact' }).format(1234567.891);
// "١,٢ Mio٫"

// 5.x
new Intl.RelativeTimeFormat('en', { style: 'short', numberingSystem: 'arab' }).format(3, 'second');  // "in ٣ sec."
new Intl.NumberFormat('de-DE', { numberingSystem: 'arab', notation: 'compact' }).format(1234567.891); // "١٫٢ Mio."
```

Two smaller things move with it. The `NumberFormat` an `Intl.RelativeTimeFormat` substitutes into its
patterns is now constructed with `[[NumberingSystem]]` in its options, as
[InitializeRelativeTimeFormat](https://tc39.es/ecma402/#sec-InitializeRelativeTimeFormat) requires — it had
been left to re-derive the system from a resolved locale the `numberingSystem` option had just stripped the
`-u-nu-` subtag from. And `formatRangeToParts` writes the separator `formatRange` writes rather than a fixed
`" - "`: the locale's tight form for a plain number, its spaced form for a currency, which is what test262's
`formatRange/en-US.js` and `formatRangeToParts/en-US.js` assert against each other.

**What could break:** nothing on a default engine — every formatter that resolves `latn` writes exactly what
it wrote before, and `latn` is what an unconfigured engine resolves for every locale. Output moves for a
formatter that asked for another numbering system, or for an embedder whose `ICldrProvider` gives a locale a
non-Latin default: the parts lane gains that system's digits, a pattern's own punctuation stops acquiring
them, and a locale whose decimal separator is a comma keeps its group separator as the full stop it is.
### 4.47 `Intl.DateTimeFormat`'s calendar default comes from the CLDR provider ([#3457](https://github.com/sebastienros/jint/issues/3457))

`ca` is a relevant extension key, and with no `calendar` option and no `-u-ca-` subtag its value is
`keyLocaleData[0]` — [ResolveLocale](https://tc39.es/ecma402/#sec-resolvelocale) step 13.c, the locale's own
calendar. That answer was read off `CultureInfo.Calendar` and mapped by .NET calendar *class*, which no host
could reach and which is coarser than the data: `HijriCalendar` and `UmAlQuraCalendar` are one .NET type each
and both answered `"islamic"`.

`ICldrProvider` gains a nineteenth member, `GetDefaultCalendar(string locale)`, and `DefaultCldrProvider`
answers it from CLDR's `calendarPreferenceData` — keyed by region, so a locale naming none is maximized
first. When this landed the table came from a CLDR release before 46, in which four regions preferred
something other than `gregory`: `AF` and `IR` (`persian`), `SA` (`islamic-umalqura`) and `TH` (`buddhist`).
[4.139](#4-139-intl-locale-s-hour-cycles-and-calendars-read-cldr-48-2-for-the-region-the-specification-picks-4159)
moved it to CLDR 48.2, where `SA` lists `gregorian` first, so three remain.

```js
// 4.16.x
new Intl.DateTimeFormat('ar-SA').resolvedOptions().calendar;             // "islamic"
new Intl.DateTimeFormat('ar-SA').format(new Date(Date.UTC(2026, 7, 27))); // "14/3/2026" - a Hijri day and month beside a Gregorian year

// earlier 5.0, from this section until 4.139
new Intl.DateTimeFormat('ar-SA').resolvedOptions().calendar;             // "islamic-umalqura"
new Intl.DateTimeFormat('ar-SA').format(new Date(Date.UTC(2026, 7, 27))); // "14/3/1448"

// 5.x
new Intl.DateTimeFormat('ar-SA').resolvedOptions().calendar;             // "gregory"
new Intl.DateTimeFormat('ar-SA').format(new Date(Date.UTC(2026, 7, 27))); // "27/8/2026"
new Intl.DateTimeFormat('ar-SA-u-ca-islamic-umalqura').format(new Date(Date.UTC(2026, 7, 27))); // "14/3/1448"
```

`islamic-umalqura` was never out of reach — it is in the supported list and an explicit
`{ calendar: 'islamic-umalqura' }` always resolved to it. It was only the *default* that could not name it,
and `islamic` is an identifier
[CreateDateTimeFormat](https://tc39.es/ecma402/#sec-createdatetimeformat) step 9 requires a formatter to
resolve away from rather than to.

Correcting the calendar a locale defaults to is now one override, the way correcting its numbering system is:

```c#
sealed class HebrewByDefault : DefaultCldrProvider
{
    public override string? GetDefaultCalendar(string locale) => "hebrew";
}
```

An answer the engine has no calendar for is discarded rather than resolved to — `keyLocaleData` is built from
the calendars the implementation supports — so a provider naming `"mayan"` gets `gregory`, as does one
answering `null`.

**What could break:** `ar-SA` reported and formatted in `islamic-umalqura` from this section until
[4.139](#4-139-intl-locale-s-hour-cycles-and-calendars-read-cldr-48-2-for-the-region-the-specification-picks-4159);
against 4.16.x it now reports `gregory` and writes a Gregorian date, where 4.16.x reported `islamic` and wrote
a Hijri day and month beside a Gregorian year. Every other locale reports exactly what it reported before,
`.NET`'s answer and CLDR's having already agreed everywhere else. A host implementing `ICldrProvider`
**from scratch** rather than deriving from `DefaultCldrProvider` has one more member to write; deriving costs
nothing, and [5.2](#5-2-changing-one-locale-datum-is-one-override-3335) is why that is the shape the
interface is documented for.
### 4.48 The blocking promise drain is bounded on the engine's clock, not on the wall clock ([#3406](https://github.com/sebastienros/jint/issues/3406))
### 4.49 `Duration.prototype.round` reckons in the calendar its `relativeTo` carries ([#3450](https://github.com/sebastienros/jint/issues/3450))

`round` read the calendar off a `PlainDate` `relativeTo` and then wrote `"iso8601"` into both calendar
operations it performs, so every rounding with a non-ISO `relativeTo` counted ISO years and ISO months under
that calendar's name. It now passes `relativeTo.[[Calendar]]`, which is what
[step 443](https://tc39.es/proposal-temporal/#sec-temporal.duration.prototype.round) says and what the
`ZonedDateTime` arm of the same method always did.

```js
const chinese = Temporal.PlainDate.from('1990-01-01').withCalendar('chinese');

new Temporal.Duration(0, 0, 0, 10000).round({ largestUnit: 'year', relativeTo: chinese }).toString();
// 5.0: "P27Y4M18D" — the ISO answer, which is also what round said for every other calendar
// 5.x: "P27Y4M19D" — what chinese.until(chinese.add({ days: 10000 }), { largestUnit: 'year' }) says

// thirteen months is a whole year in a lunisolar leap year, and the Chinese year 2023 is one
const leapYear = Temporal.PlainDate.from('2023-01-22').withCalendar('chinese'); // monthsInYear === 13
new Temporal.Duration(0, 13).round({ largestUnit: 'year', relativeTo: leapYear }).toString();
// 5.0: "P1Y1M"   5.x: "P1Y"
```

Past the end of a calendar's range it also stopped answering where its neighbours refuse:
`new Temporal.Duration(0, 0, 0, 200000).round({ largestUnit: 'year', relativeTo: chinese })` was `P547Y7M`
while `total` and `chinese.add({ years: 547 })` both raised
`RangeError: Date is outside the range supported by the 'chinese' calendar`. All three now say the same
thing, because all three now ask the same calendar.

**What could break:** any rounding of a duration against a non-ISO `relativeTo`. `round` was the only member
of `Temporal` still reckoning in ISO with another calendar's name attached — `until`, `since`, `add`,
`subtract` and `total` all already reckoned in the calendar — so a value that changes here was disagreeing
with all of them. An ISO `relativeTo` is unaffected, and so is a duration rounded without one: nothing
outside the calendar path moves.

### 4.50 A date past a lunisolar calendar's table is still reckoned in that calendar ([#3451](https://github.com/sebastienros/jint/issues/3451))

`ChineseLunisolarCalendar` spans ISO 1901-02-19 to 2101-01-28 and `KoreanLunisolarCalendar` 918-02-19 to
2051-02-10, while `Temporal.PlainDate` spans a quarter of a million years each way. Outside those two
tables the field accessors answered with the ISO year, `M{isoMonth}`, the ISO days-in-month and twelve
months a year — Gregorian fields wearing a lunisolar label, and nothing downstream could tell them from
real ones.

```js
const d = Temporal.PlainDate.from('1800-01-01').withCalendar('chinese');
d.year;         // 5.0: 1800    5.x: 1799
d.monthCode;    // 5.0: "M01"   5.x: "M12"
d.day;          // 5.0: 1       5.x: 7
d.daysInMonth;  // 5.0: 31      5.x: 30
d.daysInYear;   // 5.0: 365     5.x: 354
```

Refusing instead was not open to the engine.
[`NonISOCalendarISOToDate`](https://tc39.es/proposal-temporal/#sec-temporal-nonisocalendarisotodate) is
declared as returning *a Calendar Date Record* — not "either a normal completion … or a throw completion",
the phrasing its neighbour [`NonISODateAdd`](https://tc39.es/proposal-temporal/#sec-temporal-nonisodateadd)
carries and which is what lets the *arithmetic* refuse — and `get PlainDate.prototype.monthCode` reads it
without `?`. So the accessors have to answer, and `withCalendar` has no range to validate against either.

What answers now is the reckoning both calendars are defined by: months begin on the day of an
astronomical new moon in the calendar's own time zone, the eleventh month is the one containing the winter
solstice, and a year needing a thirteenth month takes it at the first month of its *sui* carrying no major
solar term. It landed as a fallback rather than a replacement — inside a table that table still answered,
byte for byte — and it reproduces both tables exactly across every year over which they tabulate this
calendar rather than an older one: `chinese` from 1929, `dangi` from 1912, to the end of each. It is the
replacement now, for the reason
[4.71](#4-71-chinese-and-dangi-read-the-same-on-every-target-framework-3484) gives.

**What could break:** anything reading `year`, `month`, `monthCode`, `day`, `dayOfYear`, `daysInMonth`,
`daysInYear`, `monthsInYear` or `inLeapYear` off a `chinese` or `dangi` date outside those tables, and
`from`, `with`, `equals`, `toPlainYearMonth`, `toPlainMonthDay` and `Intl` formatting, which all read the
same conversion. Every one of those values changes, because every one of them was the ISO value. Nine
other non-ISO calendars are untouched: each already had a reckoning of its own to fall back on past the end
of its BCL calendar, which is why only these two ever gave an ISO answer.

Two consequences worth naming:

- **A date the Korean table names but will not measure** is now reckoned too. `KoreanLunisolarCalendar`
  reports month 13 for 1189-01-09 and reports the year holding it as having no leap month, so
  `GetDaysInMonth` refuses the month `GetMonth` just named; the date used to come back as ISO fields for
  that reason rather than for being out of range.
- **Arithmetic past a table's end refused when this landed**, unchanged from
  [4.44](#4-44-calendar-arithmetic-is-answered-by-whoever-answers-for-the-calendar-3403) and
  [#3452](https://github.com/sebastienros/jint/pull/3452): `add`, `subtract`, `until` and `since` were
  written against the BCL calendar directly, and a result it could not represent was a `RangeError` —
  the same split `hebrew` and `persian` had always had, fields reckoned and arithmetic refused. That
  split is what [4.70](#4-70-a-date-a-calendar-reports-fields-for-is-a-date-it-reckons-arithmetic-in-3483)
  closes; the note stays because it is the reason the **provider** path changed here too. §4.44 said a
  provider claiming `chinese` walks the two conversions and so answers `1849-11-13` where a default
  engine raised `RangeError`, because those conversions fell back to ISO-like fields. They no longer do,
  so that walk is the Chinese calendar rather than an ISO one wearing its name.

Far past either table the series the reckoning is built on lose accuracy — beyond roughly ±70,000 years a
month can come back at 28 or 31 days — which is what implementation-defined permits and what every engine
computing these calendars does. Every search is bounded, so it degrades rather than failing to return.

### 4.54 Parsing a `Temporal` or `Intl` string cannot fail because the machine was busy ([#3485](https://github.com/sebastienros/jint/issues/3485))

The internal patterns that parse ISO 8601 strings for `Temporal` and validate BCP 47 tags for `Intl` each
carried a 100 ms `Regex.MatchTimeout`. That is a **wall-clock** deadline sampled while matching, so it
cannot tell a pattern that is backtracking apart from a thread that lost the CPU — and a descheduled
thread trips it having burned almost no CPU at all. A single match of the valid, 8-character string
`10:30:00` was measured taking 440 ms of wall clock on an ordinary loaded machine, 4.4x over that budget.

The failure that produced was not a JavaScript error. `RegexMatchTimeoutException` is one of the
exceptions Jint propagates to the host rather than converting, so it escaped `Engine.Evaluate` as a CLR
exception, straight through the script's own `try`/`catch`:

```csharp
// 4.16.x, on a loaded machine: throws RegexMatchTimeoutException out of Evaluate, uncatchable by
//                              the script, with a message blaming "very large inputs or excessive
//                              backtracking" for a 19-character valid string
// 5.x:     returns "2024-01-15"
engine.Evaluate("try { Temporal.PlainDate.from('2024-01-15T10:30:00').toString() } catch (e) { 'caught' }");
```

The patterns are fixed and internal — only the input is script-supplied, never the pattern — and their
cost is now bounded by construction instead: the fixed-width ones reject anything longer than the longest
string they could match without matching at all, and the annotation list is walked rather than scanned
with a pattern that was quadratic on input holding no `]`.

**What could break:** nothing an embedder configured. `Options.Constraints.RegexTimeout` never reached
these patterns and still does not — it bounds script-supplied regular expressions, which is unchanged
(see [§4.42](#4-42-a-regex-built-at-run-time-is-bounded-by-the-configured-regextimeout-3431)). A host that
caught `RegexMatchTimeoutException` around `Engine.Evaluate` to absorb this can drop that handler; a host
that treated it as a signal the script was hostile was reading a scheduling artefact.
### 4.55 An index a wrapped collection does not have does not exist, in every lane ([#3423](https://github.com/sebastienros/jint/issues/3423))

On every array-like CLR wrapper, `[[HasProperty]]` and `[[GetOwnProperty]]` gave different answers for an
index outside the collection:

```js
// 4.16.x, for engine.SetValue("x", new List<int> { 1, 2, 3 })
3 in x                          // false
x[3]                            // undefined
x.hasOwnProperty(3)             // true
x.hasOwnProperty("3")           // true
x.hasOwnProperty(-1)            // true
x.propertyIsEnumerable("3")     // true
Object.getOwnPropertyDescriptor(x, 3)   // a descriptor
Object.getOwnPropertyNames(x)   // ["0","1","2"]
```

That is not a divergence between two lanes an implementation may choose.
[OrdinaryHasProperty](https://tc39.es/ecma262/#sec-ordinaryhasproperty) is defined in terms of
`[[GetOwnProperty]]`, so `3 in x` being `false` while `x.hasOwnProperty(3)` is `true` on the same object is a
contradiction. The cause: the view owned `Get`, `Set`, `HasProperty`, `Delete` and both key enumerations, and
left `[[GetOwnProperty]]` to `ObjectWrapper`, which resolves the reflected indexer and reports a descriptor
for **any** parseable index — including a negative or non-canonical one.

In 5.x the descriptor lane reads the same index range as the rest, so all four of `in`, `hasOwnProperty`, the
indexed read and `Object.getOwnPropertyNames` agree, and `hasOwnProperty`, `propertyIsEnumerable` and
`Object.getOwnPropertyDescriptor` answer `false`/`undefined` for `3`, `10`, `-1`, `"08"` and `"+3"` alike.
Positions the view **does** have are unchanged, in both spellings.

Two consequences worth naming:

- **A cached descriptor is no longer the answer after the collection shrinks.** Asking about an index stored
  the reflected indexer's descriptor on the wrapper, so `x.hasOwnProperty(2)` went on being `true` after
  `x.length = 1`. The range is read first, so it cannot be.
- **`Object.defineProperty(x, 5, …)` for a position the view does not have is refused** rather than storing a
  descriptor the other lanes then deny. That is the answer script already got — the reflected indexer's
  descriptor was non-configurable, so the redefinition was rejected — now given by the view itself.
  `Reflect.defineProperty` returns `false`, `Object.defineProperty` raises a `TypeError`.

**What could break:** a host or script relying on `hasOwnProperty` / `propertyIsEnumerable` /
`Object.getOwnPropertyDescriptor` reporting an out-of-range index as present. Nothing changes for in-range
indices, for named CLR members, or for a dictionary-shaped target such as Newtonsoft's `JObject`, whose
index-shaped string keys are dictionary keys and still answer from its own key set.
### 4.56 An index outside a wrapped collection is refused, not handed to the collection ([#3422](https://github.com/sebastienros/jint/issues/3422))

[§4.40](#4-40-an-index-on-a-host-collection-is-one-property-however-it-is-spelled-3384) gave the array-like
*view* ownership of every index-shaped key. A host collection that has a `Count` and an indexer of its own,
but none of the three interfaces that produce such a view, does not get one — and every index-shaped key on it
resolved the reflected indexer, which takes whatever index it parsed out of the key straight to the
collection:

```csharp
sealed class Window : IReadOnlyCollection<int>
{
    public int this[int index] { get => _items[index]; set => _items[index] = value; }
    public int Count => _items.Count;
    // ...
}
```

```js
// 4.16.x, three elements, options.Interop.AllowWrite = true
x[3]                    // ArgumentOutOfRangeException out of Evaluate — a read
x["3"] = 9              // ArgumentOutOfRangeException
x[-1] = 9               // ArgumentOutOfRangeException
Reflect.set(x, 3, 9)    // ArgumentOutOfRangeException
3 in x                  // true, for a position that cannot be read at all
```

None of those is a `JavaScriptException`, so neither a script `try`/`catch` nor a host
`catch (JavaScriptException)` could see them. In 5.x the wrapper answers such a key itself:

```js
// 5.x
x[3]                    // undefined
x["3"] = 9              // sloppy: silently ignored;  strict: TypeError
x[-1] = 9               // same
3 in x                  // false
x.hasOwnProperty(3)     // false
delete x[3]             // true — there was nothing to delete
```

The refusal is conditioned on **two** facts, because the same lane serves shapes where an out-of-range key is
the point:

- the target is **bounded** — it has a `Count` and is not a dictionary. `d[99] = "x"` on a
  `Dictionary<int, string>` is a legitimate add and is unchanged, in both spellings;
- the member being resolved is an **integer-keyed** indexer. A string-keyed indexer on a collection — a
  `NameValueCollection` asked for `x["3"]` — still answers for its own key, whatever the count is.

Positions the collection does have are unchanged, and so is every named CLR member.

**What could break:** a `catch (ArgumentOutOfRangeException)` around `Evaluate` written to absorb an
out-of-range index on such a target no longer fires — the read is `undefined` and the write is refused. Code
reading `n in x` or `x.hasOwnProperty(n)` as "the indexer would accept `n`" gets `false` for out-of-range `n`
instead of `true`.

### 4.57 A collection exposed as `IList<T>` or `IReadOnlyList<T>` gets the wrapper that contract names ([#3421](https://github.com/sebastienros/jint/issues/3421))

The type a host object is *exposed* under decides which wrapper the engine builds, and the wrapper decides
what script may do with it — whether elements are writable, whether the collection can grow, and which lane
`Array.prototype` takes. That exposure is public API (`ObjectWrapper.Create(engine, target, type)`), it is
what a `WrapObjectDelegate` supplies, and it is what the member lane passes for a property whose **declared**
type is a collection interface.

The resolution scanned the exposed type's `GetInterfaces()` for `IList<>` and `IReadOnlyList<>` and nowhere
else. An interface is not among its own — `typeof(IList<int>).GetInterfaces()` yields `ICollection<int>`,
`IEnumerable<int>` and `IEnumerable` — so exposing a collection *as* one of the two contracts the code is
written to recognize found nothing, and the engine fell back to a wrapper the exposure had not named:

| exposure | 4.16.x | 5.x |
| --- | --- | --- |
| a host `IList<T>` (not a non-generic `IList`) as `IList<T>` | plain `ObjectWrapper` — no `Array.prototype`, member names for keys, a read-only `length` | the typed writable, growable view |
| a `List<T>` as `IList<T>` | untyped `ListWrapper` (element type `object`) | the typed view, with `T`-typed element writes |
| a `List<T>` or `T[]` as `IReadOnlyList<T>` | `ListWrapper`, taking its writability from the target | the typed read-only view |
| a host `IReadOnlyList<T>` (not an `IList`) as `IReadOnlyList<T>` | plain `ObjectWrapper` | the typed read-only view |

What that changes for the first row, which is the one an embedder is most likely to have:

```js
// engine.SetValue("host", ObjectWrapper.Create(engine, items, typeof(IList<int>)))
Object.keys(host)                     // 4.16.x: ["IndexOf","Insert","RemoveAt"]   5.x: ["0","1","2"]
host[3] = 9                           // 4.16.x: ArgumentOutOfRangeException        5.x: grows to 1,2,3,9
Array.prototype.push.call(host, 4)    // 4.16.x: TypeError (§4.37)                  5.x: 4
Array.prototype.pop.call(host)        // 4.16.x: TypeError                          5.x: removes the last element
```

Reads are unchanged in every row: `host.length`, `host[1]`, the `Array.prototype` generics, `Array.from`,
spread and `JSON.stringify` all answered correctly before, through the plain wrapper's reflection lane.

**What could break.** An exposure under `IList<T>` becomes writable and growable — the contract says so, but a
host that was relying on the accidental refusal should expose the collection as `IReadOnlyList<T>` instead,
which now produces a view that refuses every mutation as a catchable JavaScript error. An exposure under
`IReadOnlyList<T>` gains `Array.prototype`, index-keyed enumeration and a `length` where the fallback wrapper
had given it the target's members. A contract with no index in it — `ICollection<T>`, `IEnumerable<T>` — names
no view and is unchanged. A type the target does **not** implement is not cast to: that exposure keeps the
plain wrapper it has always had rather than raising `InvalidCastException`.

[§4.37](#4-37-a-host-collection-exposed-as-ilist-t-refuses-a-growing-generic-with-a-typeerror-3394) is narrowed
by this: the `ArrayOperations.IndexWrappedOperations` lane it describes is no longer reachable under a JIT,
because the exposure that reached it now gets a typed wrapper. The refusal it added is still what a runtime
with no code for the typed factory's instantiation gives — Native AOT over a value-type element — and
`Jint.AotExample` is what pins it there.

`Engine.DrainEventLoopUntil` — what `UnwrapIfPromise` blocks in, and what a synchronous `Modules.Import`
waits in — used to arm its deadline from `DateTime.UtcNow`. It now arms it from a monotonic timestamp, read
through `Options.Constraints.TimeProvider` on `net8.0` and later and from `Stopwatch` everywhere else. Three
consequences, none of which changes a signature:

- **A system-clock step no longer moves a promise budget.** An NTP correction forwards used to cut a
  `PromiseTimeout` short and one backwards used to stretch it; neither does now. This is the rule the pump's
  own ceiling has always followed (`Engine.Pump.ElapsedSince`), and the drain was the one wait that did not.
- **`Options.Constraints.TimeProvider` now governs `Options.Constraints.PromiseTimeout` as well as
  `LimitExecutionTime`.** A host that supplied a clock to make its execution-timeout tests exact will find
  the promise budget measured against the same clock — so a *frozen* clock now keeps a blocking unwrap
  pending until the host advances it, where before it timed out on real time. If that is not wanted, leave
  `TimeProvider` at `TimeProvider.System` (the default) and register `OperationDeadlineConstraint` with its
  own clock instead; it takes one through its own constructor. The web-API timers are unaffected — they keep
  their own clock in `Options.WebApi.Timers.TimeProvider`, because they are a WHATWG feature rather than an
  execution budget.
- **A `TimeProvider` reporting a non-positive `TimestampFrequency` is rejected when the engine is built**,
  rather than only when `LimitExecutionTime` happens to be registered. It was always rejected by
  `ConstraintClock.Resolve` with a named `ArgumentException`; that clock is now resolved for every engine, so
  the diagnostic arrives where the clock was supplied instead of at whichever budget first tried to use it.

### 4.58 A worker's time budgets are measured on the worker's own clock ([#3481](https://github.com/sebastienros/jint/issues/3481))

`Options.Constraints.TimeProvider` governs two budgets — `LimitExecutionTime`'s constraint and
`PromiseTimeout`'s blocking drain ([§4.48](#4-48-the-blocking-promise-drain-is-bounded-on-the-engine-s-clock-not-on-the-wall-clock-3406)).
A worker inherited the second of those as a *value* and measured it on the system clock, while the first
arrived as a replayed constraint factory that had closed over the **parent's** options and so read the
parent's clock. One worker engine, two budgets, two clocks.

Two changes, and they are one decision:

* **A worker does not inherit the clock.** `Options.Constraints.TimeProvider` is now named in the
  classification list `WorkerRequest.CreateDefaultOptions` is built on, as something that deliberately stays
  behind. A worker starts on `TimeProvider.System` — which is what it already did — and that is now a
  decision on the record rather than a gap. Nothing script-visible reads this clock (`Date`, `Temporal.Now`
  and `Intl` read `Options.TimeSystem`; `performance.now()` and the web-API timers read
  `Options.WebApi.Timers.TimeProvider`), so inheriting it would not have hidden or revealed anything from
  script; what it would have decided is whether the budgets the worker *does* inherit can still fire, and a
  clock a parent had stopped would have left them unable to.
* **The execution timeout follows the engine, not the options it was configured on.** The constraint
  `LimitExecutionTime` registers now takes its clock from the engine being built. For an engine a host
  constructs directly this is the same object and nothing changes at all. It differs only where a constraint
  factory is replayed onto another `Options` instance, which is exactly and only what a worker is.

**What to do.** If you supply a `TimeProvider` and spawn workers, and you want the worker on your clock too,
assign it in your `WorkerProvider` to the options the request hands you:

```csharp
var options = request.CreateDefaultOptions();
options.Constraints.TimeProvider = myClock;   // opt in, per worker
var worker = new Engine(options);
```

Before this change that half happened by accident for `LimitExecutionTime` and never for `PromiseTimeout`.
If you do not supply a `TimeProvider` at all, nothing here is observable.

### 4.59 `Intl.NumberFormat` walks one pattern for both lanes, non-finite values included ([#3465](https://github.com/sebastienros/jint/issues/3465))

[PartitionNumberPattern](https://tc39.es/ecma402/#sec-partitionnumberpattern)'s NaN and infinity branches
choose the number's own text and nothing else, so the pattern
[GetNumberFormatPattern](https://tc39.es/ecma402/#sec-getnumberformatpattern) selects is still selected and
still walked. Neither lane did that: the parts lane returned the number alone, and the string lane handed a
non-finite value to .NET's saturating `double`-to-`long` conversion.

```js
const usd = new Intl.NumberFormat('en', { style: 'currency', currency: 'USD' });
// 5.0
usd.format(NaN);       // "$0.00"
usd.format(Infinity);  // "$9,223,372,036,854,775,807.9223372036854775807"  (and a different number on net472)
usd.formatToParts(NaN);                                            // [nan]
new Intl.NumberFormat('en', { style: 'percent' }).format(NaN);     // "NaN"
new Intl.NumberFormat('de-DE', { style: 'currency', currency: 'EUR' }).format(NaN);  // "0,00 €"

// 5.x
usd.format(NaN);       // "$NaN"
usd.format(Infinity);  // "$∞"
usd.formatToParts(NaN);                                            // [currency "$"][nan "NaN"]
new Intl.NumberFormat('en', { style: 'percent' }).format(NaN);     // "NaN%"
new Intl.NumberFormat('de-DE', { style: 'currency', currency: 'EUR' }).format(NaN);  // "NaN €"
```

Three narrower disagreements between the same two lanes go with it.

A CLDR unit pattern can put text on both sides of the number, and the parts lane reported only the trailing
side — so `formatToParts` described a string `format` never wrote. The leading side is a `unit` part of its
own, and the sign stands after it:

```js
const nf = new Intl.NumberFormat('ja-JP', { style: 'unit', unit: 'kilometer-per-hour', unitDisplay: 'long' });
nf.format(1);         // "時速 1 キロメートル", unchanged
nf.formatToParts(1);
// 5.0: [integer "1"][literal " "][unit "キロメートル"]
// 5.x: [unit "時速"][literal " "][integer "1"][literal " "][unit "キロメートル"]
```

`notation: "scientific"` and `"engineering"` of exactly zero fell back to plain decimal formatting, where
[PartitionNotationSubPattern](https://tc39.es/ecma402/#sec-partitionnotationsubpattern) writes `"0"` for an
exponent of zero like any other: `new Intl.NumberFormat('en', { notation: 'scientific' }).format(0)` was
`"0"` and is `"0E0"`, which is what its own parts lane already said. A non-finite value takes no notation
sub-pattern at all, so `format(Infinity)` stays `"∞"` under either notation.

And the currency string lane interpolated a literal `"-"` and `"+"` where the parts lane read
`NumberFormatInfo.NegativeSign` / `PositiveSign`. ECMA-402 calls it "the ILND String representing the minus
sign", so it is the locale's own datum:
`new Intl.NumberFormat('ar-EG', { style: 'currency', currency: 'EGP' }).format(-5)` gains the U+061C ARABIC
LETTER MARK its parts lane always reported. Negative zero under a notation gains its sign for the same
reason — `format(-0)` is `"-0E0"`, not `"0E0"`.

**What could break:** any output that read a non-finite value through a `style`, a `formatToParts` walk over
a locale whose unit pattern has a prefix (`ja-JP`, `ko-KR`, `zh-TW` long units), scientific or engineering
notation of zero, and a currency's sign in a locale whose sign is not ASCII. A string that was already the
concatenation of its own parts does not move: this is the two lanes being brought onto one walk, and it is
that walk that decides.

### 4.60 `Intl.DateTimeFormat` formats in the calendar it reports ([#3467](https://github.com/sebastienros/jint/issues/3467))

[FormatDateTimePattern](https://tc39.es/ecma402/#sec-formatdatetimepattern) step 13 reads a pattern's field
values out of `dateTimeFormat.[[Calendar]]` — the resolved calendar, and the one `resolvedOptions().calendar`
reports — so the two cannot come apart. They did wherever a locale's own .NET `CultureInfo` carried a
non-Gregorian `Calendar` of its own: Jint applied the resolved calendar and .NET then applied the culture's on
top, so `ar-SA` asked for `gregory` answered `"gregory"` and wrote a Hijri date. The parts lane, which reads
the `DateTime` fields directly, applied only one of the two — which is why it disagreed with `format()` field
by field rather than agreeing on the wrong answer.

A formatter's `DateTimeFormatInfo` is now pinned to the culture's own Gregorian calendar, leaving the resolved
calendar the only one anything converts to.

```js
const d = new Date(Date.UTC(2026, 7, 27)); // 27 August 2026 = 14 Rabi' I 1448

// 5.0
new Intl.DateTimeFormat('ar-SA', { calendar: 'gregory' }).format(d);        // "14/3/1448" - the Hijri date
new Intl.DateTimeFormat('ar-SA', { calendar: 'gregory' }).formatToParts(d); // ...spells "14/3/2026"
new Intl.DateTimeFormat('th-TH', { calendar: 'gregory' }).format(d);        // "27/8/2569" - the Buddhist year
new Intl.DateTimeFormat('fa-IR', { calendar: 'gregory' }).format(d);        // "1405/6/5"  - the Persian date

// 5.x - each of the six writes the Gregorian date its resolvedOptions() names
new Intl.DateTimeFormat('ar-SA', { calendar: 'gregory' }).format(d);        // "27/8/2026"
new Intl.DateTimeFormat('th-TH', { calendar: 'gregory' }).format(d);        // "27/8/2026"
new Intl.DateTimeFormat('fa-IR', { calendar: 'gregory' }).format(d);        // "2026/8/27"
```

`-u-ca-gregory` is the same case and moves with it. The locale defaults are unchanged in both what they
resolve to and what they write — `ar-SA` still reports `islamic-umalqura` and still prints `14/3/1448`,
`th-TH` still prints `2569` and `fa-IR` still prints `1405` — but the conversion behind them is now Jint's
own, the one that already served `new Intl.DateTimeFormat('en-US', { calendar: 'islamic-umalqura' })`.

**What could break:** a formatter whose locale is one of the fifteen .NET cultures with a non-Gregorian
default calendar — `ar-SA`, `th`/`th-TH`, and the Persian-calendar group `fa`, `fa-AF`, `fa-IR`, `ps`,
`ps-AF`, `ckb-IR`, `lrc`, `lrc-IR`, `mzn`, `mzn-IR`, `uz-Arab`, `uz-Arab-AF` — *and* which asks for a
different calendar than the locale's own. Those formatters wrote a date in the wrong calendar and now write it
in the requested one. Every other locale is untouched, its culture having carried a Gregorian calendar all
along.

### 4.61 `Intl.DateTimeFormat` writes the numbering system's digits, and leaves the pattern's punctuation alone ([#3468](https://github.com/sebastienros/jint/issues/3468))

[FormatDateTimePattern](https://tc39.es/ecma402/#sec-formatdatetimepattern) splits the pattern with
`PartitionPattern` and copies every `literal` through untouched; `[[NumberingSystem]]` reaches a *field's*
value only, through the `FormatNumeric` calls in the `"numeric"` and `"2-digit"` branches. Those values are
integers, so no date field carries a decimal separator to rewrite. Both lanes rewrote the whole assembled
string instead — `format` the result, `formatToParts` every part including the literals — so a locale whose
date pattern separates its fields with a full stop came out with the numbering system's decimal separator in
place of its own punctuation:

```js
const f = new Intl.DateTimeFormat('de-DE', { numberingSystem: 'arab', dateStyle: 'short', timeZone: 'UTC' });

// 4.16.x / earlier 5.0
f.format(new Date(Date.UTC(2026, 7, 27)));  // "٢٧٫٠٨٫٢٠٢٦"  - U+066B ARABIC DECIMAL SEPARATOR for de-DE's full stops

// 5.x
f.format(new Date(Date.UTC(2026, 7, 27)));  // "٢٧.٠٨.٢٠٢٦"
```

This is [4.46](#4-46-intl-writes-the-numbering-system-s-digits-in-the-parts-lane-and-only-in-the-number-3455-3456) one
constructor over: the same "a literal is pattern text and only a number is a number" split, applied to
`Intl.DateTimeFormat`'s two lanes rather than `Intl.NumberFormat`'s.

The one separator this formatter writes *itself* is unchanged. `fractionalSecondDigits` is a component
option, so no CLDR pattern supplies the character between the second and its fraction — the component lane
assembles the pattern around it, and both lanes write the numbering system's decimal separator there, as the
parts lane always did:

```js
new Intl.DateTimeFormat('en-US', { numberingSystem: 'arab', minute: '2-digit', second: '2-digit',
                                   fractionalSecondDigits: 3, timeZone: 'UTC' })
  .format(new Date(Date.UTC(2026, 7, 27, 1, 2, 3, 456)));  // "٠٢:٠٣٫٤٥٦" - unchanged
```

**What could break:** nothing on a default engine. Every formatter that resolves `latn` writes exactly what
it wrote before, and `latn` is what an unconfigured engine resolves for every locale. Output moves only for a
formatter that asked for another numbering system, or for an embedder whose `ICldrProvider` gives a locale a
non-Latin default — and it moves towards the locale's own punctuation.

### 4.62 A `dateStyle` writes the locale's own date shape, and `formatToParts` splits that same pattern ([#3469](https://github.com/sebastienros/jint/issues/3469))

[FormatDateTime](https://tc39.es/ecma402/#sec-formatdatetime) is the concatenation of the very list
[FormatDateTimeToParts](https://tc39.es/ecma402/#sec-formatdatetimetoparts) walks, so `format` and
`formatToParts` are two views of one partition. The styled lane had two: `format` rendered the pattern
[DateTimeStyleFormat](https://tc39.es/ecma402/#sec-date-time-style-format) takes from the locale's own data,
while `formatToParts` rebuilt the date from a hard-coded American field order with hard-coded literals. Both
lanes now split the locale's pattern, and `format` is the concatenation of the parts.

```js
const d = new Date(Date.UTC(2026, 7, 27));
const de = new Intl.DateTimeFormat('de-DE', { timeZone: 'UTC', dateStyle: 'short' });

de.format(d);                                          // "27.08.2026" — unchanged
de.formatToParts(d).map(p => p.value).join('');
// 5.0: "8/27/26"    5.x: "27.08.2026"

new Intl.DateTimeFormat('ja-JP', { timeZone: 'UTC', dateStyle: 'full' }).formatToParts(d)
    .map(p => p.type + '=' + p.value);
// 5.0: weekday=木曜日, literal=", ", month=8月, literal=" ", day=27, literal=", ", year=2026
// 5.x: year=2026, literal=年, month=8, literal=月, day=27, literal=日, weekday=木曜日
```

Two consequences fall out of there being one pattern:

- **`dateStyle: 'medium'` is the abbreviated form it always claimed to be.** `format` wrote the long month
  name — `en-US` "August 27, 2026" — while `formatToParts` wrote the short one. Both now write CLDR's `MMM`:
  `"Aug 27, 2026"`.
- **A non-ISO calendar's styled output is the calendar's date.** `format` already delegated to the parts lane
  for any calendar that is not `iso8601` or `gregory`, so it was inheriting that lane's blindness to the
  calendar: `new Temporal.PlainDate(2024, 3, 26, 'islamic-tbla').toLocaleString('en-u-ca-islamic-tbla',
  { dateStyle: 'long' })` was `"March 26, 2024"` and is now `"9 17, 1445"`. Month *names* for a calendar .NET
  is not counting the date in still need an `Options.Intl.CldrProvider` that answers `GetMonthNames` for that
  calendar; without one the month is written as a number.

**What could break:** any test pinning the exact string a `dateStyle` produces outside `en-US`, and any test
pinning `formatToParts` output for a styled formatter. `timeStyle` is untouched, and a formatter built from
component options (`year`/`month`/`day`/…) is untouched. There is no option that restores the old shape:
the two lanes disagreeing was the defect.

### 4.63 A collapsed number range is collapsed in both lanes ([#3466](https://github.com/sebastienros/jint/issues/3466))

[FormatNumericRange](https://tc39.es/ecma402/#sec-formatnumericrange) is the concatenation of exactly the
parts [FormatNumericRangeToParts](https://tc39.es/ecma402/#sec-formatnumericrangetoparts) returns — both of
them [PartitionNumberRangePattern](https://tc39.es/ecma402/#sec-partitionnumberrangepattern), whose last step
is [CollapseNumberRange](https://tc39.es/ecma402/#sec-collapsenumberrange). The collapse being
implementation-defined does not let the two lanes disagree about it: it happens *inside* the partition both
of them read.

Jint implemented it outside, by rewriting `formatRange`'s two already-formatted endpoints. The parts lane had
no way to say that an endpoint's own parts had been elided, so it wrote both ends in full:

```js
const nf = new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD' });
// 4.16.x / earlier 5.0
nf.formatRange(-5, -1);                                      // "-$5.00–1.00"
nf.formatRangeToParts(-5, -1).map(p => p.value).join('');    // "-$5.00 – -$1.00"

const de = new Intl.NumberFormat('de-DE', { style: 'currency', currency: 'USD' });
de.formatRange(1, 5);                                        // "1,00 – 5,00 $"
de.formatRangeToParts(1, 5).map(p => p.value).join('');      // "1,00 $ – 5,00 $"

// 5.x — one partition, read two ways
nf.formatRangeToParts(-5, -1).map(p => p.value).join('');    // "-$5.00–1.00"
de.formatRangeToParts(1, 5).map(p => p.value).join('');      // "1,00–5,00 $"
```

What the two ends share is written once in both lanes. Which part of them that is, and what stands between them, is in
4.317. test262's `formatRange/en-US.js` and `formatRange/pt-PT.js` assert three shapes of it for the string alone, which is
what let the two drift.

**What could break:** a caller reading `formatRangeToParts` for a **currency** range whose two endpoints
share affixes now gets the elided list rather than two full endpoints, and the shared `literal` separator is
whichever one `formatRange` writes for that range rather than always the spaced form. Every non-currency
range is unchanged, and so is every `formatRange` string. A part that survives still names its
`source` — `"startRange"`, `"endRange"` or `"shared"` — so code that groups by `source` keeps working; code
that assumed the end always repeats the start's currency does not.

### 4.67 A prepared script's regexes run under the executing engine's `RegexTimeout` ([#3442](https://github.com/sebastienros/jint/issues/3442))

`Engine.PrepareScript` / `Engine.PrepareModule` run where there is no engine, so a preparation that set no
`RegexTimeout` of its own baked in Jint's own ten-second default and carried it into every engine that ran
the result. A host that tightened `Options.Constraints.RegexTimeout` for security and then adopted
preparation — the path this repository recommends for production — silently ran at ten seconds, and nothing
said so: `ValidateSecurityConfiguration` reads `Options`, which by then says 400 ms.

```csharp
var prepared = Engine.PrepareScript("'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa!'.match(/^(a+)+$/)");
var engine = new Engine(options => options.Constraints.RegexTimeout = TimeSpan.FromMilliseconds(400));

// 4.16.x / earlier 5.0: RegexMatchTimeoutException after ~10 s, MatchTimeout == 00:00:10
// 5.x:                  RegexMatchTimeoutException after ~400 ms, MatchTimeout == 00:00:00.4
engine.Execute(prepared);
```

`RegexTimeout` is `TimeSpan?` on both parsing options types, so "the host chose ten seconds" and "nobody
chose anything" were always distinguishable — the preparation path just resolved the second case eagerly,
against a default rather than against a constraint it could not see. It now leaves the value unresolved and
each engine supplies its own at the point of use, which reaches the same two lanes
[4.42](#4-42-a-regex-built-at-run-time-is-bounded-by-the-configured-regextimeout-3431) unified: the literals
a prepared program declares and the patterns it builds while running.

An explicit `RegexTimeout` on the preparation's parsing options is unchanged and still outranks the engine:

```csharp
var pinned = Engine.PrepareScript(source, new ScriptPreparationOptions
{
    ParsingOptions = new ScriptParsingOptions { RegexTimeout = TimeSpan.FromSeconds(2) }
});

// 2 s on every engine, whatever its Constraints.RegexTimeout says.
```

One `Prepared<Script>` shared across engines with different budgets gives each engine its own, whichever of
them runs it first. The engines share the compiled pattern, but it holds no timeout: every match reads the
budget of the engine that runs it.

A module supplied by an `IModuleLoader` through `ModuleFactory.BuildSourceTextModule` was resolving its
timeout the same engine-less way and moves with it.

`ScriptPreparationOptions.ValidateSecurityConfiguration()` / `ModulePreparationOptions.ValidateSecurityConfiguration()`
change with the behaviour they report. A preparation that chose no `RegexTimeout` now produces no
`JINTSEC` regex diagnostic at all, where the default preparation options used to produce a
`RegexTimeoutOverrideLong` warning about the ten seconds they baked in; a chosen value is still judged
exactly as before. The engine's budget is judged where it lives, by `options.ValidateSecurityConfiguration()`.

**What could break:** a prepared program now moves to whatever the executing engine was configured with.
For the overwhelmingly common case that is no change at all — `Constraints.RegexTimeout` defaults to the same
ten seconds preparation used to bake in. A host that *tightened* the constraint gets the tighter budget it
asked for, which can raise `RegexMatchTimeoutException` where a prepared pattern used to complete; a host
that *raised* it above ten seconds gets the looser one. Either way the fix is the same as it was for
[4.42](#4-42-a-regex-built-at-run-time-is-bounded-by-the-configured-regextimeout-3431): set the value you want
on `Constraints.RegexTimeout`, or pin one on the preparation's parsing options, which still wins. A host
relying on the preparation report to warn about an unset `RegexTimeout` should validate the engine's
`Options` instead.
### 4.68 A currency's fraction digits are the two counts it was given, in both lanes ([#3493](https://github.com/sebastienros/jint/issues/3493))

[ToRawFixed](https://tc39.es/ecma402/#sec-torawfixed) rounds at `maximumFractionDigits` and then removes up
to `maximumFractionDigits - minimumFractionDigits` trailing zeros. A currency read neither number: the parts
lane rounded at two digits whatever was asked for and then truncated the integer, and the string lane padded
the fraction out to `maximumFractionDigits` and never trimmed it.

```js
const nf = new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD', maximumFractionDigits: 0 });
// 5.0 — the two lanes are a whole unit apart above .5
nf.format(2.9);                  // "$3"
nf.formatToParts(2.9);           // [currency "$"][integer "2"]  → "$2"

// 5.x
nf.formatToParts(2.9);           // [currency "$"][integer "3"]  → "$3"
```

A currency whose own default is zero digits reaches the same rounding without asking for anything, so this
moves `JPY`, `KRW` and the other zero-digit currencies too: `formatToParts(2.9)` under `JPY` was `¥2` and is
`¥3`.

The trim is the other half, and it moves the string lane:

```js
const one = new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD', minimumFractionDigits: 1 });
// 5.0
one.format(0.4);                 // "$0.40"   — padded to the maximum, which is still 2
one.formatToParts(0.4);          // "$0.4"    — its parts lane already trimmed
// 5.x
one.format(0.4);                 // "$0.4"

const none = new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD', minimumFractionDigits: 0 });
none.format(2);                  // 5.0: "$2.00"   5.x: "$2"
```

**What could break:** any currency output whose formatter names `minimumFractionDigits` or
`maximumFractionDigits`, and any `formatToParts` walk over a currency with zero fraction digits — asked for
or defaulted. A formatter that names neither is untouched, its two counts both being the currency's own.
`style: "percent"` pads the same way and is not fixed here; that half is
[#3498](https://github.com/sebastienros/jint/issues/3498), and the significant-digit options are
[#3499](https://github.com/sebastienros/jint/issues/3499).

### 4.69 `formatToParts` and `formatRangeToParts` read the value `format` reads ([#3494](https://github.com/sebastienros/jint/issues/3494))

[Intl.NumberFormat.prototype.formatToParts](https://tc39.es/ecma402/#sec-intl.numberformat.prototype.formattoparts)
and [formatRangeToParts](https://tc39.es/ecma402/#sec-intl.numberformat.prototype.formatrangetoparts) read
their arguments with [ToIntlMathematicalValue](https://tc39.es/ecma402/#sec-tointlmathematicalvalue), which
keeps a BigInt and a decimal string exactly — that is the whole reason it is not `ToNumber`. Jint's parts
lanes used `ToNumber`, so a BigInt did not convert at all and a long decimal string arrived as the nearest
`double`.

```js
const nf = new Intl.NumberFormat('en');

// 5.0
nf.formatToParts(1n);                  // TypeError: Cannot convert a BigInt value to a number
nf.formatToParts('987654321987654321').map(p => p.value).join('');
// "987,654,321,987,654,272"           — format() wrote …321

nf.formatRangeToParts('987654321987654321', '987654321987654322').map(p => p.value).join('');
// "~987,654,321,987,654,272"          — an approximatelySign for a range with two distinct ends,
//                                        where formatRange wrote "987,654,321,987,654,321–…322"

// 5.x — both lanes read the same value, so both write the same digits
nf.formatToParts(1n);                  // [{ type: "integer", value: "1" }]
nf.formatToParts('987654321987654321').map(p => p.value).join('');  // "987,654,321,987,654,321"
nf.formatRangeToParts('987654321987654321', '987654321987654322').map(p => p.value).join('');
// "987,654,321,987,654,321–987,654,321,987,654,322"
```

Whether a range collapses is decided inside
[PartitionNumberRangePattern](https://tc39.es/ecma402/#sec-partitionnumberrangepattern) by comparing the two
ends *formatted*, so reading them as doubles also decided that question differently in the two lanes. It is
now one decision over one pair of values.

`formatRange` is now literally the concatenation of what `formatRangeToParts` returns, which is what
[FormatNumericRange](https://tc39.es/ecma402/#sec-formatnumericrange) says it is. §4.63 stated the collapse
on the parts and left the string lane collapsing a second time on its own two formatted strings, for one
reason: the partition took a `double` and could not carry the range above. It takes the mathematical value
now, so the second implementation is gone and there is one place the collapse is decided. Nothing it writes
moves — the two were held in step by
`IntlNumberFormatPartsTests.RangePartsConcatenateToFormatRange`, which is now an identity.

`format`, `formatRange` and `BigInt.prototype.toLocaleString` write exactly what they wrote before, down to
the byte: the exact string lane is now the concatenation of the exact parts lane rather than a second
implementation of it, and the configurations it covers are unchanged — a formatter it had no exact lane for
(a fraction under `style: "currency"`, `"percent"` or `"unit"`, a notation's mantissa, significant digits
over a fraction) still takes the double, and now takes it in **both** lanes rather than one.

**What could break:** `formatToParts` and `formatRangeToParts` of a BigInt, of an integer string of 17 or
more digits, and of a decimal string carrying more than 16 significant digits. Each of those used to throw
or to write a rounded number, and now writes what its own `format` writes. Nothing that passed a Number
moves.

### 4.70 A date a calendar reports fields for is a date it reckons arithmetic in ([#3483](https://github.com/sebastienros/jint/issues/3483))

Four calendars are backed by a `System.Globalization.Calendar` that covers less than Temporal's range:
`hebrew` (ISO 1583-01-01 to 2239-09-29), `persian` (from 622), `chinese` (1901–2101) and `dangi`
(918–2051). Their field accessors have long answered past those bounds from a reckoning of the calendar's
own — algorithmic for `hebrew` and `persian`, astronomical for the other two since
[4.50](#4-50-a-date-past-a-lunisolar-calendar-s-table-is-still-reckoned-in-that-calendar-3451). Their
arithmetic did not: it read the backing calendar directly and turned its refusal into a `RangeError`.

```js
const d = Temporal.PlainDate.from('1500-06-15').withCalendar('hebrew');
d.year;               // 5260, in both
d.monthCode;          // "M10", in both
d.add({ days: 1 });   // answers in both -- days are added as ISO days
d.add({ months: 1 }); // 5.0: RangeError   5.x: 1500-07-14[u-ca=hebrew]

Temporal.PlainDate.from('1950-01-01').withCalendar('chinese').subtract({ years: 100 });
// 5.0: RangeError   5.x: 1849-12-26[u-ca=chinese]
```

The five things the walk asks the backing calendar — how many months a year holds, which of them is the
leap one, where a monthCode sits in a given year, how long a month is, and where a resolved
(year, month, day) lands in ISO — now come from the same conversions the accessors read, for exactly the
years the backing calendar declines. All eleven non-ISO calendars therefore measure and add across the
whole of Temporal's range.

**What could break:** code that treated the `RangeError` as the boundary of what the engine could reckon
— a `catch` that fell back to `iso8601`, or a range check written against
`ChineseLunisolarCalendar.MaxSupportedDateTime`. Those dates now produce a date. Nothing inside a backing
calendar's range moves: the tables still answer there, and `add`/`until` still agree with each other and
with `PlainDate.from({ calendar, year, monthCode, day })` everywhere.

**What still refuses.** Temporal's own range does end, and past it `RangeError` is still the answer:

```js
Temporal.PlainDate.from('2000-01-01').withCalendar('chinese').add({ years: 300000 }); // RangeError
```

That refusal is what [`NonISODateAdd`](https://tc39.es/proposal-temporal/#sec-temporal-nonisodateadd)
permits — it is declared as returning "either a normal completion containing an ISO Date Record or a throw
completion", which is what let [#3452](https://github.com/sebastienros/jint/pull/3452) make out-of-range
arithmetic a `RangeError` in the first place. The end of a *table* was never that boundary, though, and
the difference walk that [#3428](https://github.com/sebastienros/jint/issues/3428) hung in stays bounded:
the reckoning that now places these results is strictly monotone in (year, ordinal month), so every step
of the walk moves, and `CalendarDateUntil`'s no-progress guard stays as the structural guarantee against
one that saturates.

**What it costs.** A difference these calendars used to refuse is now walked, and walking is not free.
`until` with `largestUnit: 'month'` across 250 years of `chinese` takes about 190 ms; across 990 years,
about 1.9 s. Two things keep that from being far worse: the whole-year estimate the walk starts from is
now the average month length the calendar reports rather than the starting year's month count, which does
not drift over a millennium — starting from a thirteen-month lunisolar year and walking one used to
overshoot by some 625 months, every one of which the walk then stepped off one at a time — and the
astronomical reckoning keeps a process-wide cache of built years. Adding or subtracting months in bulk is
still linear in the years crossed for `chinese`, `dangi` and `hebrew`, so
`add({ months: 3000000 })` is seconds of work that no execution constraint interrupts; the six calendars
with no backing calendar have always been closed-form there and are unaffected.
### 4.71 `chinese` and `dangi` read the same on every target framework ([#3484](https://github.com/sebastienros/jint/issues/3484))

The `chinese` and `dangi` calendars were read from `System.Globalization.ChineseLunisolarCalendar` and
`KoreanLunisolarCalendar`, and **those are not the same table on every runtime**. So one script gave three
answers:

```js
Temporal.PlainDate.from('1500-06-15').withCalendar('dangi').day;
// 5.0:  net472 19   net8.0 9    net10.0 9
// 5.x:  9 everywhere

Temporal.PlainDate.from('2057-09-28').withCalendar('chinese').monthCode;
// 5.0:  net472 "M08"  net8.0 "M09"  net10.0 "M08"
// 5.x:  "M09" everywhere
```

Both calendars are now reckoned by the astronomical implementation
[4.50](#4-50-a-date-past-a-lunisolar-calendar-s-table-is-still-reckoned-in-that-calendar-3451) added for the
dates past the end of those tables, for **every** date rather than only for those. It is the same code on
every runtime, and it is at least as accurate as the tables it replaces: measured against the Hong Kong
Observatory's published conversion table over 1901–2100 (2,473 months), it names one month boundary
differently, where .NET 8's table names none, .NET 10's one and .NET Framework's three. ICU — which is
what every other JavaScript engine reckons these two calendars with — names fifteen, including the leap
month of 1917, 1922 and 1987.

**What could break:** any `chinese` or `dangi` value inside ISO 1901–2101 and 918–2051 respectively.
Concretely, and this is the whole list for `chinese` across 1901–2100:

| what moves | before | after |
| --- | --- | --- |
| 1906-04-24 | `M04` day 1 | `M04` day 2 |
| 2057-09-28 | `M08` day 30 on `net472`/`net10.0`, `M09` day 1 on `net8.0` | `M09` day 1 |
| 2089-09-04 | `M07` day 30 on `net472` | `M08` day 1 |
| 2097-08-07 | `M06` day 30 on `net472` | `M07` day 1 |

`dangi` from 1912 does not move at all on any runtime — the reckoning reproduces the modern Korean
calendar exactly, all 1,720 months of it from 1912 to 2051. Before 1912 it moves: on `net472` it moves a
great deal, because that runtime's `KoreanLunisolarCalendar` puts 8,225 of its 8,447 month starts before
1600 more than two days away from a new moon, a median of 7.2 days out. On .NET Core it moves for about
one month start in twenty after 1300 and more often before it, where that table records a calendar
computed by pre-modern methods that no modern reckoning reproduces — the same trade every other engine
makes, none of which carries such a table either.

`Intl.DateTimeFormat` with `-u-ca-chinese` or `-u-ca-dangi` moves with it, and gains one thing besides: a
date outside the retired tables used to be **clamped** to the table's own first or last date and formatted
as that, so 1800-01-01 printed as the Chinese new year of 1901. It now prints the date asked for, and
agrees with `Temporal` field for field.

**Performance.** Reading the six calendar fields off dates in one year, 100 times, is about twice as fast
as it was — a per-thread cache of built years serves more than the single entry it replaces. Reading them
off a hundred *different* years costs six to fourteen times more than the table lookup did, since each
fresh year is a dozen new moons and two solstice searches to build.

### 4.72 A `yield*` a loop comes back to delegates again ([#3505](https://github.com/sebastienros/jint/issues/3505))

Jint resumes a generator by replaying its body from the top and skipping the work the earlier passes already
did, and part of that bookkeeping was a memo of what each `yield` node had last returned. Nothing ever
invalidated an entry, so the *second* time a loop reached the same `yield` node it was answered from the
first iteration's value — without evaluating its operand at all. A `yield` whose operand is a `yield*`
therefore abandoned the new delegation before it started:

```js
function* countdown(n) {
    while (n > 0) {
        yield (yield* countdown(--n));
    }
    return 34;
}

// 4.16.x / earlier 5.0: never returns from the sixth next()
// 5.x:                  [34, 34, 34, 34, 34, 34, 34], as SpiderMonkey and V8 report
[...countdown(3)];
```

The hang is the same defect wearing its worst face: the un-evaluated operand here carries `--n`, so the loop
counter never moved. Where the decrement sits in its own statement the loop still ends, and the answer is
merely wrong — `countdown(3)` produced six `next()` results instead of eight, with no error and nothing to
notice.
Per
[14.4.14](https://tc39.es/ecma262/#sec-generator-function-definitions-runtime-semantics-evaluation),
each evaluation of `yield * AssignmentExpression` evaluates its operand, calls `GetIterator` on the result
and drives that iterator, so a node a loop returns to starts a delegation of its own every time.

**What could break:** nothing that was reading a correct value. A generator that hung now terminates, and one
that quietly dropped yields now emits them, so a host that had pinned the old count in a snapshot or an
assertion sees it change to the count every other engine reports. `staging/sm/generators/delegating-yield-9.js`
leaves the test262 exclusion list with this.

### 4.73 A `@@species` constructor is handed the length `ToLength` produced ([#3505](https://github.com/sebastienros/jint/issues/3505))

`Array.prototype.map` and `Array.prototype.slice` checked the source's length against the 2^32-1 array limit
themselves and raised `RangeError` before calling
[ArraySpeciesCreate](https://tc39.es/ecma262/#sec-arrayspeciescreate). Neither algorithm has that step: the
`RangeError` belongs to [ArrayCreate](https://tc39.es/ecma262/#sec-arraycreate), which ArraySpeciesCreate
reaches only when nothing answered for `@@species`. A host or a script that supplied one never saw its
constructor called, even though the length it was entitled to receive — `ToLength` clamps to 2^53-1 and never
truncates — is a perfectly ordinary argument for a constructor that is not `Array`.

```js
var proxy = new Proxy([], {
    get(target, property) {
        if (property === "length") return Infinity;
        function fake(length) { throw length; }
        fake[Symbol.species] = fake;
        return fake;
    }
});

// 4.16.x / earlier 5.0: RangeError: Invalid array length
// 5.x:                  9007199254740991, thrown by the species constructor
try { Array.prototype.map.call(proxy, () => {}); } catch (e) { e; }
```

`filter`, `splice`, `concat`, `flat` and `flatMap` create their result with a length of 0 and already behaved
this way, so the two that did not are the whole change. The five other array generics
`staging/sm/Array/to-length.js` exercises — `indexOf`, `every`, `fill` and the rest — were already correct;
that file leaves the test262 exclusion list with this.

**What could break:** a `RangeError` that used to arrive from `map` or `slice` now arrives from whatever the
`@@species` constructor does, which for the default case — no species, so ArrayCreate — is still a
`RangeError`, with the length appended to its message. Only a receiver that actually supplies a species
constructor changes shape, and there the old behaviour was refusing to call code the specification requires
be called.
### 4.77 A value read exactly wears the pattern a Number of that size wears, and a percent's digits are ToRawFixed's ([#3498](https://github.com/sebastienros/jint/issues/3498), [#3504](https://github.com/sebastienros/jint/issues/3504))

[PartitionNumberPattern](https://tc39.es/ecma402/#sec-partitionnumberpattern) computes the digits once, with
[FormatNumericToString](https://tc39.es/ecma402/#sec-formatnumberstring), and then walks the pattern
[GetNumberFormatPattern](https://tc39.es/ecma402/#sec-getnumberformatpattern) selects around them. Jint
computed both together, once per lane, and two lanes got it wrong in different ways.

**The exact lane wrote the wrong pattern.** A BigInt, an integer string of 17 or more digits and a long
decimal string take a lane that keeps every digit — and that lane wrote the currency symbol followed by the
number, with none of the locale's own pattern, its accounting form, `signDisplay` or `notation`:

```js
const usd = new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD' });
usd.format(-123);     // "-$123.00"
usd.format(-123n);    // 5.0: "$-123.00"    5.x: "-$123.00"

new Intl.NumberFormat('de-DE', { style: 'currency', currency: 'EUR' }).format(123n);
                      // 5.0: "€123,00"     5.x: "123,00 €"
new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD', currencySign: 'accounting' }).format(-123n);
                      // 5.0: "$-123.00"    5.x: "($123.00)"
new Intl.NumberFormat('en-US', { signDisplay: 'always' }).format(5n);
                      // 5.0: "5"           5.x: "+5"
new Intl.NumberFormat('en-US', { notation: 'scientific' }).format(12345n);
                      // 5.0: "12,345"      5.x: "1.235E4"
```

The exact lane now produces only the digits, and hands them to the same pattern walk a `double` goes
through. A notation is the one thing it cannot write exactly — the abbreviation and the exponent are chosen
from the value's magnitude — so a formatter that names one takes the `double` lane in both of its own lanes,
which is how `12345n` reaches `"1.235E4"`.

**A percent's digits were .NET's, not ToRawFixed's.** The percent string lane was `value.ToString("P")`,
which reads exactly one datum — `NumberFormatInfo.PercentDecimalDigits`, set from `maximumFractionDigits` —
and therefore wrote that many fraction digits always, never the trim
[ToRawFixed](https://tc39.es/ecma402/#sec-torawfixed) ends with, and none of `signDisplay`, `useGrouping` or
`minimumIntegerDigits` at all:

```js
new Intl.NumberFormat('en-US', { style: 'percent', maximumFractionDigits: 1 }).format(0.4);
                                                   // 5.0: "40.0%"    5.x: "40%"
new Intl.NumberFormat('en-US', { style: 'percent', minimumFractionDigits: 3, maximumFractionDigits: 4 }).format(2.9);
                                                   // 5.0: "290.0000%" 5.x: "290.000%"
new Intl.NumberFormat('en-US', { style: 'percent', signDisplay: 'always' }).format(0.4);
                                                   // 5.0: "40%"      5.x: "+40%"
new Intl.NumberFormat('en-US', { style: 'percent', useGrouping: false }).format(1234.567);
                                                   // 5.0: "123,457%" 5.x: "123457%"
new Intl.NumberFormat('en-US', { style: 'percent', minimumIntegerDigits: 3 }).format(0.04);
                                                   // 5.0: "4%"       5.x: "004%"
```

Two defects fall out of putting the digits in one place. A value from 2^63 up used to saturate, because the
parts lanes split it with a cast to `long` and .NET pins an out-of-range conversion rather than throwing;
and a group was assumed to be three digits wide, which `en-IN` does not do:

```js
new Intl.NumberFormat('en-US').formatToParts(1e21).map(p => p.value).join('');
       // 5.0: "9,223,372,036,854,775,807.9223372036854775807"   5.x: "1,000,000,000,000,000,000,000"
new Intl.NumberFormat('en-IN').formatToParts(1234567.891).map(p => p.value).join('');
       // 5.0: "1,234,567.891"   5.x: "12,34,567.891", which is what its own format always wrote
```

**What could break:** any `style: "percent"` output whose formatter names a fraction-digit count,
`signDisplay`, `useGrouping` or `minimumIntegerDigits` — a percent formatter that names none of them is
untouched; any `format` or `formatToParts` of a BigInt or of a numeric string long enough to be read
exactly, under a currency, a sign display or a notation; any `formatToParts` of a value at or past 2^63; and
`en-IN` (and the other Indic locales) in the parts lane, which now groups the way its string lane already
did. The significant-digit options are a separate algorithm —
[ToRawPrecision](https://tc39.es/ecma402/#sec-torawprecision) rather than ToRawFixed — and are
[#3499](https://github.com/sebastienros/jint/issues/3499).

### 4.78 The significant-digit options are read in every lane and every style ([#3499](https://github.com/sebastienros/jint/issues/3499))

[FormatNumericToString](https://tc39.es/ecma402/#sec-formatnumberstring) computes a value's digits **once**,
choosing between [ToRawPrecision](https://tc39.es/ecma402/#sec-torawprecision) and
[ToRawFixed](https://tc39.es/ecma402/#sec-torawfixed) by what the formatter was given — never by what the
style writes around the digits. Jint had four copies of that decision over a `double`, three of which had no
significant-digit route at all, so `minimumSignificantDigits` and `maximumSignificantDigits` reached one lane
and not the other, in four separate ways.

**They were ignored entirely by a currency, a percent and a unit in the parts lane:**

```js
const usd = new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD', maximumSignificantDigits: 2 });
usd.format(1234.567);                                   // "$1,200"
usd.formatToParts(1234.567).map(p => p.value).join(''); // 5.0: "$1,234.57"   5.x: "$1,200"

new Intl.NumberFormat('en-US', { style: 'percent', maximumSignificantDigits: 2 }).formatToParts(1234.567);
                                                        // 5.0: "123,457%"    5.x: "120,000%"
new Intl.NumberFormat('en-US', { style: 'unit', unit: 'meter', maximumSignificantDigits: 2 }).formatToParts(1234.567);
                                                        // 5.0: "1,234.567 m" 5.x: "1,200 m"
```

**ToRawPrecision's trim reached only the string lane.** Its last steps remove up to
`maxPrecision - minPrecision` trailing zeros, the same shape ToRawFixed has for fraction digits:

```js
const two = new Intl.NumberFormat('en', { maximumSignificantDigits: 2 });
two.format(0.4);                                    // "0.4"
two.formatToParts(0.4).map(p => p.value).join('');  // 5.0: "0.40"    5.x: "0.4"
```

**A `long` was leaking into a fraction part.** The parts lane computed `fractionDigits = maxSig - magnitude
- 1` — 21 when `maximumSignificantDigits` defaults to 21 — and then cast `fractionValue * 10^21` to `long`,
which .NET saturates rather than throwing:

```js
new Intl.NumberFormat('en', { minimumSignificantDigits: 3 }).formatToParts(0.5).map(p => p.value).join('');
// 5.0: "0.009223372036854775807"   — 9223372036854775807 is long.MaxValue
// 5.x: "0.500"
```

**And the string lane wrote the double's own binary expansion:**

```js
new Intl.NumberFormat('en', { minimumSignificantDigits: 3 }).format(0.4);
// 5.0: "0.400000000000000022204"   5.x: "0.400"
```

That last one is not a judgement call, though it looks like one.
[ToIntlMathematicalValue](https://tc39.es/ecma402/#sec-tointlmathematicalvalue) reads a Number by taking
`Number::toString(x, 10)` — the **shortest** decimal that reads back as that double — and only then reading
that string as a mathematical value. The Intl mathematical value of the Number `0.4` is therefore exactly
four tenths, not `0.400000000000000022204…`, and `"0.400"` is what the specification requires rather than
what other engines happen to do.

One `FormatNumericToString` now serves both lanes and all four styles, which also gives the parts lane the
`roundingPriority` comparison it never had — the specification decides `morePrecision` and `lessPrecision` by
comparing the two roundings' `[[RoundingMagnitude]]`, and the parts lane simply ignored the option. An
exactly-read value (a BigInt, a long numeric string) takes the same operation over its own digits, so it
reads the minimum as a floor too: `format(1n)` under `minimumSignificantDigits: 3` was `"1"` and is `"1.00"`.

**What could break:** any output at all from a formatter that names `minimumSignificantDigits` or
`maximumSignificantDigits` — both lanes move, in every style — and any `format` under
`roundingPriority: "morePrecision"` or `"lessPrecision"`. A formatter that names none of them is untouched.

### 4.79 A generator suspended inside a `yield*` keeps its place in the statement around it ([#3509](https://github.com/sebastienros/jint/issues/3509))

Jint resumes a generator by replaying its body, and each statement on the way back in has to recognise that it
is being *re-entered* rather than entered: a `while` whose body holds the suspension point must not re-run its
test, or it judges the iteration it is already inside by state that iteration has since changed. What told a
statement so was the node the generator suspended at — and a `yield*` delegation recorded its suspension in a
different field, which nothing published. So every resume taken with a delegation in flight looked like a
resume that had suspended nowhere, and the enclosing `while`, `for`, `do`, `if`, `switch` or `try` re-ran its
own test and dropped the generator into whichever branch that test picked *this* time, abandoning the rest of
the iteration it was in the middle of:

```js
function* leaf() { yield 1; }
function* outer() {
    var log = [];
    var n = 2;
    while (n > 0) {
        n = 0;
        yield* leaf();
        log.push('after');
    }
    return log.join(',');
}

// 4.16.x / earlier 5.0: yields 1, then finishes with '' — the loop was abandoned mid-iteration
// 5.x:                  yields 1, then finishes with 'after', as SpiderMonkey and V8 report
```

An async generator pays it twice, because a delegation that *completes* also resumes through a replay: the
inner iterator's step settles on a later microtask, so the stack that began the delegation is gone by the time
there is an answer. Recursion through both halves lost exactly one `yield` per nesting level:

```js
async function* countdown(n) {
    while (n > 0) {
        yield (yield* countdown(--n));
    }
    return 34;
}

// 4.16.x:      never returns
// earlier 5.0: four results for countdown(3)
// 5.x:         eight, the count V8 and SpiderMonkey report
```

Per [AsyncGeneratorYield](https://tc39.es/ecma262/#sec-asyncgeneratoryield) the generator is suspended *at* the
yield, and [14.4.14](https://tc39.es/ecma262/#sec-generator-function-definitions-runtime-semantics-evaluation)
resumes a `yield*` delegation with the completion its caller sent; neither re-evaluates the iteration statement
the `yield*` sits inside. This is a second defect under the same shape as [§4.72](#4-72-a-yield-a-loop-comes-back-to-delegates-again-3505),
not the same one: that one was a stale memo of what a `yield` node had returned, this one is where the
generator was standing when it stopped.

**What could break:** nothing that was reading a correct value. A generator that hung now terminates, and one
that quietly dropped the tail of an iteration now runs it, so a host that pinned the old sequence in a snapshot
or an assertion sees it change to the sequence every other engine produces. No test262 file covers a `yield*`
inside a loop in an async generator, so the exclusion list is untouched.

### 4.80 A bulk month addition in a lunisolar calendar can be interrupted ([#3511](https://github.com/sebastienros/jint/issues/3511))

Three of the eleven non-ISO calendars have years that do not all hold the same number of months —
`chinese`, `dangi` and `hebrew` — so adding months to a date in one of them is a walk of one step per
calendar year crossed. That walk is a CLR loop inside a single interpreter step. It crosses no statement
boundary, so **nothing in the per-statement path was reached for as long as it ran**: `LimitExecutionTime`
never got a check, `LimitStatements` never counted, and a `CancellationToken` was never observed.

```csharp
var engine = new Engine(options => options.LimitExecutionTime(TimeSpan.FromMilliseconds(100)));

// 5.0: returns +026256-07-15 after ~2 s, having never checked the budget
// 5.x: TimeoutException, ~130 ms in
engine.Evaluate("Temporal.PlainDate.from('2000-01-01').withCalendar('chinese').add({ months: 300000 })");
```

`LimitStatements(10)` behaved the same way — an answer 2.2 s later — and a token cancelled from another
thread 210 ms into the call was still unobserved 3 s later, when the call returned normally. The largest
`add` the calendar's own range permits, `{ months: 3000000 }`, ran for **43 seconds** on one intrinsic
call, and `until` with `largestUnit: 'month'` measures a difference by walking, so it makes many such calls
in a row.

The walk now consults the engine's constraints every 256 steps, which is what the bulk array built-ins
already do at their own cadence (`Engine.ConstraintCheckInterval`). 256 rather than that constant's ten
thousand because a step here is a whole lunisolar year to build — a dozen new moons and two solstice
searches — so ten thousand of them would be a second of latency on a budget a host may have set to a
hundred milliseconds.

The bound is on the *walk*, not on the request: `add({ months: 3000000 })` is legal JavaScript and lands
inside `Temporal`'s range, so an unbounded engine still owes it a real answer and still returns one.

**What could break:** an engine that configures a limit and evaluates one of these additions. The addition
used to finish and now raises `TimeoutException`, `ExecutionCanceledException` or
`StatementsCountOverflowException` — which is the limit doing what it says. `LimitStatements` also charges
one statement per 256 year-steps, so a script whose statement count sat just under its budget while doing
bulk calendar arithmetic can now cross it; nothing an ordinary date does reaches the check, since a whole
year's worth of months is a single step.

### 4.81 Adding months in `chinese` or `dangi` counts lunations ([#3511](https://github.com/sebastienros/jint/issues/3511))

The months of both calendars are consecutive new moons, but `add({ months: n })` reached the right one by
walking one calendar *year* at a time, asking each year how many months it held. Two things followed, and
the second is the reason this is not only a performance change.

**It cost a whole year to cross a year.** Building one lunisolar year is a dozen new moons and two solstice
searches, so a hundred thousand months was eight thousand of them:

```js
// 5.0: 646 ms      5.x: 0.4 ms
Temporal.PlainDate.from('2000-01-01').withCalendar('chinese').add({ months: 100000 });

// 5.0: 43 s        5.x: 0.2 ms
Temporal.PlainDate.from('2000-01-01').withCalendar('chinese').add({ months: 3000000 });
```

**And the walk drifted.** Far enough out, the lunisolar new year slides clean out of the Gregorian year that
names it, and no lunisolar year starts in that Gregorian year at all. The walk had nothing to ask there, so
it counted a twelve-month year that does not exist. The result was an `add` that was not additive:

```js
const d = Temporal.PlainDate.from('2000-02-05').withCalendar('chinese');

d.add({ months: 500000 });                             // 5.0: +042426-12-30   5.x: +042426-01-10
d.add({ months: 250000 }).add({ months: 250000 });     // 5.0: RangeError      5.x: +042426-01-10
```

The same defect made ordinary steps wrong at a far starting date — from `+100000-01-01`, `{ months: -1 }`
moved back thirteen months and `{ months: 13 }` was refused as out of range, for a year well inside
Temporal's own limits.

Both are gone: which month lies *n* lunations away is now arithmetic on the lunation index, so the answer is
exact, additive and reached without touching the years in between. The year walk stays as the fallback for
the cases a closed form must not answer — a year the reckoning cannot place, an ordinal that does not occur
in it, or a step so large no representable date could survive it — and it is interruptible either way, per
[4.80](#4-80-a-bulk-month-addition-in-a-lunisolar-calendar-can-be-interrupted-3511).

`hebrew` walked for one release more, and now counts its own cycle instead — see
[4.83](#4-83-adding-months-in-hebrew-counts-the-metonic-cycle-3520).

**What could break:** a `chinese` or `dangi` value produced by a month step of more than about 200,000
months (some sixteen thousand years), or by any step from a date more than about that far out. Everything
closer is unchanged, and that is measured rather than asserted: the two reckonings were compared over
356,326 cases — every 37th day from ISO 1500 to 2400 plus a dozen dates further out, twenty month steps from
−37 to +1200, and 444 `until` month differences, in both calendars — and they agree on every one.

### 4.83 Adding months in `hebrew` counts the Metonic cycle ([#3520](https://github.com/sebastienros/jint/issues/3520))

`hebrew` was the walk [4.81](#4-81-adding-months-in-chinese-or-dangi-counts-lunations-3511) left behind, and
so was every other calendar the engine reads a BCL `Calendar` for. Adding months asked each year in turn how
many months it held, one step per year crossed — and past the end of that calendar's own table, which for
`hebrew` is only ISO 1583 to 2239, the question was answered by *catching* the
`ArgumentOutOfRangeException` the call raises there. So most steps of a long walk cost an exception:

```js
// 5.0: 552 ms      5.x: 0.2 ms
Temporal.PlainDate.from('2000-01-01').withCalendar('hebrew').add({ months: 1000000 });

// 5.0: 1.5 s       5.x: 0.1 ms
Temporal.PlainDate.from('2000-01-01').withCalendar('hebrew').add({ months: 3000000 });
```

A month difference is measured by walking one month at a time, and every step of *that* walk was an
addition that walked the years between, so it was quadratic in the span:

```js
// 5.0: 71 s        5.x: 12 ms
Temporal.PlainDate.from('2000-01-01').withCalendar('hebrew')
  .until(Temporal.PlainDate.from('+020000-01-01').withCalendar('hebrew'), { largestUnit: 'month' });
```

Both are arithmetic now. A Hebrew year holds twelve months or thirteen by the Metonic cycle — 235 months
every 19 years, with the leap years of a cycle fixed — so the months before a year are a division and the
year a month index falls in is that division inverted; a calendar whose years all hold the same number of
months, `persian` among them, divides by that number instead. The year range each backing calendar answers
for is now read once from its own `MinSupportedDateTime` and `MaxSupportedDateTime` and compared against,
rather than discovered by catching, which is what removes the exception from every out-of-range *field* read
too.

**No date moved.** The two reckonings were compared over 483,875 cases — every 37th day from ISO 1500 to
2400 against twenty month steps, twenty-one dates from ISO −400 to +100000 against twenty-six steps out to
three million months, 528 `until` and `since` differences, and 126,455 field reads across five calendars —
and they agree on every one.

**What could break:** an engine that configures a limit and evaluates one of these additions.
[4.80](#4-80-a-bulk-month-addition-in-a-lunisolar-calendar-can-be-interrupted-3511) charges `LimitStatements`
one statement per 256 years stepped, and for `hebrew` and `persian` there are no year steps left to charge,
so a budget that used to expire on a bulk month addition now returns the date instead — the same reversal
[4.81](#4-81-adding-months-in-chinese-or-dangi-counts-lunations-3511) made for `chinese` and `dangi`. A
calendar a host `ICalendarProvider` answers for still walks, since only the provider knows how many months
its years hold, and that walk is bounded exactly as before.

### 4.84 A JavaScript function converts to the delegate type the host asked for ([#3434](https://github.com/sebastienros/jint/issues/3434))

Converting a JavaScript function to a CLR delegate is memoized, and has to be: `host.on(f)` followed by
`host.off(f)` only unsubscribes if both conversions hand the host the *same* `Delegate` instance. The memo was
keyed on the function instance, and one level below it on that function's AST node. Neither carries the target
delegate type, which is the one thing the compiled binder bakes in — so the second delegate type a given
function was converted for was served the first one's delegate, and the reflection invoke behind the call
rejected it:

```
System.ArgumentException : Object of type 'Notify' cannot be converted to type 'Transform'.
```

Three shapes reached it, in increasing order of surprise. Given a host exposing both

```csharp
public delegate void Notify(int value);
public delegate string Transform(string value);
```

the first two need only one engine:

```js
// one function instance, two delegate types
var f = function (x) { return String(x); };
host.a(f) + '|' + host.b(f);            // 5.0: ArgumentException   5.x: "notify|transform:x"

// two instances of one AST node, two delegate types
function make() { return function (x) { return String(x); }; }
host.a(make()) + '|' + host.b(make());  // 5.0: ArgumentException   5.x: "notify|transform:x"
```

The third needs no second delegate type in any one script. The AST node is process-wide state and
`Engine.PrepareScript` is documented as shareable across engines, so a cached `Prepared<Script>` — the shape
the README recommends for production — let whichever engine evaluated it first decide the delegate type for
every engine after it, whatever those engines' own host types and `Options` said:

```csharp
var prepared = Engine.PrepareScript("host.call(function (x) { return String(x); });");

var first = new Engine();
first.SetValue("host", new NotifyHost());
first.Evaluate(prepared);    // "notify"

var second = new Engine();
second.SetValue("host", new TransformHost());
second.Evaluate(prepared);   // 5.0: ArgumentException   5.x: "transform:x"
```

Both memos are keyed by the target delegate type as well now, so the memoized delegate is the one built for
the type being asked for. The identity guarantee the memo exists for is unchanged and merely finer-grained:
one `Delegate` instance per *(function instance, delegate type)* pair, which is exactly the identity `-=`
needs, and the first delegate type a function is converted for gets the same instance it always did.

**What could break:** a host that caught this `ArgumentException` and treated it as "the script passed a
callback of the wrong shape" now sees the call succeed instead. There is nothing else on the other side of
it — the exception was raised while binding a conversion that had already been asked for and could be
performed, never by a script mistake — so the handler is dead code rather than a behaviour to preserve. No
signature changed, and no conversion that used to succeed produces a different delegate.

### 4.85 A member of a host type carrying an indexer reads the same whichever engine asked first ([#3436](https://github.com/sebastienros/jint/issues/3436))

Resolved CLR member accessors live on the `TypeResolver`, and every engine built without an explicit one
shares `TypeResolver.Default`, which lives for the process. An entry may therefore only be served back to an
engine that would have resolved the member the same way — which is what `InteropResolutionProfile` partitions
on, and what `TypeResolver.IsConverterNeutral` excludes the rest of.

The exclusion was one artefact short. A host-installed `ClrTypeConverter` is asked one question during
resolution — does this *member name* convert to that indexer's index type — and the answer decides more than
the `IndexerAccessor` it was thought to decide. It also decides whether the **declared** property or field
accessor is handed an indexer to probe, and that probe runs *ahead* of the declared member. A
`PropertyAccessor` is not an `IndexerAccessor`, so it passed straight through the exclusion, in both
directions.

```csharp
public sealed class Bag
{
    private readonly Dictionary<string, string> _entries = new() { ["Name"] = "from-indexer" };

    public string Name => "from-property";

    public string? this[string key] => _entries.TryGetValue(key, out var v) ? v : null;
}

// a converter that declines the string -> string conversion the stock one accepts outright
var withConverter = new Engine(o => o.SetTypeConverter(_ => new NarrowConverter()));
withConverter.SetValue("bag", new Bag());
withConverter.Evaluate("bag.Name");   // "from-property" - correct, the indexer was never keyed

var stock = new Engine();
stock.SetValue("bag", new Bag());
// 5.0: "from-property" - served the other engine's entry
// 5.x: "from-indexer"  - what this engine reads when it is the only one in the process
stock.Evaluate("bag.Name");
```

Run the two blocks the other way round and the answers swapped: order-dependence was the tell.

The same answer decides two more things. Where the indexer is the *only* way to reach a name — an
explicitly implemented `IEntries.this[string]` and no declared member — a declining converter resolves "no
such member", which is a `ConstantValueAccessor` and not an indexer accessor either, so a stock engine
asking afterwards read `undefined` where alone it reads the value. And it decides whether a `[JsAccessible]`
type is served its generated accessor or the reflected one, which costs a fast lane rather than a wrong
answer.

`IsConverterNeutral` now asks the question of the **type** instead of the resolved accessor: an entry is
shared only when the engine's converter is not consulted about any index key type the type could offer —
the index parameter types of its own and its interfaces' single-parameter indexers, minus `int`, which is
keyed without asking anyone. `TypeReference`'s static-member lane drops the check entirely; it resolves
through a path that never probes an indexer, so it never consults the converter at all.

**What could break:** nothing an engine reads on its own changes — every answer above is the answer that
engine gives when it is the only one in the process. What changes is that a host converter now costs a
little more cache: an engine whose converter claims a type's index key type re-resolves *every* member of
that type rather than only its indexer accessors. The declaration narrows it exactly as before —
`SetTypeConverter(f, targetTypes)` or `ClrTypeConverter.HandledTargetTypes`, so declaring `TimeSpan` costs
nothing on a `string`-keyed dictionary — and the affected population already paid this cost on the indexer
lane, which was excluded from the shared cache before this change and still is.

### 4.86 Two engines configured differently no longer decide each other's operator overloads ([#3424](https://github.com/sebastienros/jint/issues/3424))

With `Options.Interop.AllowOperatorOverloading` on, which CLR operator a `+` over host types selects was
resolved once per `(operator name, left CLR type, right CLR type)` and remembered for the **process**. The
resolution reads two things the embedder configures, and neither was in that key:

* `Options.Interop.ValueCoercion`, which overload scoring's gray-zone rule consults;
* the installed `ClrTypeConverter`, whose answer is the last scoring rule outright — a conversion it confirms
  keeps the candidate at a usable score, one it refuses scores it −1, which discards it.

So two engines in one process, over the same host types, could disagree about which operator applies, and
whichever evaluated first decided for both.

```csharp
public sealed class Money
{
    // the only +, so 's' + v asks whether a string can become a Money - a question only the converter answers
    public static string operator +(Money left, Money right) => "operator";

    public override string ToString() => "Money";
}

var withConverter = new Engine(o =>
{
    o.Interop.AllowOperatorOverloading = true;
    o.SetTypeConverter(e => new StringToMoneyConverter(e));
});
withConverter.SetValue("v", new Money());
withConverter.Evaluate("'s' + v");   // "operator" - the converter said yes

var stock = new Engine(o => o.Interop.AllowOperatorOverloading = true);
stock.SetValue("v", new Money());
// 5.0: "operator" - served the other engine's resolution, then the conversion this engine cannot do
// 5.x: "sMoney"   - string concatenation, which is what this engine reaches on its own
stock.Evaluate("'s' + v");
```

Run the blocks the other way round and they swapped: the stock engine's `null` resolution made the converter
engine concatenate where its own converter had asked for the operator. The `ValueCoercion` half behaves the
same way, and predates the converter half.

Neither input is in a cache key any more, because no selected overload is cached at all: the process-wide
table holds the *candidate set* a pair of types offers, and which candidate applies is scored on every
evaluation. [§4.99](#4-99-an-operator-overload-is-chosen-by-the-arguments-in-hand-3567) is what settled that,
and it covers a third input this section did not — the argument values.

`JintUnaryExpression`'s table is untouched and still caches a resolved method: a unary operator is the operand
type's first one-parameter method of that name, no score is computed, and none of the three inputs is
consulted.

**What could break:** nothing an engine reads on its own changes — both answers above are what that engine
gives when it is the only one in the process.

### 4.87 A `persian` year the .NET table stops inside is measured by the calendar ([#3523](https://github.com/sebastienros/jint/issues/3523))

`PersianCalendar` ends at ISO 9999-12-31 because `DateTime` does, not because the Persian calendar does, and
that date falls inside Persian year 9378. Asked about that year, the table answered with the part it holds —
ten months, 289 days, and a tenth month thirteen days long — and answered consistently, so nothing it said
gave the truncation away. A month step that stopped inside that tenth month had its day clamped to the
thirteenth and carried the loss forward; one that flew over the month kept the day. So the two spellings of
the same addition parted:

```js
const p = Temporal.PlainDate.from('9999-06-01').withCalendar('persian');

// 5.0: +010000-02-01   5.x: +010000-02-01
p.add({ months: 8 });

// 5.0: +010000-01-31   5.x: +010000-02-01
let d = p; for (let i = 0; i < 8; i++) { d = d.add({ months: 1 }); }
```

The year range each backing calendar is trusted for now covers only the years its table holds *whole*, so
9378's month count and month lengths come from the same arithmetic reckoning that already answered for every
year past it. Where a date **sits** is unchanged: the table placed every ISO date it covers and still does.

**What could break**, all of it inside Persian 9378 and nowhere else:

- `daysInMonth` for a date in its tenth month is `30` rather than `13`, and `daysInYear` for any date in the
  year is `365` rather than `289` — ISO 9999-03-18 to 9999-12-31, 289 days in all;
- days 14 to 30 of that tenth month are dates now. They used to constrain to ISO 9999-12-31 and to be
  rejected under `overflow: 'reject'`; they now place at ISO +010000-01-02 through +010000-01-18;
- an addition that lands in one of them lands there rather than collapsing onto ISO 9999-12-31, and a
  difference measured across the seam no longer comes back with the mixed-sign day count that collapse
  produced.

**No date moved, and no other calendar changed.** Measured before and after over 417,136 field reads, 14.5
million additions, 22,568 field-to-ISO conversions and 580,544 differences across seven calendars: the only
answers that differ are the ones listed above.
### 4.88 `Intl.NumberFormat` computes its digits in one place, notations included ([#3517](https://github.com/sebastienros/jint/issues/3517))

[FormatNumericToString](https://tc39.es/ecma402/#sec-formatnumberstring) is where a number's digits are
decided, once, for every style and every notation — the style and the notation only choose what is written
around them. [§4.59](#4-59-intl-numberformat-walks-one-pattern-for-both-lanes-non-finite-values-included-3465)
brought the two lanes onto one pattern walk; this brings them onto one digit computation, and `format` is
now literally the concatenation of the parts `formatToParts` returns, as
[FormatNumber](https://tc39.es/ecma402/#sec-formatnumber) defines it. Three lanes were still computing
their own, and each got a different answer wrong.

**The decimal string lane rounded at fifteen significant digits.** It built a .NET custom numeric format
string (`"#,##0.###"`) and handed the value to `double.ToString`, which rounds there;
[ToIntlMathematicalValue](https://tc39.es/ecma402/#sec-tointlmathematicalvalue) reads a Number by parsing
`Number::toString`, which keeps up to seventeen. `style: "unit"` reported the same, because it formatted its
number with that lane:

```js
const nf = new Intl.NumberFormat('en-US');
// 5.0: "12,345,678,901,234,600,000"      5.x: "12,345,678,901,234,567,000"
nf.format(12345678901234567890);
// its own formatToParts already said "12,345,678,901,234,567,000", as does every other engine
```

**The compact lane saturated a `long`.** It split its scaled value with `(long) Math.Truncate(…)`, and .NET
pins an out-of-range conversion rather than throwing, so both lanes agreed on `long.MaxValue`'s digits.
There is no CLDR abbreviation past a trillion, so the answer is the mantissa written out:

```js
const c = new Intl.NumberFormat('en-US', { notation: 'compact' });
c.format(1e300);  // 5.0: "9223372036854775807T"   5.x: "1" followed by 288 zeros in groups of three, then "T"
```

**No notation read the significant-digit options.**
[PartitionNumberPattern](https://tc39.es/ecma402/#sec-partitionnumberpattern) calls
[ComputeExponent](https://tc39.es/ecma402/#sec-computeexponent) first and *then* FormatNumericToString on
the scaled value, so those options apply to a notation's mantissa exactly as they apply to any other number.
The three notation lanes rounded a mantissa of their own at `maximumFractionDigits` and read neither:

```js
new Intl.NumberFormat('en-US', { notation: 'scientific', maximumSignificantDigits: 2 }).format(12345);
// 5.0: "1.235E4"   5.x: "1.2E4"
new Intl.NumberFormat('en-US', { notation: 'compact', maximumSignificantDigits: 4 }).format(12345);
// 5.0: "12K"       5.x: "12.35K"
```

Compact's own rounding comes from the same place now.
[SetNumberFormatDigitOptions](https://tc39.es/ecma402/#sec-setnumberformatdigitoptions) gives compact
notation asked for no digit option a rounding of its own — one to two significant digits at
more-precision against no fraction digits, which is what writes `"1.2K"` for 1234 and `"12K"` for 12345 —
and that is a resolved option, not an internal convention:

```js
new Intl.NumberFormat('en-US', { notation: 'compact' }).resolvedOptions();
// gains minimumSignificantDigits: 1, maximumSignificantDigits: 2, and roundingPriority: "morePrecision"
```

Four narrower disagreements go with them, all of them a notation lane now reading what the standard lane
already read.

`ComputeExponent` re-reads the exponent when rounding the mantissa carries it into the next magnitude,
which is what its own note is about. Neither lane did: `format(999999)` under `notation: "compact"` was
`"1000K"` and is `"1M"`, and under `"scientific"` `format(99999)` was `"10E4"` and is `"1E5"`.

`signDisplay` reached no notation at all, so a plus sign was never written and `"never"` never suppressed a
minus. `{ notation: 'scientific', signDisplay: 'always' }.format(1)` was `"1E0"` and is `"+1E0"`;
`{ notation: 'scientific', signDisplay: 'never' }.format(-1)` was `"-1E0"` and is `"1E0"`;
`{ notation: 'compact' }.format(-0)` was `"0"` and is `"-0"`, which is what the standard notation already
wrote. `minimumIntegerDigits` reached none of them either, and now pads the mantissa.

Rounding at a place below the value's last significant digit is the identity, and scaling by
10^`maximumFractionDigits` to do it anyway was not. That reached the parts lane of every style:
`{ maximumFractionDigits: 20 }.formatToParts(100000)` joined to `"100,000.00000000001455191523"`, and
`{ minimumSignificantDigits: 3 }.format(0.00159)` was `"0.0015900000000000003"`. Both are the digits the
value has now, because the split is made from `Number::toString`'s digits rather than from a `Truncate` and
a fraction scaled by a power of ten.

And a value small enough that the scaling overflowed produced a rounding of `NaN`, which was then written
out: `{ maximumSignificantDigits: 2 }.format(1e-320)` was the three characters `"Nb0"` and is the number.

**What could break:** any output holding more than fifteen significant digits, anything under a notation
that also set a digit option or a `signDisplay`, a compact `resolvedOptions()` snapshot, and a
`maximumFractionDigits` wide enough to reach past a double's digits. Measured across a grid of twelve
locales, thirty-three option sets and thirty-nine values: the percent and currency styles do not move at
all under the standard notation, and no string that was already the concatenation of its own parts changes
except where one of the above applies.

### 4.89 A whole-number literal holds the same double on every target framework ([#3530](https://github.com/sebastienros/jint/issues/3530))

A [NumericLiteral](https://tc39.es/ecma262/#sec-literals-numeric-literals) denotes the Number nearest its
mathematical value, which is the rounding `Number(…)` performs on the same digits. Jint's scanner reads a
whole-number literal's digits into a `ulong` and converts, and no runtime before .NET 9 rounds that
conversion once — for a value in `[2^63, 2^64)` it rounds twice and lands one ULP away about one operand in
six. So the same source held two different numbers depending only on which target framework was loaded:

```js
// 5.0 on net472 and net8.0: "12345678901234570000"   5.0 on net10.0 and 5.x everywhere: "12345678901234567000"
(12345678901234567890).toString();

// 5.0 on net472 and net8.0: false                    5.0 on net10.0 and 5.x everywhere: true
12345678901234567890 === 12345678901234567168;
```

`12345678901234567168` is the nearest double, and it is exactly representable, so it always scanned
correctly — which is why the two spellings of one number used to compare unequal. Every radix reaches the
same conversion, so `0xAB54A98CEB1F0AD2`, `0o1255245230635307605322`, the binary spelling,
`12_345_678_901_234_567_890` and the sloppy-mode legacy octal `01255245230635307605322` all moved with it.

**What could break:** a value written as a bare whole-number literal between 9223372036854775808 and
18446744073709551615, on `net472`, `netstandard2.0`, `netstandard2.1` or `net8.0`. Nothing below
9223372036854775808 moves through *this* conversion. A literal carrying a decimal point or an exponent
takes the scanner's own `double.Parse` instead, which on `net472` and the `netstandard` assets loaded
there is a second, separate source of the same one-ULP divergence;
[§4.91](#4-91-a-literal-carrying-a-fraction-or-an-exponent-holds-the-same-double-on-every-target-framework-3533)
fixes that one, and §4.90 is the string side of both. There is no option to restore the old value: it was
a different number from the one the source names.

### 4.90 `parseFloat`, `Number` and `JSON.parse` read the same double on every target framework ([#3532](https://github.com/sebastienros/jint/issues/3532))

[parseFloat](https://tc39.es/ecma262/#sec-parsefloat-string) and
[ToNumber](https://tc39.es/ecma262/#sec-tonumber) both make turning a string into a number one rounding to
the nearest Number, so `parseFloat('…')`, `Number('…')` and `JSON.parse('…')` must all answer with the same
double for the same digits. They asked `double.Parse` for
it, and .NET Framework's is not IEEE correctly-rounded, so on `net472` and on the `netstandard` assets
loaded there they did not:

```js
// 5.0 on net472: 1995089590579635500      5.0 on net10.0 and 5.x everywhere: 1995089590579635700
parseFloat('1995089590579635589');

// 5.0 on net472: false                    5.0 on net10.0 and 5.x everywhere: true
parseFloat('1995089590579635589') === Number('1995089590579635589');
```

All three now read the digits themselves. Measured over 2000 random operands per shape on `net472`, the
number of answers that were not the nearest double:

| text | `parseFloat` | `Number` | `JSON.parse` |
| --- | --- | --- | --- |
| whole number, 17–19 digits | 14 | 0 | 0 |
| whole number in `[2^63, 2^64)` | 42 | 42 | 42 |
| whole number, 22 digits | 14 | 14 | 14 |
| 18 significant digits with a fraction | 1 | 1 | 1 |
| 18 significant digits, `e+200` | 8 | 8 | 8 |
| 18 significant digits, `e-200` | 52 | 52 | 52 |

All of those are zero afterwards, on every target framework. `Number` and `JSON.parse` were right for the
first row only because they try `long.TryParse` first, which is what `parseFloat` never had.

Four more `net472`-only answers change with it, each of them previously wrong:

| | 5.0 on `net472` | 5.x everywhere |
| --- | --- | --- |
| `parseFloat('1e999')` | `NaN` | `Infinity` |
| `JSON.parse('1e999')` | throws `System.OverflowException` out of the engine | `Infinity` |
| `1 / parseFloat('-0')`, `1 / JSON.parse('-0.0')` | `Infinity` | `-Infinity` |
| `Number('+1.5')` | `NaN` | `1.5` |

**What could break:** anything on `net472`, `netstandard2.0` or `netstandard2.1` that stored, hashed or
compared the double one of these three produced for text of 16 or more significant digits, and anything
catching an `OverflowException` around `JSON.parse`. There is no option to restore the old values: they
were different numbers from the ones the text names. `parseInt` is a separate lane that accumulated in
`double` and was one ULP off on *every* target framework for a long digit run; it is
[4.92](#4-92-parseint-returns-the-number-nearest-the-digits-it-read-3534) below.

### 4.91 A literal carrying a fraction or an exponent holds the same double on every target framework ([#3533](https://github.com/sebastienros/jint/issues/3533))

§4.89 corrected the whole-number literals the scanner accumulates into a `ulong` itself. Everything it
cannot accumulate — a decimal point, an exponent, or more digits than a `ulong` holds — it hands to
`double.Parse`, and .NET Framework's is not IEEE correctly-rounded, so those literals held a different
number on `net472` and on the `netstandard` assets loaded there:

```js
// 5.0 on net472: 28643790.050924525    5.0 on net10.0 and 5.x everywhere: 28643790.05092452
28643790.0509245228;

// 5.0 on net472: 1.9523212464608192e-200   5.0 on net10.0 and 5.x everywhere: 1.952321246460819e-200
1.95232124646081910e-200;

// 5.0 on net472: false                 5.0 on net10.0 and 5.x everywhere: true
1.95232124646081910e-200 === Number('1.95232124646081910e-200');
```

The literal is now read by a correctly rounded decimal reader — Jint's own `NumberParser` at first, and
Acornima's scanner since 1.9.0 — so all four routes to a Number denote one double on every target
framework. Measured over 2000 random literals per shape on `net472`, the number that were not the nearest
double, with `net8.0` and `net10.0` at zero for every row and all rows zero afterwards:

| literal shape | 5.0 on `net472` |
| --- | --- |
| whole number, 22 digits (past the scanner's `ulong`) | 23 |
| 18 significant digits with a decimal point | 2 |
| 18 significant digits with `e+200` | 4 |
| 18 significant digits with `e-200` | 54 |
| 18 significant digits with `e-310` … `e-320` (the `Number.MIN_VALUE` region) | 1015 |

The `Number.MIN_VALUE` region is where it shows worst: half of the subnormal literals measured were a
different number, and the two spellings either side of the boundary swapped places —
`2.4703282292062327e-324` is below half of `Number.MIN_VALUE` and must read `0`, and on `net472` it read
`5e-324`.

**What could break:** anything on `net472`, `netstandard2.0` or `netstandard2.1` that stored, hashed or
compared the double a literal carrying a decimal point, an exponent or 19 or more digits produced. There is
no digit count below which the old value was safe — a subnormal literal such as `3.3e-311` was wrong about
half the time at any width — so a script that pinned one of these values on .NET Framework has to be
re-baselined against the value its source names. There is no option to restore the old numbers: they were
different numbers from the ones the source names. A hexadecimal, octal or binary literal wider than 64 bits
is a third branch, wrong on *every* target framework for a different reason
([#3536](https://github.com/sebastienros/jint/issues/3536)), and is unchanged here.

### 4.92 `parseInt` returns the Number nearest the digits it read ([#3534](https://github.com/sebastienros/jint/issues/3534))

Step 15 of [parseInt](https://tc39.es/ecma262/#sec-parseint-string-radix) is `Return 𝔽(sign × mathInt)`:
`mathInt` is the exact integer the accepted digits denote in the radix, and 𝔽 rounds it to the nearest
Number, once. Jint accumulated the digits into a `double` instead — `result += digit * pow` — so every
addition past the 53rd significant bit rounded, and a long digit run rounded many times where the spec
rounds once. Unlike [4.89](#4-89-a-whole-number-literal-holds-the-same-double-on-every-target-framework-3530)
and [4.90](#4-90-parsefloat-number-and-json-parse-read-the-same-double-on-every-target-framework-3532) this
was not a runtime difference: the accumulation was Jint's own and was equally wrong on every target
framework.

```js
// 5.0: "678851690709701400"      5.x: "678851690709701200"
parseInt('678851690709701306').toString();

// 5.0: false                     5.x: true
parseInt('678851690709701306') === Number('678851690709701306');

// 5.0: "2.837451455076133e+22"   5.x: "2.8374514550761333e+22"
parseInt('4MC89bZOPkUnec5', 36).toString();
```

Measured over 2000 random operands per shape, and identical on `net472`, `net8.0` and `net10.0`, the answer
was not the nearest Number for 6.7 % of whole numbers of 17 to 19 digits, 14.3 % of those in
`[2^63, 2^64)`, and 6.3 % of 22-digit ones. Past about 25 digits it was wrong for most operands, and past
40 digits for every one of them, in every radix.

Which characters are accepted has not moved. Leading whitespace, the sign, the `0x` prefix at radix 0 or
16, stopping at the first character that is not a digit in the radix, and `NaN` for an empty digit prefix
are all unchanged — the only change is how the digits that were accepted become a number.

A long digit run is still answered in time proportional to the digits that can affect the answer rather
than to the input. A value's magnitude follows from its digit count, so at 311 digits in radix 10 — 1026 in
radix 2, 201 in radix 36 — the result is an infinity whatever the rest of the text says, and the scan stops
there; `parseInt('9'.repeat(1e8))` returns `Infinity` without reading its second thousand characters.

**What could break:** a `parseInt` call whose digits denote a value above 2^53, in any radix, on any target
framework. The value it returns now is the one `Number(…)` returns for the same decimal digits, and the one
a literal of those digits denotes. There is no option to restore the old value: it was not the number the
digits name.

### 4.93 A hexadecimal, octal or binary literal wider than 64 bits holds the nearest Number ([#3536](https://github.com/sebastienros/jint/issues/3536))

A [NumericLiteral](https://tc39.es/ecma262/#sec-literals-numeric-literals) denotes one rounding of its
mathematical value. The scanner accumulates a literal's digits into a `ulong`; when a **radix** literal
overflows that, it rebuilds the value one digit at a time in a `double`, which rounds once per digit past
the 53rd significant bit. It is the same defect as
[4.92](#4-92-parseint-returns-the-number-nearest-the-digits-it-read-3534) in a second reader, and like that
one it owed nothing to the platform — every target framework was wrong in the same places:

```js
// 5.0: "36073444770624365000"       5.x: "36073444770624370000"
(0x1F49E9EE4C1BCE961).toString();

// 5.0: false                        5.x: true
0x1F49E9EE4C1BCE961 === Number('36073444770624366945');

// 5.0: "1.1683224628333039e+21"     5.x: "1.1683224628333037e+21"
(0b1111110101010110111011001100011110100011000000100101101011000110110000).toString();
```

Measured over 500 random literals per shape, and identical on `net472`, `net8.0` and `net10.0`, the number
that were not the nearest double: 28 of 17 hexadecimal digits, 25 of 20, 24 of 60; 35 of 25 octal digits
and 43 of 90; 77 of 70 binary digits and 62 of 200. All zero afterwards. Every radix a literal can be
written in is a power of two, so the exact value is the digits' own bits and rounding them costs no
big-integer arithmetic; since Acornima 1.9.0 the scanner does that itself.

**A wide sloppy-mode legacy octal literal moved further than one ULP**, because the scanner did not fall
back to `double` accumulation for that spelling at all — it abandoned the octal reading and re-read the
digits as decimal, which is the wrong base:

```js
// 5.0: 1.7777777777777777e+22       5.x: 147573952589676410000
017777777777777777777777;

// 5.0: false                        5.x: true
017777777777777777777777 === 0o17777777777777777777777;
```

**What could break:** a hexadecimal, octal or binary literal denoting a value above 2^64, and any legacy
octal literal denoting a value above 2^64 in sloppy mode. Nothing at or below 2^64 moves, and neither does
a decimal literal, which takes a different branch of the scanner —
[4.91](#4-91-a-literal-carrying-a-fraction-or-an-exponent-holds-the-same-double-on-every-target-framework-3533)
covers that one. There is no option to restore the old values: they were not the numbers the literals name.

### 4.94 One definition of white space, and U+0085 is not in it ([#3539](https://github.com/sebastienros/jint/issues/3539))

`String.prototype.trim`, its two halves, `parseInt`, `parseFloat`, `Number(...)` and `BigInt(...)` asked
`char.IsWhiteSpace`, which answers a Unicode question rather than an ECMAScript one. The parser, the `\s`
character class and `RegExp.escape` spelled the specification's set out instead, so the same string was
white-space-delimited to one half of the engine and not to the other. [WhiteSpace](https://tc39.es/ecma262/#sec-white-space)
is TAB, VT, FF, SP, NBSP, ZWNBSP and the Unicode `Space_Separator` category; [LineTerminator](https://tc39.es/ecma262/#sec-line-terminators)
adds LF, CR, LS and PS. Swept over the whole Basic Multilingual Plane, `char.IsWhiteSpace` differs from
that union on exactly two code points, and it differs in both directions on every target framework:

| code point | ECMAScript | `char.IsWhiteSpace` | why |
| --- | --- | --- | --- |
| U+0085 NEXT LINE | not white space | white space | category `Cc`, in neither production |
| U+FEFF ZERO WIDTH NO-BREAK SPACE | white space | not white space | category `Cf`, dropped from the framework's set in .NET Framework 4.0 |

U+FEFF was patched back on the trim lane alone, so only U+0085 changed answers there — while the string-to-number
lanes, which had no such patch, were wrong about both:

```js
var nel = String.fromCharCode(0x85);
var bom = String.fromCharCode(0xFEFF);

// 5.0                          5.x
(nel + 'abc').trim();       // 'abc'                        nel + 'abc'
parseInt(nel + '12');       // 12                           NaN
parseFloat(nel + '1.5');    // 1.5                          NaN
Number(nel + '12');         // 12                           NaN
Number('12' + nel);         // 12                           NaN
BigInt(nel + '12');         // 12n                          SyntaxError

Number(bom);                // NaN                          0
BigInt(bom + '12');         // SyntaxError                  12n

eval('var' + nel + 'x = 1');  // SyntaxError in both - the parser was always right
```

`Jint.Extensions.Character` now holds the one definition all of them read, and its
`Space_Separator` members are enumerated rather than looked up in `char.GetUnicodeCategory`, so the answer
does not move with the Unicode table the loaded framework happens to carry. The regular-expression matcher
and `RegExp.escape` keep their behaviour and lose their private copies of the list. `JSON.parse` is
deliberately untouched: it defers its grammar to ECMA-404
([`JSON.parse`](https://tc39.es/ecma262/#sec-json.parse)), whose white space is TAB, LF, CR and SP and
nothing else, so NBSP, U+FEFF and the line separators end a JSON document rather than pad it.

**What could break:** a script or host that relied on U+0085 being stripped or skipped. Text coming out of
a mainframe or an EBCDIC conversion is where it turns up, and `'...'.trim()` no longer removes it; nor do
`parseInt`, `parseFloat`, `Number` and `BigInt` skip it, so a numeric string carrying one is now `NaN` (or,
for `BigInt`, a `SyntaxError`) rather than a number. `.NET`'s own `string.Trim()` still removes it, so a host
that wants the old behaviour can trim on the CLR side before the value reaches the engine, or replace
U+0085 with `\n` — which is what the Unicode newline function actually calls for. There is no option to
restore it: the two halves of the engine disagreed, and the parser's half is the one the specification
writes down.

### 4.95 A trailing U+0000 pads neither a number string nor an array index ([#3541](https://github.com/sebastienros/jint/issues/3541))

`Number(...)` read whole numbers through `long.TryParse`, and array indices were read through
`uint.TryParse`. The framework's integer parsers end a number at a U+0000 and accept however many follow it,
the way a C string terminates — a tolerance no `NumberStyles` flag turns off, and one that reaches every
lane handing raw script text to them. U+0000 is category `Cc` and in neither
[WhiteSpace](https://tc39.es/ecma262/#sec-white-space) nor
[LineTerminator](https://tc39.es/ecma262/#sec-line-terminators), so it pads a `StringNumericLiteral` under no
reading of the grammar, and an array index is the canonical decimal spelling of its value and carries no
padding at all. The index lane tolerated the framework's own white space and leading sign on top of that.

```js
var nul = String.fromCharCode(0);

// 5.0                                    5.x
Number('12' + nul);                    // 12                     NaN
Number('-12' + nul);                   // -12                    NaN
Number('1e3' + nul);                   // 1000                   NaN
Number('1.5' + nul);                   // NaN - the fractional lane was always right

[1, 2, 3]['1' + nul];                  // 2                      undefined
[1, 2, 3]['1 '];                       // 2                      undefined
(function () { var a = []; a['3' + nul] = 'z'; return a.length; })();
                                       // 4                      0
```

Only the whole-number spellings moved: `Number('1.5' + nul)` and `Number(nul + '12')` were already `NaN`,
because the fractional lane scans the characters itself and a leading NUL never survived the trim.
`parseInt` and `parseFloat` read the longest prefix and discard the rest, so their answers are unchanged.
A wrapped host list reads its positions through the same index parse, so `list['1' + nul]` and `list['1 ']`
now resolve the way `list['+1']` already did, rather than addressing element 1.

**What could break:** a script or host feeding the engine strings that carry a NUL terminator — text read
straight out of a fixed-width record, a P/Invoke buffer, or a database column padded to its declared width.
Such a string is now `NaN` rather than the number it looked like, and such a key names an ordinary property
rather than an element. There is no option to restore the old behaviour: it was the C string rule, not the
ECMAScript one. A host that wants it can trim on the CLR side — `value.TrimEnd('\0')` — before the value
reaches the engine.

### 4.96 `BigInt` reads the leading `+` that `StringIntegerLiteral` signs ([#3540](https://github.com/sebastienros/jint/issues/3540))

[StringToBigInt](https://tc39.es/ecma262/#sec-stringtobigint) parses its argument as a
`StringIntegerLiteral`, and that grammar's `StrIntegerLiteral` is either a `SignedInteger` —
`DecimalDigits`, `+ DecimalDigits` or `- DecimalDigits` — or a `NonDecimalIntegerLiteral`, which carries
no sign at all. Jint walked the string once before parsing it and admitted a non-digit at the front only
when it was `-`, so the plus was a `SyntaxError` on the one spelling the grammar signs, while
`Number('+12')` had always been `12`.

```js
// 5.0: SyntaxError               5.x: 12n
BigInt('+12');

// 5.0: SyntaxError               5.x: 12n
BigInt(' +12 ');

// 5.0: false                     5.x: true
12n == '+12';

// 5.0: false                     5.x: true
12n < '+13';
```

The sign belongs to the decimal spelling and to nothing else, so `BigInt('+0x10')`, `BigInt('-0b11')` and
`BigInt('+0o17')` are still `SyntaxError`s, as are `'+'`, `'++12'`, `'+ 12'`, `'+12.5'` and `'+1e3'`.
Nothing about which strings are rejected has otherwise moved.

**What could break:** a host or script reading the `SyntaxError` as "this text is not an integer" — a
`try`/`catch` around `BigInt(...)` used as a validator now accepts a plus-signed decimal string, and a
`==` or `<` against a `BigInt` that answered `false` for one now compares it. There is no option to
restore the old behaviour: the sign is part of the production `BigInt` says it parses, and every other
engine reads it.

### 4.97 A member filter that hides an indexer hides a wrapped collection's elements ([#3558](https://github.com/sebastienros/jint/issues/3558))

`Options.Interop.TypeResolver.MemberFilter` is how a host says which CLR members script may reach, and a
member it rejects reads as `undefined` and cannot be written. That held for the indexer of an ordinary
wrapped object, which resolves a member per access. It did not hold for a wrapped **collection**: an
array-like view answers every index-shaped key itself — the point of §4.33, without which an out-of-range
`list[3] = 9` was the collection's own `ArgumentOutOfRangeException` out of `Evaluate` — and that view was
never told what the filter had decided. So the same filter, asked the same question, gave two answers
depending on whether Jint happened to build a view.

```csharp
var resolver = new TypeResolver
{
    // no indexer of any type is exposed
    MemberFilter = static m => m is not PropertyInfo p || p.GetIndexParameters().Length == 0,
};

var engine = new Engine(o =>
{
    o.Interop.TypeResolver = resolver;
    o.Interop.AllowWrite = true;
});

engine.SetValue("list", new List<long> { 1, 2, 3 });
```

```js
// 5.0                                     5.x
list[0];                               // 1                      undefined
list['0'];                             // 1                      undefined
0 in list;                             // true                   false
list.hasOwnProperty(0);                // false - already right, and now agrees with `in`
Object.keys(list);                     // [] - already right

list[0] = 42;                          // writes                 refused
list['0'] = 42;                        // writes                 refused
list[3] = 42;                          // grows the list         refused
list.length = 0;                       // clears the list        refused
delete list[0];                        // zeroes the slot        true, and the slot is untouched
Array.prototype.push.call(list, 9);    // appends                TypeError
Array.prototype.sort.call(list);       // reorders               reads undefined per index
```

Every refusal is the ordinary `[[Set]]`/`[[Delete]]` answer — silent outside strict mode, a `TypeError`
inside it — never a CLR exception, and it is given **before** the read-only and fixed-size refusals of
§4.33 rather than after: containment decides whether there is an element property at all, writability only
what may be done to one. A fixed-size `T[]` therefore reports "no such property" rather than the
`TypeError` naming its bounds, which would have answered a question the host never granted.

The member consulted is the one the reflected lane would have selected: the first integer-keyed indexer the
exposed type declares (`List<T>.Item`, `IList<T>.Item`, `IReadOnlyList<T>.Item`), falling back to `IList.Item`
for a `T[]`, which declares none of its own. The decision is memoized per resolver and per type, so an
element access costs a field read and an engine with the default filter — which admits everything — pays
nothing at all.

Three things the filter still does not speak for, deliberately. `length` is produced from `Count`, a member
the filter decides about separately, so it goes on answering. Iteration is `GetEnumerator`'s business, so
`for (const x of list)` and `[...list]` still yield the elements — the same shape a `Queue<T>` has always
had, where enumeration works and no index does. And `Options.Interop.ArrayConversion` in its default `Copy`
mode turns a `T[]` into a JavaScript array before any member is accessed; that is a conversion of the value,
not an access to a member, and a host that wants the filter to govern arrays must use
`ArrayConversionMode.LiveView`.

**What could break:** a host whose filter is an allow-list — `m => allowed.Contains(m.Name)` — has been
rejecting `Item` all along without it costing script the elements of any wrapped `List<T>`, `T[]` or
`IReadOnlyList<T>`. Those reads are now `undefined` and those writes are refused. If the elements were
meant to be reachable, admit the indexer: `m => allowed.Contains(m.Name) || (m is PropertyInfo p && p.GetIndexParameters().Length == 1)`,
or name it in the allow-list. There is no option to restore the old behaviour: a containment control that
hides a member from reads and from enumeration while letting a write through is the failure mode such a
control most needs not to have.

### 4.98 A split survives a constraint that runs script ([#3565](https://github.com/sebastienros/jint/pull/3565))

`String.prototype.split` with a string separator collects its segments into a scratch `List<JsString>` held
on `StringExecutionContext`, reused between calls so the common case allocates nothing. That buffer is
**thread**-affine, not engine-affine, and the loop that fills it is not a leaf: it calls
`Engine.Constraints.Check()` every 10,000 segments, and a host-supplied `Constraint` is host code that may
run script — on this engine, or on another one sharing the thread. A split reached that way cleared the very
list the outer split was still filling, and the outer call then returned only the segments it had managed to
add since.

```csharp
sealed class LoggingConstraint : Constraint
{
    private readonly Engine _reporter = new();

    public override void Check() => _reporter.Evaluate("'x,y,z'.split(',').length");

    public override void Reset() { }
}

var engine = new Engine(options => options.AddConstraint(new LoggingConstraint()));
```

```js
// 5.0                                             5.x
'a,'.repeat(30000).split(',').length;  // 20004                  30001
```

The wrong answer is silent: a shorter array, no exception, and nothing in it wrong except that most of it is
missing. It needs a split long enough to reach a constraint check — 10,000 segments — so a host that hit it
hit it only on its largest inputs.

The buffer is now rented and returned rather than taken. The owner gets the shared list, a re-entrant caller
gets a private one, and the release runs in a `finally`, so a constraint that throws mid-split leaves the
buffer usable rather than permanently marked in use. Returning also clears it, which is worth knowing for a
second reason: the segments are `JsString.CreateSliced` views that may reference the script source they were
cut from, and the shared buffer used to hold the last split's segments — and therefore that source — until
the next split on the thread.

**What could break:** nothing a correct host observes. The only behaviour change is that a re-entrant split
now returns the whole result instead of part of it, and a nested split allocates a list of its own rather
than borrowing one. A host with no constraints, or with only the in-box ones — none of which run script —
was never on the affected path and pays exactly what it paid before: one shared list per thread, one
`Clear()` per call.

### 4.99 An operator overload is chosen by the arguments in hand ([#3567](https://github.com/sebastienros/jint/issues/3567))

With `Options.Interop.AllowOperatorOverloading` on, which CLR operator a `+` over host types selects was
resolved once per `(operator name, left CLR type, right CLR type)` and remembered. Overload scoring reads the
argument **values**, not only their types — a number is a perfect fit for a `byte` parameter when it lands
inside that range and no match at all when it does not — and every JavaScript number reaches such a key as
`System.Double`. So `5` and `300` shared one entry, and whichever arrived first decided for the other.

```csharp
public sealed class Money
{
    public static string operator +(Money left, byte right)   => "byte:" + right;
    public static string operator +(Money left, object right) => "object:" + right;
}

var engine = new Engine(o => o.Interop.AllowOperatorOverloading = true);
engine.SetValue("m", new Money());

engine.Evaluate("m + 5");     // "byte:5" - correct, and it is now the remembered answer
engine.Evaluate("m + 300");   // 5.0:  OverflowException out of Evaluate, converting 300 to a byte
                              // 5.x:  "object:300"
```

Run the two the other way round and the failure was silent instead: `m + 300` resolved to the `object`
overload, and `m + 5` then took it too — `"object:5"` where the type declares an overload that fits. The table
was process-wide, so a *fresh* engine got the previous engine's answer, and
[§4.86](#4-86-two-engines-configured-differently-no-longer-decide-each-other-s-operator-overloads-3424)'s per-engine
table did not close it: inside one engine the two values collide just the same.

What is cached now is the **candidate set** — the operator methods the two types declare under that name,
which is a reflection scan and nothing else — and choosing between them runs on every evaluation. That also
retires the two inputs §4.86 keyed on, `Options.Interop.ValueCoercion` and the installed `ClrTypeConverter`:
both are read while scoring, so neither is in a shared table any more, and an engine with a converter of its
own no longer needs a table of its own.

**What could break:** an engine with `AllowOperatorOverloading` on scores one or two candidates per operator
evaluation instead of reading a resolved method out of a dictionary. Nothing else is on that path — arming
the option already disables six fast paths in `JintBinaryExpression`, and both operands are already converted
with `ToObject()` on every evaluation — and the reflection scan the table exists for still happens once per
triple, now once per *process* rather than once per engine carrying a converter of its own. An engine that
never turns the option on is not affected at all.
### 4.100 `AddExtensionMethods` from a `Configure` callback reaches the engine ([#3568](https://github.com/sebastienros/jint/issues/3568))

A callback registered with `options.Configure(...)` runs from `Options.Apply`, which is also what attaches
extension methods to the prototypes. The lookup those two consumers read — the prototype attach and
`TypeResolver` — was built before `Apply`, so a container type registered from inside a callback grew
`Options.Interop.ExtensionMethodTypes` and nothing else. The attach ran (it reads the registration list, and
the list had grown) and attached nothing.

```csharp
var engine = new Engine(options =>
{
    options.Configure(_ => options.AddExtensionMethods(typeof(MyExtensions)));
});
```

```js
// 5.0                                  5.x
'Hello'.Backwards();  // TypeError: not a function      'olleH'
```

The lookup is now re-derived once, from `Apply`, after every configuration callback has run and after an
untrusted-code profile has had its say. The registry as it stands at that moment is what the engine installs,
for the prototypes and for the resolver alike. Registering outside a callback was never affected and is
unchanged.

The same registry read the other way changes with it: a callback that *empties* it — which is what
`ForUntrustedCode` does on its way through `Apply` — now uninstalls the lookup as well as skipping the
prototype attach. Before, such an engine attached nothing to its prototypes and went on resolving
`obj.SomeExtension()` through `TypeResolver`.

**What could break:** an engine whose `Configure` callback registers extension methods now has them, and one
whose callback clears the registry no longer has them. `engine.Diagnostics.ValidateSecurityConfiguration()`
reports `JINTSEC057` accordingly in both directions — it still reads what the engine installed rather than
what the options list says, the two simply no longer disagree. A host that did not want a registration to
take effect should stop making it; it was never a no-op to rely on.

### 4.101 A number outside a parameter's range no longer selects that parameter ([#3577](https://github.com/sebastienros/jint/issues/3577))

Overload resolution scores a JavaScript number against a numeric parameter by magnitude, and every narrowing
type it recognises gated on the value fitting — except the two widest. `int` scored an integral number a
**perfect** match at any magnitude and `long` a good one at any magnitude, so `3000000000` was a perfect
match for an `int` parameter and `1e300` a good match for a `long` one. A perfect score ends the search, so
the wider overload sitting beside it was never scored, and the conversion that followed then overflowed.

```csharp
public sealed class Host
{
    public string Take(int value) => "int:" + value;
    public string Take(object value) => "object:" + value;

    public static string operator +(Host left, int right) => "int:" + right;
    public static string operator +(Host left, object right) => "object:" + right;
}
```

```js
// 5.0                                                    5.x
h.Take(5);           // "int:5"                           "int:5"
h.Take(3000000000);  // TypeError: No public methods…     "object:3000000000"
m + 5;               // "int:5"                           "int:5"
m + 3000000000;      // System.OverflowException          "object:3000000000"
```

Both symptoms are the same missing range check. On the method lane the perfect score meant the `object`
candidate was never added to the list, so `MethodInfoFunction`'s retry had nothing to fall back to and the
call became a resolution failure. On the operator and constructor lanes there is no retry at all — the first
match is called — so the failed conversion left through `Evaluate` as a CLR `OverflowException` that no
script `catch` could see.

`long`'s upper bound is exclusive: `(double) long.MaxValue` rounds up to 2<sup>63</sup>, which a `long`
cannot hold, and the score now uses the same bound as the conversion it scores for.

**What could break:** a host API overloaded on `int` or `long` **and something wider**, called with a number
outside the narrow type's range, now selects the wider member where it previously selected the narrow one and
threw. A value inside the range selects exactly what it selected before, and a non-integral number was never
on this lane at all.

Where the narrow member is the **only** candidate, the lane decides. A single-candidate *method* never
reached scoring at all — `MethodInfoFunction` binds it directly — so a lone `Take(int)` answers exactly as it
did. A single *constructor* and a single *operator* do run the scorer, and now find nothing: `new Boxed(3e9)`
reports the ordinary catchable resolution failure instead of a CLR `OverflowException`, and `m + 3e9` falls
back to ordinary JavaScript semantics — which is what a lone `byte` operator has always done with an
out-of-range value. There is no switch that restores the old selection; a host that wants a large number to
reach a member declares that member's parameter as `long`, `double` or `object`.

### 4.102 A calendar counting Gregorian months writes their names ([#3574](https://github.com/sebastienros/jint/issues/3574))

`Intl.DateTimeFormat` wrote a bare number for `month: 'long'`, `'short'` and `'narrow'` alike on every
calendar but `gregory`, and for the textual month of every `dateStyle` pattern. `buddhist`, `japanese` and
`roc` differ from `gregory` in era and year only, so their months now carry the locale's own names — which is
what ICU, and therefore V8 and SpiderMonkey, write for all four:

```js
var f = new Intl.DateTimeFormat('en-US-u-ca-buddhist', { month: 'long', timeZone: 'UTC' });
f.format(Date.UTC(2024, 0, 15));      // 5.0: "1"                  5.x: "January"

new Intl.DateTimeFormat('en-US-u-ca-buddhist', { dateStyle: 'long', timeZone: 'UTC' })
    .format(Date.UTC(2024, 0, 15));   // 5.0: "1 15, 2567"         5.x: "January 15, 2567"
```

A calendar counting months of its own — `hebrew`, `persian`, `coptic`, `ethiopic`, `ethioaa`, `indian`,
`chinese`, `dangi` and the three tabular Islamic ones — keeps the number, because Jint ships no month-name
data for one and a number is never a wrong name. It is also what ICU writes for `narrow` on every one of
them. Supplying those names is `ICldrProvider.GetMonthNames`, whose `calendar` argument now reaches the
formatter:

```csharp
sealed class HebrewMonths : DefaultCldrProvider
{
    public override string[]? GetMonthNames(string locale, string style, string? calendar)
        => calendar == "hebrew" ? MyHebrewNames(style) : base.GetMonthNames(locale, style, calendar);
}

var engine = new Engine(options => options.Intl.CldrProvider = new HebrewMonths());
engine.Evaluate("new Intl.DateTimeFormat('en-US-u-ca-hebrew', { month: 'long', timeZone: 'UTC' })" +
                ".format(Date.UTC(2024, 0, 15))");   // 5.0: "5"   5.x: "Shevat"
```

The array is indexed by the calendar's month number, so a thirteen-month calendar answers with thirteen
names — one more than `DateTimeFormatInfo` holds, which is why this lane reads the provider directly rather
than the names `Intl.DateTimeFormat` seeds into its own `DateTimeFormatInfo`.

`DefaultCldrProvider.GetMonthNames` changed with it: its names come from `CultureInfo.DateTimeFormat` and
those are the twelve Gregorian months, so it now answers `null` for a calendar counting its own instead of
handing back Gregorian names under that calendar's name. A derived provider that delegates the calendars it
does not handle gets "no data" where it used to get a wrong answer.

**What could break:** a script comparing formatted output against a hard-coded numeric month for `buddhist`,
`japanese` or `roc`. There is no option to restore the number; format with `month: 'numeric'`, which was
always the numeric format and is unchanged.

### 4.103 A `-u-` extension carrying more than one key is read whole ([#3573](https://github.com/sebastienros/jint/issues/3573))

`Intl.DateTimeFormat` and `Intl.NumberFormat` each scanned the locale's Unicode extension by hand, and each
consumed the *next* key into the current key's value — so `ca` read back as "buddhist-nu", resolved to no
calendar at all, and the resolved locale came back bare. Either key alone worked, which is why the defect
survived. Every relevant key is now read by one scanner, and the resolved values match ICU (and so V8):

```js
var f = new Intl.DateTimeFormat('en-US-u-ca-buddhist-nu-arab', { hour: 'numeric' }).resolvedOptions();
f.locale;            // 5.0: "en-US"     5.x: "en-US-u-ca-buddhist-nu-arab"
f.calendar;          // 5.0: "gregory"   5.x: "buddhist"
f.numberingSystem;   // 5.0: "latn"      5.x: "arab"

new Intl.NumberFormat('en-US-u-ca-buddhist-nu-arab').resolvedOptions().numberingSystem;
                     // 5.0: "latn"      5.x: "arab"
```

`Intl.Collator`, `Intl.RelativeTimeFormat` and `Intl.DurationFormat` route through the same scanner; their
answers for the tags they already read are unchanged. `Intl.Locale` and `Intl.getCanonicalLocales` always
read these tags correctly, so the formatters now agree with them rather than resolving a locale the tag
never asked for.

**What could break:** a script or a `.resolvedOptions()` snapshot that hard-codes the bare locale, `gregory`
or `latn` for a multi-key tag — including the formatting those produced, since a buddhist year and
Arabic-Indic digits are now written where Gregorian years and Latin digits were. There is no option to
restore the old resolution; a formatter that should stay on the Gregorian calendar in Latin digits asks for
it, either by dropping the keys from the tag or by passing `calendar` and `numberingSystem` options, which
supersede the tag's own keywords as they always have.
### 4.104 What a `Configure` callback writes to the options is what the engine gets ([#3583](https://github.com/sebastienros/jint/issues/3583))

A callback registered with `options.Configure(...)` runs from `Options.Apply`, in the middle of the
constructor. Some of what the engine derives from an option was read *before* that point, so a callback that
wrote one of those options was ignored — no exception, no diagnostic, and `Engine.Options` read back exactly
what the callback had set.

```csharp
var engine = new Engine(options =>
{
    options.Configure(_ =>
    {
        options.Strict = true;
        options.LimitStatements(5);
        options.AddObjectConverter(new MyConverter());
    });
});
```

```js
// 5.0                                              5.x
(function(){ return this === undefined; })();  // false        true
var i = 0; while (i < 1000) { i++; }           // completes    StatementsCountOverflowException
```

Every field an engine derives from an option is now taken after `Apply` — after the callbacks and after an
untrusted-code profile's re-expansion over whatever they wrote. That covers strict mode, debug mode,
coverage, the object converters and their type filter, the immutable-crossing filter, the enum-conversion
mode, the reference resolver and its interests, the wait clock and the whole constraint set.

One group is still read before the callbacks, because a callback can reach it: a callback's
`engine.SetValue(name, clrValue)` converts, so the four interop-conversion fields have to be built for it.
They are then taken **again** afterwards, exactly as `AddExtensionMethods` already was in
[§4.100](#4-100-addextensionmethods-from-a-configure-callback-reaches-the-engine-3568) — so a converter a
callback registered is honoured, and a registry a hardened profile cleared is obeyed. A CLR object the
callback itself wrapped keeps the immutability reading it was wrapped with.

**What could break:** an engine whose `Configure` callback writes an option now behaves the way that option
says. A host relying on such a write being ignored should stop making it. The two consequences worth naming:
`engine.Diagnostics.ValidateSecurityConfiguration()` reports what the engine actually does, so a callback
that turns the debugger *off* no longer produces a `JINTSEC` diagnostic saying it is on; and the engine's
constraint instances do not exist while a callback runs, so `engine.Constraints.Find<T>()`, `Check()` and
`Reset()` throw `InvalidOperationException` there instead of handing back a set built from options the
callback had not finished writing. Write the limit on the options; reach the engine's instances after the
constructor returns.

### 4.105 A `Configure` callback cannot run script, and says so ([#3581](https://github.com/sebastienros/jint/issues/3581))

`Execute`, `Evaluate`, `Invoke`, `Engine.Call`, `Modules.Import` and the JSON operations threw
`NullReferenceException` when called from a callback registered with `options.Configure(...)`, or from the
`new Engine((engine, options) => …)` construction callback — the call stack and the default parser are built
after `Options.Apply`, and `Options.Apply` is where those callbacks run.

```csharp
new Engine(options => options.Configure(e => e.Evaluate("1+1")));
// 5.0: System.NullReferenceException
// 5.x: System.InvalidOperationException: This engine cannot run script yet, because it is still being
//      constructed. […] Run it once the constructor has returned instead.
```

It is a refusal rather than a repair because the callback's position cannot move. It runs before Jint
installs the engine's own globals — `System`, `importNamespace`, `clrHelper`, `require`, the opt-in web APIs
— so that a global the host registers itself is never replaced by one of ours, and before an untrusted-code
profile is re-expanded, which is what stops a callback reopening a hardened setting. A script running from
there would see an incomplete realm whatever was done to the null fields. That refusal is also what lets
every other option-derived field move below `Apply`; see §4.104.

**What could break:** nothing that worked. The one shape that did work by accident is a JSON operation with
no reviver, replacer or `toJSON` to invoke — `new JsonParser(engine).Parse(...)` or
`new JsonSerializer(engine).Serialize(...)` from a callback — which now throws with the rest of them, since
either can reach script. Move the work after the constructor:

```csharp
var engine = new Engine(options => options.Configure(e => e.SetValue("host", host)));
engine.Execute(polyfill);
```

### 4.106 `ForUntrustedCode` from a `Configure` callback is refused, not half-applied ([#3582](https://github.com/sebastienros/jint/issues/3582))

`options.ForUntrustedCode(limits)` called from inside a callback registered with `options.Configure(...)`
threw `NullReferenceException` during construction.

```csharp
new Engine(options => options.Configure(_ => options.ForUntrustedCode(limits)));
// 5.0: System.NullReferenceException
// 5.x: System.InvalidOperationException: Options.ForUntrustedCode must be called before the engine is
//      constructed, not from a callback registered with Options.Configure […]
```

Hardening an engine is the first expansion, not the last: `Options.CreateEngineOptions` expands the profile
onto the engine's private options snapshot before anything is built, and the realm, the host produced by
`Options.Host.Factory` and every option-derived field are then built from the hardened values. A profile that
first appears during the callbacks missed that expansion entirely, so honouring it there could only ever
produce a partly hardened engine — one whose `EngineSecurityConfigurationSnapshot` would additionally report
it as unhardened. Declaring it before construction is unchanged, including alongside `Configure` callbacks,
which still cannot reopen what the profile closed.

**What could break:** an engine that declared the profile from a callback did not exist — the construction
threw. The message names the fix: call `options.ForUntrustedCode(limits)` before `new Engine(options)`.

### 4.107 A `dateStyle` writes only the fields a year-month or a month-day has ([#3590](https://github.com/sebastienros/jint/issues/3590))

`Temporal.PlainMonthDay` carries a reference year and `Temporal.PlainYearMonth` a reference day, neither of
which is part of the value. A `dateStyle` resolves to the locale's own full date pattern, and both types
filled that pattern's remaining field from their reference value, so a month-day printed a year of 1972 and a
year-month printed a day. The pattern is now narrowed to the fields the type has, which is what
[AdjustDateTimeStyleFormat](https://tc39.es/proposal-temporal/#sec-adjustdatetimestyleformat) says and what
ICU, and therefore V8, write:

```js
new Temporal.PlainMonthDay(5, 31, 'gregory', 2222)
    .toLocaleString('en', { dateStyle: 'full' });    // 5.0: "Friday, May 31, 2222"   5.x: "May 31"

new Temporal.PlainYearMonth(2024, 5, 'gregory', 31)
    .toLocaleString('en', { dateStyle: 'short' });   // 5.0: "5/31/24"                   5.x: "5/24"
```

`Intl.DateTimeFormat.prototype.format` and `formatToParts` narrow through the same code, so the two lanes now
agree for these two types; the lane they took before dropped the same fields but rebuilt the rest from
hard-coded component options, writing `"August, 2026"` where the locale's pattern has no comma and a
four-digit year where `dateStyle: 'short'` asks for two. `Temporal.Instant`, `PlainDate`, `PlainDateTime`,
`PlainTime` and `ZonedDateTime` are unaffected: they have every field their pattern writes.

**What could break:** a script comparing a styled `PlainYearMonth` or `PlainMonthDay` against a hard-coded
string. There is no option to restore the old output. To write a year beside a month-day, or a day beside a
year-month, name the fields instead of the style — `{ year: 'numeric', month: 'long', day: 'numeric' }` — and
supply the value that should stand in the field the type does not have.

### 4.108 A frame the engine was entered at is named, and a timer callback has one ([#3635](https://github.com/sebastienros/jint/pull/3635))

Every frame in a stack trace but one is created by a call expression, and a call expression carries a callee
the engine can name the frame after. A frame the engine was *entered* at has no such expression — nothing in
script called it — and two things followed from that. A host `Invoke` of a function with no name of its own
produced a frame with the empty string for a name, which renders as a frame with no name at all; and a
`setTimeout`, `setInterval`, `queueMicrotask`, `requestIdleCallback` or `scheduler.postTask` callback reached
its function through `ICallable.Call`, which pushes nothing, so the callback had no frame in any stack trace,
in `console.trace`, or in the debugger's call stack.

```js
setTimeout(function reconcile() {
    throw new Error('late');
}, 0);
// 5.0:  "    at app.js:2:11"
// 5.x:  "    at reconcile (app.js:2:11)" and the program frame under it
```

The name is now read from the function's own `name` **as a descriptor**, and only then from the call site,
and falls back to `(anonymous)` — the word an immediately invoked function expression already produced —
when neither says anything. Reading it as a descriptor means naming a frame can no longer run script: a
`name` a script replaced with an accessor leaves the frame anonymous instead of running that accessor while
an error's stack trace is being built.

**What could break:** a test comparing `Error.prototype.stack`, `JavaScriptException.JavaScriptStackTrace` or
`DebugInformation.CallStack` against a hard-coded string for code the engine entered from a timer or from a
host `Invoke`. There is one more frame in the first case and a name where there was none in the second;
nothing about a frame a call expression created has changed. `Options.Interop.BuildCallStackHandler` is
handed the same frames the renderer walks, so a host that overrides the rendering sees the new one too.

### 4.109 A `Request` built from another `Request` consumes it ([#3618](https://github.com/sebastienros/jint/issues/3618))

[The `Request` constructor](https://fetch.spec.whatwg.org/#dom-request) step 42 sets the new request's body
to "the result of [creating a proxy](https://streams.spec.whatwg.org/#readablestream-create-a-proxy) for
*inputBody*", and the Streams Standard says what a proxy leaves behind: the input's stream "becomes
immediately **locked and disturbed**". Jint teed the stream instead — which replaced the object `input.body`
had been answering with, and disturbed nothing — and, for a body still held as bytes, shared the source
without disturbing it at all. So the input stayed usable, and one request could be copied any number of
times:

```js
const source = new Request('https://example.org/', { method: 'POST', body: 'hi' });
const before = source.body;
const copy = new Request(source);

source.bodyUsed;            // 5.0: false          5.x: true
source.body === before;     // 5.0: false          5.x: true  (a proxy keeps the input's stream)
new Request(source);        // 5.0: another copy   5.x: TypeError - body is already used
```

`fetch(request)` goes through that constructor, so it consumes the request object it is handed, exactly as it
does in a browser and in Node. `request.clone()` is unchanged and is still the way to keep a second copy —
[cloning a body](https://fetch.spec.whatwg.org/#concept-body-clone) tees, which is a different algorithm with
a different purpose.

**What could break:** host or script code that builds several requests from one input, or that reads a
request's body after handing it to `fetch`. Call `clone()` before the copy that consumes it — the clone is
what the standard provides for exactly this — or build each request from the same `RequestInit` rather than
from a previous `Request`.

### 4.110 A module a host loader supplied honours `RetainFunctionSourceText` ([#3588](https://github.com/sebastienros/jint/issues/3588))

`Options.RetainFunctionSourceText` retained function source for everything the engine parsed itself, and for
a module registered through `Engine.Modules.Add` — but not for one obtained through a host `IModuleLoader`.
`ModuleFactory` pinned `ModuleParsingOptions.Default` at both of its parse sites, so the switch never reached
the loader path. Those two parses now default to the engine's own module parsing options:

```csharp
var engine = new Engine(options =>
{
    options.RetainFunctionSourceText = true;
    options.UseModules(new MyLoader());          // returns ModuleFactory.BuildSourceTextModule(...)
});

engine.SetValue("greet", engine.Modules.Import("lib").Get("greet"));
engine.Evaluate("greet.toString()");
// 5.0: "function greet() { [native code] }"
// 5.x: "function greet(name) { return 'hi ' + name; }"
```

`engine.Advanced.TryGetSourceText` answers `true` for such a module's `Program` for the same reason, which is
what `Jint.DevTools`'s `Debugger.getScriptSource` resolves a script's text through — so the Sources panel now
shows exactly the modules an embedder is most likely to be debugging.

A loader that names its own `ModuleParsingOptions` is unaffected in both directions: those options are the
host having decided, and they are used as given. The asynchronous loader path
(`IAsyncModuleLoader`/`AsyncModuleLoader`) changes with the synchronous one, because which of the two a host
implements must not decide what its modules retain.

**What could break:** an engine with `RetainFunctionSourceText` on now keeps the source string of every module
its loader supplies, for as long as that module's AST lives, and `Function.prototype.toString` prints bodies
where it printed `[native code]`. Neither is new behaviour so much as the behaviour the option always
promised, but a host that wants the old answer for loader-loaded modules can say so per loader — pass
`new ModuleParsingOptions { RetainFunctionSourceText = false }` to
`ModuleFactory.BuildSourceTextModule`.

### 4.111 A coverage source is one parse, not one name ([#3632](https://github.com/sebastienros/jint/issues/3632))

`CoverageReport.Sources` used to hold one `CoverageSource` per source *name*, folding the counts of every
parse that shared one — so a host calling `Execute(text)` twice read one source whose hit counts were the
sum. It holds one source per parsed program now, told apart by the new `CoverageSource.Program`, because a
name cannot tell two scripts apart and every `Execute` given no source is named `<anonymous>`.

```csharp
engine.Execute("var a = 1;");
engine.Execute("var a = 1;");
// 5.0:  Sources = [ <anonymous> ], one entry, HitCount 2
// 5.x:  Sources = [ <anonymous>, <anonymous> ], one entry each, HitCount 1
```

**What could break:** a reader that indexes `Sources` by name — `Sources.Single(s => s.Name == "app.js")`
throws where it used to answer. Group and add up to restore the old shape:

```csharp
var total = report.Sources.Where(s => s.Name == "app.js")
    .SelectMany(s => s.Entries)
    .GroupBy(e => (e.Start.Index, e.End.Index, e.Kind))
    .Select(g => (g.Key, Hits: g.Sum(e => e.HitCount)));
```

A host that caches a `Prepared<Script>` — which it should — never had several parses in the first place and
reads exactly what it read before. Entries of a program the engine cannot name (`eval`, the `Function`
constructor) are still folded together by name and position.

### 4.112 `ExceptionThrown` fires once per throw, not once per frame it unwinds through ([#3624](https://github.com/sebastienros/jint/issues/3624))

A Throw completion leaving a function, generator, `eval` or disposal body is re-raised as a *new*
`JavaScriptException` so that it can cross the boundary, and the calling frame caught it and reported it
again. One `throw` therefore raised `DebugHandler.ExceptionThrown` once for every frame the unwind passed
through, each time with a shorter call stack, and a subscriber counting throws counted frames instead:

```js
function inner() { throw new Error('boom'); }
function middle() { inner(); }
function outer() { middle(); }
try { outer(); } catch (e) {}
// 5.0:  ExceptionThrown fired four times, for inner, middle, outer and the program
// 5.x:  once, in inner, where the throw happened
```

The re-raise is already marked (`JavaScriptException._reRaisedAtBodyBoundary`, added in
[#3623](https://github.com/sebastienros/jint/pull/3623) so that `PauseOnExceptions` stopped once rather than
once per frame); the event is now filtered by the same mark. A rethrow that is a real throw is unaffected:
`catch (e) { throw e; }` fires the event again, even for the very same value, because it is a new throw.

**What could break:** a subscriber that counted events, or one that relied on seeing the same throw again
with a shallower call stack. The one event it now gets is the deepest of the ones it used to get — same
value, same location, and the call stack it was thrown on — so a subscriber that only read the first event
of a run sees no change at all.

### 4.113 An event listener has a call-stack frame of its own ([#3644](https://github.com/sebastienros/jint/issues/3644))

The same defect [4.108](#4-108-a-frame-the-engine-was-entered-at-is-named-and-a-timer-callback-has-one-3635)
fixed for a timer callback held for an event listener: `JsEventTarget` reached every callback through
`ICallable.Call`, which pushes nothing onto the call stack, so a listener invoked by `dispatchEvent`, by
`controller.abort()` or by any engine-fired event was absent from `Error.prototype.stack`, from
`console.trace`, from the profiler and from the debugger's call stack. All four invocation sites — a callable
listener, a callback object's `handleEvent`, an event handler IDL attribute (`onabort`, `onmessage`, …) and
the global scope's legacy five-argument `onerror` — now go through `Engine.Call`, the same entry a call
expression and `engine.Invoke` use.

```js
var target = new EventTarget();
target.addEventListener('ping', function handle() { throw new Error('boom'); });
target.dispatchEvent(new Event('ping'));
// 5.0:  "    at dispatchEvent (app.js:3:8)"
// 5.x:  "    at handle (app.js:2:52)" and the dispatchEvent frame under it
```

**What could break:** a test comparing a stack trace against a hard-coded string for code an event listener
entered — there is one more frame in it — and a host that sets `Options.Constraints.MaxRecursionDepth` low
enough that one extra frame per listener matters. Nothing about what a listener is passed, what its `this`
is, what a throwing listener does (report and continue with a `DiagnosticsSink`, erupt without one), or
whether a handler's return value cancels the event has changed.

### 4.114 `BindFunction` is a `Function` ([#3645](https://github.com/sebastienros/jint/issues/3645))

A bound function exotic object has `[[Call]]`, `[[Construct]]`, a `name` and a `length`, and script always
saw one as a function — `typeof` answered `"function"` and `Object.prototype.toString` answered
`[object Function]`. The CLR type did not: `BindFunction` derived from `ObjectInstance`, so everything in
and around the engine that asks "is this a function?" by type answered no. `Jint.Diagnostics.ValueInspector`
described `f.bind(null)` as `{}` with `ValueKind.Object`, the console printed it as an empty object, and a
Chrome DevTools client was sent `type: "object"` for it. It now derives from `Jint.Native.Function.Function`:

```csharp
// 5.0:  BindFunction : ObjectInstance
// 5.x:  BindFunction : Function
var bound = engine.Evaluate("(function f() {}).bind(null)");
bound.Should().BeAssignableTo<Function>();
ValueInspector.Describe(bound).Kind;   // was ValueKind.Object, now ValueKind.Function
```

Three consequences beyond the description.

- **A bound call has a call-stack frame.** The frame is pushed for a `Function` and nothing else, so calling
  a bound function used to push none — the throw site inside the target was attributed to the *caller's*
  frame. It is now a frame of its own, named by the bound function's own `name`:

  ```js
  function inner() { throw new Error('boom'); }
  function outer() { inner.bind(null)(); }
  outer();
  // 5.0:  "at outer (<the throw's location>)"      — one frame, carrying the caller's name
  // 5.x:  "at bound inner (<the throw's location>)" and "at outer (<the call's location>)"
  ```

  V8 elides the wrapper and names the frame `inner`; Jint names it after the function that owns it. Either
  way there is a frame where there was none. It counts against `Options.Constraints.MaxRecursionDepth`, so a
  host that bounded a deeply recursive bound-function chain to the exact limit has one level less headroom.
- **`ToObject()` returns a delegate.** Converting a bound function to a CLR value produced a property bag;
  it now produces the `JsCallDelegate` every other function produces, which is what a host asking for one
  wanted.
- **`Function.prototype.toString` is unchanged**, and so is the source text the inspector reports for a
  bound function: `function () { [native code] }`, with no name in it, exactly as before and as V8 writes
  it — even though the function's own `name` is `"bound f"`.

**What could break:** a host switching on `is ObjectInstance` before `is Function` (the bound function now
matches the second), a test comparing a stack trace that crosses a bound call, and a host converting a bound
function with `ToObject()` and expecting a property bag.

### 4.115 `performance` is an `EventTarget`, and asking for it brings the events ([#3660](https://github.com/sebastienros/jint/pull/3660))

[HR-Time](https://w3c.github.io/hr-time/#sec-performance) declares `interface Performance : EventTarget`, and
Jint's did not: `Performance.prototype`'s own `[[Prototype]]` was `%Object.prototype%`, so
`performance instanceof EventTarget` was false and `performance.addEventListener` was `undefined`. It was a
deliberate refusal while nothing could fire an event at the object, and `PerformanceObserver` is what changed
the argument — the timeline is now something a script listens to, and half an `EventTarget` is worse than
none.

```js
performance instanceof EventTarget;            // 5.0: false        5.x: true
typeof performance.addEventListener;           // 5.0: "undefined"  5.x: "function"
Object.getPrototypeOf(Performance.prototype);  // 5.0: Object.prototype   5.x: EventTarget.prototype
```

**What could break:** feature detection that reads `typeof performance.addEventListener` to decide whether it
is running in a browser. And the feature closure now brings `WebApiFeatures.Events` with
`WebApiFeatures.Performance`, so an engine built with the performance flag alone additionally carries `Event`,
`CustomEvent`, `EventTarget`, `AbortController` and `AbortSignal` as globals — a script that tested
`typeof EventTarget === 'undefined'` to tell one build from another will see the other answer. Nothing
was dispatched at `performance` by the engine in those previews. Resource timing now supplies a buffer
and its `resourcetimingbufferfull` event; see [§4.148](#4-148-fetch-and-xhr-add-resource-timing-when-performance-is-enabled-4207).

### 4.116 The File API brings the event interfaces with it ([#3660](https://github.com/sebastienros/jint/pull/3660))

`WebApiFeatures.Files` now closes over `WebApiFeatures.Events`, because `FileReader` is an `EventTarget` that
fires `ProgressEvent`s and a script registering `reader.onload` needs `addEventListener` under it. An engine
built with the files flag alone additionally carries `Event`, `CustomEvent`, `EventTarget`,
`AbortController`, `AbortSignal` and `ProgressEvent` as globals. `Blob`, `File` and `FormData` need none of
it, which is why this is a closure rather than a merged feature.

```js
// options.UseWebApis(WebApiFeatures.Files)
typeof EventTarget;      // 5.0: "undefined"  5.x: "function"
typeof ProgressEvent;    // 5.0: "undefined"  5.x: "function"
```

`ProgressEvent` in particular moved: it used to arrive only with `WebApiFeatures.XmlHttpRequest`, and it now
arrives with whichever feature brings the first interface that fires one — which for `WebApiFeatures.Default`
is the files flag. The install is non-clobbering, so an engine with both features still gets the one
interface object.

**What could break:** feature detection that reads `typeof EventTarget` or `typeof ProgressEvent` to decide
whether some other feature is on.

### 4.117 `ForUntrustedCode` keeps the cancellation token the host registered ([#3575](https://github.com/sebastienros/jint/issues/3575))

`Options.ForUntrustedCode` clears every constraint the host registered, because the profile *is* the budget
and a looser one declared beside it must not survive. `ObserveCancellation` was cleared with them, and that
one is not a budget: it is how a host stops an engine it is still holding, and it is what `fetch`,
`XMLHttpRequest`, `EventSource`, a WebSocket, the module loader and the engine's own blocking waits read to
learn that their work has been abandoned. So an engine built from both was deaf to the token, silently —
`engine.Constraints.Find<CancellationConstraint>()` answered `null` and every one of those operations ran on
with `CancellationToken.None`.

```csharp
var options = new Options();
options.ObserveCancellation(token);
options.ForUntrustedCode(UntrustedCodeLimits.Default);
var engine = new Engine(options);
// 5.0:  Constraints.Find<CancellationConstraint>() is null; cancelling the token stops nothing
// 5.x:  the constraint is there; cancelling it throws ExecutionCanceledException as it does without the profile
```

The order of the two calls never mattered and still does not: the profile is expanded when the engine is
built, not when it is declared, so a token registered after it was already lost the same way.

**What could break:** an engine that combined the two and *relied* on the token being ignored — running past
a cancellation the host had requested. Withdrawing the token still withdraws it (`ObserveCancellation(default)`
before the profile leaves the engine unobserved), and the profile still clears every other constraint.

### 4.118 `initEvent()` and `initCustomEvent()` require a type ([#3686](https://github.com/sebastienros/jint/issues/3686))

`type` is a required argument of both legacy initializers, so calling one with no arguments is WebIDL's arity
`TypeError`. It used to re-initialize the event with the type `"undefined"`.

```js
new Event('a').initEvent();            // 5.0: type becomes "undefined";  5.x: TypeError
new Event('a').initEvent(undefined);   // both: type becomes "undefined" — the argument is there, and a
                                       // DOMString stringifies it
```

The check runs before the "if this's dispatch flag is set, then return" step, because WebIDL raises an arity
error while it converts the arguments and knows nothing about what the receiver is doing: `initEvent()` throws
even for an event a dispatch has in flight, where the call would otherwise have been a silent no-op.
`dispatchEvent()` with no arguments now says "1 argument required" where it said "1 arguments required".

**What could break:** a script that called `initEvent()` bare to reset an event now throws where it used to
set the type to `"undefined"`. Pass the type it means — `initEvent('a')` — or, if the old value really was
wanted, `initEvent(undefined)`, which still stringifies to `"undefined"`.

### 4.119 A `FetchObserver` is told which requests are `XMLHttpRequest`s, and sees their bodies ([#3575](https://github.com/sebastienros/jint/issues/3575))

`XMLHttpRequest` reported itself to `Options.WebApi.Fetch.Observer` as `FetchInitiator.Script`, which is what
`fetch()` reports, and it never raised `FetchObserver.OnData` at all — it reads its own body stream, so the
chunks the observer is promised were never handed over. Both are now what the surface says: the initiator is
the new `FetchInitiator.XmlHttpRequest`, and every chunk reaches `OnData` as it comes off the wire.

```csharp
public override ValueTask<FetchInterception?> OnRequestAsync(ObservedFetchRequest request, CancellationToken token)
{
    // 5.0: true for a fetch() AND for an XMLHttpRequest.
    // 5.x: true for a fetch() only — an XMLHttpRequest is FetchInitiator.XmlHttpRequest.
    var fromScript = request.Initiator == FetchInitiator.Script;
    return new((FetchInterception?) null);
}

// 5.0: never called for an XMLHttpRequest.  5.x: called once per chunk, as it comes off the wire.
public override void OnData(FetchRequestId id, ReadOnlySpan<byte> chunk) { }
```

The enum's own documentation already said new members may appear and that a `switch` over it wants a default
arm; this is the first one. Nothing else about the two requests differs — the same transport, the same policy,
the same terminal `OnCompleted`.

**What could break:** an observer that compares `Initiator` with `FetchInitiator.Script` to mean "script asked
for this" now misses `XMLHttpRequest`; compare against `FetchInitiator.Host` for the negative, or name the new
member. An observer that keeps every `OnData` chunk now keeps an `XMLHttpRequest`'s body too, which is bytes it
was not being charged for before.

### 4.120 An event dispatch a host starts runs the microtask checkpoint between listeners ([#3668](https://github.com/sebastienros/jint/issues/3668))

WebIDL invokes an event listener through *call a user object's operation*, which runs HTML's [clean up after
running script](https://html.spec.whatwg.org/multipage/webappapis.html#clean-up-after-running-script) — a
**microtask checkpoint** whenever the callback returns to an empty JavaScript execution context stack. Jint
performed none, so a promise reaction an event listener queued ran after every remaining listener of that
dispatch, and after every further event fired from the same job. It now runs where a browser runs it.

**What decides is the stack, not the API.** A dispatch a script started has that script on the stack, so
nothing changes for it; a dispatch entered from a task — an event-loop job, or a host calling straight into
`dispatchEvent` — is checkpointed.

```csharp
var engine = new Engine(options => options.UseWebApis(WebApiFeatures.Events));
engine.Execute("""
    globalThis.target = new EventTarget();
    target.addEventListener('ping', () => { log('first'); Promise.resolve().then(() => log('microtask')); });
    target.addEventListener('ping', () => log('second'));
    """);

// A host dispatch: no script on the stack.
engine.Call(engine.Evaluate("EventTarget.prototype.dispatchEvent"), engine.GetValue("target"),
    [engine.Evaluate("new Event('ping')")]);
// 5.0: first, second — and "microtask" only on the next drain.
// 5.x: first, microtask, second — the reaction runs before dispatchEvent returns.

// A script dispatch: unchanged in both.
engine.Execute("target.dispatchEvent(new Event('ping'))");   // first, second, microtask
```

The same checkpoint is what now separates two events fired from one job, so an `XMLHttpRequest`'s `load` and
`loadend` and a `FileReader`'s `load` and `loadend` order the way a browser orders them, and each
`requestAnimationFrame` callback of one frame returns to a checkpoint of its own. It runs the promise
reactions at the head of the job queue and stops at anything else, so a `queueMicrotask` callback and a task
queued behind one still wait for the turn's own drain, exactly as before.

**What could break:** a host that dispatches events itself and relied on every listener of one dispatch
running before any promise reaction the first one queued. There is no switch: a reaction now runs inside
`dispatchEvent`, which is what the standard requires. A host that needs the old grouping has to queue the
work it wants deferred as a task rather than as a promise reaction — `engine.Tasks.Post`, or a `setTimeout`
on an engine with `WebApiFeatures.Timers`.
### 4.121 Stepping crosses an implicit derived constructor instead of stopping inside it ([#3616](https://github.com/sebastienros/jint/issues/3616))

A derived class that declares no constructor runs `constructor(...args) { super(...args); }` from an abstract
syntax tree Jint parses once, at type initialization, out of a source string no host ever handed it. The
debugger stepped through that body like any other, so a step into `new Derived()` stopped twice at positions
whose `DebugInformation.Location` named a source no editor can open, and which
`DebugHandler.GetStepLocations(program)` could not report because they are in no program:

```js
class Base { constructor() { this.x = 1; } }
class Derived extends Base { }
new Derived();
// 5.0:  step, step at SourceFile null - then this.x = 1
// 5.x:  straight to this.x = 1
```

The synthesized body is now transparent to the step lane, the way the empty constructor a *base* class with
no constructor borrows already was: neither its statement nor its return point raises a pause. The base
constructor's own body is stepped into exactly as before, which is where a browser's debugger lands too.

**What could break:** a `Step` handler that counted pauses, or one written around the two locations with no
source. Nothing else moves: the frames, the call stack and every location inside a program are unchanged, and
the set `GetStepLocations` reports is now exactly the set a `StepMode.Into` run pauses at for such a class.

### 4.122 An unhandled rejection is reported at the microtask checkpoint, not where it was rejected ([#3711](https://github.com/sebastienros/jint/issues/3711))

`Engine.Tasks.PromiseRejectionTracker`, `Options.WebApi.Diagnostics.Sink` and the `unhandledrejection` /
`rejectionhandled` global events all fired the instant `HostPromiseRejectionTracker` was called. A promise
that is *already rejected* when script gets hold of it was therefore announced before the caller could attach
anything, so the shape every API returning a rejected promise is used in — `fetch()` on a refused URL,
`Response.json()` on a used body, `import()` of a missing module, `customElements.whenDefined('bad name')` —
raised an unhandled rejection followed a moment later by a handled one.

They now arrive at HTML's cadence: a rejection joins the *about-to-be-notified rejected promises* list, and
the report is read from the microtask checkpoint that ends the job it happened in, over the promises that are
**still** unhandled at it.

```csharp
engine.Tasks.PromiseRejectionTracker += (_, args) => Console.WriteLine(args.Operation);

// 5.0: "Reject" then "Handle".   5.x: nothing at all — a browser reports nothing here either.
engine.Execute("Promise.reject(new Error('x')).catch(() => {});");

// 5.0: "Reject".                 5.x: "Reject", at the end of the Execute rather than at the semicolon.
engine.Execute("globalThis.p = Promise.reject(new Error('x'));");

// 5.0: "Handle".                 5.x: "Handle" — unchanged, the handler arrives in a later turn.
engine.Execute("p.catch(() => {});");
```

**What could break:** a host that counts `Reject` operations sees fewer of them, because a rejection handled
in the same turn is no longer counted at all; one that pairs a `Reject` with its `Handle` finds the pairs it
was cancelling out are gone rather than balanced. A report is no longer synchronous with the statement that
rejected, so a host asserting one *during* the script that caused it has to look after the entry returns
instead — `Execute`, `Evaluate` and `Tasks.ProcessTasks()` all reach a checkpoint before returning, and so
does an `Invoke` or a `Call` that runs no jobs at all. `preventDefault()` on `unhandledrejection` now has an
effect beyond cancelling the event: it is HTML's *notHandled*, so a handler attached later raises no
`rejectionhandled`. The `DiagnosticsSink` is told either way, as it always was.

There is no option that restores the old timing. A host that wants the report where the rejection happened
can subscribe to `PromiseRejectionTracker` and read `Operation`, which still names the two
`HostPromiseRejectionTracker` operations — what changed is *when* the event is raised, not what it carries.
### 4.123 An error is rendered without running its `name` or `message` accessor ([#3598](https://github.com/sebastienros/jint/issues/3598))

`console.log(err)` and `console.error(err)` rendered an error through `Error.prototype.toString`, which is
`Get("name")` plus `Get("message")`. Both are configurable on every error and definable on any subclass, so a
script-defined accessor ran from a log statement — and a throwing one erupted out of it. That is the hole
[#3316](https://github.com/sebastienros/jint/issues/3316) closed for a `Proxy`, left open for the value a
console is handed most often.

The console now reads both as descriptors, the way `Jint.Diagnostics.ValueInspector` already did: an own data
property first, then the prototype chain for *data* properties only, and an accessor anywhere on the walk is
treated as absent rather than called. A refused `name` falls back to the error's constructor name and then to
`Error`; a refused `message` is simply absent.

```js
class Bad extends Error { get name() { throw new Error('name ran'); } }

// 5.0: throws "name ran" out of the console.log call.
// 5.x: prints "Bad: boom".
console.log(new Bad('boom'));
```

A `DOMException` keeps its text in both renderers, which is the half that is *not* a refusal: its `name` and
`message` are WebIDL prototype accessors by design, so they are answered from the instance's slots. That is a
change to `ValueInspector.Describe` as well — `new DOMException('aborted', 'AbortError')` described as
`DOMException` and now describes as `AbortError: aborted`.

**What could break:** an error whose `name` or `message` is a script-defined accessor no longer renders as
that accessor's value — in a console line, in a `console.table` cell, in `%o`/`%O`/`console.dir`, and in a
`ValueDescription.Description`. Nothing changes for an ordinary error, including one built by a subclass that
sets `this.name` in its constructor, because that is an own data property. A host that wants the accessor's
value calls it itself and logs the string.

### 4.124 An array parameter is chosen by the elements it holds, and a failing element declines ([#3754](https://github.com/sebastienros/jint/issues/3754))

A `params` call bundles its trailing arguments into one JavaScript array before overload resolution runs, so
candidates differing only in the element type of an array or collection parameter were rated by a single rule
— "is an array, wants an array" — that answered the same number for every one of them. The element type was
never consulted, the converter probe below that rule (§4.33) was never reached, and declaration order decided.

```csharp
public sealed class MathHost
{
    public CDecimal Add(params CDecimal[] args) => …;
    public CInteger Add(params CInteger[] args) => …;
    public CLong    Add(params CLong[] args)    => …;
}

public sealed class Host
{
    public string Join(params string[] values) => string.Concat(values);
    public string Join(params int[] values)    => Sum(values).ToString();
}
```

```js
// 5.0                                                        5.x
math.Add(a, b);   // System.InvalidCastException              the CInteger overload
h.Join(1, 2);     // "12" — the string overload               "3" — the int overload
math.Add('text'); // System.InvalidCastException              TypeError: No public methods…
```

Up to the first eight elements are now rated against the parameter's element type, and the parameter scores
the base it always did plus its **worst** element, so an exact-typed array answers exactly what it answered
before and a long array cannot outweigh the parameters beside it. An element no conversion can produce makes
the whole candidate unbindable, which is the same rule §4.33 applies one level up: the last word belongs to
the converter that will actually perform the conversion. An **empty** array is deliberately unchanged — there
is no element to read, the candidates are genuinely indistinguishable, and today's declaration-order answer
stands.

Two element types are carved out and keep the flat score: `object` and `JsValue` — that is, anything a
`JsValue` is already assignable to. `params object[]` and `params JsValue[]` are what a host writes for
"anything", and rating their elements would rank them below whatever scalar overload sits beside them.

The second half is in the converter. `DefaultTypeConverter.TryConvert` converted the *parts* of a composite —
a `List<T>` or `Collection<T>` item, a `T[]` element, a target dictionary's value, a member of a POCO built
from a dictionary — through the public, throwing `Convert`, whatever its own frame had been asked. So a method
documented as returning `false` threw a CLR exception, which is not something the candidate loop in
`MethodInfoFunction.Call` can move on from: it tries candidates in score order and declines its way to the
next, and an exception ended the call instead of the candidate. Those five sites now honour the flag their
frame was called with.

**What could break.** Three things, all of them narrow.

A host API overloaded on the element type of an array or collection parameter now selects by that element
type, so a call that previously reached the first-declared overload — and either answered from it or died
converting to it — reaches the one the arguments actually fit. There is no switch that restores the old
selection.

`DefaultTypeConverter.TryConvert` returns `false` for a composite with an unconvertible part where it used to
throw. `Convert` is unchanged and still throws the very same exception for the very same input, so code that
wanted the exception asks for it by name. A subclass overriding `TryConvert` is now also consulted for the
*parts* of a composite, which it was not before — it was consulted only for the composite as a whole, the
parts going through the base `Convert`.

An overloaded call whose arguments no candidate accepts now raises the ordinary catchable interop resolution
error rather than whatever the first candidate's conversion threw, and the CLR exception's detail is no longer
in the message. The argument and candidate types are, once the host asks:

```csharp
var engine = new Engine(options => options.Interop.ExposeDetailedResolutionErrors = true);
```

### 4.125 Every request the engine makes carries a `User-Agent` ([#3720](https://github.com/sebastienros/jint/issues/3720))

`fetch`, `XMLHttpRequest`, an `EventSource` stream and a `WebSocket`'s opening handshake sent no
`User-Agent` header at all, while `navigator.userAgent` answered `Jint/<version>` — so an engine said one
thing to script and nothing on the wire. They now send that same token, which is what
[HTTP-network-or-cache fetch](https://fetch.spec.whatwg.org/#concept-http-network-or-cache-fetch) asks a
user agent to append when the request's own header list does not contain one.

```csharp
var engine = new Engine(options => options.UseFetch(fetch =>
{
    // 5.0: no User-Agent header was sent.
    // 5.x: "Jint/<version>", the string navigator.userAgent answers.
    fetch.UserAgent = "MyApp/2.1";   // or null / "" to send none at all
}));
```

`navigator.userAgent` is unchanged and still not configurable: this names what a *request* carries. A
request that sets `User-Agent` itself still wins, because the standard's own condition is "does not contain".

**What could break:** a server or a test double that asserts on the exact set of request headers, and a
host that deliberately made anonymous requests. `fetch.UserAgent = null` restores the 4.16 behaviour for
every lane at once.

### 4.126 A `FetchObserver` sees an `EventSource` stream ([#3621](https://github.com/sebastienros/jint/issues/3621))

`EventSource` reached the same transport every other request does and was reported to
`Options.WebApi.Fetch.Observer` not at all, so a host watching its engine's network saw every `fetch` and
every `XMLHttpRequest` and nothing of a stream. It is now reported like anything else: the request under the
new `FetchInitiator.EventSource`, the response, every chunk through `OnData` as it comes off the wire, and
one terminal call.

```csharp
public override ValueTask<FetchInterception?> OnRequestAsync(ObservedFetchRequest request, CancellationToken token)
{
    // 5.0: never called for an EventSource.
    // 5.x: called per connection, with Initiator == FetchInitiator.EventSource.
    return new((FetchInterception?) null);
}
```

**Each connection is its own request.** A reconnect has an identifier of its own, so an observer that keys
state on `FetchRequestId` sees one request end and another begin rather than a single long-lived one. The
terminal call is `OnCompleted` for a stream the server ended and `OnFailed` for everything else — a refusal
before the transport, a network error, and `close()`, which reports `"The event stream was closed."`.

**What could break:** an observer that counts requests, or one that keeps every `OnData` chunk, now sees a
lane it did not before — a long-lived stream at that, so an observer that buffers bodies without a bound of
its own is the one to look at. The enum's own documentation already said new members may appear and that a
`switch` over it wants a default arm.

### 4.127 `navigator.userAgent` is the host's to name ([#3655](https://github.com/sebastienros/jint/issues/3655))

`navigator.userAgent` was a fixed `Jint/<version>` with no way to change it. It is now
`Options.WebApi.Navigator.UserAgent`, read when the engine is built, and `Engine.WebApi.UserAgent`, which
moves it on an engine that already exists. **The default is unchanged**, so an engine that names neither
reports exactly what it reported before and nothing has to be done to migrate.

What a host that wants its own string writes:

```csharp
var engine = new Engine(options =>
{
    options.UseWebApis();
    options.WebApi.Navigator.UserAgent = "Mozilla/5.0 (compatible; MyHost/1.0)";
});
```

`null` and `""` both mean the default. `Options.WebApi.Fetch.UserAgent` ([§4.125](#4-125-every-request-the-engine-makes-carries-a-user-agent-3720))
is the other half — what a request carries — and a host that names one usually wants to name both.

### 4.128 A `FetchObserver` can answer a response, not only watch one ([#3701](https://github.com/sebastienros/jint/issues/3701))

`FetchObserver.OnResponse` was a notification. It still is, and it still fires exactly where it did — what is
new beside it is `OnResponseAsync`, which is *asked* about the response that ends the chain and may
substitute it, rewrite its status line and headers, or fail the request:

```csharp
public override ValueTask<FetchResponseInterception?> OnResponseAsync(
    ObservedFetchResponse response,
    CancellationToken cancellationToken)
{
    // null - deliver it as it came off the wire, which is what the default does.
    return new(response.Status == 500
        ? FetchResponseInterception.Fulfill(200, body: new ReadOnlyMemory<byte>("ok"u8.ToArray()))
        : null);
}
```

Nothing has to be done to migrate: the default answers `null`, so an observer that only overrode
`OnResponse` behaves exactly as before. **One ordering detail is new** for an observer that asserts on the
callback sequence: the ask arrives before the notification of the same response, so a recorder that logs
both now sees two entries for the final response where it saw one.

`FetchObserver` remains a preview surface (`JINT0002`).

### 4.129 A host can watch a `WebSocket`'s handshakes ([#3701](https://github.com/sebastienros/jint/issues/3701))

A socket was the one network lane nothing could observe. `Options.WebApi.Fetch.WebSocketObserver` takes a
`WebSocketObserver`, which is told four things about every socket the engine opens: it was created, its
opening handshake is going out, the server answered one, and it closed.

```csharp
options.WebApi.Fetch.WebSocketObserver = new MyObserver();   // JINT0002, a preview surface
```

Nothing has to be done to migrate: the default is `null`, and an engine that sets none behaves exactly as
before — including not asking `ClientWebSocket` to keep the handshake's response details, which is a cost
only an observed socket pays.

**It is deliberately not a callback on `FetchObserver`.** A socket's handshake never reaches the fetch
transport, so there is no hop to intercept and nothing to substitute; and it carries a `WebSocketId` rather
than a `FetchRequestId`, because a socket counted as an outstanding request would leave a host waiting for a
network that never goes quiet.

### 4.130 `EventSource` resolves a relative URL against `BaseUrl` ([#3701](https://github.com/sebastienros/jint/issues/3701))

`new EventSource('/events')` used to throw a `SyntaxError` on every engine, because the constructor parsed
its URL with no base while `Request` and `WebSocket` both parsed theirs against
`Options.WebApi.Fetch.BaseUrl`. It now reads that base too, which is the standard's *"relative to settings"*
and what makes one relative URL mean the same thing to all three interfaces.

```csharp
options.WebApi.Fetch.BaseUrl = new Uri("https://example.org/pages/one.html");
// new EventSource('../stream')  ->  https://example.org/stream
```

**An engine that sets no `BaseUrl` is unchanged**: with nothing to resolve against, a relative URL is still
a `SyntaxError` rather than a request to a host nobody named. The only scripts affected are ones that were
throwing.

### 4.131 Browser task budgets no longer cover an entire queue drain

`Jint.Browser` applies `BrowserOptions.MaxTaskDuration` and `MemoryLimit` to each queued task and its complete
microtask checkpoint, rather than to all the work available to one pump. Separately queued timer callbacks,
observer/rendering tasks and CDP commands receive separate allowances; the default time budget remains five
seconds. An expensive prior command no longer interrupts a later promise reaction just because both were
available together. Recursive promise and `queueMicrotask` chains cannot renew their task's budget.

Browser engines run a task's microtasks before the next queued task, even when that next task arrived first.
Page, parser and worker pumps return between tasks. Ordinary `Engine.Tasks.ProcessTasks` hosts keep their
existing FIFO and host-owned constraint-reset behavior. The DevTools running-mode dispatcher now answers one
command per posted job; paused debugging remains inline in the suspended command. No public API was added.

### 4.132 A `FetchObserver` can answer an authentication challenge ([#3828](https://github.com/sebastienros/jint/issues/3828))

A `401` carrying a `WWW-Authenticate` used to be delivered and nothing else. `FetchObserver` grows a third
ask beside `OnRequestAsync` and `OnResponseAsync`:

```csharp
public override ValueTask<FetchAuthDecision?> OnAuthRequiredAsync(
    ObservedFetchAuthChallenge challenge,
    CancellationToken cancellationToken)
    => new(challenge.CanProvideCredentials
        ? FetchAuthDecision.ProvideCredentials("ada", "l0velace")   // sends the hop again
        : null);                                                    // delivers the 401
```

Nothing has to be done to migrate: the default answers `null`, and an engine whose observer does not override
it behaves exactly as before.

**Only `Basic` can be answered**, and `CanProvideCredentials` says so before the decision is made. `Digest`
needs a nonce exchange and `Negotiate` and `NTLM` a handshake bound to the connection; a transport that hands
the socket back after every response holds neither. Every scheme is still *reported*, because being asked is
how an observer tells "unsupported" from "never challenged" — and credentials offered for one that cannot be
answered are refused rather than quietly dropped.

**One retry per request.** An observer has one credential to offer, so a challenge on the retry is delivered
rather than asked about again. The retry is not a redirect and spends none of `MaxRedirects`, and the
`Authorization` header it carries is dropped if a later redirect crosses to another origin, which is the Fetch
Standard's own rule.

A credential retry requires a replayable request body. A `ReadableStream` upload fails as a network error
before a second request is sent. Quoted authentication realms preserve commas and unescape quoted pairs.

**A `407` is not reported.** The proxy belongs to the `HttpClient` the host supplied, so a challenge's
`Source` is always `Server`.

Over the protocol this is `Fetch.enable`'s `handleAuthRequests`, the `Fetch.authRequired` event and
`Fetch.continueWithAuth` — which both Puppeteer and Playwright send unconditionally whenever they intercept,
and which used to be accepted and do nothing.

### 4.133 A host array-like can put `length` on its prototype ([#3813](https://github.com/sebastienros/jint/issues/3813))

`ArrayLikeObject` now has a protected `OwnsLength` switch. Its default is `true`, preserving the existing
own, non-writable `length` property for every current host subclass. A WebIDL-style host may override it with
`false` and supply a numeric `length` accessor on its prototype instead:

```csharp
protected override bool OwnsLength => false;
```

When opted out, `hasOwnProperty('length')` answers `false`, and array generics, iteration and JSON
serialization read the prototype accessor through JavaScript `[[Get]]`. The host must install the accessor;
without one those operations observe length zero. Jint's DOM collection wrappers opt out, matching browser
prototype placement and making a redefined `NodeList.prototype.length` visible to every consuming lane.

### 4.134 Lazy Web API globals keep their owning realm ([#3916](https://github.com/sebastienros/jint/issues/3916))

A host callback running in a `ShadowRealm` can read a captured reference to the principal global object.
If that is the first read of a Web API global such as `Response`, `Event` or `DOMException`, it now
materializes the principal realm's constructor. Previously it could permanently install the reader's
shadow-realm constructor on the principal global, with the wrong `Function.prototype` identity. The same
rule applies after restoring a snapshot taken before materialization.

No host code change is needed. Web APIs remain opt-in and installed only on the principal global;
`ShadowRealm` receives no additional globals, and host-provided lazy factories keep their existing behavior.

### 4.135 Realm construction restores the caller after failure or nesting ([#3917](https://github.com/sebastienros/jint/issues/3917))

A `Host` subclass that creates an additional realm through `base.CreateRealm()` can throw from
`CreateIntrinsics` or `CreateGlobalObject` without leaving the engine pointed at the incomplete realm.
If a factory creates another realm, completing or catching a failure from that inner construction restores
the outer construction realm before the factory continues. Previously an inner success cleared that state,
and a failure could leave the failed realm active.

No host code change is needed. This restores temporary construction state; it does not add a public
realm scope, change execution budgets, or roll back host-owned objects created before a factory threw.

### 4.136 Host array-likes can use WebIDL assignment semantics ([#3929](https://github.com/sebastienros/jint/issues/3929))

`ArrayLikeObject` adds the protected `IgnoreNamedPropertiesInSet` switch, defaulting to `false`. Existing
host subclasses retain ordinary assignment semantics: an inherited read-only projected name prevents an
assignment from creating an own property on the receiver. WebIDL-style hosts can opt in:

```csharp
protected override bool IgnoreNamedPropertiesInSet => true;
```

The opt-in skips the projected named getter when assignment selects its descriptor. An object created with
`Object.create(collection)` can therefore assign its own property over a projected name. Reads remain live,
indexed properties retain their descriptors, and ordinary stored properties and prototype setters still
participate. Assignment to the collection itself still uses its property-definition rules; a read-only
projected name cannot be replaced. A named setter still handles writes to the collection first.

Jint's `HTMLCollection` wrappers opt in, matching WebIDL's legacy-platform-object `[[Set]]` algorithm.

### 4.137 An `await` or `yield` inside an optional chain or a computed member access no longer replays the body ([#4086](https://github.com/sebastienros/jint/issues/4086))

Jint resumes an async function or a generator by replaying its body and fast-forwarding to the statement it
suspended at. `await` and `yield` suspend by handing back plain `undefined`, and the member access around one
turned that into an internal placeholder that every consumer is supposed to recognise before reading. Several
did not, and reading it raised a `TypeError` *while the frame was still suspended* — swallowed on the async
side, so nothing reached the host, but it wiped the recorded resume position on the way out and the resume
started again from the first statement. Every un-awaited side effect before the suspension therefore ran once
more per suspension point:

```js
var log = [];
const h = { M: async function () { return { P: async function () { return { DATA: 0.05 }; } }; } };
const s = {};
async function m() {
    log.push("pre");
    s.r = (await (await h?.M())?.P())?.DATA;
    log.push("post");
}

// 4.16.x / earlier 5.0: log is 'pre,pre,pre,post' - one extra 'pre' per suspension point
// 5.x:                  log is 'pre,post'
```

With the re-entrancy guard embedders usually write, the replay is not merely duplicated but fatal: the second
pass takes the early return, so the assignment never happens and everything after it is skipped
(`r=undefined log=pre,guard`).

The optional chain is not the only trigger. Any *computed* member access on an awaited or yielded value —
`(await p)[0]`, `(await p)[k]` — reaches the same lane, as do `typeof (await p).x`, `delete (await p).x`,
`(await p).x++`, `(await p).x = 1`, `(await p).x += 1`, `({ q: (await p).a } = src)` and
`for ((await p).a of it)`. Two of those were wrong answers rather than duplicated side effects:
`(await p).x = 1` rejected the function's promise with `TypeError: Cannot convert undefined or null to
object`, and `o[await k] = 1` assigned to the literal key `"undefined"` instead of to the awaited one. In a
generator nothing swallowed the `TypeError`, so these shapes threw straight out of `next()`.

Plain `.` member access on an awaited value was never affected, and neither was an `await` in a call's
arguments.

### 4.138 `Intl.Locale.prototype.getWeekInfo` reads the region the specification picks ([#4159](https://github.com/sebastienros/jint/issues/4159))

`getWeekInfo` read CLDR's week data for the tag's region subtag and nothing else, so a tag without one got
the world's week and the `-u-rg-` and `-u-sd-` keywords were ignored. It now picks the region the way
[RegionPreference](https://tc39.es/ecma402/#sec-regionpreference) does: a `-u-rg-` override CLDR has week
data for, then the region subtag, then a `-u-sd-` subdivision's region, then the region Add Likely Subtags
supplies, then `001`.

```js
// 4.16.x / earlier 5.0
new Intl.Locale('en').getWeekInfo().firstDay;                // 1
new Intl.Locale('en-US-u-rg-gbzzzz').getWeekInfo().firstDay; // 7

// 5.x
new Intl.Locale('en').getWeekInfo().firstDay;                // 7 - "en" is likely "en-US"
new Intl.Locale('en-US-u-rg-gbzzzz').getWeekInfo().firstDay; // 1 - the override names Great Britain
```

`DefaultCldrProvider.GetWeekInfo` answers the script, so it makes the same choice. A provider overriding
`GetWeekInfo` still receives the whole tag, keywords included, and its answer is used as it is; one that
returns `null` falls back to the embedded data, now read for the same region.

### 4.139 `Intl.Locale`'s hour cycles and calendars read CLDR 48.2 for the region the specification picks ([#4159](https://github.com/sebastienros/jint/issues/4159))

The rest of what [4.138](#4-138-intl-locale-prototype-getweekinfo-reads-the-region-the-specification-picks-4159)
began. [HourCyclesOfLocale](https://tc39.es/ecma402/#sec-hourcyclesoflocale) and
[CalendarsOfLocale](https://tc39.es/ecma402/#sec-calendarsoflocale) read their data for the region
[RegionPreference](https://tc39.es/ecma402/#sec-regionpreference) picks, and neither did:

- **`getHourCycles`** answered one cycle, read off the .NET culture's short time pattern, so it could list no
  more than one, depended on the machine's globalization data, and never saw `-u-rg-` or `-u-sd-`. It now
  reads CLDR's `timeData`: the language joined to the region first where CLDR keys an entry that way
  (`fr_CA`, `en_001`), then the region, with a `-u-rg-` override CLDR has time data for tried ahead of both.
  Each answer is CLDR's preferred cycle followed by the others it allows, and a region CLDR has no time data
  for answers `["h23"]`, the specification's fallback.
- **`getCalendars`** answered `["gregory"]` for every locale that carried no calendar of its own. It now
  reads CLDR's `calendarPreferenceData` for the same region, keeping only the calendars Jint can format in:
  `islamic` and `islamic-rgsa` are left out unless a host `ICalendarProvider` claims them.

```js
// 4.16.x / earlier 5.0
new Intl.Locale('en-US').getHourCycles();             // ["h12"]
new Intl.Locale('ja-JP').getHourCycles();             // ["h23"]
new Intl.Locale('es-MX').getHourCycles();             // ["h23"] - the culture's short time pattern
new Intl.Locale('en-US-u-rg-gbzzzz').getHourCycles(); // ["h12"]
new Intl.Locale('th').getCalendars();                 // ["gregory"]
new Intl.Locale('ar-SA').getCalendars();              // ["gregory"]

// 5.x
new Intl.Locale('en-US').getHourCycles();             // ["h12", "h23"]
new Intl.Locale('ja-JP').getHourCycles();             // ["h23", "h11", "h12"]
new Intl.Locale('es-MX').getHourCycles();             // ["h12", "h23"]
new Intl.Locale('en-US-u-rg-gbzzzz').getHourCycles(); // ["h23", "h12"]
new Intl.Locale('th').getCalendars();                 // ["buddhist", "gregory"]
new Intl.Locale('ar-SA').getCalendars();              // ["gregory", "islamic-umalqura"]
```

Every region table Jint embeds is CLDR 48.2's now — the new time data, the calendar preferences and the week
data — and that moves two answers the new code does not touch:

```js
// earlier 5.0
new Intl.Locale('is-IS').getWeekInfo().firstDay;             // 1
new Intl.DateTimeFormat('ar-SA').resolvedOptions().calendar; // "islamic-umalqura" (4.16.x: "islamic")

// 5.x
new Intl.Locale('is-IS').getWeekInfo().firstDay;             // 7 - CLDR 48 starts Iceland's week on Sunday
new Intl.DateTimeFormat('ar-SA').resolvedOptions().calendar; // "gregory" - CLDR 46 put gregorian first for SA
```

The second amends [4.47](#4-47-intl-datetimeformat-s-calendar-default-comes-from-the-cldr-provider-3457):
`ar-SA` formats Gregorian dates unless it asks for another calendar. `DefaultCldrProvider.GetWeekInfo` and
`GetDefaultCalendar` answer the same way when a host calls them.

**Hosts.** Both lists are read from the data Jint embeds. When this landed `ICldrProvider` had no member for
either, so a provider overriding `GetDefaultCalendar` moved `Intl.DateTimeFormat`'s default calendar and not
`getCalendars()`. [4.145](#4-145-icldrprovider-answers-the-hour-cycles-and-calendars-intl-locale-lists-4178)
added `GetHourCycles` and `GetCalendars`, which `DefaultCldrProvider` answers from these tables, as it answers
`GetDefaultCalendar`: with it the first calendar listed is the one the formatter defaults to, and a provider that
overrides `GetDefaultCalendar` alone can still see the two disagree. `Intl.DateTimeFormat`'s default *hour cycle*
reads `timeData` too, since
[4.141](#4-141-intl-datetimeformat-defaults-to-the-hour-cycle-cldr-prefers-for-the-locale-s-region-4179), so
`resolvedOptions().hourCycle` is `getHourCycles()[0]`.

**What could break:** `getHourCycles()` returns more than one cycle for almost every locale, and its first
element moved where the .NET culture's short time pattern disagreed with CLDR — on the machine this was
measured on, 26 of 605 cultures, all from `h23` to `h12`, most of them Latin American Spanish. `getCalendars()`
lists more than `gregory` wherever CLDR does (156 of the same 605). `is-IS` starts its week on Sunday, and
`ar-SA` defaults to `gregory`. To keep the Umm al-Qura calendar for `ar-SA`, ask for it —
`new Intl.DateTimeFormat('ar-SA-u-ca-islamic-umalqura')` — or answer it for the whole engine:

```c#
sealed class UmmAlQuraForSaudiArabia : DefaultCldrProvider
{
    public override string? GetDefaultCalendar(string locale)
        => locale == "ar-SA" ? "islamic-umalqura" : base.GetDefaultCalendar(locale);
}
```

### 4.140 A throw no longer reads `message`, and `JavaScriptException.Message` runs no script ([#4186](https://github.com/sebastienros/jint/pull/4186))

When a throw left a function, generator or `eval` body, the `JavaScriptException` the engine re-raised to carry
it read the thrown value's `message` through `[[Get]]` for its CLR message — twice for every frame the throw
unwound through. A `message` getter or a proxy's `get` trap therefore ran on an ordinary `throw`, which reads
nothing, and one that threw replaced the value being thrown:

```js
let n = 0;
const e = new Error();
Object.defineProperty(e, 'message', { get() { n++; return 'x'; } });
function f() { throw e; }
try { f(); } catch {}

// 4.16.x / earlier 5.0: n is 2, and 8 through four frames
// 5.x:                  n is 0
```

`Message` is now read from descriptors alone. It is unchanged for an ordinary error, whose `message` is a data
property on it or on its prototype chain; for a thrown primitive; for an object with no `message` anywhere on
its chain, which still reads `undefined`; for a `DOMException`, answered from its own slot; and for a wrapped CLR
object, whose `Message` member is still read.

**What could break:** `Message` is empty wherever only running script could produce it.

| Thrown | `Message` before | `Message` after |
| --- | --- | --- |
| an error whose `message` is a getter — its own, or a subclass's `get message()` | the getter's result | `""` |
| a proxy, or an object with a proxy on its prototype chain | what the `get` trap returned | `""` |
| an object whose `message` is itself an object | that object's `toString()`, or a debug rendering (`(2)[]` for an array) | `""` |
| a revoked proxy, passed to `new JavaScriptException(value)` | the constructor threw the proxy's `TypeError` | `""` |

`ToString()` and `GetJavaScriptErrorString()` then start `Error` without the `: message` part, and an uncaught
error's `ErrorEvent.message` is empty the same way. A host that wants the script's answer asks for it on the
engine's thread, knowing that this runs the getter:

```c#
var message = exception.Error is ObjectInstance error ? error.Get("message").ToString() : exception.Message;
```

### 4.141 `Intl.DateTimeFormat` defaults to the hour cycle CLDR prefers for the locale's region ([#4179](https://github.com/sebastienros/jint/issues/4179))

When neither `hourCycle`, `hour12` nor a `-u-hc-` keyword chose one, `Intl.DateTimeFormat` took its hour cycle
from a hard-coded list of languages: `de`, `fr`, `it`, `es`, `pt`, `nl`, `ru`, `pl`, `sv`, `da`, `nb` and `fi`
wrote a 24-hour clock, `ja` a 0-11 one, and every other language a 12-hour one. The locale data
[CreateDateTimeFormat](https://tc39.es/ecma402/#sec-createdatetimeformat) reads is now CLDR 48.2's `timeData`
for the region [RegionPreference](https://tc39.es/ecma402/#sec-regionpreference) picks, the table
[4.139](#4-139-intl-locale-s-hour-cycles-and-calendars-read-cldr-48-2-for-the-region-the-specification-picks-4159)
gave `getHourCycles`. So `resolvedOptions().hourCycle` is `getHourCycles()[0]` of the resolved locale, and
`format`, `formatToParts` and `timeStyle` write that cycle:

```js
const date = new Date(Date.UTC(2024, 0, 15, 15, 7));
const hm = { hour: 'numeric', minute: 'numeric', timeZone: 'UTC' };

// 4.16.x / earlier 5.0
new Intl.DateTimeFormat('en-GB', hm).format(date);          // "3:07 pm"
new Intl.DateTimeFormat('ja-JP', hm).format(date);          // "3:07 午後"
new Intl.DateTimeFormat('es-MX', hm).format(date);          // "15:07"
date.toLocaleTimeString('en-GB', { timeZone: 'UTC' });      // "3:07:00 pm"

// 5.x
new Intl.DateTimeFormat('en-GB', hm).format(date);          // "15:07"
new Intl.DateTimeFormat('ja-JP', hm).format(date);          // "15:07"
new Intl.DateTimeFormat('es-MX', hm).format(date);          // "3:07 p.m." (CLDR's designator, 4.142)
date.toLocaleTimeString('en-GB', { timeZone: 'UTC' });      // "15:07:00"
```

`hour12: true` resolves to the first 12-hour cycle the region allows and `hour12: false` to the first 24-hour
one. For every .NET culture that is the answer the list gave: `h11` for `ja-JP`, `h12` elsewhere, and `h23`.

**What could break:** measured over .NET 10's 605 specific cultures, 323 write their times on a different clock,
and `resolvedOptions()` reports `hourCycle` and `hour12` to match:

| Before | After | Cultures |
| --- | --- | --- |
| `h12` | `h23` | 292: `en-GB`, `en-IE`, `en-ZA`, `en-150` and 46 more `en-*`, `cs-CZ`, `tr-TR`, `uk-UA`, `he-IL`, `hu-HU`, `bg-BG`, `ro-RO`, `id-ID`, `vi-VN`, `th-TH`, `zh-Hans-CN`, `ca-*`, `sr-*`, `hr-*`, `bs-*`, `sw-*`, `ff-*`, and others |
| `h23` | `h12` | 30: `es-419`, `es-MX`, `es-US` and 19 more `es-*` (the rest of Latin America, and `es-PH`), `fr-DJ`, `fr-DZ`, `fr-MR`, `fr-SY`, `fr-TD`, `fr-TN`, `fr-VU`, `pt-MO` |
| `h11` | `h23` | `ja-JP` |

`Date.prototype.toLocaleString`, `toLocaleTimeString` and Temporal's `toLocaleString` construct an
`Intl.DateTimeFormat`, so they move with it — also when no locale is passed and `Options.Culture` (or the
current culture) supplies it. There is no engine-wide switch back; a script that depends on a clock asks for it,
and that is the one line to add at each call site:

```js
new Intl.DateTimeFormat('en-GB', { hour: 'numeric', minute: 'numeric', hourCycle: 'h12' }); // or hour12: true
date.toLocaleTimeString('es-MX', { hour12: false });
```

### 4.142 `Intl.DateTimeFormat` writes a component bag with the locale's CLDR pattern and names ([#4158](https://github.com/sebastienros/jint/issues/4158))

A bag of component options — `{ weekday: 'short', day: 'numeric', month: 'long' }` and the like, including the
defaults `Date.prototype.toLocaleString` and Temporal's `toLocaleString` fill in — was written by laying its fields out
in the order of the .NET culture's short date pattern, with fixed separators and .NET's names. It is now resolved the
way ICU resolves it ([BestFitFormatMatcher](https://tc39.es/ecma402/#sec-bestfitformatmatcher)): the locale's CLDR 48.2
`availableFormats` pattern nearest the request, missing fields appended through `appendItems`, a date and a time joined
with the `atTime` `dateTimeFormats`, and CLDR's month, weekday, era and am/pm names in the context the pattern asks
for. The output is what V8 writes:

```js
const date = new Date(Date.UTC(2022, 11, 24, 15, 7, 9));
const f = (locale, options) => new Intl.DateTimeFormat(locale, { timeZone: 'UTC', ...options }).format(date);

//                                                                4.16.x / earlier 5.0            5.x
f('de', { weekday: 'short', day: 'numeric', month: 'long' });    // "Sa 24 Dezember"               "Sa., 24. Dezember"
f('en', { weekday: 'short', day: 'numeric', month: 'long' });    // "Sat December 24"              "Sat, December 24"
f('en', { year: 'numeric', month: 'long' });                     // "December, 2022"               "December 2022"
f('ja', { year: 'numeric', month: 'long', day: 'numeric' });     // "2022 12月 24"                 "2022年12月24日"
f('ko', { year: 'numeric', month: 'numeric', day: 'numeric' });  // "2022. 12. 24"                 "2022. 12. 24."
f('de', { era: 'short', year: 'numeric' });                      // "2022 AD"                      "2022 n. Chr."
f('en', { year: 'numeric', month: 'long', day: 'numeric', hour: 'numeric', minute: 'numeric' });
                                                                 // "December 24, 2022, 3:07 PM"   "December 24, 2022 at 3:07 PM"
f('fr', { year: 'numeric', month: 'numeric', day: 'numeric', hour: 'numeric', minute: 'numeric', second: 'numeric' });
                                                                 // "24/12/2022, 15:07:09"         "24/12/2022 15:07:09"
f('en', { weekday: 'short', hour: 'numeric', minute: 'numeric' }); // "Sat, 3:07 PM"               "Sat 3:07 PM"
```

**What could break:**

- **The text of any component bag**, in any locale: the order of its fields, the punctuation between them, the joiner
  between a date and a time, and the names — format-context weekdays and months (`Sa.` beside a day where .NET has only
  the stand-alone `Sa`), localized eras where every locale wrote `AD`/`BC`, and CLDR's am/pm where .NET's differ
  (`es-MX` `p.m.`, `he` and `th` `PM`). `formatToParts()` changes the same way, and so does `formatRange()`, which
  4.143 moves onto CLDR's interval patterns.
- **`resolvedOptions()` reports the pattern that was chosen**, as
  [the specification](https://tc39.es/ecma402/#sec-intl.datetimeformat.prototype.resolvedoptions) requires, not the
  options that asked for it: `en-GB` `{ month: 'numeric', day: 'numeric' }` reports `'2-digit'` for both (it writes
  `24/12`), `ja` `{ month: 'long' }` reports `'numeric'` (`12月`), `de` `{ hour: 'numeric' }` reports `'2-digit'`
  (`15 Uhr`), and a numeric minute or second written with two digits reports `'2-digit'`. A 24-hour locale drops a
  `dayPeriod` it has no pattern for (`de` `{ hour: 'numeric', dayPeriod: 'short' }` writes `15 Uhr` and reports no
  `dayPeriod`).
- **A year of zero or less is written `1 - year`**, as
  [FormatDateTimePattern](https://tc39.es/ecma402/#sec-formatdatetimepattern) says, with or without an era: year 0 is
  `1` and the earliest time value's year, -271821, is `271822` (`new Date(-8.64e15).toLocaleDateString('en-US')` is
  `4/20/271822`, as in V8).
- **U+202F**, which CLDR writes in time patterns, is a plain space in `format()` and `formatToParts()` alike.
- **An `ICldrProvider`'s month, weekday, era and day-period names** now reach a component bag only where they differ
  from `DefaultCldrProvider.Instance`'s answer for the same arguments, and then in both the format and the stand-alone
  context. A provider that overrides nothing name-related — or delegates the names to the default, as a provider
  implementing the interface directly often does — used to have .NET's names written and now has CLDR's.
- `formatMatcher: 'basic'` is still accepted and still answered by the best-fit matcher; V8 does the same.

Not changed here: `dateStyle` and `timeStyle` (they moved onto CLDR too, in 4.144), the Chinese and Dangi calendars'
lane, and the other non-Gregorian calendars, which were written in the Gregorian patterns with their own year, month
and day until 4.154 gave them their own. The fractional-second separator is still the numbering system's (`.` for Latin digits) where ICU writes
the locale's decimal separator (`,` in `de`).

There is no switch back. A script that parses a formatted date should use `formatToParts()`; a host that needs
particular names supplies them through its `ICldrProvider`, and a script that needs a fixed shape builds the string
from `formatToParts()`.

### 4.143 `Intl.DateTimeFormat`'s `formatRange` writes a component bag with the locale's CLDR interval patterns ([#4158](https://github.com/sebastienros/jint/issues/4158))

`formatRange()` and `formatRangeToParts()` wrote a component bag's two dates in full and dropped the prefix and suffix
they shared, when those ended at something that looked like a separator, joining what was left with a fixed `" – "`.
They are now written the way ICU's `DateIntervalFormat` writes them, as V8 drives it
([PartitionDateTimeRangePattern](https://tc39.es/ecma402/#sec-partitiondatetimerangepattern)): the pattern CLDR 48.2's
`intervalFormats` has for the largest field in which the two dates differ, widened to the widths asked for; a date
and a time on one day as the date once and the time's interval; and any other range as the two whole dates in the
locale's `intervalFormatFallback`. Two dates that differ only in fields the format does not show are still written as
one date. The output is what V8 writes:

```js
const f = (locale, options, a, b) =>
  new Intl.DateTimeFormat(locale, { timeZone: 'UTC', ...options }).formatRange(new Date(a + 'Z'), new Date(b + 'Z'));

//                                                                             4.16.x / earlier 5.0        5.x
f('en', { month: 'short', day: 'numeric' }, '2022-12-24', '2022-12-27');      // "Dec 24 – Dec 27"           "Dec 24 – 27"
f('de', { month: 'short', day: 'numeric' }, '2022-12-24', '2022-12-27');      // "24 – 27. Dez."             "24.–27. Dez."
f('ja', { month: 'short', day: 'numeric' }, '2022-12-24', '2022-12-27');      // "12月24 – 12月27日"          "12/24～12/27"
f('en', { month: 'short', day: 'numeric' }, '2022-12-24', '2023-01-03');      // "Dec 24 – Jan 3"            "Dec 24, 2022 – Jan 3, 2023"
f('en', { day: 'numeric' }, '2022-12-24', '2023-01-03');                      // "24 – 3"                    "12/24/2022 – 1/3/2023"
f('en', { hour: 'numeric', minute: 'numeric' }, '2022-12-24T09:05', '2022-12-25T15:45');
                                                                              // "9:05 AM – 3:45 PM"         "12/24/2022, 9:05 AM – 12/25/2022, 3:45 PM"
f('en', { year: 'numeric', month: '2-digit', day: '2-digit' }, '2022-01-03', '2022-01-05');
                                                                              // "01/03/2022 – 01/05/2022"   "1/3/2022 – 1/5/2022"
f('en', { year: 'numeric', month: 'long', day: 'numeric', hour: 'numeric', minute: 'numeric' }, '2022-12-24T09:00', '2022-12-24T15:00');
                                                                              // "December 24, 2022 at 9:00 AM – 3:00 PM"
                                                                              //                             "December 24, 2022, 9:00 AM – 3:00 PM"
```

**What could break:**

- **The text of a component bag's range**, in any locale: where the dates are shared, the separator (`–`, `～`, `至`,
  `a el`, whatever the locale's pattern writes), and which fields are written at all — a field the dates differ in
  that the format does not show is written (the years of a `{ month, day }` range across a new year, the dates of a
  time range across days), and a date beside a time range is joined as CLDR's medium date and time are (`, ` in `en`
  where `format()` writes ` at `). The widths are CLDR's interval widths: a two-digit month or day asked for is written
  as the pattern writes it (`1/3/2022`), and so is a two-digit hour.
- **`formatRangeToParts()`'s parts and sources**: a field shared by both dates is one `shared` part (`Dec` in
  `Dec 24 – 27`), and the text between one date's fields belongs to that date.
- **CLDR's quirks, which V8 writes too**: a range's time zone name is the short one where the format writes the long
  one, and a `shortOffset` or `longOffset` zone is not written in a range at all.
- CLDR writes U+2009 THIN SPACE around the dash and U+202F before a day period; a range writes U+0020 for U+202F, as
  every lane does, and since 4.153 keeps the U+2009, as V8 does.
- A time value outside the years a .NET `DateTime` holds keeps its real year in every range, `dateStyle` and
  `timeStyle` included (`formatRange(-8.64e15, 8.64e15)` is `4/20/271822 BC – 9/13/275760 AD`).

Where V8 and the specification part, Jint follows the specification. Fractional seconds are compared at the digits the
format writes: `{ minute, second, fractionalSecondDigits: 1 }` writes two dates 1 ms apart as one date, where V8
writes `05:01.2 – 05:01.2`. And every `shared` part is the start date's: where CLDR's pattern writes a field of the end
date that ICU does not pair with the start's (`fa`'s stand-alone month before the dash and format month after it,
`sw`'s month written once after the second day), Jint reports it as `endRange`, which V8 reports as `shared`.

Not changed here: `dateStyle` and `timeStyle` ranges, which 4.153 moves onto the same interval patterns, and the
Chinese and Dangi calendars, which still drop the shared prefix and suffix of two whole dates. There is no switch back; a script that needs a fixed shape builds it from `formatToParts()` of each date.

### 4.144 `Intl.DateTimeFormat` writes `dateStyle` and `timeStyle` with the locale's CLDR patterns ([#4158](https://github.com/sebastienros/jint/issues/4158))

A `dateStyle` was written with the .NET culture's long or short date pattern — its weekday cut out for `long`, its
month shortened for `medium` — and a `timeStyle` with a fixed hour, minute, second, am/pm and zone, the two joined by
`", "`. Both now come from CLDR 48.2, the way ICU writes them
([DateTimeStyleFormat](https://tc39.es/ecma402/#sec-date-time-style-format)): the locale's `dateFormats` and
`timeFormats`, a date and a time joined with the `atTime` `dateTimeFormats` of the date's width, CLDR's names, and the
hour cycle the formatter resolved — where that is not the one the locale's time pattern is written in, the pattern is
matched again for the requested cycle, as V8 does. The output is what V8 writes:

```js
const date = new Date(Date.UTC(2022, 11, 24, 15, 7, 9));
const f = (locale, options) => new Intl.DateTimeFormat(locale, { timeZone: 'UTC', ...options }).format(date);

//                                                                      4.16.x / earlier 5.0                     5.x
f('de', { dateStyle: 'medium' });                                    // "24. Dez 2022"                           "24.12.2022"
f('de', { dateStyle: 'short' });                                     // "24.12.2022"                             "24.12.22"
f('en-GB', { dateStyle: 'short' });                                  // "24/12/22"                               "24/12/2022"
f('en', { dateStyle: 'full', timeStyle: 'short' });                  // "Saturday, December 24, 2022, 3:07 PM"   "Saturday, December 24, 2022 at 3:07 PM"
f('de', { dateStyle: 'long', timeStyle: 'short' });                  // "24. Dezember 2022, 15:07"               "24. Dezember 2022 um 15:07"
f('vi', { dateStyle: 'short', timeStyle: 'short' });                 // "24/12/2022, 15:07"                      "15:07 24/12/22"
f('ko', { timeStyle: 'medium' });                                    // "3:07:09 오후"                            "오후 3:07:09"
f('zh', { timeStyle: 'long' });                                      // "15:07:09 UTC"                           "UTC 15:07:09"
f('es-MX', { timeStyle: 'short' });                                  // "3:07 p. m."                             "3:07 p.m."
f('de', { timeStyle: 'short', hour12: true });                       // "3:07 PM"                                "03:07 PM"
f('ja', { dateStyle: 'long', timeStyle: 'long', hour12: true });     // "2022年12月24日, 3:07:09 午後 UTC"        "2022/12/24 午後3:07:09 UTC"
```

**What could break:**

- **The text of any `dateStyle` or `timeStyle`**, in any locale: field widths (`de` short writes a two-digit year,
  `en-GB` short a four-digit one, `de` medium a numeric month), the order of the fields (the Korean and Chinese
  day period and zone come first), the joiner between a date and a time (`at`, `um`, `à`, `a las`), and CLDR's names
  where .NET's differ (`es-MX` `p.m.`, `he` and `th` `PM`). `formatToParts()` changes the same way.
  `Date.prototype.toLocaleString`, `toLocaleDateString` and `toLocaleTimeString` with a style change with it.
- **A style in an hour cycle other than the locale's** — `hourCycle`, `hour12` or `-u-hc-` — is re-matched rather than
  having its hour relabelled, so its hour and am/pm follow the locale's pattern for that cycle (`de` `03:07 PM`), and a
  date written beside that time can take the locale's `availableFormats` shape rather than its `dateFormats` one
  (`ja` `2022/12/24` above), as in ICU.
- **Temporal values without all of a style's fields** are written with the format the matcher chooses for the fields
  they have, as [AdjustDateTimeStyleFormat](https://tc39.es/proposal-temporal/#sec-adjustdatetimestyleformat) says,
  rather than with the style's pattern with the other fields cut out: a `PlainYearMonth` under `de` `dateStyle: 'short'`
  writes `08/26` where it wrote `08.2026`, one under `ja` `dateStyle: 'full'` writes `2026/8` where it wrote `2026年8月`,
  and a `PlainMonthDay` under `de` short writes `27.08.`. A `PlainTime` or `PlainDateTime` under a `long` or `full`
  `timeStyle`, which writes a zone the value does not have, is re-matched the same way (`ja` `dateStyle: 'full'`
  with `timeStyle: 'full'` writes `2022/12/24土曜日 15:07:09`). A style with every field the value has is written as
  it is — a `PlainDate` under any `dateStyle`.
- **`formatRange()`** writes its two dates with the new patterns, and since 4.153 through the interval patterns 4.143
  gives a component bag (`de` `dateStyle: 'medium'` gives `24.–27.12.2022`).
- **An `ICldrProvider`'s names** reach a style under 4.142's rule: only where they differ from
  `DefaultCldrProvider.Instance`'s answer for the same arguments, and then in both contexts. Month and weekday names are
  no longer seeded into a .NET culture for any calendar but the Chinese and Dangi ones.

Not changed: `resolvedOptions()` of a style reports `dateStyle`, `timeStyle` and, beside a time, the hour cycle, never
the fields of the pattern, as [the specification](https://tc39.es/ecma402/#sec-intl.datetimeformat.prototype.resolvedoptions)
says. A zone is still named in English in every locale (`Coordinated Universal Time` where ICU writes `Koordinierte
Weltzeit`). The Chinese and Dangi calendars keep their lane, and the other non-Gregorian calendars were written in the
Gregorian patterns (a `buddhist` date had no `BE`) until 4.154.

### 4.145 `ICldrProvider` answers the hour cycles and calendars `Intl.Locale` lists ([#4178](https://github.com/sebastienros/jint/issues/4178))

`ICldrProvider` gains two members, the way `GetWeekInfo` answers `getWeekInfo`:

- `string[]? GetHourCycles(string locale)` answers `Intl.Locale.prototype.getHourCycles`, and the hour cycles
  `Intl.DateTimeFormat` resolves when only the locale decides: its default and the one `hour12` picks either way.
- `string[]? GetCalendars(string locale)` answers `Intl.Locale.prototype.getCalendars`.

`DefaultCldrProvider` implements both as `virtual` members answering from the CLDR 48.2 tables of
[4.139](#4-139-intl-locale-s-hour-cycles-and-calendars-read-cldr-48-2-for-the-region-the-specification-picks-4159),
so an engine that configures no provider, or one deriving from it, answers exactly as before. Like `GetWeekInfo`,
each member receives the whole tag, `-u-rg-` and `-u-sd-` included, and resolves the region itself; returning
`null` leaves the answer to the embedded table. The engine keeps the rest of the algorithm: a `-u-hc-` or `-u-ca-`
keyword, or the matching option, still wins; hour cycles other than `h11`, `h12`, `h23` and `h24` are dropped;
calendars are canonicalized and kept only if the engine can format in them; and an answer with nothing left reads
as `["h23"]` or `["gregory"]`.

One hour-cycle member means `resolvedOptions().hourCycle` is `getHourCycles()[0]` of the same locale whatever
the provider answers. The calendar stays two members, because the specification keys the formatter's default by
the matched locale alone while `getCalendars()` honours `-u-rg-` and `-u-sd-`: a host that wants
`getCalendars()[0]` to be the formatter's default calendar overrides both.

```c#
sealed class HebrewByDefault : DefaultCldrProvider
{
    public override string? GetDefaultCalendar(string locale) => "hebrew";

    public override string[]? GetCalendars(string locale) => ["hebrew", "gregory"];
}
```

`Intl.DateTimeFormat` now asks `GetDefaultCalendar` about the locale it matched, with no Unicode extension, as
that member always documented. It used to pass the keywords the formatter kept, so a formatter for
`'en-US-u-nu-arab'` asked about `"en-US-u-nu-arab"` and now asks about `"en-US"`.

**What could break:** a host implementing `ICldrProvider` from scratch rather than deriving from
`DefaultCldrProvider` no longer compiles until it adds the two members. Delegating them keeps what
[4.139](#4-139-intl-locale-s-hour-cycles-and-calendars-read-cldr-48-2-for-the-region-the-specification-picks-4159)
shipped, one line each — returning `null` does the same:

```c#
public string[]? GetHourCycles(string locale) => DefaultCldrProvider.Instance.GetHourCycles(locale);
public string[]? GetCalendars(string locale) => DefaultCldrProvider.Instance.GetCalendars(locale);
```

A `GetDefaultCalendar` override that matched the whole locale string sees the keyword-free locale for a
formatter whose tag carried `-u-nu-` or `-u-hc-`.

### 4.146 Enabling IndexedDB selects task and microtask lanes immediately

`WebApiFeatures.IndexedDb` now separates tasks from microtasks when the engine is constructed or when
`Engine.WebApi.Enable` enables the flag. Earlier previews delayed this until the first IndexedDB operation,
so unrelated BroadcastChannel deliveries and promise reactions could change order partway through a run.
With the flag enabled, pending promise reactions run before queued tasks, and every top-level host
`Invoke` or `Call` performs a microtask checkpoint before transaction cleanup, even before `indexedDB`
is first read. Hosts without this flag retain their existing queue behavior. Database storage remains lazy;
requests still require pumping through `Engine.Tasks.ProcessTasks`.

### 4.147 IndexedDB listener failures preserve unrelated connections

On an engine without a diagnostics sink, an uncaught request or upgrade listener exception now aborts only
its active transaction with `AbortError` before propagating to the host. Earlier previews closed every
IndexedDB connection and abandoned queued opens. After catching the `JavaScriptException`, resume
`Engine.Tasks.ProcessTasks()` to deliver abort/request-error events and settle the failed upgrade's open
request. Other connections and queued opens remain usable. A listener that already called `commit()` or
`abort()` retains that outcome. Diagnostics-sink reporting and constraint-failure cleanup are unchanged.

### 4.148 Fetch and XHR add resource timing when Performance is enabled ([#4207](https://github.com/sebastienros/jint/pull/4207))

Earlier previews exposed only user-timing entries on ordinary engines. With `WebApiFeatures.Performance`
enabled, `PerformanceResourceTiming` is now a lazy, non-clobbering global, and Fetch and XMLHttpRequest
record resource entries visible to `performance.getEntries*` and `PerformanceObserver`. Each completed
request queues one additional task to publish its entry, even when no observer is registered; observer
notifications and buffer-full events can schedule further tasks. Hosts that pump or count queued work
must allow for these tasks. Fetch entries wait for the body to be consumed or cancelled.

`UseWebApis()` includes Performance in `WebApiFeatures.Default`; adding Fetch or XHR therefore activates
recording without another grant. A bare `new Engine()` still installs no web APIs, and Fetch/XHR alone
do not enable Performance. To avoid timing entries and their tasks, select flags at construction:

```csharp
options.UseWebApis((WebApiFeatures.Default & ~WebApiFeatures.Performance) | WebApiFeatures.Fetch);
```

This also removes `performance.now()`, user timing, and observers; there is no separate resource-timing
flag, and an existing engine cannot disable enabled features. Resource entries have a separate default
250-entry buffer. Clearing it or setting its size to zero does not stop recording or its tasks. See
[performance timeline](web-apis/crypto-and-performance.md#performance-timeline) for buffer management,
body completion, and cross-origin timing visibility.

### 4.149 Browser XML parsing observes the page turn's time and allocation budgets

XML `DOMParser.parseFromString`, XML navigation (including documents with no script), and XML fragment
setters such as `innerHTML` now poll engine constraints during parsing. Earlier previews could complete
native XML work without observing `BrowserOptions.MaxTaskDuration` or charging its allocations to
`BrowserOptions.MemoryLimit`. Budget exhaustion propagates as `TimeoutException` or
`MemoryLimitExceededException`; DOMParser converts only XML syntax failures to a `parsererror` document.
The existing lexical XML limits still apply independently. Standalone `MarkupParser` entry points retain
their parser limits and cancellation tokens, without a Browser engine budget.

### 4.150 Browser contexts have an aggregate storage quota ([#4207](https://github.com/sebastienros/jint/pull/4207))

Previously, each new origin could retain its own IndexedDB, localStorage and cache quota without a context ceiling.
`BrowserOptions.MaxTotalStorageBytes` now defaults to 100 MiB per context across origins, pages and workers;
`BrowserContextOptions.MaxTotalStorageBytes` overrides it. Existing per-origin quotas remain. Writes that exceed
the shared quota fail with `QuotaExceededError` without publishing changes; a quota-aborted IndexedDB upgrade
rejects its open request with `AbortError`. Deletion/shrinking releases quota, while deleted caches remain charged
as long as a live handle retains their data.

Set `browserOptions.MaxTotalStorageBytes = long.MaxValue` to restore the previous aggregate policy for trusted
content. `ForUntrustedContent` resolves that value to 100 MiB, and an unlimited context override uses the finite
browser setting. Custom localStorage/cache partitions enforce their own quotas; context-owned IndexedDB still
counts. Session storage, cookies, empty partition maps and peak allocations are excluded. See
[IndexedDB storage limits](web-apis/indexeddb.md#jint-browser).

### 4.151 An `*Async` entry's `CancellationToken` stops the script, not only the wait

`EvaluateAsync`, `ExecuteAsync` (both overloads each), `InvokeAsync`, `Modules.ImportAsync`,
`JsValue.UnwrapIfPromiseAsync` and `Engine.WebApi.InvokeFetchHandlerAsync` used to observe their token only while
awaiting a pending promise. A token already cancelled when the call was made still let the script run to
completion, and a script that never yields (`while (true) { }`) could not be stopped through it at all; the
documented remedy was `ObserveCancellation`, which is fixed when the `Options` are built and so cannot carry a
per-request token on options shared between engines.

| | 4.16.x | 5.x |
| --- | --- | --- |
| token cancelled before the call | script runs; the token is checked only if a promise is still pending | the task is cancelled and no script runs |
| token cancelled while the script runs | ignored until the synchronous run (or continuation) finishes | `OperationCanceledException` within the amortized check interval, from the run, a continuation, a synchronous re-entry from a host callback, or a callback still running under the call |
| a blocking wait inside the call (`UnwrapIfPromise`, a blocking `Modules.Import`, `Tasks.WaitForScheduledWork`) | waits out its own bound | woken with `OperationCanceledException` |
| a `fetch`, `XMLHttpRequest`, `WebSocket`, `EventSource` or `AsyncModuleLoader` load the call starts | not told | told, for its whole life, even after the call returned |
| `OperationCanceledException.CancellationToken` while awaiting | an internal linked token, or none | the token you passed |

The token is observed on the same cadence as `ObserveCancellation`, so the interpreter's tight-loop lane stays
armed; a non-cancellable token (`default`, `CancellationToken.None`) changes nothing. A request the call started
is abandoned when the token fires and settles nothing; a module load fails with the cancellation instead of a
rejection script could catch. A host that bracketed each call with an `OperationDeadlineConstraint` armed as
`Begin(Timeout.InfiniteTimeSpan, token)` only to get this can drop the bracket and the factory registered for it;
keeping them still works. A host that registered `ObserveCancellation` for the same token keeps getting
`ExecutionCanceledException` from a running script, because registered constraints are checked first.

A cancelled call stops where it is and leaves its queued jobs, timers and pending loads behind, and the engine's
next pump runs them; restore a global snapshot or discard the engine before reusing it (see
[Asynchronous execution](async.md)).

**What could break:**

- Code that passed an already-cancelled or soon-cancelled token and relied on the script still running to
  completion. There is no switch to restore that; pass `CancellationToken.None` for the work that must finish
  and observe your token yourself.
- A host that registered `ObserveCancellation(token)` and passes the same `token` to an `*Async` call: when the
  token is already cancelled, the call now fails with `OperationCanceledException` before any script runs, where
  a running script used to fail with `ExecutionCanceledException`. Catch both.
- `InvokeFetchHandlerAsync` with an already-cancelled token no longer runs the handler with an aborted
  `request.signal`; it is cancelled. The polled `InvokeFetchHandler(request, token)` still runs it.
- `UnwrapIfPromiseAsync` with an already-cancelled token is cancelled even when the promise has already settled.
- A module loader that fails with `OperationCanceledException` while the call's token is cancelled fails the
  import with that exception rather than a `Could not load module` rejection.

### 4.152 `Intl.DateTimeFormat` writes the flexible day period from CLDR in every locale ([#4205](https://github.com/sebastienros/jint/issues/4205))

The `dayPeriod` option (`'narrow'`, `'short'`, `'long'`), and any CLDR pattern with a flexible day period (`B`), had
English names and hours only; every other locale wrote .NET's am/pm instead. They now come from CLDR 48.2's day period
rules and each locale's names, as ICU writes them, including the time patterns of `zh-Hant`, which use them:

```js
const f = (locale, options, hour, minute = 0) =>
  new Intl.DateTimeFormat(locale, { timeZone: 'UTC', ...options }).format(Date.UTC(2022, 11, 24, hour, minute));

//                                                                          4.16.x / earlier 5.0   5.x
f('zh-Hant', { timeStyle: 'short' }, 6, 5);                              // "上午6:05"      "清晨6:05"
f('zh-Hant', { timeStyle: 'short' }, 19, 45);                            // "下午7:45"      "晚上7:45"
f('de', { dayPeriod: 'long' }, 10);                                      // "AM"            "vormittags"
f('fr', { dayPeriod: 'long' }, 15);                                      // "PM"            "de l’après-midi"
f('ja', { hour: 'numeric', dayPeriod: 'short', hour12: true }, 23);      // "午後11時"      "夜中11時"
f('en', { hour: 'numeric', dayPeriod: 'short' }, 3);                     // "3 at night"    "3 in the morning"
f('en', { hour: 'numeric', minute: 'numeric', dayPeriod: 'short' }, 12, 30); // "12:30 noon" "12:30 in the afternoon"
```

**What could break:**

- **The text of a `dayPeriod`** in every locale but English, and of the `zh-Hant` times CLDR writes with one: its
  `timeStyle`s and the hour ranges of `zh-Hant` and its regions (`清晨6:05至晚上7:30`). `formatToParts()` changes the
  same way.
- **English follows CLDR 48.2**, whose morning starts at midnight (`12 in the morning`, `3 in the morning`, where the
  old table wrote `at night` until 6:00), and **noon is written only for a time shown as exactly 12:00**: an hour alone
  at 12:30 is `12 noon`, an hour and minute is `12:30 in the afternoon`. Midnight is never written, as in ICU.
- **A locale without day period rules**, or without a name for the period, writes CLDR's am/pm in the field's width,
  where it wrote .NET's; an `ICldrProvider` whose `GetDayPeriods` differs from the default's still replaces that am/pm,
  but has no say over the flexible day periods themselves.

There is no switch back; a script that wants am/pm asks for `hour12: true` without `dayPeriod`.

### 4.153 `Intl.DateTimeFormat` writes a `dateStyle`/`timeStyle` range with CLDR's interval patterns, and keeps the thin spaces around a range's dash ([#4247](https://github.com/sebastienros/jint/issues/4247))

A `dateStyle` or `timeStyle` range was the two whole dates with their shared start and end cut off, joined by
`" – "`. It is now written the way 4.143 writes a component bag's range, as V8 does: from CLDR 48.2's
`intervalFormats` for the skeleton of the style's pattern. Every range, of any kind, also keeps the U+2009 THIN SPACE
that CLDR writes around the dash, as V8 does, where it wrote U+0020 (in the 5.x column below, every space beside a
dash is U+2009):

```js
const range = (locale, options, start, end) =>
  new Intl.DateTimeFormat(locale, { timeZone: 'UTC', ...options }).formatRange(new Date(start), new Date(end));

//                                                                          4.16.x / earlier 5.0                 5.x
range('de', { dateStyle: 'medium' }, '2022-12-24', '2022-12-27');        // "24.12.2022 – 27.12.2022"            "24.–27.12.2022"
range('ja', { dateStyle: 'long' }, '2022-12-24', '2022-12-27');          // "2022年12月24 – 2022年12月27日"       "2022/12/24～2022/12/27"
range('en', { dateStyle: 'medium', timeStyle: 'short' },
  '2022-12-24T15:07Z', '2022-12-27T09:04Z');                             // "Dec 24, 2022, 3:07 PM – 27, 2022, 9:04 AM"
                                                                         //   "Dec 24, 2022, 3:07 PM – Dec 27, 2022, 9:04 AM"
range('en', { month: 'short', day: 'numeric' }, '2022-12-24', '2022-12-27'); // "Dec 24 – 27"                 "Dec 24\u2009–\u200927"
```

**What could break:**

- **The text and parts of a `dateStyle` or `timeStyle` range**, in any locale: which fields each date writes, the
  separator, and the parts' `source`. A range whose dates differ only in a field the style does not show is the single
  date. The Chinese and Dangi calendars keep their lane.
- **The two characters around a range's dash** are U+2009, in `formatRange()` and `formatRangeToParts()` alike, for a
  component bag, a style and the Chinese and Dangi calendars. A script that splits a range on `' – '` splits on
  `/\s–\s/` or on `formatRangeToParts()`'s shared literal instead.

Not changed: U+202F, which CLDR writes before a day period, is still U+0020 in a range, as in every lane; V8 keeps it in
`formatRange()` and `formatRangeToParts()` and replaces it only in `format()`.

### 4.154 `Intl.DateTimeFormat` writes the other calendars with their own CLDR patterns, months and eras ([#4204](https://github.com/sebastienros/jint/issues/4204))

A formatter whose calendar is `buddhist`, `japanese`, `roc`, `hebrew`, `persian`, `indian`, `coptic`, `ethiopic`,
`ethioaa` or one of the Islamic calendars wrote that calendar's year, month and day into the locale's Gregorian
pattern, with no era and with month numbers where CLDR has names. It now writes each calendar the way ICU does: the
calendar's own CLDR 48.2 `availableFormats`, `dateFormats`, `intervalFormats`, month names and eras, matched by the same
format matcher (4.142), styles (4.144) and range patterns (4.143, a style's range as 4.153 writes it). The output is
what V8 writes:

```js
const date = new Date(Date.UTC(2022, 11, 24, 15, 7, 9));
const f = (locale, options) => new Intl.DateTimeFormat(locale, { timeZone: 'UTC', numberingSystem: 'latn', ...options }).format(date);

//                                                   4.16.x / earlier 5.0       5.x
f('en-u-ca-buddhist', {});                        // "12/24/2565"               "12/24/2565 BE"
f('ja-u-ca-japanese', { dateStyle: 'long' });     // "4年12月24日"                "令和4年12月24日"
f('en-u-ca-hebrew', {});                          // "3/30/5783"                "30 Kislev 5783"
f('fa-u-ca-persian', { month: 'long' });          // "10"                       "دی"
f('en-u-ca-islamic-civil', { dateStyle: 'long' }); // "5 30, 1444"              "Jumada I 30, 1444 AH"
```

**What could break:**

- **The text of any date in these calendars**, in any locale: an era where there was none (a Buddhist, Japanese, Republic
  of China, Persian, Indian, Coptic, Ethiopic or Islamic numeric date gains one, `M/d/y G`), the calendar's month names
  where the month number was written (a Hebrew leap year's `Adar I` and `Adar II` included), and the calendar's field
  order and punctuation. `formatToParts()` and `formatRange()` change the same way, and so do
  `Date.prototype.toLocaleString` and Temporal's `toLocaleString` in these calendars.
- **`resolvedOptions()`** reports the era the calendar's pattern writes (`era: 'narrow'` for `en-u-ca-buddhist` with no
  options), as [the specification](https://tc39.es/ecma402/#sec-intl.datetimeformat.prototype.resolvedoptions)
  requires; V8 leaves out an era written with a single `G`.
- **An `ICldrProvider`'s era names** no longer reach these calendars, which write CLDR's; its month names for a
  calendar counting months of its own still win where it answers for that calendar, indexed as before by the
  calendar's month number.
- **A short era is matched as `GGG`**, as V8 asks for it, so an `availableFormats` entry whose skeleton names one `G` no
  longer writes a wider era than the one asked for (`ja-u-ca-buddhist` `{ era: 'short', year: 'numeric' }` writes
  `BE2566年`, not `仏暦2566年`). Gregorian output is unchanged.

Not changed: `gregory` and `iso8601`, the Chinese and Dangi calendars' lane, and a Japanese date before Meiji, which
is written in its Gregorian year with the Gregorian era where ICU writes one of the 232 earlier eras (`1850 AD` for
`Kaei 3`). Hebrew dates in `he` and `yi`, which CLDR writes in Hebrew numerals, are written in the formatter's digits.

### 4.155 An `await` or `yield` on the right-hand side of a destructuring assignment no longer replays the body ([#4273](https://github.com/sebastienros/jint/issues/4273))

The one consumer of the suspension placeholder that
[§4.137](#4-137-an-await-or-yield-inside-an-optional-chain-or-a-computed-member-access-no-longer-replays-the-body-4086)
did not reach was the destructuring *assignment* itself — the pattern as an assignment target,
`({ a } = await p)` or `[a] = await p`, as opposed to a declaration (`const { a } = await p`), a plain
assignment or a member target, all of which were already right. It destructured the placeholder as though it
were the awaited value, which raised the same swallowed `TypeError` and lost the resume position the same way,
so the resume started again from the first statement:

```js
var log = [];
var a = null;
async function m() {
    log.push("pre");
    ({ a } = await Promise.resolve({ a: 1 }));
    log.push("post");
    return a;
}

// 4.16.x / earlier 5.0: log is 'pre,pre,post' - one extra 'pre' per awaited destructuring assignment
// 5.x:                  log is 'pre,post'
```

Inside a loop it is the iteration that repeats (`it0,it0,it1,it1,…`), and behind a re-entrancy guard the
replay takes the early return, so the assignment never happens at all. The answer itself was right in every
shape — the memoized await makes the replayed `await` return instantly — which is why the defect showed only
in the side effects.

In a generator the placeholder is the yielded operand rather than `undefined`, so `({ a } = yield src)` did
not throw: it destructured `src` during the suspension, running its getters and writing `a` before `next()`
had been given the value `a` was due, and `[b] = yield 1` threw `TypeError: The value is not iterable`
straight out of `next()`. Both now wait for the resume, as a declaration always did.

### 4.156 `fetch()` and `XMLHttpRequest` answer a `data:` URL ([#4270](https://github.com/sebastienros/jint/issues/4270))

Earlier previews rejected `fetch('data:…')` with a `TypeError` and failed an `XMLHttpRequest` to one, unless
the host added `data` to `AllowedSchemes` and served it from its own `HttpClient`. Now the engine answers it
itself, as it already answered a `blob:` URL: a 200 `OK` whose only header is the `Content-Type` the URL names
and whose body is the URL's decoded bytes — no I/O, and no network grant needed for `XMLHttpRequest`.

So `AllowedSchemes`, `UrlFilter`, `MaxConcurrentRequests` and a `FetchObserver` never see a `data:` URL, and
**a host that narrowed `AllowedSchemes` or set a `UrlFilter` now lets one through** where it used to be refused.
What does bound it is `MaxResponseBytes`, on the decoded body: over the limit, the request fails as a body over
the limit from the network does. A redirect to a `data:` or `blob:` URL is always a network error, whatever
`AllowedSchemes` holds. There is no switch to refuse `data:` again; a host that must, wraps `fetch` in script.

### 4.157 A string stays the string it was when script appends to where it came from ([#4259](https://github.com/sebastienros/jint/issues/4259))

`s += t` appended into the string `s` held, which was correct only while nothing else held that string. Copying it
at a declaration, an identifier assignment, an argument or a `return` kept that true there, but not for a member
assignment, a built-in that copies values (`slice`, `concat`, spread, `Array.from`, `Object.assign`,
`Object.values`, `filter`, …), or any value handed to the host. Each of those saw its text change when script
appended to the original:

```js
var s = 'a'; s += 'b';
var o = {}; o.p = s;            // or a.slice(), [...a], Object.assign({}, x), …
s += 'c';
o.p;                            // 4.16.x / earlier 5.0: "abc"    5.x: "ab"
```

```csharp
var result = engine.Evaluate("var s = 'a'; s += 'b'; s += 'c'; s");
engine.Execute("s += 'd'");
result.AsString();              // 4.16.x / earlier 5.0: "abcd"   5.x: "abc"
```

The same held for `Engine.GetValue`, a property or array element read through `Get`, a descriptor's `Value`, an
argument a built-in passes to a host delegate (`a.forEach(hostDelegate)`), a `JsValue` host property, a module
export, and a string passed to a second engine. Now a string never changes once anything can hold it: a `+=` on a
function or block variable still extends the string in place while that variable is the only place holding it, and
every other `+=` produces a new string sharing its characters with the one it extended. A host may read a string on
any thread, even while its engine keeps running (see [Thread safety](thread-safety.md#values-and-construction)).

**What could break:**

- **A host that expected a held string to follow later appends** was relying on the bug; read the binding again.
- **`LimitMemory` charges more for some `+=` loops.** An append to a property or array element (`o.p += x`), to a
  script's or a module's top-level variable, inside a generator or an async function, or to a variable read since
  its last append (`while (s.length < n) s += x`) allocates a 48-byte value (on 64-bit) where it used to append into
  a builder. `LimitMemory` counts the bytes an operation allocates, so 300,000 such appends in one operation are
  charged about 14 MB more than before, most of `ForUntrustedCode`'s 16 MB budget. An append to a function or block
  variable, including one a direct `eval` declared inside a function, costs what it did.
- **Copying a string no longer copies its text.** `var t = s`, passing `s` to a function or returning it used to
  copy the whole text of a `+=` result; it now costs nothing, and so does `s += x; t = s` in a loop, which was
  quadratic.
- **What a right-hand side appends to the same variable is no longer in the result.** In `s += f()`, where `f` runs
  `s += 'b'`, that `'b'` was kept when an earlier `+=` had built `s`. The left operand is now the text `s` had before
  `f` ran, as the specification has it, and so it is for `-=`, `*=` and the other compound operators.

### 4.158 `EventSource` answers a `data:` URL ([#4283](https://github.com/sebastienros/jint/issues/4283))

Earlier previews failed `new EventSource('data:…')` with an `error` event and `CLOSED`, unless the host added
`data` to `AllowedSchemes` — and then sent the URL to its own `HttpClient`. Now the engine answers it as `fetch`
does since §4.156: a `text/event-stream` URL is announced (`open`), its decoded body is parsed into `message`
events, and the end of the body reestablishes the connection, so **the same URL replays every reconnection
time** — three seconds, or what a `retry:` field says — until the script calls `close()`. Any other MIME type
fails the connection, as a network response of that type does.

`AllowedSchemes`, `UrlFilter`, `MaxConcurrentRequests` and a `FetchObserver` never see a `data:` event stream,
so **a host that narrowed `AllowedSchemes` or set a `UrlFilter` now lets one through**. `MaxResponseBytes`
bounds its decoded body whole, not one event at a time as on a network stream: over it, the connection fails
and is not retried. The replay waits on the timer queue, so an engine nobody pumps replays nothing.

### 4.159 `XMLHttpRequest`'s text response honours a byte order mark ([#4282](https://github.com/sebastienros/jint/issues/4282))

Earlier previews decoded `responseText` — and `response` for the `""` and `"text"` response types, and the text
`Options.WebApi.Xhr.DocumentParser` is handed — with the response's charset alone. Now it runs the Encoding
Standard's [decode](https://encoding.spec.whatwg.org/#decode), as `FileReader.readAsText` already did: a body that
starts with a byte order mark is decoded in the encoding the mark names, whatever the charset said, and the mark
is removed.

So a body beginning `EF BB BF` under `charset=windows-1252` used to read `ï»¿` followed by mojibake and now reads
as UTF-8; one beginning `FF FE` or `FE FF` under a UTF-8 charset, or under a label the engine does not know such as
`utf-32`, used to read `U+FFFD U+FFFD …` and now reads as UTF-16LE or UTF-16BE. A body without a mark decodes
exactly as before, and `responseType = "json"` is unchanged: it ignores the charset and strips only a UTF-8 mark,
as the standard says. There is no switch back; a host that needs the bytes as sent reads
`responseType = "arraybuffer"`.

### 4.160 `XMLHttpRequest`'s final encoding, HTML documents and `DocumentParser` follow the standard ([#4295](https://github.com/sebastienros/jint/issues/4295))

Three changes, each what the [XMLHttpRequest Standard](https://xhr.spec.whatwg.org/) says:

- **`overrideMimeType()` without a charset keeps the response's.** The response's charset is the label, and an
  override replaces it only with a charset of its own. So `overrideMimeType('text/plain')` on a response labelled
  `charset=windows-1252` now decodes as windows-1252 where it used to decode as UTF-8. An override that names a
  charset still wins, even one that names no encoding, which still falls back to UTF-8.
- **An HTML document is prescanned for its declaration.** When neither the response nor the override names a
  usable charset, the first 1024 bytes are searched for `<meta charset>` or `<meta http-equiv="Content-Type"
  content="…; charset=…">`, as HTML does, and the text handed to `Options.WebApi.Xhr.DocumentParser` is decoded
  with what that finds before falling back to UTF-8. A byte order mark still wins. `responseText` is unchanged:
  the text response has no prescan.
- **`DocumentParser` is called only for a document the standard would build.** That is an HTML or XML MIME type
  (`text/html`, `text/xml`, `application/xml`, any `+xml` subtype), and for HTML only under
  `responseType = "document"`. `responseXML` of an HTML response read with the default response type is now
  `null` where it used to be whatever the delegate built, and any other media type answers `null` without a
  call. A host that read HTML through `responseXML` sets `responseType = "document"` first.

### 4.161 Every regular expression runs on one ECMAScript engine

Jint used to run a regular expression on one of two engines. Most patterns were translated to a .NET `Regex` by
Acornima and matched by .NET. Patterns .NET could not match faithfully (`u`/`v`, forward references, some
case-insensitive and quantified-group shapes) went to a port of QuickJS's libregexp. Both are gone. Every pattern
written in script now runs on Jint's copy of the [GregsEx](https://github.com/sebastienros/gregsex) ECMAScript
engine, and the same pattern answers the same way whatever its shape. test262 is unchanged at 0 failures; the
record of the migration, including what it found in both engines, is
[`docs/design/regexp-gregsex-migration.md`](../design/regexp-gregsex-migration.md).

**What could break:**

- **A `RegExp` written in script reaches the host as the `JsRegExp`, not as a `Regex`.** `ToObject()` (and every
  conversion built on it) used to hand back the adapted .NET `Regex`, which for a `u`/`v` pattern was a placeholder
  matching nothing. Read `JsRegExp.Source` and `JsRegExp.Flags` instead. A `Regex` the host supplied still
  round-trips as itself. Three consequences follow:
  - **A script `RegExp` no longer binds to a `Regex`-typed parameter, property or delegate.** `host.Use(/a/)` against
    `string Use(Regex r)` stops resolving. Take a `JsRegExp` (or the pattern as a `string`) instead.
  - **`ToObject()` of a graph puts the `JsRegExp` itself where a `Regex` used to be**, so `{ re: /x/ }` becomes an
    `ExpandoObject` or dictionary holding an object bound to the engine that created it. Do not hand it to another
    engine, and note that a serializer walking public properties reaches its `Engine`. Convert the pattern to its
    `Source` and `Flags` before the value leaves the engine.
  - **To match from C#, call the script method**, which keeps ECMAScript semantics:
    `regExp.Get("exec").Call(regExp, new JsValue[] { "input" })`. `new Regex(regExp.Source)` also works for many
    patterns, but .NET reads `\d`, `\w`, `\b`, `$` and `.` differently and has no `u`/`v` modes. `new JsRegExp(engine)`
    is the empty pattern `/(?:)/`; build any other with `engine.Intrinsics.RegExp.Construct(new JsValue[] { pattern,
    flags })`.
- **The legacy statics follow the RegExp Legacy Features proposal.** `RegExp.$1`…`$9`, `lastMatch`, `lastParen`,
  `leftContext` and `rightContext` now describe the last successful match of every call that matches - `test`, a
  global `match`, `replace` and `split` as well as `exec` - and `lastParen` is the last capture whether or not it
  took part (the empty string if not). Whose statics move is decided by the realm of the `exec` function that runs
  the match (the one `RegExp.prototype.test` and the others call on the regexp): when it is the realm that allocated
  the regexp they are set, when a subclass of `RegExp` allocated it they are **invalidated** (reading one throws a
  `TypeError` until the next successful match of a plain `RegExp` sets them again; `RegExp.input` can still be
  assigned and read), and when another realm allocated it they are left alone. `RegExp.prototype.compile` reads the
  same two facts instead of looking at the regexp's prototype. V8 applies neither restriction (Node 26 updates the
  statics after a subclass instance matches), so a script that read `RegExp.$1` after matching with a subclass
  instance gets a `TypeError` here.
- **A host `Regex` still matches with .NET semantics by default**, exactly as before. To have it read as an
  ECMAScript pattern instead, set `options.Interop.RegexConversion = RegexConversionMode.EcmaScript`
  ([5.42](#5-42-a-host-regex-can-be-read-as-ecmascript)).
- **A pattern that backtracked catastrophically on .NET may not on this engine**, and the reverse. A test that
  relied on `^(a+)+$` to provoke a `RegexMatchTimeoutException` now finishes at once. `^(?:(?=a)a|a)*b` against a
  long run of `a` followed by `!b` is still exponential. The timeout still applies to every match,
  through the same `Constraints.RegexTimeout` and parsing-options `RegexTimeout`; a `split` on a pattern without
  groups, a global `match` and a global `replace` with a plain replacement string take their matches up to 32 at a
  time, fewer when they are slow, and each batch shares one deadline. Compiling a pattern runs under the same
  budget (converted to compile work) and throws `RegexMatchTimeoutException` when it runs out.
- **Exhausting the backtracking storage throws a `RangeError`, as V8 does.** A match whose backtracking needs more
  than 64 MiB of storage stops with `RangeError: Maximum regular expression backtracking depth exceeded`, a
  `JavaScriptException` for the host. The QuickJS port threw `RegexMatchTimeoutException` ("backtracking stack
  overflow") at its own 64 MB stack. Most patterns never reach it: a repeat of a single character or class (`[ab]*`,
  `.*`, `[^"]*`) is one counted choice, and a small pattern built from literals, classes, groups, alternations,
  repeats, `^`, `$` and `\b` without the `u` or `v` flag — `/"(?:[^"\\]|\\.)*"/`, `/(a|b)*c/` — runs on a
  position matcher that saves no choice where the next character decides, so a run of millions of characters
  matches. Any other alternation inside a repeat — with a lookaround, a backreference or either flag — still
  saves one or two frames per character: `/"(?:[^"\\]|\\.)*(?=")"/` throws on a string literal of 2,000,000
  characters, where 4.16.x and V8 match it.
- **A replacer function sees `undefined` for a group that did not participate**, where the generic path used to
  pass `""` (`'x'.replace(/x(.)?/g, (m, g) => g)`); the specification requires `undefined`.

```csharp
var engine = new Engine();

// 4.16.x: System.Text.RegularExpressions.Regex; 5.x: Jint.Native.JsRegExp
var value = engine.Evaluate("/a(?<x>b)/gi").ToObject();
var regExp = (JsRegExp) value;   // regExp.Source == "a(?<x>b)", regExp.Flags == "gi"
```

### 4.162 `EventSource` answers a `blob:` URL ([#4299](https://github.com/sebastienros/jint/issues/4299))

Earlier previews failed `new EventSource(URL.createObjectURL(blob))` with an `error` event and `CLOSED`, unless
the host added `blob` to `AllowedSchemes` — and then sent the URL to its own `HttpClient`, which cannot resolve
it. Now the engine answers it from its blob URL store, as `fetch` and `XMLHttpRequest` do, and as it answers a
`data:` URL since §4.158: a `text/event-stream` blob is announced (`open`), its bytes are parsed into `message`
events, and the end of the body reestablishes the connection, so **the blob replays every reconnection time**
until the script calls `close()` or revokes the URL. Any other blob type fails the connection.

The store is asked when the constructor runs, so revoking the URL on the next line still delivers the first pass,
and again on every reconnection: **a URL revoked since fails the connection** rather than retrying. A URL this
engine never minted — another engine's or a worker's — fails it at once, as `fetch` rejects one.

`AllowedSchemes`, `UrlFilter`, `MaxConcurrentRequests` and a `FetchObserver` never see a `blob:` event stream,
so **a host that set a `UrlFilter` now lets one through**. `MaxResponseBytes` bounds the blob's bytes whole, which
`fetch` does not do for a blob URL: over it, the connection fails and is not retried.

### 4.163 A compound assignment to a variable keeps the value it read when its right-hand side suspends ([#4268](https://github.com/sebastienros/jint/issues/4268))

A compound assignment reads its left-hand side before it evaluates the right-hand side. When the left-hand side
was a variable and the right-hand side suspended on a `yield` or an `await`, Jint read the variable a second time
on resume, so a write made while the function was suspended leaked into the result:

```js
function* g() {
    var n = 1;
    const inc = () => { n += 10; };
    n += (yield inc);
    return n;
}
var it = g();
it.next().value();   // n becomes 11 while g is suspended
it.next(5).value;    // 4.16.x / earlier 5.0: 16    5.x: 6
```

Every compound operator did it (`-=`, `*=`, `**=`, `<<=`, `&=`, …), in generators, async functions, async
generators and a module's top-level `await`, for a local, captured, global or `with`-scope variable. The logical
forms re-tested the new value, so `n ??= await x` returned and kept a value written while it was suspended instead
of assigning `x`. A property target (`o.n += yield inc`) and the spelled-out form (`n = n + (yield inc)`) were
already right. A script that relied on the second read must now read the variable after the assignment.

### 4.164 DevTools honours URL-scoped network conditions, so PuppeteerSharp's `BlockList` and `Allowlist` reach a page's own requests ([#4297](https://github.com/sebastienros/jint/issues/4297))

Earlier previews refused every `Network.emulateNetworkConditionsByRule` entry with a non-empty `urlPattern`
(`-32000`). PuppeteerSharp's `BlockList` and `Allowlist` send only such entries and log the refusal rather than
throw, so the client refused a blocked `GoToAsync` itself while the page's own `fetch`, `XMLHttpRequest` and
subresource requests to a blocked URL still went out.

Now each `urlPattern` is matched as Chrome matches it: URLPattern constructor-string syntax, absolute, compared
case-sensitively against every redirect hop, and the first entry that matches decides. A matched request that is
offline fails with `net::ERR_INTERNET_DISCONNECTED` before any connection is opened. A pattern that does not
parse, is relative or contains a regexp group is refused with `-32602 Pattern "…" failed to parse as a
URLPattern.`, as Chrome refuses it, and the conditions in force stay as they were. There is no switch back: a host
that wants a page's own requests left alone leaves `BlockList` and `Allowlist` unset, which also drops the
client's own navigation check.

### 4.165 DevTools reads `Network.setBlockedURLs` as Chrome reads it: URLPattern entries first, then unanchored globs ([#4307](https://github.com/sebastienros/jint/issues/4307))

Earlier previews read both members of `Network.setBlockedURLs` as one `*` glob anchored at both ends, and dropped
every `urlPatterns` entry whose `block` was `false`. So `https://example.com/:path` blocked nothing, an allowance
was ignored, and a deprecated `urls` entry with no `*` had to equal the whole URL.

Now each `urlPatterns` entry is URLPattern constructor-string syntax, as the protocol says. It must be absolute,
and it is compared case-sensitively against every redirect hop, as for `emulateNetworkConditionsByRule` (§4.164).
**The first entry that matches decides**: `block: true` refuses the request, and `block: false` lets it through,
even when a later entry or a glob would refuse it. A request no entry matches is then checked against `urls`,
read as Chromium's own glob: `*` is any run of characters, and **the glob is unanchored at both ends**. So
`tracker.js` now blocks every URL that contains it, and any URL an old anchored glob blocked is still blocked. A
blocked request still fails with `net::ERR_BLOCKED_BY_CLIENT` and `blockedReason: "inspector"`.

A command whose `urlPatterns` holds an entry that does not parse, is relative, is empty or contains a regexp group
is now refused with `-32602 Pattern "…" failed to parse as a URLPattern.`, Chrome's answer, and the block in force
stays as it was. A client that sent a glob there must move it to `urls` or rewrite it in URLPattern syntax; the
protocol's own example is `*://*:*/*.css`.

### 4.166 A generator's `return()` no longer finishes the expression its `yield` is in ([#4304](https://github.com/sebastienros/jint/issues/4304))

`return(value)` on a generator suspended at a `yield` resumes it with a return completion, which leaves the
enclosing expression at once: nothing after the `yield` runs, only the `finally` blocks around it. Jint handed
`value` back from the `yield` as if `next(value)` had been called, let the expression finish with it, and ended the
generator only at the end of the statement:

```js
var log = [];
function* g() {
    var n = 1;
    try { n += yield 0; } finally { log.push("n=" + n); }
}
var it = g();
it.next();
it.return(3);   // 4.16.x / earlier 5.0: log is ["n=4"]    5.x: ["n=1"]
```

The same happened wherever a `yield` sits inside an expression or a statement's head: a compound or logical
assignment to a variable or a property stored the combined value, a call ran its function, an operator, a template
or a destructuring pattern converted `value` (running its `valueOf`, `toString` or iterator), `if`, `while`, `for`
and `switch` tested `value` and took a branch, `yield (yield x)` yielded again so `return()` answered
`done: false`, and `n += yield* inner()` stored after the delegate's `return()`. In an async generator a plain
assignment and a `var` declaration stored `value` too. A `yield` that is the whole body of a brace-less `while` or
`do`-`while` (`while (true) yield i++;`) ignored `return()` altogether and yielded again, so a `for`-`of` leaving
early, or `const [a, b] = gen()`, never closed the generator or ran its `finally`.

Two neighbours changed with it. An async generator whose `return(value)` arrived at a `yield` that was the only
statement of a `try` block with a `finally` resolved `{ value: undefined, done: true }`; it now resolves
`{ value, done: true }`. And once a `yield*` or an iterator destructuring pattern had taken a `return()` or a
`throw()`, the next `next(v)` resumed the next `yield` (one in a `finally`, say) as that `return()` or `throw()`
again; it now hands it `v`. `throw(value)` was already raised at the `yield` and is unchanged. A script that read,
in a `finally`, a value the interrupted expression used to write must now write it before the `yield`.

### 4.167 DevTools matches `Fetch.enable`'s `urlPattern` as Chrome does: `?`, backslash escapes, and no fragment ([#4311](https://github.com/sebastienros/jint/issues/4311))

Earlier previews read `RequestPattern.urlPattern` as a glob in which only `*` was special, anchored at both ends.
A `?` and a backslash were literal characters, the URL was matched with its fragment, and an empty `urlPattern`
paused every request.

Now it is matched as Chromium matches it, with `base::MatchPattern`. `*` is any run of characters, and `?` is **at
most one** character, either one or none. That is what Chrome does, although the protocol's description says
"exactly one". A backslash makes the next character literal, so `\*`, `\?` and `\\` match a star, a question mark
and a backslash. The pattern still covers the whole URL and still compares case-sensitively, but it no longer
sees the fragment. Each piece between wildcards is taken at the first place it fits, as Chrome takes it. **An
empty `urlPattern` now matches no request**; omit the member to get `*`.

So `*.js?v=*`, which paused only `app.js?v=3`, now also pauses `app.jsXv=3` and `app.jsv=3`; write `*.js\?v=*` to
match only a literal `?`. A pattern that relied on a literal backslash must double it. A pattern written for a path now also
pauses that path with a `#fragment`, and a pattern that names a fragment matches nothing. There is no switch back.

### 4.168 A declaration list resumes at the declarator that suspended, so the ones before it run once ([#4324](https://github.com/sebastienros/jint/issues/4324))

In 4.16 a `let`, `const` or `var` statement with several declarators — `let a = await f(), s = side(), b = await g();`
— re-ran its earlier declarators every time an `await` (or a `yield`) in a later declarator of the same list
resumed: the engine resumes a suspended body by replaying the statement it suspended in, and the declaration
statement replayed from its first declarator. The awaits that had already completed came back from a memo, so
the answer looked right; what ran again was every declarator that did *not* await — its side effects, and a
`let`/`const` initialized again with whatever it produced the second time. `let t = mint(), a = await f();`
left `t` holding the second token minted. In an async generator the same list never finished: the replayed
`await` suspended again and the replayed `yield` yielded again, so every `next()` answered the same value.
Bundlers produce this shape routinely, since minifiers merge consecutive declarations into one list.

Now each declarator runs once, as in every other engine: the resume continues at the declarator that
suspended. A script that split such lists into one statement per declarator to work around this can stop.
There is no switch back.

### 4.169 A destructuring pattern resumes at the element that suspended, so its iterator steps once ([#4313](https://github.com/sebastienros/jint/issues/4313))

In 4.16 a destructuring pattern whose default, computed key, member target or nested pattern held an `await` or a
`yield` replayed from its first element every time that suspension resumed. An array pattern over an iterator was
stepped again for every element before the suspended one, so the elements after it were bound to the wrong values;
an object pattern read every property before the suspended one a second time, getters and all; and the assignment,
declaration or `catch` clause around the pattern evaluated its right-hand side again:

```js
var a, b;
var it = (function* () { [a = yield 0, b] = iterable(); })();   // iterable() steps undefined, 2
it.next();
it.next(5);   // 4.16.x / earlier 5.0: a = 2, b = undefined and a third step    5.x: a = 5, b = 2
```

A `throw()` at such a `yield` could be lost outright, because the re-stepped value no longer needed the default
that held it, and a `return()` there closed only the outer of two nested iterators. The same pattern in a
`for`-`of` head stepped the loop's own iterator again on the first iteration, and a `catch` parameter whose default
suspended ran the `catch` block before the binding had finished, which failed with a `ReferenceError`.

Now each element steps the iterator once and each property is read once, as in every other engine: the resume
continues at the element or property that suspended, with whatever it had already read, and the right-hand side
is not evaluated again. Patterns with no `await` or `yield` in them take the same path as before. There is no
switch back.

### 4.170 A call whose argument suspends resumes with the function it resolved, so its callee runs once ([#4314](https://github.com/sebastienros/jint/issues/4314))

A call works out its function and its `this` value before it evaluates its arguments. In 4.16, when an argument
suspended on an `await` or a `yield`, the resume evaluated the callee again. The arguments that had already run
were kept, but everything in the callee ran once more for every suspension: the inner call of a chain, a getter
on the method, and a computed key.

```js
var log = [];
var o = { m(x) { log.push("m(" + x + ")"); return o; } };
var it = (function* () { o.m(1).m(yield 0).m(3); })();
it.next();
it.next(2);   // 4.16.x / earlier 5.0: log is m(1),m(1),m(2),m(3)    5.x: m(1),m(2),m(3)
```

So `t.m((t = other, await x))` called `other.m` with `this` set to `other`, where every other engine calls the
original method on the original `t`. `new (factory().C)(await x)` ran `factory()` twice. The same happened with
an optional call (`o?.m(1).m(await x)`) and with spread arguments. In an async generator a chain that awaits in
one call and yields in a later one (`o.m(await a).m(yield b)`) never finished, because each replay of the callee
awaited again. A direct `eval` whose argument suspended ran its code once at the suspension and once more on the
resume. A `super(…)` call in an async arrow function inside a constructor built the parent at the suspension,
with the suspended argument missing, and the resume then threw `ReferenceError`.

Now each call resolves its callee once and resumes in its arguments. A `throw()` or `return()` resumption, or a
rejected `await`, leaves the call without running the callee again. A script that read the callee a second time
to see a change made while it was suspended must now read it itself after the call. There is no switch back.

### 4.171 An async generator's `return(value)` awaits `value` at the `yield`, before the `finally` blocks run ([#4315](https://github.com/sebastienros/jint/issues/4315))

`return(value)` on an async generator suspended at a `yield` resumes it at that `yield`, and the first thing the
`yield` does is await `value`. In 4.16 the body resumed inside the `return()` call itself and `value` was awaited only
once the body had finished, so the `finally` blocks ran before the caller's next statement, and a rejected `value`
skipped every `catch` and rejected the request:

```js
var log = [];
var g = (async function* () {
    try { yield 0; } catch (e) { log.push("caught " + e); } finally { log.push("fin"); }
})();
await g.next();
await g.return(Promise.reject("X")).then(r => log.push(JSON.stringify(r)), e => log.push("rejected " + e));
// 4.16.x / earlier 5.0: ["fin", "rejected X"]    5.x: ["caught X", "fin", "{\"done\":true}"]
```

Now the body resumes a microtask after the `return()` call (one more for a thenable), the `finally` blocks run with
the awaited value, and a rejection is thrown at the `yield`, where a `catch` around it handles it like any other
throw: the generator carries on, and may yield again. Inside a `yield*` the delegate's `return()` is called with the
awaited value, and a rejection is handed to the delegate's `throw()`.

Three neighbours changed with it, all in when an async generator's return settles. `return(promise)` on a generator
that has not started or has finished, and a `return promise;` statement in the body, settled two microtasks later than
they should. A `return promise;` after a `yield*` had finished answered `{ value: promise, done: true }` without
awaiting the promise. And a `next()` sent to a `yield*` whose delegate had answered a `throw()` or a `return()` with a
value was forwarded to the delegate as that `throw()` or `return()` again; it is now a `next()`. A script that relied
on the `finally` blocks having run by the time `return()` returned must await the request instead. There is no switch
back.

### 4.172 DevTools `Fetch.enable` with `patterns: []` intercepts nothing, and a request's URL is reported without its fragment ([#4319](https://github.com/sebastienros/jint/issues/4319))

Two more places where the DevTools `Fetch` domain differed from Chromium.

`Fetch.enable` treated an explicit empty `patterns: []` like an omitted `patterns`, so it paused every request. Now, as in
Chromium, an omitted `patterns` still means "intercept everything" (it is the protocol's `*`), while **`patterns: []`
intercepts nothing**, and a client that sends it no longer sees any `Fetch.requestPaused`. `patterns: []` together with
`handleAuthRequests: true` is refused with `-32602` ("Can't specify empty patterns with handleAuth set"), since no
challenge could be matched to a pattern.

`Fetch.requestPaused` reported `request.url` with its `#fragment` and no `urlFragment`. Now `request.url` is the URL
**without** its fragment and the fragment is sent separately as `request.urlFragment`, including the leading `#`;
a request with no fragment has no `urlFragment` member. `Network.requestWillBeSent` shares the same `Network.Request`
shape, and follows the same rule. A client that read the fragment out of `request.url` must read `request.urlFragment`
instead, or concatenate the two. There is no switch back.

### 4.173 An async generator's `return expr;` awaits `expr` in the statement, before the `finally` blocks run ([#4332](https://github.com/sebastienros/jint/issues/4332))

In an async generator, `return expr;` awaits `expr` before the return leaves the statement. Jint awaited it only once
the body had finished, so the `finally` blocks around the `return` ran inside the `next()` call that reached it, and a
rejected `expr` skipped every `catch` and rejected the request:

```js
var log = [];
async function* g() {
    try { return Promise.reject("X"); } catch (e) { log.push("caught " + e); } finally { log.push("fin"); }
}
var p = g().next().then(r => log.push(JSON.stringify(r)), e => log.push("rejected " + e));
log.push("called");
await p;
// earlier 5.0: ["fin", "called", "rejected X"]    5.x: ["called", "caught X", "fin", "{\"done\":true}"]
```

Now the statement suspends the generator on the await, as an `await` expression does: the `finally` blocks, the
iterator close of a `for`-`of` the `return` leaves, the disposal of its `using` declarations and the generator's own
completion all come a microtask later (one more for a thenable), and a rejection is thrown at the `return`, where a
`catch` around it handles it like any other throw. A literal operand is awaited as well, so
`try { return 1; } finally { … }` runs its `finally` a microtask later, and a promise whose `constructor` getter throws
is thrown at the `return`. Where nothing runs between the `return` and the end of the generator, the request settles
when it did before. `return;`, which has no operand, and the `return` of a function nested inside an async generator
are not affected. A script that relied on the `finally` blocks having run by the time `next()` returned must await the
request instead. There is no switch back.

### 4.174 A block's `await using` in an async generator suspends the generator while it disposes ([#4355](https://github.com/sebastienros/jint/issues/4355))

When a block ends, it disposes its `await using` resources and awaits each result. In an async function that await
suspended the function, but in an async generator Jint waited for the result on the spot. It ran the host's job queue
inside the `next()` call, so the rest of the body ran before the caller's next statement, and jobs the caller had
queued earlier ran in the middle of the request:

```js
var log = [];
async function* g() {
    { await using r = { [Symbol.asyncDispose]() { log.push("dispose"); } }; }
    log.push("after");
}
var p = g().next();
log.push("called");
await p;
// earlier 5.0: ["dispose", "after", "called"]    5.x: ["dispose", "called", "after"]
```

Now each of those awaits suspends the generator the way an `await` expression does. This holds for a block in a loop
body, a `catch` or a `finally`, and for a block that a `return()` or a `throw()` resumption leaves. The request
settles a microtask later for each await, and a request made meanwhile queues behind it. A dispose that throws or
rejects is thrown from the block, or wrapped in a `SuppressedError` over the block's own throw, as before.

Two neighbours changed with it. A `return()` request whose block then has a dispose throw no longer completes the
generator with the return value. The throw replaces the return, and a `catch` around the block now sees it, in a
generator of either kind. And a `using` resource disposed after a `null` or `undefined` `await using` waits a
microtask first, as the specification's DisposeResources step 4.d says, every time that happens, where Jint waited
only the first time. In `{ using a = …; await using x = null; using b = …; await using y = null; }`, `a` is now
disposed a microtask after `b` rather than together with it, in async functions too.

A script that relied on the rest of the body having run by the time `next()` returned must await the request instead.
There is no switch back.

### 4.175 Operator chains and `else if` chains no longer count against the 256-level nesting limit ([#4356](https://github.com/sebastienros/jint/issues/4356))

A script or function whose syntax tree was more than 256 levels deep failed with a `ScriptPreparationException`,
"Script nesting exceeds maximum depth of 256 levels". The count included every operand of an operator chain and
every arm of an `else if` chain, so ordinary generated code reached it. A proxy auto-config file is the usual case:

```js
function FindProxyForURL(url, host) {
    if (shExpMatch(host, "*.a.example") || shExpMatch(host, "*.b.example") || /* … 300 terms … */)
        return "PROXY proxy.example:8080";
    return "DIRECT";
}
// earlier 5.0: ScriptPreparationException    5.x: runs
```

Those two shapes no longer count. A chain of binary or logical operators (`||`, `??`, `+`, `<`, …) and an `else if`
chain are bounded by the thread's stack instead, and probe it every 64 levels as they run. Every other kind of
nesting keeps the limit, with the same message. That covers blocks, member and call chains, unary operators, nested
literals and arguments, because nothing probes the stack while they are evaluated.

How long a chain may be depends on the thread. On a 1 MB stack, an `||` chain of about 2,900 operands runs, and so
does an `else if` chain of about 1,500 arms. On a 16 MB stack the figures are about 52,000 and 27,000. Past the
`else if` figure the parser runs out of stack first, and fails as it did before.

A chain too long to prepare fails with a `ScriptPreparationException`, "Script nesting is too deep: preparing it
would exhaust the stack", when the script or module holding it is prepared or started. `Engine.PrepareScript` and
`Engine.PrepareModule` analyse every function up front, so there a function too deep fails the same way, wrapped as
before. Otherwise a function's body is analysed and built when the function is first called, or its `length` first
read, and a chain too long for that fails with a `RangeError: Maximum call stack size exceeded` instead, whoever
calls it: the script can catch it, and a host calling through `Invoke` or `Call` receives it as a
`JavaScriptException`. Anything else first built while script runs, such as a block in a `catch`, fails the same way.
An async function returns a promise rejected with that `RangeError`, and a promise executor rejects its promise, as
they do when the script throws one. A chain that is prepared but too long to run throws the same `RangeError` as it
runs, and so does a chain run near the bottom of the stack, from a deep recursion. With `MaxExecutionStackCount` set, it moves to a fresh stack, as a call does. Before, a
chain of 200 operands could overflow the native stack there and end the process.

A script that a host callback runs with `Execute` or `Evaluate` is an entry of its own. If it is too deep, the
`ScriptPreparationException` reaches that host code, as before, not the script that called the host.

There is no switch back. A host that relied on the limit to bound untrusted input still has it for every other kind
of nesting; to bound a chain, use `MaxSourceLength` and `MaxNodeCount` on the parsing options.

### 4.176 A `for (using …; …; …)` loop disposes its header's resources once it ends, and throws what the dispose throws ([#4359](https://github.com/sebastienros/jint/issues/4359))

A `for` loop whose header declares `using` or `await using` disposed those resources whenever the statement was left,
including at every `await` or `yield` inside the loop, and threw away what the dispose produced. An `await using`
header was never awaited, a `using` header was disposed at the first suspension while the loop went on using it, and a
dispose that threw was swallowed:

```js
var log = [];
try {
    for (using x = { [Symbol.dispose]() { log.push("dispose"); throw "D"; } }; log.length < 1; ) { log.push("body"); }
} catch (e) { log.push("caught " + e); }
// earlier 5.0: ["body", "dispose"]    5.x: ["body", "dispose", "caught D"]
```

Now the resources are disposed once, when the loop ends or a declarator of the header throws, as the specification's
ForLoopEvaluation says. Each `await using` result is awaited, which suspends the async function or async generator, so
the statement after the loop runs a microtask later for each await. A dispose that throws or rejects is thrown from the
loop, or wrapped in a `SuppressedError` over the loop's own throw, and so reaches `Execute` and `Evaluate` when nothing
catches it. As with a block, a `return()` request whose loop then has a dispose throw no longer completes the generator
with the return value.

A host exception or a constraint (`LimitStatements`, a timeout, cancellation) that ends the script inside such a loop no
longer runs its dispose methods on the way out, which a block never did. There is no switch back.

### 4.177 `await` reads a promise's `constructor`, so a subclass's promise settles two microtasks later ([#4361](https://github.com/sebastienros/jint/issues/4361))

`await p` starts by resolving `p` against `%Promise%`, which reads `p.constructor`. A promise whose `constructor` is
`Promise` is awaited as it is. Any other promise is wrapped in a new `Promise`, and the wrapper reaches it through its
`then`. Several places that await skipped that read whenever `p` was a promise. So a `constructor` getter never ran,
and a promise subclass was awaited as if it were a plain `Promise`:

```js
var log = [];
var p = Promise.resolve(1);
Object.defineProperty(p, "constructor", { get() { log.push("get"); throw "C"; } });
(async () => { try { await p; } catch (e) { log.push("caught " + e); } })();
log.push("called");
// earlier 5.0: ["called"]    5.x: ["get", "caught C", "called"]
```

The places that skipped it now make the read: an `await` expression, including one at the top level of a module, an
async generator's `yield*`, `for await`'s close, and the disposal of `await using` resources in a block, a loop, a
function body or a module. A getter that throws makes the `await` throw on the spot, where a `catch` around it sees it.
A subclass instance, or a promise from another realm, settles the `await` two microtasks later than it did, and its
`then` is now called, as it is in other engines. An untouched promise is awaited exactly as before, and the read is
skipped for it, so nothing about it is observable.

An async generator's `yield`, `return` statement and `return()` already made the read. At a `yield`, though, a getter
that throws left the request pending for good; it is now thrown at the `yield`. There is no switch back.

### 4.178 An arrow whose whole body is a direct `eval` keeps its parameters for what the eval creates ([#4366](https://github.com/sebastienros/jint/issues/4366))

In 4.16, when an arrow's concise body was itself a direct `eval` call, the engine did not see the `eval`. It emptied
the arrow's environment on return, to reuse it for the next call, so a function created by that `eval` lost the
arrow's parameters. Reading one threw a `ReferenceError`; in sloppy code, assigning one created a global of that name.
A block body, a function expression, an `eval` anywhere below the body's root, an async arrow and an arrow with a
destructuring, rest or default parameter were not affected:

```js
const f = (log => eval('(function () { return log; })'))(42);
f(); // 4.16: ReferenceError: log is not defined    5.x: 42
```

Now such an arrow gets a new environment on every call, as its block-bodied form `log => { return eval(...); }`
does, and the function the `eval` returns reads the parameter as in other engines. There is no switch back.

### 4.179 An async generator's `yield` of a rejected promise throws at the `yield` ([#4369](https://github.com/sebastienros/jint/issues/4369))

In an async generator, `yield p` awaits `p` before it yields anything. In 4.16, when `p` rejected, the generator
completed and the pending request was rejected on the spot. No `catch` or `finally` around the `yield` ran, and neither
did the close of a `for`-`of` loop around it or the disposal of a `using` resource in scope:

```js
var log = [];
async function* g() {
    try { yield Promise.reject("X"); } catch (e) { log.push("caught " + e); } finally { log.push("fin"); }
    yield "after";
}
await g().next().then(r => log.push(JSON.stringify(r)), e => log.push("rejected " + e));
// 4.16.x / earlier 5.0: ["rejected X"]    5.x: ["caught X", "fin", "{\"value\":\"after\",\"done\":false}"]
```

Now the rejection is thrown at the `yield`, in the microtask where an `await` of the same promise would throw. A
`catch` around it handles it like any other throw: the generator carries on, and the request is answered by what the
body does next, which is its next `yield`, its return, or a throw nothing catches. Only that last case still rejects
the request and completes the generator, after the `finally` blocks, iterator closes and disposals on the way out. A
`yield*` whose delegate is an async generator sees the delegate behave the same way.

One neighbour changed with it. Requests made while an async generator is busy queue behind the one it is serving.
Once the generator completed, only the first of them was answered, and the rest stayed pending for good. Now each is
answered in turn: a `next()` with `{ value: undefined, done: true }`, a `throw()` with its rejection, and a `return()`
once its value is awaited. There is no switch back.

### 4.180 An `import()` whose options suspend evaluates its specifier once, and a suspended operand starts no load ([#4335](https://github.com/sebastienros/jint/issues/4335))

`import(specifier, options)` evaluates the specifier, then the options, and only then asks the host for the module.
In 4.16, when the options suspended on an `await` or a `yield`, the resume evaluated the specifier again, so every
call and getter in it ran once more for every suspension:

```js
let calls = 0;
const spec = () => { calls++; return "./m.js"; };
async function f() {
  await import(spec(), await Promise.resolve({}));
  return calls;   // 4.16.x / earlier 5.0: 2    5.x: 1
}
```

In an async function or an async generator, a suspension in either operand also failed to stop the call. It went on
to ask the host for the module, with the suspension's placeholder in place of the operand not yet produced.
`import(await name)` asked the module loader for a module named `undefined` before the real one, and
`import(name, { with: { type: await t } })` asked for `name` without its import attributes. A synchronous
`IModuleLoader` that throws for a specifier it does not know made that first request's exception escape the host's
`Evaluate` call; one that answers it saw a request the script never made. A generator's `yield` already stopped the
call there.

Now the specifier is evaluated once, the resume goes back into the options with it, and the loader is handed only the
requests the script makes. The same holds for `import.defer(…)` and `import.source(…)`, whose one operand is the
specifier. There is no switch back.

### 4.181 A `for await` loop left by a throw awaits its iterator's `return()` before the throw moves on ([#4354](https://github.com/sebastienros/jint/issues/4354))

A `for await` loop that ends early calls its iterator's `return()` and awaits what it answers. Then it hands on
whatever ended the loop. In 4.16, a loop ended by a throw skipped that await, so the throw reached the next `catch` a
microtask early. A `return()` that answered with a thenable never had its `then` called, and one that answered with a
rejected promise left that rejection unhandled:

```js
var log = [];
var src = { [Symbol.asyncIterator]() { return {
  next() { return { value: 1, done: false }; },
  return() { log.push("return"); return {}; } }; } };
(async () => { try { for await (var x of src) throw "E"; } catch (e) { log.push("caught"); } })();
Promise.resolve().then(() => log.push("t1")).then(() => log.push("t2"));
// 4.16.x / earlier 5.0: ["return", "caught", "t1", "t2"]    5.x: ["return", "t1", "caught", "t2"]
```

Now the throw waits for that await, as it does in other engines. A value or a native promise costs one microtask, and a
thenable costs two and has its `then` called. Whatever the promise settles with, the loop's own throw is still the one
handed on. A rejected promise is now handled, so `engine.Tasks.PromiseRejectionTracker` no longer reports it and no
`unhandledrejection` event fires for it. The throw still moves on at once when nothing is awaited: when there is no
`return()`, when reading or calling it throws, or when its promise's `constructor` getter throws.

This covers every way a throw leaves the loop: a `throw` in the body, a call that throws, a destructuring or an
assignment target in the loop head that throws, and a `using` or `await using` disposal that throws. It applies in
async functions, async generators and at the top level of a module. There is no switch back.

### 4.182 A module whose only `await` is an `await using` is evaluated asynchronously ([#4367](https://github.com/sebastienros/jint/issues/4367))

A module has top-level await when its body contains `await` outside every function, and an `await using` declaration
contains it. In 4.16, Jint looked only for an `await` expression or a `for await`, so a module whose only `await` was
an `await using` declaration was evaluated as a synchronous module. Its disposal waited for each result on the spot,
running the host's job queue inside the module's evaluation, and a module importing it ran straight after its body:

```js
// module "m"
globalThis.log = [];
Promise.resolve().then(() => log.push("tick"));
await using r = { [Symbol.asyncDispose]() { log.push("dispose"); } };

// module "main"
import "m";
log.push("main");
// 4.16.x / earlier 5.0: ["dispose", "main", "tick"]    5.x: ["dispose", "tick", "main"]
```

Now such a module is evaluated asynchronously, wherever the declaration sits: as a statement, in a block, a `for` header
or a `for`-`of` head, even in a branch that never runs. Each disposal is awaited as an `await` expression is. A module
importing it runs once the disposal has settled, and a module imported after it is evaluated while the disposal is
pending. A dispose that throws or rejects rejects the module's evaluation, which `Engine.Modules.Import` throws as
before, but that sibling has already run. `import defer` evaluates such a module up front, as it does any module with
top-level await, rather than on first access to its namespace. A promise a dispose method returns is resolved as
§4.177 describes, so a `constructor` getter that throws now rejects the module. For a host, such a module is now a
top-level-await module: `ModuleRecord.Evaluate()` returns a pending promise that needs the event loop pumped, and a
blocking `Engine.Modules.Import` of it from inside an event-loop job waits out `PromiseTimeout` and throws, where it
used to complete. There is no switch back.

### 4.183 A `for (await using … of …)` loop in an async generator suspends while it disposes, and a suspended body keeps its resource ([#4358](https://github.com/sebastienros/jint/issues/4358))

A `for`-`of` or `for await` loop whose head declares `using` or `await using` disposes each iteration's resource
when that iteration's body completes, and awaits each `await using` result. In an async function that await
suspended the function, but in an async generator Jint waited for the result on the spot. It ran the host's job
queue inside the `next()` call, so the rest of the body ran before the caller's next statement. A dispose whose
promise settled a microtask later could not settle there, and the request was rejected once
`Options.Constraints.PromiseTimeout` had passed:

```js
var log = [];
async function* g() {
    for (await using x of [{ [Symbol.asyncDispose]() { log.push("dispose"); } }]) { log.push("body"); }
    log.push("after");
}
var p = g().next();
log.push("called");
await p;
// 4.16.x / earlier 5.0: ["body", "dispose", "after", "called"]    5.x: ["body", "dispose", "called", "after"]
```

Now each of those awaits suspends the generator the way an `await` expression does, as a block's `await using`
does since §4.174. The request settles a microtask later for each await, and a request made meanwhile queues behind
it. A dispose that throws or rejects is thrown from the loop, or wrapped in a `SuppressedError` over the body's own
throw, as before. A `return()` request whose iteration then has an `await using` dispose reject no longer completes
the generator with the return value: the rejection replaces it, and a `catch` around the loop sees it. Since §4.185
the same holds for a dispose that throws without being awaited
([#4360](https://github.com/sebastienros/jint/issues/4360)).

Four neighbours changed with it:

- In every kind of function, a body that suspended at an `await` or a `yield` had its iteration's resource disposed
  at the suspension, while the body went on to use it. Now the resource is disposed once the body completes, whether
  it runs to its end or a `return()` or `throw()` resumption ends it. In
  `function* g() { for (using x of xs) { yield x; use(x); } }`, `x` is no longer disposed before `use(x)` runs.
- In an async function, once an `await using` dispose had made the loop wait, a `continue` naming an enclosing loop's
  label went on with the inner loop's next iteration. Now it continues the labelled loop.
- In the same position, a `break`, a `return` or a labelled jump closed the iterator and swallowed whatever its
  `return()` threw, and a `return()` answering something other than an object. Now the throw, or a `TypeError`,
  replaces the loop's completion, as it does when no dispose had to wait.
- With an `Interop.ExceptionHandler` that catches it, a CLR exception that escaped untranslated from the rest of an
  async function's body, once a block's or a `for` header's dispose await had resumed it, was dropped, and the
  function's promise never settled. Now it reaches the host, as one escaping after an `await` does.

A brace-less body, such as `for (using x of xs) yield x;`, that a `return()` or `throw()` resumption ends at its
`yield` used to have its resource disposed at that `yield`. Since §4.185 it is disposed once the resumption has ended
the body, as a braced body's is ([#4393](https://github.com/sebastienros/jint/issues/4393)).

A script that relied on the rest of the body having run by the time `next()` returned must await the request instead.
There is no switch back.

### 4.184 A class whose `extends` clause or computed key suspends resumes where it suspended ([#4395](https://github.com/sebastienros/jint/issues/4395))

A class's `extends` clause and its computed keys run in the frame around the class. An `await` or a `yield` in them
suspends that frame, and the resume should continue inside the class. In 4.16, it did not. In an async function, an
`await` in the `extends` clause made the whole function body run again from its first statement. In a generator, a
`yield` there made `next()` throw `TypeError: super class is not a constructor`:

```js
const log = [];
async function f() {
  log.push("start");
  class C extends (await Promise.resolve(Object)) {}
  log.push("end");
}
f();
// once the job queue has drained:
// 4.16.x / earlier 5.0: ["start", "start", "end"]    5.x: ["start", "end"]
```

A suspended computed key stopped the class, but the resume rebuilt the class from the start. The `extends` clause and
the keys before the suspended one ran again. The class's name was bound to `undefined` while the frame was suspended,
where reading it should throw a `ReferenceError`. In an async function, what ran after the class still ran in strict
mode, and a closure created before the class could see a different binding from the one the class was assigned to.
`V = class V extends (await b) {}` threw a `ReferenceError`. Now the class resumes where it suspended, and its name is
bound once it is defined. Each part runs once, in async functions, generators and async generators.

A decorator's expression runs in that frame too, before anything of the class exists. In 4.16, an `await` in one made
an async function run again from its first statement, as above. Now the class stops at the decorator and continues
there once its value is in, so the class is defined once and each decorator is evaluated and applied once. §4.187 says
what that took, and when a module whose only `await` is in a decorator is asynchronous.

A module has top-level await when its body has an `await` outside every function. An `await` in a class's `extends`
clause or in one of its computed keys counts, but one in a method, a field initializer or a static block does not. In
4.16, Jint did not look inside classes at all. A module whose only `await` was there was evaluated as a synchronous
module, so a module importing it ran straight after its body:

```js
// module "m"
globalThis.log = [];
Promise.resolve().then(() => log.push("t1")).then(() => log.push("t2"));
export class C extends (await Object) {}
log.push("m");

// module "main"
import "m";
log.push("main");
// 4.16.x / earlier 5.0: ["m", "main", "t1", "t2"]    5.x: ["t1", "m", "t2", "main"]
```

Now such a module is evaluated asynchronously, as §4.182 describes for `await using`. For a host it is a
top-level-await module, with the same consequences.

Two neighbours changed with it. When the `extends` clause throws, the class's own scope is left before a `catch` runs.
So a `catch` that reads a name the class also uses gets the outer binding, not a `ReferenceError`. And a getter, a
setter or a generator method in an object literal whose computed key awaits no longer adds a property named
`"undefined"` next to its own. There is no switch back.

### 4.185 A brace-less `for (using … of …)` body that throws disposes its resource ([#4393](https://github.com/sebastienros/jint/issues/4393))

A `for`-`of` or `for await` loop whose head declares `using` or `await using` disposes each iteration's resource
once that iteration's body completes, however it completes, and only then closes the iterator. A body without braces
that threw from inside an expression skipped that dispose: a call that throws, a `TypeError` such as `undefined.p`, an
`if` whose test throws, a nested loop whose head throws. So did a generator's `return()` or `throw()` resumption at a
`yield` in such a body, which since §4.183 left the resource undisposed, where 4.16 disposed it at the `yield` before
the resumption arrived:

```js
var log = [];
var res = { [Symbol.dispose]() { log.push("disposed"); } };
function f() { throw new Error("E"); }
try { for (using x of [res]) f(); } catch (e) { log.push("caught"); }
// 4.16.x / earlier 5.0: ["caught"]    5.x: ["disposed", "caught"]
```

Now such a body is disposed for exactly as the same statement in braces is. The dispose runs with the body's throw
or return completion. A dispose that throws over a throw is wrapped in a `SuppressedError`, and one that throws over a
`return()` replaces it, so a `catch` around the loop sees it. An `await using` result is awaited, suspending the
async function or async generator, before the iterator is closed and the throw moves on. A `throw` statement as the
body was always disposed for and is unchanged. A constraint, a cancellation or a host exception still leaves the loop
without disposing, as it leaves a block.

With it, a `return()` resumption whose iteration's dispose then throws without being awaited no longer completes the
generator with the return value, braces or not: the dispose's throw replaces it, as a rejected `await using` dispose's
already did ([#4360](https://github.com/sebastienros/jint/issues/4360)):

```js
var log = [];
function* g() {
    try { for (using x of [{ [Symbol.dispose]() { throw "D"; } }]) { yield 1; } } catch (e) { log.push("caught " + e); }
}
var it = g(); it.next();
it.return(5);
// 4.16.x / earlier 5.0: [] and {value: 5, done: true}    5.x: ["caught D"] and {value: undefined, done: true}
```

There is no switch back.

### 4.186 A `for await` loop left by an async generator's `return()` awaits its iterator's `return()` ([#4391](https://github.com/sebastienros/jint/issues/4391))

When an async generator's `return(value)` resumes it at a `yield` inside a `for await` loop, the loop ends with that
return. It calls its iterator's `return()` and awaits what that answers, as §4.181 describes for a throw. In 4.16 and
earlier 5.0 builds, this loop skipped the await, with or without braces around its body. The generator finished and
`return(value)` settled a microtask early, or two early when `return()` answered a thenable. A rejected promise from
`return()` was dropped. So was a promise of a non-object, which is a `TypeError`. Either way, the request resolved
with `{ value, done: true }`:

```js
var log = [];
var src = { [Symbol.asyncIterator]() { return {
  next() { return Promise.resolve({ value: 1, done: false }); },
  return() { log.push("return"); return Promise.reject("R"); } }; } };
async function* g() { for await (var x of src) { yield x; } }
var it = g();
it.next().then(() => it.return(5)).then(r => log.push("resolved " + r.value), e => log.push("rejected " + e));
// 4.16.x / earlier 5.0: ["return", "resolved 5"]    5.x: ["return", "rejected R"]
```

Now the return waits for that await, as a `return` statement in the loop's body always did. A rejection, a throw
from `return()` or a non-object it settles with replaces the return, so a `catch` around the loop sees it, and
otherwise rejects the request. An enclosing `finally` runs after the await. This applies to every loop head, including
`using` and `await using`, where the iteration's resource is disposed before the close. It applies to a sync iterable
under `for await` too: its close goes through `%AsyncFromSyncIteratorPrototype%.return`, which always answers a
promise, so even a loop over an array is one microtask later. A rejected promise is now handled, so
`engine.Tasks.PromiseRejectionTracker` no longer reports it. Nothing changes when there is no `return()`, when reading
or calling it throws, or for a sync generator's `for`-`of`. There is no switch back.

### 4.187 A suspended decorator resumes at itself, and an `await` in a class's own decorator is top-level ([#4399](https://github.com/sebastienros/jint/issues/4399))

A class's decorators run in the frame around the class, before anything of the class exists. Since §4.184, an `await`
or a `yield` in one stops the class until its value is in. Earlier 5.0 builds then evaluated the decorators again from
the first one. The decorators before the one that suspended ran twice, and so did the part of it before its `await`:

```js
const log = [];
async function f() {
  @(log.push("a"), (c) => c) @(log.push("b"), await ((c) => c)) class C {}
  log.push("end");
}
f();
// once the job queue has drained:
// earlier 5.0: ["a", "b", "a", "b", "end"]    5.x: ["a", "b", "end"]
```

A `yield*` in an earlier decorator started its delegation over. A generator that evaluated such a class in a loop also
kept a little more memory on every iteration until it finished. Now the class continues at the decorator that
suspended, and each decorator expression is evaluated once, in async functions, generators and async generators.

A module has top-level await when its body has an `await` outside every function (§4.182). The decorators proposal puts
a class's own decorators outside the class body, where that search finds an `await` as it finds one in the `extends`
clause. In 4.16 and earlier 5.0, such a module was evaluated synchronously:

```js
// module "m"
globalThis.log = [];
Promise.resolve().then(() => log.push("t1")).then(() => log.push("t2"));
export default @(await ((c) => c)) class {}
log.push("m");

// module "main"
import "m";
log.push("main");
// 4.16.x / earlier 5.0: ["m", "main", "t1", "t2"]    5.x: ["t1", "m", "t2", "main"]
```

Now it is evaluated asynchronously, with the consequences §4.182 describes. An `await` in the decorator of a method, a
field or an accessor still does not make a module asynchronous, because the proposal leaves those decorators out of the
search; such an `await` is then settled on the spot, blocking until its promise settles, as before. There is no switch
back.

### 4.188 A `for await` loop over a built-in iterator awaits each value, and a replaced `next` is called on every built-in iterator ([#4392](https://github.com/sebastienros/jint/issues/4392))

A `for await` loop over an object with no `Symbol.asyncIterator` wraps the object's sync iterator in an async one.
That wrapper awaits each value before the body sees it, and the loop awaits the wrapper's `return()` when it ends
early. A plain array, a string or a generator always went through it. In 4.16 and earlier 5.0 builds, a built-in
iterator object did not: `arr.values()`, `arr.keys()`, `arr.entries()`, a typed array's iterators, `map.entries()` and
the other Map and Set iterators, a string's `[Symbol.iterator]()`, `str.matchAll(re)`, a segments iterator, and the
`entries()`, `keys()` and `values()` of `Headers`, `FormData` and `URLSearchParams`. Jint stepped such an
iterator directly, so a promise it held reached the body unawaited, and each step and the close ran a microtask early:

```js
var log = [];
(async () => { for await (var x of [Promise.resolve(1)].values()) log.push(typeof x); })();
Promise.resolve().then(() => log.push("t1")).then(() => log.push("t2"));
// once the job queue has drained:
// 4.16.x / earlier 5.0: ["object", "t1", "t2"]    5.x: ["t1", "number", "t2"]
```

Now these iterators go through the wrapper too, as they do in other engines. Each step costs two microtasks and an
early close one, as for the array itself. A rejected promise among the values is thrown from the loop. A `return`
method the script gave the iterator object is called when the loop ends by `break`, `return` or a throw from the
body, and its answer is awaited, so a rejection or a non-object answer replaces a `break`. It is still not called when
the loop ends because an iterated promise rejected, where other engines call it. A `Symbol.asyncIterator` or
`Symbol.iterator` method the script gave the object is called, where Jint used to ignore both.

A `next` method the script replaced is now called too. Jint steps a built-in iterator natively only while reading its
`next` would find the built-in one, but in 4.16 only the array and typed-array iterators checked. The Map, Set, string,
`matchAll`, segments and web-API iterators, and the iterator of a wrapped CLR collection, were stepped natively whatever
their `next` was, whether the script set one on the iterator or replaced the one on its prototype:

```js
var s = new Set([1, 2]);
Object.getPrototypeOf(s.values()).next = function () { return { value: undefined, done: true }; };
[...s]
// 4.16.x / earlier 5.0: [1, 2]    5.x: []
```

This applies wherever an iterator is taken from such an object: spread, `Array.from`, destructuring, `new Map()` and
`new Set()`, `Promise.all`, a `for`-`of` over the collection, and the `for await` above. Destructuring a CLR list
(`const [a] = list`) still reads it by index and calls no `next`. A `for`-`of` whose operand is the iterator object
itself, and spread and `for`-`of` over a string primitive, ignored a replaced `next` too until §4.195. There is no
switch back.

### 4.189 A replaced `next` is read once, and a `for await` loop left early disposes a CLR enumerator ([#4408](https://github.com/sebastienros/jint/issues/4408))

Taking an iterator from an object reads the iterator's `next` method once, and every step then calls what was read. In
4.16 and earlier 5.0 builds, Jint read `next` a second time when the first read found a replacement. That happened for
the array and typed-array iterators and, once §4.188 made the other built-in iterators check their `next`, for any of
them that had a property of its own. A getter or a `Proxy` trap on `next` ran twice:

```js
var reads = 0;
var it = [1, 2].values();
var next = it.next.bind(it);
Object.defineProperty(it, "next", { get() { reads++; return next; } });
[...it];
reads
// 4.16.x / earlier 5.0: 2    5.x: 1
```

Now `next` is read once wherever §4.188 says a replacement is called.

A `for await` loop over a wrapped CLR collection now disposes the collection's `IEnumerator` when it ends early, by
`break`, `return` or a throw from the body, as a `for`-`of` loop does. In 4.16 and earlier 5.0 the `for await` loop left
it undisposed, so a `finally` block in a C# iterator method never ran. The same now holds for an async generator's
`return()` while it is suspended in such a loop, for `yield*` over the collection in an async generator, and for
`Array.fromAsync` when its mapping function throws. There is no switch back.

### 4.190 A decorator is evaluated where the decorators spec text puts it, and called with its receiver ([#4403](https://github.com/sebastienros/jint/issues/4403))

Jint now follows the decorators spec text ([tc39/ecma262#2417](https://github.com/tc39/ecma262/pull/2417)) in four
places where 4.16 and earlier 5.0 builds did not.

**Order.** A class's own decorators are still evaluated first. The decorators of a method, a field or an accessor were
evaluated with them, before the `extends` clause. Now each element's decorators are evaluated after the `extends`
clause and the elements before it, just before the element's key:

```js
const log = [];
const d = (name) => (log.push(name), () => {});
@(d("class")) class C extends (log.push("extends"), Object) {
  @(d("m")) static [(log.push("key m"), "m")]() {}
}
// 4.16.x / earlier 5.0: ["class", "m", "extends", "key m"]    5.x: ["class", "extends", "m", "key m"]
```

**Scope.** An element's decorators are evaluated in the class's own scope, as its computed keys are. Reading the
class's name there throws a `ReferenceError`. It used to read whatever the name meant around the class. A private name
used there is the class's own. It used to resolve against the scope around the class: to the private name of an
enclosing class with the same name, or, with no enclosing class, to a `NullReferenceException` out of `Execute`.

**Strictness.** A class's own decorators run as the code around the class does, so they are sloppy in a sloppy script.
They used to run as strict code. So did an arrow function created in one:

```js
// a sloppy script
@(registered = (c) => c) class C {}
typeof registered
// 4.16.x / earlier 5.0: ReferenceError: registered is not defined    5.x: "function"
```

The rest of the class is strict, as before: the `extends` clause, the elements' decorators and the body. The spec text
calls every part of a class strict mode code, but test262 and Jint's parser treat the class's own decorator list as
part of the code around it, and Jint follows test262.

**Receiver.** A decorator is called with the `this` a call through the same expression would get. `@obj.dec` and
`@(obj.dec)` call `dec` with `obj`, and an identifier found through a `with` object is called with that object. All
of these used to get `undefined`. `@dec`, `@make()` and `@(0, obj.dec)` still get `undefined`:

```js
const registry = { classes: [], add(c) { this.classes.push(c); } };
@registry.add class C {}
registry.classes.length
// 4.16.x / earlier 5.0: TypeError    5.x: 1
```

§4.184 and §4.187 describe a decorator as running before anything of the class exists; that now holds for the
class's own decorators only. When a decorator is applied is §4.194. There is no switch back.

### 4.191 `DataView.prototype.byteLength` and `byteOffset` answer 0 for an out-of-bounds view instead of throwing ([#4411](https://github.com/sebastienros/jint/pull/4411))

A `DataView` is out of bounds when its buffer is detached, or when a resizable buffer shrinks below the view. In 4.16
and earlier 5.0 builds, reading `byteLength` or `byteOffset` of such a view threw a `TypeError`, as ECMAScript 2024
specified. [tc39/ecma262#3972](https://github.com/tc39/ecma262/pull/3972) changed both getters to answer `+0`
instead, and test262 now asserts it:

```js
var buffer = new ArrayBuffer(8);
var view = new DataView(buffer, 4, 2);
buffer.transfer();
[view.byteLength, view.byteOffset]
// 4.16.x / earlier 5.0: TypeError    5.x: [0, 0]
```

Every read and write through the view still throws a `TypeError`. Once a resizable buffer grows back, both getters
report the view's real size and offset again. A script that put a `try` around `view.byteLength` to find out whether
the buffer was detached should read `view.buffer.detached` instead. There is no switch back.

### 4.192 `Intl.Locale.prototype.getTextInfo().direction` is the script's direction, and can be `undefined` ([#4411](https://github.com/sebastienros/jint/pull/4411))

In 4.16 and earlier 5.0 builds, `direction` was the .NET culture's `TextInfo.IsRightToLeft`, so it depended on the
machine's globalization data. It ignored a script subtag that disagreed with the language and answered `"ltr"` for any
tag the culture data did not know. ECMA-402's
[TextDirectionOfLocale](https://tc39.es/ecma402/#sec-textdirectionoflocale) takes the locale's script subtag, or its
likely script when it has none, and reads that script's direction from CLDR's script metadata. A script whose
direction is unknown or unlisted, or a language with no likely script, answers `undefined`:

```js
["en-Arab", "tlh", "und-Zyyy", "ar-Zxxx"].map(t => String(new Intl.Locale(t).getTextInfo().direction))
// 4.16.x / earlier 5.0: ["ltr", "ltr", "ltr", "ltr"]    5.x: ["rtl", "undefined", "undefined", "undefined"]
```

The answer no longer depends on the machine, and `"ar"`, `"he"`, `"fa"` or `"en"` answer as they did. The result
still has its own `direction` property when its value is `undefined`. There is no switch back.

### 4.193 A `finally` block runs when the `catch` parameter's binding throws ([#4336](https://github.com/sebastienros/jint/issues/4336))

When a `catch` clause's parameter cannot be bound, for example because it destructures `null` or a default
initializer throws, the `finally` block of the same `try` statement now runs before the error leaves it. In 4.16 and
earlier 5.0 builds, the error escaped the `try` statement straight away and the `finally` block was skipped:

```js
const log = [];
try {
  try { throw null; }
  catch ({ x }) { log.push("catch"); }
  finally { log.push("finally"); }
} catch (e) {
  log.push(e.constructor.name);
}
log.join(",")
// 4.16.x / earlier 5.0: "TypeError"    5.x: "finally,TypeError"
```

The `catch` block itself still does not run, and the error that leaves the `try` statement is the same one, unless
the `finally` block replaces it with its own `return`, `throw`, `break` or `continue`. The same holds in a generator
or an async function, including when the parameter's pattern suspends on a `yield` or an `await` before it throws.
There is no switch back.

### 4.194 Decorators are applied when the decorators spec text applies them, and a decorator's context has `access` ([#4413](https://github.com/sebastienros/jint/issues/4413))

§4.190 moved where a decorator is *evaluated*. This moves when it is *applied*, and what the context object a
decorator gets holds, to the decorators spec text ([tc39/ecma262#2417](https://github.com/tc39/ecma262/pull/2417)).

**Element decorators run after every element is evaluated.** Each element's decorators used to run as soon as that
element was defined, between the keys of the elements around it. Now every key and every decorator expression is
evaluated first. Then the decorators are applied in four groups: static methods, getters, setters and accessors; the
instance ones; static fields; instance fields. Each group runs in source order:

```js
const log = [];
const d = (name) => () => { log.push(name); };
class C {
  @(d("field")) x;
  @(d("method")) m() {}
  @(d("static method")) static s() {}
}
// 4.16.x / earlier 5.0: ["field", "method", "static method"]    5.x: ["static method", "method", "field"]
```

The initializers that the decorators of a field or an accessor return now run outermost first. With
`@a @b x = 1`, `a`'s initializer gets `1` and `b`'s gets what `a`'s returned. It used to be the other way round.
This is what the spec text intends rather than what its steps say. Read literally, they run the field's own
initializer after the decorators', so its value always wins: `@add1 @times2 x = 3` would give `3`.
[tc39/proposal-decorators#569](https://github.com/tc39/proposal-decorators/issues/569) reports that as a bug in the
text. Jint gives the intended `8`, as Babel and the test262 tests proposed for decorators do.

**Class decorators run before the static fields and blocks.** They used to run last, so a static field or a static
block saw the undecorated class, both as `this` and through the class's own name. Methods saw it through the name too.
Now the class binding holds the class that the decorators returned, and the static fields and blocks run against
that class. A static field is defined on the decorated class, not on the class it replaced:

```js
let inside;
const replace = (c) => class extends c {};
@replace class C {
  static { inside = this; }
}
inside === C
// 4.16.x / earlier 5.0: false    5.x: true
```

The `addInitializer` callbacks of a class's static half now run where the spec text puts them. A static method's run
before the static fields, a static field's right after that field, and the class's own after the last static block.
They used to run together after the static blocks. The instance-side callbacks are §4.197.

**The context object.** An element's context now has an `access` object. It has `get` for a field, method, getter
or accessor, and `set` for a field, setter or accessor. It always has `has`. Each takes the object to read, write or
check, through the element's key or its private name. The context's members come in the spec text's order: `kind`,
`access`, `static`, `private`, `name`, `addInitializer`. A class's context has only `kind`, `name` and
`addInitializer`; it used to have `static` and `private` as well. A private element's `name` now includes the `#`
(`"#x"`, not `"x"`). Calling `addInitializer` after its decorator has returned throws a `TypeError`. So does an
accessor decorator that returns a `get` or a `set` that is not a function, where Jint used to keep the value. A
non-function `init`, and a return value that is neither an object nor `undefined`, already threw.

There is no switch back.

### 4.195 A `for`-`of` over an iterator object calls its `Symbol.iterator` and `next`, and iterating a string calls a replaced `next` ([#4405](https://github.com/sebastienros/jint/issues/4405))

Taking an iterator from an object calls the object's `Symbol.iterator` method and reads `next` off what it returns. A
built-in iterator object inherits its `Symbol.iterator` from `Iterator.prototype`, and that method returns the iterator
itself. In 4.16 and earlier 5.0 builds, a `for`-`of` loop whose operand was a built-in iterator object (`arr.values()`,
`map.entries()`, `str.matchAll(re)` and the others §4.188 lists) used the object as its iterator without reading
either. A `Symbol.iterator` method the script gave the object or one of its prototypes was never called, and neither was
a `next` the script set on the iterator or on its prototype:

```js
var a = [1, 2].values();
a[Symbol.iterator] = () => [9].values();
var log = [];
for (var x of a) log.push(x);
log
// 4.16.x / earlier 5.0: [1, 2]    5.x: [9]
```

Now the loop calls whatever `Symbol.iterator` resolves to, as spread, `Array.from` and destructuring of the iterator
object already did. It throws a `TypeError` when that method is missing, is not callable or returns a non-object, where
the loop used to iterate the object anyway.

Spread, `for`-`of`, `Array.from`, destructuring, `new Set()` and `yield*` over a string primitive iterate its
characters without creating a string iterator object. In 4.16 and earlier 5.0 builds they did so even when the script
had replaced `next` on the string iterator prototype. Now that `next` is called:

```js
Object.getPrototypeOf(""[Symbol.iterator]()).next = () => ({ done: true });
[..."ab"]
// 4.16.x / earlier 5.0: ["a", "b"]    5.x: []
```

An iterator object or a string whose `Symbol.iterator` and `next` are the built-in ones is still stepped natively.
There is no switch back.

### 4.196 A `for await` loop and `Array.fromAsync` call the `next` they read once, and a CLR enumerator that runs out is disposed ([#4410](https://github.com/sebastienros/jint/issues/4410))

A `for await` loop and `Array.fromAsync` read the iterator's `next` method once, when they take the iterator, and
every step calls what was read. In 4.16 and earlier 5.0 builds, both read `next` again on every step. A getter on
`next` ran once more per step, and a `next` replaced during the loop was called from the following step on:

```js
var reads = 0, i = 0;
var source = { [Symbol.asyncIterator]() {
  return { get next() { reads++; return () => Promise.resolve({ value: ++i, done: i > 3 }); } };
} };
(async () => { for await (var x of source); })();
// once the job queue has drained:
// 4.16.x / earlier 5.0: reads === 5    5.x: reads === 1
```

This applies to whatever a `Symbol.asyncIterator` method answers, an async generator object and a built-in iterator
among them. An object with only a `Symbol.iterator` already had its `next` read once. A `next` that was not a function
when it was read now fails the first step with a `TypeError`, even if the object has a callable `next` by then.

A wrapped CLR collection's `IEnumerator` is now disposed when the iteration runs out, as a C# `foreach` disposes it.
In 4.16 and earlier 5.0 builds only an iteration that ended early disposed it, so an enumerator that releases a
reader, a connection or a lock in `Dispose` still held it after a `for`-`of`, a spread or `Array.from` had run to the
end. A C# iterator method's `finally` was not affected, since it runs when the method runs out. A step after the end
answers done without calling `MoveNext` on the disposed enumerator. A loop over a wrapped dictionary that ends early
now disposes the enumerator over the dictionary's keys, which it never did: a `break`, a `return` or a throw from the
body, or a destructuring that reads fewer entries than the dictionary has. So does `Array.fromAsync` whose mapping
function throws, when a `Symbol.asyncIterator` method answered a CLR collection's iterator. A step that throws — the
host's `MoveNext` or `Current`, or a dictionary's value read — now disposes the enumerator as well, and the iterator
answers done from then on. A `Dispose` that throws while a destructuring or `Array.from` is already leaving by a throw
no longer replaces that throw, as it already did not for a `for`-`of`. There is no switch back.

### 4.197 A decorator's instance `addInitializer` callbacks run where the decorators spec text puts them, and leave no `"undefined"` property ([#4421](https://github.com/sebastienros/jint/issues/4421))

The callbacks that an instance element's decorators pass to `context.addInitializer` now run where the decorators
spec text ([tc39/ecma262#2417](https://github.com/tc39/ecma262/pull/2417)) runs them as an instance is initialized.
Those of a method, a getter or a setter run before the instance fields are defined. Those of a field or an
`accessor` run right after that field or accessor is initialized. In 4.16 and earlier 5.0 builds they all ran after
the last instance field. Jint ran them through an extra field with no name, so every instance of such a class also
got an own property named `"undefined"`:

```js
const log = [];
const init = (name) => (value, context) => { context.addInitializer(() => log.push("init " + name)); };
class C {
  @init("m") m() {}
  @init("x") x = log.push("x");
  y = log.push("y");
}
const c = new C();
[log.join(), Object.hasOwn(c, "undefined")]
// 4.16.x / earlier 5.0: ["x,y,init m,init x", true]    5.x: ["init m,x,init x,y", false]
```

A base class runs them before its constructor body, and a derived class when `super()` returns, as it does its
fields. A callback that throws now ends the construction before the fields after it are defined. A callback that
freezes the instance once its last field is defined no longer makes the construction throw, as it did when the frozen
instance was then given its `"undefined"` property. There is no switch back.

### 4.198 Closing a built-in iterator calls a `return` the script added ([#4406](https://github.com/sebastienros/jint/issues/4406))

A loop or a destructuring that stops before an iterator is done closes it: it reads `return` off the iterator and
calls it. No built-in iterator has a `return`, but a script can add one, on the iterator itself, on its prototype, on
`Iterator.prototype` or on `Object.prototype`. In 4.16 and earlier 5.0 builds Jint never looked for one when it closed
a built-in iterator: one over an array, a typed array, a `Map`, a `Set` or a string, one from `matchAll`, from
`Intl.Segmenter`, from a wrapped CLR collection, or from `Headers`, `FormData` or `URLSearchParams`:

```js
var log = [];
Object.getPrototypeOf([].values()).return = function () { log.push("closed"); return {}; };
for (var x of [1, 2]) break;
var [a] = [1, 2];
log
// 4.16.x / earlier 5.0: []    5.x: ["closed", "closed"]
```

The `return` is now called by:

- a `for`-`of` left by `break`, `return`, a throw or a `continue` to an outer loop, and a generator's `return()` while
  it is suspended inside one;
- a destructuring or a function parameter's array pattern that stops before the end, including an empty pattern;
- `Array.from` whose mapping function throws, and the other built-ins that close an iterator on failure;
- `yield*` handed a `throw()` its delegate has no `throw` for;
- a `for await` over a sync iterable whose element is a rejected promise;
- a `for await` whose `Symbol.asyncIterator` method answers a built-in iterator.

A `return` that throws, that is not a function, or that answers something other than an object now makes such a
close throw, unless the loop is already leaving by a throw, which wins. A `for`-`in` loop still closes nothing, and
neither does an iteration that runs to its end. `Math.sumPrecise` and the `entryTypes` list of
`PerformanceObserver.prototype.observe` used to close the iterator after it had run out. Now they close it only when
they throw.

To call the `return`, destructuring an array (`var [a] = arr`) and an array parameter (`function f([a])`) now create
the array's iterator whenever a `return` is on its chain. Without one, they still read the array by index. The
iterator for a string primitive inherits the string iterator prototype, as the specified one does, so it never finds
a `return` set on `%ArrayIteratorPrototype%`. Neither does an `Intl.Segmenter` segments iterator, which inherits a
prototype of its own since §4.204.

A function parameter's array pattern now steps its iterator one element at a time. Each element's default is
evaluated before the next step, and the iterator is closed only after every default has run, or with the throw of a
default that throws. In 4.16 and earlier 5.0 builds it took every element before running any default, and closed the
iterator before the defaults:

```js
var log = [];
var iterable = { [Symbol.iterator]() { return {
  next() { log.push("next"); return { value: undefined, done: false }; },
  return() { log.push("return"); return {}; } }; } };
(function ([a = log.push("default a"), b = log.push("default b")]) {})(iterable);
log
// 4.16.x / earlier 5.0: ["next", "next", "return", "default a", "default b"]
// 5.x: ["next", "default a", "next", "default b", "return"]
```

Such a pattern that runs its iterator to the end no longer closes it. In 4.16 and earlier 5.0 builds it called
`return` after the iterator had answered done, for any iterator that had a `return`. An empty pattern
(`function f([])`) now closes the iterator, which it never did.

A wrapped CLR collection's iterator still disposes its `IEnumerator` when it is closed. When the script has given it a
`return`, the `return` is called first and the enumerator is disposed after it, also when the `return` throws or
answers something other than an object. A `for await` disposes once the promise the `return` answered has settled. In
4.16 and earlier 5.0 builds the enumerator was disposed and the `return` never called. The iterator answers done from
then on, so a later loop over the same iterator object finds nothing to step.

If `Dispose` throws while a throw is already leaving the close, the `Dispose` exception is discarded and that throw
wins. The throw can be the loop's own, what the `return` threw, or the `TypeError` for its non-object answer. A
`yield*` in an async generator that closes a CLR collection's iterator for want of a `throw` now disposes it too. A
step that throws still disposes the enumerator and calls no `return`. There is no switch back.

### 4.199 Spread and array destructuring call a replaced `next` on the array iterator prototype ([#4418](https://github.com/sebastienros/jint/issues/4418))

Spreading or destructuring an array takes an iterator from it: `Array.prototype.values` answers an array iterator, and
every step calls the `next` read off that iterator. In 4.16 and earlier 5.0 builds, spread in an array literal, a call
or `new`, and array destructuring in a declaration, an assignment, a parameter, a `for`-`of` head or a `catch`
parameter read the array by index whenever its `Symbol.iterator` was `Array.prototype.values`. A `next` the script had
put on the array iterator prototype was never called:

```js
Object.getPrototypeOf([][Symbol.iterator]()).next = () => ({ done: true });
var arr = [1, 2];
var [x] = arr;
[[...arr], x]
// 4.16.x / earlier 5.0: [[1, 2], 1]    5.x: [[], undefined]
```

Now they call it, as `for`-`of`, `Array.from`, `new Set()` and `yield*` over an array already did, and a getter on
`next` runs once per destructuring as it did once per spread. The same holds for destructuring a host
`ArrayLikeObject` whose `Symbol.iterator` is `Array.prototype.values`, and a wrapped CLR list, whose iterator inherits
that `next`. An array whose `Symbol.iterator` and `next` are both the built-in ones is still read by index. There is no
switch back.

### 4.200 `yield*` calls the `next` it read once ([#4424](https://github.com/sebastienros/jint/issues/4424))

`yield*` reads its delegate's `next` once, when it takes the iterator, and every step calls what was read. Before,
`yield*` read `next` a second time before the first step for some delegates Jint steps natively. In 4.16 those were
the iterators of an array, a typed array and an `arguments` object. Earlier 5.0 builds added a built-in iterator object
that has a property of its own, such as a `Set`, `Map`, string or CLR collection iterator, which 4.16 read once. A
getter on `next` ran twice, and a `next` replaced while the first read ran was the one called:

```js
var P = Object.getPrototypeOf([][Symbol.iterator]());
var d = Object.getOwnPropertyDescriptor(P, "next");
var reads = 0;
Object.defineProperty(P, "next", { get() { reads++; return d.value; }, configurable: true });
for (var x of (function* () { yield* [1, 2]; })());
reads
// 4.16.x / earlier 5.0: 2    5.x: 1
```

An async generator read it twice as well when a `Symbol.asyncIterator` method answered such an iterator. A `next` that
was not a function when it was read now fails the first step with a `TypeError`, even if the delegate has a callable
`next` by then. There is no switch back.

### 4.201 Returning from a generator suspended in `yield*` disposes a CLR collection's enumerator ([#4429](https://github.com/sebastienros/jint/issues/4429))

A generator suspended in `yield*` passes a `return()` on to the delegate: it calls the delegate's `return`, or finishes
with the value it was given when there is none. In 4.16 and earlier 5.0 builds, a delegate that was a wrapped CLR
collection, or an iterator it handed out, kept its `IEnumerator` undisposed after that, in a generator and in an async
generator. The one exception was an async generator delegating to the collection itself with no `return` on its
iterator:

```js
// host: engine.SetValue("list", list);   // an IEnumerable whose enumerator counts its Dispose calls
function* g() { yield* list; }
const it = g(); it.next(); it.return(1);
// 4.16.x / earlier 5.0: not disposed    5.x: disposed once
```

Now the enumerator is disposed when the delegation ends: at once if there is no `return`, and otherwise after the
`return` answers done, throws, or answers something other than an object. An async generator disposes it once that
answer has settled. A `return` that answers not done keeps the delegation going, so the enumerator stays for the
steps after it. If `Dispose` throws while the `return`'s throw or `TypeError` is leaving, that throw wins. There is no
switch back.

### 4.202 The async iterator helpers call the `next` they read once ([#4419](https://github.com/sebastienros/jint/issues/4419))

The `AsyncIterator.prototype` helpers read the iterator's `next` method once, when they take the iterator, and every
step calls what was read. That covers `map`, `filter`, `take`, `drop`, `flatMap`, `reduce`, `toArray`, `forEach`,
`some`, `every` and `find`, and the wrapper `AsyncIterator.from` answers. In 4.16 and earlier 5.0 builds they read
`next` again on every step. A getter on `next` ran once more per step, and a `next` replaced during the iteration was
called from the following step on:

```js
var reads = 0, i = 0;
var source = { get next() { reads++; return () => Promise.resolve({ value: ++i, done: i > 3 }); } };
AsyncIterator.prototype.toArray.call(source);
// once the job queue has drained:
// 4.16.x / earlier 5.0: reads === 5    5.x: reads === 1
```

A `next` that was not a function when it was read now fails the first step with a `TypeError`, even if the object has
a callable `next` by then. `AsyncIterator.from` now reads `next` before it checks whether the iterator is already an
`AsyncIterator`, and also when it then answers that iterator itself; it used to read `next` only to wrap one. The
`Iterator.prototype` helpers and `Iterator.from` already read it once.

`flatMap` steps each inner iterator through the `next` it read once too. A mapper answering an object with no `next`
and no iterator method now rejects the step with a `TypeError` and closes the source iterator; in 4.16 and earlier 5.0
builds that object was skipped. After an inner iterator's `next` throws, `return()` on the helper no longer calls that
inner iterator's `return`. There is no switch back.

### 4.203 `Intl.DurationFormat` shows a unit by default where the spec says `"always"` ([#4434](https://github.com/sebastienros/jint/pull/4434))

`Intl.DurationFormat` now resolves each unit's `*Display` option the way
[GetDurationUnitOptions](https://tc39.es/ecma402/#sec-getdurationunitoptions) does. A unit's default display is `"always"`
in three cases: when its own style option was given (`{ hours: 'long' }`), when it is hours, minutes or seconds under
`style: 'digital'`, and when it is minutes or seconds after a numeric unit (`{ hours: 'numeric' }`). In 4.16 and earlier
5.0 builds every `*Display` option defaulted to `"auto"`, so a zero unit in those positions was left out, and
`resolvedOptions()` reported `"auto"`:

```js
new Intl.DurationFormat('en', { style: 'digital' }).format({ seconds: 1 });
// 4.16.x / earlier 5.0: "00:01"         5.x: "0:00:01"
new Intl.DurationFormat('en', { hours: 'numeric' }).format({ hours: 1 });
// 4.16.x / earlier 5.0: "1"             5.x: "1:00:00"
new Intl.DurationFormat('en', { hours: 'long' }).format({ minutes: 1 });
// 4.16.x / earlier 5.0: "1 min"         5.x: "0 hours, 1 min"
```

A fractional sub-second unit set to `"always"`, such as `{ milliseconds: 'numeric', millisecondsDisplay: 'always' }` or
`{ style: 'digital', millisecondsDisplay: 'always' }`, now throws a `RangeError` from the constructor, as the spec and
V8 do; it used to be accepted. There is no switch back.

### 4.204 `Iterator.prototype` has no `next`, and a segments iterator has a prototype of its own ([#4407](https://github.com/sebastienros/jint/issues/4407))

Each built-in iterator prototype has a `next` of its own: the array iterator prototype, the `Map`, `Set`, string and
`matchAll` iterator prototypes, and those of `Headers`, `FormData` and `URLSearchParams`. `Iterator.prototype`, which
they all inherit, has none. In 4.16 and earlier 5.0 builds it had one too. Deleting a kind's `next` uncovered it, so the
iterators of that kind went on iterating, and a class extending `Iterator` inherited it:

```js
delete Object.getPrototypeOf([].values()).next;
[...[1, 2]]
// 4.16.x / earlier 5.0: [1, 2]    5.x: TypeError
Object.hasOwn(Iterator.prototype, "next")
// 4.16.x / earlier 5.0: true    5.x: false
```

Now a deleted `next` leaves nothing to inherit. A loop, a spread, a destructuring, `Array.from` or `yield*` over such an
iterator throws a `TypeError`, unless the script has put a `next` higher up the chain, which is then called.

An `Intl.Segmenter` segments iterator now inherits a prototype of its own. Its `Symbol.toStringTag` is
`"Segmenter String Iterator"`, and it inherits `Iterator.prototype`. In 4.16 and earlier 5.0 builds the iterator
inherited the array iterator prototype:

```js
var it = new Intl.Segmenter().segment("ab")[Symbol.iterator]();
Object.prototype.toString.call(it)
// 4.16.x / earlier 5.0: "[object Array Iterator]"    5.x: "[object Segmenter String Iterator]"
```

So a `next` or a `return` set on the array iterator prototype no longer reaches a segments iterator, and one set on the
segments iterator's prototype no longer reaches an array. The prototype is the one of the realm whose
`Intl.Segmenter.prototype.segment` created the segments object. It used to be the array iterator prototype of whichever
realm was running. There is no switch back.

### 4.205 Spread and array destructuring read an array's `Symbol.iterator` once ([#4426](https://github.com/sebastienros/jint/issues/4426))

Taking an iterator from a value reads its `Symbol.iterator` once and calls what that read found. In 4.16 and earlier
5.0 builds, spread over an array (in an array literal, a call, `new` or `super(...)`) read it twice, once to take the
iterator and once more to check whether the array could be read by index. Array destructuring (in a declaration, an
assignment, a parameter, a `for`-`of` head or a `catch` parameter) read it twice when it was not
`Array.prototype.values`:

```js
let reads = 0;
const arr = [1, 2];
const values = arr[Symbol.iterator];
Object.defineProperty(arr, Symbol.iterator, { get() { reads++; return values; } });
[...arr];
reads
// 4.16.x / earlier 5.0: 2    5.x: 1
```

A getter on `Symbol.iterator` now runs once per spread or destructuring. What it answers is what iterates, even if a
second read would have answered something else. Before, a spread whose getter answered a method of the script's
first and then `Array.prototype.values` called that method and then read the array by index anyway. A destructuring
read the array's iterator from the second answer.

The check now runs after the read. Destructuring therefore calls a `next` or a `return` that the getter put on the
array iterator prototype while it ran. Before, the check had already passed, and the array was read by index. The same
holds for a host `ArrayLikeObject` whose `Symbol.iterator` is `Array.prototype.values`. An array whose
`Symbol.iterator` and iterator `next` are both the built-in ones is still read by index. There is no switch back.

### 4.206 `Intl.ListFormat` iterates its argument as the spec says, and calls the `next` it read once ([#4438](https://github.com/sebastienros/jint/issues/4438))

`Intl.ListFormat.prototype.format` and `formatToParts` take an iterator from their argument, read its `next` method
once, and call what was read on every step. In 4.16 and earlier 5.0 builds they read `next` again on every step, so a
getter on `next` ran once more per step and a `next` replaced during the iteration was called from the following step
on:

```js
var reads = 0, it = ['a', 'b'].values(), next = it.next.bind(it);
Object.defineProperty(it, 'next', { get() { reads++; return next; } });
new Intl.ListFormat('en').format({ [Symbol.iterator]() { return it; } });
reads
// 4.16.x / earlier 5.0: 3    5.x: 1
```

Every argument but `undefined` now goes through its `Symbol.iterator`, which changes what some arguments produce:

- A string is split by code point, not by UTF-16 code unit: `format('a😀')` is `'a and 😀'`, where it used to format
  the two halves of the emoji as separate elements.
- An array is read through its iterator, so a replaced `Symbol.iterator` or array iterator `next` is called, and
  elements added during the iteration are included.
- An object with no `Symbol.iterator`, such as `{ length: 2, 0: 'a', 1: 'b' }`, throws a `TypeError`. It used to be
  formatted as an array-like.
- A `Symbol.iterator` that answers a primitive, and a `next` that answers one, throw a `TypeError`. Both used to end the
  list quietly.

A non-string element still throws a `TypeError` and closes the iterator. The `TypeError` is now what is thrown even
when the iterator's `return` throws, and a `return` added to the array iterator prototype is called for an array.
There is no switch back.

### 4.209 Array destructuring calls a `Symbol.iterator` the script gave a wrapped CLR collection ([#4427](https://github.com/sebastienros/jint/issues/4427))

Array destructuring takes an iterator from its value: it reads the value's `Symbol.iterator` and calls what it found.
In 4.16 and earlier 5.0 builds, destructuring a wrapped CLR list, array or other indexed collection (in a
declaration, an assignment, a `for`-`of` head or a `catch` parameter) read the collection by index, even after the
script had given the wrapper a `Symbol.iterator` of its own. It could do that with `Object.defineProperty`, or by
assignment when `Options.Interop.AllowWrite` is set. The script's method was never called:

```js
// host: engine.SetValue("list", new List<int> { 1, 2 });
Object.defineProperty(list, Symbol.iterator, { value: function* () { yield 9; }, configurable: true });
const [a] = list;
[a, ...list]
// 4.16.x / earlier 5.0: [1, 9]    5.x: [9, 9]
```

Now destructuring calls it, as spread, a function parameter, `for`-`of` and `Array.from` already did, and a getter
there runs once. Once the property is deleted, the wrapper's own iterator, which enumerates the collection, comes
back. A wrapper whose `Symbol.iterator` is still its own is still read by index. There is no switch back.

### 4.210 The web APIs read `Symbol.iterator` once to tell a sequence from the alternative, and `Headers` refuses a non-callable one ([#4449](https://github.com/sebastienros/jint/issues/4449))

Several web APIs take either a sequence or something else in the same argument. They read the argument's
`Symbol.iterator` once to decide, and iterate with the method that read found. Earlier previews read it a second
time to take the iterator, so a getter on `Symbol.iterator` ran twice:

```js
let reads = 0;
const init = [["a", "1"]];
const it = init[Symbol.iterator];
Object.defineProperty(init, Symbol.iterator, { get() { reads++; return it; } });
new Headers(init);
reads
// earlier previews: 2    5.x: 1
```

The arguments that changed are:

- the `Headers` constructor's argument, and the `headers` member of `new Request`, `new Response` and `fetch`;
- the transfer list of `MessagePort.prototype.postMessage`, `Worker.prototype.postMessage` and a dedicated worker's
  `postMessage`;
- the `WebSocket` constructor's `protocols`;
- `IDBDatabase.prototype.transaction`'s store names, and the key path of `createObjectStore` and `createIndex`.

A getter that answers a method on the first read and `undefined` on a later one now iterates with that method. Before,
the second read found nothing and threw a `TypeError`.

`Headers` also checks what the read found the way the rest already did. A `Symbol.iterator` that is neither callable
nor `undefined` or `null`, such as `42`, now throws a `TypeError` (a rejection from `fetch`). Before, the argument was
read as a record of its own properties. `undefined` and `null` still select the record. Node's `Headers` reads such an
argument as a record too; WebIDL's union conversion says it is a `TypeError`. There is no switch back.

### 4.211 A thrown primitive's stack trace has every frame it was thrown through ([#4461](https://github.com/sebastienros/jint/issues/4461))

A throw leaves each function body it passes through as a new exception, and each of those used to build the
stack trace again when the thrown value was a primitive. An object or an error carries the trace built where it
was thrown; a primitive had nowhere to keep one. By the time the throw reached the host, the frames it had left
were gone:

```js
// app.js
function parse(text) {
    throw 'bad input';
}
function load() {
    return parse('');
}
// main.js
load();
// earlier previews: "    at app.js:2:11"
// 5.x:              "    at parse (app.js:2:11)
    at load (app.js:5:12)
    at main.js:1:1"
```

The trace is now built once, where the throw first leaves a function body, and the throw carries it from there,
so a primitive reports the same frames an object or an error thrown at the same place reports. Building it at
every body also rendered every frame still on the stack each time, so a primitive thrown through d frames cost
O(d²): at a depth of 4,000 a single throw took over a second, even when a script caught it.

**What could break:** a test comparing `JavaScriptException.JavaScriptStackTrace` against a hard-coded string
for a thrown primitive, which now has the frames between the throw and the host. A thrown object, a thrown error
and a primitive thrown again with `throw e` are unchanged: the last is a new throw, and its trace starts where it
was thrown again. `Options.Interop.BuildCallStackHandler` is asked for the frames of one trace per throw, instead
of one trace for every body the throw leaves.

### 4.212 IANA Link names resolve without system aliases and use their target's metazone ([#4479](https://github.com/sebastienros/jint/issues/4479))

IANA Link names such as `US/Eastern`, `GB` and `Europe/Kiev` now resolve when the system's time-zone database
does not install the Link itself. `Intl.DateTimeFormat` also gets its `timeZoneName` from CLDR metazone data,
so output changes for about 100 Link names on every platform (`Eastern` becomes `EST`, `Kiev` becomes `EET`).
Links that cross a country boundary keep their own names: `Indian/Reunion` formats as `Réunion Time`, not
`Gulf Standard Time`.

Temporal resolves the same Link names on .NET Framework, where these IDs previously raised a `RangeError`.
The legacy POSIX IDs `CST6CDT`, `EST5EDT`, `MST7MDT` and `PST8PDT` also resolve on systems without
`tzdata-legacy`, using the corresponding US zone as an approximation; their rules match from 1967 onward.
There is no switch back.

### 4.213 A template literal with a long substitution returns a deferred string ([#4460](https://github.com/sebastienros/jint/issues/4460))

A template literal now joins a substitution that is already a long string the way `+` does (§4.27): once the
result reaches 512 characters it is kept as a deferred two-operand node rather than copied into the growing
text, so an accumulating template (`` s = `${s}x` ``) is linear rather than quadratic, and prepending
(`` s = `x${s}` ``) stops copying the whole left operand on every iteration.

**What could break:** the same three host-visible effects §4.27 lists for `+`, and nothing a script can see —
the value is the string it stands for for equality, `length`, every `String.prototype` method and
`JSON.stringify`:

- `` engine.Evaluate("`${big}`") `` may hand back a `JsString` **subclass** (a `RopeString`). `is JsString`,
  `AsString()`, `ToString()` and `ToObject()` are unaffected, but an exact-type test
  (`result.GetType() == typeof(JsString)`) now fails for one more shape.
- The result keeps its substitutions alive until something reads its text; reading it once
  (`AsString()` is enough) drops those references.
- Under `LimitMemory` the deferred node is charged when it is built, for its shorter operand, rather than for
  the full copy.

See §4.27 for the details, which apply here unchanged.

### 4.214 A `yield*` whose delegation ended by a throw starts again, and `throw()` disposes a CLR collection's enumerator ([#4440](https://github.com/sebastienros/jint/issues/4440))

Every evaluation of `yield*` gets a fresh iterator from its operand. In 4.16 and earlier 5.0 builds, a delegation that
ended with a throw stayed attached to the generator. That happened when the delegate's `next`, `throw` or `return`
threw, or answered something other than an object. The next time the same `yield*` ran, in a loop around a
`try`/`catch`, it resumed the delegate that had failed and never read its new operand:

```js
function* thrower() { throw 'boom'; }
function* g() { for (let i = 0; i < 2; i++) { try { yield* (i === 0 ? thrower() : [1, 2]); } catch {} } }
[...g()];
// 4.16.x / earlier 5.0: []    5.x: [1, 2]
```

The same holds in an async generator whose delegate's methods throw. A delegation that a constraint or a host
exception ends no longer keeps the delegate alive either.

A generator suspended in `yield*` passes a `throw()` on to the delegate's `throw`. When the delegate is a wrapped CLR
collection, or an iterator it handed out, and a script `throw` on it (or on `%ArrayIteratorPrototype%`) ends the
delegation, the `IEnumerator` is now disposed. The delegation ends when that `throw` answers done, throws, or answers
something other than an object. This is the same rule as for `return()` in [§4.201](#4-201-returning-from-a-generator-suspended-in-yield-disposes-a-clr-collection-s-enumerator-4429).
A `throw` that answers not done keeps the delegation going, and the enumerator stays for the steps after it. If
`Dispose` throws while the `throw`'s own throw or `TypeError` is leaving, that throw wins.

In an async generator, a delegate with no `throw` is closed before `yield*` throws its `TypeError`. If its `return`
throws during that close, the `return`'s error now propagates instead of the `TypeError`, as it already did in a
generator. There is no switch back.

### 4.215 `AsyncIterator.prototype.flatMap` awaits a sync iterable's values, `AsyncIterator.from` takes a string, and a failed step leaves the source open ([#4439](https://github.com/sebastienros/jint/issues/4439))

When a `flatMap` mapper returns a sync iterable, such as an array, a promise among its values is awaited. In 4.16 and
earlier 5.0 builds the promise itself came out as the value. `AsyncIterator.from` now iterates a string by code points;
it used to throw a `TypeError`. The iterator method a string uses is called on a `String` object, not on the primitive:

```js
await AsyncIterator.from([1, 2]).flatMap(x => [Promise.resolve(x), x * 10]).toArray();
// 4.16.x / earlier 5.0: [Promise, 10, Promise, 20]    5.x: [1, 10, 2, 20]
await AsyncIterator.from('ab').toArray();
// 4.16.x / earlier 5.0: TypeError                     5.x: ['a', 'b']
```

`map`, `filter`, `take`, `drop` and `flatMap` no longer call the source iterator's `return` when the source's own step
fails. That is, when its `next` throws, the promise it returns rejects or settles to something other than an object,
or its result's `done` or `value` getter throws. The helper rejects with that error, and a `return()` on the helper
afterwards does not close the source either. A mapper or predicate that throws, or a promise one of them returns that
rejects, still closes the source. `reduce`, `toArray`, `forEach`, `some`, `every` and `find` already behaved this way.

In `flatMap`, an inner async iterator whose step settles to something other than an object now rejects with a
`TypeError` and closes the source iterator. It used to end the inner iterator, and `flatMap` went on to the source's
next value. Calling `return()` on the helper while it is inside a sync iterable whose `return` throws now closes the
source, as it already did for an async inner iterator whose `return` rejects. It used to leave the source open. There
is no switch back.

Whether that `return()` resolves or rejects was left open here. It now rejects, for either kind of inner iterator,
because the inner iterator's close is awaited:
[§4.226](#4-226-the-async-iterator-helpers-await-what-the-source-s-return-answers-when-they-close-it-4500).

### 4.216 A wrapped CLR collection deletes a configurable property the script defined on it ([#4457](https://github.com/sebastienros/jint/issues/4457))

A wrapped CLR list, array or other indexed collection refused `delete` for every property it had in three cases:
when `Options.Interop.AllowWrite` was off (the 5.x default), when the collection was read-only (such as
`ReadOnlyCollection<T>`, `ImmutableArray<T>` or a bare `IReadOnlyList<T>`), and after `Object.preventExtensions`
or `Object.freeze`. That included properties the script had defined itself:

```js
// host: engine.SetValue("list", new List<int> { 1, 2 });   // default options
Object.defineProperty(list, Symbol.iterator, { value: function* () { yield 9; }, configurable: true });
delete list[Symbol.iterator]
// earlier previews: false, and [...list] stays [9]    5.x: true, and [...list] is [1, 2] again
```

Now only the collection's contents are refused in those cases: an element, and an entry of a dictionary-shaped
collection, such as a host type that is both a dictionary and a list of its values. (Newtonsoft's `JObject` is not
one: it is wrapped as a dictionary, see [§4.222](#4-222-an-index-on-a-wrapped-jobject-is-one-more-of-its-keys-4501).)
Deleting one still returns `false` (a `TypeError` in strict mode), and
the collection does not change. Every other property follows the ordinary `delete` rules: removed if it is
configurable, refused if it is not. Extensibility does not matter, so `Object.preventExtensions` no longer stops
a configurable property from being deleted. A plain wrapped object, and a writable collection under `AllowWrite`,
already behaved this way.

`Object.freeze` and `Object.seal` do stop it: they make the property non-configurable, because the wrapper lists it
among its own keys. That holds for a property the script created
([§4.223](#4-223-a-wrapped-clr-object-lists-the-properties-the-script-defined-on-it-4503)), and for something the
wrapper projects itself, such as the `Symbol.iterator` in the example above, the `length` forwarder or
`Symbol.dispose`
([§4.243](#4-243-a-wrapped-clr-object-lists-a-projection-once-the-script-redefines-it-or-the-object-stops-being-extensible-4528)).

The same rules apply to what the wrapper itself puts on a collection. `delete list.Contains` and
`delete list.length` now return `true`. The method is back on the next read. So is the count for a collection
that implements `ICollection`; on any other collection, `length` then reads `Array.prototype.length`. A
reflected property such as `Count` is non-configurable, so deleting it still returns `false`. There is no
switch back.

### 4.217 `Promise.all`, `Promise.allSettled` and other built-ins refuse an array past `MaxArraySize` ([#4493](https://github.com/sebastienros/jint/issues/4493))

`Options.Constraints.MaxArraySize` bounds every array a script can build from a count, and ends the run with
`MemoryLimitExceededException` past it. Several built-ins copied a finished list into their result array through
`ArrayConstructor.ConstructFast` and skipped that check, so a script could be handed an array larger than the host
allowed. With `MaxArraySize = 10_000`, a generator yielding 10,001 resolved promises passed to `Promise.all` used
to resolve with a 10,001-element array:

```js
function* elements(n) { for (let i = 0; i < n; i++) yield Promise.resolve(i); }
Promise.all(elements(10001));
// earlier previews: resolves with an array of 10,001 elements
// 5.x:              MemoryLimitExceededException out of Evaluate / Execute
```

`ConstructFast` now makes the same check and throws the same exception, with the same message, as `Array(n)` does.
The built-ins that reach it are `Promise.all` and `Promise.allSettled`, `Iterator.prototype.chunks` and `windows`
for a chunk or window larger than the limit, `Object.getOwnPropertyNames` and `Object.getOwnPropertySymbols` for an
object with more keys than the limit, a call made with more arguments than the limit through a `Proxy` `apply` or
`construct` trap, and the web APIs that hand a list to script: `FormData.getAll`, `performance.getEntries` and its
siblings, the `ports` of a `MessageEvent`, and the lists the `Jint.Browser` package builds the same way (observer
records, animations, cookies, navigation entries, client rects). The exception is thrown out of the call that builds
the array. For `Promise.all` and `Promise.allSettled` that is the resolve function of the last element to settle, so
it comes out of `Evaluate`, `Execute` or whatever else drains the event loop. `Promise.any`'s `errors` array was
already bounded the same way, and still is.

**What could break:** a host that set a finite `MaxArraySize`, or runs `Options.ForUntrustedCode`, and relied on one
of these returning a larger array. A host with no `MaxArraySize` (`uint.MaxValue`, the default) is unchanged. A host
calling the public `ArrayConstructor.ConstructFast(JsValue[])` with more elements than the limit now gets the exception
instead of the array. An array of exactly `MaxArraySize` elements is still allowed. There is no switch back: a host
that must hand script a larger array raises `MaxArraySize`, or builds the array with `new JsArray(engine, items)`,
which takes the host's array as it is.

### 4.218 `for await` throws when a step settles to something other than an object ([#4489](https://github.com/sebastienros/jint/issues/4489))

A `for await` loop awaits what `next` answers, and fails with a `TypeError` when that settles to something other
than an object. Before, Jint called `next` again instead, for as long as the step went on settling to a primitive,
so the run never finished:

```js
const iterator = { next() { return Promise.resolve(5); } };   // or `return 5;`, `undefined`, `null`, a symbol
for await (const x of { [Symbol.asyncIterator]() { return iterator; } }) { }
// 4.x / earlier 5.0: calls next() without end    5.x: TypeError: Iterator result 5 is not an object
```

This happened on the first step and on any step after one that gave a value, in an async function, in an async
generator and in a module's top-level `for await`. Each step was a promise job that the entry's own drain went on
running, so `LimitStatements`, `LimitExecutionTime`, `LimitMemory`, `ObserveCancellation` and an `*Async` entry's
token ended the run with their own exception. Nothing else did: a default engine spun at a flat working set, and
neither `MaxRecursionDepth` nor `PromiseTimeout` ever fired.

The loop now throws at the step that settled to something other than an object, without calling `next` again,
and the iterator is not closed: its `return` is not called, as for a `next` that throws. A sync iterable reaching
`for await` through its `Symbol.iterator` already failed this way. There is no switch back.

### 4.219 An async generator keeps its place in the statements around a `for await` ([#4504](https://github.com/sebastienros/jint/issues/4504))

Jint resumes a generator by replaying its body. Each statement on the way back in, such as a `for`, `while`,
`if`, `switch` or `try`, checks whether the generator was suspended inside it. In an async generator, the
await of each `for await` step did not record where the generator was suspended. So every statement around
the loop treated the resume as a fresh entry. A `for` ran its init again, went back to its first value, and
repeated its last round forever. A `while`, `if` or `switch` ran its test again after the body had changed
what the test reads, so it left the iteration early or took the other branch. A `try` whose `catch` or
`finally` held the loop ran its block again. The program from the issue:

```js
async function* g() {
    for (let round = 0; round < 2; round++) {
        log.push('round ' + round);
        for await (const x of [1]) { }
    }
}
// 4.17.x / earlier previews: round 0, round 1, round 1, round 1, ... and the generator never finishes
// 5.x:                       round 0, round 1, as Node reports
```

Async functions and sync generators already behaved correctly and are unchanged. Nothing bounded the runaway
on a default engine. With `LimitStatements`, `LimitExecutionTime`, `LimitMemory` or cancellation configured,
the run used to end with that constraint's exception; it now completes. There is no switch back.

### 4.220 A web API that fails to convert an element of a sequence closes the iterator ([#4431](https://github.com/sebastienros/jint/issues/4431))

When a web API converts an iterable argument to a sequence and an element fails to convert, it now calls the
iterator's `return` once before the error propagates, so a generator's `finally` runs. A `next` that throws, and a
sequence that runs out, still call nothing. Most conversions already worked this way. These did not:

```js
let closed = false;
function* parts() { try { yield 'a'; yield Symbol(); } finally { closed = true; } }
try { new Blob(parts()); } catch { }   // TypeError: a Symbol is not a BlobPart
closed
// earlier previews: false    5.x: true
```

- `new Blob` and `new File`'s parts.
- The sequence form of the `Headers` constructor's argument, which `new Request`, `new Response` and `fetch` share for
  their `headers`, and the sequence form of `new URLSearchParams`. When an element of a header or pair fails to
  convert, that pair's iterator is closed and then the outer one. The outer one is also closed when a header or pair
  is not iterable, or when its own `next` throws.
- In `Jint.Browser`: the `DOMMatrix` and `DOMMatrixReadOnly` constructors, `getHighEntropyValues`'s hints, a
  `Notification`'s `vibrate`, `getHTML`'s `shadowRoots`, the lists in a `Sanitizer` configuration, and a keyframes
  argument (`new KeyframeEffect`, `animate`, `setKeyframes`).

Four conversions closed when they should not have: `IDBDatabase.prototype.transaction`'s store names, the key path of
`createObjectStore` and `createIndex`, and in `Jint.Browser` `setLineDash` and `roundRect`'s radii. They called
`return` after `next` had thrown, and no longer do.

`Headers` and `URLSearchParams` also convert their whole sequence before they check it, as WebIDL orders it. Every
pair is read to its end and every element converted, and only then is a pair refused for not having two items, or a
header for its name or value. That refusal calls no `return`, since both iterators are done by then. Before,
`Headers` stopped a pair at its third element and closed both iterators, and both constructors refused a pair as soon
as they reached it, so the elements after it were never read. A pair that fails to convert after a refused one now
throws its own error, not the refusal's `TypeError`.

WebIDL's text has no close ([whatwg/webidl#895](https://github.com/whatwg/webidl/issues/895)); Jint follows
[whatwg/webidl#1662](https://github.com/whatwg/webidl/pull/1662), which proposes one, as Safari already behaves. There
is no switch back.

### 4.221 Argument lists built from a spread or an array-like refuse more elements than `MaxArraySize` ([#4505](https://github.com/sebastienros/jint/issues/4505))

`Options.Constraints.MaxArraySize` bounds every array a script can build from a count (§4.217). An argument list was
not bounded. A spread, or an array-like handed to `apply`, could build a list of any length, and the rest parameter
and the `arguments` object made from it were just as long. With `MaxArraySize = 10_000`:

```js
const a = Array.from({ length: 10000 }, (_, i) => i);
function f(...r) { return r.length; }
f(...a, ...a);                          // earlier previews: 20000
                                        // 5.x:              MemoryLimitExceededException
f.apply(null, { length: 50_000_000 });  // earlier previews: allocates a 50,000,000-element list, then calls
                                        // 5.x:              MemoryLimitExceededException, before allocating
```

These lists are now held to the limit, and refused with the same exception and message as `Array(n)`:

- **A spread in a call, `new` or `super`:** the whole list counts, including the arguments written beside the
  spreads. An array's spread is refused before it is copied. An iterator's is refused at the element that would take
  the list past the limit, and the iterator is closed there instead of being stepped to its end.
- **An array literal with a spread**, `[...a, ...b]`, which builds its elements the same way.
- **`Function.prototype.apply`, `Reflect.apply` and `Reflect.construct`:** the list made from an array-like is
  refused when its `length` is read, before the list is allocated and before any element is read. A script `Proxy`
  `ownKeys` trap's result is read the same way. A host `ProxyHandler`'s `OwnKeys` list is not counted: the host has
  already built it.
- **A bound function:** the list made from its bound arguments and the call's own, which a chain of `bind` calls
  adds up.
- **The web APIs that list what script stored:**
  - `Headers.prototype.getSetCookie` and `URLSearchParams.prototype.getAll`;
  - `caches.keys()`, and `keys()` / `matchAll()` on a `Cache`;
  - `indexedDB.databases()`, and `getAll` / `getAllKeys` on an object store or an index;
  - an array key, and an object store's or index's array `keyPath`;
  - in the `Jint.Browser` package, a canvas context's `getLineDash()` and the lists in a `Sanitizer`'s `get()`.

  An array key or a key path is as long as the array the writing engine was given. Several engines can share an
  origin's store (the `Jint.Browser` package does), so the limit that applies is the reading engine's.

The exception comes out of the call that builds the list. `indexedDB.databases()`, `getAll` and `getAllKeys` build
theirs in a task, so for them it comes out of `Evaluate`, `Execute` or whatever else runs the event loop.

A list written out in the source is not counted: `f(1, 2, 3)` and `[1, 2, 3]` are no longer than the script, and a
call without a spread pays nothing for the bound. A host passing its own argument array (`engine.Invoke`,
`JsValue.Call`) is not checked either, except where a bound function adds its bound arguments to it.

**What could break:**

- **A finite limit:** a host that set a finite `MaxArraySize`, or runs `Options.ForUntrustedCode` (whose limit is
  10,000), and a script that spreads or applies more elements than that. The arguments beside a spread count, so
  under a limit of 10,000, `console.log('values', ...a)` is refused for a 10,000-element `a`.
- **A script `Proxy`'s `ownKeys` trap** returning an array-like longer than the limit now throws
  `MemoryLimitExceededException`. Before, it threw a `TypeError` for an element that is not a key, or went on.

A host with no `MaxArraySize` (`uint.MaxValue`, the default) is unchanged, and a list of exactly `MaxArraySize`
elements is still allowed. There is no switch back.

### 4.222 An index on a wrapped `JObject` is one more of its keys ([#4501](https://github.com/sebastienros/jint/issues/4501))

Newtonsoft's `JObject` is a string-keyed dictionary and also an `IList<JToken>`, and its list holds `JProperty`
nodes, not values. Jint wrapped it as a view of that list, so a number key read the list while every key
enumeration listed the dictionary's keys. Writes and deletes reached the list too, and the `JObject` threw:

```js
// host: engine.SetValue("jobj", JObject.Parse("{ \"a\": 1 }"));
jobj[0]                                   // earlier previews: the "a": 1 JProperty      5.x: undefined
0 in jobj                                 // earlier previews: true                      5.x: false
Object.getOwnPropertyDescriptor(jobj, 0)  // earlier previews: a getter returning it     5.x: undefined
delete jobj[0]                            // AllowWrite: ArgumentException out of Evaluate   5.x: true
jobj[0] = 5                               // AllowWrite: ArgumentException out of Evaluate   5.x: adds the key "0"
Array.prototype.slice.call(jobj)          // InvalidOperationException out of Evaluate       5.x: []
```

A string such as `jobj["0"]` that the object did not hold reached the list the same way. Now `0` and `"0"` are one
key, read, tested, written and deleted through the dictionary like any other, so `jobj[0]` reads a `"0"` key when
the object has one. `OrderedDictionary<string, TValue>` (.NET 9 and later) has the same shape, and so does
System.Text.Json's `JsonObject` from System.Text.Json 9 on: the version .NET 9 and later ship, and the package on any
target framework, .NET Framework and .NET 8 included. Their lists hold `KeyValuePair` entries, and they change the
same way. So a `JsonObject` now behaves as it did with System.Text.Json 8 and earlier, which is what a .NET 8
application that references no newer package still runs. Such an object is wrapped the way a
`Dictionary<string, TValue>` is, which changes three more things:

- its prototype is `Object.prototype` rather than `Array.prototype`, so `jobj.length` is `undefined` unless the
  object has a `length` key, and `jobj.forEach` and the other array methods are gone. They used to run over the
  `JProperty` nodes; use `Object.entries(jobj)`, `for…in` or `for…of` (which yields `[key, value]` pairs) instead;
- under `AllowWrite`, `jobj.length = 0` writes the key `length`. It used to remove every property;
- under `AllowWrite`, `Object.preventExtensions(jobj)` no longer stops `delete jobj.a`, as it does not for a plain
  dictionary. `Object.freeze` and `Object.seal` still do, and with `AllowWrite` off every key is still refused.
  This is the one place [§4.216](#4-216-a-wrapped-clr-collection-deletes-a-configurable-property-the-script-defined-on-it-4457)
  no longer describes a `JObject`.

**What could break:** script that read a `JObject`'s `JProperty` nodes by position or through `Array.prototype`
methods, script that relied on its `Array.prototype`, and a host `catch` written for the CLR exceptions above.
A `JArray` is unchanged. So is a host type that is a dictionary and a list of its own values and declares an
integer indexer itself; one whose list is reachable only through the interface, as `JObject`'s is, now behaves like
`JObject`. There is no switch back. A host that needs the entries by position can hand script
`jobj.Properties().ToList()`.

### 4.223 A wrapped CLR object lists the properties the script defined on it ([#4503](https://github.com/sebastienros/jint/issues/4503))

A wrapped CLR object listed only its target's keys: the members of a plain object, the positions of a list or
array, the entries of a dictionary. A property the script defined on the wrapper itself, string or symbol, was
never listed, so everything that reads an object's own keys missed it:

```js
// host: engine.SetValue("host", new List<int> { 1, 2 });   // or any other wrapped object
Object.defineProperty(host, 'tag', { value: 1, enumerable: true, configurable: true, writable: true });
Reflect.ownKeys(host)        // earlier previews: ['0', '1']                  5.x: ['0', '1', 'tag']
Object.freeze(host);
delete host.tag              // earlier previews: true, and isFrozen was true  5.x: false
```

The script's keys now follow the target's: `Reflect.ownKeys`, `Object.getOwnPropertyNames` and
`getOwnPropertySymbols`, `Object.keys` / `values` / `entries`, `Object.assign`, spread, `for..in`,
`JSON.stringify` and `ObjectInstance.GetOwnProperties` on the host side all see them. `Object.freeze` and
`Object.seal` make them non-configurable, so `delete` refuses them afterwards and `Object.isFrozen` /
`isSealed` stop answering `true` while one is still configurable. A symbol a script assigns (`host[sym] = 1`) is
created only where `Options.Interop.AllowWrite` allows it, as before, and is listed when it is.

The order is the one an ordinary object has: integer indices ascending, then strings in creation order, then
symbols in creation order, with the target's keys counted as the oldest. The target's own keys are never
reordered. A view lists its positions first and never gains an index of the script's: its positions are its
elements, and it refuses to define any other index. A plain wrapper's member names are never indices, so a
script's index such as `'0'` comes ahead of them. A dictionary keeps the order it enumerates its own keys in,
numeric ones included, exactly as before; the script's indices join a leading run of ascending numeric keys,
and lead the list when there is none.

No key is listed twice. A CLR member, element or entry the script redefines is still the target's and stays where
the target lists it, which on an extensible view means not at all for a member such as `Contains` (a non-extensible
view lists its members,
[§4.249](#4-249-a-wrapped-clr-object-s-member-deleted-once-it-is-non-extensible-stays-deleted-and-a-non-extensible-view-or-dictionary-lists-its-members-4682)). A key the script defined
that a dictionary later gains as an entry is listed once, in the dictionary's place. `for..of` over a dictionary
still yields only its entries.

A reflected member the target does not report, such as `ToString`, is not listed, as before. Neither is what the
wrapper projects itself, the `length` forwarder, `Symbol.iterator`, `Symbol.dispose` and `Symbol.asyncDispose`, while
the script has not redefined it and the wrapper is extensible. (A plain wrapper does list a public `toJSON` method,
once, because its target reports its methods by name.) A projection the script redefines, and every projection of
a non-extensible wrapper, is listed
([§4.243](#4-243-a-wrapped-clr-object-lists-a-projection-once-the-script-redefines-it-or-the-object-stops-being-extensible-4528)).

What happens when the script deletes a projection and then defines a property of that name depends on whether the
wrapper rebuilds the projection:
- **It does not rebuild:** `Symbol.dispose`, `Symbol.asyncDispose`, and the `length` forwarder of a collection with
  no `Length` member (a `List<T>`, whose count is `Count`). The new property is the script's own: it is listed, and
  `Object.freeze` reaches it.
- **It rebuilds on the next read**, and the define is that read: `Symbol.iterator` is materialized again, and
  `toJSON`, a reflected member such as `ToString`, and `length` on an array resolve from the CLR type again. So the
  define redefines what the wrapper rebuilt. A projection is then listed, as any redefined projection is; a
  reflected member is listed only where it was before.

Properties a host stores with `DefineOwnPropertyUnchecked`, which bypasses `[[DefineOwnProperty]]`, are not listed
either, whether or not the script has defined properties of its own.

**What could break:** `JSON.stringify`, `Object.keys`, `Object.assign`, spread and `for..in` over a wrapped object
or dictionary now include an enumerable property the script defined on it, and `Object.getOwnPropertyNames` and
`Reflect.ownKeys` include a non-enumerable one too. A script that relied on the first group skipping it defines it
non-enumerable; one that relied on `Reflect.ownKeys` skipping it keeps it on an object of its own. There is no
switch back.

### 4.224 `yield*` in an async generator awaits the delegate's `return` before `throw()` fails ([#4498](https://github.com/sebastienros/jint/issues/4498))

An async generator suspended in `yield*` and resumed with `throw()` closes a delegate that has no `throw` method, and
then throws a `TypeError`. The close now awaits what the delegate's `return` answered, as a `for await` that leaves
its loop early already did. In 4.x and earlier 5.0 builds Jint called `return` and threw the `TypeError` at once:

```js
const it = { next() { return { value: 1, done: false }; }, return() { return Promise.reject('R'); } };
const g = (async function* () { yield* { [Symbol.asyncIterator]() { return it; } }; })();
await g.next();
await g.throw('T');
// 4.x / earlier 5.0: rejects with TypeError    5.x: rejects with 'R'
```

What the `yield*` throws now depends on how that answer settles. A rejection is thrown as it is, and so is an error
from reading the promise's `constructor`. An answer that settles to something other than an object throws a
`TypeError` for that. Only an object lets the close complete, and then the `TypeError` for the missing `throw`
follows. A thenable's `then` is called, where it used to be ignored. Except for an error from `constructor`, which is
thrown inside the call, the error reaches a `catch` around the `yield*` one microtask after the `throw()` call (two for
a thenable), as in V8, where it used to arrive inside the call. A `next()` made meanwhile waits for it.

A wrapped CLR collection's iterator returned from a script's `Symbol.asyncIterator` is disposed once that answer has
settled, not when `return` is called. A delegate with no `return` still throws the `TypeError` at once, and a
generator's `yield*` is unchanged: its close awaits nothing. There is no switch back.

### 4.225 `Jint.Browser` iterates `attributeFilter` and `threshold`, and refuses a string where it wants a sequence ([#4492](https://github.com/sebastienros/jint/issues/4492))

`MutationObserver.prototype.observe`'s `attributeFilter` and the `IntersectionObserver` constructor's `threshold` are
now converted the way WebIDL converts a sequence: through `Symbol.iterator`, read once. They used to read `length` and
the indices, so an iterable that is not an array converted to nothing, and an object with a `length` passed as one:

```js
observer.observe(element, { attributeFilter: new Set(['a']) });
// earlier previews: an empty filter, so no attribute is recorded    5.x: records `a`
new IntersectionObserver(callback, { threshold: new Set([0.5]) }).thresholds
// earlier previews: [0]    5.x: [0.5]
new IntersectionObserver(callback, { threshold: { valueOf() { return 0.5; } } }).thresholds
// earlier previews: [0]    5.x: [0.5]
```

- An `attributeFilter` that is not iterable is now a `TypeError`, and that includes an array-like object
  (`{ length: 1, 0: 'a' }` used to be `['a']`). So is `attributeFilter: null`, which used to count as no filter. WebIDL
  makes any value that is not an object a `TypeError`, and Chromium throws too. Leave the member out, or pass
  `undefined`, for no filter.
- `threshold` takes a number or a sequence of numbers. An object with no `Symbol.iterator` is now converted to a
  number, so an array-like object is `NaN`. A threshold that is `NaN` or infinite, alone or in a sequence, is now a
  `TypeError`, as WebIDL's `double` requires. It used to be a `RangeError`. A finite threshold outside 0 to 1 is still a
  `RangeError`. The whole options object is converted before `rootMargin` is parsed, so a `threshold` iterator runs, and
  a non-finite threshold throws its `TypeError`, before a malformed `rootMargin` throws its `SyntaxError`.

These conversions iterated a string by code point instead of refusing it: `observedAttributes` and `disabledFeatures`
in `customElements.define`, a `TouchEvent`'s `touches`, `targetTouches` and `changedTouches`, a `FontFaceSetLoadEvent`'s
`fontfaces`, and the ARIA element arrays such as `ariaControlsElements`. A string is now a `TypeError`. Before, an
empty string was an empty list, and a non-empty one observed one attribute per character:

```js
customElements.define('x-a', class extends HTMLElement {
    static get observedAttributes() { return 'abc'; }
    attributeChangedCallback() { }
});
// earlier previews: defined, observing `a`, `b` and `c`    5.x: TypeError, and nothing is defined
```

Every answer above is what Chromium gives (Microsoft Edge 156). The messages for a value that is not a sequence, an
object with no `Symbol.iterator` and a non-finite threshold are Chromium's too. One behavioural difference remains, the close rule
in §4.220: when an element of `attributeFilter` or `threshold` fails to convert, Jint calls the iterator's `return`,
which Chromium does not. There is no switch back.

### 4.226 The async iterator helpers await what the source's `return` answers when they close it ([#4500](https://github.com/sebastienros/jint/issues/4500))

When `take` reaches its limit, or `some`, `every` or `find` finishes early, the helper closes the source iterator
and waits for what its `return` answers before it settles. If `return` throws, the promise it answers rejects, or that
promise settles to something other than an object, the helper rejects with that error. A `TypeError` is used for a
non-object answer. Before, Jint called `return`, ignored whatever happened, and resolved at once. The sync
`Iterator.prototype` helpers already behaved this way:

```js
const source = { next() { return Promise.resolve({ value: 1, done: false }); }, return() { throw new RangeError('r'); } };
await AsyncIterator.prototype.take.call(source, 0).next();
// 4.x / earlier 5.0: { value: undefined, done: true }    5.x: rejects with the RangeError
await AsyncIterator.prototype.some.call(source, () => true);
// 4.x / earlier 5.0: true                                5.x: rejects with the RangeError
// the same for return() { return Promise.reject(new RangeError('r')); }, and for return() { return 5; } (a TypeError)
```

A mapper, predicate or reducer that throws or rejects still makes the helper, or the consuming method, reject with
that error, whatever `return` does. It now rejects only once what `return` answered has settled. If `return` answers
a thenable, its `then` is now called. A helper's `return()` now also rejects with a `TypeError` when the source's
`return` answers something that is not an object.

`flatMap`'s `return()`, called while an inner iterator is open, closes that inner iterator first and waits for it.
Only then does it close the source. If the inner iterator's `return` throws, rejects or answers something other than
an object, the source is still closed, and `return()` rejects with the inner error. This follows
[tc39/proposal-async-iterator-helpers#30](https://github.com/tc39/proposal-async-iterator-helpers/issues/30), which
is the order a nested `for await` closes in. It replaces the stale proposal text, which [§4.215](#4-215-asynciterator-prototype-flatmap-awaits-a-sync-iterable-s-values-asynciterator-from-takes-a-string-and-a-failed-step-leaves-the-source-open-4439)
left open. Before, the inner iterator was closed synchronously and `return()` resolved. Also, a `flatMap` whose inner
step failed because the promise it answered has a throwing `constructor` no longer calls that inner iterator's
`return` from a later `return()`.

A `return()` that comes in while one of a helper's steps is still in flight now completes the helper for good. The
step still answers its value, and a later `next()` answers `{ done: true }`. Before, the step put the helper back in
its suspended state, so that `next()` called the closed source's `next` again.

The source is now closed through the same steps a `for await` loop uses. **What could break:**

- A host that hands a wrapped CLR collection's iterator straight to one of these helpers sees its enumerator disposed
  once `return`'s answer has settled, instead of when `return` is called. A helper's `return()` now disposes it too,
  which it did not do before.
- A host `Dispose` that throws now propagates, as it does when a `for … of` loop is left by `break`. That includes a
  source with no `return` at all, when `take` reaches its limit or `some`, `every` or `find` stops early. Before, it was
  swallowed.
- Under `CatchClrExceptions`, that exception rejects the promise the helper or method answered, with the converted
  error. So does one from the enumerator's `MoveNext`. Before, a step taken inside a promise reaction left the promise
  pending. A step taken directly by a `next()` call let the exception reach the host unconverted.
- A constraint that trips inside the source's `return` while a callback's error is closing it now ends the run.
  Before, it was swallowed.

There is no switch back.

### 4.227 The `SuppressedError` that disposal builds has no own `message`, and belongs to the realm of the code disposing ([#4494](https://github.com/sebastienros/jint/issues/4494))

When a dispose method throws over an earlier throw, `using`, `await using`, `DisposableStack.prototype.dispose` and
`AsyncDisposableStack.prototype.disposeAsync` throw a `SuppressedError` with `error` and `suppressed` and nothing
else, as [DisposeResources](https://tc39.es/ecma262/#sec-disposeresources) says. It used to carry an own `message`
of `""`, which only the constructor defines:

```js
let e;
try { using a = { [Symbol.dispose]() { throw 1; } }; throw 2; } catch (x) { e = x; }
Object.hasOwn(e, 'message')   // 4.x / earlier previews: true    5.x: false
Object.getOwnPropertyNames(e) // 4.x / earlier previews: ['message', 'error', 'suppressed']    5.x: ['error', 'suppressed']
e.message                     // '' in both: it inherits `SuppressedError.prototype.message`
```

`e.message`, `String(e)` and `JavaScriptException.Message` read the same as before; only code that lists or
copies an error's own properties sees the difference. `new SuppressedError(error, suppressed, "")` still defines
its own `message`. Node gives the error a message of its own wording, which the specification does not.

The error is also built in the realm of the code that is disposing. In a second realm (a `ShadowRealm`, or a child frame's window in `Jint.Browser`)
it used to belong to whichever realm was running when the dispose settled, so an `await using` in a function of
another realm resumed from a job, an async generator's `await using`, and a generator's `using` whose body had been
left gave a main-realm `SuppressedError`, and a stack's `dispose` called another realm's built-in gave the caller's.
Those now answer `instanceof` with the realm of the function, generator or built-in. There is no switch back.

### 4.228 A built-in iterator's `next` steps only an iterator of its own kind ([#4451](https://github.com/sebastienros/jint/issues/4451))

Each built-in iterator prototype's `next` now throws a `TypeError` when its receiver is an iterator of another kind.
That covers the iterators of arrays, `Map`, `Set`, strings, `matchAll` and `Intl.Segmenter` segments, and those of
`Headers`, `FormData` and `URLSearchParams`. In 4.16 and earlier 5.0 builds any built-in iterator was accepted and
stepped:

```js
const arrayNext = Object.getPrototypeOf([].values()).next;
arrayNext.call(new Map([[1, 2]]).entries())
// 4.16.x / earlier 5.0: { value: [1, 2], done: false }    5.x: TypeError
```

The array iterator's `next` still steps the iterators of typed arrays, array-likes and wrapped CLR collections, which
inherit its prototype. The same kind's `next` from another realm is accepted too.

Loops follow the same rule. An iterator moved onto another kind's prototype, or a kind's prototype given another
kind's `next`, now throws at the first step of a `for…of`, a spread, `Array.from`, a destructuring, `yield*` or a
`for await`. Before, it iterated as if nothing had changed:

```js
const it = new Set([1, 2]).values();
Object.setPrototypeOf(it, Object.getPrototypeOf([].values()));
[...it]
// 4.16.x / earlier 5.0: [1, 2]    5.x: TypeError
```

A host or script that borrowed one kind's `next` to step another kind's iterator must call that iterator's own `next`.
There is no switch back.

### 4.229 `new Notification` converts each entry of `actions` as a `NotificationAction` ([#4516](https://github.com/sebastienros/jint/issues/4516))

`Jint.Browser` used to count the entries of `actions` and convert none of them. Each entry is now converted as a
`NotificationAction` dictionary, with the members Chromium's IDL gives it: `action` and `title` are required
`DOMString`s, `icon` is an optional `USVString`, `placeholder` an optional `DOMString?` and `type` a
`NotificationActionType` (`"button"` or `"text"`, `"button"` when absent). They are read in lexicographic order
(`action`, `icon`, `placeholder`, `title`, `type`), each converted as it is read, so a getter runs once per entry:

```js
try { new Notification('t', { actions: [{ action: 'open' }] }); } catch (e) { e.message; }
// earlier previews: "Actions are only supported for persistent notifications ..."
// 5.x: "Failed to read the 'actions' property from 'NotificationOptions': Failed to read the 'title' property from 'NotificationAction': Required member is undefined."
```

- An entry that is not an object, or that lacks `action` or `title`, is a `TypeError` naming the member, as in Chromium.
  It was a `TypeError` before as well, since a non-persistent notification refuses any non-empty list, but never for
  this reason. That refusal still follows the conversion, so a list that converts keeps throwing it.
- A `type` that is neither `"button"` nor `"text"` is a `TypeError` naming the member and the enumeration, as in Chromium.
  It is read last, so an entry missing `title` fails before its `type` is read.
- A member whose conversion throws now propagates what it threw: a `Symbol`, or a `toString` that throws. Chromium
  prefixes a `Symbol`'s message with the member it was reading; Jint's is the bare `TypeError`.
- A failing entry stops the options conversion where it is. `actions` is the first member WebIDL reads, so `body`,
  `data` and the rest are no longer read, and the entries after the failing one are no longer taken from the iterator.
- A failing entry calls the iterator's `return` once before the error propagates, as in §4.220, which Chromium does
  not. A `next` that throws, and a list that runs out, still call nothing.
- A value that is not a sequence has Chromium's messages: "The provided value cannot be converted to a sequence."
  for a value that is not an object, and "The object must have a callable @@iterator property." for one with no
  `Symbol.iterator`.

The answers are Chromium's (Microsoft Edge 156), including which members it reads. The standard's `NotificationAction`
has a `navigate` member that Chromium does not read, and neither does Jint, so a getter on it never runs. Nothing of an
action is stored: a non-persistent notification refuses a non-empty list, and `actions` reads back as an empty frozen
array. There is no switch back.

### 4.230 A wrapped dictionary keeps a name it cannot hold as a key on the wrapper, and a read-only one refuses a write ([#4518](https://github.com/sebastienros/jint/issues/4518))

Under `Options.Interop.AllowWrite`, assigning a name to a wrapped dictionary whose key type is not `string` let the
dictionary's own exception out of `Evaluate` when the name did not convert to that key type: an `ArgumentException`
from a `Dictionary<int, string>`, a `NotSupportedException` from a `ReadOnlyDictionary<int, string>`. Script could not
catch it. The name reached the dictionary through the non-generic `IDictionary` indexer every base class library
dictionary implements, which refuses a key of the wrong type. Now the name is a property of the wrapper, as a name
with no CLR member is on any wrapped object, and as it already was on a dictionary that implements only the generic
`IDictionary<TKey, TValue>`:

```js
// host: engine.SetValue("d", new Dictionary<int, string> { [1] = "a" });   AllowWrite = true
d.expando = 2;
d.expando
// earlier previews: ArgumentException out of Evaluate    5.x: 2, and the dictionary still holds one entry
```

- It is an ordinary property. `in`, `hasOwnProperty`, `Object.getOwnPropertyDescriptor` and `delete` see it,
  `Object.preventExtensions` stops it being added, and the host's dictionary never holds it.
  `Options.Interop.ThrowOnUnresolvedMember` raises nothing for it, as it raises nothing when script reads the same
  name.
- It is listed like any property the script creates on a wrapper
  ([§4.223](#4-223-a-wrapped-clr-object-lists-the-properties-the-script-defined-on-it-4503)): `Object.keys`,
  `for..in`, `Reflect.ownKeys`, `Object.entries`, spread and `JSON.stringify` yield it after the dictionary's entries,
  in creation order, a symbol last, and `delete` forgets it. An array index the key type cannot hold, such as
  `'3000000000'` for an `int` key, sorts among the leading indices as on any object. A name the dictionary refused is
  never listed.
- A name that is a read-only member of the dictionary, such as `Count`, is refused instead: `false` from
  `Reflect.set`, and a `TypeError` in strict mode. It used to reach the indexer too.
- A name that converts to the key type is still an entry: `"5"` and `"-1"` for an `int` key, `"Monday"` for a
  `DayOfWeek` key, `"2020-01-01"` for a `DateTime` key. A `Guid`-shaped string is not one, because the default
  converter makes no `Guid` from a string.
- Without `AllowWrite` nothing changes. The assignment is refused, as every assignment to a string-keyed dictionary
  is, and `Object.defineProperty` defines the property on the wrapper, as it did before in both modes.

A read-only dictionary now refuses a write or `delete` of an entry under `AllowWrite`, instead of letting its
`NotSupportedException` out of `Evaluate`, raw or wrapped in a `TargetInvocationException`. That applies to
`ReadOnlyDictionary`, `ImmutableDictionary`, `ImmutableSortedDictionary`, `FrozenDictionary`, and any
`IDictionary` or `IDictionary<TKey, TValue>` that throws it. `Reflect.set` and `Reflect.deleteProperty` return
`false`, an assignment or `delete` in strict mode is a `TypeError`, and the dictionary does not change:

```js
// host: engine.SetValue("d", new ReadOnlyDictionary<int, string>(new Dictionary<int, string> { [1] = "a" }));
d[5] = 'b';      // earlier previews: TargetInvocationException out of Evaluate    5.x: refused
delete d[1]     // earlier previews: TargetInvocationException out of Evaluate    5.x: false
```

- **Only a dictionary refuses.** A keyed host type that is not one (an indexer and a `ContainsKey`, but no
  dictionary interface) has no read-only contract, so its setter's `NotSupportedException` still reaches the host
  unwrapped, as before, whichever way the script writes.
- **The host's exception handler is no longer asked about it.** The exception from a string-named write, such
  as `d.k = 'z'` through a dictionary's indexer whose setter throws, reached `Options.Interop.ExceptionHandler`. Under
  `CatchClrExceptions` (or a handler that answers `true`) script saw a catchable `Error`. A refusal is not an
  error, so sloppy mode now raises nothing and strict mode raises the `TypeError` above. The number-key write
  and `delete` never reached the handler.
- **`PlatformNotSupportedException` is not a refusal**, although it derives from `NotSupportedException`. It is
  one of the exceptions the engine always lets through to the host, and it does so here as before:
  unwrapped from a string-named write, inside the `TargetInvocationException` from a number-key write or a
  `delete`.
- **`IReadOnlyDictionary<TKey, TValue>` alone has no `Remove`.** A `delete` of one of its entries used to answer
  `true` and leave the entry where it was; it answers `false` now. A property the script defined on such a
  wrapper is still deleted as on any object.
- **`ObjectWrapper` overrides `Delete`** for the refusal, and seals its `RemoveOwnProperty` override. Neither
  can break a host, because `ObjectWrapper`'s constructor is internal and so nothing outside Jint derives from it.

A non-string-keyed `ImmutableDictionary` or
`ImmutableSortedDictionary` no longer throws `InvalidCastException` when script reads a name it cannot hold as a
key: the name reads `undefined`, in both modes.

There is no switch back.

### 4.232 An execution constraint that trips inside an iterator's `return` ends the run while a throw is closing the iterator ([#4547](https://github.com/sebastienros/jint/pull/4547))

A loop, a destructuring pattern or a built-in that is left by a throw closes its iterator by calling `return`, and the
spec has the throw win over anything `return` throws. Jint let it win over everything, including the exception of an
execution constraint that tripped while `return` ran. So the limit was spent and the script carried on:

```js
const it = { [Symbol.iterator]() { return { next() { return { done: false }; }, return() { for (;;) {} } }; } };
try { for (const x of it) throw new Error('body'); } catch (e) { }
'finished'
// LimitExecutionTime(300 ms)    earlier builds: 'finished'    5.x: TimeoutException out of Evaluate
```

Whether the run ended anyway depended on what came after. A time limit or a cancellation is checked every 64
statements, so a script with fewer than that left finished normally. `MaxRecursionDepth` and `MaxArraySize` fire once,
and were simply lost. A statement limit fired again on the next statement, but a script whose error escaped handed the
host that error, a `JavaScriptException`, in place of `StatementsCountOverflowException`. Only a memory limit, which is
checked again as the entry ends, was never lost outright.

The exception now reaches the host from every close a throw performs: `for`-`of` and `for await` (a sync iterable in a
`for await`, and a `for (await using …)` whose dispose rejects, included), array destructuring in a declaration, an
assignment or a parameter list, a generator closed while it is suspended in `yield*`, `Array.from`, `Array.fromAsync`,
the `Map`, `Set`, `WeakMap` and `WeakSet` constructors, `Object.fromEntries`, `Promise.all`, `allSettled`, `any` and
`race`, the iterator helpers (the async ones' argument checks included), `Iterator.zip` and `Iterator.zipKeyed`, and
the web APIs that convert a sequence. The rule is the one a host function's boundary already follows: an exception that
ends the run is never converted or discarded. That is the whole of this list:

- the bounds: `StatementsCountOverflowException`, `MemoryLimitExceededException` (`LimitMemory` and `MaxArraySize`),
  `ExecutionCanceledException`, `RecursionDepthOverflowException`, `RegexMatchTimeoutException`, and the
  `TimeoutException` and `OperationCanceledException` that Jint itself raises;
- the limits on what a run builds: `ParsingLimitException`, `ResultLimitExceededException` and
  `ModuleGraphLimitException`;
- any `PlatformNotSupportedException` or `OutOfMemoryException`.

What a script can catch is still discarded, as the spec says: a `throw` in `return`, and the `RangeError` of
`StackOverflowGuard`. So is any other host exception from a CLR `return` or `Dispose`, a host's own `TimeoutException`
included: only one Jint raised counts as the time limit.

Three closes on the same paths changed with it, all visible to script. `Iterator.zip` with `mode: 'longest'` and a
`padding` that is not iterable (no `Symbol.iterator`, or one answering a primitive) called each collected iterator's
`return` twice, and now calls it once, in reverse order. A zip whose step failed closes its other members while it is
still executing, so a member's `return` that calls the zip's own `return()` or `next()` now gets a `TypeError`, as the
spec's GeneratorValidate requires. It used to be answered `done`, and a member could have its `return` called twice.
And a generator resumed with `return()` at a `yield` that is a `for`-`of` loop's whole body
(`for (let x of it) yield x;`), whose iterator's `return` then throws, left the loop's bindings in scope for the
`catch` around the loop. The spec leaves the loop's scope before it closes the iterator, and so does Jint now.

**What could break:** apart from those three, nothing a script can observe, except that it no longer completes. A host
whose scripts kept running past a bound because the bound tripped inside a `return` now gets the bound's exception
instead. There is no switch back: a constraint a `return` could hide bounded nothing.

### 4.233 An elision in an array pattern steps the iterator without reading `value` ([#4556](https://github.com/sebastienros/jint/pull/4556))

An elision (`[, a]`, `[a, , b]`, `[,]`) skips one step of the iterator, and the spec performs IteratorStep for it, which
calls `next` and reads `done` and nothing else. Jint stepped it the way it steps an element that binds, and read the
step result's `value` as well. A getter on `value` therefore ran once for each hole, and one that threw failed a pattern
that bound nothing from that step:

```js
const log = [];
const it = {
  [Symbol.iterator]() { return this; },
  next() { return { done: false, get value() { log.push('value'); return 1; } }; },
  return() { return {}; }
};
const [, a] = it;
log.length
// 4.16.x / earlier 5.0: 2    5.x: 1
```

The rule holds wherever an array pattern is evaluated: a declaration, an assignment, a parameter list, a `for`-`of` head,
a `catch` parameter, and a pattern with an `await` or a `yield` in it. An element that binds still reads `value`, and a
hole the iterator has already finished at does not step it at all, as before. An array pattern over an unmodified array,
and over a built-in iterator whose result has no `value` a script could observe, behaves as it did. There is no switch
back.

### 4.234 `Iterator.prototype.drop` skips its first `limit` elements without reading `value` ([#4558](https://github.com/sebastienros/jint/pull/4558))

`drop(limit)` throws away the first `limit` elements of the iterator it wraps, and the spec steps each of them with
IteratorStep, which calls `next` and reads `done` and nothing else. Only an element `drop` keeps is stepped with
IteratorStepValue, which reads `value` after `done`. Jint stepped the skipped elements the way it steps the kept ones,
and read the step result's `value` as well. A getter or a Proxy trap on `value` therefore ran once for each skipped
element, and one that threw failed a `drop` that never kept that element:

```js
const log = [];
const it = {
  [Symbol.iterator]() { return this; },
  next() { return { done: false, get value() { log.push('value'); return 1; } }; },
  return() { return {}; }
};
Iterator.from(it).drop(1).next();
log.length
// 4.16.x / earlier 5.0: 2    5.x: 1
```

The elements `drop` keeps still read `value`, an iterator that finishes while `drop` is skipping is still not closed, and
`drop` over a built-in iterator (an array's, a `Set`'s, a `Map`'s, a string's, a generator's), whose results have no
`value` a script could observe, behaves as it did. No other iterator helper changed: each already read `value` exactly
where its steps perform IteratorStepValue, and `AsyncIterator.prototype.drop` already skipped without reading it. There
is no switch back.

### 4.235 A parameter's array pattern over an array reads only the elements it steps to ([#4559](https://github.com/sebastienros/jint/pull/4559))

An array pattern in a parameter list, over an array whose iterator is the built-in one, stands for that iterator: each
element makes one step, which reads the array's `length` and then the element at the next index, and it steps only
after the element before it has bound. Jint copied the whole array before binding anything. A getter at an index past
the pattern therefore ran, and one that threw failed a call that bound nothing from it; a getter inside the pattern ran
before the initializers of the elements ahead of it; and an initializer that pushed to or popped from the array was
invisible to the elements after it, a rest element included:

```js
const log = [];
const arr = [1, 2];
Object.defineProperty(arr, 2, { get() { log.push('get 2'); return 3; } });
(function ([a]) {})(arr);
log.length
// 4.16.x / earlier 5.0: 1    5.x: 0

const grow = [undefined];
(function ([a = grow.push('pushed'), b]) { return b; })(grow)
// 4.16.x / earlier 5.0: undefined    5.x: 'pushed'
```

This holds for every function a parameter list belongs to: a function, an arrow, a method, a class constructor, and
the async and generator forms of each. A rest element reads the length again at each step, so a getter that grows or
shrinks the array while the rest collects changes what it collects. A getter an array inherits from `Array.prototype`
at an index past the pattern no longer runs either, and an array whose `length` is `2 ** 32 - 1`, over which any such
pattern used to throw a CLR `OverflowException` out of `Execute`, now binds, a rest collecting it under the engine's
constraints. Otherwise a parameter pattern over an array that holds no getter and that no initializer changes binds
what it did, and declarations and assignments follow in 4.236. There is no switch back.

### 4.236 A declaration's or an assignment's array pattern over an array reads only the elements it steps to ([#4564](https://github.com/sebastienros/jint/pull/4564))

An array pattern in a declaration, an assignment, a `for`-`of` head or a `catch` parameter, over an array whose
iterator is the built-in one, stands for that iterator just as a parameter's does (4.235): each element makes one step,
which reads the array's `length` and then the element at the next index, or reports done once the index reaches the
length, and after that no element reads anything. Jint read the element at each element's own index whatever the
length. An index past the end therefore fell through to the prototype chain, so a getter `Array.prototype` held there
ran and its answer was bound; an element after the end bound whatever an initializer, a getter or a setter had pushed
onto the array since; and a rest element collected up to the length from before its first read:

```js
Object.defineProperty(Array.prototype, 1, { get() { return 7; }, configurable: true });
var [a, b] = [1];
b
// 4.16.x / earlier 5.0: 7    5.x: undefined

const arr = [1];
const [x, y = arr.push(8, 9), z] = arr;
z
// 4.16.x / earlier 5.0: 9    5.x: undefined
```

A host `ArrayLikeObject` whose prototype gives it the array iterator is read the same way: its `length` at every
step, and an element with one `[[Get]]` and no `[[HasProperty]]` before it. An array whose prototype chain holds a
`Proxy` now sees the traps Jint's own array iterator causes, for a hole the proxy's `get` trap alone (4.237), where it
saw a `has` trap before. A rest element over an array whose reads may run script, such as one whose length runs past
its stored elements (`new Array(n)`), one with an accessor or a frozen one, now checks the engine's constraints as it
collects, and a parameter's rest is now bounded by `MaxArraySize` as a declaration's always was.
Otherwise a pattern over an array that holds no getter and that nothing changes while it binds binds what it did.
There is no switch back.

### 4.237 A hole in an array is read through an exotic prototype's own `[[Get]]` ([#4566](https://github.com/sebastienros/jint/pull/4566))

A read of an index an array does not hold, a hole or an index past the end, goes on to the array's prototype chain,
and the spec asks the prototype's `[[Get]]` with the array as the receiver. Jint walked the chain itself, asking each
object on it for an own property. That is the same thing only while every object on the chain reads like an ordinary
one. With a Proxy on the chain the read ran the proxy's `getOwnPropertyDescriptor` and `getPrototypeOf` traps instead
of its `get` trap. With a typed array on the chain, whose `[[Get]]` answers every numeric key itself, an index on
`Object.prototype` showed through it:

```js
const log = [];
const arr = [1, , 3];
Object.setPrototypeOf(arr, new Proxy(Array.prototype, {
  get(t, k, r) { log.push('get ' + String(k)); return k === '1' ? 'P' : Reflect.get(t, k, r); },
  getOwnPropertyDescriptor(t, k) { log.push('gopd ' + String(k)); return Reflect.getOwnPropertyDescriptor(t, k); },
  getPrototypeOf(t) { log.push('getPrototypeOf'); return Reflect.getPrototypeOf(t); }
}));
log.length = 0; arr[1]; log.join()
// 4.16.x / earlier 5.0: 'gopd 1,getPrototypeOf,get 1'    5.x: 'get 1'
log.length = 0; [...arr].join()
// 4.16.x / earlier 5.0: '1,,3'    5.x: '1,P,3'

const typed = [1, , 3];
Object.setPrototypeOf(typed, Object.create(new Int8Array(0)));
Object.prototype[1] = 'o';
typed[1]
// 4.16.x / earlier 5.0: 'o'    5.x: undefined
```

These readers now ask an exotic prototype its `[[Get]]` and nothing else:

- a computed member read and `Reflect.get`;
- the array iterator's values and entries, which is what `for`-`of`, spread and `Array.from` over an array use;
- `join`, `at`, `find`, `findIndex`, `findLast` and `findLastIndex`;
- an array pattern: a parameter's, a declaration's and an assignment's (4.235, 4.236);
- from C#, the `JsArray` indexer, its enumerator and `ToArray()`.

A host `ObjectInstance` on the chain that overrides `Get` is now asked for the index, with the array as the receiver,
instead of being probed for an own property and passed over. A getter on an ordinary prototype runs with the array as
its receiver, as before.

The array iterator's keys (`arr.keys()`) no longer read the element at each step, which they never needed to. A getter
at an index, own or inherited, therefore no longer runs while the keys are listed.

The `Array.prototype` methods whose spec asks `HasProperty` before `Get` (`forEach`, `map`, `filter`, `some`, `every`,
`reduce`, `indexOf` and the rest) still ask both, so a Proxy prototype sees its `has` trap first. So does
`ArrayInstance.TryGetValue(uint, out JsValue)`, which stays hole-aware: it reports `false` when `HasProperty` does, and
otherwise returns what `Get` returns. An array whose prototype chain is the intrinsic `Array.prototype` and
`Object.prototype`, with no index on either, reads what it did. There is no switch back.

### 4.238 A CDP evaluation stopped by an execution limit is a thrown error naming it, and `jint-browser serve` allows two minutes per task ([#4619](https://github.com/sebastienros/jint/issues/4619))

**What a client is told.** `Runtime.evaluate`, `Runtime.callFunctionOn` and `Runtime.runScript` answer a script that
an execution limit stopped — a page's `BrowserOptions.MaxTaskDuration` or `MemoryLimit`, or an engine's
`LimitExecutionTime`, `LimitStatements`, `LimitMemory` or `MaxRecursionDepth` — with `exceptionDetails` carrying an
`Error` whose description names the limit, for a page
`Error: Task exceeded MaxTaskDuration (5s): … Raise BrowserOptions.MaxTaskDuration (jint-browser --max-task-duration)`.
They used to answer `-32000 "Command timed out"` at exactly the budget, because the mailbox read the limit's
`TimeoutException` as its own command timeout, and Playwright reports any such protocol error from an evaluation as
*"Execution context was destroyed, most likely because of a navigation"*. The context is not destroyed: the next
command runs in the same document. A command awaiting a promise whose reaction the limit discarded with the turn's
checkpoint is answered the same way rather than never. Every other command stopped by a limit is a `-32000` whose
message names it.

**`serve`'s default.** Trusted pages under `jint-browser serve` get two minutes per task unless
`--max-task-duration` says otherwise: past any protocol client's own timeout, since Chromium has no per-task
ceiling, and still finite so a page a killed client left running cannot spin for ever. `--untrusted` keeps its
profile's ceiling; `fetch` and `eval` keep five seconds; `BrowserOptions.MaxTaskDuration`'s own default is
unchanged. Pass `--max-task-duration 5s` for the old one, or `0` for none.

**Named access on the window.** A name that `EventTarget.prototype` or `Object.prototype` owns is no longer looked
up among the document's elements, which is WebIDL's named property visibility: `<div id="hasOwnProperty">` no longer
shadows `hasOwnProperty`, and is not listed by `Object.getOwnPropertyNames` of the named-properties object. Every
bare call to an inherited global used to walk the whole document first.

### 4.239 A wrapped CLR object lists its reflected members in declaration order on .NET Framework too ([#4638](https://github.com/sebastienros/jint/pull/4638))

`Reflect.ownKeys`, `Object.getOwnPropertyNames`, `Object.keys` and `for..in` over an `ObjectWrapper` list its
properties, then its fields, then its methods, each the most-derived type's first and in declaration order. That is
the order .NET already reported, so nothing changes there. On .NET Framework the order was whatever its reflection
cache held: a member somebody had looked up by name came first, so two listings of one wrapper could disagree, with a
`ContainsKey` call or a garbage collection in between. A host that sorted the keys itself is unaffected.

### 4.240 `toSorted`, `toReversed`, `with`, `sort`, `Array.from` and the `toArray` helpers refuse a list past `MaxArraySize` ([#4520](https://github.com/sebastienros/jint/issues/4520))

`Options.Constraints.MaxArraySize` bounds every array a script can build from a count (§4.217, §4.221). A few
built-ins still built one past it, from an array-like's `length` or from the values an iterator yields. With
`MaxArraySize = 4`:

```js
Array.prototype.toSorted.call({ length: 10 });
// earlier previews: an array of 10 elements
// 5.x:              MemoryLimitExceededException ("The array size 10 is larger than maximum allowed (4)")
```

Each of these now ends the run with that exception, where it used to return an array or an unbounded list:

- `Array.prototype.toSorted`, `toReversed` and `with` on an array-like whose `length` is past the limit. The
  exception comes where the specification sizes the result (`ArrayCreate(len)`), before any element is read.
- `Array.prototype.sort` on an array-like that reports more elements present than the limit. A sparse array-like
  with a large `length` and few elements still sorts.
- `Array.from`, `Iterator.prototype.toArray` and `AsyncIterator.prototype.toArray` over an iterator that yields more
  values than the limit. The collection stops at the first value that does not fit and closes the iterator, as the
  built-in's own abrupt completion does, so a generator's `finally` runs and an infinite one no longer fills memory.
  For `AsyncIterator.prototype.toArray` the exception comes out of whatever drains the event loop, and the promise
  it returned never settles.

`toSpliced`, `Array.from` over an array-like, and the lists `Object.groupBy` and `Map.groupBy` build were already
bounded and are unchanged.

**What could break:** a host that set a finite `MaxArraySize`, or runs `Options.ForUntrustedCode`, and relied on one
of these returning a larger array. `sort` of a real array that a host built longer than the limit with
`new JsArray(engine, items)` now throws too. A host with no `MaxArraySize` (`uint.MaxValue`, the default) is unchanged,
and a list of exactly `MaxArraySize` elements is still allowed. There is no switch back: raise `MaxArraySize`.

### 4.241 A `JObject` or `JArray` that crosses as `JToken` is the object it is as itself ([#4524](https://github.com/sebastienros/jint/issues/4524))

[§4.222](#4-222-an-index-on-a-wrapped-jobject-is-one-more-of-its-keys-4501) made a wrapped `JObject` a keyed object,
but only when it crossed as `JObject`. A member typed `JToken` (a POCO property, a method such as `SelectToken`, a
field), `JContainer`, `object` or `IDictionary<string, JToken>` wrapped it against that declared type, and none of
those is a dictionary whose list Jint knew to ignore. So it was still a view of its `JProperty` nodes:

```js
// host: engine.SetValue("host", new { Data = (JToken) JObject.Parse("{ \"a\": 1, \"b\": 2 }") });
Object.keys(host.Data)          // earlier previews: InvalidOperationException out of Evaluate   5.x: ["a", "b"]
JSON.stringify(host.Data)       // earlier previews: InvalidOperationException                   5.x: {"a":1,"b":2}
Object.getPrototypeOf(host.Data) === Object.prototype  // earlier previews: false (Array.prototype)  5.x: true
Array.prototype.slice.call(host.Data).length           // earlier previews: 2 (the JProperty nodes)   5.x: 0
```

Typed `object` or `IDictionary<string, JToken>`, reads by key already worked, but the object was on
`Array.prototype` with a `length` of 0, and under `AllowWrite` a delete answered `false`. A `JArray` typed `JToken`
was a list, but every name that is not an index went through `JToken`'s object indexer, and `JArray`'s throws
`ArgumentException`: `x.foo`, `x.push(3)` and `JSON.stringify(x)` (which looks up `toJSON`) threw out of `Evaluate`,
and `x[0] = 7` under `AllowWrite` was silently dropped.

Now a list that crosses as a class it derives from (`JToken`, `JContainer`) is wrapped as its own type. A `JObject`
that crosses as `object` or as an interface other than a list interface is wrapped as `JObject`, and one that crosses
as `IDictionary<string, JToken>` keeps that exposure without the list view. Every one of these answers what the
`JObject` or the `JArray` answers when it crosses as itself, as [§4.222](#4-222-an-index-on-a-wrapped-jobject-is-one-more-of-its-keys-4501)
describes for a `JObject`. Reading the same member twice still hands script the same wrapper. A `JValue` crossed as
its value before and still does.

**What could break:** script that read a `JObject`'s `JProperty` nodes by position through such a member, or relied
on it being on `Array.prototype`, and a host `catch` written for the exceptions above. What did not change: a list
declared as a list interface (`IList<T>`, `IReadOnlyList<T>`, `IList`) keeps the view it names, so a `JObject`
handed over as `IList<JToken>` is still a list of its nodes; a list declared as an interface that is not a list is
wrapped as before unless its runtime type is addressed by key alone, as `JObject`, `OrderedDictionary<string, TValue>`
and System.Text.Json 9's `JsonObject` are; and an object that is not a list is wrapped as before whatever it is
declared as. The same holds for any host type, not only Newtonsoft's: a host list type that crosses as a base class
is wrapped as its own type, with its own list view. A list declared as `object` is wrapped as its runtime type, as
[§4.247](#4-247-a-list-typed-object-is-the-list-it-is-as-itself-and-a-jsonnode-member-is-one-wrapper) describes.
There is no switch back.

### 4.242 An `OrderedDictionary<int, TValue>` is the keyed object a `Dictionary<int, TValue>` is ([#4527](https://github.com/sebastienros/jint/issues/4527))

[§4.222](#4-222-an-index-on-a-wrapped-jobject-is-one-more-of-its-keys-4501) applied to string-keyed dictionaries
only. A dictionary with any other key type that is also a list of its entries, such as `OrderedDictionary<int, TValue>`
(.NET 9 and later), was still wrapped as a view of that list, while `Reflect.ownKeys` listed its keys:

```js
// host: engine.SetValue("x", new OrderedDictionary<int, string> { [5] = "a", [7] = "b" });
x[0]              // earlier previews: the KeyValuePair at position 0    5.x: undefined
x[5]              // earlier previews: undefined (past the list's end)   5.x: "a"
x["5"], 5 in x    // "a", true before and after
Reflect.ownKeys(x)                       // ["5", "7"] before and after
Array.prototype.slice.call(x).length     // earlier previews: 2 (the entries)   5.x: 0
```

Under `AllowWrite`, `x[0] = "z"` was an `InvalidCastException` out of `Evaluate` (the string converted to a
`KeyValuePair` for position 0), and `delete x[5]` answered `true` with the entry still there.

Now such a type answers every lane the way a `Dictionary<int, TValue>` holding the same entries does: reads, `in`,
`hasOwnProperty`, `Reflect.ownKeys`, `for..in`, `JSON.stringify`, writes and deletes under `AllowWrite`, and
`x["5"]` reads the same key as `x[5]`. Through a member, the [§4.241](#4-241-a-jobject-or-jarray-that-crosses-as-jtoken-is-the-object-it-is-as-itself-4524)
rules apply unchanged. A host dictionary with a non-string key that implements only the generic dictionary contracts,
and not the non-generic `IDictionary`, now lists its keys from `Reflect.ownKeys`, `Object.keys`, `for..in` and
`JSON.stringify`, where it listed its CLR members (`Keys`, `Values`, `Count`, ...) before.

**What could break:** script that read an `OrderedDictionary<TKey, TValue>` with a non-string key by position, or
relied on it being on `Array.prototype`, a host `catch` written for the exception above, and script that enumerated
the CLR members of such a generic-only dictionary. What did not change: `Dictionary<TKey, TValue>`, `SortedList<TKey, TValue>` and
`SortedDictionary<TKey, TValue>`, which are no list; a member declared as a list interface (`IList<T>`,
`IReadOnlyList<T>`, `IList`) keeps the list view it names; and a dictionary whose list holds its values and that
declares an integer indexer of its own for that list, other than the one taking its key, keeps its positions.
`GetAt` and `SetAt` remain callable for positional access. There is no switch back.

### 4.243 A wrapped CLR object lists a projection once the script redefines it or the object stops being extensible ([#4528](https://github.com/sebastienros/jint/issues/4528))

A wrapped CLR object makes a few properties of its own that its target does not report: the `length` forwarder of a
list or array, `Symbol.iterator` on anything enumerable, `toJSON` on a type with a public `toJSON()` method, and
`Symbol.dispose` / `Symbol.asyncDispose` on an `IDisposable` / `IAsyncDisposable`. None of them was ever listed. A
script could make one non-configurable without `Reflect.ownKeys` showing it, and `Object.freeze` and `Object.seal`
left them configurable while `Object.isFrozen` and `isSealed` answered `true`:

```js
// host: engine.SetValue("list", new List<int> { 1, 2 }); engine.SetValue("stream", new MemoryStream());
Object.defineProperty(list, Symbol.iterator, { value: function* () { }, configurable: false });
Reflect.ownKeys(list)        // earlier previews: ['0', '1']          5.x: ['0', '1', Symbol(Symbol.iterator)]
Object.freeze(stream);
Object.getOwnPropertyDescriptor(stream, Symbol.dispose).configurable
                             // earlier previews: true, though isFrozen was true    5.x: false
```

A projection is now listed in two cases:
- **The script redefines it** through `Object.defineProperty`, `Reflect.defineProperty` or anything else that reaches
  `[[DefineOwnProperty]]`. Deleting it takes it off the list again.
- **The wrapper becomes non-extensible**, through `Object.preventExtensions`, `Object.seal` or `Object.freeze`. Every
  projection is listed from then on, so `seal` and `freeze` make each of them non-configurable, and `isSealed` and
  `isFrozen` check each of them.

An extensible wrapper whose projections the script has not redefined lists exactly what it did before, and on it a
reflected member such as `Count` or `ToString` is still not listed. A listed projection follows the target's keys and
comes ahead of the properties the script created, as an array's `length` does: `Reflect.ownKeys` over a frozen
`List<int> { 1, 2 }` is `['0', '1', 'length', Symbol(Symbol.iterator)]` with the list's members, which a
non-extensible view lists since
[§4.249](#4-249-a-wrapped-clr-object-s-member-deleted-once-it-is-non-extensible-stays-deleted-and-a-non-extensible-view-or-dictionary-lists-its-members-4682),
between `'1'` and `'length'`. The projections are non-enumerable, so
`Object.keys`, `for..in`, `Object.assign`, spread and `JSON.stringify` do not change. `Reflect.ownKeys`,
`Object.getOwnPropertyNames`, `Object.getOwnPropertySymbols`, and `GetOwnPropertyKeys` / `GetOwnProperties` on the host
side include them. An `ownKeys` trap of a proxy over such a wrapper that leaves one out now throws a `TypeError`.

**What could break:** over a sealed, frozen or non-extensible wrapper, or one whose projection the script redefined,
`Reflect.ownKeys` now includes a symbol, so a script that calls `.join()` on that list throws. Map the keys through
`String` first. `Object.isSealed` and `Object.isFrozen` now answer `false` for a wrapper with projections that was
only made non-extensible, because its projections are still configurable. There is no switch back.

### 4.244 A wrapped CLR object keeps a projection the script redefined or deleted, instead of making it again from the CLR side ([#4678](https://github.com/sebastienros/jint/pull/4678))

Two lanes of a wrapped CLR object answered a projection (see
[§4.243](#4-243-a-wrapped-clr-object-lists-a-projection-once-the-script-redefines-it-or-the-object-stops-being-extensible-4528))
from the CLR side after the script had taken it over.

**A `length` the script redefined is what reads and writes reach.** A read of `length` on a collection that
implements `ICollection` (a list, an array, a `Queue<T>`, a `ReadOnlyCollection<T>`) answered `Count` without looking
at the property the script had stored, while `Object.getOwnPropertyDescriptor` reported the script's. A write to it
resized the list:

```js
// host: engine.SetValue("list", new List<int> { 1, 2, 3 });   // AllowWrite on
Object.defineProperty(list, 'length', { value: 7, writable: true, configurable: true });
list.length                  // earlier previews: 3      5.x: 7
list.length = 1              // earlier previews: the list loses two elements, and list.length is 1
                             // 5.x: the property is 1, and the list keeps its three elements
```

The same holds for a `length` the script redefined as an accessor, froze, or defined after deleting the forwarder of a
collection that has no `Length` member.

**A projection deleted from a non-extensible wrapper stays deleted.** A non-extensible object may not gain a property,
but the next read made `Symbol.iterator` again, and resolved `toJSON`, or an array's `length`, from the CLR type
again. Now the read reaches the prototype, as it does on an ordinary object:

```js
// host: engine.SetValue("dict", new Dictionary<string, int> { ["a"] = 1 });
Object.preventExtensions(dict);
delete dict[Symbol.iterator];
[...dict]                    // earlier previews: [['a', 1]]    5.x: TypeError, dict is not iterable
```

On a list or an array the read finds `Array.prototype[Symbol.iterator]` and `Array.prototype.length` (`0`). On an
extensible wrapper nothing changes: a deleted projection is made again on the next read, and a deleted `length` reads
`Count` again.

**What could break:** a script that redefines `length` on a wrapped collection and expects reads to go on answering
the count, or a write to resize the collection. Leave the forwarder alone, or delete the redefinition, after which a
read answers `Count` again. There is no switch back.

### 4.245 A wrapped dictionary's entry is a data property, writable and configurable where the host allows it to change ([#4679](https://github.com/sebastienros/jint/pull/4679))

An entry of a wrapped dictionary whose key type is not `string` (`Dictionary<int, T>`, `Dictionary<long, T>`,
`IReadOnlyDictionary<int, T>`, a `DayOfWeek`-keyed one, and so on) reported the indexer's accessor pair:
`Object.getOwnPropertyDescriptor` returned `get` and `set` functions and no `value`, and the entry was never
configurable, so `delete d[5]` answered `false` and kept it and `Object.defineProperty` threw. A string-keyed
dictionary's entry was already a data property, but it reported `writable: false` even when an assignment would change
it. Now every entry is a data property whatever the key type, as the same key on an ordinary object is:

```js
// host: engine.SetValue("d", new Dictionary<int, string> { [5] = "a" });   AllowWrite = true
Object.getOwnPropertyDescriptor(d, 5)
// earlier previews: { get: f, set: f, enumerable: true, configurable: false }
// 5.x:              { value: 'a', writable: true, enumerable: true, configurable: true }
delete d[5]     // earlier previews: false, the entry stays    5.x: true, the dictionary no longer holds 5
```

- **`writable` and `configurable` say whether script may change the entry**: both are `true` under
  `Options.Interop.AllowWrite` when the dictionary accepts writes, and both are `false` without `AllowWrite`, for an
  `IReadOnlyDictionary<TKey, TValue>` that is not also an `IDictionary<TKey, TValue>`, and for a dictionary that
  reports itself read-only (`ReadOnlyDictionary`, `ImmutableDictionary`, `FrozenDictionary`). `enumerable` is `true`.
  That applies to string keys too, so `writable` of a string-keyed entry changes from `false` to `true` under
  `AllowWrite`, and `configurable` of a read-only dictionary's entry changes from `true` to `false`.
- **`Object.freeze`, `Object.isFrozen` and `Object.defineProperty` read the same answer.** Freezing makes each entry
  non-writable and non-configurable, as for a string-keyed dictionary. `Object.defineProperty` over a read-only
  dictionary's entry now throws a `TypeError` for a new value, where it used to define a property on the wrapper that
  shadowed the entry; over a writable entry it defines that property, now for any key type, and `d[5]` reads it.
- **The entry is the dictionary's at the moment it is asked.** A non-string-keyed entry's descriptor used to be
  stored on the wrapper by the first read, so an entry the host removed afterwards stayed an own property: `5 in d`
  answered `true` and `d[5]` read `undefined`. Neither happens now.
- Reads, writes and enumeration of entries do not change, nor do the dictionary's own members, such as `Count`.
  A non-generic `IDictionary` such as `Hashtable` keeps its accessor pair.

There is no switch back.

### 4.246 `Array.fromAsync` hands its mapper the iterator's value as it is, and awaits the source's `return` when it closes it ([#4526](https://github.com/sebastienros/jint/issues/4526))

Over an async iterable, `Array.fromAsync`'s mapper is now called with each value the iterator answered, without
awaiting it first; only what the mapper returns is awaited. In 4.x and earlier 5.0 builds Jint awaited the value
before calling the mapper. That differed from V8 and from the specification:

```js
const it = { [Symbol.asyncIterator]() { let done = false; return {
  next() { const r = { value: Promise.resolve(7), done }; done = true; return r; } }; } };
await Array.fromAsync(it, v => typeof v);
// 4.x / earlier 5.0: ['number']    5.x: ['object']
```

A promise that rejects is now handed to the mapper too. It used to reject the result and close the source. Values
from a sync iterable are still awaited as they were, by the async-from-sync wrapper, and a call without a mapper never
awaited them.

When the mapper throws or rejects, or storing an element fails, the source's `return` is called as before. What it
answers is now awaited before the result rejects, and a thenable's `then` is called. The result still rejects with the
mapper's error, whatever `return` answers, but one microtask later than before for a plain object (two for a
thenable). A wrapped CLR collection's iterator is disposed once that answer has settled, not when `return` is called.
Each element also settles one microtask earlier than before, so the result settles at the same turn as V8's.

An iterator result whose `done` or `value` getter throws now rejects the result with that error, and the source is
not closed. The result used to stay pending forever. `value` is no longer read from the result that says `done`.
There is no switch back.

### 4.247 A list typed `object` is the list it is as itself, and a `JsonNode` member is one wrapper

Three follow-ups to [§4.241](#4-241-a-jobject-or-jarray-that-crosses-as-jtoken-is-the-object-it-is-as-itself-4524)
and [§4.242](#4-242-an-ordereddictionary-int-tvalue-is-the-keyed-object-a-dictionary-int-tvalue-is-4527).

**A list that crosses through a member typed `object`** (a property, a method's return value, a field) was wrapped
as the non-generic list view, not the typed view it gets when it crosses as itself. Reads worked, but writes handed
the list the raw script value:

```js
// host: engine.SetValue("host", new { Items = (object) new List<int> { 1, 2 } }), with AllowWrite
host.Items[0] = 7     // earlier previews: ArgumentException out of Evaluate ("7" is not an Int32)   5.x: 7
host.Items.push(3)    // earlier previews: the same ArgumentException                               5.x: 3
// a JArray typed object: earlier previews "Argument is not a JToken"                              5.x: as a JArray
```

Now a target declared as `object`, through a member or through `ObjectWrapper.Create(engine, target, typeof(object))`,
is wrapped exactly as if it crossed as its runtime type, which is the type `ObjectWrapper.ClrType` already reported.
A value read out of a `Dictionary<string, object>` crossed as its runtime type before and still does.

**A `JsonObject` or `JsonArray` that crosses through a member typed `JsonNode`** was wrapped as its own type, but
the wrapper caches (`TrackObjectWrapperIdentity`, `CacheRecentObjectWrappers`) compared it with `JsonNode` and missed,
so every read built a new wrapper. Reading the member twice now hands script the same wrapper.

**A dictionary that is a list of its entries through the generic `IList<KeyValuePair<TKey, TValue>>` alone**, not
the non-generic `IList`, and that crosses as `ICollection<KeyValuePair<TKey, TValue>>` or
`IReadOnlyCollection<KeyValuePair<TKey, TValue>>`, was wrapped as that collection's count-only view: on
`Array.prototype`, with a `length`, and `JSON.stringify` giving `[null,null]`. It is now the keyed object it is as
itself, as a `JObject` typed `ICollection<JToken>` already was.

**What could break:** a host `catch` written for the exceptions above. What did not change: an ordinary dictionary
or set declared as a collection interface keeps that view, a list declared as a list interface keeps the view it
names, and an object that is not a list is wrapped as before whatever it is declared as. There is no switch back.

### 4.248 On .NET Framework and `netstandard`, a System.Text.Json `JsonValue` crosses as the primitive it holds ([#4681](https://github.com/sebastienros/jint/issues/4681))

On .NET 10 and later a `JsonValue` has always crossed into script as the number, string, boolean or null it holds.
On the `net472`, `netstandard2.0` and `netstandard2.1` assets it was wrapped as a CLR object. Jint does not reference
System.Text.Json there, so nothing recognized the type. That broke every JSON document a host handed script:

```js
// host: engine.SetValue("obj", JsonNode.Parse("""{"a":1,"b":"x","c":[1,2]}"""))
typeof obj.a             // earlier previews on net472: "object"                          5.x: "number"
obj.b === 'x'            // earlier previews on net472: false                             5.x: true
JSON.stringify(obj)      // earlier previews on net472: TypeError "Cyclic reference detected."
                         // 5.x: {"a":1,"b":"x","c":[1,2]}
```

Those assets now recognize a `JsonValue` by its type name, once per runtime type, and convert it by the rules the
.NET 10 asset uses, NaN, the infinities and `-0` included. Jint still takes no dependency on the System.Text.Json
package.

Two fixes reach every target framework, .NET 10 included:

- **A `float` NaN or infinity** (`JsonValue.Create(float.NaN)`) threw an `ArgumentException` out of the conversion,
  because the JSON writer has no spelling for it. It now crosses as `NaN`, `Infinity` or `-Infinity`, as a `double`
  one already did.
- **A `JsonValue` created around a CLR object or collection** (`JsonValue.Create(new Poco())`,
  `JsonValue.Create(new[] { 1, 2 })`) ended the process on .NET 10 with a stack overflow: its conversion converted
  the same value again. It holds no primitive, so it is now wrapped like any other CLR object, on every target.

**What could break:** script, or an `ObjectConverter`, that handled the wrapper. A converter that turned `JsonValue`
into a primitive itself still works: registered converters run before Jint's own conversion. There is no switch back.

### 4.249 A wrapped CLR object's member deleted once it is non-extensible stays deleted, and a non-extensible view or dictionary lists its members ([#4682](https://github.com/sebastienros/jint/issues/4682))

A member a wrapped CLR object resolves from its type, such as a method, broke two rules of a non-extensible object
([§6.1.7.3](https://tc39.es/ecma262/#sec-invariants-of-the-essential-internal-methods)), as
[§4.244](#4-244-a-wrapped-clr-object-keeps-a-projection-the-script-redefined-or-deleted-instead-of-making-it-again-from-the-clr-side-4678)
fixed for the projections.

**A member deleted from a non-extensible wrapper stays deleted.** A method is reported configurable, and `delete`
answered `true`, but the next read resolved it from the CLR type again:

```js
// host: engine.SetValue("list", new List<int> { 1, 2 }); engine.SetValue("poco", new Poco()); // string Hello()
Object.preventExtensions(poco);
delete poco.Hello            // true, as before
typeof poco.Hello            // earlier previews: 'function'    5.x: 'undefined'
'Hello' in poco              // earlier previews: true          5.x: false
```

The read reaches the prototype, as it does on an ordinary object, and `Object.defineProperty` or a write cannot put the
member back. A proxy whose `deleteProperty` trap forwards to such a wrapper no longer throws a `TypeError`. A member
reported non-configurable, such as a property, is not deleted, as before. On an extensible wrapper nothing changes: a
deleted member is resolved again on the next read.

**A non-extensible view or dictionary lists its members.** A list or array view lists its positions, and a dictionary
its entries, and neither listed `Contains`, `Count`, `ContainsKey` or any other member, though
`Object.getOwnPropertyDescriptor` describes each. Once the wrapper is non-extensible (`Object.preventExtensions`,
`Object.seal`, `Object.freeze`) they are listed, after the positions or entries and ahead of the projections:

```js
Object.freeze(list);
Reflect.ownKeys(list)        // earlier previews: ['0', '1', 'length', Symbol(Symbol.iterator)]
                             // 5.x: ['0', '1', 'Capacity', 'Count', 'Add', ..., 'length', Symbol(Symbol.iterator)]
Object.getOwnPropertyDescriptor(list, 'Contains').configurable
                             // earlier previews: true, though isFrozen was true    5.x: false
```

So `Object.freeze` and `Object.seal` reach every member, and `isFrozen` and `isSealed` check each of them. A proxy's
`ownKeys` trap over such a wrapper may report a member `getOwnPropertyDescriptor` describes, which threw a
`TypeError` before. A member is listed under its CLR name; a lowerCamel spelling the resolver also answers, such as
`contains`, is not. An extensible view or dictionary lists exactly what it did before.

**Each name is listed once.** A plain wrapper listed an overloaded method once per overload, so `Reflect.ownKeys` over
an object with `Hello()` and `Hello(string)` gave `['Hello', 'Hello']`, and a forwarding `ownKeys` trap threw.

**A member of a view or a dictionary is non-enumerable.** A string-keyed dictionary's members already were. A list's
`Count` and `Capacity`, an array's `Length`, and the properties of a dictionary of any other key type reported
`enumerable: true`, which no enumeration showed because none listed them. They report `false` now, so `Object.keys`,
`for..in`, spread, `Object.assign` and `JSON.stringify` over a frozen view or dictionary still give its positions or
entries alone. On a `Hashtable`, a key spelled like a member, such as `Values`, is still that entry, and enumerable.

**What could break:** `Reflect.ownKeys` and `Object.getOwnPropertyNames` over a sealed, frozen or non-extensible view
or dictionary now include its members; filter on `Object.keys` for the contents alone. A script that read
`Object.getOwnPropertyDescriptor(list, 'Count').enumerable` reads `false`. A script that deletes a member from a
non-extensible wrapper and then reads it gets `undefined`. There is no switch back.

### 4.250 `Intl.Segmenter` finds words by the Unicode word boundary rules ([#4683](https://github.com/sebastienros/jint/issues/4683))

`Intl.Segmenter` with `granularity: "word"` now applies the word boundary rules of
[UAX #29](https://www.unicode.org/reports/tr29/#Word_Boundary_Rules) as ICU's root rules tailor them, the way V8 and
SpiderMonkey do, with Unicode 17.0 data of its own. In 4.x and earlier 5.0 builds it joined letters, digits, `'` and
`-` by a rule of its own, so a host that counts or indexes the words of a text gets different words:

| Input | 4.x / earlier 5.0 | 5.x and Node 26 |
| --- | --- | --- |
| `e-mail me` | `e-mail`, ` `, `me` | `e`, `-`, `mail`, ` `, `me` |
| `a.b` / `x@y.com` | `a`, `.`, `b` / `x`, `@`, `y`, `.`, `com` | `a.b` / `x`, `@`, `y.com` |
| `don’t` (U+2019) | `don`, `’`, `t` | `don’t` |
| `a_b` | `a`, `_`, `b` | `a_b` |
| `thumbs 👍🏽 up` on `net472` | the emoji split in two | the emoji one segment |

`isWordLike` is ICU's rule status: true for a segment that ends with a letter, a number, kana or an ideograph, so
`__` and `Ⓜ` are now word-like and `々` alone is not. The segments are the same on every target framework; they used
to follow the runtime's own Unicode data, which on `net472` predates emoji sequences and many scripts. ICU splits a
run of Chinese, Japanese, Thai, Lao, Khmer or Myanmar text into words with a dictionary that Jint does not have, so
such a run is still one word-like segment, as it was before. There is no switch back.

### 4.251 A string iterates by code point, not by grapheme cluster ([#4228](https://github.com/sebastienros/jint/issues/4228))

Iterating a string now yields one element per code point, as the specification and every other engine do: a
surrogate pair is one element, and every other code unit is one element, a lone surrogate included. In 4.x and
earlier 5.0 builds Jint yielded one element per .NET text element, which joins a CRLF, a letter and its combining
marks, or an emoji sequence held together by U+200D (zero width joiner) into one element:

```js
[...'\r\n'].length                         // 4.x / earlier 5.0: 1    5.x: 2
Array.from('e\u0301').length               // 4.x / earlier 5.0: 1    5.x: 2
[...'\u{1F468}\u200D\u{1F469}'].length     // 4.x / earlier 5.0: 1    5.x: 3
const [first] = '\r\n'; first              // 4.x / earlier 5.0: '\r\n'    5.x: '\r'
```

Every consumer of the string iterator changes with it: `for…of`, `for await…of`, spread, `Array.from`,
`Array.fromAsync`, array destructuring, `new Set(string)`, `Iterator.from(string)`, `yield*` over a string, and
`String.prototype[Symbol.iterator]` called directly. The old answers also depended on the runtime: .NET Framework kept a CRLF and an emoji
sequence apart and joined only combining marks, while .NET 5 and later join all three. Every target now gives the same
answer.

**What could break:** a script that counted user-perceived characters with `[...s].length` or walked them with
`for…of`. Splitting text into what a reader sees as characters is `Intl.Segmenter` with
`{ granularity: 'grapheme' }`, which follows the same Unicode rules on every target framework
([§4.252](#4-252-intl-segmenter-finds-grapheme-clusters-by-the-unicode-rules-the-same-on-every-target-framework)).
There is no switch back.

### 4.252 `Intl.Segmenter` finds grapheme clusters by the Unicode rules, the same on every target framework

`Intl.Segmenter` with `granularity: "grapheme"`, the default, now applies the extended grapheme cluster rules of
[UAX #29](https://www.unicode.org/reports/tr29/#Grapheme_Cluster_Boundary_Rules) with Unicode 17.0 data of its own,
as ICU and therefore V8 and SpiderMonkey do. It used to return .NET's text elements (`StringInfo`), which follow the
runtime's own Unicode data. On `net472` that data predates emoji sequences, CR LF and conjoining Hangul jamo, so a host
that counts or indexes the characters a user sees gets different segments there:

| Input (code points) | `net472` before | `net10.0`, `net11.0` before | 5.x on every target, and Node 26 |
| --- | --- | --- | --- |
| U+1F44D U+1F3FD (thumbs up, skin tone) | 2 segments | 1 | 1 |
| U+1F469 U+200D U+1F4BB (woman technologist) | 3 segments | 1 | 1 |
| U+1F1EB U+1F1EE (flag of Finland) | 2 segments | 1 | 1 |
| `\r\n` | 2 segments | 1 | 1 |
| U+1100 U+1161 U+11A8 (Hangul jamo) | 3 segments | 1 | 1 |
| U+0600 `a` (Arabic number sign, a prepended mark) | 2 segments | 1 | 1 |
| U+1E4D0 U+0301 (a Nag Mundari letter, a mark) | 2 segments | 1 | 1 |
| U+0915 U+094D U+0937 (Devanagari conjunct) | 2 segments | 2 | 1 |

The last row is GB9c, which no .NET runtime applies: a consonant joined to the one before it by a virama is one
cluster, in Devanagari, Bengali, Gujarati, Oriya, Telugu, Malayalam, Khmer, Myanmar, Balinese and the other scripts
Unicode marks `Indic_Conjunct_Break`, on every target framework. A lone surrogate is a segment of its own unless a mark
follows it, as in Node. There is no switch back.

### 4.253 A Chinese or Dangi narrow weekday is CLDR's, and `DefaultCldrProvider` narrows a name to its first grapheme cluster

`Intl.DateTimeFormat` with `calendar: "chinese"` or `"dangi"` and `weekday: "narrow"` now writes CLDR's narrow weekday
names, the ones the Gregorian formatter already wrote and ICU writes for every calendar: the stand-alone names when the
weekday is the only field, the format ones beside another field. It used to write `DefaultCldrProvider`'s narrow names,
which are derived from .NET's culture data and differ from CLDR, and from one target framework to the next:

| Locale, weekday | `net472` before | `net10.0`, `net11.0` before | 5.x on every target, and Node 26 |
| --- | --- | --- | --- |
| `vi`, Monday | `H` | `T` | `T2` |
| `ca`, Monday | `D` | `D` | `dl.` |
| `he`, Monday | U+05D1 | U+05D1 | U+05D1 U+05F3 |
| `ccp`, Thursday | U+1111D U+11133 | U+1111D U+11133 U+11122 U+11128 | U+1111D U+11133 U+11122 U+11128 |

Over every culture .NET knows, the lane now matches Node wherever the Gregorian lane does: 6,162 of 6,223 names on
`net10.0` (5,928 before) and 6,278 of 6,384 on `net472` (4,049 before). The names that still differ are tags Jint
resolves to other CLDR data than ICU does, `jv-Java` and `tzm-Arab` among them, and they differ in the Gregorian lane
too. A host's narrow weekdays still take CLDR's place when they differ from `DefaultCldrProvider.Instance`'s.

`DefaultCldrProvider.GetMonthNames(locale, "narrow", calendar)`, and `GetWeekdayNames(locale, "narrow")` where .NET's
narrowest names are its short ones, now cut a name after its first extended grapheme cluster
([UAX #29](https://www.unicode.org/reports/tr29/#Grapheme_Cluster_Boundary_Rules), as in [§4.252](#4-252-intl-segmenter-finds-grapheme-clusters-by-the-unicode-rules-the-same-on-every-target-framework))
rather than its first `StringInfo` text element, so a conjunct or a letter with its mark stays whole on every target
framework: on Windows `km`'s narrow December is U+1792 U+17D2 U+1793 U+17BC on `net10.0` (U+1792 U+17D2 before), and `ccp`'s
narrow Thursday the whole conjunct on `net472`. A derived provider that compares against these answers sees the new
ones. There is no switch back.

### 4.254 With operator overloading on, a BigInt, a string or a Date keeps its own operators ([#4737](https://github.com/sebastienros/jint/pull/4737))

With `Options.Interop.AllowOperatorOverloading = true`, an operator expression asked the CLR operator lookup about
every pair of operands, and the lookup reads each operand's CLR form. A value the engine created has one with operators
of its own: a BigInt is a `System.Numerics.BigInteger`, a string a `System.String`, a Date a `System.DateTime`. So
those operators answered in place of the specification's:

| Expression, with `a = 5n` | Node, and now with or without the option | Before, with the option on |
| --- | --- | --- |
| `a + 1n`, `-a`, `a << 2n`, `c += 1n` | a `bigint` | an `object` wrapping the `BigInteger` |
| `a + 1`, `a * 1.5` | `TypeError` | `6`, `5`, as wrapped `BigInteger`s |
| `+a`, `a >>> 1n` | `TypeError` | a wrapped `BigInteger` |
| `new Date(86400000) - new Date(0)` | `86400000` | a wrapped `TimeSpan` |
| `new String('a') == new String('a')` | `false` | `true` |
| `Symbol.iterator == Symbol.iterator` | `true` | `ArgumentException` out of `Evaluate` |

A CLR operator is now selected only when at least one operand is a host object, a CLR object projected into script.
The other operand may be anything, so a host `operator +(T, double)`, `(string, T)` or `(T, BigInteger)` still answers
`v + 1`, `'s' + v` and `v * 3n`, and two host objects still use `operator ==(T, T)`.

**What could break:** script that read a BigInt result's CLR members, or relied on `date1 - date2` being a `TimeSpan`.
Expose a host method for that instead. Nothing changes for `AllowOperatorOverloading = false`.

### 4.255 A projected `System.Type` no longer exposes its reflection-invocation members unless system reflection is enabled

A host that exposes a `System.Type` to script - as a property, a field, a method return value, or
`Engine.SetValue(name, (object) aType)` - still crosses it as a wrapped object, and its ordinary members
(`Name`, `FullName`, `IsAbstract`, ...) read as before. What changed is that the members that *invoke or
instantiate through reflection* - `Type.InvokeMember` chief among them, and `Invoke`, `CreateInstance`,
`CreateDelegate`, `GetValue`/`SetValue`, `MakeGenericType`/`MakeGenericMethod` on a reflection type - are now
hidden, reading as `undefined`, while `Interop.AllowSystemReflection` is off, which it is by default and under
`ForUntrustedCode`.

`Type.InvokeMember` returned its call's result directly, so unlike a returned `MethodInfo` or `Assembly` -
which the engine already refused to cross while reflection was off - it never passed through that guard, and
script holding any projected `Type` could invoke arbitrary CLR members by reflection (reading environment
variables, calling static methods) regardless of `AllowGetType`, `AllowSystemReflection` or `ForUntrustedCode`.
The hiding also covers the copies of these members script reaches them through: the `System.Reflection.IReflect`
interface that `System.Type` implements, and the .NET Framework `_Type`/`_MethodBase` COM mirror interfaces.

Set `Interop.AllowSystemReflection = true` to expose the invocation surface again; nothing else changes, and a
host that never projected a `Type` is unaffected.
### 4.256 A projected object no longer resolves the nested types of its class, and a type reference inside an array or object crosses as a function

Two ways a projected CLR object handed script more than the host projected are closed.

**An instance no longer answers a nested type.** Reading `instance.Nested` on a wrapped CLR object, where
`Nested` is a public nested type of the object's class, used to return a type reference to it - constructors and
static members included - even with CLR access off. C# has no `instance.Nested` either, and every `List<T>` and
`Dictionary<TKey, TValue>` declares a public `Enumerator`, so any projected collection was a type reference away.
It now reads as `undefined`. A nested type is still reached through its declaring type's own type reference,
`SomeType.Nested`, as before: export that with `TypeReference.CreateTypeReference` or reach it through
`importNamespace`.

**A type reference in an array or object crosses as the function it is.** A bare type reference passed to a CLR
parameter of type `object` crosses as a host-callable delegate. One inside an array or an object, such as
`host.Put([SomeType])`, used to cross as its `System.Type` instead, so any CLR member that stores an `object` and
returns it, `Dictionary<string, object>.Add` among them, gave script a wrapped `System.Type`. It now crosses as
the same delegate a bare one does.

**What could break:** script that read a nested type through an instance, or a host that expected the
`System.Type` inside an array or object script passed it. Take the type from its declaring type reference, or
pass the type from the host side.
### 4.257 `normalize`, `localeCompare` and `Intl.Collator` accept a lone surrogate, and a Lithuanian upper-casing keeps a leading dot above

Three string operations threw a raw CLR exception, which escaped `Evaluate` past a `catch (JavaScriptException)`
and past the script's own `try`/`catch`, on input any script can build.

- `String.prototype.normalize` normalizes the string as the code points the specification reads it as, so a lone
  surrogate stays where it is and the runs on either side of it are normalized: `'\uD800'.normalize()` is
  `'\uD800'`. It threw `ArgumentException`.
- `String.prototype.localeCompare`, `Intl.Collator.prototype.compare` and a `sort` given that comparator normalize
  the same way before comparing. They threw `ArgumentException` for a lone surrogate on either side.
- `toLocaleUpperCase('lt')` keeps a U+0307 COMBINING DOT ABOVE that starts the string, since nothing soft-dotted
  precedes it. It threw `IndexOutOfRangeException`.

**What could break:** nothing that worked before; each of these inputs threw.

### 4.258 A `Jint.Browser` page can no longer set a forbidden request header or read a `Set-Cookie` ([#4751](https://github.com/sebastienros/jint/pull/4751))

A page's script, and its workers' scripts, are now held to the Fetch Standard's
[forbidden request-header](https://fetch.spec.whatwg.org/#forbidden-request-header) and
[forbidden response-header name](https://fetch.spec.whatwg.org/#forbidden-response-header-name) lists, as a
browser's are. Before, a page could put `Host`, `Cookie`, `Origin`, `Referer`, `Content-Length`, a `Sec-` or
`Proxy-` header and the rest of the list on the wire, and could read every `Set-Cookie` — an `HttpOnly` one
included — through `response.headers`, `getSetCookie()`, `getResponseHeader` and `getAllResponseHeaders`.

- `fetch`, `new Request(…)`, a request's `headers.append`/`set`/`delete` and `XMLHttpRequest.setRequestHeader`
  silently drop a forbidden request header, as the standard's `request` guard does; the engine's own `Origin`,
  `Referer` and `Cookie` are still sent.
- A fetched response, an `XMLHttpRequest`'s response headers and `new Response(…, { headers })` never carry
  `Set-Cookie` or `Set-Cookie2`. The context's cookie jar still stores them, the request log and the DevTools
  `Network` domain still show them, and `HttpOnly` cookies are still sent.

An engine that is not a `Jint.Browser` page is unchanged: core `fetch` and `XMLHttpRequest` run server-side,
where those headers are exactly what a script needs, and enforce neither list.

**What could break:** a page script that set one of those headers, or parsed `Set-Cookie` off a response. Set a
request header from the host instead — a `Page.RouteAsync` handler or the DevTools `Fetch` domain — and read
cookies through `BrowserContext.CookieJar`.

### 4.259 A `Jint.Browser` page's cross-origin `fetch`, `XMLHttpRequest` and `EventSource` follow CORS ([#4753](https://github.com/sebastienros/jint/pull/4753))

A request a page's script (or its worker's) makes to another origin is now held to the
[CORS protocol](https://fetch.spec.whatwg.org/#http-cors-protocol). Before, the page read any origin's
response whole, including a credentialed one that carried that origin's `HttpOnly` session.

- A cross-origin request sends `Origin`, a `GET` included. It fails with `TypeError: Failed to fetch` (an
  `XMLHttpRequest` fires `error`, an `EventSource` fires `error`) unless every response it reaches carries
  `Access-Control-Allow-Origin` naming the page's origin — or `*` for a request without credentials — and,
  for `credentials: "include"` / `withCredentials`, `Access-Control-Allow-Credentials: true`.
- A request a simple form could not have sent — a method other than `GET`, `HEAD` or `POST`, or a header
  outside the CORS safelist such as `Content-Type: application/json` — is preceded by an `OPTIONS`
  preflight, and is never sent when the preflight's `Access-Control-Allow-Methods`/`-Headers` do not allow it.
- What script reads of an allowed response is CORS-filtered: `response.type` is `"cors"`, and only the
  safelisted headers and those `Access-Control-Expose-Headers` names are visible.
- `mode: "no-cors"` keeps only safelisted headers and `GET`/`HEAD`/`POST`, and answers an opaque response
  (`type: "opaque"`, status 0, no headers, no body).

A module script - a page's `<script type=module>` or `import()`, and a worker's `import` - is a `cors`-mode
fetch too, so a cross-origin one needs `Access-Control-Allow-Origin`.

Same-origin requests, the document, its classic subresources, and any request a host answers
through `Page.RouteAsync` or the DevTools `Fetch` domain are unchanged. An engine that is not a
`Jint.Browser` page is unchanged: it has no origin, and reads every response whole.

**What could break:** a page whose script reads another origin that does not send CORS headers. Make that
origin send them, or have the host fetch it and answer the page through a `Page.RouteAsync` route.

### 4.260 The DevTools endpoint refuses a request a web page sent: a foreign `Host`, an unlisted `Origin`, or `/json/new` without `PUT` ([#4752](https://github.com/sebastienros/jint/pull/4752))

`DevToolsServer` — and so `jint-browser serve` and `Jint.Browser`'s CDP endpoint — served `/json`,
`/json/list`, `/json/version`, `/json/new` and `/json/close` and accepted the WebSocket upgrade whatever the
`Host` and `Origin` headers said. A web page open in the user's browser could therefore open a socket to the
loopback port, which CORS does not cover, or reach the documents by DNS rebinding, and call
`Runtime.evaluate` in the host process.

Every request on the port now passes Chrome's remote-debugging checks first, and a refused one is answered
`403 Forbidden` with a plain-text reason:

| Header | Accepted | Refused |
| --- | --- | --- |
| `Host` | absent; an IP address (`127.0.0.1:9222`, `[::1]:9222`); `localhost`; the name `DevToolsServerOptions.Host` was set to; a name in the new `AllowedHostNames` | any other name, a repeated header |
| `Origin` | absent; `devtools://devtools`, Chrome's bundled front end; a value in the new `AllowedOrigins`; anything when `AllowedOrigins` contains `*` | any other value, including `null` and an empty one; a repeated header |

Puppeteer, Playwright, chromedp, PuppeteerSharp and `ClientWebSocket` send no `Origin` and connect to
`127.0.0.1` or `localhost`, so they are unaffected. Both lists are empty by default and read when the server
is constructed; a blank entry, or a host name with a port, throws `ArgumentException` there.

`/json/new` answers only `PUT`, as Chrome's does since version 111: a `GET`, `POST` or any other method is
`405 Method Not Allowed` with `Allow: PUT`, so a cross-site `<img>` or form cannot create a target.

**What could break:** a client that runs in a web page, such as a DevTools front end served from a web
origin, a client whose WebSocket library adds an `Origin` header of its own, and a client
that reaches the server by a host name. Restore any of them with
`options.AllowedOrigins.Add("<the origin the 403 names>")` or `options.AllowedHostNames.Add("jint-debug")`;
`jint-browser serve` takes `--allow-origin` and `--allow-host`, each repeatable. A client that sent
`GET /json/new` sends `PUT /json/new` instead.

### 4.261 A reflection value is refused with a catchable `TypeError`, and the runtime handles count as reflection ([#4754](https://github.com/sebastienros/jint/pull/4754))

While `Interop.AllowSystemReflection` is off, which it is by default and under `ForUntrustedCode`, two things
change.

**The refusal is a `TypeError`.** A value from a `System.Reflection` namespace - a `MethodInfo`, an `Assembly`,
a `Module` - crossing into script, whether a host member returns it or the host passes it to `Engine.SetValue`
or `JsValue.FromObject`, threw a raw `InvalidOperationException`, which escaped `Evaluate` past the script's own
`try`/`catch` and past a host `catch (JavaScriptException)`. It is now a `TypeError` with the same message,
`Cannot access System.Reflection namespace, check Engine's interop options`, which script can catch and which
reaches the host as a `JavaScriptException` - out of `Engine.SetValue` and `JsValue.FromObject` too.

**The runtime handles are refused the same way.** `RuntimeTypeHandle`, `RuntimeMethodHandle`,
`RuntimeFieldHandle` and `ModuleHandle` live in namespace `System`, so they used to cross as wrapped objects,
though each resolves to the next and back to a `Type`, a `MethodBase` or a `FieldInfo`. A value of one is now
refused like a `MethodInfo`, and a projected `System.Type` (or a type reference to it) hides the members that
hand one out or resolve one, reading as `undefined`: `TypeHandle`, `GetTypeHandle`, `GetTypeFromHandle`, and
the COM lookups `GetTypeFromProgID` and `GetTypeFromCLSID`, and the .NET Framework `ReflectionOnlyGetType`,
with the `get_` getter of each property; the matching `MethodHandle`, `FieldHandle`, `ModuleHandle`,
`GetMethodFromHandle` and `GetFieldFromHandle` on the other reflection types are hidden as well.

**`Type.GetTypeArray` follows `AllowGetType`.** It answers the runtime type of each object it is given, which is
`GetType()` by another name, so while `Interop.AllowGetType` is off (the default) it reads as `undefined` on a
projected `System.Type` and on a type reference to it, as `GetType` does.

**What could break:** a host that caught `InvalidOperationException` for this refusal catches
`JavaScriptException` instead; script that read a handle, or called one of those members, while reflection was
off. Set `Interop.AllowSystemReflection = true` to restore both, and `Interop.AllowGetType = true` to restore
`GetTypeArray`.

### 4.263 `find`, `findIndex`, `findLast`, `findLastIndex`, `toLocaleString` and `toSorted` read every index with `[[Get]]` alone, and `toSorted` reads `length` once ([#4779](https://github.com/sebastienros/jint/issues/4779))

These `Array.prototype` methods read every index from `0` to `length - 1` with a plain `Get`, holes included
([FindViaPredicate](https://tc39.es/ecma262/#sec-findviapredicate),
[`toLocaleString`](https://tc39.es/ecma262/#sec-array.prototype.tolocalestring),
[`toSorted`](https://tc39.es/ecma262/#sec-array.prototype.tosorted) with
[SortIndexedProperties](https://tc39.es/ecma262/#sec-sortindexedproperties) in read-through-holes mode). Called on an
array-like that is not one of Jint's own arrays, they asked `[[HasProperty]]` before each `[[Get]]`, and `toSorted`
read `length` a second time and skipped what `[[HasProperty]]` said was absent. They no longer do:

```js
var log = [];
var a = new Proxy([5, 6], {
  get(t, k, r) { log.push("get " + String(k)); return Reflect.get(t, k, r); },
  has(t, k) { log.push("has " + String(k)); return Reflect.has(t, k); }
});
Array.prototype.find.call(a, () => false);
log.join(", ");
// 4.x / earlier 5.0: get length, has 0, get 0, has 1, get 1
// 5.x:               get length, get 0, get 1
```

`toSorted` on a receiver whose `length` is a getter, or a Proxy's `get` trap, now runs it once. A hole on an array
whose prototype is a Proxy or a host object overriding `Get` reaches that object's `get` trap with the array as the
receiver (it was the prototype before, for `toSorted` and `apply`'s argument list over a dense array).

**What could break:** a host `ObjectInstance` that overrides `HasProperty` and relied on these six methods asking it,
or a Proxy `has` trap that logged or filtered them. `some`, `every`, `forEach`, `map`, `filter`, `indexOf`,
`lastIndexOf`, `reduce` and the rest of the methods whose specification asks `HasProperty` still ask both. There is no
switch back.

### 4.264 An `Intl` constructor reads `locales` before `options`, and `Date.prototype.toLocale*String` leaves `options` to `CreateDateTimeFormat` ([#4778](https://github.com/sebastienros/jint/issues/4778))

`Intl.Collator`, `Intl.NumberFormat`, `Intl.DateTimeFormat`, `Intl.DurationFormat`, `Intl.RelativeTimeFormat`,
`Intl.PluralRules`, `Intl.ListFormat`, `Intl.Segmenter`, `Intl.DisplayNames` and `Intl.Locale` now take their
arguments in the order [ECMA-402](https://tc39.es/ecma402/#sec-resolveoptions) gives, which V8, SpiderMonkey and
JavaScriptCore agree on: `newTarget.prototype`, then `locales`, then `options` (`localeMatcher`, the option for each
of the keys the locale carries, and the constructor's own options in the order of its steps; `Intl.Collator` reads
`usage` first). The constructors read `localeMatcher` and a few more options before `locales`, so a `Proxy` or a
getter saw the reads in another order, and with a throwing `locales` and a throwing `options` the options error won.
The locales error wins now, and so does a throwing `newTarget.prototype` over both. `Intl.Collator` also reads
`sensitivity` after `collation`, `numeric` and `caseFirst`, as the specification does, and `Intl.DisplayNames` reads
`type` once, not twice, and validates `languageDisplay` whatever the type. `Intl.Locale` coerces `options` before it
tests the tag, so `new Intl.Locale("!!", null)` is a `TypeError` and `new Intl.Locale("!!", {})` a `RangeError`.

`Date.prototype.toLocaleString`, `toLocaleDateString` and `toLocaleTimeString` no longer read `options` themselves to
decide the defaults, and hand `locales` and `options` to `CreateDateTimeFormat` with the `required` and `defaults`
the specification names, so each option is read once and after `locales`. Two results follow: `toLocaleDateString`
with a `timeStyle`, and `toLocaleTimeString` with a `dateStyle`, throw a `TypeError` instead of formatting the style,
as they do in Node.

**What could break:** script that observes the order of reads of `locales` and `options` (a logging `Proxy`, a getter
with a side effect), or that passed `timeStyle` to `toLocaleDateString` or `dateStyle` to `toLocaleTimeString`, or a
`languageDisplay` of an invalid value to a `DisplayNames` of another type than `"language"`. There is nothing to
switch back: the old order was a deviation from the specification.

### 4.265 `ArrayBuffer` options through a Proxy, `Object.getOwnPropertyNames`/`getOwnPropertySymbols` on a Proxy and a typed array, the order of a `RegExp`'s and an iterator result's keys, `Proxy.revocable`'s keys, and `BigInt == object` ([#4793](https://github.com/sebastienros/jint/issues/4793), [#4796](https://github.com/sebastienros/jint/issues/4796), [#4799](https://github.com/sebastienros/jint/issues/4799), [#4800](https://github.com/sebastienros/jint/issues/4800), [#4801](https://github.com/sebastienros/jint/issues/4801))

Five groups of results a script can observe now match the specification, and V8, SpiderMonkey and JavaScriptCore:

```js
// 4.x / earlier 5.0                                    // 5.x
new ArrayBuffer(8, new Proxy({ maxByteLength: 64 }, {})).resizable   // false              -> true
var s = Symbol(), p = new Proxy({ a: 1, [s]: 2 }, { ownKeys: t => Reflect.ownKeys(t) });
Object.getOwnPropertyNames(p)                                       // ["a", Symbol()]    -> ["a"]
Object.getOwnPropertySymbols(p)                                     // ["a", Symbol()]    -> [Symbol()]
var re = /a/; re[0] = 1; Reflect.ownKeys(re)                        // ["lastIndex", "0"] -> ["0", "lastIndex"]
Object.keys(Proxy.revocable({}, {}))                                // ["revoke", "proxy"] -> ["proxy", "revoke"]
1n == { [Symbol.toPrimitive](hint) { return 1n; } }                 // hint "number"      -> hint "default"
```

- [`GetArrayBufferMaxByteLengthOption`](https://tc39.es/ecma262/#sec-getarraybuffermaxbytelengthoption) reads
  `maxByteLength` from any Object, so a Proxy, a function or an array passed as the options of `new ArrayBuffer` or
  `new SharedArrayBuffer` is read (through the `get` trap) and makes the buffer resizable or growable. They were treated as
  "not an Object" and ignored.
- [`GetOwnPropertyKeys`](https://tc39.es/ecma262/#sec-getownpropertykeys) keeps only the keys of the requested type, but a
  Proxy with an `ownKeys` trap and a typed array returned both, so `Object.getOwnPropertyNames` listed symbols,
  `Object.getOwnPropertySymbols` listed strings, and `for...in` over either could reach a symbol. A host `ProxyHandler.OwnKeys`
  result is filtered the same way. The trap's result is still validated whole, before it is narrowed.
- [`OrdinaryOwnPropertyKeys`](https://tc39.es/ecma262/#sec-ordinaryownpropertykeys) lists integer indices first, ascending.
  A `RegExp` listed `lastIndex` before them, and so did an iterator result (`next()`'s `{ value, done }`) with `value` and
  `done`. `lastIndex` also no longer appears in `Object.getOwnPropertySymbols(regexp)`.
- [`Proxy.revocable`](https://tc39.es/ecma262/#sec-proxy.revocable) creates `proxy` before `revoke`, which `Object.keys`,
  `for...in`, `Object.entries` and `JSON.stringify` show.
- [`IsLooselyEqual`](https://tc39.es/ecma262/#sec-islooselyequal) converts the object of `bigint == object` with
  [`ToPrimitive`](https://tc39.es/ecma262/#sec-toprimitive) and no preferred type, as it already did for `object == bigint`
  and for a Number. A `Symbol.toPrimitive` method sees `"default"` where it saw `"number"`, and a `Date` is compared as its
  string, so `0n == new Date(0)` is `false`.

**What could break:** script that relied on `getOwnPropertyNames` returning the symbols of a Proxy or a typed array, that read
`proxy`/`revoke` by position, or whose `Symbol.toPrimitive` branched on the hint of a `BigInt` comparison. A host
`ProxyHandler.OwnKeys` needs no change. There is nothing to switch back.

### 4.268 `key in array`, a descriptor's `get` and `set`, `Array.fromAsync`, `Reflect.set`, `SharedArrayBuffer.prototype.grow` and `unshift()` run their steps in the specified order ([#4815](https://github.com/sebastienros/jint/issues/4815), [#4816](https://github.com/sebastienros/jint/issues/4816), [#4817](https://github.com/sebastienros/jint/issues/4817), [#4818](https://github.com/sebastienros/jint/issues/4818), [#4819](https://github.com/sebastienros/jint/issues/4819), [#4820](https://github.com/sebastienros/jint/issues/4820))

Six built-ins did their steps in an order a script can see through a `toString`, a `valueOf`, a getter or a Proxy trap, and
now run them as the specification, and V8, SpiderMonkey and JavaScriptCore, do:

```js
// 4.x / earlier 5.0                                                     // 5.x
var n = 0, key = { toString() { n++; return "foo"; } }; key in [];       // n === 2     -> n === 1
Object.defineProperty({}, "x", new Proxy({ get: 1 }, { has: logKey }))   // ..."get", "set" -> ..."get", then TypeError
Array.fromAsync.call(C, asyncIterable)                                   // C, @@asyncIterator -> @@asyncIterator, C
Reflect.set(1, key, 1)                                                   // key.toString(), TypeError -> TypeError
new SharedArrayBuffer(8).grow(len)                                       // len.valueOf(), TypeError -> TypeError
Array.prototype.unshift.call(new Proxy([1, 2], logAll))                  // get length, has/get/set 1 and 0, set length -> get length, set length
```

- [`lval in rval`](https://tc39.es/ecma262/#sec-relational-operators-runtime-semantics-evaluation) is
  `HasProperty(rval, ? ToPropertyKey(lval))`: an Object key is converted once, before `HasProperty`. An Array, whose own
  `HasProperty` converted the key again, ran `toString`/`Symbol.toPrimitive` twice. A string, number or symbol key is unchanged.
- [`ToPropertyDescriptor`](https://tc39.es/ecma262/#sec-topropertydescriptor) rejects a non-callable `get` or `set` as soon as
  it is read, so a bad `get` no longer lets `has "set"` / `get "set"` run first (visible through a Proxy descriptor, and in every
  caller: `Object.defineProperty`, `defineProperties`, `Object.create`, `Reflect.defineProperty` and a Proxy trap result). The
  accessor/data conflict is rejected after both are read, as before.
- [`Array.fromAsync`](https://tc39.es/ecma262/#sec-array.fromasync) gets the iterator of an async or sync iterable first and
  calls `this` as a constructor only once it has one. A throwing or non-object `@@asyncIterator` / `@@iterator` method no
  longer constructs anything.
- [`Reflect.set`](https://tc39.es/ecma262/#sec-reflect.set) throws `TypeError` for a non-object target before it converts the key,
  as the other `Reflect` methods already did.
- [`SharedArrayBuffer.prototype.grow`](https://tc39.es/ecma262/#sec-sharedarraybuffer.prototype.grow) throws `TypeError` for a
  fixed-length buffer before it converts the new length, as `ArrayBuffer.prototype.resize` does.
- [`Array.prototype.unshift`](https://tc39.es/ecma262/#sec-array.prototype.unshift) with no arguments only reads and sets `length`;
  it used to read and write every element back onto itself, which a Proxy, a setter or a frozen array could see.

**What could break:** script whose `toString`/`valueOf`, descriptor getters, Proxy traps or constructor logged or counted these
calls. A host `ObjectInstance` (other than an `ObjectWrapper`, which still receives the key object so
`model in dictionary` finds a `Dictionary<Model, _>` entry) whose `HasProperty` expected the *unconverted* Object key from
`in` now receives the converted string or symbol. There is nothing to switch back.

### 4.269 A throw no longer reads `stack`, so no proxy trap or `stack` getter runs ([#4813](https://github.com/sebastienros/jint/issues/4813))

A [throw](https://tc39.es/ecma262/#sec-throw-statement-runtime-semantics-evaluation) performs no operation on the
value it throws. Jint asked the value `[[HasProperty]]("stack")` and then `[[Get]]("stack")` to record the call stack a
host reads, at every function, generator, `eval` and `await` boundary the throw left. A proxy's `has` and `get` traps,
a `stack` getter and a replaced `Error.prototype.stack` accessor therefore ran on an ordinary `throw`, once per
boundary, and one that threw replaced the value being thrown:

```js
var log = [];
var p = new Proxy({}, { has(t, k) { log.push("has " + String(k)); return Reflect.has(t, k); } });
function thrower(x) { throw x; }
try { thrower(p); } catch (e) { e === p; log; }

// 4.x / earlier 5.0: ["has stack"], and one more entry for each function the throw leaves
// 5.x:               [], as in V8, SpiderMonkey and JavaScriptCore
```

`stack` is now read from descriptors alone. `JavaScriptException.JavaScriptStackTrace` is unchanged for an ordinary
error, which reports its own stack from where it was constructed; for a thrown primitive; for a `DOMException`; for a
`stack` string in a data property, own or inherited, including the one the `stack` setter leaves on an error; and for
any other object, which reports the stack from where it was thrown.

**What could break:** `JavaScriptStackTrace` no longer comes from a getter or a proxy.

| Thrown | `JavaScriptStackTrace` before | `JavaScriptStackTrace` after |
| --- | --- | --- |
| an error whose `stack` is a getter: its own, a subclass's `get stack()`, or a replaced `Error.prototype.stack` | the getter's result | the error's own stack, from where it was constructed |
| an error with a proxy on its prototype chain | what the traps returned | the error's own stack, from where it was constructed |
| a proxy, or an object with a `stack` getter or a proxy on its prototype chain | what the traps or the getter returned | the stack from where it was thrown |

A host that wants a script's own rendering reads `stack` from `JavaScriptException.Error` itself, on the engine's
thread. There is nothing to switch back.

### 4.270 An array pattern asks the value it destructures for `Symbol.iterator` first, and never for `length` before it ([#4814](https://github.com/sebastienros/jint/issues/4814))

An array pattern — in `var`/`let`/`const`, an assignment, a `for`-`of` head or a `catch` parameter — starts with
[GetIterator](https://tc39.es/ecma262/#sec-getiterator), whose first step reads `Symbol.iterator`; `length` is read
only by the array iterator's `next`, once per step, and not at all by an iterator of the object's own. Handed anything
but an array, an arguments object, a typed array, an `ArrayLikeObject` or a CLR collection, Jint read `length` first, to
decide whether it could read the elements by index. It no longer does:

```js
var log = [];
var p = new Proxy([1, 2], {
  get(t, k, r) { log.push("get " + String(k)); return Reflect.get(t, k, r); },
  getOwnPropertyDescriptor(t, k) { log.push("getOwnPropertyDescriptor " + String(k)); return Reflect.getOwnPropertyDescriptor(t, k); }
});
var [a] = p;
log.join(", ");
// 4.x / earlier 5.0: getOwnPropertyDescriptor length, get Symbol(Symbol.iterator), get length, get 0
// 5.x:               get Symbol(Symbol.iterator), get length, get 0

var [b] = { get length() { throw new Error("read"); }, *[Symbol.iterator]() { yield 1; } };
// 4.x / earlier 5.0: Error: read
// 5.x:               b === 1
```

A `length` getter on such an object, own or inherited, no longer runs, and a host `ObjectInstance` that overrides
`GetOwnProperty` or `Get` is asked for `Symbol.iterator` and then only for what its iterator reads.

**What could break:** a host object or a Proxy trap that counted, logged or did work on the `length` read an array
pattern made before asking for the iterator. Arrays, arguments objects, typed arrays, `ArrayLikeObject` and CLR
collections never made that read, and spread, `for`-`of`, `Array.from` and parameter patterns never did either. There
is nothing to switch back.

### 4.271 `Temporal.Now` answers in the zone the engine was given, not the machine's ([#4857](https://github.com/sebastienros/jint/issues/4857))

[SystemTimeZoneIdentifier](https://tc39.es/ecma262/#sec-systemtimezoneidentifier) is the host's zone, and `Date` has
always read it from `Options.TimeZone` (or `Options.TimeSystem.DefaultTimeZone`). `Temporal.Now` asked the time zone
provider instead, and `DefaultTimeZoneProvider.GetDefaultTimeZone` answers from `TimeZoneInfo.Local`, so the two
disagreed whenever a host set a zone:

```c#
var engine = new Engine(options => options.TimeZone = TimeZoneInfo.Utc);   // on a machine in Helsinki
engine.Evaluate("new Date().toString()");                     // ... GMT+0000 (Coordinated Universal Time)
engine.Evaluate("Temporal.Now.zonedDateTimeISO().toString()");
// 4.x / earlier 5.0: 2026-12-10T08:55:54.726+02:00[EET]
// 5.x:               2026-12-10T06:55:54.726+00:00[UTC]
```

`timeZoneId()` and every `*ISO()` form called without a zone now use the engine's zone, named the way the time zone
provider spells it (`Asia/Tokyo`, `UTC`), as the IANA name of a Windows Id (`Tokyo Standard Time` → `Asia/Tokyo`), or
by its standard offset when it has neither (a `TimeZoneInfo.CreateCustomTimeZone` zone → `+05:30`). On .NET 8 and later
on Windows, a machine zone outside `DefaultTimeZoneProvider`'s own table is now named by its IANA name rather than its
Windows Id, which no `Temporal` constructor accepted.

**What could break:** an engine given a zone no longer answers `Temporal.Now` in the machine's zone, and an
`ITimeZoneProvider.GetDefaultTimeZone` override is consulted only for an engine left on the default
`Options.TimeZone`. A script that wants the machine's zone back names it, `Temporal.Now.zonedDateTimeISO("Europe/Helsinki")`;
a host that wants its provider's default back leaves `Options.TimeZone` alone.

### 4.272 Two time zones are equal when they share a primary identifier, and a Link resolves only within its country

[TimeZoneEquals](https://tc39.es/proposal-temporal/#sec-temporal-timezoneequals) compares primary identifiers, and
[ECMA-402](https://tc39.es/ecma402/#sec-use-of-iana-time-zone-database) makes every Zone and every `zone.tab` name
primary, resolves every other Link to a zone of its own country, and every alias of UTC to `"UTC"`.
`DefaultTimeZoneProvider.GetPrimaryTimeZoneIdentifier` instead asked .NET for the Windows zone of a name and back on
.NET 8 and later, which answers one city per Windows zone, and resolved nothing on .NET Framework:

```js
const instant = Temporal.Instant.from("2024-01-15T12:00:00Z");
instant.toZonedDateTimeISO("Europe/Helsinki").equals(instant.toZonedDateTimeISO("Europe/Kyiv"));
// 4.x / earlier 5.0 on .NET 8+: true      5.x: false
instant.toZonedDateTimeISO("Europe/Amsterdam").equals(instant.toZonedDateTimeISO("Europe/Berlin"));
// 4.x / earlier 5.0 on .NET 8+: true      5.x: false
instant.toZonedDateTimeISO("Asia/Calcutta").equals(instant.toZonedDateTimeISO("Asia/Kolkata"));
// 4.x / earlier 5.0 on .NET Framework: false      5.x: true
```

The answer comes from a table built from CLDR's `timezone.xml` and checked against tzdata, not from the machine, so it
is the same on every target and operating system. `Temporal.Now.timeZoneId()` for a zone the host gave the engine
(§4.271) is that primary identifier as well: a host zone named `Asia/Calcutta` reports `Asia/Kolkata`.

**What could break:** code that relied on `ZonedDateTime.prototype.equals` treating two zones of one Windows zone as
one, or on `GetPrimaryTimeZoneIdentifier` answering the Windows zone's city. A host that wants the old answer derives
from `DefaultTimeZoneProvider` and overrides `GetPrimaryTimeZoneIdentifier`.

### 4.273 On Windows, a Windows zone is named by its city: `FLE Standard Time` is `Europe/Helsinki`, not `EET`

`DefaultTimeZoneProvider` names a Windows zone through its own table, and took the first name the table listed for it.
For `FLE Standard Time` - the zone of Finland, the Baltic states and Ukraine - that was `EET`, which tzdata 2024b made a
Link to `Europe/Athens`; for `W. Europe Standard Time` it was `Antarctica/Troll`, a zone the table maps there only for
want of a closer one, and whose own rules are UTC+0/+2. It now prefers a city and never names a zone by such an
approximation, both for the machine's zone (`GetDefaultTimeZone`, so `Temporal.Now.timeZoneId()` on an engine given no
zone) and for a zone a host gives the engine by its Windows Id:

| Windows zone | Before | After |
| --- | --- | --- |
| `FLE Standard Time` | `EET` | `Europe/Helsinki` |
| `W. Europe Standard Time` | `Antarctica/Troll` | `Europe/Berlin` |
| `Qyzylorda Standard Time` | `Antarctica/Vostok` | CLDR's name, `Asia/Qyzylorda` |
| `Central Asia Standard Time` | `Asia/Urumqi` | CLDR's name, `Asia/Bishkek` (`Asia/Almaty` where .NET's own CLDR data is older) |

`GetAvailableTimeZones` names the system's zones the same way, so a Windows zone outside the table is listed by its CLDR
name rather than its Windows Id.

**What could break:** a script or host that compared `Temporal.Now.timeZoneId()` with one of the old names. There is
nothing to switch back; a host that wants another name for the machine's zone overrides `GetDefaultTimeZone` with a
primary identifier.

### 4.274 An `Intl.DateTimeFormat` given no `timeZone` formats in, and reports, the engine's zone

[CreateDateTimeFormat](https://tc39.es/ecma402/#sec-createdatetimeformat) gives a formatter without a `timeZone`
option the host's zone, which for an engine is `Options.TimeZone` (or `Options.TimeSystem.DefaultTimeZone`), the zone
`Date` and `Temporal.Now` answer in (§4.271). `format`, `formatToParts`, `formatRange` and `formatRangeToParts` turned
a `Date` or a time value into the machine's local time instead, read the machine's clock for `format()` with no
argument, and `resolvedOptions().timeZone` reported the machine's zone - on .NET Framework as its Windows Id:

```c#
var engine = new Engine(options => options.TimeZone = TimeZoneInfo.Utc);   // on a machine in Helsinki
engine.Evaluate("new Intl.DateTimeFormat('en-US', { hour: 'numeric', minute: 'numeric', hourCycle: 'h23' }).format(0)");
// 4.x / earlier 5.0: "02:00"      5.x: "00:00", as new Date(0).toLocaleTimeString() already said
engine.Evaluate("new Intl.DateTimeFormat().resolvedOptions().timeZone");
// 4.x / earlier 5.0: "Europe/Kiev" (net472: "FLE Standard Time")      5.x: "UTC"
```

The zone is reported as `Temporal.Now.timeZoneId()` names it, so the two agree, except when a host overrides
`ITimeZoneProvider.GetDefaultTimeZone`, which only `Temporal.Now` reads. A formatter given a `timeZone` is unchanged.

Both now answer a primary identifier for the machine's zone too, as [SystemTimeZoneIdentifier](https://tc39.es/ecma262/#sec-systemtimezoneidentifier)
requires: `Temporal.Now.timeZoneId()` on an engine given no zone is `UTC` rather than `Etc/UTC` on a Linux machine set
to UTC, and a Link name a host's `GetDefaultTimeZone` returns is resolved the way §4.272 resolves any other.

**What could break:** an engine given a zone no longer formats `Intl.DateTimeFormat` output in the machine's zone, and
code that compared `Temporal.Now.timeZoneId()` with `Etc/UTC` or another Link name sees its primary identifier. A
script that wants the machine's zone back names it in the `timeZone` option.

### 4.275 `Intl.DateTimeFormat` converts a named `timeZone` through the engine's time zone provider

An `Intl.DateTimeFormat` given a named `timeZone` looked the zone up with `TimeZoneInfo` itself, and a lookup that failed
- on .NET Framework, which knows no IANA names, nearly every one - left the time unconverted: the formatter showed the
UTC wall clock under the zone's name. It now takes the zone's offset from `Options.Temporal.TimeZoneProvider`, the
resolution `Temporal` uses, which maps IANA names to Windows zones on .NET Framework and is the host's own provider
when one is installed:

```js
new Intl.DateTimeFormat("en-US", { timeZone: "Asia/Tokyo", hour: "numeric", minute: "numeric", hourCycle: "h23" }).format(0);
// 4.x / earlier 5.0 on .NET Framework: "00:00"      5.x: "09:00", as on every other target
```

A zone that provider cannot resolve is refused at construction with a `RangeError`, as `Temporal` refuses it, rather
than accepted and formatted in UTC.

On .NET Framework, and on Windows under later versions running without ICU, `DefaultTimeZoneProvider` knew the Windows
zone of some eighty IANA names, and `Temporal` refused every other: `Europe/Riga`, `Pacific/Apia`, `Etc/GMT+5`. It now has
CLDR's mapping, so every IANA name is a time zone there too. It also had `America/Ciudad_Juarez` in Arizona's zone, which
keeps no summer time, on any .NET whose own data predates the zone (2022); it now has the clocks of El Paso.

**What could break:** `Intl.DateTimeFormat` (and `Date.prototype.toLocaleString`) with a `timeZone` writes that zone's
time on .NET Framework, where it wrote the UTC wall clock. An old date can still be off there: a Windows zone has one
history for all the IANA zones in it, so `America/Chihuahua`, which moved from UTC-7 to UTC-6 in 2022, is UTC-6 in 2020
too. A host that needs the tz database's own history installs a provider that has it (`Options.Temporal.TimeZoneProvider`,
for example over NodaTime). A host provider's offsets and refusals now apply to `Intl.DateTimeFormat` too.

### 4.276 `Intl.supportedValuesOf('timeZone')` lists every available primary identifier

[AvailablePrimaryTimeZoneIdentifiers](https://tc39.es/ecma402/#sec-availableprimarytimezoneidentifiers) is every
primary identifier the implementation supports, and a `zone.tab` name is primary even where tzdata's default build
links it to another country's zone (§4.272). `DefaultCldrProvider.GetSupportedTimeZones` answered a hand-kept list of
tzdata's 337 Zones instead, so `Europe/Amsterdam`, `Atlantic/Reykjavik`, `Europe/Bratislava`, `Arctic/Longyearbyen`,
`Antarctica/Vostok`, the four POSIX Zones and some hundred more were missing. It now answers the 449 primaries of
its table (tzdata 2026e), and `Intl.supportedValuesOf` keeps those the engine's time zone provider resolves and
names by themselves, so every zone it lists is one `Intl.DateTimeFormat` and `Temporal` accept, and no two of them
are equal:

```js
Intl.supportedValuesOf("timeZone").includes("Europe/Amsterdam");
// 4.x / earlier 5.0: false      5.x: true
```

**What could break:** the list is longer. A host's time zone provider decides for its zones: one that follows tzdata's
merges, as NodaTime's does, names `Africa/Accra` by `Africa/Abidjan`, and the list then holds only the latter. A host
that relied on the old list installs a CLDR provider of its own.

### 4.277 `Intl.DateTimeFormat` names a zone's standard or summer time by the instant it formats

A `timeZoneName` chose between a zone's standard and daylight name by asking .NET about the local time it was writing as
if it were a UTC time, so for hours on either side of a change of clocks the name was the other one. A host's time zone
provider (§4.275), whose offset the time is written in, was not asked at all:

```js
new Intl.DateTimeFormat("en-US", { timeZone: "Europe/Helsinki", hour: "numeric", minute: "numeric", hourCycle: "h23", timeZoneName: "long" })
  .format(Date.UTC(2024, 2, 31, 0, 30));
// 4.x / earlier 5.0: "02:30 Eastern European Summer Time"      5.x: "02:30 Eastern European Standard Time"
```

The name is now chosen by the instant formatted, as [ToLocalTime](https://tc39.es/ecma402/#sec-tolocaltime)'s
`[[InDST]]` is, for a `timeZone` and for the engine's own zone (§4.274) alike, the hour a change of clocks repeats
included. Where the provider's offset at that instant is the one the zone's .NET rules give - always with the default
provider, and with a provider derived from it that changes no offset - those rules decide. Otherwise the provider's own
offsets and transitions do: an instant is summer time when its offset exceeds the offsets on both sides of the
transitions around it and those are under a year apart.

**What could break:** output recorded with the old name for an instant near a change of clocks. With a host's provider
that writes other offsets than the machine's, the name follows the provider's, and a summer time lasting a year or more
is named as standard time.

### 4.278 The default time zone provider finds a zone's transitions from its offsets

`DefaultTimeZoneProvider.GetNextTransition` and `GetPreviousTransition` read a .NET adjustment rule's transition time - a
wall-clock time in the offset before it - as a UTC time, took the first daylight saving time start or end a rule listed
without checking that the offset changed there, and looked no further back than the year before. So on an engine without
a host provider, `ZonedDateTime.prototype.getTimeZoneTransition` was hours off or named a day nothing changed on, and
`startOfDay()` of a day whose midnight a change skips (Chile's in September) fell on the day before:

```js
Temporal.ZonedDateTime.from("2024-07-01T00:00[America/New_York]").getTimeZoneTransition("next").toInstant().toString();
// 4.x / earlier 5.0: "2024-11-03T02:00:00Z"      5.x: "2024-11-03T06:00:00Z"
```

Each day a rule says the offset may change on is now searched for the instant it does, so a transition is the zone's own
on every target, a change of base offset with no daylight saving time (Volgograd's in 2018 and 2020) included. Nothing
before a zone's first rule is known, as before; a host provider is unaffected.

**What could break:** code that relied on the old instants from `getTimeZoneTransition` or `startOfDay()`.

### 4.279 A zone's own CLDR names come before its metazone's, and a name CLDR lacks is written as an offset

CLDR names some zones themselves: Europe/London's summer is British Summer Time and Europe/Dublin's Irish Standard
Time, though their metazone, GMT, has no daylight names. `Intl.DateTimeFormat` knew only metazone names, and had filled
GMT's daylight ones in with its standard ones, so London and Dublin were Greenwich Mean Time all year; where CLDR has no
name for a zone in the form asked for, it wrote the system's instead (Indian/Cocos's short name was `Cocos`):

```js
new Intl.DateTimeFormat("en-US", { timeZone: "Europe/London", hour: "numeric", minute: "numeric", hourCycle: "h23", timeZoneName: "long" })
  .format(Date.UTC(2024, 6, 15, 12));
// 4.x / earlier 5.0: "13:00 Greenwich Mean Time"      5.x: "13:00 British Summer Time"
```

A zone's own names are now looked up before its metazone's, and a zone CLDR names but not in the form asked for is
written in CLDR's GMT format, as ICU writes it: London's short summer name is `GMT+1`, Indian/Cocos's `GMT+6:30`. A
system whose data gives Dublin a negative daylight saving time - tzdata's own does - still has Irish Standard Time in
summer.

**What could break:** output recorded with the old names: Greenwich Mean Time for London and Dublin in summer, `GMT`
as London's short summer name, or a short name that was the last part of the zone's identifier.

### 4.280 `timeZoneName: "longOffset"` and `"shortOffset"` write the zone's offset

An `Intl.DateTimeFormat` wrote a `longOffset` or `shortOffset` time zone name as the offset of the machine's zone,
whatever zone it formatted in, and `shortOffset` in the long form:

```js
new Intl.DateTimeFormat("en-US", { timeZone: "America/New_York", hour: "numeric", timeZoneName: "longOffset" })
  .format(Date.UTC(2024, 6, 15, 12));
// 4.x / earlier 5.0 on a machine in Helsinki: "8 AM GMT+03:00"      5.x: "8 AM GMT-04:00"
```

Both are now the offset of the formatter's zone - or the engine's, given no `timeZone` - at the instant formatted, in
CLDR's GMT format as ICU 78 writes it: `GMT-04:00` long and `GMT-4` short, `GMT+05:30` and `GMT+5:30` for a half hour,
`GMT+00:00` and `GMT+0` for UTC.

**What could break:** output that recorded the machine's offset, or `shortOffset` in its long form.

### 4.281 Time zone names are CLDR 48's, in the formatter's locale, looked up as ICU looks them up

`Intl.DateTimeFormat`'s time zone names came from a hand-kept table of English names, whatever the formatter's locale: a
metazone for each zone, stale for some (America/Chihuahua was Mountain Time, the Kazakhstan zones still split), missing
for 78 (America/Panama, Europe/Istanbul, most of the Pacific), whose names were then the system's, and short names CLDR
gives only North American metazones. An offset was written in English's GMT format in every locale:

```js
new Intl.DateTimeFormat("de-DE", { timeZone: "Europe/Berlin", timeZoneName: "long" }).format(Date.UTC(2024, 0, 15));
// 4.x / earlier 5.0: "15.1.2024, Central European Standard Time"      5.x: "15.1.2024, Mitteleuropäische Normalzeit"
new Intl.DateTimeFormat("en-US", { timeZone: "Europe/Paris", timeZoneName: "short" }).format(Date.UTC(2024, 0, 15));
// 4.x / earlier 5.0: "1/15/2024, CET"                                  5.x: "1/15/2024, GMT+1"
```

The names are now every locale's, from CLDR 48.2, which `tools/cldr-dates` generates into `TimeZoneNames.bin`, and they
are the ones Node (ICU 78) writes, but for a generic name's last resort outside English:

- A zone is named by the metazone it was in at the instant formatted: America/Chihuahua before 30 October 2022 is
  Mexican Pacific Time.
- A metazone's names are the locale's, inherited from its CLDR parents: German writes `MEZ`, British English `CET`, and
  American English the offset (`GMT+1`), CLDR giving it abbreviations for North America only.
- An offset is written in the locale's GMT format, in its numbering system's digits: `UTC+1` in French, `UTC+5.30` in
  Finnish, `GMT+01:00` long in English.
- A `longGeneric` or `shortGeneric` name of a zone with no daylight saving time around the instant is its standard
  name (America/Phoenix is Mountain Standard Time), else its metazone's generic name, else, in English, the zone's
  country or, in a country of several zones, its city (`France Time`, `Chihuahua Time`). Another locale writes the
  offset there (`UTC+1` in French), where ICU writes the location (`heure : France`): every locale's countries and
  cities would more than double the data Jint carries for a last resort of the generic styles.
- `Etc/GMT` and `GMT`, which ECMA-402 makes UTC, are named as UTC; a `+00:00` offset as GMT (Greenwich Mean Time).
- An engine zone known by its Windows identifier is named as CLDR's zone for it, but by no country or city: a Windows
  zone spans several.

**What could break:** output recorded with the old names: English names in another locale, an offset in English's GMT
format where the locale's differs, abbreviations CLDR does not give English (`CET`, `CEST`, `JST`, `EAT`, `BRT`), the
system's names for the zones the table lacked (W. Central Africa Standard Time for Africa/Algiers), the stale metazones, a
metazone's generic name for a zone without daylight saving time, or Coordinated Universal Time as UTC's generic name (now
`GMT+00:00`).

### 4.282 A locale's own numbering system is its formatters' default

The shipped `DefaultCldrProvider` answered no default numbering system for any locale, so every formatter wrote Latin
digits unless a `-u-nu-` extension or the `numberingSystem` option asked otherwise. It now answers CLDR's
`defaultNumberingSystem`, the default ICU reads, for every locale `tools/cldr-dates` carries:

```js
new Intl.NumberFormat("ar-EG").format(12);                         // 4.x / earlier 5.0: "12"        5.x: "١٢"
new Intl.NumberFormat("ar-EG").resolvedOptions().numberingSystem;  // 4.x / earlier 5.0: "latn"      5.x: "arab"
new Intl.DateTimeFormat("bn-BD", { timeZone: "UTC" }).format(0);   // 4.x / earlier 5.0: "1/1/1970"  5.x: "১/১/১৯৭০"
```

84 of the 766 locales have another default: Arabic-Indic digits in most Middle Eastern Arabic locales (not `ar` itself,
nor the Maghreb's), Extended Arabic-Indic in Persian, Pashto and India's Urdu, Bengali, Devanagari in Marathi and
Nepali, Burmese, Tibetan in Dzongkha, and others. `Intl.NumberFormat`, `Intl.DateTimeFormat`, `Intl.RelativeTimeFormat`
and `Intl.DurationFormat` report and write it alike.

**What could break:** output recorded, or parsed, with Latin digits in those locales. Ask for `-u-nu-latn` or
`numberingSystem: "latn"` to keep them, or override `GetDefaultNumberingSystem` in a provider derived from
`DefaultCldrProvider`, which now answers where it answered null.

### 4.283 `EventSource` sends the configured `Referer`, as `fetch` and `XMLHttpRequest` do ([#4893](https://github.com/sebastienros/jint/pull/4893))

An `EventSource` connection carried no `Referer` whatever `Options.WebApi.Fetch.Referrer` said, while `fetch` and
`XMLHttpRequest` sent it under `Options.WebApi.Fetch.ReferrerPolicy`. [HTML's `EventSource`
request](https://html.spec.whatwg.org/multipage/server-sent-events.html#dom-eventsource) keeps the default referrer,
`"client"`, so every connection and every reconnect now sends the same value the other two lanes do:

```csharp
options.WebApi.Fetch.Referrer = new Uri("https://example.org/pages/one.html");
// new EventSource('https://example.org/stream')    ->  Referer: https://example.org/pages/one.html
// new EventSource('https://other.example/stream')  ->  Referer: https://example.org/
```

**An engine that sets no `Referrer` is unchanged.** There is no setting that drops it from event streams alone:
`ReferrerPolicy = ReferrerPolicy.NoReferrer` drops it from all three lanes. A `Jint.Browser` page's streams carry the
page's own URL, as its fetches do.

### 4.284 `Intl.PluralRules` selects by CLDR's plural rules for every locale

`Intl.PluralRules` knew a hand-written rule for about twenty languages, English's ordinals only, and the rest of the
world as English; it read the number without its digit options, and a range as its end:

```js
new Intl.PluralRules("cs").select(2);                                 // 4.x / earlier 5.0: "other"  5.x: "few"
new Intl.PluralRules("fr", { type: "ordinal" }).select(1);           // 4.x / earlier 5.0: "other"  5.x: "one"
new Intl.PluralRules("en", { minimumFractionDigits: 2 }).select(1);  // 4.x / earlier 5.0: "one"    5.x: "other"
new Intl.PluralRules("ru").selectRange(2, 5);                        // 4.x / earlier 5.0: "other"  5.x: "many"
```

It now selects by CLDR 48's cardinal and ordinal rules for every locale, which `tools/cldr-dates` compiles to code from
cldr-core, reads the operands from the number as its digit options round it, resolves a range by CLDR's plural ranges,
and lists `pluralCategories` in CLDR's order - each as Node (ICU 78) answers. `Intl.RelativeTimeFormat` chooses its
pattern by the same rules.

**What could break:** a category recorded under the old rules: most locales outside Western Europe, every ordinal but
English's, a number with fraction digits the options write, and every range.

### 4.285 A number's separators and signs are CLDR's, for its numbering system

`Intl.NumberFormat` took its decimal and group separators and its percent, plus and minus signs from .NET's
`NumberFormatInfo`, which has one set per culture whatever the numbering system, and a different one on .NET Framework
than on modern .NET. It now writes CLDR's symbols for the formatter's locale and numbering system, as ICU does, on every
runtime:

```js
new Intl.NumberFormat("ar").format(1234.5);               // 4.x / earlier 5.0: "1٬234٫5"      5.x: "1,234.5"
new Intl.NumberFormat("fa-IR-u-nu-latn").format(1234.5);  // 4.x / earlier 5.0: "1٬234٫5"      5.x: "1,234.5"
new Intl.NumberFormat("en-u-nu-arab").format(1234.5);     // 4.x / earlier 5.0: "١,٢٣٤٫٥"      5.x: "١٬٢٣٤٫٥"
new Intl.NumberFormat("de-CH").format(1234567.5);         // 4.x / earlier 5.0: "1’234’567.5"  5.x: "1'234'567.5"
new Intl.DurationFormat("de", { style: "digital" })
    .format({ hours: 1, minutes: 2, seconds: 3, milliseconds: 456 });  // 4.x / earlier 5.0: "1:02:03.456"  5.x: "1:02:03,456"
```

The values on the left are modern .NET's; .NET Framework's differed from them in other locales. The same symbols reach
`Number.prototype.toLocaleString`, `BigInt.prototype.toLocaleString`, `Intl.RelativeTimeFormat`'s number and
`Intl.DurationFormat`'s decimal separator, group separator and minus sign. A currency amount takes CLDR's monetary
separators where a locale has its own (`fr-CH` writes francs with `.`, `de-AT` groups euros with `.`). `NaN` and
`Infinity` have CLDR's text for the locale: `በቁጥር ሊገለጽ የማይችል` for `NaN` in Amharic, where .NET has `NaN`.

`formatToParts` reports a sign's bidi controls the way ICU does, as `literal` parts around it: `ar-EG`'s `-1` was a
`minusSign` of U+061C ARABIC LETTER MARK and `-`, and is now a `literal` U+061C followed by a `minusSign` of `-`. The
concatenation, `format`'s result, is unchanged by that split.

**What could break:** output recorded, compared or parsed with .NET's separators, above all in Arabic, Persian, Urdu,
Hebrew and Swiss locales, and code that read a `minusSign`, `plusSign` or `percentSign` part expecting its bidi mark.
No option restores .NET's symbols.

### 4.286 `Intl.RelativeTimeFormat` writes CLDR's patterns in every locale

`Intl.RelativeTimeFormat` had patterns for German, English, Spanish and Polish and wrote every other locale in English,
knew `numeric: "auto"`'s phrases in English only, and wrote a phrase for any value that rounded to one:

```js
new Intl.RelativeTimeFormat("ar").format(3, "day");                           // 4.x / earlier 5.0: "in 3 days"    5.x: "خلال 3 أيام"
new Intl.RelativeTimeFormat("pt", { style: "short" }).format(5, "month");       // 4.x / earlier 5.0: "in 5 mo."     5.x: "em 5 meses"
new Intl.RelativeTimeFormat("en-GB", { style: "short" }).format(-2, "year");   // 4.x / earlier 5.0: "2 yr. ago"    5.x: "2 yr ago"
new Intl.RelativeTimeFormat("de", { numeric: "auto" }).format(-2, "day");      // 4.x / earlier 5.0: "vor 2 Tagen"  5.x: "vorgestern"
new Intl.RelativeTimeFormat("en", { numeric: "auto" }).format(0.6, "day");     // 4.x / earlier 5.0: "tomorrow"     5.x: "in 0.6 days"
```

It now writes CLDR 48's patterns for every locale, each unit in each style with a pattern per plural category, which
`tools/cldr-dates` embeds as `RelativeTimePatterns.bin` (80 KB), and the phrases CLDR has for -2 to 2 in each locale
("anteayer", "后天"). A phrase is written only for an integer, as
[PartitionRelativeTimePattern](https://tc39.es/ecma402/#sec-PartitionRelativeTimePattern) looks it up by the value's
string. Where Jint resolves the same locale as Node (ICU 78), every unit, style and plural category writes what Node
writes. `DefaultCldrProvider.GetRelativeTimePatterns` and `GetRelativeTimeSpecialPhrase` answer from the same data.

**What could break:** relative times recorded in English for a non-English locale, an English variant that inherits
from `en-001`, and a fractional value formatted with `numeric: "auto"`.

### 4.287 `Intl` negotiates a locale against the CLDR locales its data serves, not .NET's cultures

Every `Intl` constructor and `supportedLocalesOf` matched a tag against `CultureInfo.GetCultures`, so a locale Jint has
CLDR data for but the host's .NET has no culture of truncated or fell to the default locale, and the answer depended on
the platform's ICU or NLS:

```js
new Intl.RelativeTimeFormat("yue").resolvedOptions().locale;   // 4.x / earlier 5.0: the default locale  5.x: "yue"
new Intl.DateTimeFormat("en-CZ").resolvedOptions().locale;     // 4.x / earlier 5.0: "en"                5.x: "en-CZ"
new Intl.DateTimeFormat("sr-RS").resolvedOptions().locale;     // 4.x / earlier 5.0: "sr"                5.x: "sr-RS"
new Intl.PluralRules("en-US").resolvedOptions().locale;        // 4.x / earlier 5.0: "en-US"             5.x: "en"
```

A service whose data is CLDR's now negotiates against the locales that data serves, the same on every platform:
the locales cldr-json carries, CLDR's 355 default-content locales (`en-US`, `zh-Hant-TW`), and each language-script-region locale's
form without its script (`zh-TW`, `pa-PK`), as V8 builds its locales from ICU's. `Intl.PluralRules` negotiates against
the locales CLDR gives plural rules, so a region resolves to its language (`af-NA` to `af`). `Intl.Collator` still
negotiates against .NET's cultures, because it compares with .NET's `CompareInfo`. Of 1,144 tags (those locales and a
few aliases), Node's (ICU 78) `Intl.DateTimeFormat` supports 959; Jint resolved 851 of them as Node does and now
resolves 924. The rest are locales ICU does not build, which Node truncates (`az-Arab` to `az`) and Jint writes with
their CLDR data, and `no`, which Jint still canonicalizes to `nb`. Jint also serves locales Node resolves to its default
locale (`aa`, `bal`), with their CLDR data, most of which is the root's.

**What could break:** a `resolvedOptions().locale` or `supportedLocalesOf` result recorded on one platform, a tag that
fell to the default locale and now writes its own locale's data, `Intl.PluralRules`' resolved locale, and a .NET-only
culture name (`en-029`), which now truncates to the CLDR locale that serves it (`en`).

### 4.288 `Intl.ListFormat` writes CLDR's list patterns in every locale

`Intl.ListFormat` had patterns for German, English, Spanish and Polish and wrote every other locale in English. It kept
only the text between a pattern's `{0}` and `{1}`, joined every element but the last two with the middle pattern, and
wrote Spanish "y" and "o" before any word:

```js
new Intl.ListFormat("fr").format(["a", "b", "c"]);                          // 4.x / earlier 5.0: "a, b, and c"  5.x: "a, b et c"
new Intl.ListFormat("ja").format(["a", "b", "c"]);                          // 4.x / earlier 5.0: "a, b, and c"  5.x: "a、b、c"
new Intl.ListFormat("en-GB", { style: "short" }).format(["a", "b", "c"]);   // 4.x / earlier 5.0: "a, b, & c"    5.x: "a, b and c"
new Intl.ListFormat("mi", { type: "disjunction" }).format(["a", "b", "c"]); // 4.x / earlier 5.0: "a, b, or c"   5.x: "a, b, c rānei"
new Intl.ListFormat("es").format(["agua", "hielo", "iglesia"]);              // 4.x / earlier 5.0: "agua, hielo y iglesia"  5.x: "agua, hielo e iglesia"
new Intl.ListFormat("es", { type: "disjunction" }).format(["siete", "ocho"]); // 4.x / earlier 5.0: "siete o ocho"  5.x: "siete u ocho"
new Intl.ListFormat("he").format(["א", "abc"]);                             // 4.x / earlier 5.0: "א and abc"    5.x: "א ו-abc"
```

It now writes CLDR 48's start, middle, end and two-element patterns for every locale, each type in each style, which
`tools/cldr-dates` embeds as `ListPatterns.bin` (10 KB), and composes them as
[CreatePartsFromList](https://tc39.es/ecma402/#sec-createpartsfromlist) does, text outside the placeholders included.
Before the last element it writes Spanish "e" for "y" and "u" for "o", and Hebrew "ו-" for "ו", where ICU does. Where Jint
resolves the same locale as Node (ICU 78), `format` writes what Node writes for every type and style, and
`formatToParts` does too, except that an empty element is still a part of its own, as the specification says, where
Node leaves it out. `DefaultCldrProvider.GetListPatterns` answers from the same data, the root's patterns for a tag CLDR
does not serve where it answered English's. A provider whose `GetListPatterns` answers `null` now gets CLDR's patterns
for the locale, where the formatter fell back to English separators, or commas outside English.

**What could break:** lists recorded in English for a non-English locale, an English variant that inherits from
`en-001` ("and" for "&"), Spanish lists before a word starting with "i", "hi", "o", "ho" or "8", and a provider's pattern
with text before `{0}` or after `{1}`, which is now written.

### 4.289 A tag's aliases are CLDR 48's, applied as UTS #35 applies them

Canonicalization replaced a tag's deprecated subtags from tables older than CLDR 48, and part of them by hand-written
fallbacks: it mapped `no` to `nb`, which CLDR no longer does, missed CLDR's newer aliases, and knew a territory that split
into several only by a few scripts:

```js
Intl.getCanonicalLocales("no");                // 4.x / earlier 5.0: ["nb"]                 5.x: ["no"]
Intl.getCanonicalLocales("gom");               // 4.x / earlier 5.0: ["gom"]                5.x: ["kok"]
Intl.getCanonicalLocales("uz-SU");             // 4.x / earlier 5.0: ["uz-RU"]              5.x: ["uz-UZ"]
Intl.getCanonicalLocales("en-172");            // 4.x / earlier 5.0: ["en-172"]             5.x: ["en-RU"]
Intl.getCanonicalLocales("de-arevela");        // 4.x / earlier 5.0: ["hy"]                 5.x: ["de"]
Intl.getCanonicalLocales("sgn-BR-u-nu-latn");  // 4.x / earlier 5.0: ["sgn-BR-u-nu-latn"]    5.x: ["bzs-u-nu-latn"]
```

The aliases are now `tools/cldr-dates`' output from CLDR 48.2's `supplemental/aliases.json`, and every alias rule
applies as UTS #35 Annex C applies it. That covers the language aliases and the rules of several fields that legacy and
grandfathered tags are (`art-lojban`, `sgn-BR`, `und-aaland`, matched within a longer tag too). A territory that split
into several becomes the one the language and script are likeliest in, else the first. Script and variant aliases follow,
in `Intl.getCanonicalLocales`, every constructor's locale list, a `-t-` extension's language and `Intl.Locale`, whose
tag and options are canonicalized alike. Of 5,544 tags built from every alias CLDR has, Jint and Node 26 now differ in
three: `bh`, `tw` and `sgn-NO`, which CLDR 48.2 maps (to `bho`, `ak` and `nsi`) and Node, whose ICU carries CLDR 48.0,
does not.

**What could break:** a canonical tag recorded with `nb` for `no` or `nor`, and a tag with a deprecated subtag that used to
pass through unchanged.

### 4.290 `Number.prototype.toString(radix)` writes the fraction digits that identify the Number, not up to 50

In a radix other than 10 the fraction was written digit by digit until nothing was left or 50 digits were reached. Most
of those digits were below the precision of the Number, and a Number that needs more than 50 lost its value:

```js
(0.1).toString(36);     // 4.x / earlier 5.0: "0.3llllllllllqsn8td1p464unmi"   5.x: "0.3lllllllllm"
(123.456).toString(36); // 4.x / earlier 5.0: "3f.gez4w97ry0a18ymf6qadcxr"     5.x: "3f.gez4w97ry"
(2 ** -60).toString(2); // 4.x / earlier 5.0: "0." and 50 zeros                5.x: "0." and 59 zeros, then "1"
```

It now stops where the digits tell the Number from its neighbours and rounds the last one, as radix 10 always did and
[Number.prototype.toString](https://tc39.es/ecma262/#sec-number.prototype.tostring) recommends. The digits are the ones
V8 writes. Integer digits are unchanged.

**What could break:** a recorded string of a fraction in another radix, and code that counts on the length of
`Math.random().toString(36).slice(2)`, which was 25 characters on average and is now about 11, as in Node.

### 4.291 `Date.parse` answers `NaN` for a date whose month does not exist, instead of swapping month and day

A date in the ECMAScript format with a month outside 01 to 12 fell through to .NET's parser, which read it as year, day,
month when that made a date:

```js
new Date("2020-13-01").toISOString(); // 4.x / earlier 5.0: "2020-01-13T00:00:00.000Z"   5.x: throws RangeError, an Invalid Date
Date.parse("2020-13-01");             // 4.x / earlier 5.0: 1578873600000                 5.x: NaN
```

[Date.parse](https://tc39.es/ecma262/#sec-date.parse) asks for `NaN` when a format element value is out of bounds.

**What could break:** a script that passes year-day-month strings and relied on the swap for days above 12.

### 4.292 `Intl.DurationFormat` groups its digits, `decodeURI` refuses overlong UTF-8, and `Math.LOG10E` is the nearest double

Three corrections, each to what the specification asks for and other engines do:

```js
new Intl.DurationFormat("en", { style: "long" }).format({ days: 1234567 }); // 4.x / earlier 5.0: "1234567 days"        5.x: "1,234,567 days"
decodeURIComponent("%E0%80%AF");                                            // 4.x / earlier 5.0: "/"                   5.x: throws URIError
Math.LOG10E;                                                                // 4.x / earlier 5.0: 0.43429448190325176   5.x: 0.4342944819032518
```

- **`Intl.DurationFormat`** ([#4948](https://github.com/sebastienros/jint/issues/4948)) writes the number of a `long`,
  `short` or `narrow` unit as `Intl.NumberFormat` does, and `formatToParts` reports each separator as a `group` part. The
  date units of the `digital` style, which had separators, now follow the locale's minimum too (4.298). Hours, minutes
  and seconds of a numeric style stay without separators.
- **`decodeURI` and `decodeURIComponent`** ([#4946](https://github.com/sebastienros/jint/issues/4946)) accepted a three-
  or four-byte encoding of a code point that has a shorter one. They now throw `URIError`, as they did for two bytes.
- **`Math.LOG10E`** ([#4947](https://github.com/sebastienros/jint/issues/4947)) was one unit in the last place too small,
  so `Math.log(1000) * Math.LOG10E` was below 3.

**What could break:** recorded or parsed durations of 1,000 units and more, and input that reaches `decodeURI` or
`decodeURIComponent` with overlong sequences.

### 4.293 `Intl` reads numeric strings exactly, and rounds them as the options say

[ToIntlMathematicalValue](https://tc39.es/ecma402/#sec-tointlmathematicalvalue) keeps every digit of a string and of a
BigInt. `Intl.NumberFormat` did so for some long decimal strings only, and rounded those and every BigInt half up whatever
`roundingMode`, `roundingIncrement` and `roundingPriority` said. `Intl.PluralRules` converted to a Number first, so a
BigInt was a `TypeError`:

```js
new Intl.NumberFormat("en").format("9007199254740993");   // 4.x / earlier 5.0: "9,007,199,254,740,992"   5.x: "9,007,199,254,740,993"
new Intl.NumberFormat("en").format("1" + "0".repeat(400)); // 4.x / earlier 5.0: "10,000,…"                5.x: "∞"
new Intl.NumberFormat("en", { roundingMode: "ceil", maximumFractionDigits: 0 })
    .format("1.0000000000000001");                        // 4.x / earlier 5.0: "1"                       5.x: "2"
new Intl.NumberFormat("en", { style: "currency", currency: "USD" })
    .format("9007199254740993.25");                       // 4.x / earlier 5.0: "$9,…,994.00"             5.x: "$9,…,993.25"
new Intl.NumberFormat("en", { notation: "compact" })
    .format("1049.9999999999999999");                     // 4.x / earlier 5.0: "1.1K"                    5.x: "1K"
new Intl.PluralRules("en").select(1n);                    // 4.x / earlier 5.0: TypeError                 5.x: "one"
```

A unit is singular when the number written is a one, so `1.2` litres without fraction digits is `1 liter`, not `1 liters`.
`Intl.PluralRules` also takes up to 100 fraction digits, as `Intl.NumberFormat` does, where it stopped at 20.

**What could break:** a recorded string of such a value. A decimal string that rounds to an infinite Number is now
infinity; pass a BigInt to format an integer of any size.

### 4.294 `Temporal` checks its strings whole, and `islamic` is not one of its calendars

`Temporal` types that ignore a string's time zone annotation did not look at it. They now parse it as
[the grammar](https://tc39.es/proposal-temporal/#sec-temporal-iso8601grammar) says, and it has to be the first annotation.
`islamic` and `islamic-rgsa` are identifiers for `Intl.DateTimeFormat` alone
([4.38](#4-38-one-list-of-calendars-and-icalendarprovider-owns-it-3404)), but only property bags refused them:

```js
Temporal.PlainDate.from("2025-01-01[Europe/]");              // 4.x / earlier 5.0: 2025-01-01   5.x: RangeError
Temporal.PlainDate.from("2025-01-01[u-ca=iso8601][UTC]");    // 4.x / earlier 5.0: 2025-01-01   5.x: RangeError
Temporal.PlainDate.from("2025-01-01[u-ca=islamic]");         // 4.x / earlier 5.0: accepted     5.x: RangeError
new Temporal.PlainDate(2025, 1, 1, "islamic");               // 4.x / earlier 5.0: accepted     5.x: RangeError
```

`Temporal.PlainDateTime.from` had two faults of its own: it refused a date with an annotation and no time, and it read a
calendar it did not know as `iso8601`:

```js
Temporal.PlainDateTime.from("2025-01-01[u-ca=gregory]");     // 4.x / earlier 5.0: RangeError            5.x: 2025-01-01T00:00:00[u-ca=gregory]
Temporal.PlainDateTime.from("2025-01-01T10:00[u-ca=mayan]"); // 4.x / earlier 5.0: 2025-01-01T10:00:00   5.x: RangeError
```

`Temporal.ZonedDateTime` and a `relativeTo` string looked only for the time zone and the calendar when the string had no time.
They now check every annotation, with a time or without one, and read the time zone and the calendar before the options:

```js
Temporal.ZonedDateTime.from("2025-01-01[UTC][!foo=bar]");                 // 4.x / earlier 5.0: accepted                  5.x: RangeError
Temporal.ZonedDateTime.from("2025-01-01[UTC][Asia/Tokyo]");               // 4.x / earlier 5.0: midnight in Tokyo         5.x: RangeError
Temporal.ZonedDateTime.from("2025-01-01T00:00Z[u-ca=iso8601][UTC]");      // 4.x / earlier 5.0: accepted                  5.x: RangeError
Temporal.ZonedDateTime.from("2025-01-01[UTC][u-ca=gregory][u-ca=roc]");   // 4.x / earlier 5.0: the last calendar, roc    5.x: the first, gregory
```

A string that stands for a time zone or a calendar was only searched for one. It is now checked whole, so what is no ISO string
is a `RangeError`, and one that is may also be a time or have an offset. A Temporal type that reads a time or an instant checks
what stands around it too:

```js
const zone = s => Temporal.Now.zonedDateTimeISO(s).timeZoneId;
zone("2025-01-01[u-ca=iso8601][UTC]");                                         // 4.x / earlier 5.0: -01:00       5.x: RangeError
zone("garbage[UTC]");                                                          // 4.x / earlier 5.0: UTC          5.x: RangeError
zone("2025-01-01T00:00[!UTC]");                                                // 4.x / earlier 5.0: RangeError   5.x: UTC
zone("T10:00+01:00");                                                          // 4.x / earlier 5.0: RangeError   5.x: +01:00
zone("-00:00");                                                                // 4.x / earlier 5.0: -00:00       5.x: +00:00
Temporal.PlainDate.from("2025-01-01").withCalendar("2025-99-99");              // 4.x / earlier 5.0: iso8601      5.x: RangeError
Temporal.PlainDate.from("2025-01-01").withCalendar("2025-01[u-ca=gregory]");   // 4.x / earlier 5.0: gregory      5.x: RangeError
Temporal.PlainTime.from("garbageT10:00");                                      // 4.x / earlier 5.0: 10:00:00     5.x: RangeError
Temporal.PlainTime.from("12-34-56");                                           // 4.x / earlier 5.0: 12:34:56     5.x: RangeError
Temporal.PlainTime.from("13-14");                                              // 4.x / earlier 5.0: 13:14:00     5.x: 13:00:00, at offset -14
Temporal.PlainTime.from("T10:60");                                             // 4.x / earlier 5.0: 10:59:00     5.x: RangeError
Temporal.Instant.from("2025-0101T00:00Z");                                     // 4.x / earlier 5.0: accepted     5.x: RangeError
```

The types that need no time read a string's time and offset with looser rules of their own, or not at all. They now ask of it what the
other types do, and a year-month or a month-day stands alone, without a time. In a calendar other than `iso8601`,
`Temporal.PlainYearMonth` keeps the first day of the calendar's month, and `Temporal.PlainMonthDay` finds the calendar's day:

```js
Temporal.PlainDate.from("2025-01-01T12:34+24:00");           // 4.x / earlier 5.0: 2025-01-01              5.x: RangeError
Temporal.PlainDateTime.from("2025-01-01T12:34+01:60");       // 4.x / earlier 5.0: 2025-01-01T12:34:00     5.x: RangeError
Temporal.PlainDateTime.from("2025-01-01T12-34");             // 4.x / earlier 5.0: 2025-01-01T12:00:00     5.x: RangeError
Temporal.PlainYearMonth.from("2025-01T10:00");               // 4.x / earlier 5.0: 2025-01                 5.x: RangeError
Temporal.PlainYearMonth.from("20250-01");                    // 4.x / earlier 5.0: +020250-01              5.x: RangeError
Temporal.PlainYearMonth.from("+0020250101");                 // 4.x / earlier 5.0: +202501-01              5.x: 2025-01
Temporal.PlainYearMonth.from("2023-01-15[u-ca=hebrew]");     // 4.x / earlier 5.0: 2023-01-15[u-ca=hebrew]   5.x: 2022-12-25[u-ca=hebrew]
Temporal.PlainMonthDay.from("2025-01-01T10:00+24:00");       // 4.x / earlier 5.0: 01-01                   5.x: RangeError
Temporal.PlainMonthDay.from("+999999-01-01T00:00");          // 4.x / earlier 5.0: RangeError              5.x: 01-01
Temporal.PlainMonthDay.from("2025-01-15[u-ca=gregory]");     // 4.x / earlier 5.0: NotSupportedException   5.x: 1972-01-15[u-ca=gregory]
Temporal.PlainMonthDay.from("2023-01-15T00:00[u-ca=hebrew]"); // 4.x / earlier 5.0: 1972-01-15[u-ca=hebrew]   5.x: 1972-12-27[u-ca=hebrew]
```

For a calendar that only the host's `ICalendarProvider` has, `Temporal.PlainDate.prototype.toPlainYearMonth` and the arithmetic of
`Temporal.PlainYearMonth` took the first day of the ISO month. They now ask the provider for the first day of the calendar's month.

The constructors take a name alone. `Temporal.ZonedDateTime` took an ISO string with a time zone annotation as its time zone, and
`Temporal.PlainDate`, `Temporal.PlainYearMonth` and `Temporal.PlainMonthDay` took a `Temporal` object as their calendar:

```js
new Temporal.ZonedDateTime(0n, "2025-01-01T00:00Z[UTC]");             // 4.x / earlier 5.0: accepted   5.x: RangeError
new Temporal.PlainDate(2025, 1, 1, Temporal.PlainDate.from("2025-01-01[u-ca=gregory]")); // 4.x / earlier 5.0: gregory   5.x: TypeError
```

On every type, the key and the value of an annotation follow the grammar (`[1foo=bar]` and `[foo=]` do not), and so do the digits.
`Temporal.PlainDate.from("٢٠٢٥-01-01")` ended the run with a `FormatException`. A string may no longer end with a
newline.

Annotations with nothing before them, as in `Temporal.PlainDate.from("[UTC]")`, are a `RangeError` too. They ended the run with
an `ArgumentOutOfRangeException`.

`from` reads its options before it checks a string's date against the limits, so `null` as options is a `TypeError` for a date
outside them as well. In the `coptic`, `ethiopic` and `ethioaa` calendars, the month-day `M04-22` has 1972-12-31 as its
reference date, the later of the two in 1972. It had 1972-01-01.

**What could break:** a script that passes such a string: name the time zone or the calendar itself, `zonedDateTime.timeZoneId`
or `date.calendarId` where there is an object. And a script that uses `islamic`. Name `islamic-civil`, `islamic-tbla` or
`islamic-umalqura` instead, or register an `ICalendarProvider` that claims `islamic`, which property bags now accept too.

### 4.295 An array that is not extensible gains no elements from `push`, `unshift`, `splice` or `shift`

The dense paths of these four methods added the element. Each now throws the `TypeError` that
[a refused `Set`](https://tc39.es/ecma262/#sec-ordinarysetwithowndescriptor) asks for, as V8 does, and leaves the array as it was:

```js
const array = Object.preventExtensions([1, 2, 3]);
array.push(4);         // 4.x / earlier 5.0: 4, and the array grew   5.x: TypeError
array.unshift(0);      // 4.x / earlier 5.0: 4, and the array grew   5.x: TypeError
array.splice(1, 0, 9); // 4.x / earlier 5.0: [], and the array grew  5.x: TypeError
```

Moving an element into a hole creates a property as well, so `shift` and `splice` throw for that on an array with holes.
`slice`, `splice` and `concat` throw when the array that `Symbol.species` supplies for their result is not extensible; they
filled it.

**What could break:** a script that adds to an array after `Object.preventExtensions`.

### 4.296 `Intl.Locale.prototype.getNumberingSystems` answers for the locale, not always `latn`

It answered `["latn"]` for every locale that named no numbering system itself. It now lists the one a formatter defaults to in
that locale, then CLDR's native one where that is another:

```js
new Intl.Locale("ar-SA").getNumberingSystems(); // 4.x / earlier 5.0: ["latn"]   5.x: ["arab"]
new Intl.Locale("hi").getNumberingSystems();    // 4.x / earlier 5.0: ["latn"]   5.x: ["latn", "deva"]
```

**What could break:** code that reads the answer as one element. The first element is still the default.

### 4.297 Smaller corrections from test262

- **`Atomics`** validates an access again after it converts the value. When the conversion shrank or detached the buffer, the
  access is a `RangeError` or a `TypeError` ([RevalidateAtomicAccess](https://tc39.es/ecma262/#sec-revalidateatomicaccess));
  a shrunk buffer could raise a CLR `IndexOutOfRangeException` out of `Evaluate`.
- **An iterator helper** suspended at a value is running while its `return` closes the underlying iterator, so calling the
  helper from inside that close is a `TypeError`; it answered `{ done: true }`. The same holds while it closes the iterator
  because its callback threw. A `flatMap` helper also closes the outer iterator when closing the inner one throws.
- **A sticky RegExp** with the `u` or `v` flag and a `lastIndex` inside a surrogate pair starts at the pair. It did not match.
- **`Intl.Collator`** keeps `-u-kn-false` and `-u-kf-false` in `resolvedOptions().locale`. It dropped them.

### 4.298 A four-digit number has no group separator in the locales where CLDR asks for more digits

`Intl.NumberFormat` groups by the locale's own preference unless `useGrouping` says otherwise. Jint knew that preference
for Polish only and grouped from four digits on everywhere else. It now reads CLDR's `minimumGroupingDigits`, as ICU
does:

```js
new Intl.NumberFormat("es").format(1234);     // 4.x / earlier 5.0: "1.234"   5.x: "1234"
new Intl.NumberFormat("es").format(12345);    // "12.345", unchanged
new Intl.NumberFormat("es-MX").format(1234);  // "1,234", unchanged
new Intl.NumberFormat("es", { useGrouping: "always" }).format(1234); // "1.234"
```

This changes Spanish outside the Americas, Italian, European Portuguese and the Portuguese of most regions that follow
it, Albanian, Armenian, Belarusian, Bulgarian, Estonian, Ewe, Georgian, Hungarian, Interlingua, Interlingue, Latvian,
Slovenian, and Russian in Ukraine. Ewe groups from six digits on, the others from five. `toLocaleString`,
`Intl.RelativeTimeFormat` and `Intl.DurationFormat` write their numbers the same way.

**What could break:** recorded, compared or parsed output with a four-digit number in one of these locales.
`useGrouping: "always"` writes the separator.

### 4.299 `Intl.DurationFormat` writes one text from `format` and `formatToParts`

The two methods were written separately and disagreed wherever a unit has a numeric style. Both now return the
partition the specification defines, whose numbers come from `Intl.NumberFormat` and whose separators from
`Intl.ListFormat`:

| Options | Duration | 4.x / earlier 5.0 | 5.x |
| --- | --- | --- | --- |
| `{ hours: "numeric" }` | 1 h 2 min 3 s | `1, 02, 03` from the parts | `1:02:03` |
| `{ milliseconds: "numeric" }` | 5 s 6 ms | `5 sec, 6 milliseconds` | `5.006 sec` |
| `{ seconds: "numeric" }` | 2 min 3 s | `2 min, 3 seconds` | `2 min, 3` |
| `{ style: "digital", secondsDisplay: "auto" }` | 1 h | `1:00:00` | `1:00` |
| `{ style: "long" }` | 1e20 ns | `9,223,372,036,854,775,807 nanoseconds` | `100,000,000,000,000,000,000 nanoseconds` |
| `{ style: "long" }` in `de` | 1 year 2 months 3 days | `1 year, 2 month, 3 day` | `1 Jahr, 2 Monate und 3 Tage` |

- `fractionalDigits` applies to a named unit too, and truncates in every style.
- `formatToParts` of a duration that displays nothing is empty, as `format` was, instead of `0 sec`.
- `resolvedOptions()` reports `"2-digit"` for minutes and seconds after a numeric unit.
- The unit names and the separator of a digital duration are the locale's ([4.302](#4-302-a-unit-is-written-in-the-locale-s-language)).

**What could break:** recorded or parsed durations with a numeric unit, or in a language other than English.

### 4.300 On Windows, `Temporal` no longer accepts `Asia/Mumbai`, which is not a time zone name

India's zone is `Asia/Kolkata` in the tz database, and `Asia/Calcutta` is its Link; there is no `Asia/Mumbai`.
`DefaultTimeZoneProvider`'s table of Windows zones listed it all the same, so on Windows `Temporal` accepted a name that
it refused on Linux and macOS, and that `Intl.DateTimeFormat` refused everywhere:

```js
new Temporal.ZonedDateTime(0n, "Asia/Mumbai").timeZoneId;
// 4.x / earlier 5.0 on Windows: "Asia/Mumbai"      5.x: RangeError, on every system
```

**What could break:** a script or stored data that names the zone `Asia/Mumbai`, on Windows. Use `Asia/Kolkata`, which
has the same offset at every instant. A host that must keep reading the old name derives from `DefaultTimeZoneProvider`
and translates it in the members it overrides.

### 4.301 A number's groups are as wide as CLDR's pattern says

How many digits `Intl.NumberFormat` puts between two separators came from .NET's `NumberGroupSizes`: one answer per
culture, and three digits for a locale .NET has no data for. It now comes from the CLDR pattern the number is written
with, as in ICU, the same on every runtime:

```js
new Intl.NumberFormat("kok").format(1234567);              // 4.x / earlier 5.0: "1,234,567"   5.x: "12,34,567"
new Intl.NumberFormat("kok").format(12345);                // "12,345", unchanged
new Intl.NumberFormat("mr-u-nu-latn", { style: "percent" })
    .format(12345.67);                                     // 4.x / earlier 5.0: "12,34,567%"  5.x: "1,234,567%"
new Intl.NumberFormat("en-IN", { style: "currency", currency: "INR", currencySign: "accounting" })
    .format(-1234567);                                     // earlier 5.0: "(₹12,34,567.00)"   4.x / 5.x: "(₹1,234,567.00)"
```

- Konkani, Kuvi and Kangri group a plain number by twos after the first three digits, and Toki Pona by twos throughout.
- A locale's decimal, percent, currency and accounting patterns need not agree. Percentages are now grouped by threes in
  Bengali, Chakma, Malayalam, Marathi, Odia and Telugu, currency amounts in Malayalam, Marathi and Odia, and accounting
  amounts in those three, Assamese, Bodo, Punjabi, Sanskrit, Tamil, Telugu and English in India.
- The numbering system counts too: `hi-u-nu-arab` groups a percentage by threes and `hi` does not.

`toLocaleString`, `Intl.RelativeTimeFormat` and `Intl.DurationFormat` write their numbers the same way.

**What could break:** recorded, compared or parsed numbers of these locales, from six digits on (three in Toki Pona).

### 4.302 A unit is written in the locale's language

`Intl.NumberFormat` named a unit in English in every locale, `kilometer-per-hour` in four languages aside, and
`Intl.DurationFormat` with it. Both now write CLDR 48's pattern for the locale, the unit and the plural category of the
number, which `tools/cldr-dates` embeds as `UnitPatterns.bin` (134 KB):

```js
const long = { style: "unit", unitDisplay: "long" };
new Intl.NumberFormat("es", { ...long, unit: "year" }).format(5);         // 4.x / earlier 5.0: "5 years"     5.x: "5 años"
new Intl.NumberFormat("ru", { ...long, unit: "day" }).format(3);          // 4.x / earlier 5.0: "3 days"      5.x: "3 дня"
new Intl.NumberFormat("ar", { ...long, unit: "year" }).format(1);         // 4.x / earlier 5.0: "1 year"      5.x: "سنة"
new Intl.NumberFormat("en", { style: "unit", unit: "month" }).format(2);  // 4.x / earlier 5.0: "2 mo"        5.x: "2 mths"
new Intl.NumberFormat("en", { ...long, unit: "second", minimumFractionDigits: 1 })
    .format(1);                                                           // 4.x / earlier 5.0: "1.0 second"  5.x: "1.0 seconds"
new Intl.DurationFormat("da", { style: "digital" })
    .format({ hours: 1, minutes: 2, seconds: 3 });                        // 4.x / earlier 5.0: "1:02:03"     5.x: "1.02.03"
```

- English changed too. More than one `month`, `week` or `year` is `mths`, `wks` or `yrs` in short form. Fifteen units that
  were written as their identifier have a name (`2 fluid ounces`, `2 ha`, `2 TB`). The narrow month, foot, inch and pound are
  `2m`, `2′`, `2″` and `2#`.
- A digital duration has the locale's separator: a full stop in Danish, Finnish and Indonesian.
- The percent sign stands where CLDR's pattern puts it on every runtime, in `style: "percent"` and beside
  `unit: "percent"`: `-%5` in Turkish, `5%` in Latin American Spanish.
- `DefaultCldrProvider.GetUnitPatterns` answers from the same data: for every locale, and `null` for a unit ECMA-402 does
  not sanction, which it used to name in English.
- A provider's own patterns are used for every plural category they have, where only `One` and `Other` were read.
  Where a provider answers `null`, CLDR's pattern is written instead of an English one.

**What could break:** recorded, compared or parsed units and durations, in English as well, and a provider that relied on
only `One` and `Other` being read.

### 4.303 A currency, a percentage and a unit are written in compact, scientific and engineering notation too

`Intl.NumberFormat` ignored `style` under every `notation` but `"standard"`: the symbol, the percent sign and the unit were
missing, and a percentage was not multiplied by 100. The number of a notation now stands where the style's pattern has its
number, as [PartitionNumberPattern](https://tc39.es/ecma402/#sec-partitionnumberpattern) defines it:

| Options, in `en` | Value | 4.x / earlier 5.0 | 5.x |
| --- | --- | --- | --- |
| `{ notation: "compact", style: "currency", currency: "USD" }` | 1234 | `1.2K` | `$1.2K` |
| `{ notation: "compact", style: "percent" }` | 1234 | `1.2K` | `123K%` |
| `{ notation: "compact", style: "unit", unit: "meter" }` | 1234567 | `1.2M` | `1.2M m` |
| `{ notation: "scientific", style: "currency", currency: "USD" }` | 1234 | `1.234E3` | `$1.234E3` |
| `{ notation: "compact" }` | 1e16 | `10000T` | `10,000T` |
| `{ notation: "compact", roundingMode: "ceil" }` | -1250 | `-1.3K` | `-1.2K` |

- The digits before an abbreviation or an exponent are grouped like any other number. Compact notation has
  `useGrouping: "min2"` by default, so 1e15 stays `1000T`.
- A unit agrees with the whole number: `1K meters`, `1E1 seconds`.
- As in ICU, an abbreviated amount beside a currency's symbol or code has the short form even under
  `compactDisplay: "long"`, and a minus sign even under `currencySign: "accounting"`: `-$1.2K`, but `($12)`.
- A negative number under a notation follows `roundingMode` by its sign.
- A percentage is scaled in decimal, in standard notation as well: 0.07 with `maximumFractionDigits: 20` is `7%` and not
  `7.000000000000001%`, and one above the largest double is written instead of failing with a .NET `FormatException`.

**What could break:** recorded, compared or parsed numbers that combine a notation with a style, and code that adds the
symbol, the sign or the unit to such a number itself.

### 4.304 `Temporal.PlainMonthDay.prototype.with` finds the same reference date as `from`

A month-day keeps an ISO date as its reference date: the latest one up to the end of 1972 that has its month and day. In the
calendars that do not count as `iso8601` does, `with` kept the date in some other year, so its result was not equal to the same
month-day made with `from`. It also took month codes the calendar does not have, and did not read `era` and `eraYear`:

```js
const start = Temporal.PlainMonthDay.from({ calendar: "coptic", monthCode: "M01", day: 3 });
start.with({ year: 1739, monthCode: "M01", day: 1 });     // 4.x / earlier 5.0: 2022-09-11[u-ca=coptic]   5.x: 1972-09-11[u-ca=coptic]
start.with({ monthCode: "M00", day: 1 });                 // 4.x / earlier 5.0: 1972-09-11[u-ca=coptic]   5.x: RangeError
start.with({ year: 1739, month: 13 });                    // 4.x / earlier 5.0: TypeError                 5.x: 1972-09-08[u-ca=coptic]
```

A year among the fields decides which month and day they name, in `from` as well. A leap month the year does not have is now
the regular month, and the years of `buddhist` and `roc` are no longer taken for ISO years when February has to have a 29th day:

```js
const from = fields => Temporal.PlainMonthDay.from(fields);
from({ calendar: "hebrew", year: 5783, monthCode: "M05L", day: 1 });    // 4.x / earlier 5.0: 1970-02-07[u-ca=hebrew]     5.x: 1972-02-16[u-ca=hebrew]
from({ calendar: "buddhist", year: 2564, monthCode: "M02", day: 29 });  // 4.x / earlier 5.0: 1972-02-29[u-ca=buddhist]   5.x: 1972-02-28[u-ca=buddhist]
```

The limits of that year are now those of the ISO year it corresponds to: `hebrew` year 279000 is accepted and `coptic` year
275760 is a `RangeError`. A `month` beside the code of a leap month the year does not have has to be the ordinal of the
regular month, in `PlainDate`, `PlainDateTime`, `PlainYearMonth` and `ZonedDateTime` too: `hebrew` year 5783 with `month: 5` and
`monthCode: "M05L"` is a `RangeError`, with `month: 6` it is not. For these, a host's `ICalendarProvider` is given the month code
and a month of 0, as `CalendarFieldsToIso` documents it.

**What could break:** a script that gives a `month` and a `monthCode` but no year, in any calendar other than `iso8601`: that is
a `TypeError` in `with`, and in `from` for `gregory`, `japanese`, `buddhist` and `roc` as it was for the others. And stored
strings of month-days that `with` made: parse them with `from`, which finds the right reference date.

### 4.305 A time, cancellation or memory limit stops a loop of slow matches or native callbacks ([#4894](https://github.com/sebastienros/jint/issues/4894))

A built-in that runs a regular expression many times (`split`, `match`, `replace`), or calls a native function for each
element, checked the constraints once every 10,000 steps. `map` over a plain array, `replace` with a host-supplied
`Regex` and most iterator helpers did not check at all:

```js
// options.LimitExecutionTime(TimeSpan.FromMilliseconds(500))
const re = /^(?:(?=a)a|a)*b/;
new Array(5000).fill('a'.repeat(12) + '!b').map(re.test, re);
// 4.x / earlier 5.0: completes, seconds later      5.x: TimeoutException after about 500 ms
```

`LimitExecutionTime`, `ObserveCancellation`, `OperationDeadlineConstraint`, the token of an `*Async` call, `LimitMemory`
and any custom constraint that is `IsAmortizable` are now checked after each match and each native callback, at most once
per tick of the system's coarse clock. Outside an entry, as in a getter the host reads or after an `await` in
`EvaluateAsync`, custom constraints are left out of that check. `LimitStatements` does not feel it, but `map` over a plain
array now charges one statement for every 10,000 elements, as `filter` already did.

**What could break:** a script that ran past its limit inside one of these calls and still completed now fails with the
limit's exception. Raise the limit if the script is meant to take that long.

### 4.306 `LimitStatements` bounds every built-in that walks an iterator or a set

A loop inside a built-in charges `LimitStatements` one statement for every 10,000 steps, so that a script cannot go on for
ever in a call that runs no statement. Many loops over an iterator or a `Set` did not:

```js
// options.LimitStatements(3), and source an array of 100,000 elements
source.forEach(Boolean);                               // StatementsCountOverflowException, before and now
source.values().forEach(Boolean);                      // 4.x / earlier 5.0: completes      5.x: StatementsCountOverflowException
new Set(source).union(new Set());                      // the same
```

These now charge it, for each step they take:

- the iterator helpers `forEach`, `some`, `every`, `find`, `reduce`, `map`, `filter`, `take`, `drop`, `flatMap`, `chunks`
  and `windows`, and `Iterator.concat`, `Iterator.zip` and `Iterator.zipKeyed`
- the `Set` methods `union`, `intersection`, `difference`, `symmetricDifference`, `isSubsetOf`, `isSupersetOf` and
  `isDisjointFrom`
- `Promise.all`, `allSettled`, `any` and `race`, `Math.sumPrecise`, `Intl.ListFormat`, and a typed array or an
  `AggregateError` built from an iterator

A chain of helpers charges once per helper, as a chain of array methods does. The steps of all these loops are counted
together for as long as an entry runs, so a thousand loops of a hundred steps charge what one loop of 100,000 does. The
same check applies a custom constraint that is not `IsAmortizable`. A limit reached in such a loop closes the iterator it
was reading.

**What could break:** only a script that takes 10,000 steps or more through these built-ins under a tight
`LimitStatements`. Raise the limit by one statement for every 10,000 steps.

### 4.307 `UnwrapIfPromise` and the pump wait for a callback that has the engine

A JavaScript callback the host was handed may run on another thread as soon as `Evaluate` has returned. If it was still
running when the host came to unwrap the promise or to pump, the host was refused, so the outcome depended on timing:

```c#
var promise = engine.Evaluate("new Promise(resolve => startWork(resolve))");   // resolve is called on another thread
var value = promise.UnwrapIfPromise();
// earlier 5.0: the value, or InvalidOperationException "This Engine is already in use by another thread…"
// 5.x:         the value
```

`UnwrapIfPromise`, `Tasks.WaitForScheduledWork` and their `Async` forms now wait for that callback, within their own
timeout and cancellation. A callback that arrives while one of them is starting or ending waits as well, where it could
be refused. `Tasks.ProcessTasks` waits for it too, for at most `Options.Constraints.PromiseTimeout`.

Two related waits used to run into their timeout and now complete: `UnwrapIfPromiseAsync` refused every callback handed
out by the `Evaluate` that made its promise, and `EvaluateAsync` did not notice that a callback had settled the promise it
was awaiting. Every other entry still fails at once while a callback has the engine; see
[Thread safety](thread-safety.md#waiting-while-a-callback-runs).

**What could break:** a callback that blocks on the thread that waits for it. That thread used to fail at once and now
ends on its timeout, or only when its token is cancelled if it named no timeout.

### 4.308 `LimitExecutionTime` no longer counts the time the engine waits

The time limit was started again when an entry ended, and went on running while the engine did nothing. Script that ran
later without an entry of its own then failed, however little it did:

```csharp
// options.LimitExecutionTime(TimeSpan.FromMilliseconds(200)), and fetchRow() takes 600 ms in the host
await engine.EvaluateAsync("(async () => { const row = await fetchRow(); for (const cell of row) use(cell); })()");
// 4.x / earlier 5.0: TimeoutException after the await      5.x: completes
```

The clock now runs only while the engine works. That covers the continuation of an `await` in every `*Async` entry and
in `UnwrapIfPromise`, a top-level `await` in `Modules.Import`, and timers, callbacks and getters that run after the
engine was left alone. All the work after an entry shares one interval, as it shares one `LimitStatements` allowance,
until the next entry. In `Jint.Browser` each task of a page or a worker has an interval and an allowance of its own.
A page's task that is stopped at one of them is always recorded in `Page.Errors`; if `WaitForIdleAsync` was running it,
`LimitStatements` used to end that wait with an exception.

Script that runs longer than its interval is still stopped, and the checks between the steps of a built-in
([4.305](#4-305-a-time-cancellation-or-memory-limit-stops-a-loop-of-slow-matches-or-native-callbacks-4894)) follow the
same rule.

**What could break:**

- A host that relied on the limit to end an operation that mostly waits. Use `OperationDeadlineConstraint`, or pass a
  cancellation token.
- A host that calls `engine.Constraints.Check()` between two entries. It no longer fails because time has passed since
  the last one. `engine.Constraints.Reset()` still starts the clock at once.

### 4.309 Compact and scientific notation are the locale's in every language

`notation: "compact"` knew the abbreviations of twelve languages, one form of each, and wrote English ones in all others.
It now writes the CLDR 48 pattern for the locale, the magnitude and the plural category of the number, which
`tools/cldr-dates` embeds as `CompactPatterns.bin` (28 KB):

```js
const short = { notation: "compact" }, long = { notation: "compact", compactDisplay: "long" };
new Intl.NumberFormat("sv", short).format(1234567);     // 4.x / earlier 5.0: "1,2M"         5.x: "1,2 mn"
new Intl.NumberFormat("en-IN", short).format(1234567);  // 4.x / earlier 5.0: "1.2M"         5.x: "12L"
new Intl.NumberFormat("en-GB", short).format(1234567);  // 4.x / earlier 5.0: "1.2M"         5.x: "1.2m"
new Intl.NumberFormat("es", short).format(1234);        // 4.x / earlier 5.0: "1,2 k"        5.x: "1,2 mil"
new Intl.NumberFormat("de", long).format(1000000);      // 4.x / earlier 5.0: "1 Millionen"  5.x: "1 Million"
new Intl.NumberFormat("fr", long).format(1000);         // 4.x / earlier 5.0: "1 millier"    5.x: "mille"
new Intl.NumberFormat("sv", { notation: "scientific" })
    .format(1234);                                      // 4.x / earlier 5.0: "1,234E3"      5.x: "1,234×10^3"
```

- American English is unchanged. English elsewhere can differ: lakhs and crores in India, a small `m` in Britain.
- An abbreviation can stand before the number (`elfu 1.2` in Swahili) or be all there is (`mille`), so `formatToParts` can
  have its `compact` part first, or no `integer` part.
- The sign before an exponent is CLDR's `exponential`, for `"scientific"` and `"engineering"`: `×10^` in Swedish, `e` in
  Slovenian, still `E` in most languages.

**What could break:** recorded, compared or parsed numbers in these notations in any locale but `en` and `en-US`, and code
that takes the number out of `formatToParts` by its position.

### 4.310 A currency amount is written with the locale's pattern, symbol and name

`Intl.NumberFormat` took a currency amount's pattern from .NET, and its symbol and name from an English table of about
thirty currencies. The name and the code stood where .NET puts a symbol. All of it is now CLDR 48's for the locale:

| Locale and options | Value | 4.x / earlier 5.0 | 5.x |
| --- | --- | --- | --- |
| `en`, `USD`, `currencyDisplay: "name"` | 1234.5 | `US dollars1,234.50` | `1,234.50 US dollars` |
| `en`, `USD`, `currencyDisplay: "code"` | 1234.5 | `USD1,234.50` | `USD 1,234.50` |
| `ru`, `USD`, `currencyDisplay: "name"` | 5 | `5,00 US dollars` | `5,00 доллара США` |
| `ja`, `JPY`, `currencyDisplay: "name"` | 5 | `Japanese yen5` | `5円` |
| `en`, `SEK` | 5 | `kr5.00` | `SEK 5.00` |
| `en-CA`, `USD` | 5 | `$5.00` | `US$5.00` |
| `en-GB`, `JPY` | 5 | `¥5` | `JP¥5` |
| `sv`, `NOK` | 5 | `5,00 kr` | `5,00 Nkr` |
| `nl`, `EUR` | -5 | `-€ 5,00` | `€ -5,00` |
| `de-CH`, `CHF` | -5 | `-CHF 5.00` | `CHF-5.00` |

- The space between a code, or a symbol that ends in a letter, and a digit is U+00A0 NO-BREAK SPACE. The one beside a name
  is U+0020, and `formatToParts` has either as a `literal`.
- A name agrees with the number as it is written: `1 US dollar`, but `1.00 US dollars`. It has the minus sign and never
  the parentheses of `currencySign: "accounting"`, as in ICU.
- American English changes too where CLDR has the code for a symbol: `SEK 5.00` was `kr5.00`, and `CNY` is `CN¥5.00`. The
  dollar, the euro, the pound, the yen and the other symbols CLDR has in English are what they were.
- `CurrencyData` has `DisplayNameZero`, `DisplayNameOne`, `DisplayNameTwo`, `DisplayNameFew` and `DisplayNameMany` for a
  provider's plural names. One that is null is `DisplayName`, so a provider that sets that alone still works.
- CLDR's names are embedded as `CurrencyNames.bin`, which adds 596 KB to the assembly.

**What could break:** recorded, compared or parsed currency amounts, above all with a name or a code or outside American
English, and code that takes the currency out of `formatToParts` by its position.

### 4.311 `console` is not enumerable on the global object

`UseWebApis` and `UseConsole` installed the `console` property of the global object as enumerable. WebIDL makes a
[namespace](https://webidl.spec.whatwg.org/#define-the-global-property-references) non-enumerable there, as Node does:

```js
Object.keys(globalThis).includes("console"); // earlier 5.0: true   5.x: false
```

The property is still writable and configurable, and the methods of `console` are still enumerable. The timers, `fetch`,
`crypto`, `navigator` and the other enumerable globals do not change, and neither does a `console` the host registers itself
before Jint installs its own.

**What could break:** code that lists or copies the globals with `Object.keys`, `for...in`, `Object.assign` or a spread no
longer gets `console`. Name it, or make it enumerable again with
`engine.Execute("Object.defineProperty(globalThis, 'console', { enumerable: true })")`.

### 4.312 `Temporal` reads calendar fields the same way everywhere, and refuses the dates outside its limits

Every type that takes an object of fields, in `from`, `with`, `compare`, `equals`, `until`, `since`, `toPlainDate` and
`relativeTo`, now reads it with one implementation of
[PrepareCalendarFields](https://tc39.es/proposal-temporal/#sec-temporal-preparecalendarfields). There were seven, which did
not agree:

| Expression | 4.x / earlier 5.0 | 5.x |
| --- | --- | --- |
| `Temporal.PlainDate.from({ calendar: "coptic", year: 276500, monthCode: "M01", day: 1 })` | `+276789-05-04[u-ca=coptic]` | `RangeError` |
| `Temporal.PlainDate.from({ calendar: "persian", year: 1400, monthCode: "M13", day: 1 })` | `2022-02-20[u-ca=persian]` | `RangeError` |
| `date.equals({ calendar: "hebrew", year: 5784, monthCode: "M05L", day: 1 })` | `RangeError` | compares the dates |
| `monthDay.toPlainDate({ year: 2567 })`, of 29 February in `buddhist` | `2567-02-28[u-ca=buddhist]` | `2024-02-29[u-ca=buddhist]` |
| `Temporal.PlainMonthDay.from(date)`, of `2024-05-05` in `hebrew` | `RangeError` | the month-day in `hebrew` |
| `zonedDateTime.with({ minute: NaN })` | minute 0 | `RangeError` |
| `zonedDateTime.with({ hour: -1 })`, and of a `PlainTime` | `RangeError` | hour 0, or a `RangeError` under `overflow: "reject"` |
| `date.with({ era: "ce", eraYear: 2024, year: 2023 })`, of a date in `gregory` | the year 2024 | `RangeError` |
| `date.with({ month: 3, monthCode: "M05" })`, of a date in `coptic` | the month 5 | `RangeError` |
| `plainDateTime.with({ monthCode: 5 })` | `RangeError` | `TypeError` |
| `date.toPlainYearMonth()`, of `-271821-04-19` in `indian` | a year-month that `from` refuses | `RangeError` |

- The limits are those of an ISO date, and for a `PlainYearMonth` those of an ISO month, in every calendar, one of a host's
  `ICalendarProvider` included. The year given with a `PlainMonthDay` needs one date within them. A year far outside them used to give a date whose `year` was wrong or never returned, and the
  first year-month there is was refused in `buddhist`, `roc` and `japanese`.
- Two fields that name different years or months are a `RangeError` in `compare`, `equals`, `until`, `since`, `relativeTo` and
  `toPlainDate` as well. They took one of the two.
- All fields and the options are read before a missing field is reported. `{ calendar: "gregory", era: "ce" }` is still a
  `TypeError`, but `overflow` has been read by then, and `with` reads `era` and `eraYear` in their alphabetical place.
- `ICalendarProvider.CalendarFieldsToIso` is given a month of 0 beside a month code by every operation, `with`, `toPlainDate` and
  the comparisons included.
- A field beyond what an `int` holds is constrained to the end it lies beyond on every runtime. On .NET Framework and before
  .NET 9, `day: 1e20` was the first of the month.

**What could break:** a script that relied on a date outside the limits, on a month code its calendar does not have, on fields
that contradict each other, or on the order in which the fields of an object are read.

### 4.313 `Intl.PluralRules` rounds as `Intl.NumberFormat` does, and `trailingZeroDisplay` works

Both constructors now read the digit options with one implementation of
[SetNumberFormatDigitOptions](https://tc39.es/ecma402/#sec-setnumberformatdigitoptions), and `select` reads the number that
`Intl.NumberFormat` would write with the same options:

| Expression | 4.x / earlier 5.0 | 5.x |
| --- | --- | --- |
| `new Intl.PluralRules("fr", { notation: "compact" }).select(999999.9)`, written `1 M` | `"other"` | `"many"` |
| `new Intl.PluralRules("fr", { notation: "scientific" }).select(1234567)`, written `1,235E6` | `"other"` | `"many"` |
| `new Intl.PluralRules("en", { minimumFractionDigits: 2, trailingZeroDisplay: "stripIfInteger" }).select(1)` | `"one"` in 4.x, `"other"` earlier in 5.0 | `"one"` |
| `new Intl.NumberFormat("en", { minimumFractionDigits: 2, trailingZeroDisplay: "stripIfInteger" }).format(3)` | `3.00` | `3` |
| `new Intl.NumberFormat("en", { notation: "compact", minimumFractionDigits: 2 }).format(1234567)` | `1.2M` in 4.x, `1.23M` earlier in 5.0 | `1.235M` |
| `new Intl.NumberFormat("en", { minimumFractionDigits: 2, maximumFractionDigits: 1 })` | accepted | `RangeError` |
| `new Intl.NumberFormat("en", { roundingIncrement: 5 })` | `RangeError` | accepted |

`resolvedOptions()` changes with it:

- `minimumFractionDigits` and `maximumFractionDigits` are missing where only significant digits count, as after
  `{ maximumSignificantDigits: 3 }`. A fraction digit option that does not count is not checked either.
- `Intl.PluralRules` also reports `roundingIncrement`, `roundingMode`, `roundingPriority` and `trailingZeroDisplay`, and under
  `notation: "compact"` the digits that notation uses.

**What could break:** a recorded number or plural category of these options, code that reads
`resolvedOptions().maximumFractionDigits` without checking that it is there, and a `NumberFormat` whose minimum of fraction
digits is above its maximum.

### 4.314 `Intl.NumberFormat` rounds a Number by its decimal digits

A Number was multiplied by a power of ten, rounded and divided again, which lost the last digits of long numbers and
overflowed for the largest ones. It is now rounded as a string of the same digits is, by
[ToRawFixed](https://tc39.es/ecma402/#sec-torawfixed) and [ToRawPrecision](https://tc39.es/ecma402/#sec-torawprecision):

| Options, in `en` | Value | 4.x / earlier 5.0 | 5.x |
| --- | --- | --- | --- |
| `{ style: "currency", currency: "USD" }` | 1100000.005 | `$1,100,000.00` | `$1,100,000.01` |
| `{ maximumFractionDigits: 2 }` | 1.00499999999999 | `1.01` | `1` |
| `{ roundingMode: "trunc", maximumFractionDigits: 0 }` | 999.9999999999999 | `1,000` | `999` |
| `{ roundingMode: "expand", maximumFractionDigits: 2 }` | 1.0000000000001 | `1` | `1.01` |
| `{ roundingMode: "ceil" }` | 5e-324 | `0` | `0.001` |
| `{ maximumSignificantDigits: 3 }` | `Number.MAX_VALUE` | `In,fin,ity` in 4.x, `In,g00,000` in earlier 5.0 | `180,000,…` |

`Number.prototype.toLocaleString` changes in the same way, and so does the category of `Intl.PluralRules`:
`new Intl.PluralRules("en", { maximumFractionDigits: 0, roundingMode: "trunc" }).select(1.99999999999999)` is `"one"` and was
`"other"`.

**What could break:** a recorded number, amount or plural category, under any `roundingMode`, of a Number with many digits
after the last one written, or of a large one half way between two results.

### 4.315 `Intl.DisplayNames` answers in the locale's language

`Intl.DisplayNames` had English names for scripts, calendars, date-time fields and currencies, and took those of languages
and regions from .NET, which often has them in their own language or in English. All of them are now CLDR 48's for the
locale:

| Locale, type and options | Code | 4.x / earlier 5.0 | 5.x |
| --- | --- | --- | --- |
| `de`, `language` | `fr` | `French` | `Französisch` |
| `ja`, `region` | `DE` | `Deutschland` | `ドイツ` |
| `ja`, `script` | `Cyrl` | `Cyrillic` | `キリル文字` |
| `de`, `currency` | `USD` | `USD` | `US-Dollar` |
| `de`, `calendar` | `buddhist` | `Buddhist Calendar` | `Buddhistischer Kalender` |
| `ja`, `dateTimeField` | `month` | `month` | `月` |
| `en`, `language` | `en-GB` | `English (United Kingdom)` | `British English` |
| `en`, `language`, `languageDisplay: "standard"` | `en-GB` | `English (United Kingdom)` | `English (United Kingdom)` |
| `en`, `region`, `style: "short"` | `US` | `United States` | `US` |
| `en`, `dateTimeField`, `style: "short"` | `year` | `year` | `yr.` |
| `en`, `calendar` | `islamic-civil` | `Islamic (civil) Calendar` | `Hijri Calendar (tabular, civil epoch)` |

- `languageDisplay` and `style` are followed; both were ignored.
- A code is canonicalized first, as the specification says, and it is the canonical code that comes back where there is no
  name: `of("xy")` is `"XY"` for a region, and `of("iw")` is `Hebrew`.
- A language tag has a name if all of its subtags do. .NET made one up for some that do not.
- `of()` without an argument is a `RangeError`, no longer a `TypeError`.
- `DefaultCldrProvider.GetCurrencyDisplayName` answers for every locale, no longer for English alone. A provider that
  overrides it still replaces the name.
- `Intl.supportedValuesOf("currency")` lists the 307 currencies that have a name, on every platform. It listed those of the
  regions .NET knows, about 150, without the ones no longer in use.
- CLDR's names are embedded as `DisplayNames.bin`, which adds 1.2 MB to the assembly.

**What could break:** recorded or compared names, above all outside English, and code that expects a code back as it was
written.

### 4.316 Names, conversions and errors of more built-ins are the specification's

Twelve reported differences are gone, with their relatives. What a script can see:

| Script | 4.x / earlier 5.0 | 5.x |
| --- | --- | --- |
| `f = () => {}; f.name`, with `f` undeclared, in sloppy code | `""` | `"f"` |
| ``tag`${log()}` `` with a `tag` that is not callable | `TypeError`, `log` is not called | `log` is called, then the `TypeError` |
| `Array.prototype.length = 0` | the elements stay | they are deleted, as from any array |
| `Array.prototype.at.call(o, -1)` for a typed array with a `length` of its own, or a length from 2^32 | another element, or `undefined` | the element at `length - 1` |
| `new Uint8Array(3).setFromHex("666f6f")`, also `setFromBase64` | inherits from the `Object` function | an ordinary object |
| `new Uint8Array(buffer, 2).toHex()`, also `toBase64` and a `subarray` | the bytes from the start of `buffer` | the bytes of the view |
| `"abc".startsWith("abc", Infinity)`, also a position from 2^32 | `true`, the position wraps around | `false`, it is the end of the string |
| `"abc".endsWith("abc", Infinity)`, also a position from 2^32 | `false`, the position wraps around | `true`, it is the end of the string |
| `new Uint8Array([7]).indexOf(7, 2 ** 31)`, also `includes` | found | `-1`, there is nothing left to search |
| `[].concat({ length: 2, 1: "x", [Symbol.isConcatSpreadable]: true })` | `undefined` at index 0 | a hole at index 0 |
| `[].concat(a, a)` with an `a.length` of 4e9 | an array of the wrong length | `RangeError` |
| `new BigInt(1)`, `Reflect.construct(BigInt, [1])` | a wrapper object | `TypeError`, before the value is converted |
| `Object.getOwnPropertyDescriptor(Object, "length").configurable` | `false` | `true` |
| `(async () => {}).constructor = 1` in strict code | assigned | `TypeError`, as the inherited `constructor` is read-only |
| `String.prototype.search.call(a, b)`, also `match` | converts `b`, then `a` | converts `a`, then `b` |
| `import(Symbol())`, `Promise.resolve(Symbol()).then(Math.abs)` | throws, out of the job queue in the second case | a rejected promise |
| `JSON.stringify([1], null, new Proxy(new Number(2), {}))` | `TypeError` | `[1]`, the proxy is no number |
| `JSON.stringify` of an object that contains itself | reads its keys or `length` again, then throws | throws first |
| `getTimeZoneTransition("next")` before the year 1, `("previous")` after 9999 | `null` | the first or the last transition .NET's data has |

- A class that is the default of a parameter or of a destructuring target has its name while its static fields and blocks run.
  The default of a parenthesized target, `[(f) = () => {}] = []`, is no longer named.
- `matchAll` takes a regular expression whose `Symbol.matchAll` is `undefined` as a string, `/b/g`, and not as its source.
- The number of captures that `Symbol.replace` and `Symbol.split` read from a script's own `exec`, and the lengths
  `%TypedArray%.from`, `flat` and `JSON.stringify` read, are no longer cut to 32 bits. `JSON.stringify` writes `[]` for a
  proxied array with a negative length.
- `includes` and `indexOf` of a sparse array answer for a start past its last element. They ended in an
  `IndexOutOfRangeException` of .NET, which a script cannot catch.
- `slice` and `substring` of a string take an end from 2^31 on as the end of the string on .NET Framework too, where they gave
  `""`.
- The last 99 nanoseconds before a time zone transition earlier than 1970 have the offset before it.

A host can see this:

- **Errors of callbacks.** A timer, event listener, `queueMicrotask`, `requestIdleCallback` or `PerformanceObserver` callback
  that is a built-in and fails in a conversion, such as `setTimeout(Math.abs, 0, Symbol())`, is reported to the
  `DiagnosticsSink`, and the queue goes on. Such an error came out of the call that pumped the queue. Without a sink it still
  does. In a promise job it is a rejection now, and an unhandled one is reported as such.
- **`ResultLimits`.** `JsonSerializer` and `JSON.stringify` check a container's depth, then for a cycle, and only then the number
  of properties, as `Engine.ConvertResult` does. `ConvertResult` refuses a proxied array of 2^32 elements or more with
  `ResultLimit.PropertyCount`, where it returned an empty array.
- **Host array-likes.** For a cycle, `Length` and `GetOwnPropertyKeys` are called once less.
- **Host objects that are equal.** `JSON.stringify`, `join` and `toLocaleString` find a cycle of CLR objects by reference. An
  object inside another that its `Equals` takes for equal, such as two entities with the same id, was refused as a cycle, or
  left out by the last two.
- **`MaxArraySize`.** An array that grows element by element, as with `push`, reaches the limit. It was refused as soon as its store,
  which doubles, would have passed it: at the 513th element with a limit of 1000.
- **`TypeConverter.ToIntegerOrInfinity`** gives 0 for a number between -1 and 0, where it gave -0. So does `Atomics.store`.
- **Time zones.** `DefaultTimeZoneProvider` reads offsets no closer than a day to the ends of .NET's range. Offsets on 0001-01-01
  and 9999-12-31, and beyond, can differ: `Australia/Sydney` keeps `+11:00` to the end of 9999 on .NET 11. A provider of your
  own is not affected.

**What could break:** a script that calls `new BigInt(x)` and needs the wrapper object (use `Object(BigInt(x))`), one that tests a
function's `name` for `""`, a test that recorded the order of conversions or of Proxy traps, and a host that catches the error of
a callback around `ProcessTasks` although it has a `DiagnosticsSink`.

([#5002](https://github.com/sebastienros/jint/pull/5002), [#5003](https://github.com/sebastienros/jint/pull/5003),
[#5004](https://github.com/sebastienros/jint/pull/5004), [#5007](https://github.com/sebastienros/jint/pull/5007),
[#5009](https://github.com/sebastienros/jint/pull/5009), [#5022](https://github.com/sebastienros/jint/pull/5022),
[#5028](https://github.com/sebastienros/jint/pull/5028), [#5031](https://github.com/sebastienros/jint/pull/5031),
[#5036](https://github.com/sebastienros/jint/pull/5036), [#5037](https://github.com/sebastienros/jint/pull/5037),
[#5038](https://github.com/sebastienros/jint/pull/5038), [#5042](https://github.com/sebastienros/jint/pull/5042))

### 4.317 A range of numbers is written as in browsers

`formatRange` and `formatRangeToParts` of `Intl.NumberFormat` wrote what the two ends share once for some currencies only,
and the separator of English in every language but Portuguese. The separator is now CLDR 48's for the locale, and what is
written once is what ICU, which browsers use, writes once:

| Locale and options | Range | 4.x / earlier 5.0 | 5.x |
| --- | --- | --- | --- |
| `en`, `{ style: "unit", unit: "meter" }` | 1, 2 | `1 m–2 m` | `1–2 m` |
| `en`, `{ notation: "compact", compactDisplay: "long" }` | 1000, 2000 | `1 thousand–2 thousand` | `1–2 thousand` |
| `en`, `{ notation: "compact" }` | 1000, 2000 | `1K–2K` | `1K – 2K` |
| `en-CA`, `USD` | 3, 5 | `$3.00 – $5.00` | `US$3.00–5.00` |
| `de`, `EUR` | 3, 5 | `3,00 – 5,00 €` | `3,00–5,00 €` |
| `en` | -2, -1 | `-2–-1` | `-2 – -1` |
| `ja` | 1, 2 | `1–2` | `1～2` |
| `es` | 1, 2 | `1–2` | `1-2` |
| `de` | 1, 1 | `~1` | `≈1` |

- The name of a unit or a currency is written once. A sign, a symbol, a percent sign and an abbreviation are written once if
  both ends have the same and it is longer than one character. Otherwise each end has its own, and the separator has spaces
  around it. An exponent is always written with each end.
- In `formatRangeToParts` what is written once has the `source` `"shared"`. It had the one of the end it was taken from.
- The sign of an approximate value stands where a minus sign would, `€ ~3` in Dutch, and not before everything.

**What could break:** recorded, compared or parsed ranges, and code that takes the currency of a range from the parts whose
`source` is `"startRange"`.

### 4.318 A parameter list with an initializer or a computed key does not see the body's declarations

Jint gave the parameters and the body one scope unless an initializer held a call, a function or an assignment. Any
other expression there could read, and some could write, what the body declares, and the `arguments` object was missing
where the body declared that name:

```js
var x = 1;
function f(a = x) { var x = 2; return a; }
f(); // 4.x / earlier 5.0: undefined    5.x: 1

function g(a = arguments.length) { let arguments; return a; }
g(); // 4.x / earlier 5.0: ReferenceError    5.x: 0
```

The same holds for a computed key in a destructuring parameter, and for a class expression in a default, whose field
initializers now read the outer binding. In sloppy code, a direct `eval` in the body of such a function declares its
`var`s in the body's scope, as [FunctionDeclarationInstantiation](https://tc39.es/ecma262/#sec-functiondeclarationinstantiation)
says, so `eval('var a')` beside a parameter `a = 1` makes a new, `undefined` binding. A constructor whose body has a
scope of its own also disposes its `using` declarations, which it skipped.

**What could break:** code that relied on a default reading the body's still `undefined` `var`. There is no switch back.

## 5. New in v5

Everything in the table below is opt-in: nothing in it is installed unless the host asks for it, so
none of it changes an engine that does not.

| Area | Enable with | Reference |
| --- | --- | --- |
| WHATWG web APIs — `console`, timers, `URL`, encoding, streams, `fetch`, storage, `WebSocket`, `EventSource`, crypto | `options.UseWebApis(...)` | [Web APIs](web-apis.md) |
| Web Workers, on a thread you supply; `WorkerType.Classic = 1` additionally identifies classic scripts supported by Browser's provider (`Module = 0` is unchanged) | `options.UseWebApis().UseWorkers(provider)`; Browser's default provider accepts classic and module dedicated workers and snapshots the browser's navigator languages | [Workers](web-apis/workers.md) |
| Node compatibility — the `process` shim, `node:` builtin modules | `options.UseNodeProcess()`, `options.UseNodeBuiltinModules()` | [Node compatibility](node-compatibility.md) |
| Script profiling — a sampling profiler writing [Firefox Profiler](https://profiler.firefox.com) profiles with script / built-in / host-interop frame categories, and an evented one writing speedscope profiles | `options.Profiling.Enabled = true` | [Profiling](profiling.md) |
| Statement-level code coverage | `options.Coverage.Enabled = true` | [Code coverage](code-coverage.md) |
| `NamedPropertyObject` — one base class for a host object projecting *named* properties, the string-keyed sibling of `ArrayLikeObject` | derive from it instead of overriding `GetOwnProperty` / `ProbeOwnProperty` / `GetOwnPropertyKeys` / `TryGetOwnPropertyValue` / `GetOwnProperties` by hand | [Advanced hosting](advanced-hosting.md) |
| Source-generated CLR interop for annotated types | `[JsAccessible]` on the type, plus one `JsAccessibleRegistration.RegisterAll()` call | [§5.1](#5-1-source-generated-clr-interop) |
| The three shipped locale-data providers are extensible — one datum is one override | derive from `DefaultCldrProvider` / `DefaultTimeZoneProvider` / `DefaultCalendarProvider` and assign the instance to the matching `Options` property | [5.2](#5-2-changing-one-locale-datum-is-one-override-3335) |
| Writable named projections, and named members on an `ArrayLikeObject` | `IsNameWritable` / `TrySetNamedValue` / `TryDeleteName`, and the same `NameCount` / `NameAt` / `TryGetNamedValue` triple on both classes | [§5.3](#5-3-host-objects-one-hook-set-for-named-properties-3338) |
| `HostFunction` — one base class for a host-defined callable, the function sibling of `ArrayLikeObject` and `NamedPropertyObject` | derive from it and override `Invoke` | [§5.5](#5-5-a-host-function-is-a-class-you-can-derive-3345) |
| Host-contract verification catches a value built for an engine another thread is using | `AppContext.SetSwitch("Jint.EnableHostContractVerification", true)` | [§5.6](#5-6-host-contract-verification-also-checks-thread-affinity-3332) |
| The source text a script or module was parsed from, read back through `engine.Advanced.TryGetSourceText(program, out var text)` | `options.RetainFunctionSourceText = true`, or the same setting on a preparation's parsing options | [§5.8](#5-8-a-host-thread-can-hand-the-engine-work-and-read-back-the-source-a-program-was-parsed-from-3587) |
| Structured `console` records — the method, the raw `JsValue` arguments, the group depth, and `console.trace`'s frames | override `ConsoleSink.Write(in ConsoleRecord)` instead of, or as well as, `Write(level, message)` | [Console and timers](web-apis/console-and-timers.md) |
| `ValueInspector.Describe(value)` — a bounded, getter-free `ValueDescription` of any `JsValue`, holding no `JsValue` and running no script | nothing, beyond acknowledging the preview diagnostic: `<NoWarn>$(NoWarn);JINT0002</NoWarn>` | [Errors and diagnostics](errors.md) |
| An API base URL, so a relative url in `fetch()` and `new Request()` resolves instead of throwing | `options.WebApi.Fetch.BaseUrl = new Uri("https://example.org/app/")` | [§5.10](#5-10-fetch-can-behave-as-a-document-s-fetch-3617) |
| A `Referer` header under a referrer policy, and an `Origin` header | `options.WebApi.Fetch.Referrer`, `.ReferrerPolicy`, `.Origin` | [§5.10](#5-10-fetch-can-behave-as-a-document-s-fetch-3617) |
| Cookies, in a jar the host owns, consulted per redirect hop under the request's `credentials` mode | `options.WebApi.Fetch.CookieJar = new CookieContainerCookieJar()` | [§5.10](#5-10-fetch-can-behave-as-a-document-s-fetch-3617) |
| Watching and intercepting every request, response and body chunk | `options.WebApi.Fetch.Observer = …`, plus `<NoWarn>$(NoWarn);JINT0002</NoWarn>` | [§5.10](#5-10-fetch-can-behave-as-a-document-s-fetch-3617) |
| Reading the body of the response an observer is answering, against a memory allowance you own, without the caller losing a byte | override `OnInterceptedResponseAsync` instead of `OnResponseAsync` | [§5.34](#5-34-a-fetch-observer-can-read-the-body-of-the-response-it-is-answering-3828) |
| When each hop went out and when its response headers came back, so a host can report a real time to first byte | `ObservedFetchResponse.Timing`, on the observer you already set | [§5.29](#5-29-an-observed-response-says-when-its-hop-went-out-and-when-its-headers-came-back-3701) |
| The Chrome DevTools Protocol over a WebSocket, so a debugging client can attach to an engine your host is already running | `dotnet add package Jint.DevTools`, then `options.UseDevTools()` | [Jint.DevTools](../packages/jint-devtools/index.md) |
| A headless browser — the native DOM under Jint, drivable by Puppeteer and Playwright, plus a `jint-browser` command line; same-origin frame modules now use document-local maps, and same-page messages identify their source window | `dotnet add package Jint.Browser`, or `dotnet tool install -g Jint.Browser.Tool` | [Jint.Browser](../packages/jint-browser/index.md) |
| A Model Context Protocol server over that browser, so an agent reads a page as its accessibility tree and clicks its way through it | `jint-browser mcp`, or `AddMcpServer().AddJintBrowser()` in a host of your own | [Jint.Browser.Mcp](../packages/jint-browser-mcp/index.md) |
| The names of the global `let`/`const`/`class` declarations, which `globalThis` does not carry | `engine.Advanced.GetGlobalLexicalNames()` | [§5.27](#5-27-a-host-can-list-the-global-lexical-bindings-3610) |
| The program a function value was parsed in, so a tooling protocol resolves its script by identity | `function.Program`, beside `FunctionDeclaration` | [§5.28](#5-28-a-function-value-names-the-program-it-was-parsed-in-3666) |
| `LazyJsString` — one base class for a host string whose text is expensive to produce | `class Field : LazyJsString { public Field(int len) : base(len) {} protected override string Materialize() => … }` | [Advanced hosting](advanced-hosting.md) |
| A synchronous, bounded callback in a host-created realm | `engine.Advanced.WithRealm(realm, action)` | [§5.33](#5-33-a-host-can-run-a-bounded-callback-in-one-of-its-realms-3917) |
| Web Locks — `navigator.locks`, in a lock space several engines can share | in `UseWebApis()` already; `options.UseWebLocks(manager)` names the shared space | [§5.37](#5-37-several-engines-can-share-one-lock-space-navigator-locks) |
| IndexedDB databases, transactions, indexes and cursors (.NET 8+) | `WebApiFeatures.IndexedDb` (`1 << 27`), opt-in; automatic in `Jint.Browser` with `BrowserOptions.MaxIndexedDbBytes` (50 MiB per origin) | [IndexedDB](web-apis/indexeddb.md) |
| Buffer-view construction mode | `value.IsLengthTrackingArrayBufferView()` | [§5.38](#5-38-reading-a-buffer-view-s-length-tracking-mode) |

The `LazyJsString` row is the only one that replaces an existing spelling rather than adding a capability, so it is
worth saying what happens to the old one. A lazy host string used to be written by deriving from `JsString`
and passing **`null`** to a constructor whose parameter is typed `string` — a suppression against a contract
that existed only in that class's `<remarks>` — and then overriding `ToString()`, `Length` and the indexer
and memoizing by hand in each host. **That still compiles and still works**, and Jint's own sliced and
concatenated strings are still built on it; nothing about `JsString(string)` changed. `LazyJsString` is the
supported spelling from v5 on: the length goes to the constructor and one `Materialize()` method replaces
the other three overrides, the base class memoizes it and seals `ToString()` so the memoization cannot be
bypassed, a `null` result is refused with a message that names the type instead of surfacing as a
`NullReferenceException` somewhere else, and host-contract verification checks the declared length against
the text that is eventually produced. Overriding the indexer is still worth doing when the backing store can
answer one character without decoding the whole value; overriding `Length` is not, since the constructor
takes it.

### 5.1 Source-generated CLR interop

Annotate a CLR type with `[JsAccessible]` and reference Jint's interop source generator, and its public
instance properties, fields and methods are reached through generated C# in your own assembly instead of
through reflection:

```csharp
[JsAccessible]
public sealed class Player
{
    public int Score { get; set; }
    public string Name { get; set; } = "";

    public JsValue Describe(JsValue prefix) => prefix + Name;
}

// once, during startup, before the first engine resolves a member of an annotated type
MyApp.JsAccessibleRegistration.RegisterAll();
```

`RegisterAll()` is generated into your assembly's root namespace, one per assembly, and is idempotent.
**Registration is explicit on purpose.** The generator does not use `[ModuleInitializer]`: that attribute
does not exist on `net472` or `netstandard2.0` without a polyfill you have no other reason to carry, and a
registration that happens because an assembly loaded is one you can neither see in a stack trace nor turn
off in a test.

**What it claims.** Two things, both narrow. The annotated members need no metadata a trimmer could remove,
and reading, writing or invoking one runs no reflection — on every target framework, including the ones
where Jint's run-time compiled lanes decline outright (`net472`, `netstandard2.0`, and anything without
dynamic code). **It is not an AOT claim**; section 6 is still the whole story there, and this changes
nothing in it.

**What it does not change.** Everything else. A generated member goes through the same property descriptor,
the same conversion, the same `Options.Interop.AllowWrite` check and the same execution-constraint boundary
as the reflected one it replaces, and behaves identically — which is asserted differentially, member shape by
member shape, in `Jint.Tests.PublicInterface/HostGeneratedInteropTests.cs`. One observable differs, and in
the generated form's favour: a generated method is a function object with its own `length`, where a reflected
one reports the arity it inherits from `Function.prototype`.

**What the generator declines**, leaving the member to resolve through reflection exactly as it did before
you annotated the type:

| shape | diagnostic | why |
| --- | --- | --- |
| an overloaded method name — counting a base type's and an implemented interface's | `JINT032` | overload resolution is what the reflected path exists for |
| a method parameter not typed `JsValue` | `JINT033` | its reflected binding is a conversion chain steered by engine options; reproducing it in emitted code is where a generated accessor stops being equivalent |
| an optional, `params`, `ref`/`out` parameter, a generic method, a `ref` return, a `static` method | `JINT033` | same, or the lane is an instance lane |
| a property with a non-public or `init` accessor, or a `ref` return | `JINT034` | reflection writes those and emitted C# cannot, so half a member would be worse than none |
| a member typed by a pointer or a ref struct | `JINT035` | emitted C# cannot name or box it |
| an indexer | `JINT036` | it is probed ahead of the declared members, so every name it answers for resolves through it |
| an `abstract`, `static`, generic, record or nested-private type, and any value type | `JINT030` | never the runtime type of a receiver, or unreachable from emitted code — and a value type's instance member would be written through a boxed copy |
| an annotated type where none of the above leaves anything | `JINT031` | the annotation registers nothing |

**Every one of those is now reported**, at `Info`, against the declaration that caused it — so annotating a
type tells you which of its members you did *not* buy the no-reflection claim for. A `static` property or
field, a `const`, and anything non-public are declined *silently*, because the default
`ObjectWrapperReported*BindingFlags` do not report them to script either and nothing was lost.

Promote whichever of them your build cares about in `.editorconfig`; there is no attribute property for it,
because whether a fallback is tolerable is a property of the build rather than of one annotated type:

```ini
[*.cs]
dotnet_diagnostic.JINT033.severity = error   # every method of mine must take the generated lane
dotnet_diagnostic.JINT032.severity = none    # ... but my overloads may stay reflected
```

**What still contains it.** `TypeResolver.MemberFilter`, `MemberNameCreator`, `MemberNameComparer` and
`Options.Interop.ObjectWrapperReported*BindingFlags` reach a generated member exactly as they reach a
reflected one: a member your filter hides stays hidden, a member your name creator renames answers only to
the new name, and flags that no longer report a member hide it from both. Installing one of them costs an
annotated type nothing but one reflected member lookup per member, after which reads, writes and calls run
through the generated code as before.

One shape stays reflected whatever you configure: an annotated type that also declares an **indexer**. An
indexer is probed before the member itself, and the generated accessors carry no such probe, so the whole
type keeps the reflection path — which is what makes its names resolve in the order an un-annotated type's
do.

**Nothing to install.** The generator ships inside the `Jint` package, under `analyzers/dotnet/cs`, so the
`PackageReference` you already have is the whole setup — annotate a type and `RegisterAll()` appears in your
assembly's root namespace. It needs a compiler at least as new as the **.NET 8 SDK**; on anything older the
compiler declines to load the analyzer (`CS9057`) and your call to `RegisterAll()` then fails to compile,
which is at least a failure you can see. It does nothing to a project that annotates nothing, and
`<PackageReference Include="Jint" ExcludeAssets="analyzers" />` keeps it out of your build entirely.

### 5.2 Changing one locale datum is one override ([#3335](https://github.com/sebastienros/jint/pull/3335))

`DefaultCldrProvider`, `DefaultTimeZoneProvider` and `DefaultCalendarProvider` were `sealed`, so a host that
disagreed with one currency name, one time zone alias or one calendar had to implement the whole interface —
19, 9 and 4 members — and hand-delegate every member it did not care about to the singleton. Miss one and the
engine silently loses a datum it used to have.

All three are now unsealed with `virtual` members, matching `DefaultTimeSystem`, which has always had that
shape. Nothing about an unconfigured engine changed: the `Options` properties still default to the same
`Instance` singletons, and `Options.Temporal.CalendarProvider` still recognizes that singleton by identity
and answers inline rather than going through the interface.

```c#
// 5.x — the other twenty members are inherited
sealed class MyCldr : DefaultCldrProvider
{
    public override string? GetCurrencyDisplayName(string locale, string code)
        => code == "EUR" ? "Space Credits" : base.GetCurrencyDisplayName(locale, code);
}

var engine = new Engine(options => options.Intl.CldrProvider = new MyCldr());
```

`ICldrProvider` is now twenty-one members and every one of them has a caller, so whatever a derived class
answers is what `Intl` shows — see [4.22](#4-22-intl-reads-the-cldr-provider-for-currency-symbols-and-week-info-3336)
and [4.29](#4-29-intl-reads-the-cldr-provider-for-date-names-and-numbering-system-digits-3354) for the two changes
that closed the gap, [4.47](#4-47-intl-datetimeformat-s-calendar-default-comes-from-the-cldr-provider-3457) and
[4.145](#4-145-icldrprovider-answers-the-hour-cycles-and-calendars-intl-locale-lists-4178) for the three members
added since, and section [2](#2-removed-api) for the two members that went instead of being wired.
On the calendar side, *correcting* a calendar Jint already knows is one override, while *adding* one it does
not know is three — `GetSupportedCalendars` and both conversions — per
[4.30](#4-30-a-calendar-icalendarprovider-claims-is-a-calendar-temporal-accepts-3355).

### 5.3 Host objects: one hook set for named properties ([#3338](https://github.com/sebastienros/jint/pull/3338))

`NamedPropertyObject` shipped read-only, which is not the shape the hosts it was designed for have: a
document, a content item and a settings bag are all written to as well as read. Such a host fell back to
raw `ObjectInstance` and six to nine hand-written overrides. It now declares writability the same way it
declares enumerability — per name, as an attribute — and the base class routes `[[Set]]` and `[[Delete]]`
to the host:

| hook | default | decides |
| --- | --- | --- |
| `NameCount` / `NameAt(int)` | *(abstract here, `0` on `ArrayLikeObject`)* | which names exist, and the enumeration order |
| `TryGetNamedValue(string, out JsValue)` | *(abstract here)* | the value; `false` is an authoritative own miss |
| `HasName(string)` | ask `TryGetNamedValue`, discard | existence, with no value produced |
| `IsNameEnumerable(string)` | `true` | the `enumerable` attribute |
| `IsNameWritable(string)` | `false` | the `writable` attribute **and** whether assignment routes to the host |
| `TrySetNamedValue(string, JsValue)` | refuses | one assignment |
| `TryDeleteName(string)` | refuses | one `delete` |

The last three are new, and their defaults are exactly the old behaviour, so **an existing subclass keeps
compiling and behaving**. The same eight are now published by `ArrayLikeObject` too, all `virtual` with
empty defaults ([§3.10](#3-10-arraylikeobject-seals-the-three-members-a-named-getter-used-to-override-3338)).

```c#
internal sealed class Document : NamedPropertyObject
{
    public override int NameCount => _names.Count;
    public override string NameAt(int index) => _names[index];
    public override bool TryGetNamedValue(string name, out JsValue value) => _values.TryGetValue(name, out value!);

    protected override bool IsNameWritable(string name) => !_computed.Contains(name);
    protected override bool TrySetNamedValue(string name, JsValue value) { Store(name, value); return true; }
    protected override bool TryDeleteName(string name) => Remove(name);
}
```

Four things worth knowing before writing one:

- **A `false` from `TrySetNamedValue` or `TryDeleteName` is a refusal, not an error.** It produces exactly
  what an ordinary non-writable or non-configurable property produces: a silent no-op (or `false` from
  `delete`) in sloppy mode, a `TypeError` in strict mode. Refuse rather than throw — a CLR exception
  crosses into script as a host error instead of the language's own.
- **`IsNameWritable` may answer `true` for a name the projection does not yet carry**, in which case an
  assignment *creates* it. That routing is WebIDL's named-property-setter shape: it runs ahead of the
  prototype chain, and only when the assignment's receiver is the object itself, so
  `Reflect.set(doc, k, v, other)` still defines on `other`.
- **`Object.defineProperty` on a projected name stays refused**, whether or not the name is writable. The
  projection owns all three attributes — `configurable: true` is forced by the `[[GetOwnProperty]]`
  invariants for a projection that may lose a name — so assignment, not `defineProperty`, is the write
  path.
- **The two halves of the writability declaration are checked.** Declaring a name writable without a
  `TrySetNamedValue` override, or overriding `TrySetNamedValue` without ever overriding `IsNameWritable`,
  is reported by host-contract verification (`AppContext.SetSwitch("Jint.EnableHostContractVerification",
  true)`), as is a `TryDeleteName` that answered `true` for a name the projection still carries. Overriding
  `TryDeleteName` alone is *not* a mistake: deletion is governed by `configurable`, which a projected name
  always reports `true`, so a read-only-but-removable projection is an ordinary shape.

### 5.4 Every error constructor is reachable from host code ([#3337](https://github.com/sebastienros/jint/pull/3337))

`Engine.Intrinsics` exposed `Error` and `TypeError` and kept the other five `internal`, so a host
function could not raise the error the specification would raise — a `RangeError` for an
out-of-range argument being the common case. All seven are now `public`; nothing else changed and
nothing was removed.

```c#
throw new JavaScriptException(engine.Intrinsics.RangeError, $"index {index} is out of range");
```

Additive, so no migration is required. If you reached one through the global instead, that keeps
working and can now be written directly:

```c#
// before
var rangeError = (ErrorConstructor) engine.GetValue("RangeError");
// after
var rangeError = engine.Intrinsics.RangeError;
```

The CLR name of `%URIError%` is `Intrinsics.UriError`; script still sees `URIError`. See [Raising an
error from host code](errors.md).
### 5.5 A host function is a class you can derive ([#3345](https://github.com/sebastienros/jint/pull/3345))

Until v5 there was exactly one host-writable *plain* callable: `ClrFunction`, which is `sealed` and takes
its body as a delegate. (`Constructor` was derivable, but its `Call` throws *"requires 'new'"* unless the
subclass overrides it too, so it is the wrong base for something that is not a constructor.) `Function`
looked like the other option — it is `public abstract` with a `protected abstract Call` — but its only
accessible constructor asked for a `Realm`, and nothing public returns one, so nobody could derive it
from outside Jint ([§3.10](#3-12-the-five-members-that-took-a-realm-take-an-engine-or-are-gone-3345)).
A host whose callable had state, or was one member of a family sharing a base, had to close over that state
in a lambda.

`HostFunction` is that class. It follows the shape `ArrayLikeObject` and `NamedPropertyObject` established:
one abstract member, everything derived from it sealed.

```c#
public sealed class Translate : HostFunction
{
    private readonly ILocalizer _localizer;

    public Translate(Engine engine, ILocalizer localizer) : base(engine, "t", length: 1)
        => _localizer = localizer;

    protected override JsValue Invoke(JsValue thisObject, JsValue[] arguments)
        => new JsString(_localizer[TypeConverter.ToString(arguments.At(0))]);
}

engine.SetValue("t", new Translate(engine, localizer));
```

Script sees an ordinary built-in function: `typeof` is `"function"`, it inherits from `Function.prototype`
(so `call`, `apply` and `bind` work and `instanceof Function` is `true`), and it carries own `name` and
`length` properties with the attributes
[§10.3](https://tc39.es/ecma262/#sec-built-in-function-objects) gives a built-in —
`{ writable: false, enumerable: false, configurable: true }`. (`ClrFunction` makes `length`
non-configurable by default and takes a `lengthFlags` argument to change it; the new class simply follows
the specification, because it has no compatibility to keep.)

Four things decided deliberately:

- **`Call` is sealed.** The body is `Invoke`, and the base owns what surrounds it — today, routing a CLR
  exception that escapes the body through `Options.Interop.ExceptionHandler` exactly as `ClrFunction` does,
  so which of the two spellings a host chose is not observable from script. A `Call` a subclass could
  override would make that a per-subclass responsibility.
- **It is not a constructor.** `new hostFunction()` raises a `TypeError`, which is what the specification
  says for a built-in with no `[[Construct]]`. A host that wants `new` derives from `Constructor` instead,
  which is the same deal for the other half: supply `Construct`, the base supplies the rest. (`Constructor`
  had a defect of its own, fixed here — see
  [§4.18](#4-18-a-host-constructor-is-now-a-function-3345).)
- **The `arguments` array is borrowed.** The engine pools it and may hand the same instance to the next
  call, so copy anything that must outlive the call. Reading it during the call is always safe.
- **It belongs to the engine's principal realm**, the rule `ClrFunction` already follows, so a host
  function built after a `ShadowRealm` exists still inherits from the `Function.prototype` the surrounding
  script can reach.

Reach for `ClrFunction` when the body is a lambda, and for `HostFunction` when the callable has state,
wants a name a stack trace can show, or belongs to a family that shares a base.

### 5.6 Host-contract verification also checks thread affinity ([#3332](https://github.com/sebastienros/jint/issues/3332))

Jint guards *operations* against concurrent use and does not guard *value construction*. `Engine.Evaluate`,
`JsValue.FromObject`, `JsonSerializer.Serialize` and `JsonParser.Parse` all reject a second thread while the
engine is in use; `JsObject.Create`, `JsObject.CreateFromEntries` and the `JsArray` constructors — the ones
The [Advanced hosting](advanced-hosting.md) guide recommends in preference to subclassing `ObjectInstance` — build the value
anyway. They are per-object APIs on a bulk path, so an always-on claim there would be paid by every host that
never got this wrong.

That line has not moved, and construction stays as cheap as it was. What is new is that the violation is now
*visible*: with host-contract verification on, an engine-affine object built on one thread while a different
thread is inside that engine throws `InvalidOperationException` naming the type, at the point of construction:

```csharp
// once, before the first use of any Jint type — a [ModuleInitializer] in the test assembly is the usual place
AppContext.SetSwitch("Jint.EnableHostContractVerification", true);
```

The check is the narrowest question with no false positives — *another thread owns this engine right now, and
it is not me*. An **idle** engine answers no, so a host preparing values between turns, or building them
before handing an engine out of a pool, is never flagged. It costs a production build nothing: the gate is a
`static readonly bool` read once at type initialization, so the JIT folds the check and the branch out of a
process that never set the switch.

This is worth turning on precisely because the failure it catches is not local. An object built for an engine
another thread is using does not fail where it was built; it fails later, somewhere else, as a torn shape
table or a lost property, and the host sees a nondeterministic script result.

### 5.7 A host can read back the configuration of an engine it was handed ([#3360](https://github.com/sebastienros/jint/issues/3360))

`Engine.Options` was internal, so a component handed nothing but an `Engine` had no supported way to answer
"what is this engine allowed to do". It is now a public get-only property returning the frozen instance.

```csharp
static void Audit(Engine engine)
{
    if (engine.Options.Interop.Enabled && engine.Options.Interop.AllowWrite)
    {
        throw new InvalidOperationException("this engine may write to host objects");
    }
}
```

What it answers is what the engine actually runs under, which is not always what the host declared:

| built by | what `engine.Options` is |
| --- | --- |
| `new Engine(options)` | that very instance — reference-equal to the object the host still holds |
| `new Engine(options => …)` | a fresh instance per engine, carrying what the callback wrote |
| `new Engine()` | one process-wide instance of the defaults, shared by every engine built that way |
| `options.ForUntrustedCode(…)` | the engine's **private hardened copy**, so the grants the profile revoked read back revoked while the host's own object still reads back as the host wrote it |

`Engine.WebApi.Enable` replaces the instance with a copy owning its own web-API subtree
([§4.21](#4-21-webapi-enable-s-callback-configures-one-engine-not-every-engine-3359)), so read the property again
after that call rather than caching the reference across one.

**It is a read, not a second configuration channel.** The options are frozen once an engine has read them
([§4.16](#4-16-options-is-configuration-until-an-engine-reads-it-and-frozen-afterwards-3327)), so every setter
and every registry reached through this property throws — including the two that used not to
([§4.41](#4-41-two-holes-in-the-freeze-closed-3360)). What the freeze covers is the settings, not the objects
they name: a `TypeResolver`, a `CultureInfo`, a module loader, a provider or an `HttpClient` read back here is
still the host's own mutable object, exactly as it was before it was handed to Jint.

### 5.8 A host thread can hand the engine work, and read back the source a program was parsed from ([#3587](https://github.com/sebastienros/jint/pull/3587))

Two additions, both for a host driving one engine from a thread of its own.

`engine.Tasks.Post(action)` is the one entry a thread that does **not** own the engine may call. It queues the
callback as an ordinary event-loop job and wakes a pump parked in `WaitForScheduledWork`, so the action runs on
the engine's own thread:

```csharp
// any thread: accepted rather than refused as concurrent use
engine.Tasks.Post(() => engine.Invoke("onMessage", payload));

// the engine's thread
while (!token.IsCancellationRequested)
{
    engine.Tasks.WaitForScheduledWork(TimeSpan.FromMilliseconds(50), token);
    engine.Tasks.ProcessTasks();
}
```

A posted job is a job like any other: it runs behind what is already queued, an exception it throws erupts out
of the pump, and it belongs to the evaluation cycle it was posted in — so a `RestoreGlobalSnapshot` in between
drops it. A turn is not a run, so execution constraints are not re-armed for it
([§4.7](#4-7-concurrent-engine-use-is-rejected-3035) describes the ownership rule it is the exception to).

`engine.Advanced.TryGetSourceText(program, out var text)` answers with the string a script or module was parsed
from, keyed by the `Program` node `DebugHandler.BeforeEvaluate` hands over. It is opt-in through the switch
`Function.prototype.toString` already uses — `Options.RetainFunctionSourceText`, or the
`RetainFunctionSourceText` of the parsing options a prepared program was prepared with — and answers `false`
when that parse did not retain. The text is the host's own string, not a copy, so a node's location indexes
into it directly, and the answer does not depend on the engine asked: one `Prepared<Script>` shared by many
engines reads back the same text on all of them.

### 5.9 A debugger can ask where the engine will stop ([#3614](https://github.com/sebastienros/jint/pull/3614))

A breakpoint matches a step-eligible node's *exact* start position, and a debugger front end sets one by line
with `columnNumber: 0`. So an indented statement was never hit, and nothing in the API said which positions
would have been. `DebugHandler.GetStepLocations(program)` answers with all of them, ordered by line, then
column, then kind:

```csharp
var prepared = Engine.PrepareScript(source, "app.js");

// what a debugger would stop at, e.g. for Debugger.getPossibleBreakpoints
var locations = DebugHandler.GetStepLocations(prepared.Program);

// what "a breakpoint on line 12" actually resolves to
var snapped = DebugHandler.FindStepLocation(prepared.Program, line: 12, column: 0);
if (snapped is { } location)
{
    var target = location.ToBreakLocation();
    engine.Debugger.BreakPoints.Set(new BreakPoint(target.Source, target.Line, target.Column));
}
```

A `StepLocation` carries `Source`, a 1-based `Line`, a 0-based `Column` and a `StepLocationKind` —
`Statement`, `Return` for the implicit return point at the end of a function body, or `DebuggerStatement`. The
set is what the `Step` and `Break` events report for a run that takes every branch: every statement except a
block, a loop's `test` and `update`, a `for`-`in`/`of` binding target, an arrow's expression body, and each
function's return point. Two things it deliberately does not report: a `call` location, which the Chrome
DevTools Protocol also defines but Jint's step lane never pauses on, and anything inside `eval`, which is a
program of its own. A range overload, `GetStepLocations(program, startLine, startColumn, endLine, endColumn)`,
filters the same list. All three are `static`: the walk reads nothing from an engine, so a host can ask about
a prepared program before anything runs it.

Alongside it, a class field initializer and a class static block now report their real source positions when
the debugger steps onto them or through their return point. The nodes the engine synthesizes for both carried
no location at all, so both used to pause at line 0 with no source file — a position no editor can open.

### 5.10 `fetch` can behave as a document's fetch ([#3617](https://github.com/sebastienros/jint/pull/3617))

Five settings under `Options.WebApi.Fetch`, all absent by default. An engine whose host sets none of
them behaves exactly as it did.

```csharp
var jar = new CookieContainerCookieJar();

var engine = new Engine(options => options.UseFetch(fetch =>
{
    fetch.BaseUrl = new Uri("https://example.org/app/page.html");
    fetch.Referrer = new Uri("https://example.org/app/page.html");
    fetch.ReferrerPolicy = ReferrerPolicy.StrictOriginWhenCrossOrigin; // the default
    fetch.Origin = "https://example.org";
    fetch.CookieJar = jar;
}));

engine.Evaluate("fetch('/api/items')"); // resolves against BaseUrl instead of throwing
```

`BaseUrl` is the API base URL the standard resolves a relative input against; without one a relative
url is still the `TypeError` it always was. `Referrer` and `ReferrerPolicy` implement
[determine request's referrer](https://fetch.spec.whatwg.org/#determine-requests-referrer), and
`Origin` appends the `Origin` header to a request whose method is neither `GET` nor `HEAD`; both are
re-decided against each redirect hop's own URL, so a chain that leaves the referrer's origin — or
downgrades to `http` — narrows the header from that hop on.

`CookieJar` is consulted per hop, under the request's `credentials` mode: `omit` never sends or
stores, `same-origin` only while the hop is same origin with `Origin` (or `BaseUrl`'s origin), and
`include` always. `CookieContainerCookieJar` is the in-box implementation; **one jar is one cookie
partition**, so give each tenant, session or page its own. `Set-Cookie` is parsed by Jint rather
than by `System.Net.CookieContainer`, so `__Secure-` and `__Host-` are enforced. The
`HttpClientHandler` still has `UseCookies = false`: cookies exist only where a jar was given.

`Observer` is the seam a protocol layer rides — `OnRequestAsync` (which may fulfil, fail or rewrite
a hop), `OnResponse`, `OnData`, `OnCompleted`, `OnFailed`. **Its callbacks run on transport threads
and must never touch the `Engine`**, which is why nothing they are handed is a `JsValue`. It is a
preview surface: `<NoWarn>$(NoWarn);JINT0002</NoWarn>`, or a `#pragma` at the call site.

**`Request` gains three members**, which feature detection can now see: `referrer`,
`referrerPolicy` and `credentials`. They are read from `RequestInit` and **validated**, so
`new Request(url, { credentials: "nonsense" })` is a `TypeError` where it used to be ignored.
`mode`, `cache`, `integrity`, `keepalive` and `priority` are still accepted and ignored.

### 5.11 A debugger can evaluate in any call frame ([#3622](https://github.com/sebastienros/jint/pull/3622))

`DebugHandler.Evaluate` ran in the innermost frame and only there, so selecting a frame in a call-stack pane
changed what a debugger *displayed* and nothing about what a watch expression or a console input resolved
against. Both spellings now take the frame:

```csharp
engine.Debugger.Break += (sender, info) =>
{
    var caller = info.CallStack[1];

    // reads and writes the caller's bindings, not the innermost frame's
    var value = engine.Debugger.Evaluate("shadowed", caller);
    engine.Debugger.Evaluate("shadowed = 'patched'", caller);

    // the same, with a prepared expression a front end caches across stops
    engine.Debugger.Evaluate(prepared, caller);

    return StepMode.None;
};
```

The frame's own scope chain is what resolves, so `this`, `arguments` and any binding the innermost frame
shadows are the frame's; the last frame is the global (or module) one, which is what a protocol's plain
`Runtime.evaluate` uses while a page is paused. Passing `info.CurrentCallFrame` is exactly the frameless
overload. `CallFrame.Index` names a frame's position, counting from zero at the innermost.

A frame belongs to the pause it was taken in. One kept past the `Break`, `Step` or `ExceptionThrown` handler
that produced it names environments the engine has since left, and so does one from another engine; both are
refused with `InvalidOperationException` rather than evaluated against.

### 5.12 A debugger can stop where an exception is thrown ([#3623](https://github.com/sebastienros/jint/pull/3623))

`DebugHandler.ExceptionThrown` reported a throw after the fact, with nothing a host could do about it but
take notes: by the time a handler could act the engine was already unwinding. `DebugHandler.PauseOnExceptions`
stops it at the throw instead:

```csharp
engine.Debugger.PauseOnExceptions = ExceptionPauseMode.Uncaught; // or Caught or All; None is the default

engine.Debugger.Break += (sender, info) =>
{
    if (info.PauseType == PauseType.Exception)
    {
        var thrown = info.ThrownValue;        // the value itself, unwrapped
        var uncaught = info.IsUncaught;
        var where = info.CallStack[0];        // the frame that threw, still standing
        var local = engine.Debugger.Evaluate("someLocal", where);
    }

    return StepMode.None;
};
```

The stop happens before anything unwinds, so the throwing frame's scopes, `this` and bindings all answer, and
it happens **once** per throw however many frames it goes on to unwind through. It raises `Break` with the new
`PauseType.Exception`; `DebugInformation.CurrentNode` is `null` there, as it already is at a return point.

`Uncaught` means no `catch` clause is executing anywhere on the stack — a `finally`-only `try` does not count,
a `catch` in a calling function does. Two boundaries end that search, because a throw crossing either stops
being an exception: a **host entry**, whose caller receives a `JavaScriptException` instead, and an **async
function body**, whose throw becomes a rejection of its own promise. So `async function f() { throw x; }`
called inside `try { f(); } catch {}` is reported uncaught, which is what a user asking to stop on uncaught
exceptions means by it. A rejection with no throw behind it — `Promise.reject(x)` — never stops the engine.

`ExceptionThrown` is unchanged: it still fires for every throw whatever the mode is, once per throw (see
[4.112](#4-112-exceptionthrown-fires-once-per-throw-not-once-per-frame-it-unwinds-through-3624)).
`ExceptionPauseMode.None`, the default, leaves the engine byte-identical to before.

### 5.13 `XMLHttpRequest`, opt-in and without a network grant of its own ([#3626](https://github.com/sebastienros/jint/pull/3626))

`XMLHttpRequest` is behind a feature flag of its own, so an engine that does not name it is unchanged, and
it is not a network grant — turn one on beside it:

```csharp
var engine = new Engine(options => options
    .UseFetch()                    // the network grant
    .UseXmlHttpRequest(net =>      // the interface, plus the settings it shares with fetch
    {
        net.BaseUrl = new Uri("https://api.example.org/");
    }));
```

`WebApiFeatures.XmlHttpRequest` installs `XMLHttpRequest`, `XMLHttpRequestUpload`,
`XMLHttpRequestEventTarget` and `ProgressEvent`, and brings the fetch object model (`Headers`,
`Request`, `Response`, `Blob`) with it. **It is not a network grant**: without
`WebApiFeatures.Fetch`, an `Options.WebApi.Fetch.HttpClient` or an `HttpClientFactory`, `send()`
fails the way a `fetch` your policy refused does — an `error` event asynchronously, a
`NetworkError` `DOMException` synchronously. It is never part of `WebApiFeatures.Default`.

Everything else it answers to is `Options.WebApi.Fetch`: `AllowedSchemes`, `UrlFilter`,
`MaxRedirects`, `MaxResponseBytes`, `Timeout`, `MaxConcurrentRequests` (counted separately from the
fetches in flight), `BaseUrl` for a relative `open()`, and `CookieJar`, which `withCredentials = true`
is what selects.

**`open(method, url, false)` is supported and blocks the calling thread.** The wait is on the HTTP
transport, which never touches the engine, so it needs no `ProcessTasks` and cannot deadlock with a
host loop; it holds the thread for as long as `Options.WebApi.Fetch.Timeout` and the request's own
`timeout` allow, both enforced CLR-side.

**An asynchronous request's own `timeout` is a task on the event loop**
([#3627](https://github.com/sebastienros/jint/issues/3627)), the lane `setTimeout` rides, so it
fires only when the loop gets a turn and never inside a long-running one — which is what
`xhr/xhr-timeout-longtask.any.js` requires of it. An engine nobody pumps therefore never fires
one; `Options.WebApi.Fetch.Timeout` stays CLR-side and is what bounds such an engine's socket.
The request's own `timeout` is measured on `Options.WebApi.Timers.TimeProvider`, as every timer is.

`Options.WebApi.Xhr.DocumentParser` is the one new options group: a
`Func<Engine, string, string, JsValue?>` handed the engine, the decoded body and the final MIME
type's essence, for an HTML or XML response only. Without it `responseXML` and `responseType = "document"`
answer `null`, because Jint parses no markup.

### 5.14 A console sink can ask where each message was logged from ([#3635](https://github.com/sebastienros/jint/pull/3635))

`ConsoleRecord.StackTrace` used to carry frames for `console.trace` and nothing else. A sink that overrides
the new `ConsoleSink.WantsStackTrace` and answers `true` now gets them for every method:

```csharp
sealed class AnchoringSink : ConsoleSink
{
    public override bool WantsStackTrace => true;

    public override void Write(in ConsoleRecord record)
    {
        var site = record.StackTrace?[0];   // innermost frame: FunctionName, Source, Line, Column
        // ...
    }

    public override void Write(ConsoleLogLevel level, string message) { }
}
```

The frames start at the call site — the console method's own frame is left out — and a method that prints
nothing, such as `groupEnd`, carries them too. **A sink that does not override it is unchanged**, and pays
nothing: the capture is a call-stack walk per record, so it happens only when a sink says it reads the
result. The property is read once per record, so a sink may answer differently from one call to the next.

### 5.15 A described function can carry its source instead of a label ([#3635](https://github.com/sebastienros/jint/pull/3635))

`ValueInspector` describes a function as `ƒ name()`, which is what a console prints and what a debugger
protocol's client cannot parse: the front end reads that field as `Function.prototype.toString` output.
`ValueInspectorOptions.FunctionSourceText` asks for that instead:

```csharp
var described = ValueInspector.Describe(value, new ValueInspectorOptions { FunctionSourceText = true });
// "function computeTotal(items) { … }", or "function max() { [native code] }"
```

The declaration when `Options.RetainFunctionSourceText` kept it, and the `[native code]` placeholder
otherwise — the same two answers `Function.prototype.toString` gives, minus the two things a describing path
may not do: it neither calls the host's `Options.Host.FunctionToStringHandler` nor coerces a `name` a script
replaced with an accessor. **The default is unchanged**, so a caller that does not name the option gets the
label it always did.

### 5.16 `EngineTargetOptions.Url` accepts a path and publishes a URL ([#3640](https://github.com/sebastienros/jint/pull/3640))

`Jint.DevTools` publishes a script's source name as a URL, and a name that *is* an absolute filesystem path
becomes a `file://` one — otherwise Chrome's navigator has no origin to group it under and files it under
"(no domain)" with the whole path for a name. `EngineTargetOptions.Url` goes through the same mapping, so a
host that names its target after the file it runs writes the path and gets one URL in both documents:

```csharp
new EngineTargetOptions { Url = Path.GetFullPath("app.js") }   // /json/list says file:///…/app.js
```

**The engine's own source names are untouched.** They are what `Error.prototype.stack` prints and what
`Options.Interop.BuildCallStackHandler` is handed, and they stay exactly what the host passed;
`Debugger.setBreakpointByUrl` accepts either form. A `Url` that is not a path — `jint://repl`,
`https://…`, the empty string — is unchanged.

### 5.17 A frame, a profile frame and a coverage source name the program they belong to ([#3632](https://github.com/sebastienros/jint/issues/3632))

A `SourceLocation` carries a source *name*, which cannot tell two parses apart
([4.111](#4-111-a-coverage-source-is-one-parse-not-one-name-3632) is the same problem seen from the coverage
side). Three types now carry the program itself — the same reference `DebugHandler.BeforeEvaluate` hands over
and `Engine.Advanced.TryGetSourceText` is keyed by:

```csharp
CallFrame frame = information.CallStack[0];
Program? running = frame.Program;                       // the program this frame executes
Program? declared = profile.Frames[0].Program;          // where a profiled function was parsed
Program? covered = report.Sources[0].Program;           // which parse a coverage source is of
```

All three are `null` for code the engine reached another way — `eval` and the `Function` constructor are
programs no execution context names, and a built-in or host callable has no source at all — rather than
being attributed to whichever script was running. A profile a host keeps now retains the abstract syntax
trees it names, which is worth knowing if it keeps many of them.

### 5.18 A sampled profile is readable, not only writable ([#3630](https://github.com/sebastienros/jint/issues/3630))

`SampledProfile` published a Firefox Profiler document and nothing else, so a host rendering its own view —
or speaking a protocol of its own — had to write that JSON and parse it back. Its four tables are now public,
in the same shape the document is built from:

```csharp
foreach (var sample in profile.Samples)          // when it was taken, and which stack
{
    for (var node = sample.Stack; node >= 0; node = profile.Stacks[node].Parent)
    {
        var frame = profile.Frames[profile.Stacks[node].Frame];   // executing line/column, and a category
        var function = profile.Functions[frame.Function];         // name, file, declaration, Program
    }
}
```

`ProfileFrameCategory` becomes public with them, and `SampledProfileFrame`, `SampledProfileStack` and
`SampledProfileSample` are new. All of it is in the same preview area the sampler already was, so it carries
`JINT0002`; a table is a view over what the session recorded rather than a copy, so reading one costs nothing
until a row is asked for. Nothing that existed changed.

### 5.19 A debugger can stop on caught exceptions, and decline a pause without cancelling a step ([#3631](https://github.com/sebastienros/jint/issues/3631))

A tool's "pause on exceptions" control has four states and `ExceptionPauseMode` had three, so a host wanting
the fourth asked for `All` and dropped the uncaught half in its own handler — and the only way a handler can
decline a pause is to return a `StepMode`, whose value *is* the next step mode. Declining therefore cancelled
a step the host had armed. Both halves are closed:

```csharp
engine.Debugger.PauseOnExceptions = ExceptionPauseMode.Caught;   // the complement of Uncaught

engine.Debugger.Break += (sender, info) => info.PauseType == PauseType.Exception
    ? StepMode.Unchanged                                          // not this one; leave the mode alone
    : StepMode.Into;
```

`ExceptionPauseMode.Caught` stops only where a `catch` clause on the stack will land, decided at the throw —
so the engine never raises a pause the handler would have to skip. `StepMode.Unchanged` is the general form:
every other member sets the mode, and this one keeps it. As an engine's initial mode
(`Options.Debugger.InitialStepMode`) it means `None`, there being no mode yet to keep.

Both are new members of existing enums, so nothing that compiled stops compiling — but a `switch` *expression*
over either that listed every member and had no discard arm will now warn that it is not exhaustive.

### 5.20 A script can watch the performance timeline as it fills ([#3660](https://github.com/sebastienros/jint/pull/3660))

`WebApiFeatures.Performance` now installs `PerformanceObserver` and `PerformanceObserverEntryList` beside
`performance` and the entry interfaces. No new flag, and nothing changes for an engine that does not enable
the feature.

```js
new PerformanceObserver((list, observer, options) => {
  for (const entry of list.getEntries()) { console.log(entry.entryType, entry.name, entry.duration); }
  // options.droppedEntriesCount is present on the first callback only.
}).observe({ type: 'measure', buffered: true });
```

`observe({ entryTypes })` and `observe({ type, buffered })` are both supported and, as the standard says,
stack differently — an `entryTypes` call replaces the observer's whole options list, a `type` call appends to
it, and mixing the two on one observer is an `InvalidModificationError`. `takeRecords()`, `disconnect()` and
the static `PerformanceObserver.supportedEntryTypes` are all there; the last answers
`["mark", "measure"]`, which are the entry types an engine with no document to navigate can produce, so
`observe({ type: 'resource' })` registers nothing rather than throwing.

Two things an embedder has to know. **The callback is delivered on the event loop as a task**, exactly as a
timer handler is — `engine.Tasks.ProcessTasks()` is what runs it, and an engine nobody pumps never calls one.
Because it is a task and not a microtask, a promise reaction queued in the same turn as the entry runs first,
as it does in a browser. And **a `RestoreGlobalSnapshot` ends every registration**, the way it ends a global
`error` listener and for the same reason — a registered callback is a closure over the evaluation cycle that
has just been thrown away — while the performance entry buffer survives it, being data behind a restored
binding.

`DiagnosticCallbackSource` gains a `PerformanceObserver` member: a callback that throws is reported to
`Options.WebApi.Diagnostics.Sink` and the observers behind it are still delivered to, which is the
`"report"` exception behaviour the algorithm invokes it with.

### 5.21 A `Blob` can be read through the File API's reader ([#3660](https://github.com/sebastienros/jint/pull/3660))

`WebApiFeatures.Files` now installs `FileReader` beside `Blob`, `File` and `FormData`. No new flag.

```js
const reader = new FileReader();
reader.onload = () => console.log(reader.result);
reader.readAsDataURL(blob);
```

All four operations are there — `readAsArrayBuffer`, `readAsBinaryString`, `readAsText(blob, encoding?)`,
`readAsDataURL` — with `abort()`, `readyState` and its three constants, `result`, `error`, and the six
`ProgressEvent`s with their `on*` handler attributes. `readAsText` resolves its encoding the way the File API
says: the argument if it names one, otherwise the blob type's `charset` parameter, otherwise UTF-8 — and a
byte order mark overrides all three, which is the Encoding standard's *decode* rather than `TextDecoder`'s
BOM stripping.

Two things an embedder has to know. **A read is tasks on the event loop**, so `engine.Tasks.ProcessTasks()`
is what finishes one and a host that reads `result` without pumping gets `null`. There is no thread: a `Blob`
is bytes already in memory, so "reading" is the event sequence and nothing else. And **a
`RestoreGlobalSnapshot` drops a read in flight**, leaving its reader in `LOADING` — the contract every other
piece of pending work has across a restore.

`FileReaderSync` is not implemented, and is absent rather than throwing. It is
`[Exposed=(DedicatedWorker,SharedWorker)]` and exists to let a worker block its thread on I/O a window may
not block on; here it would be a second spelling of `blob.text()` and `blob.arrayBuffer()` whose only
distinguishing feature is being unavailable on the main thread.

### 5.22 A blob has a URL, and fetching one reaches no network ([#3660](https://github.com/sebastienros/jint/pull/3660))

An engine with both `WebApiFeatures.Url` and `WebApiFeatures.Files` — which `WebApiFeatures.Default` has —
now carries `URL.createObjectURL` and `URL.revokeObjectURL`, and a blob URL store behind them. They are
absent on an engine with only one of the two: neither half is any use without the other, and an absent member
is what feature detection expects to find.

```js
const url = URL.createObjectURL(new Blob(['bytes'], { type: 'text/plain' }));
const text = await (await fetch(url)).text();
URL.revokeObjectURL(url);
```

The URL reads `blob:null/<uuid>`, because an engine with no document has an opaque origin and `"null"` is
what one serializes to; a page in `Jint.Browser` has a real origin and puts it there.

**Fetching one reaches no network.** [Scheme fetch](https://fetch.spec.whatwg.org/#scheme-fetch) dispatches
on the URL's scheme, and the `blob` arm is answered from the engine's own store before `AllowedSchemes`, the
host's `UrlFilter`, the concurrency cap or an `HttpClient` is consulted — so `fetch` and `XMLHttpRequest`
both read a blob URL on an engine that has no network grant at all. Only `GET` is answered; a `Range` gets a
206 with a `Content-Range`.

Two consequences for a host. An entry **holds its blob strongly until it is revoked**, which is the trade the
API makes and why the standard's own note tells authors to revoke; a script that mints URLs in a loop and
never revokes grows the store, and no execution constraint describes that memory. And a
`RestoreGlobalSnapshot` **empties the store**, the way it empties the timer queue: the URLs were minted by
the cycle that has ended and their strings are unreachable once its globals are gone.

### 5.23 `addEventListener` implements DOM's default passive value ([#3692](https://github.com/sebastienros/jint/issues/3692))

[DOM's *default passive value*](https://dom.spec.whatwg.org/#default-passive-value) makes a `touchstart`,
`touchmove`, `wheel` or `mousewheel` listener passive when the target is a `Window`, a document, a document
element or a body element and the `passive` member was left out — so its `preventDefault()` does nothing.
`addEventListener` now applies that rule instead of defaulting `passive` to false unconditionally, and it
reads `{ passive: undefined }` as WebIDL does: the member does not exist, so the default applies rather than
`false`.

**Nothing changes for an engine without a DOM.** The rule is a conjunction, and the half that names the four
targets is answered by the host: an engine with no document has no `Window` and no body element, so every
target Jint ships answers false and every listener stays active exactly as before. `Jint.Browser` is what
answers otherwise, for its window, its `document`, its `documentElement` and its `body`.

### 5.24 A dispatch maintains DOM's current event for a `Window` global ([#3687](https://github.com/sebastienros/jint/issues/3687))

[DOM's *current event*](https://dom.spec.whatwg.org/#window-current-event) is what `window.event` answers: the
event a listener is running for, set before each invocation and restored after it — after a nested dispatch,
and after a listener that threw. It cannot be kept anywhere but in the dispatch, so the engine keeps it, and a
host with a document is what installs the `event` property that reads it.

**Nothing changes for an engine without a DOM.** The slot is maintained only for a global object a host has
declared to be a `Window`, which no engine the box ships is, so a dispatch on a stock engine reads one field
and writes none. There is no `window.event` global either way: the slot is DOM's, the property is HTML's, and
`Jint.Browser` is what puts the two together.

### 5.25 An event's initialized flag is real ([#3686](https://github.com/sebastienros/jint/issues/3686))

[DOM's *initialized flag*](https://dom.spec.whatwg.org/#initialized-flag) is what makes
`document.createEvent("Event")` undispatchable until `initEvent()` has named it: `dispatchEvent` throws an
`InvalidStateError` for an event whose flag is unset, and `initEvent` sets it. The flag used to be assumed
rather than stored, because the only algorithm that unsets it is `createEvent` and an engine with no document
has none.

**Nothing changes for an engine without a DOM.** Every event a constructor makes has the flag set, so the
guard can only fire for an event a host's own `createEvent` produced — `Jint.Browser`'s — and a re-entrant
dispatch still reports the message it always did.

### 5.26 Four packages of their own, outside the engine's contract ([#3575](https://github.com/sebastienros/jint/issues/3575))

Four new packages ship beside `Jint`, and nothing about them reaches an engine that does not reference one.
`Jint.DevTools` serves the Chrome DevTools Protocol for an engine your host is already running;
`Jint.Browser` adds the native `Jint.HtmlParser` DOM, a page runtime and the page-level protocol domains on top of it;
`Jint.Browser.Mcp` is a Model Context Protocol server over that, for an agent rather than a client; and
`Jint.Browser.Tool` is the `jint-browser` command line over both, installed rather than referenced. All four
are `net8.0` and later.

**There is nothing to migrate.** They are additive, they are separate packages, and they are outside the
engine's compatibility contract in the ordinary way — a package a project does not reference cannot break it.
Where they touch this document is the other direction: the engine seams they were built on are
[5.8](#5-8-a-host-thread-can-hand-the-engine-work-and-read-back-the-source-a-program-was-parsed-from-3587)
through [5.19](#5-19-a-debugger-can-stop-on-caught-exceptions-and-decline-a-pause-without-cancelling-a-step-3631),
and every one of them is public and usable without either package — which is the point of them being seams
rather than internals. The one member of theirs this document records is
[5.16](#5-16-enginetargetoptions-url-accepts-a-path-and-publishes-a-url-3640), which is here because it changed
after the package's first release rather than because the package is in scope.

The reference material is the package documentation: what they do, what a page can and
cannot do, the per-page budgets and how much of it is measured rather than claimed are in
[Jint.DevTools](../packages/jint-devtools/index.md) and
[Jint.Browser](../packages/jint-browser/index.md), and
[`docs/releases/headless-browser.md`](https://github.com/sebastienros/jint/blob/main/docs/releases/headless-browser.md)
is the same thing package by package.

### 5.27 A host can list the global lexical bindings ([#3610](https://github.com/sebastienros/jint/issues/3610))

`let`, `const` and `class` declared at the top level of a script are bindings of the global *environment
record*, which the specification keeps beside the global object rather than on it — so nothing a host could
enumerate saw them. `engine.Diagnostics.GetMemoryReport().LexicalGlobalBindingCount` answered how many there
were and nothing else.

```csharp
var engine = new Engine();
engine.Execute("var v = 1; function f() {} let a; const b = 2; class C {}");

// The var and the function declaration, and neither of the three lexical bindings.
engine.Evaluate("Object.getOwnPropertyNames(globalThis)");

// The three, in declaration order, and no var and no function.
IReadOnlyList<string> names = engine.Advanced.GetGlobalLexicalNames();   // [ "a", "b", "C" ]
```

Names only — read a value with `engine.Evaluate(name)` — and a fresh list per call, so a declaration made
afterwards does not change one already handed out. A binding still in its temporal dead zone is named too.
`Jint.DevTools` answers `Runtime.globalLexicalScopeNames` over it, which is the console completion list in
Chrome's front end; that command was `-32601` before.

### 5.28 A function value names the program it was parsed in ([#3666](https://github.com/sebastienros/jint/issues/3666))

[5.17](#5-17-a-frame-a-profile-frame-and-a-coverage-source-name-the-program-they-belong-to-3632) gave a call
frame, a profile frame and a coverage source the program they belong to. A function *value* published only
its declaration node — `Function.FunctionDeclaration` — so anything resolving "which script is this function
in?" had to match the declaration's source *name*, and every sourceless `Execute` is `<anonymous>`.
`Jint.Native.Function.Function.Program` closes it:

```csharp
const string declaration = "globalThis.fns = globalThis.fns || []; fns.push(function work() { return 1; });";
engine.Execute(declaration);
engine.Execute(declaration);   // two parses of one text, under one name

var first = (Function) engine.Evaluate("fns[0]");
var second = (Function) engine.Evaluate("fns[1]");
first.Program.Should().NotBeSameAs(second.Program);   // each names its own parse
```

Same reference `DebugHandler.BeforeEvaluate` hands over and `engine.Advanced.TryGetSourceText` is keyed by,
and the same contract: two engines sharing one `Prepared<Script>` answer the same program for the functions
each built from it. `null` for a function with no declaration — a built-in, a host callable, a bound function
— and for one declared in a program no execution context names, since an `eval` body and a `Function`
constructor body are declined rather than attributed to the script that ran them.

`Jint.DevTools` resolves `[[FunctionLocation]]`'s `scriptId` through it, which was the last thing in that
package still matching a script by name.
### 5.29 An observed response says when its hop went out and when its headers came back ([#3701](https://github.com/sebastienros/jint/issues/3701))

`ObservedFetchResponse` carried the identifier, the URL, the status and the headers, and nothing at all about
time — so a host watching `fetch` could say what a request answered and never how long it took. The new
`FetchTiming` is two readings taken either side of the one call in the process that knows:

```csharp
public override void OnResponse(ObservedFetchResponse response)
{
    if (response.Timing is { } timing)
    {
        // 5.0: there was nothing to read.  5.x: a real time to first byte, per hop.
        Log($"{response.Url} answered in {timing.TimeToHeaders.TotalMilliseconds:F1} ms, sent at {timing.SentAt:O}");
    }
}
```

`SentAt` is wall-clock, so it can be put on the same timeline as anything else the host timestamps;
`TimeToHeaders` is measured monotonically between the two readings, so a system clock adjusted mid-request
cannot turn it negative, and `HeadersAt` is the sum of the two. Every hop of a redirect chain is timed on its
own — the redirect the loop walks past as well as the answer at the end.

**`null` is information, and the phases that are absent are information too.** A request an observer answered
itself with `FetchInterception.Fulfill` reports no timing, because nothing went on the wire and a zero-length
one would describe a socket that was never opened as an instant round trip. For the same reason there is no
DNS, connect or TLS number: the request goes out through the host's own `HttpClient`, which reports none of
them, and nothing in this process can measure a phase it does not own the handler for. `Jint.Browser` maps
this onto the Chrome DevTools Protocol's `Network.ResourceTiming` accordingly — `requestTime`, `sendStart`,
`sendEnd`, `receiveHeadersStart` and `receiveHeadersEnd` are real, and `proxy*`, `dns*`, `connect*`, `ssl*`,
`worker*` and `push*` are `-1`, which is the protocol's own value for a phase that did not happen here rather
than a zero a client would read as a page that loaded instantly.

**What could break:** nothing. It is a new property on a preview record, and an observer that does not read
it pays nothing for it.
### 5.30 A host can ask whether an engine is disposed, and be told when it is going ([#3684](https://github.com/sebastienros/jint/issues/3684))

`Engine.Dispose` used to be a method with no state behind it: it was not idempotent, it raised nothing, and
nothing could ask afterwards whether it had run. A component holding an engine it does not own — a rejection
tracker, a console sink, a debugger subscription, anything a page hands its outgoing engine to — had no way
to tell a live engine from a dead one, so every release step it owed was a `try` around a call that might be
reaching into something already gone.

Two members close it, and both are on `Engine`:

```csharp
engine.Disposed += (sender, _) =>
{
    // Already true here: the event says the engine is going away, not that it might.
    ((Engine) sender).IsDisposed.Should().BeTrue();

    // What a subscriber is here for. Never run script from a handler — the engine is unusable.
    engine.Tasks.PromiseRejectionTracker -= OnRejection;
};

engine.Dispose();
engine.Dispose();   // idempotent now, and raises nothing the second time
```

`Disposed` is raised exactly once, at the very start of `Dispose`, before anything is released, and on
whichever thread called `Dispose` rather than on the one that last ran script — so a handler needing the
engine's thread has to marshal for itself. A handler that throws still leaves the engine released, and its
exception reaches the caller of `Dispose`. `IsDisposed` is safe to read from any thread.

**The behaviour change is `Engine.Tasks.Post`.** It is the one entry a thread that does not own the engine
may call, and it was documented as accepting a job on a disposed engine — "`Engine.Dispose` is not a barrier
— an engine has no disposed state, and a job posted to a disposed engine still runs if it is pumped again."
It is a barrier now, and refuses with `ObjectDisposedException`:

```csharp
engine.Dispose();
engine.Tasks.Post(() => { });   // ObjectDisposedException, ObjectName == "Engine"
```

A host that relied on the old behaviour was relying on a job it could never have run — nothing pumps a
disposed engine, and the internal enqueue paths Jint itself uses are unchanged. What such a host does instead
is one of two things: check `IsDisposed` before posting, if it can tolerate losing the race with another
thread's `Dispose`; or subscribe to `Disposed` and stop posting from the handler, which is race-free because
the flag is already set when it runs. A caller that genuinely cannot know — a wake posted from a thread-pool
continuation, say — catches `ObjectDisposedException` and does nothing, which is what `Jint.DevTools` and
`Jint.Browser` now do at the three call sites that can lose that race.
### 5.31 A shaped prototype can carry symbol-keyed members ([#3636](https://github.com/sebastienros/jint/issues/3636))

`JsObjectShape.Builder` declared string-keyed members only, plus the one `ToStringTag` shorthand, so a host
prototype could not carry `Symbol.iterator` at all — the value had to be written onto every *instance*, where
a browser has none. Three overloads take a `JsSymbol` key instead of a name and cover the same three kinds:

```csharp
private static readonly JsObjectShape NodeListShape = new JsObjectShape.Builder()
    .Method("item", static (t, args) => Dom.Item(t, args), length: 1)

    // a function this shape owns
    .Method(GlobalSymbolRegistry.HasInstance, static (t, args) => Dom.IsNodeList(args), length: 1)

    // an accessor pair
    .Accessor(GlobalSymbolRegistry.ToPrimitive, getter: static (t, _) => Dom.Describe(t))

    // a value that is whatever the engine has - Web IDL's iterable<> declaration makes @@iterator the
    // realm's own %Array.prototype.values%, and only a per-realm slot can be that
    .PerRealmSlot(
        GlobalSymbolRegistry.Iterator,
        static owner => owner.Engine.Realm.Intrinsics.Array.PrototypeObject.Get(GlobalSymbolRegistry.Iterator))

    .ToStringTag("NodeList")
    .Build();
```

The defaults are the ones both Web IDL and ECMAScript give a symbol-keyed member — `{ writable: true,
enumerable: false, configurable: true }` for a method or a slot, `{ enumerable: false, configurable: true }`
for an accessor — which is the one attribute rule where Web IDL agrees with ECMAScript rather than diverging
from it. A materialized function is named the way
[SetFunctionName](https://tc39.es/ecma262/#sec-setfunctionname) names one under a symbol key:
`[Symbol.iterator]`, `get [Symbol.toPrimitive]`.

**Nothing about an existing shape changes.** Symbols live outside the shared string-keyed layout, so
declaring one neither disturbs the layout nor costs the object its shape, and a method or per-realm slot is
lazy: the descriptor exists from initialization, the function or value appears on the first read of that
member. `ToStringTag` is now shorthand for one such member and behaves exactly as before, except that it and
an explicit `Symbol.toStringTag` declaration now refuse each other rather than both applying.

**One source-level nuisance.** `Method`, `Accessor` and `PerRealmSlot` are overloaded on their first
parameter, so a call passing a bare `null` literal for the name — `Method(null, impl)` — is now ambiguous.
Write `Method((string) null, impl)`, or, as any real call already does, pass the name.


### 5.32 A host can prepare an existing Acornima syntax tree ([#2124](https://github.com/sebastienros/jint/pull/2124))

`Engine.PrepareScript(Script, ScriptPreparationOptions?)` and
`Engine.PrepareModule(Module, ModulePreparationOptions?)` accept a tree produced or transformed by a host and
return the same reusable `Prepared<>` form as source-based preparation:

```c#
var ast = myTypeScriptFrontend.ParseAndEraseTypes(source);
var prepared = Engine.PrepareScript(ast);
var result = new Engine().Evaluate(prepared);
```

Preparation takes ownership of the tree's `Node.UserData` slots; do not mutate or prepare the tree concurrently.
`RetainFunctionSourceText` and `CollectReferencedGlobals` are rejected because both require state available only
during parsing. A node-count limit is checked against the supplied tree, while a source-length limit applies to
later parsing such as `eval`; there is no source string to measure for the supplied tree itself.

Code compiled later by `eval`, dynamic import, function constructors or shadow realms still uses Jint's parser
and the parser options carried by the preparation. A host supplying syntax from another frontend is responsible
for applying compatible JavaScript semantics to the initial tree.

### 5.33 A host can run a bounded callback in one of its realms ([#3917](https://github.com/sebastienros/jint/issues/3917))

`Engine.Advanced.WithRealm` makes a fully initialized realm created by that engine's `Host` current for one
synchronous callback. Both the value-returning and `Action<Engine>` forms restore the caller's realm on a
normal return and when the callback throws:

```csharp
var answer = engine.Advanced.WithRealm(realm, scopedEngine =>
    scopedEngine.Evaluate("answerFromThisRealm"));
```

The call is one ordinary engine entry. A top-level call arms a fresh statement, time and memory budget, while
one reached by a host callback from running script shares the enclosing script's budget. A realm created by a
different engine is rejected, as is entry while the engine or another realm is still being constructed.
Those constraints observe engine work; they do not preempt arbitrary managed code in the callback.

The callback is synchronous. A callback may return a `Task` because the generic result is unrestricted, but
Jint returns that task without awaiting it and restores the previous realm first. Use the engine's asynchronous
entry APIs for work that must retain engine ownership across an `await`.

### 5.34 A fetch observer can read the body of the response it is answering ([#3828](https://github.com/sebastienros/jint/issues/3828))

`FetchObserver.OnResponseAsync` is asked once, for the response that ends the chain, with the headers in hand
and the body still on the socket — and until now it could only answer from metadata. A new virtual takes the
same decision with the body available:

```csharp
sealed class BodyReadingObserver : FetchObserver
{
    public override async ValueTask<FetchResponseInterception?> OnInterceptedResponseAsync(
        FetchResponseInterceptionContext context,
        CancellationToken cancellationToken)
    {
        var body = await context.TryReadBodyAsync(myBudget, cancellationToken);

        // body is null when the budget refused it, and a non-null empty value when the body was empty.
        return null; // deliver the response unchanged; the bytes just read are replayed ahead of the rest
    }
}
```

Three preview additions, all under `JINT0002` like the observer itself
(`<NoWarn>$(NoWarn);JINT0002</NoWarn>`):

| Member | What it is |
| --- | --- |
| `FetchObserver.OnInterceptedResponseAsync(FetchResponseInterceptionContext, CancellationToken)` | The ask. **Its default implementation forwards to `OnResponseAsync(context.Response, cancellationToken)`**, so an existing observer behaves exactly as it did and nothing has to change. Override one or the other, not both — an override here replaces the forward |
| `FetchResponseInterceptionContext` | `Response`, the same `ObservedFetchResponse` the old ask received, and `TryReadBodyAsync(IFetchResponseBodyBudget, CancellationToken)` |
| `IFetchResponseBodyBudget` | `bool TryReserve(int bytes, out IDisposable? lease)` — the host's own memory allowance, engine-free and thread-safe like everything else the transport touches |

What the read promises:

- **The caller still receives every original byte, exactly once.** Bytes taken off the socket are replayed
  ahead of the unread remainder when the response is delivered. That holds whether the read succeeded, the
  budget refused it, or it failed part-way. `Fulfill` and `Fail` discard them instead, because nobody
  receives those bytes.
- **Nothing is retained before it is charged.** The reader grows its buffer in granted steps, so a reservation
  covers backing capacity rather than the body's final length. One byte sits outside it: the lookahead that
  tells a body exactly at the allowance from one byte longer.
- **`null` means refused and is sticky** for that response; a later read answers `null` without touching the
  socket again. A success is immutable and reused by every later read.
- **A failure is thrown, never returned as a short body**, and the read is valid only while the callback is
  running — the context is sealed as soon as it returns.
- **The observer reads nothing unless it asks.** An observer that does not call `TryReadBodyAsync` leaves
  the body streaming. After interception returns, `fetch` permits bounded read-ahead: up to a 64 KiB queue
  plus at most one transport chunk. Small bodies can finish without a consumer; larger unread bodies
  backpressure the transport. Read-ahead does not mark `bodyUsed` or discard bytes.

A read waits for the whole body, so reading a response that never ends — a server-sent event stream — is
bounded only by `Options.WebApi.Fetch.Timeout`. Decide per response whether to read.

### 5.35 A collection can read its inherited `length` without invoking the accessor ([#3947](https://github.com/sebastienros/jint/issues/3947))

An `ArrayLikeObject` that overrides `OwnsLength` to `false` — the WebIDL arrangement, where `length` is an
accessor on the interface prototype — paid a full JavaScript function call for every `length` read. That is
one call per iteration of the loop every such collection is written for:

```js
for (var j = 0; j < list.length; j++) { list[j]; }
```

A new hook lets the host name the accessor its prototype was created with, and the engine then answers the
read from `Length` instead of invoking it:

```csharp
sealed class NodeList : ArrayLikeObject
{
    private readonly ObjectInstance _lengthGetter;

    // captured when the prototype was created, and never re-read from it afterwards
    protected override ObjectInstance? PristineLengthGetter => _lengthGetter;

    protected override bool OwnsLength => false;
}
### 5.36 A page can be a touch device, and be tapped ([#4003](https://github.com/sebastienros/jint/pull/4003))

`Jint.Browser` drives a page with a mouse and a keyboard; it now drives one with a finger as well, and the two
halves of that are deliberately separate.

```csharp
// What the page detects: ontouchstart & co., navigator.maxTouchPoints, (pointer: coarse) / (hover: none).
await page.SetTouchEmulationAsync(enabled: true, maxTouchPoints: 5);

// What the page receives: touchstart, touchend, and the compatibility mouse events a tap leaves behind,
// so a tap on a link follows it and a tap on a checkbox toggles it.
await page.TapAsync("#save");
await page.TapAsync(x: 120, y: 48);
```

| Member | What it is |
| --- | --- |
| `ArrayLikeObject.PristineLengthGetter` | `protected virtual ObjectInstance?`, default `null`. Return the `length` getter function **as the prototype declared it**; `null` keeps every read on the ordinary `[[Get]]` path |

**Nothing changes for a collection that does not override it**, which is every one written before this
release: the default is `null` and the accessor runs on every read exactly as it did. **Nothing changes for
the default `OwnsLength` either** — `length` is an own data property there, answered from `Length` before the
property bag or the prototype chain is consulted, so the shortcut was always the same read.

What the hook obliges, and what the engine checks: invoking the named getter with the collection as its
receiver must produce `Length`. The lane engages only while the accessor **currently** resolving for `length`
is still that same function object, so all three ways a script can change the answer take effect on the very
next read — an own `length` on the instance, a re-pointed prototype, and a redefinition of the accessor on
the prototype. Those are the three `dom/nodes/NodeList-static-length-getter-tampered-{1,2,3}.html`
web-platform-tests documents, and they run against this. A build with host-contract verification on
(`AppContext.SetSwitch("Jint.EnableHostContractVerification", true)`) invokes the accessor on every read that
takes the lane and fails on the first disagreement.
| `Page.SetTouchEmulationAsync(bool enabled, int maxTouchPoints = 1)` | Makes the page report itself a touch device. It is the page's, so it survives every navigation after it, and it is the same setting `Emulation.setTouchEmulationEnabled` writes |
| `Page.TapAsync(string target, NavigationOptions?)` and the indexed overload | One finger down at the centre of the element's box and up again, waiting for any navigation it causes — the tap counterpart of `ClickAsync` |
| `Page.TapAsync(double x, double y, NavigationOptions?)` | The same at a point, hit-tested against the flat box model |
| `BrowserOptions.HasTouch` | The other half of a device profile, beside `Viewport`: every page opens as a touch device, so the detection is already true while its *first* document parses |

**The two are independent, on purpose.** A client that taps gets the touch events whether or not it asked for
emulation — a page that added a `touchstart` listener hears one either way — and what emulation adds is the
half a page can *ask about* before deciding to listen at all. That is what every responsive framework's
`'ontouchstart' in window` reads, so exposing it unasked would tell every page this is a touch device.

**A tap is a click made of the same parts.** [Touch Events Level 2
§8](https://w3c.github.io/touch-events/#mouse-events)'s compatibility events — `mousemove`, `mousedown`,
`mouseup`, `click` — are dispatched through the same helpers a mouse click uses, at the point the finger came
off, so one activation behaviour runs. A page that calls `preventDefault()` on the `touchstart` (or on the
first `touchmove`) gets none of them, which is exactly what a carousel or a custom gesture does.

The protocol reaches the same dispatcher through
[`Input.dispatchTouchEvent`](https://chromedevtools.github.io/devtools-protocol/tot/Input/#method-dispatchTouchEvent),
with the multi-touch, move and cancel cases the public API does not spell, so a client driving the page over
CDP — Playwright's `hasTouch` and `TapAsync`, Puppeteer's `Page.tap` — reaches the same finger.

### 5.37 Several engines can share one lock space: `navigator.locks`

The [Web Locks API](https://w3c.github.io/web-locks/) is part of `WebApiFeatures.Default`, so
`options.UseWebApis()` already installs `navigator.locks` with the `LockManager` and `Lock` interfaces. It
grants script no reach and no persistence: a lock exists only while something holds it, and by default the
lock space is private to one engine.

```javascript
const result = await navigator.locks.request('inventory', async lock => {
  // Nothing else in this lock space holds 'inventory' while this runs.
  return await rebuildIndex();
});
```

What the host decides is who shares a lock space. `LockManager` is the seam, in the shape
`BroadcastChannelBroker` and `StorageProvider` already have — **one manager is one agent cluster and one
origin**:

```csharp
var locks = new LockManager();

var window = new Engine(options => options.UseWebApis().UseWebLocks(locks));
var worker = new Engine(options => options.UseWebApis().UseWebLocks(locks));
```

| Member | What it is |
| --- | --- |
| `Jint.WebApi.LockManager` | The lock state a set of engines coordinate through. Thread-safe, so the engines may run on different threads; nothing that crosses between them is a `JsValue` |
| `Options.WebApi.Locks.Manager` | The manager this engine joins. `null` — the default — gives it a private one of its own |
| `options.UseWebLocks(manager)` | Sets the flag and the manager together |
| `WebApiFeatures.WebLocks` | The flag, `1 << 26`. Implies `Navigator` (where `locks` lives) and `Events` (the `signal` option is an `AbortSignal`) |

Three things a host should know before sharing one. **A lock is granted as an event-loop task on the engine
that asked**, so it is never granted inside the `request()` call and it only happens while that engine is
pumped — an engine that stops being pumped holds its locks against everything sharing its manager, which is
what script's `steal` option exists to recover from. **`RestoreGlobalSnapshot` and `Dispose` give an engine's
locks and requests back**, which is the specification's *terminate remaining locks and requests* for that
agent and the reason a pooled engine does not hold up the pool. And **a worker does not inherit the
manager**: `WorkerRequest.CreateDefaultOptions()` leaves it unset exactly as it leaves
`Options.WebApi.Messaging.Broker` unset, so a `WorkerProvider` that wants a browser's arrangement — one
window and its workers in one agent cluster — assigns the parent's manager to the options it builds the
worker from. The flag itself travels, because it grants a worker nothing.

[Web Locks](web-apis/locks.md) is the guide page.

### 5.38 Reading a buffer view's length-tracking mode

`JsValue.IsLengthTrackingArrayBufferView()` reports whether a native typed array or `DataView`
tracks changes to its resizable or growable buffer. This lets a host serializer preserve the
construction mode: a fixed-length view and a length-tracking view can expose the same length today
but behave differently after the buffer grows.

```csharp
using Jint.Native;

using var engine = new Engine();
var view = engine.Evaluate("new Uint8Array(new ArrayBuffer(8, { maxByteLength: 16 }))");
bool tracksLength = view.IsLengthTrackingArrayBufferView(); // true
```

The query reads native metadata without invoking script or changing the buffer. It retains the
construction mode for an out-of-bounds view or a detached buffer; callers must validate bounds and
detachment separately. Non-view values and proxies around views return `false`.

### 5.39 Retiring an engine

Call `engine.Advanced.Retire()` ([#4148](https://github.com/sebastienros/jint/pull/4148))
when the host permanently ends the execution context owned by that engine. `engine.IsRetired`
is a one-way status flag: no later top-level script entry, queued job or posted
callback runs, and new `Tasks.Post` calls fail. The current script or job may finish. Pending
engine waits wake, while module imports, fetch-handler invocations and stream copies report
abandonment when polled. Transient timers, web resources and shared locks are released. Call
`Dispose` after any active entry has returned to release the remaining engine state. Await an
outstanding `*Async` operation before disposal, even though retirement wakes it promptly.

Nested script-execution calls made by the current script may finish. New imports always refuse,
including from that script. A posted host task that retires the engine cannot start a new script
entry afterward. Later synchronous entries,
`RegisterPromise`, `Post`, `StartImport`, `Import`, fetch-handler invocation and snapshot restore refuse
with `InvalidOperationException`. New `EvaluateAsync`, `ExecuteAsync`, `InvokeAsync` and `ImportAsync`
calls refuse synchronously before returning a task. An in-flight wait for a pending promise faults
its task; a result already completed in the current synchronous phase may still return.
`ProcessTasks` and scheduled-work waits stop without throwing. Retirement is idempotent, may be
called from another thread, and is a no-op after disposal.

Worker connections ended by retirement report `ParentRetired` or `WorkerRetired`, rather than the
snapshot-restore reasons `ParentRestored` and `WorkerRestored`.
Retirement and disposal can synchronously invoke host worker, fetch-observer,
cancellation and stream callbacks
while serializing lifecycle cleanup. Do not block those callbacks waiting for another thread to
call `Retire` or `Dispose` on the same engine; arrange such work after the callback returns.
An abandoned fetch reports `OnFailed` synchronously during retirement cleanup with an
engine-retired reason.

Retiring an engine is terminal; use `RestoreGlobalSnapshot` only when the same engine must
continue serving a trusted cycle.

### 5.40 Plain-engine IndexedDB storage has a configurable quota

`Options.WebApi.IndexedDb` and `Options.IndexedDbOptions.MaxBytes` expose the private store's retained-data
quota on .NET 8 or later. IndexedDB remains opt-in. Its private store now defaults to 50 MiB across all
of the engine's databases, rather than unlimited storage. Configure `MaxBytes` before first use, including
through the live-enable callback; zero refuses database creation, and `long.MaxValue` restores the practical
unlimited-storage behavior. Negative values are rejected.

A commit exceeding the quota aborts with `QuotaExceededError` without publishing its writes. Stored data
and its quota charge survive global snapshot restores and host entries; deleting data releases the charge.
The quota counts retained serialized values, keys, indexes and metadata, not peak CLR allocations. Options
sharing does not share private stores. Browser-managed storage continues to use `BrowserOptions.MaxIndexedDbBytes`.
See [IndexedDB](web-apis/indexeddb.md) for configuration and lifetime details.

### 5.41 Browser HTTP response caching

`BrowserContextOptions.HttpCache` adds opt-in, context-owned memory or disk HTTP caching. Defaults remain
uncached. Configure finite budgets and, for persistent disk storage, an explicit directory and visitor
partition identity. `BrowserContext.ClearHttpCache` clears it. `PageRequest.FromCache`, `Revalidated` and
`TransferredBodyLength`, plus the preview `ObservedFetchResponse` cache flags, distinguish reuse from
network traffic. DevTools cache disable/clear controls are effective when caching is enabled.

`Request.cache` and `RequestInit.cache` now implement the standard cache modes; `Request.mode` is read and
validated and `same-origin` requests reject origin changes. Invalid cache/mode values previously ignored
now throw. `only-if-cached` requires `same-origin` mode and rejects when caching is disabled. Full CORS and
no-cors filtering remain unsupported. Cloning preserves credentials and referrer settings alongside cache
and mode. See [browser HTTP caching](browser-http-cache.md) for policy,
credential partitioning, lifecycle and disk failure behavior.

`jint-browser` exposes cache mode, disk directory, visitor partition, temporary storage and finite budgets
for `serve`, `fetch`, `eval` and `mcp`. `BrowserOptions.ConfigureContext` configures every context, including
protocol-created contexts; callbacks run on the creating caller's thread after supplied options.
`BrowserAgentOptions.HttpCache` configures the MCP session's context.

### 5.42 A host `Regex` can be read as ECMAScript

`Options.Interop.RegexConversion` says what a CLR `System.Text.RegularExpressions.Regex` becomes when it crosses
into script. `RegexConversionMode.DotNet`, the default, keeps today's behaviour: the `RegExp` matches with the
host's `Regex`, its .NET syntax and its own `MatchTimeout`, and its `source` reads `?[native regex]`.
`RegexConversionMode.EcmaScript` compiles the regex's pattern text as an ECMAScript pattern instead, with
`IgnoreCase`, `Multiline` and `Singleline` becoming `i`, `m` and `s` (`ECMAScript`, `Compiled` and `CultureInvariant`
are accepted and translate to nothing), and the regex's own `MatchTimeout` still applying; from then on it is an
ordinary `RegExp`. A pattern or option with no ECMAScript meaning (`(?i)…`, `ExplicitCapture`, `RightToLeft`, …) throws
a `SyntaxError` at the crossing. A pattern valid in both syntaxes is not checked for meaning the same thing, and several
do not: `\d`, `\w` and `\b` are ASCII-only in ECMAScript, `$` does not match before a final newline, and `.` does not
match `\r`, U+2028 or U+2029.

```csharp
var engine = new Engine(options => options.Interop.RegexConversion = RegexConversionMode.EcmaScript);
engine.SetValue("r", new Regex("^a.c$", RegexOptions.IgnoreCase | RegexOptions.Singleline));
engine.Evaluate("r.flags");   // "is"
```

## 6. AOT and trimming

Jint 4.16 asserted Native AOT compatibility with the `IsAotCompatible` property and nothing else. In
v5 the claim is measured: a CI leg publishes `Jint.AotExample` with `PublishAot=true` and *runs* the
native binary ([#3300](https://github.com/sebastienros/jint/pull/3300)), and this section is what that
run says. `Jint.AotExample/Program.cs` is the worked example and the executable form of every claim
below.

### 6.1 What works natively

Everything a script does inside the engine - the language, `JSON`, `RegExp`, promises, `async`,
modules - needs no reflection and works natively. So does the great majority of CLR interop, which is
the part that was never certain:

| | |
| --- | --- |
| properties, fields, indexers, methods on a host object | works |
| `T[]`, `List<T>`, `IReadOnlyList<T>`, `IEnumerable<T>`, `Dictionary<K,V>` | works |
| a CLR array as a live view (`ArrayConversionMode.LiveView`) - reads, element writes, and the `TypeError` a resize attempt owes script | works |
| delegates in both directions (`Func<int, int>` to and from script) | works |
| extension methods, `TypeReference` construction from script | works |
| generic host methods with a **reference-type** argument | works |
| an engine with `options.Interop.Enabled = false` | works, and needs none of this section |

### 6.2 The one thing that does not: a generic instantiation over a value type

Native AOT shares one compiled body across every reference-type argument, so `Identity<string>` works.
A value-type argument needs a specific instantiation the compiler had to have seen, and eight places in
Jint build one at run time. Four have a non-generic answer to fall back on and take it; the other four
throw `NotSupportedException`, because nothing non-generic satisfies what was asked for and a wrong
answer is worse than a diagnosable throw:

| what throws | what to know |
| --- | --- |
| a host method taking `Func<double, Task<double>>` — any `Task<T>` / `ValueTask<T>` over a value type — called with a JS function | nothing but `Task.FromResult<double>` produces a `Task<double>` |
| a generic host method called with a number: `host.identity(7)` | `host.identity('hi')` is fine; declining instead would report *no matching overload* for a method that plainly exists |
| a host method taking `IEnumerable<long>`, `IList<short>`, `Collection<short>`, … called with a JS array | it works when the *closed* type appears in one of your own signatures, because that is what makes ILC compile it: a `List<int>` parameter is fine, an `IEnumerable<int>` parameter is not |
| a closed generic type the **script** names: `importNamespace('MyApp').Box(System.Int16)` | the type resolves; the failure lands on construction |

**Only you can close these, and you can close all four.** The type argument comes from your members and
your scripts, so no signature in Jint predicts it, and rooting a guessed set of value types would cost
every AOT consumer binary size for instantiations they never use. Make each instantiation reachable from
code ILC compiles, and Jint's run-time lookup then finds it:

```csharp
// Never called. It only has to be compiled, so put it in a method your program calls or - simpler -
// anywhere in the assembly you already root with TrimmerRootAssembly (§6.4).
internal static void RootAotInstantiations()
{
    _ = new MyHost().Identity(0d);   // one line per value type a script passes to a generic host method
    _ = new List<long>();            // for an IEnumerable<long> / IList<long> / Collection<long> parameter
    _ = new Box<short>(default);     // for a closed generic type a script names

    // Task.FromResult<double>, for Func<double, Task<double>>. A plain `Task.FromResult(0d)` is NOT
    // enough: it compiles the body, but Jint reaches the method through reflection and `Task` lives in an
    // assembly you have not rooted, so there is nothing to invoke. Naming it the way Jint does works,
    // because both tokens are constants and ILC folds the expression at compile time.
    _ = typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(typeof(double));
}
```

The asymmetry is the rule to carry away: for **your own** types a compiled reference is enough, because
`TrimmerRootAssembly` keeps their metadata; for a **framework** type reached by reflection, root it the
way it will be looked up. Or avoid the shape entirely — give the host method a non-generic overload, take
`Task<object>` and box, or declare the parameter as the closed `List<T>` rather than as an interface
over it.

**Four shapes that used to throw here degrade instead**
([#3299](https://github.com/sebastienros/jint/issues/3299)): `int[]` under
`ArrayConversionMode.LiveView`, `List<int>`, `IReadOnlyList<double>` and an `IEnumerable<int>` under
`EnumerableConversionMode.Snapshot` fall back to an untyped wrapper and answer correctly — element
writes coerce to the element type, and a resize attempt on a fixed-size target raises the same
`TypeError` the typed wrapper raises rather than the collection's own `NotSupportedException`. The only
loss is that a collection reached through the last-resort fallback is not array-*like*:
`IReadOnlyList<double>` keeps `ro[0]` but loses `ro.length` and the `Array.prototype` generics unless
the type also implements `IList`.

### 6.3 APIs that now warn

Eight members carry `[RequiresUnreferencedCode]`, so a trimming or AOT host sees the diagnostic at their
own call site rather than as a wrong answer at run time. Each message names what to do instead.

| member | why | what to do |
| --- | --- | --- |
| `Options.AllowClr()` and `AllowClr(params Assembly[])` | script names CLR types and namespaces as strings; nothing statically references what they expose | root the assemblies you allow, or drop `AllowClr` and hand each type to script explicitly |
| `Options.AddExtensionMethods(params Type[])` | the types are reflected over, and a `Type[]` parameter cannot carry `[DynamicallyAccessedMembers]` - only a `Type` or a `string` can | root the declaring types; a trimmed-away extension method fails as `not a function`, with no diagnostic |
| `Engine.SetValue(string, object?)` | no type at the call site to annotate | prefer `SetValue<T>(string, T)`, or pass a `JsValue` |
| `ShadowRealm.SetValue(string, object?)` | the same overload on the same API, pointed at a shadow realm's global object; it carried no annotation at all until v5, while the harmless `Delegate` overload beside it carried one ([§3.7](#3-7-shadowrealm-setvalue-is-engine-setvalue-mirrored-3321)) | the same: prefer `SetValue<T>(string, T)`, or pass a `JsValue` |
| `ObjectWrapper.Create(Engine, object, Type?)` | same - and it is what a custom `WrapObjectHandler` calls | root the type, or project through `SetValue<T>` |

(`ClrHelper.Unwrap` and `ClrHelper.Wrap`, reachable only from script through `clrHelper`, carry it too.)

One annotation was **removed** in the same change, and a removal is worth as much as an addition here:
`ShadowRealm.SetValue(string, Delegate)` warned that it required unreferenced code, which it does not — a
delegate is handed over as a delegate and nothing is resolved from its type by reflection. Over-annotating
teaches an embedder to suppress the diagnostic on APIs that are fine, which is exactly how the one that
mattered stayed unread.

`Options.Interop.Enabled = true` opens the same door unannotated: it is a property setter, and
annotating it would warn on `= false` as well, which would be absurd. If you set it directly, you are
taking on what `AllowClr`'s message says. It is not otherwise the same thing — it is the gate and not
the grant, so on its own it installs `System`, `importNamespace` and `clrHelper` while
`Interop.AllowedAssemblies` stays empty and every namespace script names is unresolvable. `AllowClr()`
opens the gate *and* names assemblies.

Deliberately **not** annotated: `SetValue(string, Type)`, `SetValue<T>` — on `Engine` and on
`ShadowRealm` alike — `TypeReference.CreateTypeReference`, `ModuleBuilder.ExportType` and
`JsValue.FromObject`. The first four carry `[DynamicallyAccessedMembers]`, which *preserves* what Jint
reflects over instead of merely warning about it - they are the AOT-friendly way to expose a type, which
is exactly why the messages above point at them. Nothing carries `[RequiresDynamicCode]`, because §6.1 is what the measurement
says, and warning an AOT host away from an API that works would be worse than not warning at all.
[§6.6](#6-6-what-handing-jint-a-type-preserves-3396) says what that one shared annotation now covers.

The attributes are on the `net8.0` and `net10.0` assets. The downlevel targets carry the same
annotations as internal polyfills, so they are invisible to a consumer - which costs nothing, since
Native AOT does not exist there either.

### 6.4 What you owe your own project

**Root the host types Jint reaches only by reflection.** A type nothing in your C# calls is trimmed,
and Jint then reports it as `undefined` or *not a function* rather than as an error - silently. There
is no diagnostic for this anywhere; it is the failure mode to plan for.

```xml
<ItemGroup>
  <TrimmerRootAssembly Include="YourAssembly" />
</ItemGroup>
```

**Cast a delegate registration.** `engine.SetValue("f", new Func<int, int>(x => x * 2))` binds to
`SetValue<T>`, not to `SetValue(string, Delegate)`, and `SetValue<T>`'s `[DynamicallyAccessedMembers]`
then demands every public method of `Func<int, int>` - including the inherited,
`[RequiresUnreferencedCode]` `Delegate.CreateDelegate` overloads. That is three `IL2026` and three
`IL2111` in *your* build, as errors under `TreatWarningsAsErrors`. Casting clears them:

```csharp
engine.SetValue("f", (Delegate) new Func<int, int>(x => x * 2));
```

This is not fixable inside Jint: an overload constrained `where T : Delegate` would have the same
signature as `SetValue<T>` after substitution and make every delegate call site ambiguous.

**Array registrations need nothing.** `engine.SetValue("a", new[] { 1, 2, 3 })` used to cost four
`IL3050` through `Array.CreateInstance` for the same reason. A new `SetValue<T>(string, T[])` overload
now wins for any array and infers `T = int` rather than `T = int[]`, which removes them. It also fixes
a real trimming bug: `SetValue("items", companies)` used to preserve the public members of
`System.Array`, never `Company`'s, so `companies[0].name` was the one thing not preserved. Nothing in
your code changes; the overload is picked automatically.

**Expect some of Jint's own diagnostics in your build.** Jint's `NoWarn` is a property of Jint's
compilation and reaches nothing downstream - ILC re-derives every diagnostic over the closed program -
so an AOT publish reports Jint's remaining trim-analysis warnings against Jint's files in *your* build.
There are 67 of them, down from 113 ([#3305](https://github.com/sebastienros/jint/issues/3305)), and
they now divide into two kinds:

* **Nine are the gaps in [§6.2](#6-2-the-one-thing-that-does-not-a-generic-instantiation-over-a-value-type)**
  - six `IL3050` and their three `IL2060` twins, one per site that builds a generic instantiation over a
  type only known at run time. These are true, they are the shapes the native run confirms do not work,
  and they are not suppressed for exactly that reason. If your script never reaches one, the diagnostic
  costs you nothing; if it does, §6.2 says what to write instead.
* **The rest are dataflow**, and almost all root at one value: the runtime type of a host object,
  obtained through `object.GetType()`. No annotation can describe it, which is why the requirement is
  stated at the entry points instead ([§6.3](#6-3-apis-that-now-warn)) and why the answer is the rooting
  above rather than anything in the diagnostic.

Neither kind is actionable at the file it names, so set
`<IlcTreatWarningsAsErrors>false</IlcTreatWarningsAsErrors>` or `NoWarn` the codes, and treat the run as
the evidence rather than the warning count. What *is* actionable is any diagnostic pointing at **your**
files: those are the ones §6.3 and this section are about.

### 6.5 The AOT-safe subset

An engine that never enables interop needs none of the above:

```csharp
var engine = new Engine(options => options.Interop.Enabled = false);
```

That is the floor Jint is prepared to promise. Everything above it is a matter of rooting what you
expose.

### 6.6 What handing Jint a type preserves ([#3396](https://github.com/sebastienros/jint/issues/3396))

The five members [§6.3](#6-3-apis-that-now-warn) calls the AOT-friendly way to expose a type —
`Engine.SetValue(string, Type)`, `Engine.SetValue<T>`, the two `ShadowRealm` mirrors,
`TypeReference.CreateTypeReference` and `ModuleBuilder.ExportType` — share one
`[DynamicallyAccessedMembers]` set, because they are one promise. It has gained one entry, **the type's
interfaces**, alongside its public constructors, properties, methods, fields and events.

Jint walks `Type.GetInterfaces()` to find a member a class implements only through an interface, and to
decide whether a target is array-like, dictionary-shaped or enumerable. A trimmer may remove an
interface implementation nothing else uses, and Jint would then report a member that is there as
`undefined` — the failure mode [§6.4](#6-4-what-you-owe-your-own-project) warns about, with no
diagnostic anywhere. Nothing in your code changes; the annotation is what keeps the interface.

**It keeps the interface, not the interface's members**, and that distinction is measured rather than
assumed — see [§6.7](#6-7-the-annotation-contract-is-measured-3479), which also says which half of this
paragraph a published binary actually confirms.

`TypeReference.ReferenceType` carries the same set now, so a type handed to
`CreateTypeReference` is still annotated when the reference constructs it — through `Activator` and
through the resolved constructor set alike. It was a plain `Type` before, and the promise the caller
made stopped there.

**Public nested types are deliberately not in the set**, and the reason is worth knowing before you ask
for them. `Env.SpecialFolder.MyDocuments` works: a nested type is a member a script can name, and the
native run pins it. But adding `PublicNestedTypes` to the shared set marks every nested type with
`All`, and every nested **enum** then raises an `IL3050` in **your** build through the inherited
`[RequiresDynamicCode] Enum.GetValues(Type)` — two of them for a single
`engine.SetValue("Env", typeof(Environment))`. In exchange it preserves nothing under Native AOT: ILC
already keeps the nested types of a type whose metadata it emits, measured on the published binary for
six candidates with the annotation present and absent. So the requirement is stated inside Jint where
the lookup happens, and the two `IL2072` it raises against `TypeReference.cs` are two of the
diagnostics §6.4 counts. This is the `Delegate` trap in §6.4 again, and the choice was not to add a
second one.

### 6.7 The annotation contract is measured ([#3479](https://github.com/sebastienros/jint/issues/3479))

Everything above [§6.3](#6-3-apis-that-now-warn) says about `SetValue<T>` preserving what Jint reflects
over used to be a claim no run checked. `Jint.AotExample` roots both assemblies it publishes, so every
host type its probes registered was preserved by the root and no probe could tell the annotation from it.
There is now a second project, `Jint.AotExample.UnrootedHost`, that the AOT leg publishes and deliberately
does **not** root, and four probes over it. Nothing in your code changes; what changes is that the two
sentences below are now the output of a native binary rather than prose.

**What the annotation does buy you.** Registering an unrooted host type through `SetValue<T>` — the
overload C# picks whenever the static type at the call site is the host type — preserves its public
property, field and method, and preserves enough of an `IReadOnlyList<T>` implementation for `.length` and
the `Array.prototype` generics to work. Delete the `[DynamicallyAccessedMembers]` from `SetValue<T>` and
those probes fail with `undefined` and `0`, along with `Dictionary<string, object>` and
`Dictionary<string, int>`, which are framework types the example does not root either.

**What it does not, and there are two.** Registering the same object through `SetValue(string, object?)`
preserves nothing: the member reads `undefined`, script sees a property that is not there, and no
diagnostic anywhere reports it. That is the silent wrong answer §6.4 is about, and it is now pinned as an
executable entry rather than described. And a member reachable **only through an explicit interface
implementation** reads `undefined` too, with the annotation present: `Interfaces` asks for the implemented
interfaces, not for their members, so the walk that would find it has no metadata to read. Both close the
same way, and it is the way §6.4 already gives:

```xml
<ItemGroup>
  <TrimmerRootAssembly Include="YourAssembly" />
</ItemGroup>
```

If you cannot root the whole assembly, an explicit interface member is reachable again as soon as anything
in your program names it with a constant token — `typeof(IYourInterface).GetProperties()` is enough,
because that *is* a request to preserve them.

### 6.8 Reflection-free managed trimming ([#4371](https://github.com/sebastienros/jint/pull/4371))

**New public configuration:** the runtime configuration option `Jint.Runtime.Interop.ReflectionEnabled`. It is
read once per process, defaults to `true`, and nothing changes for a host that never sets it. A host that talks
to script only through `JsValue`, `ClrFunction` and explicit `ObjectConverter`s can set it to `false` with
`Trim="true"`, and a fully trimmed publication then removes Jint's reflection-based CLR projection instead of
reporting it:

```xml
<ItemGroup>
  <RuntimeHostConfigurationOption Include="Jint.Runtime.Interop.ReflectionEnabled" Value="false" Trim="true" />
</ItemGroup>
```

Script itself, `JsValue` values and callbacks, explicit `ObjectConverter`s, and booleans, numeric primitives,
characters and strings through `JsValue.FromObject` keep working. Everything else that would have reflected throws
`NotSupportedException` with a message naming the switch, and *when* it throws depends on what asked for it:

| what | when it throws |
| --- | --- |
| `Interop.Enabled = true`, `AllowClr()`, `Interop.AllowOperatorOverloading = true` | at engine construction |
| `AddExtensionMethods(...)` | at engine construction |
| `JsValue.FromObject` over a CLR object no `ObjectConverter` handles | at that conversion |
| `ObjectWrapper.Create`, including from a custom `WrapObjectHandler` | at that call |
| an argument that needs coercion, or a return value that is not a scalar | at the call that converts it |

Two registrations **half-work**, and they are the ones to check first:

* **`SetValue(string, Delegate)`** registers, and a call works while every argument already is its parameter's
  type: `JsValue`, `double`, `bool`, string and integer parameters and an `Action` are fine. An argument that needs
  coercion — `1.5` for an `int` parameter, `'1'` for a number — throws at the call, and so does a return value that
  is not a scalar. Register a `ClrFunction` when you need either.
* **`TypeReference.CreateTypeReference<T>`** and `SetValue(string, Type)` resolve the type and its static members,
  but `new T()` throws, because the constructed instance has no projection.

Both still reach Jint's reflection lanes directly rather than through the switch, so a trimmed publication that
uses either keeps the trim-analysis warnings the switch otherwise removes. A strict publication like
`Jint.TrimmedExample` registers `ClrFunction`s instead.

Operator overloading is not merely rejected at construction: with the switch off, no CLR operator is ever resolved.
[`Jint.TrimmedExample`](https://github.com/sebastienros/jint/blob/main/Jint.TrimmedExample/README.md) is the
strict, unrooted publication that checks all of this, and the PR CI leg publishes and runs it. This does not
qualify Native AOT, and it does not qualify arbitrary or generated CLR wrappers.

## Keeping this document current

A pull request that changes public API or observable default behaviour adds its own row here, in the
same change. The sections are ordered by what a migrating reader needs first, so put the entry in
the section that matches the *shape* of the break, not the area of the code:

- a member that no longer exists → [Removed API](#2-removed-api);
- a member whose name or signature changed → [Renamed and reshaped API](#3-renamed-and-reshaped-api),
  as before/after code;
- anything that still compiles and behaves differently → [Breaking without a signature
  change](#4-breaking-without-a-signature-change), with the default before, the default after, and
  the one line that restores the old behaviour.

Cite the pull request. Keep the entry to what an embedder has to do — the reasoning belongs in the
pull request, and the reference material belongs in `README.md`.

**Numbering is assigned at merge, not at authoring.** Several pull requests are usually in flight at
once, each picking what looked like the next free subsection number when it was written, so the
number is stale by the time it lands — and because two of them edit different parts of this file,
git merges them cleanly and the duplicate only shows up in the rendered document. Whoever merges
second renumbers, and repoints any `[§x.y](#xy-...)` link to the section. A collision that reaches
`main` is a docs fix, not a rewrite of the section.

**A rebase preserves a section's position, not its rank.** Renumbering the heading is only half of
it: git replays the section where it sat, so once a lower-numbered section lands on `main` underneath
a branch, that branch's entry ends up *above* it — distinct numbers, no conflict to resolve, and a
document whose numbers run backwards. This happened during the v5 campaign to a branch that rebased
with no conflict at all, which is exactly the case nothing draws attention to. So after **every**
rebase, not only after one that conflicted, move the section block to the end of its chapter and run
`dotnet test --project Jint.Tests -c Release --filter "FullyQualifiedName~MigrationGuideTests"`; that is what
`SectionNumbersAscendInDocumentOrder` is there to catch.
