using Jint.Native.Function;
using Jint.Runtime.Interpreter;

namespace Jint.Tests.Runtime;

/// <summary>
/// Functions created by the Function constructor share a definition-level call environment
/// across their one-shot instances; every call must still observe fresh bindings, and
/// closure-capturing bodies must never share state.
/// </summary>
public class DynamicFunctionTests
{
    [Test]
    public void RepeatedDynamicFunctionCallsGetFreshBindings()
    {
        var engine = new Engine(static options => options.Strict = true);
        engine.Execute("""
            var results = [];
            for (var k = 0; k < 5; k++) {
                results.push(new Function("var c = (typeof c === 'undefined') ? 1 : c + 1; return c;")());
            }
            """);

        engine.Evaluate("results.join(',')").AsString().Should().Be("1,1,1,1,1");
    }

    [Test]
    public void ClosureCapturingDynamicFunctionsKeepIndependentEnvironments()
    {
        var engine = new Engine(static options => options.Strict = true);
        engine.Execute("""
            var counters = [];
            for (var k = 0; k < 3; k++) {
                counters.push(new Function("var x = 0; return function () { return ++x; };")());
            }
            var results = [counters[0](), counters[0](), counters[1](), counters[2]()];
            """);

        engine.Evaluate("results.join(',')").AsString().Should().Be("1,2,1,1");
    }

    [Test]
    public void InterleavedInstancesOfTheSameSourceStayIndependent()
    {
        var engine = new Engine(static options => options.Strict = true);
        engine.Execute("""
            var src = "var n = seed; seed = seed + 1; return n;";
            var seed = 10;
            var f1 = new Function(src);
            var f2 = new Function(src);
            var results = [f1(), f2(), f1()];
            """);

        engine.Evaluate("results.join(',')").AsString().Should().Be("10,11,12");
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(4)]
    [TestCase(8)]
    public void SourcesCompiledInTurnAreCachedFromTheirSecondCompile(int sources)
    {
        var engine = new Engine();

        JintFunctionDefinition[] CompileInTurn() => Enumerable.Range(0, sources)
            .Select(i => ((Function) engine.Evaluate($"new Function('a', 'b', 'return a * b + {i}')"))._functionDefinition)
            .ToArray();

        var first = CompileInTurn();
        engine.Realm._dynamicFunctionCache.Should().BeNull("a source seen once is not cached");
        var admitted = CompileInTurn();
        var served = CompileInTurn();

        engine.Realm._dynamicFunctionCache.Should().HaveCount(sources);
        for (var i = 0; i < sources; i++)
        {
            admitted[i].Should().NotBeSameAs(first[i]);
            served[i].Should().BeSameAs(admitted[i]);
        }
    }

    [Test]
    public void SourcesCompiledInTurnKeepTheirOwnParametersAndBodies()
    {
        var engine = new Engine();
        engine.Execute("""
            var results = [];
            for (var i = 0; i < 4; i++) {
                results.push(new Function('a', 'b', 'return a - b')(i, 1));
                results.push(new Function('b', 'a', 'return a - b')(i, 1));
                results.push(new Function('a, b', 'return a - b')(i, 2));
                results.push(new Function('a', 'b = 5', 'return a - b')(i));
            }
            """);

        engine.Evaluate("results.join(',')").AsString().Should().Be("-1,1,-2,-5,0,0,-1,-4,1,-1,0,-3,2,-2,1,-2");
        engine.Realm._dynamicFunctionCache.Should().HaveCount(4);
    }

    [Test]
    public void ASourceCompiledOnceIsNeverCached()
    {
        var engine = new Engine();
        engine.Execute("for (var i = 0; i < 1000; i++) new Function('return ' + i);");

        engine.Realm._dynamicFunctionCache.Should().BeNull();
    }
}
