---
title: "Errors and diagnostics"
description: "Which exception each kind of failure gives, and how to read the position in the script."
---
JavaScript throws surface as `JavaScriptException`:

```csharp
try
{
    engine.Execute("throw new TypeError('invalid input')", "rules.js");
}
catch (JavaScriptException exception)
{
    Console.WriteLine(exception.Location);
    Console.WriteLine(exception.GetJavaScriptErrorString());
}
```

Use the overload taking `ResultLimits` when error text itself must be bounded.

Promise rejection through async APIs produces the corresponding faulted `Task`; an explicitly unwrapped
rejected promise raises `PromiseRejectedException`. Constraint and parsing-limit exceptions are host control
flow, not catchable script errors.

## CLR exceptions

By default, an exception from a host delegate, reflected member, or proxy trap bubbles directly to the host.
The script cannot catch it:

```csharp
var engine = new Engine()
    .SetValue("parse", new Action<string>(ParseDocument));
```

Opt in when selected CLR failures should become JavaScript `Error` values:

```csharp
var engine = new Engine(options =>
    options.Interop.ExceptionHandler =
        exception => exception is not OperationCanceledException);
```

Use `options.CatchClrExceptions()` when every CLR exception should be converted. Cancellation, timeout, memory,
statement, and recursion-limit exceptions always remain host control flow, also a `TimeoutException` or
`OperationCanceledException` that your own method throws.

An exception from a string indexer that hides a property, a conversion operator, or an `IConvertible` while Jint chooses
an overload only means that there is no value. A limit or a cancellation of the engine still reaches the host from there,
and so do a `PlatformNotSupportedException`, a `RegexMatchTimeoutException` and an `OutOfMemoryException`.

Script-visible messages are redacted by default. A JavaScript error, such as the `TypeError` of a failed
`TypeConverter.ToNumber`, keeps its kind. The original CLR exception remains host-only and can be recovered:

```csharp
try
{
    engine.Evaluate(script);
}
catch (JavaScriptException exception)
    when (JintException.TryGetClrException(exception, out var clrException))
{
    logger.LogError(clrException, "Host call failed");
}
```

`ExposeDetailedErrors` restores host exception, loader, and overload-resolution details. Enable it only for
trusted development output because messages may contain paths, URLs, type names, signatures, stack traces, or
secrets.

The failure of a `Task` or `ValueTask` that your method returns rejects the promise the script awaits, with or without
`CatchClrExceptions`. The reason is the same redacted `Error`, for a cancelled task too, and for
[a promise of your own](async.md#let-a-script-wait-for-your-code) that you reject with an exception. If the script does
not catch it, the message of the host's `PromiseRejectedException` is just as general: read the original exception with
`TryGetClrException`. A task with several failures gives their `AggregateException`. A `JavaScriptException` thrown in
the task, or passed to reject, reaches the script as the error you chose, unless `CatchClrExceptions` redacts it.

The JavaScript error retains the original exception and everything reachable from it for as long as that error
remains reachable.

## Throw a JavaScript error from host code

Choose the matching intrinsic so script receives a real standard error:

```csharp
engine.SetValue("itemAt", new Func<int, string>(index =>
{
    if ((uint) index >= (uint) items.Count)
    {
        throw new JavaScriptException(
            engine.Intrinsics.RangeError,
            $"index {index} is out of range");
    }

    return items[index];
}));
```

The error constructors are `Error`, `RangeError`, `TypeError`, `ReferenceError`,
`SyntaxError`, `EvalError`, and `UriError`. An overload accepting a CLR exception preserves it for
`TryGetClrException`.

Do not project a CLR exception with `JsValue.FromObject` and throw that value: it is not a JavaScript `Error`
and exposes CLR exception members to script.
