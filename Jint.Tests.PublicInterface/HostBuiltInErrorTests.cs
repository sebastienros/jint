#nullable enable

using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// A built-in that a host calls itself fails with a <see cref="JavaScriptException"/>, as it does when a script calls it.
/// </summary>
public class HostBuiltInErrorTests
{
    private static readonly Dictionary<string, Func<Engine, JsValue, JsValue, JsValue>> Entries = new()
    {
        ["Construct"] = static (engine, function, argument) => engine.Construct(function, argument),
        ["Call"] = static (engine, function, argument) => engine.Call(function, argument),
        ["Call with this"] = static (engine, function, argument) => engine.Call(function, JsValue.Undefined, [argument]),
        ["Invoke"] = static (engine, function, argument) => engine.Invoke(function, argument),
        ["extension"] = static (_, function, argument) => function.Call(argument),
    };

    [Theory]
    [InlineData("Construct", "Number", "Symbol()", "TypeError", "Cannot convert a Symbol value to a number")]
    [InlineData("Construct", "Date", "Symbol()", "TypeError", "Cannot convert a Symbol value to a number")]
    [InlineData("Call", "Math.abs", "Symbol()", "TypeError", "Cannot convert a Symbol value to a number")]
    [InlineData("Call with this", "Math.abs", "Symbol()", "TypeError", "Cannot convert a Symbol value to a number")]
    [InlineData("Invoke", "parseInt", "Symbol()", "TypeError", "Cannot convert a Symbol value to a string")]
    [InlineData("Invoke", "BigInt", "'x'", "SyntaxError", "Cannot convert x to a BigInt")]
    [InlineData("extension", "Math.abs", "Symbol()", "TypeError", "Cannot convert a Symbol value to a number")]
    public void ABuiltInFailsWithAJavaScriptException(string entry, string function, string argument, string name, string message)
    {
        foreach (var limited in new[] { false, true })
        {
            var engine = new Engine(options =>
            {
                if (limited)
                {
                    options.LimitMemory(64_000_000);
                }
            });

            var call = () => Entries[entry](engine, engine.Evaluate(function), engine.Evaluate(argument));

            var exception = call.Should().ThrowExactly<JavaScriptException>().WithMessage(message).Which;
            exception.Error.Get("name").AsString().Should().Be(name);
            engine.Evaluate("1 + 1").AsNumber().Should().Be(2);
        }
    }

    private static readonly Dictionary<string, Action<ObjectInstance, string, JsValue>> Writes = new()
    {
        ["Set"] = static (target, name, value) => target.Set(name, value),
        ["Set, throwing"] = static (target, name, value) => target.Set(name, value, throwOnError: true),
        ["Set with receiver"] = static (target, name, value) => target.Set(name, value, target),
        ["DefineOwnProperty"] = static (target, name, value) => target.DefineOwnProperty(name, new PropertyDescriptor(value, PropertyFlag.None)),
        ["indexer"] = static (target, name, value) => target[name] = value,
    };

    public static MatrixTheoryData<string, string> WritesOfAValueThatFailsToConvert { get; } = new(
        Writes.Keys,
        [
            "[1, 2]|length|Symbol()|TypeError|Cannot convert a Symbol value to a number",
            "[1, 2]|length|1n|TypeError|Cannot convert a BigInt value to a number",
            "[1, 2]|length|({ valueOf: () => Symbol() })|TypeError|Cannot convert a Symbol value to a number",
            "new Uint8Array(1)|0|Symbol()|TypeError|Cannot convert a Symbol value to a number",
            "new Uint8Array(1)|0|({ valueOf: () => 1n })|TypeError|Cannot convert a BigInt value to a number",
            "new BigInt64Array(1)|0|1|TypeError|Cannot convert a Number to a BigInt",
            "new BigInt64Array(1)|0|'x'|SyntaxError|Cannot convert x to a BigInt",
        ]);

    [Theory]
    [MemberData(nameof(WritesOfAValueThatFailsToConvert))]
    public void AWriteThatConvertsItsValueFailsWithAJavaScriptException(string write, string row)
    {
        var parts = row.Split('|');
        var engine = new Engine();
        var target = engine.Evaluate(parts[0]).AsObject();
        var value = engine.Evaluate(parts[2]);

        var act = () => Writes[write](target, parts[1], value);

        var exception = act.Should().ThrowExactly<JavaScriptException>().WithMessage(parts[4]).Which;
        exception.Error.Get("name").AsString().Should().Be(parts[3]);
        engine.Evaluate("1 + 1").AsNumber().Should().Be(2);
    }

