#nullable enable

using Jint.Native;
using Jint.Native.Function;
using Jint.Runtime.Debugger;
using Jint.Runtime.Interpreter;

namespace Jint.Tests.Runtime;

/// <summary>
/// A function that declares functions or classes has its bindings in fixed slots, as any other function up to the
/// limit. Every script here runs as it is and with so many more names that the function is over the limit and keeps a
/// dictionary, and has to give the same result both ways.
/// </summary>
public class NestingFunctionSlotTests
{
    private const int Limit = 64;

    private static JintFunctionDefinition.State StateOf(Engine engine, string name = "f")
        => ((ScriptFunction) engine.GetValue(name))._functionDefinition!.Initialize();

    private static string Names(int count) => string.Join(", ", Enumerable.Range(0, count).Select(static i => "pad" + i));

    [Test]
    public void AFunctionThatDeclaresFunctionsAndClassesHasSlots()
    {
        var engine = new Engine();
        engine.Execute("function f(p) { var v; function g() {} let l; class C {} const c = 1; return g; }");

        var state = StateOf(engine);
        state.UseFixedSlots.Should().BeTrue();
        state.SlotNames!.Select(static x => x.Name).Should().Equal("p", "g", "v", "l", "C", "c");
        state.FunctionsToInitialize!.Single().Slot.Should().Be(1);
        state.CanUseFastFDI.Should().BeFalse("a function object is new in every call");
    }

    [Test]
    public void AFunctionThatDeclaresOnlyAClassKeepsTheFastCall()
    {
        var engine = new Engine();
        engine.Execute("function f() { class C {} return new C(); }");

        StateOf(engine).SupportsRegisterCall.Should().BeTrue();
    }

    [TestCase("function f(a) { function a() { return 1; } return a; }")]
    [TestCase("function f(a) { var a; function a() { return 1; } return a; }")]
    public void AFunctionNamedLikeAParameterSharesItsSlot(string source)
    {
        var engine = new Engine();
        engine.Execute(source);

        var state = StateOf(engine);
        state.SlotNames!.Select(static x => x.Name).Should().Equal("a");
        state.FunctionsToInitialize!.Single().Slot.Should().Be(0);
        engine.Evaluate("f(5)()").AsNumber().Should().Be(1);
    }

    [TestCase(63, true)]
    [TestCase(64, true)]
    [TestCase(65, false)]
    public void TheLimitCountsEveryBinding(int count, bool hasSlots)
    {
        var engine = new Engine();
        engine.Execute($"function f(p) {{ var {Names(count - 3)}; function g() {{}} class C {{}} }}");

        var state = StateOf(engine);
        state.UseFixedSlots.Should().Be(hasSlots);
        (state.SlotNames?.Length ?? 0).Should().Be(hasSlots ? count : 0);
        state.FunctionsToInitialize!.Single().Slot.Should().Be(hasSlots ? 1 : -1);
    }

