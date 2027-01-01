#nullable enable

using Jint.Native;
using Jint.Native.Function;
using Jint.Runtime.Debugger;
using Jint.Runtime.Interpreter;

namespace Jint.Tests.Runtime;

/// <summary>
/// A function whose parameter list has a pattern, an initializer or a rest parameter keeps its names in fixed slots, as
/// one with plain names does, unless the list needs a scope of its own. The names of the list are empty slots until it has
/// initialized them (https://tc39.es/ecma262/#sec-functiondeclarationinstantiation).
/// </summary>
// One test measures allocations.
[NonParallelizable]
public class ParameterListSlotTests
{
    private static JintFunctionDefinition.State StateOf(string source)
    {
        var engine = new Engine();
        return ((ScriptFunction) engine.Evaluate($"({source})"))._functionDefinition!.Initialize();
    }

    [TestCase("function ({ a, b }) { var c; let d; }", "a,b,c,d")]
    [TestCase("function ([a, { b: [c] }], d = a, ...e) { }", "a,c,d,e")]
    [TestCase("(a, { [a]: b, ...c }, ...[d]) => b", "a,b,c,d")]
    [TestCase("function (a, b = 2) { var a; function b() { } }", "a,b")]
    [TestCase("function* ({ a }, b = 1) { yield a; }", "a,b")]
    [TestCase("async ({ a }, b = 1) => a", "a,b")]
    public void TheNamesOfTheListHaveSlots(string source, string names)
    {
        var state = StateOf(source);

        state.UseFixedSlots.Should().BeTrue();
        string.Join(",", state.SlotNames!.Select(static x => x.Name)).Should().Be(names);
    }

    [TestCase("function (a, b = () => a) { }")]
    [TestCase("function (a, b = eval('a')) { }")]
    [TestCase("function (a = b) { var b; }")]
    [TestCase("function ({ a }) { eval(a); }")]
    [TestCase("function ({ a }) { return arguments; }")]
    public void AFunctionWithAnotherScopeOrAnArgumentsObjectHasNoSlots(string source)
        => StateOf(source).UseFixedSlots.Should().BeFalse();

    [TestCase("(a, b = 2, c = 'x', d = null, e = -1, f = true) => a", true)]
    [TestCase("function (a = 1) { let b = a; return b; }", true)]
    [TestCase("(a, b = a) => a", false)]
    [TestCase("(a, b = 1, ...c) => a", false)]
    [TestCase("(a = 1, { b }) => a", false)]
    [TestCase("(a = /x/) => a", false)]
    [TestCase("function (a = 1) { function b() { } }", false)]
    [TestCase("async (a = 1) => a", false)]
    public void AListOfNamesAndConstantsTakesItsArgumentsFromRegisters(string source, bool expected)
        => StateOf(source).SupportsRegisterCall.Should().Be(expected);

    // Every script runs in new and in reused environments.
    [TestCase("const f = ({ a, b }) => a + b; f({ a: 1, b: 2 }) + f({ a: 3, b: 4 })", "10")]
    [TestCase("function f(a, b = 2) { return [a, b]; } [f(1), f(1, undefined), f(1, null), f(1, 5, 6), f()].join(';')", "1,2;1,2;1,;1,5;,2")]
    [TestCase("function f(a = -0, b = -1, c = 's', d = true, e = null) { return [Object.is(a, -0), b, c, d, e]; } f().join() + f(0, 0, 0, 0, 0).join()", "true,-1,s,true,false,0,0,0,0")]
    [TestCase("function f(a, ...rest) { return a + rest.length; } [f(1), f(1, 2, 3), f.length].join()", "1,3,1")]
    [TestCase("((a, { b }, c = 1, d) => 0).length + ((a = 1, b) => 0).length", "2")]

    // the temporal dead zone of the list, also after a call that has filled the slots
    [TestCase("function f(a = b, b = 1) { return [a, b]; } const r = [f(5)]; try { f(); } catch (e) { r.push(e.name); } r.push(f(6)); r.join(';')", "5,1;ReferenceError;6,1")]
    [TestCase("function f({ a = b, b }) { return [a, b]; } const r = [f({ a: 1, b: 2 })]; try { f({ b: 2 }); } catch (e) { r.push(e.name); } r.join(';')", "1,2;ReferenceError")]
    [TestCase("function f(a = a) { return a; } const r = [f(1)]; try { f(); } catch (e) { r.push(e.name); } r.join(';')", "1;ReferenceError")]
    [TestCase("function f({ a }) { try { b; } catch (e) { var r = e.name; } let b = a; return r + b; } f({ a: 1 }) + f({ a: 2 })", "ReferenceError1ReferenceError2")]
    [TestCase("function f(a = 1) { const c = a; try { c = 5; } catch (e) { return e.name + c; } } f() + f(2)", "TypeError1TypeError2")]

