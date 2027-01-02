#nullable enable

using System.Reflection;
using Jint.Native;
using Jint.Native.Function;
using Jint.Runtime;
using Jint.Runtime.Interop;

namespace Jint.Tests.Runtime;

/// <summary>
/// The default backstop against unbounded script recursion
/// (<see cref="Options.ConstraintOptions.StackOverflowGuard"/>). Without it every script below ends the
/// host process with a native stack overflow, which no <c>catch</c> can see and no test can assert on —
/// so the value of these tests is that they run at all.
/// </summary>
/// <remarks>
/// <para>
/// Every engine here uses the default guard. The benchmark gate prices the probe honestly, while
/// <c>Jint.Tests.PublicInterface.HostStackOverflowGuardTests</c> pins both the default and the explicit
/// opt-out.
/// </para>
/// <para>
/// Every body runs on a dedicated thread with an explicit 1 MB stack: the platform default the guard has
/// to work on, small enough to reach in well under a second, and deliberately not
/// <see cref="DedicatedThread.LargeStackSize"/>, whose 16 MB is what has been hiding this whole class of
/// failure from the suite. Running in-process is safe precisely because the guard works; if it regresses,
/// the symptom is a dead test host, which is the honest report.
/// </para>
/// </remarks>
public class StackOverflowGuardTests
{
    private const int SmallStack = 1024 * 1024;

    private static Engine Guarded(Action<Options>? configure = null) => new(options => configure?.Invoke(options));

    private static Engine GuardedOnLane(bool maxExecutionStackCount) => maxExecutionStackCount
        ? Guarded(options => options.Constraints.MaxExecutionStackCount = 2500)
        : Guarded();

    /// <summary>
    /// One entry per route into a function body, each with and without
    /// <see cref="Options.ConstraintOptions.MaxExecutionStackCount"/>. Every one of them kills the process
    /// unguarded. With that option set each continues on further threads and has to stop at the count, also where the
    /// recursion pushes no call-stack frame. All of them are sloppy-mode deliberately:
    /// proper tail calls apply to strict functions only, so none of these is trampolined and every one
    /// really does grow the native stack.
    /// </summary>
    public static TestCases<string, string, bool> UnboundedRecursions
    {
        get
        {
            var cases = new TestCases<string, string, bool>();
            foreach (var maxExecutionStackCount in new[] { false, true })
            {
                cases.Add("call", "function f() { return f(); } f();", maxExecutionStackCount);
                cases.Add("new", "function F() { new F(); } new F();", maxExecutionStackCount);
                cases.Add("accessor", "var o = { get x() { return o.x; } }; o.x;", maxExecutionStackCount);
                cases.Add("coercion", "var o = { valueOf: function () { return o + 1; } }; o + 1;", maxExecutionStackCount);
                cases.Add("proxy trap", "var p = new Proxy({}, { get: function (t, k) { return p[k]; } }); p.a;", maxExecutionStackCount);
                cases.Add("method", "var o = { m: function () { return this.m(); } }; o.m();", maxExecutionStackCount);
                cases.Add("apply", "function f() { return f.apply(null, []); } f();", maxExecutionStackCount);
                cases.Add("class field", "class C { x = new C(); } new C();", maxExecutionStackCount);
            }

            return cases;
        }
    }

    [TestCaseSource(nameof(UnboundedRecursions))]
    public void UnboundedRecursionThrowsARangeErrorInsteadOfKillingTheProcess(string route, string script, bool maxExecutionStackCount)
    {
        _ = route;

        DedicatedThread.Run(
            () =>
            {
                var engine = GuardedOnLane(maxExecutionStackCount);

                var exception = Assert.Throws<JavaScriptException>(() => engine.Execute(script))!;
                exception.Message.Should().Be("Maximum call stack size exceeded");
                exception.Error.Get("name").AsString().Should().Be("RangeError");
            },
            maxStackSize: SmallStack);
    }

    [TestCaseSource(nameof(UnboundedRecursions))]
    public void ScriptCanCatchTheRangeErrorItself(string route, string script, bool maxExecutionStackCount)
    {
        _ = route;

        DedicatedThread.Run(
            () =>
            {
                var engine = GuardedOnLane(maxExecutionStackCount);
                var caught = engine.Evaluate($"(function () {{ try {{ {script} }} catch (e) {{ return e instanceof RangeError; }} }})()");
                caught.AsBoolean().Should().BeTrue();
            },
            maxStackSize: SmallStack);
    }

