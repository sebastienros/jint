#nullable enable

using Jint.Native;
using Jint.Native.Function;
using Jint.Runtime;
using Jint.Runtime.Environments;

namespace Jint.Tests.Runtime;

/// <summary>
/// A <c>new</c> takes the environment and the slot array that the last call or construction parked, and parks them again
/// when it ends, however it ends. <see cref="CallSlotReuseTests"/> has the same for calls. An environment that was parked
/// twice, or too early, would show as a constructor that sees or changes the bindings of another activation.
/// </summary>
public class ConstructorEnvironmentReuseTests
{
    /// <summary>What the constructor found in its bindings before it wrote to any of them.</summary>
    private const string Bindings = """
        var found = String(a) + ',' + String(v);
        try { l; found += ',l'; } catch (e) { found += ',' + e.name; }
        a = 'old-a'; var v = 'old-v'; let l = 'old-l';
        """;

    private const string Fresh = "undefined,undefined,ReferenceError";

    private const string Fixture = $$"""
        class Base { constructor(a) { {{Bindings}} this.found = found; } }
        class Derived extends Base { constructor(a) { {{Bindings}} super(); this.own = found; } }
        function Plain(a) { {{Bindings}} this.found = found; }
        function invoke(callback) { return callback(); }
        """;

    private static Engine CreateEngine(string script, Action<Options>? configure = null)
    {
        var engine = new Engine(options => configure?.Invoke(options));
        engine.SetValue("fail", new Action(() => throw new InvalidOperationException("host")));
        engine.Execute(script);
        return engine;
    }

    private static ScriptFunction FunctionOf(Engine engine, string name) => (ScriptFunction) engine.Evaluate(name);

    private static FunctionEnvironment ShouldBeParkedEmpty(ScriptFunction function)
    {
        var environment = function._envReuse.Should().BeOfType<FunctionEnvironment>().Which;
        environment._slots.Should().BeNull("the array is parked in one place only");
        environment.NewTarget.Should().BeNull();
        Invoking(() => environment.GetThisBinding()).Should().Throw<JavaScriptException>("a parked environment keeps no instance");

        var slots = function._functionDefinition!._parkedSlots;
        slots.Should().NotBeNull();
        slots!.Should().OnlyContain(slot => !slot.IsInitialized());
        return environment;
    }

    [TestCase("Plain")]
    [TestCase("Base")]
    [TestCase("Derived")]
    public void EveryConstructionTakesTheSameEnvironmentAndFindsItEmpty(string name)
    {
        var engine = CreateEngine(Fixture);
        engine.Execute($"new {name}(1)");
        var function = FunctionOf(engine, name);
        var environment = ShouldBeParkedEmpty(function);
        var slots = function._functionDefinition!._parkedSlots;

        for (var i = 0; i < 4; i++)
        {
            engine.Evaluate($"new {name}().found").Should().Be(Fresh);
            engine.Evaluate($"new {name}().own ?? '{Fresh}'").Should().Be(Fresh);
            ShouldBeParkedEmpty(function).Should().BeSameAs(environment);
            function._functionDefinition!._parkedSlots.Should().BeSameAs(slots);
        }
    }

    [Test]
    public void CallsAndConstructionsPassOneEnvironmentOn()
    {
        var engine = CreateEngine($$"""
            function F(a) { {{Bindings}} if (new.target) { this.found = found; } else { return found + (this === globalThis); } }
            F();
            """);
        var function = FunctionOf(engine, "F");
        var environment = (FunctionEnvironment) function._envReuse!;

        for (var i = 0; i < 4; i++)
        {
            engine.Evaluate("new F().found").Should().Be(Fresh);
            ShouldBeParkedEmpty(function).Should().BeSameAs(environment);
            engine.Evaluate("F()").Should().Be(Fresh + "true");
            ((FunctionEnvironment?) function._envReuse).Should().BeSameAs(environment);
        }
    }

