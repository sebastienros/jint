#nullable enable

using Jint.Constraints;
using Jint.Native;
using Jint.Runtime;

namespace Jint.Tests.Runtime.Interpreter;

/// <summary>
/// Work that cannot suspend runs the same in a frame that can as in one that cannot: it charges the same statements,
/// reports its errors at the same places, obeys the same limits and does not allocate more.
/// </summary>
/// <remarks>
/// What an operand that does suspend finds afterwards is the subject of <see cref="SuspensionAtEveryOperandTests"/>.
/// </remarks>
[NonParallelizable] // measures allocations
public class LanesInSuspendableFramesTests
{
    // As wide as each other, so that a position in the body is the same in every frame.
    private const string Plain = "function         run(n) { ";
    private const string Async = "async function   run(n) { ";
    private const string Generator = "function*        run(n) { ";
    private const string AsyncGenerator = "async function*  run(n) { ";

    private static readonly string[] _loops =
    [
        "for (let i = 0; i < n; i++) { s += i % 7; }",
        "for (let i = 0; i < n; i++) s = s + i * 2;",
        "for (let i = 0; i < n; i++) { let k = i; { const m = k * 2; s += m; } }",
        "for (let i = 0; i < n; i++) { if (i % 3 === 1) continue; else s -= i; ; }",
        "for (var i = 0; i < n; i++) { var v = i * 2, w = v + 1; a[i % 4] = w; a[i % 4] += v; q.p = w; q.p -= i; }",
        "let i = 0; while (i < n) { i++; s += i & 3; }",
        "let i = 0; do { i = i + 1; s = s + 1 + 2 + i; } while (i < n);",
        "for (const x of list) { s += x; if (x < 0) break; }",
        "for (const k in q) { const m = k + k; s += m.length; }",
        "for (let i = 0; i < n; i++) { try { if (i % 2 === 1) throw i; } catch (e) { s += e; } finally { s++; } }",
        "for (let i = 0; i < n; i++) { s += Math.max(i, 2) + f(i); (i > 2 && f(1)) || f(2); i > 3 ? f(1) : f(2); }",
    ];

    [TestCaseSource(nameof(_loops))]
    public void ALoopChargesTheSameStatementsInEveryFrame(string loop)
    {
        const string Body = "let s = 0; const a = [1, 2, 3, 4], q = { p: 1, r: 2 }, f = x => x, list = Array.from({ length: n }, (_, i) => i); ";

        // The lowest limit that the run stays below.
        int Charged(string head, int n)
        {
            var engine = new Engine(options => options.LimitStatements(5_000));
            engine.Execute(head + Body + loop + " return s; } var r;");
            var limit = engine.Constraints.Find<MaxStatementsConstraint>()!;
            var low = 1;
            var high = limit.MaxStatements;
            while (low < high)
            {
                limit.MaxStatements = (low + high) / 2;
                if (Caught.Exception(() => engine.Execute($"r = run({n}); r.next && r.next();")) is null)
                {
                    high = limit.MaxStatements;
                }
                else
                {
                    low = limit.MaxStatements + 1;
                }
            }

            low.Should().BeInRange(n, 4_999);
            return low;
        }

        var expected = Charged(Plain, 20) - Charged(Plain, 10);
        foreach (var head in new[] { Async, Generator, AsyncGenerator })
        {
            (Charged(head, 20) - Charged(head, 10)).Should().Be(expected, head);
        }
    }

