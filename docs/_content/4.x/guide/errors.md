---
title: Errors
description: Which exception each failure gives, and how scripts and .NET code exchange errors.
---
<!-- snippet: v4-catch -->
```csharp
try
{
    engine.Execute("throw new TypeError('invalid input')", "rules.js");
}
catch (JavaScriptException exception)
{
    message = $"{exception.Location.SourceFile}, line {exception.Location.Start.Line}: {exception.Error}";
    // rules.js, line 1: TypeError: invalid input
}
```
<!-- endSnippet -->

| Failure | Exception |
|---|---|
| The script throws, or it has a syntax error | `JavaScriptException` |
| `PrepareScript` or `PrepareModule` finds a syntax error | `ScriptPreparationException` |
| A promise is rejected, or waiting takes too long | [`PromiseRejectedException`](async.md#handle-failures) |
| A limit is reached | See [Limits](constraints.md) |
| Your own method throws | The same exception, unchanged |

`JavaScriptException` has `Error` (the value that was thrown), `Location` and `JavaScriptStackTrace`. `GetJavaScriptErrorString()` gives the message with the stack. It always starts with `Error:`, also for a `TypeError`; `Error.ToString()` has the right name.

## Exceptions of your own code

By default, an exception of a .NET method goes through the script to your code. The script cannot catch it.

`CatchClrExceptions` makes it a JavaScript `Error`, which the script can catch. The function decides for each exception:

<!-- snippet: v4-catch-clr -->
```csharp
var engine = new Engine(options =>
    options.CatchClrExceptions(exception => exception is XmlException));
```
<!-- endSnippet -->

Without an argument, `CatchClrExceptions()` does this for all exceptions of your code. Limits are not affected.

:::caution[The script reads the message]
The JavaScript error has the message of the .NET exception. It can contain file paths, addresses or SQL.
:::

An exception inside a `Task` always reaches the script. See [Await .NET methods](async.md#await-net-methods).

## Get the original exception

<!-- snippet: v4-original-exception -->
```csharp
try
{
    engine.Evaluate(script);
}
catch (JavaScriptException exception)
    when (JintException.TryGetClrException(exception, out var clrException))
{
    original = clrException; // for example the XmlException
}
```
<!-- endSnippet -->

This also works when the script catches the error and throws it again, or uses it as the `cause` of a new error. Scripts cannot read the .NET exception from the error object. The exception stays in memory as long as the error does.

| Method of `JintException` | Gives |
|---|---|
| `TryGetClrException` (since 4.16) | The .NET exception behind a JavaScript error |
| `TryGetJavaScriptLocation` (since 4.9) | The position in the script, also for an exception of your own code |
| `TryGetJavaScriptCallStack` (since 4.9) | The JavaScript stack, also for an exception of your own code |
| `TryGetClrType`, `TryGetClrMemberName` (since 4.10) | The type and the member of a call that found no overload |

`options.ChainClrExceptions()` (since 4.16) also sets the exception as `InnerException`, so that logs show it. It is off by default, because the text then contains .NET stack traces.

`DecorateClrExceptionErrors` (since 4.6) changes the error that the script gets, for example to add an error code.

## Throw a JavaScript error

<!-- snippet: v4-throw-error -->
```csharp
var engine = new Engine();

engine.SetValue("parse", new Action<string>(text =>
{
    try
    {
        new XmlDocument().LoadXml(text);
    }
    catch (XmlException exception)
    {
        throw new JavaScriptException(engine.Intrinsics.Error, "Not valid XML", exception);
    }
}));
```
<!-- endSnippet -->

The script gets an `Error` with your message, and you still get the original exception. `Intrinsics` has the constructors `Error` and `TypeError`.

Do not throw `new JavaScriptException(JsValue.FromObject(engine, exception))`. The value is not an `Error`, and the script can read the stack trace and the inner exceptions.