    // Each constructor runs through all of them twice, so an environment that an earlier one parked wrongly is found.
    // A tail call runs after the constructor's own context has ended. Its result decides, or the instance does.
    [TestCase("'use strict'; function other(x) { return { value: x }; } function F(a) { let l = a; this.value = 0; return other(l); }", "new F(7).value", "7")]
    [TestCase("'use strict'; function other(x) { return x; } function F(a) { let l = a; this.value = l; return other(l); }", "new F(7).value", "7")]
    [TestCase("'use strict'; function again(n) { return n > 0 ? new F(n - 1) : null; } function F(n) { let l = n; this.n = l; return again(l); }", "new F(3).n", "0")]
    [TestCase("class A {} function other(x) { new B(false); } class B extends A { constructor(t) { let l = 'l'; super(); this.l = l; if (t) return other(l); } }", "new B(true).l", "l")]
    [TestCase("class A {} function other() { return 1; } class B extends A { constructor() { let l = 1; super(); return other(l); } }", "new B()", "TypeError")]
    [TestCase("class A {} function other() { return { o: 1 }; } class B extends A { constructor() { let l = 1; return other(l); } }", "new B().o", "1")]
    // A return that overrides the instance.
    [TestCase("function F(a) { let l = { a }; this.b = 1; return l; }", "var o = new F(5); o.a + ',' + o.b", "5,undefined")]
    [TestCase("function F(a) { let l = a; this.b = l; return 3; }", "new F(5).b", "5")]
    [TestCase("class A {} class B extends A { constructor(a) { let l = { a }; return l; } }", "new B(5).a", "5")]
    [TestCase("class A {} class B extends A { constructor(a) { let l = a; return l; } }", "new B(5)", "TypeError")]
    // A derived constructor before and after super().
    [TestCase("class A {} class B extends A { constructor(a) { let l = a; this.a = l; super(); } }", "new B(5)", "ReferenceError")]
    [TestCase("class A {} class B extends A { constructor(a) { let l = a; } }", "new B(5)", "ReferenceError")]
    [TestCase("class A {} class B extends A { constructor(a) { let l = a; super(); super(); } }", "new B(5)", "ReferenceError")]
    [TestCase("class A { constructor(x) { let l = x; this.x = l; } } class B extends A { constructor(a) { let l = a; super(l + 1); this.a = l; } }", "var o = new B(5); o.a + ',' + o.x", "5,6")]
    [TestCase("class A { constructor(n) { let l = n; this.inner = l > 0 ? new B(l - 1) : null; this.n = l; } } class B extends A { constructor(a) { let l = a; super(l); this.a = l; } }", "var o = new B(2); [o.a, o.n, o.inner.a, o.inner.n, o.inner.inner.a].join()", "2,2,1,1,0")]
    [TestCase("class B { x = 1; constructor(a) { let l = a; this.y = l + this.x; } }", "new B(5).y", "6")]
    [TestCase("class B extends Array { constructor(a) { let l = a; super(l); } }", "new B(5).length", "5")]
    // A constructor that throws, and one whose parent does.
    [TestCase("function F(a) { let l = a; throw new RangeError(l); }", "new F(5)", "RangeError")]
    [TestCase("class A { constructor() { throw new RangeError(); } } class B extends A { constructor(a) { let l = a; super(l); } }", "new B(5)", "RangeError")]
    [TestCase("function deep() { throw new RangeError(); } function F(a) { let l = a; deep(l); }", "new F(5)", "RangeError")]
    // Constructors that construct themselves, by name and through another function.
    [TestCase("function F(n) { let l = n; const inner = l > 0 ? new F(l - 1) : null; this.n = l; this.inner = inner; }", "var o = new F(3); [o.n, o.inner.n, o.inner.inner.n, o.inner.inner.inner.n].join()", "3,2,1,0")]
    [TestCase("function F(n) { let l = n; const inner = l > 0 ? (F(-1), new F(l - 1)) : null; if (n >= 0) { this.n = l; this.inner = inner; } }", "var o = new F(3); [o.n, o.inner.n, o.inner.inner.n, o.inner.inner.inner.n].join()", "3,2,1,0")]
    [TestCase("var make = n => new F(n); function F(n) { let l = n; const first = l > 0 ? make(l - 1) : null; const second = l > 0 ? make(l - 1) : null; this.sum = l + (first ? first.sum + second.sum : 0); }", "new F(4).sum", "26")]
    // Another new.target, and the one of the constructor again afterwards.
    [TestCase("function G() {} function F(a) { let l = a; this.a = l; this.t = new.target; }", "var o = Reflect.construct(F, [5], G), p = new F(6); [o instanceof G, o instanceof F, o.t === G, o.a, p instanceof F, p.t === F, p.a].join()", "true,false,true,5,true,true,6")]
    [TestCase("function F(a) { let l = a; this.a = l; this.t = String(new.target); }", "new F(1); var o = {}; F.call(o, 2); o.a + o.t", "2undefined")]
    [TestCase("class B { constructor(a) { let l = a; this.a = l; } }", "var p = new Proxy(B, {}); new p(5).a + new B(6).a", "11")]
    // What escapes keeps the bindings of its own activation.
    [TestCase("function F(a) { let l = a; this.get = () => l; }", "var x = new F(1), y = new F(2); x.get() + ',' + y.get()", "1,2")]
    [TestCase("function F(a) { let l = a; this.self = () => this; }", "var x = new F(1), y = new F(2); (x.self() === x) + ',' + (y.self() === y)", "true,true")]
    [TestCase("function F(a) { let l = a; this.target = () => new.target; }", "function G() {} var x = Reflect.construct(F, [1], G); new F(2); String(x.target() === G)", "true")]
    [TestCase("function F(a) { let l = a; this.get = eval('() => a + l'); }", "var x = new F(1), y = new F(2); x.get() + ',' + y.get()", "2,4")]
    [TestCase("function F(a) { var v = a; eval('var w = v'); this.w = w; }", "new F(1).w + ',' + new F(2).w", "1,2")]
    [TestCase("function F(a) { this.args = arguments; a = a + 1; }", "var x = new F(1), y = new F(5); x.args[0] + ',' + y.args[0]", "2,6")]
    [TestCase("'use strict'; function F(a) { this.args = arguments; a = a + 1; }", "var x = new F(1), y = new F(5); x.args[0] + ',' + y.args[0]", "1,5")]
    [TestCase("class A { constructor(...r) { this.r = r; } } class B extends A {}", "var x = new B(1, 2), y = new B(3); x.r.join('') + ',' + y.r.join('')", "12,3")]
    [TestCase("var g = 42; function F(a) { let l = a; this.free = function () { return g; }; }", "var x = new F(1), y = new F(2); x.free() + y.free()", "84")]
    [TestCase("function F(a) { let l = a; return { get l() { return l; } }; }", "var x = new F(1), y = new F(2); x.l + ',' + y.l", "1,2")]
    [TestCase("var F = new Function('a', 'let l = a; this.l = l;'), G = new Function('a', 'let l = a; this.l = l;');", "new F(1).l + ',' + new G(2).l + ',' + new F(3).l", "1,2,3")]
    [TestCase("var log = []; function F(a) { using r = { [Symbol.dispose]() { log.push(a); } }; let l = a; this.l = l; }", "log.length = 0; new F(1); new F(2); log.join()", "1,2")]
    public void AConstructionGivesItsEnvironmentBackOnce(string declarations, string expression, string expected)
    {
        var engine = CreateEngine(declarations);
        engine.SetValue("source", expression);

        // The same code runs often enough for its sites to have caches, in a call that keeps its own activation.
        engine.Execute("function attempt() { try { return String((0, eval)(source)); } catch (e) { return e.name; } }");

        for (var i = 0; i < 6; i++)
        {
            engine.Evaluate("attempt()").Should().Be(expected, $"in round {i + 1}");
        }

        engine.CallStack.Count.Should().Be(0);
        engine.ExecutionContextCount.Should().Be(1);
    }