    // names that the list shares with the body
    [TestCase("function f({ a }, b = 1) { var a, b; return a + b; } f({ a: 1 })", "2")]
    [TestCase("function f({ a }, b = 1) { function a() { return 'inner'; } return a() + b; } f({ a: 1 })", "inner1")]
    [TestCase("function f(a = 1) { { function a() { } } return a; } f()", "1")]

    // the arguments object is not mapped for such a list
    [TestCase("function f(a, b = 2) { arguments[0] = 9; a++; return [a, b, arguments[0], arguments.length]; } f(1).join()", "2,2,9,1")]
    [TestCase("function f({ arguments }) { return arguments; } f({ arguments: 5 })", "5")]
    [TestCase("function f(arguments = 5) { return arguments; } f()", "5")]

    // what leaves the list early leaves nothing behind
    [TestCase("const bad = { get a() { throw new Error('getter'); } }; function f({ a }, b) { return [a, b]; } const r = [f({ a: 1 }, 2)]; try { f(bad, 3); } catch (e) { r.push(e.message); } r.push(f({})); r.join(';')", "1,2;getter;,")]
    [TestCase("let o = null; function f(a, b = o.p) { return [a, b]; } const r = []; try { f(1); } catch (e) { r.push(e.name); } o = { p: 3 }; r.push(f(2)); r.join(';')", "TypeError;2,3")]

    // closures and recursion
    [TestCase("function f({ n }, step = 1) { return () => n += step; } const g = f({ n: 1 }), h = f({ n: 10 }, 5); [g(), g(), h(), g()].join()", "2,3,15,4")]
    [TestCase("function f({ n }) { return () => this.v; } const g = f.call({ v: 1 }, { n: 0 }), h = f.call({ v: 2 }, { n: 0 }); g() + ',' + h()", "1,2")]
    [TestCase("function f({ n }, d = 1) { return n ? f({ n: n - 1 }, n) + d : d; } f({ n: 4 })", "11")]
    [TestCase("function f(n, d = 1) { return n < 2 ? d : f(n - 1) + f(n - 2, n); } f(8)", "63")]
    [TestCase("let depth = 0; const o = { get a() { return depth++ < 2 ? f(o) + 1 : 0; }, b: 5 }; function f({ a, b }) { return a + b; } f(o)", "17")]
    [TestCase("'use strict'; function f(n, sum = 0) { return n ? f(n - 1, sum + n) : sum; } f(100)", "5050")]

    // frames that go on later
    [TestCase("function* f({ a }, b = 2) { a += yield a; yield a + b; } const i = f({ a: 1 }), j = f({ a: 10 }, 20); [i.next().value, j.next().value, i.next(5).value, j.next(6).value].join()", "1,10,8,36")]
    [TestCase("class C { constructor({ a }, b = 2) { this.v = a + b; } } new C({ a: 1 }).v + ',' + new C({ a: 1 }, 5).v", "3,6")]
    [TestCase("function f({ a }, s = 'x') { s += a; const t = s; s += 'z'; return t + s; } f({ a: 1 }) + f({ a: 2 })", "x1x1zx2x2z")]

    // callers that hand over registers
    [TestCase("[3, 1, 2].sort((a, b = 0) => a - b).map((x, i = 9) => x * i).join()", "0,2,6")]
    [TestCase("[1, undefined].map((x = 7) => x).concat([1, 2].reduce((a, b = 1) => a + b)).join()", "1,7,3")]
    [TestCase("'abc'.replace(/(z)?b/g, (m, g = 'none', i = 'f') => m + g + i)", "abnone1c")]
    [TestCase("const f = (a, b = 1) => a + b; [f.call(null, 1), f.apply(null, [1]), f(...[1]), f.bind(null, 1)(), f(1, 2, 3, 4, 5, 6)].join()", "2,2,2,2,3")]
    [TestCase("const f = new Function('{ a }', 'b = 2', 'return a + b'); f({ a: 1 }) + ',' + f({ a: 2 }, 3)", "3,5")]
    public void TheListBindsItsNames(string script, string expected)
    {
        foreach (var debug in new[] { false, true })
        {
            var engine = new Engine(options => options.Debugger.Enabled = debug);
            var prepared = Engine.PrepareScript("String((0, eval)(" + System.Text.Json.JsonSerializer.Serialize("{" + script + "}") + "))");
            for (var run = 0; run < 3; run++)
            {
                engine.Evaluate(prepared).AsString().Should().Be(expected, $"run {run}, debugger {debug}");
            }
        }
    }

