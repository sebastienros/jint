using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Debugger;

namespace Jint.Tests.Runtime.Debugger;

public class EvaluateTests
{
    [Fact]
    public void EvalutesInCurrentContext()
    {
        var script = @"
            function test(x)
            {
                x *= 10;
                debugger;
            }

            test(5);
            ";

        TestHelpers.TestAtBreak(script, (engine, info) =>
        {
            var evaluated = engine.Debugger.Evaluate("x");
            evaluated.Should().BeOfType<JsNumber>();
            evaluated.AsNumber().Should().Be(50);
        });
    }

    [Fact]
    public void ThrowsIfNoCurrentContext()
    {
        var engine = new Engine(options => options.DebugMode());
        var exception = Invoking(() => engine.Debugger.Evaluate("let x = 1;")).Should().ThrowExactly<DebugEvaluationException>().Which;
        exception.InnerException.Should().BeNull(); // Not a JavaScript or parser exception
    }

    [Fact]
    public void ThrowsOnRuntimeError()
    {
        var script = @"
            function test(x)
            {
                x *= 10;
                debugger;
            }

            test(5);
            ";

        TestHelpers.TestAtBreak(script, (engine, info) =>
        {
            var exception = Invoking(() => engine.Debugger.Evaluate("y")).Should().ThrowExactly<DebugEvaluationException>().Which;
            exception.InnerException.Should().BeOfType<JavaScriptException>();
        });
    }

    [Fact]
    public void ThrowsOnExecutionError()
    {
        var script = @"
            function test(x)
            {
                x *= 10;
                debugger;
            }

            test(5);
            ";

        TestHelpers.TestAtBreak(script, (engine, info) =>
        {
            var exception = Invoking(() =>
                engine.Debugger.Evaluate("this is a syntax error")).Should().ThrowExactly<DebugEvaluationException>().Which;
            exception.InnerException.Should().BeOfType<Acornima.SyntaxErrorException>();
        });
    }

    [Fact]
    public void RestoresStackAfterEvaluation()
    {
        var script = @"
            function throws()
            {
                throw new Error('Take this!');
            }

            function test(x)
            {
                x *= 10;
                debugger;
            }

            test(5);
            ";

        TestHelpers.TestAtBreak(script, (engine, info) =>
        {
            engine.CallStack.Count.Should().Be(1);
            var frameBefore = engine.CallStack.Stack[0];

            Invoking(() => engine.Debugger.Evaluate("throws()")).Should().ThrowExactly<DebugEvaluationException>();
            engine.CallStack.Count.Should().Be(1);
            var frameAfter = engine.CallStack.Stack[0];
            // Stack frames and some of their properties are structs - can't check reference equality
            // Besides, even if we could, it would be no guarantee. Neither is the following, but it'll do for now.
            frameAfter.CallingExecutionContext.LexicalEnvironment.Should().Be(frameBefore.CallingExecutionContext.LexicalEnvironment);
            frameAfter.Arguments.Should().Be(frameBefore.Arguments);
            frameAfter.Expression.Should().Be(frameBefore.Expression);
            frameAfter.Location.Should().Be(frameBefore.Location);
            frameAfter.Function.Should().Be(frameBefore.Function);
        });
    }

    private static readonly (string Code, string Expected)[] _declarations =
    [
        ("let q = 1; String(q)", "1"),
        ("const q = 1; String(q)", "1"),
        ("class q {} typeof q + q.name", "functionq"),
        ("let q; String(q)", "undefined"),
        ("let q = 1; q = 2; String(q)", "2"),
        ("let { a: q, b: [r] } = { a: 1, b: [2] }; String(q + r)", "3"),
        ("const read = () => q; let q = 'late'; read()", "late"),
        ("let q = () => {}; q.name", "q"),
        ("try { q; } catch (e) { e.name } let q = 1;", "ReferenceError"),
        ("const q = 1; try { q = 2; } catch (e) { e.name + q }", "TypeError1"),
        ("let q = 1; { let q = 2; } String(q)", "1"),
        ("let log = []; { using q = { [Symbol.dispose]() { log.push('disposed'); } }; } log.join()", "disposed"),
    ];

    private static readonly string[] _pausedScripts =
    [
        "debugger;",
        "function test(x) { debugger; } test(5);",
        "function test(x) { 'use strict'; debugger; } test(5);",
        "function test(x) { let y = 1; { const z = 2; debugger; } return () => x + y; } test(5);",
        "function test(x) { with ({}) { debugger; } } test(5);",
        "const test = (x, y = () => x) => { var x; debugger; }; test(5);",
        "class C { constructor() { debugger; } } new C();",
        "[1].forEach(function (x) { debugger; });",
    ];

