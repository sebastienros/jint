#nullable enable

using Jint.Native;
using Jint.Native.Function;
using Jint.Runtime;
using Jint.Runtime.CallStack;

namespace Jint.Tests.Runtime;

/// <summary>
/// What <c>Options.Constraints.MaxRecursionDepth</c> counts, and that the count returns to zero. Two frames are the same
/// function when they have the same definition, so closures that are created again on each level count together. A
/// function without a definition, as a built-in, a host callback or a bound function, counts for itself.
/// </summary>
public class RecursionAccountingTests
{
    private const int Limit = 4;

    /// <summary>
    /// Each script adds one to <c>levels</c> per activation of the function that recurses, and never ends by itself.
    /// </summary>
    [TestCase("function f() { levels++; f(); } f();", 5, "f", "f->f->f->f->f")]
    [TestCase("function f() { levels++; new f(); } new f();", 5, "f", "f->f->f->f->f")]
    [TestCase("var o = { get p() { levels++; return this.p; } }; o.p;", 5, "get p", "get p->get p->get p->get p->get p")]
    [TestCase("var C = class { constructor() { levels++; new C(); } }; new C();", 5, "C", "C->C->C->C->C")]
    [TestCase("var A = class { constructor() { levels++; new B(); } }; var B = class extends A { constructor() { super(); } }; new B();", 5, "B", "B->B->B->B->B")]
    // The functions differ on every level, the definition does not.
    [TestCase("function make() { return function g() { levels++; make()(); }; } make()();", 5, "g", "g->g->g->g->g")]
    [TestCase("var a = []; for (var i = 0; i < 20; i++) a[i] = (n) => { levels++; a[n + 1](n + 1); }; a[0](0);", 5, "a.", null)]
    // forEach is one function, and it is reached first.
    [TestCase("function f() { levels++; [1].forEach(f); } [1].forEach(f);", 5, "forEach", "forEach->forEach->forEach->forEach->forEach")]
    // One bound function counts for itself, and what it is bound to does not get a frame.
    [TestCase("var b = (function () { levels++; b(); }).bind(null); b();", 5, "bound ", "bound ->bound ->bound ->bound ->bound ")]
    [TestCase("function f() { levels++; host(f); } host(f);", 5, "delegate", "delegate->f->delegate->f->delegate->f->delegate->f->delegate->f")]
    public void TheLimitStopsTheRecursionAtTheSameDepth(string script, int levels, string reference, string? chain)
    {
        var engine = CreateEngine();

        for (var run = 0; run < 3; run++)
        {
            engine.SetValue("levels", 0);
            var exception = Invoking(() => engine.Execute(script)).Should().ThrowExactly<RecursionDepthOverflowException>().Which;

            engine.GetValue("levels").Should().Be(levels, $"run {run + 1}");
            exception.CallExpressionReference.Should().Be(reference);
            if (chain is not null)
            {
                exception.CallChain.Should().Be(chain);
            }

            engine.CallStack.Count.Should().Be(0);
        }
    }

    /// <summary>
    /// A bound function that is created again on each level is another function each time, and so is what a host creates.
    /// </summary>
    [TestCase("function f(n) { return n === 0 ? 'end' : viaBound(f, n - 1); } f(3);", 3)]
    [TestCase("function f(n) { return n === 0 ? 'end' : viaHost(n - 1); } f(3);", 3)]
    public void FunctionsWithoutADefinitionCountOneByOne(string script, int limit)
    {
        var engine = new Engine(options => options.Constraints.MaxRecursionDepth = limit);
        engine.Execute("""
            function viaBound(f, n) { return f.bind(null, n)(); }
            function viaHost(n) { return create(n)(); }
            """);
        engine.SetValue("create", new Func<int, Func<JsValue>>(n => () => engine.Invoke("f", n)));

        engine.Evaluate(script).Should().Be("end");
        engine.Evaluate(script).Should().Be("end");
        engine.CallStack.Count.Should().Be(0);
    }

    [Test]
    public void AFunctionThatReturnedIsNotCountedAnyMore()
    {
        var engine = CreateEngine();

        engine.Evaluate("""
            function leaf() { return 1; }
            function f(n) { return n === 0 ? 0 : leaf() + [n].map(leaf)[0] + f(n - 1); }
            var total = 0;
            for (var i = 0; i < 100; i++) total += f(4);
            total;
            """).Should().Be(800);
    }