    [TestCase(64, true)]
    [TestCase(65, false)]
    public void TheLimitCountsTheNamesOfPatterns(int count, bool hasSlots)
    {
        var names = Enumerable.Range(0, count).Select(static i => "n" + i).ToArray();
        var engine = new Engine();
        engine.Execute($"function f({{ {string.Join(", ", names)} }}) {{ return {string.Join(" + ", names)}; }}");
        engine.Execute($"var o = {{ {string.Join(", ", names.Select(static (n, i) => n + ": " + i))} }};");

        ((ScriptFunction) engine.GetValue("f"))._functionDefinition!.Initialize().UseFixedSlots.Should().Be(hasSlots);
        engine.Evaluate("f(o) + f(o)").AsNumber().Should().Be(count * (count - 1));
    }

    [TestCase("({ a, b }) => a + b", "o")]
    [TestCase("function ({ a, b }) { const c = a; return c + b; }", "o")]
    [TestCase("([a, b]) => a + b", "list")]
    [TestCase("(a, b = 2) => a + b", "1")]
    [TestCase("(a, b = a) => a + b", "1")]
    [TestCase("(a = 1, b = 2, c = 3, d = 4, e = 5) => a + e", "")]
    public void BindingTheListDoesNotAllocate(string function, string arguments)
    {
#if NET
        const int Rounds = 2000;
        var engine = new Engine();
        var run = engine.Evaluate($$"""
            (function (rounds) {
              const o = { a: 1, b: 2 }, list = [1, 2], f = {{function}};
              for (let i = 0; i < rounds; i++) { f({{arguments}}); }
            })
            """);
        engine.Call(run, Rounds);
        engine.Call(run, Rounds);

        var before = GC.GetAllocatedBytesForCurrentThread();
        engine.Call(run, Rounds);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // The call itself allocates its frame, the two literals and the function.
        (allocated / Rounds).Should().Be(0);
#endif
    }

    /// <summary>Engines share the constants with the syntax tree.</summary>
    [Test]
    public void EnginesThatShareAScriptDoNotChangeEachOthersDefaults()
    {
        var prepared = Engine.PrepareScript("var f = (s = 'text', n = 1) => { s += n; n += 1; s += n; return s; }; f() + f()");

        for (var i = 0; i < 3; i++)
        {
            new Engine().Evaluate(prepared).AsString().Should().Be("text12text12");
        }
    }

    /// <summary>
    /// A debugger finds the lexical names in a scope of their own, and not in that of the parameters as well. It stops at
    /// breakpoints, because a <c>debugger</c> statement alone takes the slots from a function.
    /// </summary>
    [Test]
    public void TheDebuggerSeesTheScopesOfTheFunction()
    {
        var engine = new Engine(options =>
        {
            options.Debugger.Enabled = true;
        });
        engine.Debugger.BreakPoints.Set(new BreakPoint(1, 55));
        engine.Debugger.BreakPoints.Set(new BreakPoint(2, 36));
        var seen = new List<string>();
        engine.Debugger.Break += (_, e) =>
        {
            foreach (var scope in e.CurrentScopeChain.Where(static x => x.ScopeType is DebugScopeType.Block or DebugScopeType.Local))
            {
                seen.Add($"{scope.ScopeType}: {string.Join(" ", scope.BindingNames.Where(static x => x != "arguments").Select(name => $"{name}={scope.GetBindingValue(name)?.ToString() ?? "none"}"))}");
            }

            return StepMode.None;
        };

        engine.Execute("""
            function f({ a }, b = 2, ...c) { var v = 3; let l = 4; return l; }
            function g(a, b = 2) { const k = a; return k; }
            f({ a: 1 }, undefined, 5);
            g(1);
            """);

        string.Join("; ", seen).Should().Be("Block: l=4; Local: a=1 b=2 c=(1)[] v=3; Block: k=1; Local: a=1 b=2");
    }
}
