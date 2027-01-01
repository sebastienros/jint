#nullable enable

using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Coverage;
using Jint.Runtime.Debugger;

namespace Jint.Tests.Runtime;

/// <summary>
/// A function body that is one return statement runs without the loop of its statement list
/// (<c>JintStatementList.ExecuteFunctionBody</c>). Coverage and the debugger need the loop, so an engine with either of them
/// runs each script the other way, and nothing that a script or a host sees may differ.
/// </summary>
public class OneReturnBodyTests
{
    private const string Setup = """
        function constant() { return 7; }
        function nothing() { return; }
        function sum(a, b) { return a + b; }
        function outer(a) { return sum(a, constant()) + sum(a, 1); }
        function missing() { return notThere; }
        function notAFunction(o) { return o.p.q(); }
        function thrower(v) { throw v; }
        function passes(v) { return thrower(v); }
        function passesOn(v) { return 1 + passes(v); }
        function usesArguments() { return arguments.length + arguments[0]; }
        function captures(a) { return () => a; }
        function evaluates(a) { return eval('1; a; if (a) { 5; }'); }
        function makes(a) { return class { static x = a; static { this.y = this.x + 1; } }; }
        const o = { get g() { return this.v; }, v: 3, m(a) { return this.v + a; } };
        class A { constructor(v) { this.v = v; } get twice() { return this.v * 2; } static of(v) { return new A(v); } }
        class B extends A { constructor() { return { v: 9 }; } get twice() { return super.twice + 1; } }
        function Returns() { return { v: 4 }; }
        function tail(n) { 'use strict'; return n === 0 ? 'end' : tail(n - 1); }
        function strictTail(n) { return n === 0 ? 0 : 1 + strictTail(n - 1); }
        """;

    private static readonly string[] _scripts =
    [
        "constant()",
        "String(nothing())",
        "outer(5)",
        "usesArguments(4, 5)",
        "captures(6)()",
        "evaluates(1)",
        "makes(2).y",
        "o.g + o.m(2)",
        "A.of(4).twice",
        "new B().v",
        "new Returns().v",
        "tail(50)",
        "strictTail(20)",
        "[3, 1, 2].map(function (x) { return x * 2; }).sort(function (a, b) { return a - b; }).join()",
        "'a1b2'.replace(/\\d/g, function (d) { return '<' + d + '>'; })",
        "missing()",
        "try { missing(); } catch (e) { e.name + e.stack }",
        "notAFunction({})",
        "try { notAFunction({}); } catch (e) { e.message + e.stack }",
        "passes('text')",
        "passesOn(new Error('made'))",
        "try { passesOn('text'); } catch (e) { e }",
        "sum(1n, 1)",
        "hostFails()",
        "(function () { return hostFails(); })()",
    ];

    private static Engine CreateEngine(Action<Options>? configure = null)
    {
        var engine = new Engine(options => configure?.Invoke(options));
        engine.SetValue("hostFails", new Action(static () => throw new InvalidOperationException("host")));
        engine.Execute(Setup);
        return engine;
    }

    private static string Outcome(string script, Action<Options>? configure = null)
    {
        // Twice, for the second run to find the handlers and the caches of the first.
        var engine = CreateEngine(configure);
        return Outcome(engine, script) + " then " + Outcome(engine, script);
    }

    private static string Outcome(Engine engine, string script)
    {
        try
        {
            return engine.Evaluate(script).ToString();
        }
        catch (JavaScriptException e)
        {
            return $"{e.Message} at {e.Location} {e.JavaScriptStackTrace}";
        }
        catch (InvalidOperationException e)
        {
            JintException.TryGetJavaScriptLocation(e, out var location);
            return $"{e.Message} at {location}";
        }
    }

    [TestCaseSource(nameof(_scripts))]
    public void TheOutcomeIsTheSameWithCoverageAndUnderADebugger(string script)
    {
        var outcome = Outcome(script);

        outcome.Should().Be(Outcome(script, o => o.Coverage.Enabled = true));
        outcome.Should().Be(Outcome(script, o => o.Debugger.Enabled = true));
    }

