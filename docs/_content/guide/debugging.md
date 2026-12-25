---
title: "Debugging"
description: "Stop a script at a line or at an exception, and look at its variables from your own tool."
---
To debug with Chrome or an editor, use [Jint.DevTools](../packages/jint-devtools/index.md). To build a tool of your own,
use `engine.Debugger`:

```csharp
var engine = new Engine(options => options.Debugger.Enabled = true);

engine.Debugger.PauseOnExceptions = ExceptionPauseMode.Uncaught;
engine.Debugger.Break += (sender, info) =>
{
    if (info.PauseType == PauseType.Exception)
    {
        var thrown = info.ThrownValue;
        var total = engine.Debugger.Evaluate("total", info.CallStack[0]);
    }

    return StepMode.Unchanged;
};
```

The script stops before it leaves the function that threw, so its variables still have their values.

- `PauseOnExceptions` is `None` by default. The others are `Uncaught`, `Caught` and `All`.
- `StepMode.Unchanged` continues without ending a step that is in progress.
- `Evaluate` takes any frame of `info.CallStack`. A frame is valid only until the handler returns.
- An exception in an `async` function counts as uncaught, because it becomes a rejection.

## Set a breakpoint on a line

A breakpoint must match the exact start of a statement. Let Jint find it:

```csharp
var prepared = Engine.PrepareScript(source, "app.js");

if (DebugHandler.FindStepLocation(prepared.Program, line: 12, column: 0) is { } location)
{
    var target = location.ToBreakLocation();
    engine.Debugger.BreakPoints.Set(new BreakPoint(target.Source, target.Line, target.Column));
}
```

`DebugHandler.GetStepLocations(prepared.Program)` lists every position where the engine can stop.

## Find the script of a function

Two scripts can have the same source name. `Program` identifies one parse. `Function`, `CallFrame`, and the entries of
[profiles](profiling.md) and [coverage](code-coverage.md) have it. It is `null` for built-ins, host functions and `eval`.

With `Options.RetainFunctionSourceText`, `engine.Advanced.TryGetSourceText(program, out var text)` returns the source.

## Describe a value

`ValueInspector.Describe(value)` returns a short description of any value and runs no script. For a function you get its
name. With `new ValueInspectorOptions { FunctionSourceText = true }` you get its source, if
`Options.RetainFunctionSourceText` is on. This API is a preview: add `JINT0002`
to `NoWarn`.
