---
title: Names
description: Every public name that changed between Jint 4.x and 5, with its new one.
---
The behavior is the same unless the table says so.

The properties in the table of options already exist in the newest 4.x, so you can change to them before you upgrade.
The new method names exist only in 5.

## Options

Settings are properties now. A callback with more than one of them needs braces:

```csharp
// 4.x
var engine = new Engine(options => options
    .Strict()
    .AllowClrWrite()
    .LimitRecursion(64)
    .MaxStatements(100_000));
```

```csharp
// 5
var engine = new Engine(options =>
{
    options.Strict = true;
    options.Interop.AllowWrite = true;
    options.Constraints.MaxRecursionDepth = 64;
    options.LimitStatements(100_000);
});
```

| 4.x | 5 |
|---|---|
| `Strict()` | `Strict = true` |
| `Culture(c)` | `Culture = c` |
| `LocalTimeZone(tz)` | `TimeZone = tz` |
| `RetainFunctionSourceText()` | `RetainFunctionSourceText = true` |
| `EnableModules(…)` | `UseModules(…)` |
| `MaxStatements(n)` | `LimitStatements(n)`, the number is required |
| `TimeoutInterval(t)` | `LimitExecutionTime(t)`, which [does not count waiting](limits.md) |
| `CancellationToken(token)` | `ObserveCancellation(token)` |
| `Constraint(c)` | `AddConstraint(c)` |
| `WithoutConstraint(p)` | `RemoveConstraints(p)` |
| `LimitRecursion(n)` | `Constraints.MaxRecursionDepth = n` |
| `RegexTimeoutInterval(t)` | `Constraints.RegexTimeout = t` |
| `MaxArraySize(n)` | `Constraints.MaxArraySize = n` |
| `MaxJsonParseDepth(n)` | `Json.MaxParseDepth = n` |
| `AllowClrWrite()` | `Interop.AllowWrite = true` |
| `AllowOperatorOverloading()` | `Interop.AllowOperatorOverloading = true` |
| `PreferJsPrototypeMethods()` | `Interop.PreferJsPrototypeMethods = true` |
| `CatchClrExceptions(handler)` | `Interop.ExceptionHandler = handler` |
| `ChainClrExceptions()` | `Interop.ChainClrExceptionAsInnerException = true` |
| `SetWrapObjectHandler(h)` | `Interop.WrapObjectHandler = h` |
| `SetBuildCallStackHandler(h)` | `Interop.BuildCallStackHandler = h` |
| `SetMemberAccessor(a)` | `Interop.MemberAccessor = a` |
| `SetTypeResolver(r)` | `Interop.TypeResolver = r` |
| `DecorateClrExceptionErrors(d)` | `Interop.ClrExceptionErrorDecorator = d` |
| `DecorateClrResolutionErrors(d)` | `Interop.ClrResolutionErrorDecorator = d` |
| `SetReferencesResolver(r)`, `ReferenceResolver = r` | `SetReferenceResolver(r)`, or `SetReferenceResolver(r, interests)` |
| `DebugMode()` | `Debugger.Enabled = true` |
| `InitialStepMode(m)` | `Debugger.InitialStepMode = m` |
| `DebuggerStatementHandling(h)` | `Debugger.StatementHandling = h` |
| `DisableStringCompilation()` | `Host.StringCompilationAllowed = false` |
| `StringCompilationAllowed = b` | `Host.StringCompilationAllowed = b` |
| `Interop.AllowedAssemblies = list` | `Interop.AllowedAssemblies.Clear()`, then `Add(…)` |
| `Json = new Options.JsonOptions { … }` | `Json.MaxParseDepth = n` |

## Engine

| 4.x | 5 |
|---|---|
| `Call("name", …)` | `Invoke("name", …)` |
| `Construct("Name", …)` | `Construct(engine.Evaluate("Name"), …)` |
| `Evaluate(code, parsingOptions)` | `Evaluate(code, parsingOptions: options)` |
| `Execute(code, parsingOptions)` | `Execute(code, parsingOptions: options)` |
| `Advanced.ProcessTasks()` | `Tasks.ProcessTasks()` |
| `Advanced.RegisterPromise()` | `Tasks.RegisterPromise()` |
| `Advanced.PromiseRejectionTracker` | `Tasks.PromiseRejectionTracker` |
| `Advanced.StackTrace` | `Diagnostics.StackTrace` |
| `Advanced.HostDefined` | `HostDefined` |
| `Advanced.AddLazyGlobal(…)` | `AddLazyGlobal(…)` |
| `Advanced.GetObjectRepresentation(o)` | `Diagnostics.GetObjectRepresentation(o)`, needs [`JINT0001`](errors.md) |
| `Advanced.GetInteropConversionDiagnostics()` | `Diagnostics.GetInteropConversionDiagnostics()`, needs [`JINT0001`](errors.md) |

## Types and members

| 4.x | 5 |
|---|---|
| `IObjectConverter` | `ObjectConverter`, a base class |
| `ITypeConverter` | `ClrTypeConverter`, a base class |
| `Runtime.Modules.Module` | `ModuleRecord` |
| `Runtime.Modules.CyclicModule` | `CyclicModuleRecord` |
| `JsValueExtensions.IsString(value)` and other static calls | `value.IsString()` |
| `value.As<T>()`, `AsInstance<T>()`, `TryCast<T>()` | `value as T` |
| `FastSetProperty(…)` | `DefineOwnPropertyUnchecked(…)` |
| `FastSetDataProperty(…)` | `DefineOwnDataPropertyUnchecked(…)` |
| `TypeConverter.CheckObjectCoercible` | `TypeConverter.RequireObjectCoercible` |
| `TypeConverter.ToObject(realm, …)` | `TypeConverter.ToObject(engine, …)` |
| `TypeConverter.ToIndex(realm, …)` | `TypeConverter.ToIndex(engine, …)` |
| `PropertyDescriptor.ToPropertyDescriptor(realm, …)` | `PropertyDescriptor.ToPropertyDescriptor(engine, …)` |
| `arguments.Skip(n)` | `arguments.Skip(n).ToArray()` with `using System.Linq;` |
| `Arguments.From(a, b)` | `new JsValue[] { a, b }` |
| `new JsMap(engine, realm)` | `(JsMap) engine.Construct(engine.Intrinsics.Map)` |
| `Function` as a base class | `HostFunction`, override `Invoke` |
| `ref exception.Location` | `exception.Location`, a value |
| `ICldrProvider.GetSupportedCalendars()` | `ICalendarProvider.GetSupportedCalendars()` |

## Removed without a replacement

| Removed | Why you do not need it |
|---|---|
| `JsRegExp.Value`, `JsRegExp.ParseResult` | Patterns no longer run on .NET `Regex`. Read `Source` and `Flags` |
| `CompileRegex` of the parsing options | It controlled the use of .NET `Regex`, which script patterns no longer run on. Remove it |
| `JsValue` as `IConvertible` | Use `AsNumber()`, `AsBoolean()` or `ToObject()`. `Convert.ToInt32(value)` still compiles, but throws an `InvalidCastException` |
| `ICldrProvider`: plural, subtag, compact and date pattern members, with the types `CompactPatterns` and `DateTimePatterns` | Jint has this data itself |
| `WeekInfo.MinimalDays` | Scripts could not read it |
| Public constructors of `Realm`, `GlobalSymbolRegistry`, `ManualPromise`, `BindFunction` and `Engine.ModuleOperations` | The engine creates these objects. For a promise call `engine.Tasks.RegisterPromise()` |
| `AstExtensions.GetKey`, `DeclarationBindingType` | Internal helpers |