    [TestCase("throw new Error('x')")]
    [TestCase("fail()")]
    public void AnExceptionOnTheWayOutLeavesNoCountBehind(string failure)
    {
        var engine = CreateEngine();
        engine.SetValue("fail", new Action(() => throw new InvalidOperationException("host")));
        engine.Execute($$"""
            function f(n, bad) { if (n === 0) { if (bad) { {{failure}}; } return 'end'; } return [1].map(() => f(n - 1, bad))[0]; }
            """);

        for (var i = 0; i < 10; i++)
        {
            Caught.Exception(() => engine.Evaluate("f(4, true)")).Should().NotBeNull();
            engine.CallStack.Count.Should().Be(0);
            engine.Evaluate("f(4, false)").Should().Be("end");
        }
    }

    /// <summary>
    /// The host forgets every frame in the middle of a recursion: the functions below it count from zero again, and
    /// what still returns must not take anything away from a later call.
    /// </summary>
    [Test]
    public void AResetCallStackForgetsEveryCount()
    {
        var engine = CreateEngine();
        engine.SetValue("reset", new Action(() => engine.Advanced.ResetCallStack()));
        engine.Execute("""
            var levels = 0;
            function f(n, m) { levels++; if (n === 0) { reset(); if (m > 0) f(4, m - 1); return; } f(n - 1, m); }
            function endless() { levels++; endless(); }
            """);

        engine.Evaluate("f(4, 3); levels").Should().Be(20);
        engine.CallStack.Count.Should().Be(0);

        for (var i = 0; i < 3; i++)
        {
            engine.SetValue("levels", 0);
            Invoking(() => engine.Execute("endless()")).Should().ThrowExactly<RecursionDepthOverflowException>();
            engine.GetValue("levels").Should().Be(5);
            engine.Evaluate("f(4, 0); 'end'").Should().Be("end");
        }
    }

    /// <summary>
    /// A tail call keeps the count of the function whose frame it took until the trampoline returns. A reset in between
    /// has forgotten it, and the trampoline then hands back what is not there.
    /// </summary>
    [Test]
    public void AResetInsideATailCallChainLeavesNothingToHandBack()
    {
        var engine = CreateEngine();
        engine.SetValue("reset", new Action(() => engine.Advanced.ResetCallStack()));
        engine.Execute("""
            'use strict';
            function even(n, r) { if (n === r) reset(); return n === 0 ? 'end' : odd(n - 1, r); }
            function odd(n, r) { if (n === r) reset(); return n === 0 ? 'end' : even(n - 1, r); }
            """);

        for (var i = 0; i < 5; i++)
        {
            // Ten activations of two functions, which is more than the limit allows without the reset.
            engine.Evaluate("even(11, 5)").Should().Be("end");
            engine.Evaluate("even(9, -1)").Should().Be("end");
            Invoking(() => engine.Evaluate("even(10, -1)")).Should().ThrowExactly<RecursionDepthOverflowException>();
            engine.CallStack.Count.Should().Be(0);
        }
    }

    [Test]
    public void ARestoredSnapshotStartsWithoutCounts()
    {
        var engine = CreateEngine();
        engine.Execute("var levels = 0; function f() { levels++; f(); }");
        var snapshot = engine.Advanced.CaptureGlobalSnapshot();

        for (var i = 0; i < 3; i++)
        {
            Invoking(() => engine.Execute("f()")).Should().ThrowExactly<RecursionDepthOverflowException>();
            engine.GetValue("levels").Should().Be(5);
            engine.Advanced.RestoreGlobalSnapshot(snapshot);
            engine.GetValue("levels").Should().Be(0);
        }
    }

    [Test]
    public void SuspendedFunctionsAreNotCountedWhileTheyWait()
    {
        var engine = CreateEngine();
        engine.Evaluate("""
            function* walk(n) { yield n; if (n > 0) yield* walk(n - 1); }
            var open = [];
            for (var i = 0; i < 20; i++) { var g = walk(3); g.next(); open.push(g); }
            var seen = 0;
            for (var g of open) for (var x of g) seen++;
            var ended = 0;
            async function later(n) { await null; if (n > 0) await later(n - 1); ended++; }
            for (var i = 0; i < 20; i++) later(3);
            seen;
            """).Should().Be(60);
        engine.Evaluate("ended").Should().Be(80);
        engine.CallStack.Count.Should().Be(0);
    }

