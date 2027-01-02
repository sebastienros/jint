#nullable enable

using System.Runtime.ExceptionServices;
using Jint.Runtime;
using Jint.Runtime.Debugger;

namespace Jint.Tests.Runtime;

/// <summary>
/// A throw that has left one function goes through the functions and blocks further out as the same .NET exception, in place
/// of a new one for each (<c>JintStatementList.OnlyPasses</c>). Script and host see nothing of it.
/// </summary>
public class PassingThrowTests
{
    private const string Prelude = """
        var log = [];
        function thrower(v) { throw v; }
        function closes(name) {
            return { [Symbol.iterator]() { return this; }, next() { return { value: 1, done: false }; }, return() { log.push('closed ' + name); return {}; } };
        }
        """;

    // One level of a recursion through f(n).
    private static readonly string[] _levels =
    [
        "f(n - 1);",
        "return 1 + f(n - 1);",
        "if (n) { f(n - 1); }",
        "if (n) { log.length; f(n - 1); }",
        "if (n) { const m = n - 1; f(m); }",
        "if (n) { const m = n - 1; (() => m)(); f(m); }",
        "{ { let m = n; { f(m - 1); } } }",
        "for (let i = 0; i < 1; i++) { f(n - 1); }",
        "for (let i = 0; i < 1; i++) { const m = n - 1; f(m); }",
        "while (true) { f(n - 1); }",
        "do { f(n - 1); } while (true);",
        "for (const i of [1]) { f(n - 1); }",
        "for (const i in { a: 1 }) { const m = n - 1; f(m); }",
        "switch (n) { default: f(n - 1); }",
        "switch (n) { default: let m = n - 1; f(m); }",
        "label: { f(n - 1); }",
        "with ({ m: n - 1 }) { f(m); }",
        "return arguments[0] + f(n - 1);",
        "return new f(n - 1);",
        "return (m => 1 + f(m))(n - 1);",
        "return [1].map(() => f(n - 1));",
    ];

    private static int CountThrown(Action action)
    {
        var count = 0;
        var thread = System.Environment.CurrentManagedThreadId;
        EventHandler<FirstChanceExceptionEventArgs> handler = (_, e) =>
        {
            if (System.Environment.CurrentManagedThreadId == thread && e.Exception is JavaScriptException)
            {
                count++;
            }
        };

        AppDomain.CurrentDomain.FirstChanceException += handler;
        try
        {
            action();
        }
        finally
        {
            AppDomain.CurrentDomain.FirstChanceException -= handler;
        }

        return count;
    }

    [TestCaseSource(nameof(_levels))]
    public void AThrowThroughManyFunctionsIsOneException(string level)
    {
        var engine = new Engine();
        engine.Execute(Prelude + $"function f(n) {{ if (n === 0) {{ thrower('deep'); }} {level} }}");

        int Thrown(int depth) => CountThrown(
            () => engine.Evaluate($"var r; try {{ f({depth}); }} catch (e) {{ r = e; }} r").AsString().Should().Be("deep"));

        Thrown(10).Should().Be(Thrown(2));
    }

    [TestCase("for (let i = 0; i < 5; i++) { if (i === 2) throw i; }")]
    [TestCase("for (let i = 0; i < 5; i++) { const m = i; if (m === 2) { log.length; throw m; } }")]
    [TestCase("let i = 0; while (true) if (i++ === 2) throw i - 1;")]
    [TestCase("let i = 0; do { if (i === 2) { throw i; } i++; } while (true);")]
    [TestCase("for (const i of [1, 2]) { if (i === 2) throw i; }")]
    [TestCase("for (const i of [1, 2]) { for (const x of closes('a')) { const m = i + x; if (m === 3) throw i; break; } }")]
    [TestCase("for (const i in [0, 1, 2]) { if (i === '2') throw +i; }")]
    public void AThrowInALoopReachesACatchInTheSameFunctionWithoutAnException(string loop)
    {
        var engine = new Engine();
        engine.Execute(Prelude + "function caught() { try { " + loop + " } catch (e) { return e; } } function passed() { " + loop + " }");

        CountThrown(() => engine.Evaluate("caught()").Should().Be(2)).Should().Be(0);
        CountThrown(() => engine.Evaluate("var r; try { passed(); } catch (e) { r = e; } r").Should().Be(2)).Should().Be(1);
    }