    public static TheoryData<string, string, string> DeclarationsInEveryPause()
    {
        var rows = new TheoryData<string, string, string>();
        foreach (var script in _pausedScripts)
        {
            foreach (var (code, expected) in _declarations)
            {
                rows.Add(script, code, expected);
            }
        }

        return rows;
    }

    [Theory]
    [MemberData(nameof(DeclarationsInEveryPause))]
    public void TheEvaluatedCodeHasTheNamesItDeclares(string script, string code, string expected)
    {
        TestHelpers.TestAtBreak(script, (engine, info) =>
        {
            var prepared = Engine.PrepareScript(code);

            // Each evaluation has names of its own, so one can declare what the one before has declared.
            for (var round = 0; round < 3; round++)
            {
                engine.Debugger.Evaluate(code).AsString().Should().Be(expected);
                engine.Debugger.Evaluate(prepared).AsString().Should().Be(expected);
                engine.Debugger.Evaluate("typeof q").AsString().Should().Be("undefined");
            }
        });
    }

    [Fact]
    public void TheEvaluatedCodeHasTheNamesItDeclaresInAModule()
    {
        var engine = new Engine(options =>
        {
            options.Debugger.Enabled = true;
            options.Debugger.StatementHandling = DebuggerStatementHandling.Script;
        });
        var seen = new List<string>();
        engine.Debugger.Break += (_, _) =>
        {
            foreach (var (code, _) in _declarations)
            {
                seen.Add(engine.Debugger.Evaluate(code).AsString());
            }

            return StepMode.None;
        };

        engine.Modules.Add("m", "export const x = 1; debugger;");
        engine.Modules.Import("m");

        seen.Should().Equal(_declarations.Select(x => x.Expected));
    }

    /// <summary>
    /// A name that the evaluated code declares hides the variable of the script. It used to write to it, also to a constant.
    /// </summary>
    [Theory]
    [InlineData("let taken = 'mine'; taken")]
    [InlineData("const taken = 'mine'; taken")]
    [InlineData("let [taken] = ['mine']; taken")]
    [InlineData("class taken { static toString() { return 'mine'; } } String(taken)")]
    public void ADeclarationOfTheEvaluatedCodeLeavesTheVariableOfTheScriptAlone(string code)
    {
        foreach (var kind in new[] { "var", "let", "const" })
        {
            foreach (var script in new[] { $"{kind} taken = 'own'; debugger; taken", $"(function () {{ {kind} taken = 'own'; debugger; return taken; }})()" })
            {
                var engine = new Engine(options =>
                {
                    options.Debugger.Enabled = true;
                    options.Debugger.StatementHandling = DebuggerStatementHandling.Script;
                });
                var seen = "";
                engine.Debugger.Break += (_, _) =>
                {
                    seen = engine.Debugger.Evaluate(code).AsString() + "," + engine.Debugger.Evaluate("taken").AsString();
                    return StepMode.None;
                };

                engine.Evaluate(script).AsString().Should().Be("own");
                seen.Should().Be("mine,own");
            }
        }
    }

    [Fact]
    public void AFunctionOfTheEvaluatedCodeKeepsTheNamesItDeclared()
    {
        var engine = new Engine(options =>
        {
            options.Debugger.Enabled = true;
            options.Debugger.StatementHandling = DebuggerStatementHandling.Script;
        });
        engine.Debugger.Break += (_, _) =>
        {
            engine.Debugger.Evaluate("let count = 0; globalThis.next = () => ++count + local;");
            return StepMode.None;
        };

        engine.Evaluate("(function () { let local = 10; debugger; })(); next(); next() + ',' + typeof count").AsString().Should().Be("12,undefined");
    }

    /// <summary>
    /// The evaluated code runs in the execution context of the paused script, so its scopes must not stay there when an
    /// exception of the host ends it.
    /// </summary>
    [Theory]
    [InlineData("class q {} fail();")]
    [InlineData("{ let q = 1; fail(); }")]
    public void AnInterruptedEvaluationLeavesTheScriptInItsScope(string code)
    {
        var engine = new Engine(options =>
        {
            options.Debugger.Enabled = true;
            options.Debugger.StatementHandling = DebuggerStatementHandling.Script;
        });
        engine.SetValue("fail", new Action(() => throw new InvalidOperationException("host")));
        engine.Debugger.Break += (_, _) =>
        {
            Invoking(() => engine.Debugger.Evaluate(code)).Should().ThrowExactly<DebugEvaluationException>()
                .WithInnerException<InvalidOperationException>().WithMessage("host");
            return StepMode.None;
        };

        engine.Evaluate("(function () { let local = 'own'; debugger; return local + ',' + typeof q; })()").AsString().Should().Be("own,undefined");
    }
}