    private static int FirstLimitThatIsEnough(string script, bool withAnotherConstraint)
    {
        for (var limit = 1; limit < 1000; limit++)
        {
            var engine = new Engine(o =>
            {
                o.LimitStatements(limit);
                if (withAnotherConstraint)
                {
                    // The limit is then checked together with others and not by its own counter.
                    o.AddConstraint(new NoConstraint());
                }
            });
            engine.SetValue("hostFails", new Action(static () => throw new InvalidOperationException("host")));
            if (Caught.Exception(() => engine.Evaluate(Setup + script)) is not StatementsCountOverflowException)
            {
                return limit;
            }
        }

        return -1;
    }

    [Test]
    public void AStatementLimitIsReachedAtTheSameStatement()
    {
        // The numbers of the engine before such a body had a lane of its own. A returned literal was never counted.
        int[] limits = [21, 22, 27, 22, 23, 26, 26, 24, 26, 22, 22, 173, 62, 38, 24, 22, 24, 22, 24, 24, 26, 28, 22, 20, 22];

        _scripts.Select(script => FirstLimitThatIsEnough(script, withAnotherConstraint: false)).Should().Equal(limits);
        _scripts.Select(script => FirstLimitThatIsEnough(script, withAnotherConstraint: true)).Should().Equal(limits);
    }

    private sealed class NoConstraint : Constraint
    {
        public override void Check()
        {
        }

        public override void Reset()
        {
        }
    }

    [Test]
    public void TheDebuggerStepsOnTheReturn()
    {
        var lines = new List<int>();
        var engine = new Engine(o =>
        {
            o.Debugger.Enabled = true;
            o.Debugger.InitialStepMode = StepMode.Into;
        });
        engine.Debugger.Step += (_, e) =>
        {
            lines.Add(e.Location.Start.Line);
            return StepMode.Into;
        };

        engine.Execute("""
            function sum(a) {
                return a + 1;
            }
            function constant() {
                return 1;
            }
            sum(1);
            constant();
            """);

        lines.Should().ContainInOrder(7, 2, 8, 5);
    }

    [Test]
    public void CoverageCountsTheReturn()
    {
        var engine = new Engine(o => o.Coverage.Enabled = true);
        engine.Execute("function sum(a) { return a + 1; } function constant() { return 1; } for (var i = 0; i < 3; i++) { sum(i); constant(); }", "a.js");

        var returns = engine.Diagnostics.GetCoverage().Sources.Single().Entries
            .Where(e => e.Kind == CoverageEntryKind.Statement && e.Start.Column is 18 or 56)
            .Select(e => e.HitCount);

        returns.Should().Equal(3, 3);
    }

    [TestCase("function* g() { return (yield 1) + (yield 2); } const it = g(); [it.next(), it.next(3), it.next(4)].map(r => r.value + ':' + r.done).join()", "1:false,2:false,7:true")]
    [TestCase("function* g() { return 5; } const r = g().next(); r.value + ':' + r.done", "5:true")]
    [TestCase("function inner(x) { return x * 2; } function* g() { return inner(yield 1) + inner(yield 2); } const it = g(); it.next(); it.next(3); it.next(4).value", "14")]
    [TestCase("function inner(x) { return x * 2; } function* g() { return inner(yield 1); } const it = g(); it.next(); const r = it.return(6); r.value + ':' + r.done", "6:true")]
    [TestCase("async function a() { return await 1 + await 2; } a()", "3")]
    [TestCase("async function a() { return 4; } a()", "4")]
    [TestCase("async function* g() { return Promise.resolve(8); } g().next().then(r => r.value)", "8")]
    public void AFunctionThatCanSuspendResumesInItsReturn(string script, string expected)
        => new Engine().Evaluate(script).UnwrapIfPromise(TestBudgets.WedgeCeiling).ToString().Should().Be(expected);
}
