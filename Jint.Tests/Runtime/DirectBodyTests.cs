#nullable enable

using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Coverage;
using Jint.Runtime.Debugger;

namespace Jint.Tests.Runtime;

/// <summary>
/// A function body of simple statements runs without a completion for each (<c>JintStatementList.ExecuteDirect</c>). Coverage
/// and the debugger need the general way, so an engine with either of them runs each script that way, and nothing that a
/// script or a host sees may differ.
/// </summary>
[NonParallelizable] // counts allocated bytes after forced collections
public class DirectBodyTests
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

    // Each says where it throws by the line, so the statements are on lines of their own.
    private static readonly string[] _bodies =
    [
        """
        function f(a) { if (a < 0) return 'negative'; return a; }
        f(1) + f(-1)
        """,
        """
        function f(a) { if (a < 0) { return 'negative'; } else if (a === 0) { a = 'zero'; } else { var b = a * 2; return b; } return a; }
        [f(1), f(0), f(-1)].join()
        """,
        """
        function f(a, b) { const sum = a + b; let twice = sum * 2; var text = '' + twice; ; return text; }
        f(1, 2)
        """,
        "function f(a) { a; a + 1; } String(f(1))",
        "function f() { } String(f()) + String(f(1, 2))",
        "function f(a) { if (a) return; else a = 1; } String(f(1)) + String(f(0))",
        """
        function f(a) {
            const b = a;
            return b + 1n;
        }
        f(1)
        """,
        """
        function f(a) {
            if (a) {
                a = 2;
                a = a + 1n;
            }
            return a;
        }
        f(1)
        """,
        """
        function f(a) {
            if (a) {
                return a + 1n;
            }
            return a;
        }
        f(1)
        """,
        """
        function f(a) {
            if (a)
                return a + 1n;
            return a;
        }
        f(1)
        """,
        """
        function f(a) {
            if (a + 1n) { a = 1; }
            return a;
        }
        f(1)
        """,
        """
        function f(a) {
            a.b.c;
            return a;
        }
        f({})
        """,
        """
        function f(a) {
            early;
            let early = a;
        }
        f(1)
        """,
        """
        function f(a) {
            const c = a;
            c = 2;
        }
        f(1)
        """,
        """
        function f(a) {
            if (a === 0)
                throw new RangeError('made');
            f(a - 1);
            return a;
        }
        f(3)
        """,
        """
        function f(a) {
            if (a === 0) {
                throw 'text';
            }
            f(a - 1);
        }
        f(3)
        """,
        """
        function f(a) {
            var b = a;
            throw b;
        }
        try { f('caught'); } catch (e) { e }
        """,
        """
        function f(a) {
            try { return inner(a); } catch (e) { return e.message + e.stack; } finally { a = 0; }
        }
        function inner(a) {
            a = a + 1;
            return a.x.y;
        }
        f(1)
        """,
        """
        function f(a) {
            a = 1;
            if (a) {
                hostFails();
            }
            return a;
        }
        f()
        """,
        """
        const f = {
            get g() { this.n++; return this.n; },
            m() { if (this.n > 1) return this.n; this.n = 5; },
            n: 0
        };
        [f.g, f.m(), f.g, f.m()].map(String).join()
        """,
        """
        class A { #p = 1; get p() { return this.#p; } inc() { this.#p++; return this; } static make() { const a = new A(); return a; } }
        class B extends A { inc() { super.inc(); return super.inc(); } arrow() { const g = () => super.inc().p; return g(); } }
        new B().inc().arrow() + A.make().p
        """,
        """
        function Outer() { const arrow = () => this; const target = () => new.target; this.same = arrow() === this; this.target = target() === Outer; }
        const o = new Outer();
        o.same + ',' + o.target
        """,
        """
        function outer() { const arrow = () => arguments[0]; return arrow(2); }
        outer(1)
        """,
        """
        const arrow = () => missing;
        arrow()
        """,
        """
        function strict() { 'use strict'; return this === undefined; }
        function sloppy() { return this === globalThis; }
        strict() + ',' + sloppy() + ',' + strict.call(1) + ',' + sloppy.call(1)
        """,
        """
        function even(n) { 'use strict'; if (n === 0) return 'even'; return odd(n - 1); }
        function odd(n) { 'use strict'; if (n === 0) return 'odd'; n = n - 1; return even(n); }
        even(51)
        """,
        """
        function f(a) { const t = 'outer'; if (a) { const t = a + 1; if (t > 2) { let t = 'deep'; return t; } a = t; } return a + t; }
        [f(0), f(1), f(2)].join()
        """,
        """
        function f(a) {
            if (a) {
                const t = a;
                return t + 1n;
            }
        }
        f(1)
        """,
        """
        function f(a) {
            {
                early;
                let early = a;
            }
        }
        f(1)
        """,
        """
        function keeps(a) { if (a) { const b = a; return () => b; } }
        const first = keeps(1), second = keeps(2);
        '' + first() + second() + first()
        """,
        """
        function f(a) { if (a) { const t = a; hostFails(); } }
        f(1)
        """,
        """
        function zero() { 'use strict'; if (left === 0) { return 'done'; } left--; return zero(); }
        let left = 30;
        zero()
        """,
        """
        function keeps(a) { const b = a; return () => b; }
        const first = keeps(1), second = keeps(2);
        '' + first() + second() + first()
        """,
        """
        function Point(x, y) { this.x = x; if (y === undefined) return { x: 'other' }; this.y = y; }
        [new Point(1, 2).y, new Point(1).x].join()
        """,
        """
        function count() { if (arguments.length > 1) { return arguments[1]; } arguments[0] = 9; return arguments; }
        count(1, 2) + ',' + count(1)[0]
        """,
        """
        var changed = f(() => { changed = 1; });
        function f(a) { a(); return changed; }
        String(changed)
        """,
        """
        function f(a) { return a(); }
        function g() { return 1; }
        function h() { return 2; }
        [f(g), f(h), f(g), f(() => 3), f(Math.random) < 1, f(class { static toString() { } }.toString)].map(String).join()
        """,
        """
        for (var i = 0, s = 0; i < 3; i++) {
            if (i === 1) {
                s = s + 1n;
            }
        }
        """,
        """
        [3, 1, 2].map(() => 1).concat([1, 2].filter(() => { return true; })).join() + 'aab'.replace(/a/g, () => 'x')
        """,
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

    [TestCaseSource(nameof(_bodies))]
    public void TheOutcomeOfSimpleStatementsIsTheSame(string script)
    {
        var outcome = Outcome(script);

        outcome.Should().Be(Outcome(script, o => o.Coverage.Enabled = true));
        outcome.Should().Be(Outcome(script, o => o.Debugger.Enabled = true));
        outcome.Should().Be(Outcome(script, o => o.LimitStatements(100_000)));
        outcome.Should().Be(Outcome(script, o => o.AddConstraint(new NoConstraint())));
    }

    [TestCase("function f(a) { a = 1; return a; } f()", 5)]
    [TestCase("function f(a) { a = 1; return 1; } f()", 4)]
    [TestCase("function f(a) { if (a) return 1; return 2; } f(1)", 5)]
    [TestCase("function f(a) { if (a) return 1; return 2; } f(0)", 4)]
    [TestCase("function f(a) { if (a) { return 1; } } f(1)", 5)]
    [TestCase("function f(a) { if (a) { a = 2; return 1; } } f(1)", 6)]
    [TestCase("function f(a) { if (a) { const b = 2; return b; } } f(1)", 7)]
    [TestCase("function f(a) { { const b = a; } { ; ; } } f(1)", 7)]
    [TestCase("function f(a) { if (a) { } else if (!a) { ; } const b = 1; throw b; } try { f(0); } catch { }", 10)]
    public void AStatementLimitCountsSimpleStatements(string script, int expected)
    {
        // The numbers of the engine before such bodies had a lane of their own, without the statements of the setup.
        FirstLimitThatIsEnough(script, withAnotherConstraint: false).Should().Be(expected + SetupStatements);
        FirstLimitThatIsEnough(script, withAnotherConstraint: true).Should().Be(expected + SetupStatements);
    }

    [Test]
    public void AThrowOfAConstraintLeavesTheEngineUsable()
    {
        var engine = new Engine(o => o.LimitStatements(20));
        engine.Execute("function f(a) { if (a) { a = a - 1; } return f(a + 1); }");

        Caught.Exception(() => engine.Evaluate("f(1)")).Should().BeOfType<StatementsCountOverflowException>();
        engine.Evaluate("(function (a) { const b = a; return b; })(4)").Should().Be(4);
    }

    [TestCase("function f() { return 1; }", "f()")]
    [TestCase("const o = { v: 1, get() { return this.v; } };", "o.get()")]
    [TestCase("const o = { v: 1, get g() { return this.v; } };", "o.g")]
    [TestCase("const f = () => 1;", "f()")]
    [TestCase("const f = () => 1;", "f(1, 2)")]
    [TestCase("function f(a) { if (a < 0) return 0; return a; }", "f(1)")]
    [TestCase("function f(a) { const b = a; let c = b; return c; }", "f(1)")]
    [TestCase("function f(a) { if (a) { const b = a; return b; } }", "f(1)")]
    public void AWarmCallDoesNotAllocate(string setup, string call)
    {
        var engine = new Engine();
        engine.Execute(setup);
        engine.Execute($"function run(n) {{ for (let i = 0; i < n; i++) {{ {call}; }} }} run(100);");
        var run = engine.GetValue("run");

        long Allocated(int calls)
        {
            var count = JsNumber.Create(calls);
            engine.Call(run, count);
            GC.Collect();
            var before = GC.GetAllocatedBytesForCurrentThread();
            engine.Call(run, count);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        // The loop variable of the longer run may leave the cache of numbers, so both stay inside it.
        // A collection that something else triggers counts the rest of the allocation buffer, so the bound is not zero.
        (Allocated(1000) - Allocated(10)).Should().BeLessThan(1000, "990 calls allocate nothing each");
    }

    private static int SetupStatements => 19;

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

    [TestCase("for (var i = 0; i < 3; i++) {\n if (i === 1) {\n  1n + 1;\n }\n}")]
    [TestCase("for (var i = 0; i < 3; i++) {\n if (i === 1) {\n  var q = 1n + 1;\n }\n}")]
    [TestCase("var i = 0; while (i < 3) {\n if (i++ === 1) {\n  Symbol() + '';\n }\n}")]
    [TestCase("function f() { for (var i = 0; i < 3; i++) {\n if (i === 1) {\n  1n + 1;\n }\n} }\nf();")]
    [TestCase("for (var i = 0; i < 3; i++) {\n i;\n  1n + 1;\n}")]
    [TestCase("function f() { for (var i = 0; i < 3; i++) {\n i;\n  1n + 1;\n} }\nf();")]
    [TestCase("function f() { var i = 0; while (i < 3) {\n i++;\n  const q = 1n + i;\n} }\nf();")]
    [TestCase("function f() { var i = 0; do {\n i++;\n  var q = Symbol() + i;\n} while (i < 3); }\nf();")]
    [TestCase("function f() { for (const i of [1, 2]) {\n i;\n  1n + i;\n} }\nf();")]
    public void AnErrorInALoopNamesItsStatement(string script)
    {
        var exception = Invoking(() => new Engine().Execute(script, "loop.js")).Should().Throw<JavaScriptException>().Which;

        exception.Location.Start.Line.Should().Be(3);
        exception.Location.Start.Column.Should().Be(2);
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

    [TestCase("var a = () => ({}); var b = () => ({}); a(); b();", 15, 35)]
    [TestCase("var a = () => 1; var b = () => [].length; a(); b();", 14, 31)]
    [TestCase("var a = async () => ({}); var b = async () => ({}); a(); b();", 21, 47)]
    public void CoverageCountsTheExpressionOfEachArrow(string script, int first, int second)
    {
        var engine = new Engine(o => o.Coverage.Enabled = true);
        engine.Execute(script, "a.js");

        engine.Diagnostics.GetCoverage().Sources.Single().Entries
            .Where(e => e.Kind == CoverageEntryKind.Function)
            .Select(e => (e.Start.Line, e.Start.Column, e.HitCount))
            .Should().Equal((1, first, 1), (1, second, 1));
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