    /// <summary>
    /// The recovery test the guard lives or dies by: catching near-exhaustion has to leave the engine in
    /// the state it was in before, not merely alive. Firing at a steady depth on successive runs is the
    /// strongest single signal available here — a frame, an execution context or a native stack slot
    /// left behind by the unwind would shorten every run after the first.
    /// <para>
    /// The first two runs are warm-ups whose depths are discarded. Depth is a count of native stack
    /// frames, so it moves whenever the JIT re-compiles any interpreter method the recursion runs
    /// through, and the promoted code has a different frame size. Observed on CI at 543/533/533,
    /// 613/533/533, 705/571/571 and 533/713/696 — note the last one rises and then falls, and note that
    /// a <em>drop</em> is exactly the shape a leaked frame produces, so measuring from cold confounds
    /// the runtime with the defect. Two rounds are discarded rather than one because the
    /// <c>fib(20)</c> recovery check inside each round promotes code of its own, so a single warm-up
    /// still left the second measured round moving.
    /// </para>
    /// <para>
    /// No spread bound survives that wobble: a 25% allowance was still broken by an observed 751/…/533,
    /// a single recompilation step of 29%. What separates the defect from the runtime is <em>shape</em>,
    /// not size — a leak leaves the same residue on every fire, so the depths march strictly downward,
    /// while a recompilation steps once and holds. The assertion below therefore fails only on the march.
    /// </para>
    /// </summary>
    [Test]
    public void TheEngineIsUnchangedAfterTheGuardFires()
    {
        DedicatedThread.Run(
            () =>
            {
                var engine = Guarded();
                engine.Execute("var depth = 0; function f() { depth++; return f(); }");
                engine.Execute("function fib(n) { return n < 2 ? n : fib(n - 1) + fib(n - 2); }");

                var depths = new List<double>();
                const int warmupRounds = 2;
                const int measuredRounds = 5;
                for (var round = 0; round < warmupRounds + measuredRounds; round++)
                {
                    engine.Evaluate("depth = 0");
                    Assert.Throws<JavaScriptException>(() => engine.Evaluate("f()"));

                    // the first rounds are warm-ups; see the remarks above
                    if (round >= warmupRounds)
                    {
                        depths.Add(engine.Evaluate("depth").AsNumber());
                    }

                    // the interpreter still works, and the call stack it works on is the one it started with
                    engine.Evaluate("fib(20)").AsNumber().Should().Be(6765);
                    engine.CallStack.Count.Should().Be(0);
                    engine.IsEvaluationInProgress.Should().BeFalse();
                }

                // A leak marches, a recompilation steps: an unwind that leaves anything behind shortens
                // EVERY following round, so the leak signature is depth falling round after round with a
                // compounding total loss. A JIT frame-size change moves the depth once — in either
                // direction, by up to 29% observed — and then holds, which is why no spread bound works
                // here (a 25% one was broken on CI). Fail only on the march: at least three of the four
                // adjacent pairs falling AND more than 10% lost end to end. Five measured rounds give the
                // shape room to show; three successive downward recompilations this late in warm-up would
                // be needed to fake it. The deterministic leak signals (CallStack.Count == 0,
                // IsEvaluationInProgress false, fib recovering) are asserted per round above regardless.
                var fallingPairs = 0;
                for (var i = 1; i < depths.Count; i++)
                {
                    if (depths[i] < depths[i - 1])
                    {
                        fallingPairs++;
                    }
                }

                var totalLoss = 1 - depths[depths.Count - 1] / depths[0];
                (fallingPairs >= measuredRounds - 2 && totalLoss > 0.10).Should().BeFalse(
                    $"an unwind that left anything behind would shorten every following run "
                    + $"(depths: {string.Join("/", depths)}, falling pairs: {fallingPairs}, total loss: {totalLoss:P0})");
                depths.Min().Should().BeGreaterThan(100, "a guard that fires this early would be a limit, not a backstop");
            },
            maxStackSize: SmallStack);
    }