    [Test]
    [NonParallelizable]
    public void AThrowCaughtInTheSameFunctionAllocatesNothing()
    {
        const int N = 20_000;
        var engine = new Engine();
        engine.Execute("function run(n) { var s = 0; for (var r = 0; r < n; r++) { try { for (var i = 0; i < 9; i++) { if (i === 1) throw i; } } catch (e) { s += e; } } return s; }");
        var run = engine.GetValue("run");
        engine.Invoke(run, N);
        engine.Invoke(run, N).Should().Be(N);

        var before = GC.GetAllocatedBytesForCurrentThread();
        engine.Invoke(run, N);
        ((GC.GetAllocatedBytesForCurrentThread() - before) / (double) N).Should().BeLessThan(2);
    }

    [TestCaseSource(nameof(_levels))]
    public void TheHostGetsTheSameErrorWithAndWithoutADebugger(string level)
    {
        // A debugger makes every function take the throw, as all of them did before.
        foreach (var thrown in new[] { "'deep'", "new Error('deep')", "{ message: 'deep' }" })
        {
            var script = Prelude + $"function f(n) {{ if (n === 0) {{\n  thrower({thrown}); }}\n {level} }}\nf(6);";

            var passing = Caught.Exception(() => new Engine().Execute(script)).Should().BeOfType<JavaScriptException>().Subject;
            var taken = Caught.Exception(() => new Engine(o => o.Debugger.Enabled = true).Execute(script)).Should().BeOfType<JavaScriptException>().Subject;

            passing.Message.Should().Be(taken.Message);
            passing.Location.Should().Be(taken.Location);
            passing.JavaScriptStackTrace.Should().Be(taken.JavaScriptStackTrace);
            passing.JavaScriptStackTrace!.Split(["at f "], StringSplitOptions.None).Should().HaveCount(8, "f called itself six times");
        }
    }