    [TestCase("fail()", typeof(InvalidOperationException))]
    [TestCase("while (true) {}", typeof(StatementsCountOverflowException))]
    [TestCase("new F(1, true)", typeof(RecursionDepthOverflowException))]
    public void AnInterruptedConstructionLeavesNothingBehind(string interruption, Type expected)
    {
        var engine = CreateEngine(
            $$"""function F(a, interrupt) { var found = String(v); if (interrupt) { var v = 'old'; {{interruption}}; } this.found = found + a; }""",
            options =>
            {
                options.Constraints.MaxRecursionDepth = 10;
                options.LimitStatements(1_000);
            });

        for (var i = 0; i < 4; i++)
        {
            Caught.Exception(() => engine.Execute("new F(1, true)")).Should().BeOfType(expected);
            engine.Evaluate("new F(2, false).found + new F(3, false).found").Should().Be("undefined2undefined3");
            ShouldBeParkedEmpty(FunctionOf(engine, "F"));
        }
    }

    [Test]
    public void EnginesOnSeveralThreadsKeepTheirConstructionsApart()
    {
        var prepared = Engine.PrepareScript("""
            class Point { constructor(x, y) { let sum = x + y; this.sum = sum; } }
            class Named extends Point { constructor(x) { const n = x * 2; super(x, id); this.n = n; } }
            var wrong = 0;
            for (var i = 0; i < 5000; i++) { var p = new Named(i); if (p.sum !== i + id || p.n !== i * 2) wrong++; }
            wrong;
            """);

        var wrong = new double[8];
        Parallel.For(0, wrong.Length, i =>
        {
            var engine = new Engine();
            engine.SetValue("id", i + 1);
            wrong[i] = engine.Evaluate(prepared).AsNumber();
        });

        wrong.Should().OnlyContain(count => count == 0);
    }
}