    /// <summary>
    /// A throw out of a callee skips the pool returns the normal path performs — that is true of every
    /// JavaScript <c>throw</c> and is not new here — so what matters is that the pools stay <em>usable</em>:
    /// a balanced workload run afterwards must settle back at the pool's capacity instead of allocating a
    /// fresh instance per rent forever.
    /// </summary>
    [Test]
    public void ThePoolsStillRecycleAfterTheGuardFires()
    {
        DedicatedThread.Run(
            () =>
            {
                var engine = Guarded();
                engine.Execute("function f(a, b, c) { return f(a, b, c); }");
                engine.Execute("function add(a, b, c) { return a + b + c; }");

                Assert.Throws<JavaScriptException>(() => engine.Evaluate("f(1, 2, 3)"));

                // warm, then measure: a balanced rent/return workload must not create a single new instance
                engine.Evaluate("(function () { var t = 0; for (var i = 0; i < 1000; i++) { t += add(i, 1, 2); } return t; })()");
                var createdBefore = engine._referencePool.CreatedCount;
                var total = engine.Evaluate("(function () { var t = 0; for (var i = 0; i < 10000; i++) { t += add(i, 1, 2); } return t; })()");

                total.AsNumber().Should().Be(50025000);
                engine._referencePool.CreatedCount.Should().Be(createdBefore, "the reference pool must recycle again once the unwind is over");
            },
            maxStackSize: SmallStack);
    }

    /// <summary>
    /// The guard is a backstop, not a policy. <see cref="Options.ConstraintOptions.MaxRecursionDepth"/>
    /// counts frames and is checked before the callee is entered, so it is what a host configuring both
    /// gets to see.
    /// </summary>
    [Test]
    public void ARecursionLimitStillFiresFirst()
    {
        DedicatedThread.Run(
            () =>
            {
                var engine = Guarded(options => options.Constraints.MaxRecursionDepth = 20);
                Assert.Throws<RecursionDepthOverflowException>(() => engine.Execute("function f() { return f(); } f();"));
            },
            maxStackSize: SmallStack);
    }

    /// <summary>
    /// A recursion limit set well above what the native stack can hold is a limit in name only — the
    /// process dies before the count is reached. The backstop is what answers instead, which is the point
    /// of it being a backstop rather than a replacement.
    /// </summary>
    [Test]
    public void AnUnreachableRecursionLimitFallsThroughToTheGuard()
    {
        DedicatedThread.Run(
            () =>
            {
                var engine = Guarded(options => options.Constraints.MaxRecursionDepth = 1_000_000);
                var exception = Assert.Throws<JavaScriptException>(() => engine.Execute("function f() { return f(); } f();"))!;
                exception.Message.Should().Be("Maximum call stack size exceeded");
            },
            maxStackSize: SmallStack);
    }

    /// <summary>
    /// A proper tail call replaces the caller's frame instead of stacking one on top of it, so a strict
    /// tail recursion consumes no native stack however deep it goes and there is nothing for the guard to
    /// fire on. That is why the probe sits on the entry points that add a frame — <c>Call</c>,
    /// <c>CallWithStackFrame</c>, <c>CallFromRegisters</c>, <c>Construct</c> — and not inside
    /// <c>CallOnce</c>/<c>CallCore</c>, which the tail-call trampoline re-enters from a loop. Put it there
    /// and this recursion would pay a probe per hop for a stack that never moves.
    /// </summary>
    [Test]
    public void AProperTailCallIsNotGuardedBecauseItGrowsNoStack()
    {
        DedicatedThread.Run(
            () =>
            {
                var engine = Guarded();

                var result = engine.Evaluate(
                    """
                    "use strict";
                    function sum(n, total) {
                        return n === 0 ? total : sum(n - 1, total + n);
                    }
                    sum(100000, 0);
                    """);

                result.AsNumber().Should().Be(5000050000);
            },
            maxStackSize: SmallStack);
    }

    /// <summary>
    /// The other half of the pair: strict mode alone buys nothing, because <c>1 + f(n - 1)</c> is not a
    /// tail position. This recursion does grow the stack, and the guard is what answers.
    /// </summary>
    [Test]
    public void AStrictRecursionOutOfTailPositionStillReachesTheGuard()
    {
        DedicatedThread.Run(
            () =>
            {
                var engine = Guarded();

                var exception = Assert.Throws<JavaScriptException>(() => engine.Execute(
                    """
                    "use strict";
                    function f(n) { return 1 + f(n - 1); }
                    f(1);
                    """))!;

                exception.Message.Should().Be("Maximum call stack size exceeded");
            },
            maxStackSize: SmallStack);
    }

