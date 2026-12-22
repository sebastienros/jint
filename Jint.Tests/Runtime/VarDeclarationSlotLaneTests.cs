#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// <c>var x = expr</c> inside a function may store straight into the slot of <c>x</c>. These pin the
/// shapes where it must store somewhere else, or must not take that route at all, so the answer stays the
/// one the general path gives.
/// </summary>
public class VarDeclarationSlotLaneTests
{
    [Test]
    public void CatchParameter()
    {
        var result = new Engine().Evaluate("(function(){var r;try{throw 'a'}catch(x){var x='b';r=x}return r+','+x})()");

        result.AsString().Should().Be("b,undefined");
    }

    [Test]
    public void WithObject()
    {
        var result = new Engine().Evaluate("(function(){var o={x:1};with(o){var x=2}return o.x+','+x})()");

        result.AsString().Should().Be("2,undefined");
    }

    [Test]
    public void EvalInInitializer()
    {
        var result = new Engine().Evaluate("(function(){var x=(eval('var x=5'),x+1);return x})()");

        result.AsNumber().Should().Be(6);
    }

    [TestCase(false, 2)]
    [TestCase(true, 1)]
    public void MappedArguments(bool strict, int expected)
    {
        var engine = new Engine(options => options.Strict = strict);

        var result = engine.Evaluate("(function(a){var a=2;return arguments[0]})(1)");

        result.AsNumber().Should().Be(expected);
    }

    [Test]
    public void Recursion()
    {
        var result = new Engine().Evaluate("function f(n){var r=n;if(n>0){var i=f(n-1);r=r+i}return r} f(4)");

        result.AsNumber().Should().Be(10);
    }

    [Test]
    public void Generator()
    {
        var result = new Engine().Evaluate("function*g(){var x=yield 1;return x} var i=g();i.next();i.next(7).value");

        result.AsNumber().Should().Be(7);
    }

    [Test]
    public void RejectedAwait()
    {
        var result = new Engine().Evaluate("async function f(){var x=1;try{var x=await Promise.reject(0)}catch{}return x} f()");

        result.UnwrapIfPromise().AsNumber().Should().Be(1);
    }
}
