#nullable enable

using Jint.Native;
using Jint.Runtime.Debugger;

namespace Jint.Tests.Runtime.Debugger;

/// <summary>
/// The engine reuses the environment of a function that no closure of the script can hold. A host can hold it all the
/// same after a breakpoint, as a scope or in a closure it evaluated there, so an engine with the debugger on reuses none.
/// </summary>
/// <remarks>
/// The breakpoints of sloppy functions are lines and not <c>debugger</c> statements: such a statement alone keeps the
/// environment of a sloppy function from being reused.
/// </remarks>
public class EnvironmentReuseTests
{
    public static MatrixTheoryData<string, string, string, string> CallsOfAFunction => new(
        ["", "new "],
        ["", "new "],
        ["", "'use strict';"],
        ["", "if (n > 0) F(a + 'r', n - 1);", "if (n > 0) new F(a + 'r', n - 1);"]);

    [Theory]
    [MemberData(nameof(CallsOfAFunction))]
    public void WhatTheDebuggerTookKeepsTheValuesOfItsActivation(string first, string later, string directive, string recursion)
    {
        AssertFirstActivationIsKept($$"""
            function F(a, n) { {{directive}}
            var b = a;
            b;
            {{recursion}}
            }
            """, first, later);
    }

    [Theory]
    [InlineData("class F {")]
    [InlineData("class B { } class F extends B {")]
    public void WhatTheDebuggerTookInAClassConstructorKeepsTheValuesOfItsActivation(string head)
    {
        AssertFirstActivationIsKept($$"""
            {{head}} constructor(a) { {{(head.Contains("extends") ? "super();" : "")}}
            var b = a;
            b;
            this.value = b; } }
            """, "new ", "new ");
    }

    [Theory]
    [InlineData("class F {")]
    [InlineData("class B { } class F extends B {")]
    public void AClosureOfTheDebuggerReadsItsOwnActivationWhileALaterOneRuns(string head)
    {
        var engine = CreateEngine();
        engine.Debugger.Break += (_, _) =>
        {
            engine.Debugger.Evaluate("globalThis.k = () => secret");
            return StepMode.None;
        };

        var seen = engine.Evaluate($$"""
            {{head}} constructor(secret) {
                {{(head.Contains("extends") ? "super();" : "")}}
                this.s = secret;
                if (secret === 'one') debugger; else this.seen = k();
            } }
            new F('one');
            new F('two').seen;
            """);

        seen.Should().Be("one");
    }

    /// <summary>
    /// A block, a loop and a catch clause have environments of their own. The second one is that of the next iteration
    /// as well as that of the next call.
    /// </summary>
    [Theory]
    [InlineData("{ let b = a, c = a;", "}")]
    [InlineData("for (let b = a, n = 0; n < 2; n++, b += 'x') { let c = b;", "}")]
    [InlineData("for (let b = a, c = a, n = 0; n < 2; n++, b = c = 'x') {", "}")]
    [InlineData("for (var n = 0; n < 2; n++) { let b = n === 0 ? a : 'x', c = b;", "}")]
    [InlineData("var n = 0; while (n++ < 2) { let b = n === 1 ? a : 'x', c = b;", "}")]
    [InlineData("for (const b of [a, 'x']) { let c = b;", "}")]
    [InlineData("for (const { b, c } of [{ b: a, c: a }, { b: 'x', c: 'x' }]) {", "}")]
    [InlineData("for (const b in { [a]: 0, x: 0 }) { const c = b;", "}")]
    [InlineData("try { throw a; } catch (b) { let c = b;", "}")]
    [InlineData("try { throw { b: a, c: a }; } catch ({ b, c }) {", "}")]
    [InlineData("switch (1) { case 1: let b = a, c = a;", "}")]
    public void WhatTheDebuggerTookInAStatementKeepsTheValuesOfItsRound(string head, string end)
    {
        AssertFirstActivationIsKept($$"""
            function F(a) { {{head}}

            b;
            {{end}} }
            """, "", "", "b", "c");
    }

    [Fact]
    public void WhatTheDebuggerTookInAStrictEvalKeepsItsValues()
    {
        var engine = CreateEngine();
        JsValue? closure = null;
        engine.Debugger.Break += (_, _) =>
        {
            closure ??= engine.Debugger.Evaluate("(() => b)");
            return StepMode.None;
        };

        // The first run of a source is not cached yet, so the environment of the second is the first that is reused.
        engine.Execute("""
            function F(a, stop) { 'use strict'; return eval('let b = a; if (stop) { debugger; } b;'); }
            F('0', false); F('1', true); F('2', false); F('3', false);
            """);

        engine.Invoke(closure!).Should().Be("1");
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-createmappedargumentsobject: nothing ends the mapping when the call returns, so a
    /// closure that writes the parameter afterwards still changes the arguments object.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("new ")]
    public void AClosureOfTheDebuggerStillWritesThroughToTheArgumentsObject(string call)
    {
        var engine = CreateEngine();
        engine.Execute("""
            function F(a) {
            var kept = arguments;
            kept; }
            """);

        JsValue? closure = null;
        engine.Debugger.BreakPoints.Set(new BreakPoint(3, 0));
        engine.Debugger.Break += (_, _) =>
        {
            closure ??= engine.Debugger.Evaluate("(() => { a = 'written'; return kept[0] + kept.length; })");
            return StepMode.None;
        };

        engine.Execute($"{call}F('1'); {call}F('2');");

        engine.Invoke(closure!).Should().Be("written1");
    }

    private static Engine CreateEngine() => new(options =>
    {
        options.Debugger.Enabled = true;
        options.Debugger.StatementHandling = DebuggerStatementHandling.Script;
    });

    private static void AssertFirstActivationIsKept(string script, string first, string later, string left = "a", string right = "b")
    {
        var engine = CreateEngine();
        engine.Execute(script);

        JsValue? closure = null;
        DebugScope? scope = null;
        engine.Debugger.BreakPoints.Set(new BreakPoint(3, 0));
        engine.Debugger.Break += (_, info) =>
        {
            closure ??= engine.Debugger.Evaluate($"(() => {left} + {right})");
            scope ??= info.CurrentScopeChain.First(x => x.BindingNames.Contains(left));
            return StepMode.None;
        };

        engine.Execute($"{first}F('1', 1);");
        engine.Invoke(closure!).Should().Be("11");

        engine.Execute($"{later}F('2', 1);");
        engine.Invoke(closure!).Should().Be("11");
        scope!.GetBindingValue(left).Should().Be("1");
    }
}
