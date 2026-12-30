#nullable enable

using Jint.Native;
using Jint.Runtime.Debugger;

namespace Jint.Tests.Runtime.Debugger;

/// <summary>
/// The engine reuses the environment of a constructor that no closure of the script can hold. A host can hold it all the
/// same after a breakpoint, as a scope or in a closure it evaluated there, so an engine with the debugger on reuses none.
/// </summary>
/// <remarks>
/// The breakpoints of sloppy functions are lines and not <c>debugger</c> statements: such a statement alone keeps the
/// environment of a sloppy function from being reused.
/// </remarks>
public class EnvironmentReuseTests
{
    [Test]
    public void WhatTheDebuggerTookInAConstructorKeepsTheValuesOfItsActivation(
        [Values("", "'use strict';")] string directive,
        [Values("", "if (n > 0) F(a + 'r', n - 1);", "if (n > 0) new F(a + 'r', n - 1);")] string recursion)
    {
        AssertFirstActivationIsKept($$"""
            function F(a, n) { {{directive}}
            var b = a;
            b;
            {{recursion}}
            }
            """);
    }

    [Test]
    public void WhatTheDebuggerTookInAClassConstructorKeepsTheValuesOfItsActivation(
        [Values("class F {", "class B { } class F extends B {")] string head)
    {
        AssertFirstActivationIsKept($$"""
            {{head}} constructor(a) { {{(head.Contains("extends") ? "super();" : "")}}
            var b = a;
            b;
            this.value = b; } }
            """);
    }

    [Test]
    public void AClosureOfTheDebuggerReadsItsOwnActivationWhileALaterOneRuns(
        [Values("class F {", "class B { } class F extends B {")] string head)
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

    private static Engine CreateEngine() => new(options =>
    {
        options.Debugger.Enabled = true;
        options.Debugger.StatementHandling = DebuggerStatementHandling.Script;
    });

    private static void AssertFirstActivationIsKept(string script)
    {
        var engine = CreateEngine();
        engine.Execute(script);

        JsValue? closure = null;
        DebugScope? scope = null;
        engine.Debugger.BreakPoints.Set(new BreakPoint(3, 0));
        engine.Debugger.Break += (_, info) =>
        {
            closure ??= engine.Debugger.Evaluate("(() => a + b)");
            scope ??= info.CurrentScopeChain.First(x => x.BindingNames.Contains("a"));
            return StepMode.None;
        };

        engine.Execute("new F('1', 1);");
        engine.Invoke(closure!).Should().Be("11");

        engine.Execute("new F('2', 1);");
        engine.Invoke(closure!).Should().Be("11");
        scope!.GetBindingValue("a").Should().Be("1");
        scope.GetBindingValue("b").Should().Be("1");
    }
}
