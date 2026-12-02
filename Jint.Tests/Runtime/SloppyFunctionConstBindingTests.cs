#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// A <c>const</c> declared at the top level of a function body is a strict immutable binding whatever the function's
/// own mode: <a href="https://tc39.es/ecma262/#sec-functiondeclarationinstantiation">FunctionDeclarationInstantiation</a>
/// step 34 performs <c>lexEnv.CreateImmutableBinding(dn, true)</c>, so assigning to it throws a <c>TypeError</c> in
/// sloppy code too. Jint passed the function's strictness on the path it takes when the function's lexical declarations
/// live in a dictionary rather than in slots, which a sloppy function referencing <c>arguments</c> or calling a direct
/// <c>eval</c> takes, and there the assignment was silently ignored (sebastienros/jint#4758).
/// <para>
/// The one immutable binding a sloppy assignment does leave alone is a named function expression's own name
/// (<a href="https://tc39.es/ecma262/#sec-runtime-semantics-instantiateordinaryfunctionexpression">InstantiateOrdinaryFunctionExpression</a>
/// step 3.b: <c>CreateImmutableBinding(name, false)</c>); that stays. A bare identifier as a <c>for-in</c>/<c>for-of</c>
/// head assigned to a <c>const</c> without asking it, in strict code too, and is covered here as well. Every expected
/// value is Node's.
/// </para>
/// </summary>
public class SloppyFunctionConstBindingTests
{
    private static string Run(string body)
    {
        var engine = new Engine();
        return engine.Evaluate($$"""
            (function () {
                try {
                    return String((function () { {{body}} })());
                } catch (e) {
                    return e.constructor.name;
                }
            })()
            """).AsString();
    }

    [Theory]
    [InlineData("arguments; const x = 1; x = 2; return x;")]
    [InlineData("eval(''); const x = 1; x = 2; return x;")]
    [InlineData("arguments; const x = 1; x += 1; return x;")]
    [InlineData("arguments; const x = 1; x++; return x;")]
    [InlineData("arguments; const x = 1; [x] = [2]; return x;")]
    [InlineData("arguments; const x = 1; ({ a: x } = { a: 2 }); return x;")]
    [InlineData("arguments; const x = 1; for (x in { a: 1 }); return x;")]
    [InlineData("arguments; const x = 1; for (x of [2]); return x;")]
    [InlineData("arguments; const x = 1; (function () { x = 2; })(); return x;")]
    [InlineData("arguments; const x = 1; (() => { x = 2; })(); return x;")]
    [InlineData("arguments; const x = 1; eval('x = 2'); return x;")]
    [InlineData("return (() => { eval(''); const x = 1; x = 2; return x; })();")]
    [InlineData("'use strict'; arguments; const x = 1; x = 2; return x;")]
    [InlineData("const x = 1; x = 2; return x;")]
    public void AssigningToABodyLevelConstThrows(string body)
    {
        Run(body).Should().Be("TypeError");
    }

    [Theory]
    [InlineData("arguments; function* g() { arguments; const x = 1; x = 2; yield x; } return g().next().value;")]
    [InlineData("function* g() { eval(''); const x = 1; x = 2; yield x; } return g().next().value;")]
    [InlineData("function* g() { arguments; yield 0; const x = 1; x = 2; yield x; } const it = g(); it.next(); return it.next().value;")]
    public void AssigningToABodyLevelConstThrowsInAGenerator(string body)
    {
        Run(body).Should().Be("TypeError");
    }

    [Theory]
    [InlineData("async function f() { arguments; const x = 1; x = 2; return x; }")]
    [InlineData("async function f() { eval(''); const x = 1; x = 2; return x; }")]
    [InlineData("async function f() { arguments; await 0; const x = 1; x = 2; return x; }")]
    [InlineData("async function f() { arguments; const x = 1; await 0; x = 2; return x; }")]
    public void AssigningToABodyLevelConstRejectsInAnAsyncFunction(string declaration)
    {
        var engine = new Engine();
        engine.Execute($$"""
            var result = 'pending';
            {{declaration}}
            f().then(v => { result = 'resolved ' + v; }, e => { result = e.constructor.name; });
            """);

        engine.Evaluate("result").AsString().Should().Be("TypeError");
    }