    // What the code around a throw does, and what it logs.
    // thrower runs directly, so its throw and the one of the loop use the same ThrownValue
    [TestCase("try { try { while (true) { throw 1; } } finally { try { thrower(2); } catch (e) { log.push(e); } } } catch (e) { log.push(e); }", "2,1")]
    [TestCase("function inner() { try { thrower(2); } catch (e) { return e; } } try { while (true) { throw [1, inner()]; } } catch (e) { log.push(e); }", "1,2")]
    [TestCase("const it = { [Symbol.iterator]() { return this; }, next() { return { value: 1, done: false }; }, return() { try { thrower(2); } catch (e) { log.push(e); } return {}; } }; try { for (const x of it) { throw x; } } catch (e) { log.push(e); }", "2,1")]
    [TestCase("let x = 'outer'; try { if (true) { let x = 'inner'; thrower(1); } } catch { log.push(x); }", "outer")]
    [TestCase("let x = 'outer'; try { if (true) { let x = 'inner'; log.push((() => x)()); thrower(1); } } catch { log.push(x); }", "inner,outer")]
    [TestCase("let x = 'outer'; try { { let x = 1; { let x = 2; thrower(x); } } } finally { log.push(x); return; }", "outer")]
    [TestCase("let x = 'outer'; for (let i = 0; i < 2; i++) { try { { let x = i; thrower(x); } } catch (e) { log.push(e + x); } }", "0outer,1outer")]
    [TestCase("let x = 'outer'; try { thrower(1); } catch { try { { let x = 2; thrower(x); } } catch (e) { log.push(e, x); } }", "2,outer")]
    [TestCase("let x = 'outer'; try { with ({ x: 1 }) { { let y = x; thrower(y); } } } catch (e) { log.push(e, x); }", "1,outer")]
    [TestCase("let x = 'outer'; try { switch (1) { case 1: let x = 2; thrower(x); } } catch (e) { log.push(e, x); }", "2,outer")]
    [TestCase("let x = 'outer'; try { { const x = thrower(1); } } catch (e) { log.push(e, x); }", "1,outer")]
    [TestCase("let x = 'outer'; try { { let x = 2; class C extends thrower(x) { } } } catch (e) { log.push(e, x); }", "2,outer")]
    [TestCase("let x = 'outer'; try { { let x = 2; class C { [thrower(x)]() { } } } } catch (e) { log.push(e, x); }", "2,outer")]
    [TestCase("let x = 'outer'; try { { let x = 2; { let x = 3; for (let x = 4; ; x++) { let y = x; for (const x of closes('a')) { let z = y; thrower(z); } } } } } catch (e) { log.push(e, x); }", "closed a,4,outer")]
    [TestCase("let x = 'outer'; try { { let x = 2; x++; try { { let x = 4; x++; thrower(x); } } catch (e) { log.push(e, x); } thrower(x); } } catch (e) { log.push(e, x); }", "5,3,3,outer")]
    [TestCase("try { thrower(1); } catch (e) { { let y = e; thrower(y + 1); } } finally { log.push('finally'); return 3; }", "finally")]
    [TestCase("for (const i of [1, 2]) { try { { let y = i; thrower(y); } } finally { log.push(i); continue; } }", "1,2")]
    [TestCase("try { for (const i of closes('a')) { for (const j of closes('b')) { if (j) { let y = 1; thrower(y); } } } } catch (e) { log.push(e); }", "closed b,closed a,1")]
    [TestCase("try { for (const i of closes('a')) if (i) { thrower(i); } } catch (e) { log.push(e); }", "closed a,1")]
    [TestCase("try { Array.from(closes('a'), v => { if (v) { thrower(v); } }); } catch (e) { log.push(e); }", "closed a,1")]
    [TestCase("const d = { [Symbol.dispose]() { log.push('disposed'); } }; try { using r = d; { let y = 1; thrower(y); } } catch (e) { log.push(e); }", "disposed,1")]
    [TestCase("const d = { [Symbol.dispose]() { log.push('disposed'); } }; function u() { using r = d; { let y = 1; thrower(y); } } try { u(); } catch (e) { log.push(e); }", "disposed,1")]
    [TestCase("const d = { [Symbol.dispose]() { log.push('disposed'); } }; function u(p = () => 1) { using r = d; { let y = p(); thrower(y); } } try { u(); } catch (e) { log.push(e); }", "disposed,1")]
    [TestCase("const d = { [Symbol.dispose]() { log.push('disposed'); } }; try { for (using r of [d]) { { let y = 1; thrower(y); } } } catch (e) { log.push(e); }", "disposed,1")]
    [TestCase("const d = { [Symbol.dispose]() { log.push('disposed'); } }; try { for (using r = d; ;) { { let y = 1; thrower(y); } } } catch (e) { log.push(e); }", "disposed,1")]
    [TestCase("const d = { [Symbol.dispose]() { thrower(2); } }; try { using r = d; thrower(1); } catch (e) { log.push(e.error, e.suppressed); }", "2,1")]
    [TestCase("let kept; function a(p) { kept = arguments; if (p) { thrower(p); } } try { a(1); } catch { } try { a(2); } catch { } log.push(kept[0]); const first = kept; try { a(3); } catch { } log.push(first[0], kept[0]);", "2,2,3")]
    [TestCase("class A { constructor() { { let y = 1; thrower(y); } } } class B extends A { } try { new B(); } catch (e) { log.push(e); } try { new B(); } catch (e) { log.push(e); }", "1,1")]
    [TestCase("class A { static { try { { let y = 1; thrower(y); } } catch (e) { log.push(e); } } }", "1")]
    [TestCase("try { eval('{ let y = 1; thrower(y); }'); } catch (e) { log.push(e); }", "1")]
    [TestCase("function* g() { let x = 'outer'; try { yield 1; { let x = 2; thrower(x); } } catch (e) { log.push(e, x); yield x; } } log.push([...g()].join());", "2,outer,1,outer")]
    [TestCase("function* g() { yield 1; if (true) { thrower(2); } } const it = g(); it.next(); try { it.next(); } catch (e) { log.push(e); } log.push(it.next().done);", "2,true")]
    [TestCase("function* g() { try { yield 1; } finally { { let y = 2; thrower(y); } } } const it = g(); it.next(); try { it.return(5); } catch (e) { log.push(e); } log.push(it.next().done);", "2,true")]
    public void TheCodeAroundAThrowRunsAsBefore(string body, string expected)
    {
        var script = Prelude + $"function run() {{ {body} }} run(); run.length; log.splice(0).join();";

        foreach (var debug in new[] { false, true })
        {
            var engine = new Engine(o => o.Debugger.Enabled = debug);
            engine.Evaluate(script).AsString().Should().Be(expected);
            // and with the scopes that the first run left for the next
            engine.Evaluate("run(); log.splice(0).join();").AsString().Should().Be(expected);
        }
    }