    [Test]
    public void EnginesThatShareAPreparedScriptCountApart()
    {
        var prepared = Engine.PrepareScript("""
            var wrong = 0;
            function f(n) { return n === 0 ? 0 : 1 + f(n - 1); }
            for (var i = 0; i < 5000; i++) { if (f(4) !== 4) wrong++; }
            wrong;
            """);

        var wrong = new double[8];
        Parallel.For(0, wrong.Length, i =>
        {
            wrong[i] = CreateEngine().Evaluate(prepared).AsNumber();
        });

        wrong.Should().OnlyContain(count => count == 0);
    }

    /// <summary>
    /// The depths that the call stack returns, compared with a plain count per function, over a long mix of everything
    /// that changes the stack.
    /// </summary>
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public void TheDepthsAreThoseOfACountPerFunction(int seed)
    {
        var engine = new Engine();
        engine.Execute("""
            function make() { return function () { }; }
            var functions = [make(), make(), make(), () => 1, class { }, Math.max, Array.prototype.map, make().bind(null), make().bind(null)];
            """);
        engine.SetValue("host", new Action(() => { }));
        var functions = new List<Function> { (Function) engine.GetValue("host") };
        foreach (var function in engine.GetValue("functions").AsArray())
        {
            functions.Add((Function) function);
        }

        var stack = new JintCallStack(engine.ExecutionContexts, trackRecursionDepth: true);
        var frames = new List<Function>();
        var retained = new List<Function>();
        var counts = new Dictionary<object, int>();
        var context = engine.ExecutionContext;
        var random = new Random(seed);

        static object KeyOf(Function function) => (object?) function._functionDefinition ?? function;

        int Enter(Function function)
        {
            counts.TryGetValue(KeyOf(function), out var count);
            counts[KeyOf(function)] = count + 1;
            return count;
        }

        void Leave()
        {
            counts[KeyOf(frames[frames.Count - 1])]--;
            frames.RemoveAt(frames.Count - 1);
        }

        for (var step = 0; step < 20_000; step++)
        {
            var function = functions[random.Next(functions.Count)];
            switch (random.Next(100))
            {
                case < 45:
                    frames.Add(function);
                    stack.Push(function, expression: null, in context).Should().Be(Enter(function));
                    break;

                case < 80:
                    if (frames.Count > 0)
                    {
                        Leave();
                    }

                    stack.TryPopAndDiscard();
                    break;

                case < 90:
                    if (frames.Count > 0)
                    {
                        retained.Add(frames[frames.Count - 1]);
                        frames[frames.Count - 1] = function;
                        stack.ReplaceTop(function, expression: null).Should().Be(Enter(function));
                    }

                    break;

                case < 97:
                    // A trampoline returns after everything above it, and hands back what it retained. After a reset
                    // that can be more than the function has.
                    foreach (var displaced in retained)
                    {
                        counts.TryGetValue(KeyOf(displaced), out var count);
                        counts[KeyOf(displaced)] = Math.Max(0, count - 1);
                        stack.ReleaseTailRetention(displaced, 1);
                    }

                    retained.Clear();
                    break;

                case < 99:
                    var depth = random.Next(frames.Count + 1);
                    while (frames.Count > depth)
                    {
                        Leave();
                    }

                    stack.TrimTo(depth);
                    break;

                default:
                    // Nothing that was retained is live after the reset, so a real trampoline finds a count of zero.
                    frames.Clear();
                    counts.Clear();
                    stack.Clear();
                    foreach (var displaced in retained)
                    {
                        stack.ReleaseTailRetention(displaced, 1);
                    }

                    retained.Clear();
                    break;
            }

            stack.Count.Should().Be(frames.Count);
        }
    }

    private static Engine CreateEngine()
    {
        var engine = new Engine(options => options.Constraints.MaxRecursionDepth = Limit);
        engine.SetValue("host", new Action<JsValue>(callback => engine.Invoke(callback)));
        return engine;
    }
}