    /// <summary>
    /// <see cref="Options.ConstraintOptions.MaxExecutionStackCount"/> selects the older lane, which
    /// continues the call chain on a fresh thread rather than throwing. The guard stays on beside it, a few frames
    /// deeper, and would throw first if the lane did not ask for more stack.
    /// </summary>
    [Test]
    public void WithMaxExecutionStackCountACallMovesBeforeTheGuardThrows()
    {
        DedicatedThread.Run(
            () =>
            {
                var engine = Guarded(options => options.Constraints.MaxExecutionStackCount = 2500);

                // deeper than a 1 MB stack holds: the call hops threads instead of throwing
                engine.Execute("var depth = 0; function f(n) { depth++; return n === 0 ? depth : f(n - 1); }");
                engine.Evaluate("f(2000)").AsNumber().Should().Be(2001);

                // and it still throws its RangeError once the configured count is passed
                var exception = Assert.Throws<JavaScriptException>(() => engine.Evaluate("(function g() { return g(); })()"))!;
                exception.Message.Should().Be("Maximum call stack size exceeded");
            },
            maxStackSize: SmallStack);
    }

    /// <summary>
    /// The same routes, finite and deeper than a 1 MB stack holds: what
    /// <see cref="Options.ConstraintOptions.MaxExecutionStackCount"/> is for. None of them evaluates a call expression,
    /// so it is the function that moves, at its entry.
    /// </summary>
    public static TestCases<string, string> FiniteRecursionsWithoutACall => new()
    {
        { "new", "function F(n) { this.depth = n === 0 ? 0 : new F(n - 1).depth + 1; } new F(3000).depth;" },
        { "getter", "var n = 3000, o = { get x() { return n-- === 0 ? 0 : o.x + 1; } }; o.x;" },
        { "setter", "var depth = 0, o = { set x(n) { if (n !== 0) { depth++; o.x = n - 1; } } }; o.x = 3000; depth;" },
        { "coercion", "var n = 3000, o = { valueOf: function () { return n-- === 0 ? 0 : o + 1; } }; o + 0;" },
        { "call", "var n = 3000; function f(a) { return n-- === 0 ? 0 : o + a; } var o = { valueOf: Function.prototype.call.bind(f, null, 1) }; o + 0;" },
        { "apply", "var n = 3000; function f(a) { return n-- === 0 ? 0 : o + a; } var o = { valueOf: Function.prototype.apply.bind(f, null, [1]) }; o + 0;" },
        { "Reflect.apply", "var n = 3000; function f(a) { return n-- === 0 ? 0 : o + a; } var o = { valueOf: Reflect.apply.bind(null, f, null, [1]) }; o + 0;" },
        { "proxy trap", "var n = 3000, p = new Proxy({}, { get: function () { return n-- === 0 ? 0 : p.a + 1; } }); p.a;" },
        { "class field", "var n = 3000; class C { depth = n-- === 0 ? 0 : new C().depth + 1; } new C().depth;" },
        { "super", "function make(n) { return n === 0 ? Object : class extends make(n - 1) { }; } var depth = 0, C = make(200); function F(n) { new C(); this.depth = n === 0 ? 0 : new F(n - 1).depth + 1; } new F(3000).depth;" },
    };

    [TestCaseSource(nameof(FiniteRecursionsWithoutACall))]
    public void AFiniteRecursionWithoutACallExpressionContinuesOnAFreshThread(string route, string script)
    {
        DedicatedThread.Run(
            () =>
            {
                var engine = Guarded(options => options.Constraints.MaxExecutionStackCount = 100_000);
                engine.Evaluate(script).AsNumber().Should().Be(3000);
            },
            joinTimeout: TestBudgets.WedgeCeiling,
            timeoutMessage: $"'{route}' did not return within {TestBudgets.WedgeCeiling}",
            maxStackSize: SmallStack);
    }