    [Theory]
    [InlineData("new Uint8Array(1)[0] = Symbol();")]
    [InlineData("new BigInt64Array(1)[0] = 'x';")]
    [InlineData("[].length = Symbol();")]
    [InlineData("BigInt('x');")]
    public void AConversionThatFailsInAScriptHasAPosition(string statement)
    {
        var act = () => new Engine().Evaluate("var a = 1;\n" + statement, "rules.js");

        var exception = act.Should().ThrowExactly<JavaScriptException>().Which;
        exception.Location.Start.Line.Should().Be(2);
        exception.Location.SourceFile.Should().Be("rules.js");
    }

    [Fact]
    public void AnElementWrittenByItsIndexFailsWithAJavaScriptException()
    {
        var engine = new Engine();
        var array = (JsTypedArray) engine.Evaluate("new Uint8Array(1)");
        var symbol = engine.Evaluate("Symbol()");

        var act = () => array[0] = symbol;

        act.Should().ThrowExactly<JavaScriptException>().WithMessage("Cannot convert a Symbol value to a number");
    }

    /// <summary>On 4.x an async entry throws what its synchronous part throws, and does not put it on the task.</summary>
    [Fact]
    public void AnAsyncEntryThrowsItToo()
    {
        var engine = new Engine();
        var argument = engine.Evaluate("Symbol()");

        Action act = () => _ = engine.InvokeAsync("parseInt", argument);

        act.Should().ThrowExactly<JavaScriptException>().WithMessage("Cannot convert a Symbol value to a string");
    }

    [Fact]
    public void AScriptAroundTheHostCatchesTheSameError()
    {
        var engine = new Engine();
        string? seenByHost = null;
        engine.SetValue("abs", new Func<JsValue, JsValue>(value =>
        {
            try
            {
                return engine.Call(engine.Evaluate("Math.abs"), value);
            }
            catch (JavaScriptException exception)
            {
                seenByHost = exception.Message;
                throw;
            }
        }));

        var result = engine.Evaluate("try { abs(Symbol()); } catch (e) { (e instanceof TypeError) + e.message; }").AsString();

        result.Should().Be("trueCannot convert a Symbol value to a number");
        seenByHost.Should().Be("Cannot convert a Symbol value to a number");
    }

    /// <summary>
    /// The clean-up of the host runs script while the error of the built-in is on its way. An exception that script cannot
    /// catch comes and is replaced there, so it is not what the host gets.
    /// </summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void AnExceptionThatACleanUpReplacesIsNotWhatTheHostGets(bool scriptCatches, bool cleanUpThrowsOfTheHost)
    {
        var expected = OutcomeOfAFailingStep(scriptCatches, cleanUpThrowsOfTheHost, interrupted: false);
        if (scriptCatches)
        {
            expected.Should().Be("JavaScriptException: Cannot convert a Symbol value to a number");
        }

        OutcomeOfAFailingStep(scriptCatches, cleanUpThrowsOfTheHost, interrupted: true).Should().Be(expected);
    }

    private static string OutcomeOfAFailingStep(bool scriptCatches, bool cleanUpThrowsOfTheHost, bool interrupted)
    {
        var engine = InterruptibleEngine.Create(Interruption.HostException, options =>
        {
            if (cleanUpThrowsOfTheHost)
            {
                // Script can catch the one of the clean-up, but not the one that interrupts.
                options.CatchClrExceptions(static exception => exception is IOException);
            }
        });

        engine.SetValue("cleansUp", new ClrFunction(engine, "cleansUp", (_, arguments) =>
        {
            try
            {
                return engine.Call(arguments[0]);
            }
            finally
            {
                throw cleanUpThrowsOfTheHost
                    ? new IOException("clean-up failed")
                    : new JavaScriptException(engine.Intrinsics.Error, "clean-up failed");
            }
        }));
        engine.SetValue("failsToConvert", new Func<JsValue, Action, IEnumerable<int>>(FailsToConvert));
        engine.Execute($$"""
            state.passes = {{(interrupted ? "false" : "true")}};
            function act() { {{(scriptCatches ? "try { cleansUp(stop); } catch { }" : "cleansUp(stop);")}} }
            """);
        var builtIn = engine.Evaluate("Array.from.bind(null, failsToConvert(Symbol(), act))");

        try
        {
            engine.Call(builtIn);
            return "no exception";
        }
        catch (Exception e)
        {
            return e.GetType().Name + ": " + e.Message;
        }
    }

    private static IEnumerable<int> FailsToConvert(JsValue symbol, Action act)
    {
        try
        {
            TypeConverter.ToNumber(symbol);
        }
        finally
        {
            act();
        }

        yield return 1;
    }
}
