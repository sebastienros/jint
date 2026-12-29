#nullable enable

using Jint.Native;
using Jint.Runtime;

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

    [TestCase("Construct", "Number", "Symbol()", "TypeError", "Cannot convert a Symbol value to a number")]
    [TestCase("Construct", "Date", "Symbol()", "TypeError", "Cannot convert a Symbol value to a number")]
    [TestCase("Call", "Math.abs", "Symbol()", "TypeError", "Cannot convert a Symbol value to a number")]
    [TestCase("Call with this", "Math.abs", "Symbol()", "TypeError", "Cannot convert a Symbol value to a number")]
    [TestCase("Invoke", "parseInt", "Symbol()", "TypeError", "Cannot convert a Symbol value to a string")]
    [TestCase("Invoke", "BigInt", "'x'", "SyntaxError", "Cannot convert x to a BigInt")]
    [TestCase("extension", "Math.abs", "Symbol()", "TypeError", "Cannot convert a Symbol value to a number")]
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

    [Test]
    public async Task AnAsyncEntryPutsItOnTheTask()
    {
        var engine = new Engine();

        var task = engine.InvokeAsync("parseInt", engine.Evaluate("Symbol()"));

        var act = async () => await task;
        await act.Should().ThrowExactlyAsync<JavaScriptException>();
    }

    [Test]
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
}