    /// <summary>
    /// What a call may reach that probes the native stack for itself and cannot move to another thread. The rows after
    /// the first nine are the ones with a long way to that probe: script and native code in between, a value nested
    /// twenty deep, or a recursion of its own that makes no call.
    /// </summary>
    public static TestCases<string, string> CallsThatReachANativeProbe => new()
    {
        { "host delegate", "host(1)" },
        { "ClrFunction", "clr(1)" },
        { "bound function", "bound(1)" },
        { "host delegate as a callback", "[1].map(host)" },
        { "read through a proxy", "proxy.a" },
        { "join", "[1, [2]].join()" },
        { "flat", "[1, [2]].flat()" },
        { "JSON.stringify", "JSON.stringify({ a: 1 })" },
        { "new Function", "new Function('return 1')" },
        { "proxy in a constructor", "new C()" },
        { "proxy in a coercion", "+coerced" },
        { "JSON.stringify, nested", "JSON.stringify(nested)" },
        { "nested constructors", "new Tree(15)" },
        { "nested getters", "(left = 15, tree.next)" },
        { "nested coercions", "(left = 15, +chain)" },
    };

    /// <summary>
    /// With <see cref="Options.ConstraintOptions.MaxExecutionStackCount"/> set, a call either stays because the stack
    /// holds what it needs or continues on a fresh thread. It threw instead just above the point where it moves: the
    /// call expression found the runtime's reserve intact and stayed, and the native code it called found it used up a
    /// few frames later. A recursion that calls the host crosses that point once per stack, so this walks the stack
    /// across it in steps of the stack's alignment rather than repeating a recursion. It is also what fails when the
    /// frames between a call and those probes outgrow <c>StackGuard.HopMargin</c>.
    /// </summary>
    [TestCaseSource(nameof(CallsThatReachANativeProbe))]
    public void ACallStaysOrMovesAtEveryPositionOfTheLanesEdge(string route, string expression)
    {
        _ = route;
        DedicatedThread.Run(
            () =>
            {
                const int Stride = 1024;
                var engine = Guarded(options => options.Constraints.MaxExecutionStackCount = 100_000);
                engine.SetValue("host", new Func<double, double>(x => x));
                engine.SetValue("clr", new ClrFunction(engine, "clr", static (_, arguments) => arguments[0]));
                engine.Execute($$"""
                    var proxy = new Proxy({ a: 1 }, {}), nested = {};
                    var bound = function (x) { return x; }.bind(null), coerced = { valueOf() { return proxy.a; } };
                    class C { field = proxy.a; }
                    for (var i = 0; i < 20; i++) { nested = { nested }; }
                    class Tree { constructor(depth) { this.leaf = proxy.a; if (depth) { this.next = new Tree(depth - 1); } } }
                    var left, tree = { get next() { return left-- === 0 ? proxy.a : this.next; } };
                    var chain = { valueOf() { return left-- === 0 ? proxy.a : +this; } };
                    function reach() { return {{expression}}; }
                    function call() { reach(); return true; }
                    """);
                var call = engine.GetValue("call");

                var edge = 0;
                while (DedicatedThread.WithStackInUse(edge, engine._stackGuard.TryEnterOnCurrentStack))
                {
                    edge += Stride;
                }

                // The call is made some frames further down than the edge was looked for, so it moves before the walk ends.
                const int Walked = 12 * Stride;
                edge.Should().BeGreaterThan(Walked);
                for (var position = edge - Walked; position <= edge; position += 16)
                {
                    Caught.Exception(() => DedicatedThread.WithStackInUse(position, () => engine.Invoke(call))).Should().BeNull($"{position} bytes down");
                }
            },
            maxStackSize: SmallStack);
    }