    [TestCase("async function a() { await null; if (true) { let y = 1; thrower(y); } } a().catch(e => log.push(e));", "1")]
    [TestCase("async function a() { let x = 'outer'; try { await null; { let x = 2; thrower(x); } } catch (e) { await null; log.push(e, x); } } a();", "2,outer")]
    [TestCase("async function a() { thrower(1); } async function b() { try { await a(); } finally { log.push('finally'); } } b().catch(e => log.push(e));", "finally,1")]
    [TestCase("async function* g() { yield 1; { let y = 2; thrower(y); } } (async () => { try { for await (const v of g()) { log.push(v); } } catch (e) { log.push(e); } })();", "1,2")]
    [TestCase("async function* g() { try { yield 1; } finally { log.push('closed'); } } (async () => { try { for await (const v of g()) { { let y = v; thrower(y); } } } catch (e) { log.push(e); } })();", "closed,1")]
    public void AThrowEndsInAnAsyncFunctionAsBefore(string script, string expected)
    {
        var engine = new Engine();
        engine.Execute(Prelude + script);
        engine.Evaluate("log.join()").AsString().Should().Be(expected);
    }

    [Test]
    public void AThrowInAWithStatementKeepsItsPlace()
    {
        var exception = Caught.Exception(() => new Engine().Execute("""
            function thrower() {
              throw 'x';
            }
            with ({}) thrower();
            """)).Should().BeOfType<JavaScriptException>().Subject;

        exception.Location.Start.Line.Should().Be(2);
        exception.JavaScriptStackTrace.Should().Contain("thrower");
    }

    [Test]
    public void TheDebuggerHearsOfAThrowOnce()
    {
        foreach (var level in _levels)
        {
            var engine = new Engine(o => o.Debugger.Enabled = true);
            var reports = 0;
            engine.Debugger.ExceptionThrown += (_, _) => reports++;
            engine.Execute(Prelude + $"function f(n) {{ if (n === 0) {{ thrower('deep'); }} {level} }} try {{ f(5); }} catch {{ }}");
            reports.Should().Be(1, level);
        }
    }

    /// <summary>
    /// The frames an exception leaves stay on the stack while a <c>finally</c> runs, so a RangeError that went all the way
    /// as one exception would leave <c>return()</c> no stack to run on, and its own RangeError is dropped.
    /// </summary>
    [TestCase("for (const x of it) { descend(); }")]
    [TestCase("for (const x of it) descend();")]
    [TestCase("for (const x of it) if (x) { descend(); }")]
    [TestCase("Array.from(it, () => descend());")]
    [TestCase("new Set(it2);")]
    public void AnIteratorClosesWithTheStackOfItsLoopAfterAStackOverflow(string loop)
    {
        string? result = null;
        DedicatedThread.Run(() =>
        {
            var engine = new Engine();
            result = engine.Evaluate($$"""
                var closed = 0;
                function descend() { if (true) { const x = 1; descend(); } }
                function depth(n) { return n === 0 ? 0 : 1 + depth(n - 1); }
                const it = { [Symbol.iterator]() { return this; }, next() { return { value: 1, done: false }; }, return() { closed = depth(200); return {}; } };
                const add = Set.prototype.add;
                Set.prototype.add = function () { descend(); };
                const it2 = it;
                var name;
                try { {{loop}} } catch (e) { name = e.name; }
                name + ' ' + closed;
                """).AsString();
        }, maxStackSize: 2 * 1024 * 1024);

        result.Should().Be("RangeError 200");
    }

    [Test]
    public void AThrowPassesAFunctionOfTheHost()
    {
        var engine = new Engine();
        engine.SetValue("host", new Action<Action>(static callback => callback()));
        engine.Evaluate(Prelude + """
            function f(n) { if (n === 0) { thrower('deep'); } host(() => { f(n - 1); }); }
            let r; try { f(5); } catch (e) { r = e; } r;
            """).AsString().Should().Be("deep");
    }
}