    // each function reaches the marker /*pad*/ in its body
    [TestCase("function f(n) { /*pad*/ function g(x) { return x + step; } var step = n & 7; return g(step * 2); } [f(1), f(2), f(9)].join()", "3,6,3")]
    [TestCase("function f() { /*pad*/ return typeof g + typeof v; var v = 1; function g() {} } f() + f()", "functionundefinedfunctionundefined")]
    [TestCase("function f() { /*pad*/ function g() { return 1; } function g() { return 2; } return g(); } f()", "2")]
    [TestCase("function f() { /*pad*/ var g; function g() {} return typeof g; } f()", "function")]
    [TestCase("function f() { /*pad*/ var g = 1; function g() {} return typeof g; } f() + f()", "numbernumber")]
    [TestCase("function f(g) { /*pad*/ function g() { return 'inner'; } return g(); } f(() => 'argument')", "inner")]
    [TestCase("function f() { /*pad*/ function arguments() { return 'own'; } return arguments(); } f(1)", "own")]
    [TestCase("function f() { /*pad*/ function even(n) { return n === 0 || odd(n - 1); } function odd(n) { return n !== 0 && even(n - 1); } return even(10) + ',' + odd(10); } f()", "true,false")]
    [TestCase("function f(n) { /*pad*/ function get() { return n; } function set(x) { n = x; } return { get, set }; } var a = f(1), b = f(2); a.set(10); a.get() + ',' + b.get()", "10,2")]
    [TestCase("function f(n) { /*pad*/ function g() { return 1; } if (n === 0) return g(); return f(n - 1) + g(); } f(5)", "6")]
    [TestCase("function f() { /*pad*/ var before = typeof g; { function g() {} } return before + typeof g; } f() + f()", "undefinedfunctionundefinedfunction")]
    [TestCase("function f() { /*pad*/ function g() { return 1; } { function g() { return 2; } } return g(); } f()", "2")]
    [TestCase("function f() { /*pad*/ function g() { return 1; } g = 2; return g; } f()", "2")]
    [TestCase("function f() { /*pad*/ try { new C(); } catch (e) { var r = e.name; } class C {} return r + typeof C; } f() + f()", "ReferenceErrorfunctionReferenceErrorfunction")]
    [TestCase("function f() { /*pad*/ function make() { return new C(); } class C { v = 3; } return make().v; } f()", "3")]
    [TestCase("function f() { /*pad*/ function make() { return new C(); } try { make(); } catch (e) { return e.name; } class C {} } f()", "ReferenceError")]
    [TestCase("function f() { /*pad*/ class C { static self() { return C; } } var old = C; C = 1; return (old.self() === old) + ',' + C; } f()", "true,1")]
    [TestCase("function f(n) { /*pad*/ class C { static x = n; } return C; } var a = f(1), b = f(2); a.x + ',' + b.x + ',' + (a === b)", "1,2,false")]
    [TestCase("function f() { /*pad*/ function g() { return 1; } var s = ''; for (var i = 0; i < 3; i++) { s += 'a' + g(); } var t = s; s += 'b'; return t + ',' + s; } f()", "a1a1a1,a1a1a1b")]
    [TestCase("function f() { 'use strict'; /*pad*/ function g() { return 1; } return eval('g() + 1'); } f()", "2")]
    [TestCase("function f() { /*pad*/ function g() { return v; } var v = 1; eval('var v = 2; var w = 3'); return g() + w; } f()", "5")]
    [TestCase("function f() { /*pad*/ function g() { return this === undefined; } return () => g() + ',' + this.v; } f.call({ v: 7 })()", "false,7")]
    [TestCase("function* f() { /*pad*/ function g(x) { return x * 2; } var a = yield g(1); class C { v = g(a); } yield new C().v; } var it = f(); it.next(); it.next(4).value", "8")]
    [TestCase("function F(v) { /*pad*/ function twice() { return v * 2; } this.v = twice(); } new F(2).v + ',' + new F(3).v", "4,6")]
    [TestCase("function f(...rest) { /*pad*/ function g() { return rest.length; } return g(); } f(1, 2)", "2")]
    [TestCase("function f({ a }, b) { /*pad*/ function a() { return 'inner'; } return a() + b; } f({ a: 1 }, 2)", "inner2")]
    public void SlotsAndTheDictionaryGiveTheSameResult(string script, string expected)
    {
        foreach (var pad in new[] { "", $"var {Names(Limit + 1)};" })
        {
            var engine = new Engine();
            var prepared = Engine.PrepareScript("String((0, eval)(" + System.Text.Json.JsonSerializer.Serialize(script.Replace("/*pad*/", pad)) + "))");
            for (var run = 0; run < 3; run++)
            {
                engine.Evaluate(prepared).AsString().Should().Be(expected, $"run {run} with '{pad}'");
            }
        }
    }

    [Test]
    public void AClosureKeepsTheBindingsOfItsCall()
    {
        var engine = new Engine();
        engine.Execute("""
            function f(n) { function get() { return n + v; } var v = n * 10; return get; }
            var all = [];
            for (var i = 0; i < 50; i++) { all.push(f(i)); }
            """);

        for (var i = 0; i < 50; i++)
        {
            engine.Evaluate($"all[{i}]()").AsNumber().Should().Be(i * 11);
        }
    }

    /// <summary>
    /// The arrow names nothing of the function, so without the debugger the environment of one with slots is reused.
    /// </summary>
    [TestCase(0)]
    [TestCase(30)]
    [TestCase(70)]
    public void WhatTheDebuggerTookInACallKeepsItsValues(int otherNames)
    {
        var engine = new Engine(static options =>
        {
            options.Debugger.Enabled = true;
            options.Debugger.StatementHandling = DebuggerStatementHandling.Script;
        });
        engine.Execute($$"""
            function f(a) { var {{Names(otherNames + 1)}}; var h = () => outer;
            var b = a;
            b; }
            """);

        JsValue? closure = null;
        DebugScope? scope = null;
        engine.Debugger.BreakPoints.Set(new BreakPoint(3, 0));
        engine.Debugger.Break += (_, info) =>
        {
            closure ??= engine.Debugger.Evaluate("(() => a + b)");
            scope ??= info.CurrentScopeChain.First(static x => x.BindingNames.Contains("a"));
            return StepMode.None;
        };

        foreach (var argument in new[] { "1", "2" })
        {
            engine.Invoke("f", argument);
            engine.Invoke(closure!).Should().Be("11");
            scope!.GetBindingValue("a").Should().Be("1");
        }
    }

    [Test]
    public void AFunctionWithManyBindingsIsReusedEmpty()
    {
        var engine = new Engine();
        engine.Execute($"function f(first) {{ var {Names(40)}; var found = typeof pad39; pad39 = 1; return found; }}");

        StateOf(engine).SlotNames!.Length.Should().Be(42);
        for (var i = 0; i < 5; i++)
        {
            engine.Evaluate("f(true)").AsString().Should().Be("undefined");
        }
    }
}
