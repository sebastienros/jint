---
title: Untrusted code
description: Settings and duties for scripts that you did not write.
---
:::danger[Jint is not a sandbox of the operating system]
The script runs inside your process, with its rights and its memory. For hostile scripts, use the settings below **and** a separate process or container with few rights and with limits for CPU, memory, files and network.
:::

## Start with these settings

The defaults of 4.x are made for scripts that you trust. Change all of these, then adjust the numbers to your scripts. The sample needs 4.16 or later:

<!-- snippet: v4-untrusted -->
```csharp
public static string RunUntrusted(string source, CancellationToken requestAborted)
{
    // Limits do not cover parsing.
    if (source.Length > 50_000)
    {
        throw new ArgumentException("The script is too long.", nameof(source));
    }

    var deadline = new OperationDeadlineConstraint();

    using var engine = new Engine(options =>
    {
        options.Strict();
        options.DisableStringCompilation(); // eval and new Function
        options.AgentCanSuspend = false; // Atomics.wait

        options.AllowClrWrite(false);
        options.Interop.ArrayConversion = ArrayConversionMode.Copy;

        options.TimeoutInterval(TimeSpan.FromSeconds(2));
        options.MaxStatements(50_000);
        options.LimitMemory(16_000_000);
        options.LimitRecursion(64);
        options.MaxArraySize(100_000);
        options.RegexTimeoutInterval(TimeSpan.FromMilliseconds(250));
        options.Constraints.StackOverflowGuard = true;
        options.Constraints.PromiseTimeout = TimeSpan.FromSeconds(2);
        options.CancellationToken(requestAborted);
        options.Constraint(deadline);
    });

    deadline.Begin(TimeSpan.FromSeconds(3), requestAborted);
    try
    {
        JsValue result = engine.Evaluate(source);

        // Accept only the type that you expect.
        return result.IsString() ? result.AsString() : "";
    }
    finally
    {
        deadline.End();
    }
}
```
<!-- endSnippet -->

Do not add `AllowClr`, modules, `AllowGetType`, `AllowSystemReflection` or the debugger.

## What the defaults allow

| Default of 4.x | What a script can do | Change it with |
|---|---|---|
| .NET objects are writable | Change your data | `AllowClrWrite(false)` |
| .NET arrays are live views (since 4.14) | Change your arrays | `Interop.ArrayConversion = ArrayConversionMode.Copy` |
| No limit for time, statements and memory | Use all of your server | [Limits](constraints.md) |
| No stack guard | End the process with a recursion | `Constraints.StackOverflowGuard = true` |
| `eval` and `new Function` work | Create code that you did not check | `DisableStringCompilation()` |
| `Atomics.wait` works | Block your thread without end | `AgentCanSuspend = false` |
| 10 seconds for each regular expression | Block for a long time with a few patterns | `RegexTimeoutInterval(…)` |

These are already off: .NET namespaces, `GetType()`, reflection, modules, `require` and the debugger.

## What you must do yourself

- **Check the length of the script** before you pass it to Jint. Parsing has no limit.
- **Give away little.** Every object and function that you pass in is a permission. Pass small functions and plain data, not services or database objects. `AllowClrWrite(false)` does not stop methods that change something.
- **Check every argument** in your functions, and who asks. Limit how often they run and how much they return.
- **Limit the memory of the process.** `LimitMemory` [does not stop one large step](constraints.md#know-what-a-limit-does-not-cover).
- **Limit the whole request** with `OperationDeadlineConstraint`. The other limits [start again at each call](constraints.md#limit-several-calls-together).
- **Read results carefully.** Accept the types that you expect. `ToObject()` of a large result is not limited.
- **Use a new engine for each user.** A [global snapshot](performance.md#reuse-an-engine) does not remove changes to `Object.prototype`, modules or your objects.
- **Hide details of errors.** Messages, module names and failed tasks can contain paths, addresses and secrets. Turn on `CatchClrExceptions` only for exceptions with harmless messages.
- **Cancel your own tasks** when the request ends. Jint does not stop them.

## Read more

The [threat model of 4.x](https://github.com/sebastienros/jint/blob/4.x/.github/THREAT_MODEL.md) describes 20 threats, what Jint does about each and what is left to you. Report a vulnerability as the [security policy](https://github.com/sebastienros/jint/security/policy) says, not in a public issue.
