---
title: Run scripts
description: Execute a script, evaluate an expression, call a JavaScript function and prepare code that runs often.
---
<!-- snippet: v4-evaluate -->
```csharp
var engine = new Engine();

engine.Execute("function square(x) { return x * x; }", "math.js");
double result = engine.Evaluate("square(6)").AsNumber(); // 36
```
<!-- endSnippet -->

| Method | Use it to | Returns |
|---|---|---|
| `Execute(code, source)` | Run statements and declare functions | The engine |
| `Evaluate(code, source)` | Get the value of the last expression | `JsValue` |
| `Invoke(name or value, arguments)` | Call a function with .NET arguments | `JsValue` |
| `Call(value, arguments)` | Call a function with `JsValue` arguments | `JsValue` |

`source` is optional. It is the name of the script in error positions and stack traces.

Globals stay in the engine: the next call sees them. A second `let`, `const` or `class` with the same name fails, so a script with a top-level `let` runs only once in an engine. [Restore the globals](performance.md#reuse-an-engine) to run it again.

## Call a JavaScript function

<!-- snippet: v4-invoke -->
```csharp
var engine = new Engine()
    .Execute("""
        function add(a, b) { return a + b; }
        const api = { twice: x => x * 2 };
        """);

double sum = engine.Invoke("add", 1, 2).AsNumber(); // 3

// A const, a let or a nested function: evaluate it, then invoke the value.
JsValue twice = engine.Evaluate("api.twice");
double result = engine.Invoke(twice, 21).AsNumber(); // 42
```
<!-- endSnippet -->

- The name in `Invoke` is one global property. `"api.twice"` is not found.
- `var` and `function` make global properties. `let`, `const` and `class` do not: `GetValue("name")` gives `undefined` for them. Use `Evaluate("name")`.
- A value that is not a function gives a `JavaScriptException`: `Can only invoke functions`.

:::caution[Call with a string runs code]
`engine.Call("name", …)` runs its text as JavaScript and calls the result. The same is true for `engine.Construct("Name", …)`. Never pass text from a user. Use `Invoke` for a function name.
:::

## Prepare code that runs often

`PrepareScript` parses the code once. The result is thread-safe, and you can share it between engines.

<!-- snippet: v4-prepare -->
```csharp
// Parsed once. Any engine on any thread can run it.
private static readonly Prepared<Script> Rule =
    Engine.PrepareScript("order.Total > 100", source: "rule.js", strict: true);

public static bool IsLarge(Order order)
{
    var engine = new Engine().SetValue("order", order);
    return engine.Evaluate(in Rule).AsBoolean();
}
```
<!-- endSnippet -->

- `options.Strict()` of the engine does not change prepared code. Pass `strict: true` here.
- A syntax error gives a `ScriptPreparationException`.
- `Engine.PrepareModule` does the same for a [module](modules.md#share-modules-between-engines).

Only the prepared code can be shared. The objects that a script creates belong to one engine.

## Evaluate an expression for many objects

Make the expression a function. It creates no globals, and it is parsed once.

<!-- snippet: v4-context -->
```csharp
var engine = new Engine();
JsValue total = engine.Evaluate("(ctx) => ctx.price * ctx.quantity");

double first = engine.Invoke(total, new { price = 4, quantity = 3 }).AsNumber(); // 12
double second = engine.Invoke(total, new { price = 5, quantity = 2 }).AsNumber(); // 10
```
<!-- endSnippet -->

A .NET function cannot see the local variables of the script that calls it. Pass them as arguments.

## Use strict mode

`options.Strict()` runs scripts in strict mode. It is off by default. Strict mode is faster, and it turns some silent mistakes into errors, such as a write to a read-only property.