    [Fact]
    public void ALetBesideItStaysWritable()
    {
        Run("arguments; let y = 1; const x = 1; y = 2; return y;").Should().Be("2");
        Run("eval(''); let y = 1; y = 2; return y;").Should().Be("2");
    }

    [Fact]
    public void ANamedFunctionExpressionsOwnNameIsStillSilentlyImmutableInSloppyCode()
    {
        Run("return (function g() { g = 1; return typeof g; })();").Should().Be("function");
        Run("return (function g() { arguments; g = 1; return typeof g; })();").Should().Be("function");
        Run("return (function g() { eval(''); g = 1; return typeof g; })();").Should().Be("function");
        Run("'use strict'; return (function g() { g = 1; return typeof g; })();").Should().Be("TypeError");
    }

    /// <summary>
    /// A <c>for-in</c>/<c>for-of</c> head that is a bare identifier is an assignment, so it writes through PutValue
    /// (<a href="https://tc39.es/ecma262/#sec-runtime-semantics-forin-div-ofbodyevaluation-lhs-stmt-iterator-lhskind-labelset">ForIn/OfBodyEvaluation</a>).
    /// Jint initialized the binding instead, which overwrote a <c>const</c> in strict code as well and wrote through
    /// a temporal dead zone.
    /// </summary>
    [Theory]
    [InlineData("'use strict'; const x = 1; for (x in { a: 1 }); return x;", "TypeError")]
    [InlineData("'use strict'; const x = 1; for (x of [2]); return x;", "TypeError")]
    [InlineData("const x = 1; for (x of [2]); return x;", "TypeError")]
    [InlineData("{ const x = 1; for (x in { a: 1 }); return x; }", "TypeError")]
    [InlineData("for (x of [1]); let x; return 'no';", "ReferenceError")]
    [InlineData("for (x in { a: 1 }); let x; return 'no';", "ReferenceError")]
    [InlineData("let x = 1; for (x of [2, 3]); return x;", "3")]
    [InlineData("var x; for (x in { a: 1, b: 2 }); return x;", "b")]
    [InlineData("var o = { k: 0 }; with (o) { for (k in { z: 1 }); } return o.k;", "z")]
    [InlineData("var seen = []; var o = { set k(v) { seen.push(v); } }; with (o) { for (k of [1, 2]); } return seen.join();", "1,2")]
    [InlineData("for (newGlobal4758 in { q: 1 }); return globalThis.newGlobal4758;", "q")]
    [InlineData("'use strict'; for (undeclared4758 of [1]); return 'no';", "ReferenceError")]
    public void AnIdentifierLoopHeadAssigns(string body, string expected)
    {
        Run(body).Should().Be(expected);
    }

    [Theory]
    [InlineData("async function f() { const x = 1; for await (x of [1]); return x; }")]
    [InlineData("async function f() { const x = 1; for (x of [1]) { await 0; } return x; }")]
    public void AnIdentifierLoopHeadAssignsInAnAsyncFunction(string declaration)
    {
        var engine = new Engine();
        engine.Execute($$"""
            var result = 'pending';
            {{declaration}}
            f().then(v => { result = 'resolved ' + v; }, e => { result = e.constructor.name; });
            """);

        engine.Evaluate("result").AsString().Should().Be("TypeError");
    }

    [Fact]
    public void AnIdentifierLoopHeadAssignsInAGenerator()
    {
        Run("function* g() { const x = 1; for (x of [1]) { yield x; } } return g().next().value;").Should().Be("TypeError");
    }

    [Fact]
    public void TheDebuggerPathThrowsToo()
    {
        var engine = new Engine(options => options.Debugger.Enabled = true);
        engine.Evaluate("""
            (function () {
                try {
                    (function () { const x = 1; x = 2; })();
                    return 'no throw';
                } catch (e) {
                    return e.constructor.name;
                }
            })()
            """).AsString().Should().Be("TypeError");
    }
}