    [TestCase("let s = 0, u; for (let i = 0; i < 3; i++) { s += i; s = s * u.x; }")]
    [TestCase("let s = 0, u; for (let i = 0; i < 3; i++) { s += i % 2 + (s - u.x) * 2; }")]
    [TestCase("const c = 0; for (let i = 0; i < 3; i++) { if (i > 1) c = i * 2; }")]
    [TestCase("const c = 0; let i = 0; while (true) { i++; c += i; }")]
    [TestCase("const c = 0; let i = 0; do c++; while (i < 3);")]
    [TestCase("for (let i = 0; i < 3; i++) { i > 1 && late; } let late = 1;")]
    [TestCase("for (let i = 0; i < 3; i++) { late = i + 1; } let late = 1;")]
    [TestCase("const a = Object.freeze([1]); for (let i = 0; i < 3; i++) { a[0] = i; }")]
    [TestCase("const a = Object.freeze([1]); for (let i = 0; i < 3; i++) { a[0] += i; }")]
    [TestCase("const q = { get p() { throw new Error('p'); } }; for (const k in q) { const v = 1 + 2 + q[k]; }")]
    [TestCase("for (const x of [1, 2, null]) { const v = x.toString(); }")]
    [TestCase("for (let i = 0; i < 3; i++) { try { null.x; } catch (e) { e.y.z; } }")]
    [TestCase("let u; for (let i = 0; i < 3; i++) { !(i > 1 ? u.x : 1); }")]
    [TestCase("let u; const v = 1, w = u.x; var z = 2;")]
    [TestCase("for (let i = 0; i < 3; i++) { Math.max(i, 1n + i); }")]
    [TestCase("for (let i = 0; i < 3; i++) { new Map(i + 1); }")]
    public void AnErrorHasTheSameStackInEveryFrame(string body)
    {
        string Stack(string head)
        {
            var engine = new Engine();
            engine.Execute("'use strict'; var error; " + head.Replace("run(n) { ", "run(n) { 'use strict'; ") + body + " }");
            engine.Execute("try { let r = run(1); if (r.next) r = r.next(); if (r && r.then) r.then(null, e => { error = e; }); } catch (e) { error = e; }");
            var error = engine.Evaluate("error").Should().BeAssignableTo<JsValue>().Subject;
            error.IsObject().Should().BeTrue(head);

            // The body of a generator is a frame of its next().
            return engine.Evaluate("String(error) + error.stack.split('\\n').find(x => /at (run|next) /.test(x)).replace('at next', 'at run')").AsString();
        }

        var expected = Stack(Plain);
        expected.Should().Contain("at run");
        foreach (var head in new[] { Async, Generator, AsyncGenerator })
        {
            Stack(head).Should().Be(expected, head);
        }
    }

    [TestCase(Async, "while (true) n++;")]
    [TestCase(Async, "do n++; while (true);")]
    [TestCase(Async, "for (let i = 0; ; i++) { n += i; }")]
    [TestCase(Generator, "while (true) n++;")]
    [TestCase(Generator, "do n++; while (true);")]
    [TestCase(Generator, "for (let i = 0; ; i++) { n += i; }")]
    [TestCase(Async, "await 1; while (true) n++;")]
    [TestCase(Async, "await 1; for (let i = 0; ; i++) { n += i; }")]
    public void ALimitEndsAnEndlessLoop(string head, string body)
    {
        const string Start = "var r = run(1); r.next && r.next();";

        var limited = new Engine(options => options.LimitStatements(10_000));
        Invoking(() => limited.Execute(head + body + " } " + Start)).Should().ThrowExactly<StatementsCountOverflowException>();

        // Asked for at a bounded rate only.
        using var source = new CancellationTokenSource();
        var cancelled = new Engine(options => options.ObserveCancellation(source.Token));
        cancelled.SetValue("cancel", () => source.Cancel());
        Invoking(() => cancelled.Execute(head + "cancel(); " + body + " } " + Start)).Should().ThrowExactly<ExecutionCanceledException>();
    }

    /// <summary>
    /// A <c>var</c> gets its value when the initializer has one. It is a test of its own because the functions of
    /// <see cref="SuspensionAtEveryOperandTests"/> have a pattern for a parameter, and so no slots for their variables.
    /// </summary>
    [TestCase("var v = 5; try { var v = «1»; } catch { } return v;", 5)]
    [TestCase("var v = 5; try { var w = v + 1, v = «1»; } catch { } return v + w;", 11)]
    [TestCase("var v = 5; for (var i = 0; i < 2; i++) { try { var v = v + i, v = «1»; } catch { } } return v;", 6)]
    public void AVariableKeepsItsValueWhileItsInitializerWaits(string body, int expected)
    {
        var engine = new Engine();
        engine.Execute("async function f() { " + body.Replace("«1»", "await Promise.reject(1)") + " }");
        engine.Execute("function* g() { " + body.Replace("«1»", "yield 1") + " }");
        engine.Execute("function drive(it) { let step = it.next(); while (!step.done) step = it.throw(1); return step.value; }");

        engine.Evaluate("f()").UnwrapIfPromise(TestBudgets.WedgeCeiling).Should().Be(expected);
        engine.Evaluate("drive(g())").Should().Be(expected);
    }