    /// <summary>
    /// A call that has just moved to a new thread stays there even if that thread does not hold the lane's margin, which
    /// is what a host gets that sets a small default stack size for the process: the next thread would be no larger,
    /// and the call moved from one to the next without end. Only that call stays unasked, not the ones it makes.
    /// </summary>
    [Test]
    public void ACallThatHasJustMovedDoesNotMoveAgain()
    {
        DedicatedThread.Run(
            () =>
            {
                const int Stride = 1024;
                var guard = Guarded(options => options.Constraints.MaxExecutionStackCount = 100_000)._stackGuard;

                var low = 0;
                while (DedicatedThread.WithStackInUse(low, guard.TryEnterOnCurrentStack))
                {
                    low += Stride;
                }

                guard.StayOnEmptyStack();
                DedicatedThread.WithStackInUse(low + Stride, guard.TryEnterOnCurrentStack).Should().BeTrue();
                DedicatedThread.WithStackInUse(low + Stride, guard.TryEnterOnCurrentStack).Should().BeFalse();
            },
            maxStackSize: SmallStack);
    }

#if !NETFRAMEWORK
    /// <summary>
    /// With the guard off, native code that recurses can call a function with less stack
    /// left than the lane's margin. Asking for the margin there without asking for the reserve first would itself
    /// overflow the stack and end the test host. Not on .NET Framework, where a refused probe is an exception the
    /// runtime has to dispatch in what is left.
    /// </summary>
    [Test]
    public void ACallMovesWithLessStackLeftThanTheMargin()
    {
        DedicatedThread.Run(
            () =>
            {
                const int Stride = 1024;
                var engine = Guarded(options => options.Constraints.MaxExecutionStackCount = 100_000);

                var reserve = 0;
                while (DedicatedThread.WithStackInUse(reserve, System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack))
                {
                    reserve += Stride;
                }

                // Refused here first, where there is still room to compile what the call below runs.
                DedicatedThread.WithStackInUse(reserve + Stride, engine._stackGuard.TryEnterOnCurrentStack).Should().BeFalse();

                // The runtime keeps 128 KB in a 64-bit process and 64 KB in a 32-bit one. This leaves 24 KB of it.
                var position = reserve + (IntPtr.Size == 8 ? 104 : 40) * Stride;
                DedicatedThread.WithStackInUse(position, engine._stackGuard.TryEnterOnCurrentStack).Should().BeFalse();
            },
            maxStackSize: SmallStack);
    }
#endif

    /// <summary>
    /// The native-stack probe at the top of an interop or forwarding type's <c>Call</c> is the only probe on
    /// every route that reaches it without a dispatcher above it — <c>JintCallExpression</c>'s native branch,
    /// <c>Engine.Invoke</c>'s copy, <c>Function.prototype.apply</c>, every callback dispatch, every bound- and
    /// proxy-forwarding hop. Delete one and the guard is simply gone there, which ends the host process
    /// instead of failing an assertion: removing <c>ClrFunction</c>'s aborts the run inside
    /// <c>Jint.Tests.PublicInterface.HostNativeRecursionGuardTests</c> with a native stack overflow.
    /// <para>
    /// So the four probes are pinned by name here, read out of the IL rather than from a list somebody
    /// maintains, and a fifth <see cref="Function"/> that starts probing has to be added deliberately. A test
    /// that <em>names</em> the missing probe is worth having beside one that dies of it.
    /// </para>
    /// </summary>
    [Test]
    public void ExactlyTheInteropAndForwardingFunctionsProbeTheNativeStack()
    {
        var probing = new List<string>();

        foreach (var type in typeof(Engine).Assembly.GetTypes())
        {
            if (!typeof(Function).IsAssignableFrom(type))
            {
                continue;
            }

            var call = type.GetMethod(
                nameof(Function.Call),
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly,
                binder: null,
                [typeof(JsValue), typeof(JsValue[])],
                modifiers: null);

            if (call is not null && CallsMethodNamed(call, "EnsureNativeStackHeadroom"))
            {
                probing.Add(type.Name);
            }
        }

        probing.Sort(StringComparer.Ordinal);

        // Not implied by the equality below: an IL scan that stopped finding anything would produce an empty
        // set, and the only thing that catches that is asking for the set to be non-empty first.
        probing.Should().NotBeEmpty();
        probing.Should().Equal("BindFunction", "ClrFunction", "DelegateWrapper", "HostFunction");
    }

    /// <summary>
    /// Whether <paramref name="method"/>'s body calls a parameterless method of this name. A linear scan
    /// rather than a decoder: a four-byte operand that both begins with a call opcode and resolves to a
    /// method of the wanted name is not a case worth a disassembler, and the scan cannot miss a real call.
    /// </summary>
    private static bool CallsMethodNamed(MethodBase method, string name)
    {
        var il = method.GetMethodBody()?.GetILAsByteArray();
        if (il is null)
        {
            return false;
        }

        for (var i = 0; i + 4 < il.Length; i++)
        {
            const byte Call = 0x28;
            const byte Callvirt = 0x6F;
            if (il[i] != Call && il[i] != Callvirt)
            {
                continue;
            }

            MethodBase? target;
            try
            {
                target = method.Module.ResolveMethod(BitConverter.ToInt32(il, i + 1));
            }
            catch (ArgumentException)
            {
                continue;
            }

            if (string.Equals(target?.Name, name, StringComparison.Ordinal) && target!.GetParameters().Length == 0)
            {
                return true;
            }
        }

        return false;
    }
}
