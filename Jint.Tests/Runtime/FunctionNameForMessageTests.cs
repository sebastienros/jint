using Jint.Native.Function;

namespace Jint.Tests.Runtime;

/// <summary>
/// <see cref="Function.GetOwnFunctionNameForMessage"/> exists to render a name inside an error message
/// without running script — so it must never throw itself. A function keeps its <c>name</c> as a plain value until
/// something asks for the descriptor, and both have to be quoted.
/// </summary>
public class FunctionNameForMessageTests
{
    [Test]
    public void ANameThatNothingHasReadIsQuoted()
    {
        using var engine = new Engine();

        var function = (Function) engine.Evaluate("(function foo() {})");

        Assert.That(function.GetOwnFunctionNameForMessage(), Is.EqualTo("foo"));
    }

    [Test]
    public void AMaterializedNameIsQuoted()
    {
        using var engine = new Engine();

        var function = (Function) engine.Evaluate("const f = function foo() {}; void f.name; f");

        Assert.That(function.GetOwnFunctionNameForMessage(), Is.EqualTo("foo"));
    }
}