    /// <summary>
    /// Bytes per iteration. They tell from outside whether such work takes the lanes of a plain function, which box no
    /// number and reuse the environment of a loop.
    /// </summary>
    [TestCase("for (let i = 0; i < n; i++) { s = i % 7; }")]
    [TestCase("for (let i = 0; i < n; i++) { let k = i; { const m = k * 2; s = m & 1023; } }")]
    [TestCase("for (let i = 0; i < n; i++) { s += a[i & 3] * 2 - (i % 3); }")]
    [TestCase("for (let i = 0; i < n; i++) { if (i % 3 === 1 && s > i * 2) continue; s -= i; }")]
    [TestCase("let i = 0; while (i < n) { i++; s += i * 0.5; }")]
    [TestCase("let i = 0; do { i += 1; s = s + i * 0.5; } while (i < n);")]
    [TestCase("for (let i = 0; i < n; i++) { for (const x of a) { s += x * 0.5; } }")]
    [TestCase("for (let i = 0; i < n; i++) { try { s += i * 0.5; } catch (e) { s = e; } }")]
    [TestCase("for (let i = 0; i < n; i++) { for (let j = 0; j < 2; j++) { s = j; } }")]
    [TestCase("for (let i = 0; i < n; i++) { for (const k in a) { s = 1; break; } }")]
    [TestCase("for (let i = 0; i < n; i++) { try { throw 1; } catch (e) { s = e; } }")]
    public void WorkThatCannotSuspendAllocatesNoMoreThanInAPlainFunction(string loop)
    {
        const int N = 20_000;

        double PerIteration(string head)
        {
            var engine = new Engine();
            engine.Execute(head + "let s = 0; const a = [1, 2, 3, 4]; " + loop + " return s; }");
            engine.Execute("function start(n) { const r = run(n); if (r && r.next) r.next(); }");
            var start = engine.GetValue("start");
            engine.Invoke(start, N);
            engine.Invoke(start, N);
            var before = GC.GetAllocatedBytesForCurrentThread();
            engine.Invoke(start, N);
            return (GC.GetAllocatedBytesForCurrentThread() - before) / (double) N;
        }

        var plain = PerIteration(Plain);
        foreach (var head in new[] { Async, Generator, AsyncGenerator })
        {
            PerIteration(head).Should().BeLessThan(plain + 4, head);
        }
    }

    /// <summary>
    /// A resume allocates the promise or the result it hands out, about 100 bytes, and no dictionary of the values
    /// that earlier suspensions produced, which takes over 200.
    /// </summary>
    [TestCase("function* run() { yield 1; yield 2; }", "const it = run(); it.next();", "function* run() { yield 1; yield 2; }", "const it = run(); it.next(); it.next();")]
    [TestCase("async function run() { const x = 1; return x; }", "run();", "async function run() { const x = await 1; return x; }", "run();")]
    [TestCase("const run = async x => 1 + x;", "run(1);", "const run = async x => 1 + await x;", "run(1);")]
    public void AResumeKeepsNoValueForAReplay(string function, string use, string resumedFunction, string resumedUse)
    {
        PerActivation(resumedFunction, resumedUse).Should().BeLessThan(PerActivation(function, use) + 200);
    }

    /// <summary>
    /// The place in the body and in one block of it fit into the activation. The rest of what these blocks cost, the
    /// variables among it, is less than 280 bytes; a dictionary for the second place would add 208.
    /// </summary>
    [TestCase("async function run() { const q = 1; try { const x = await 1; return x + q; } catch (e) { return 2; } }")]
    [TestCase("async function run() { const q = 1; if (q) { const x = await 1; s += x; } return q; }")]
    public void ASuspensionInOneBlockNeedsNoDictionaryForItsPlace(string function)
    {
        PerActivation("var s = 0; " + function, "run();").Should().BeLessThan(PerActivation("async function run() { await 1; }", "run();") + 360);
    }

    [Test]
    public void ThePlaceOfAStatementListIsKeptInOnePlaceOnly()
    {
        object a = new(), b = new(), c = new();
        var data = new SuspendDataDictionary();
        data.SetStatementListPosition(a, 1);
        data.SetStatementListPosition(b, 2);
        data.SetStatementListPosition(c, 3);

        // The third is in the dictionary and stays there when a slot becomes free, or it would be left behind there.
        data.ClearStatementListPosition(b);
        data.SetStatementListPosition(c, 4);
        data.SetStatementListPosition(b, 5);
        data.ClearStatementListPosition(a);
        data.SetStatementListPosition(b, 6);
        Positions().Should().Equal(0u, 6u, 4u);

        data.ClearStatementListPosition(c);
        data.ClearStatementListPosition(b);
        Positions().Should().Equal(0u, 0u, 0u);

        uint[] Positions() => [data.GetStatementListPosition(a), data.GetStatementListPosition(b), data.GetStatementListPosition(c)];
    }

    private static double PerActivation(string function, string use)
    {
        const int N = 2_000;
        var engine = new Engine();
        engine.Execute(function + " function start() { for (let i = 0; i < " + N + "; i++) { " + use + " } }");
        var script = Engine.PrepareScript("start()");
        engine.Execute(script);
        engine.Execute(script);
        var before = GC.GetAllocatedBytesForCurrentThread();
        engine.Execute(script);
        return (GC.GetAllocatedBytesForCurrentThread() - before) / (double) N;
    }
}
