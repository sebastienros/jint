using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Debugger;

namespace Jint.Tests.Runtime.Debugger;

public class EvaluateTests
{
    [Test]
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

    [Test]
    public void ThrowsIfNoCurrentContext()
    {
        var engine = new Engine(options => options.Debugger.Enabled = true);
        var exception = Invoking(() => engine.Debugger.Evaluate("let x = 1;")).Should().ThrowExactly<DebugEvaluationException>().Which;
        exception.InnerException.Should().BeNull(); // Not a JavaScript or parser exception
    }

    [Test]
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

    [Test]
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

    [Test]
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

    private const string ShadowingScript = @"
        function outer()
        {
            const shadowed = 'outer';
            let written = 'before';
            inner();
            return written;
        }

        function inner()
        {
            const shadowed = 'inner';
            debugger;
        }

        outer();
        ";

    [Test]
    public void FramesAreIndexedFromTheTop()
    {
        TestHelpers.TestAtBreak(ShadowingScript, (engine, info) =>
        {
            var stack = info.CallStack;
            for (var i = 0; i < stack.Count; i++)
            {
                stack[i].Index.Should().Be(i);
            }

            stack[0].FunctionName.Should().Be("inner");
            stack[1].FunctionName.Should().Be("outer");
        });
    }

    [Test]
    public void EvaluatesInTheEnvironmentOfTheRequestedFrame()
    {
        TestHelpers.TestAtBreak(ShadowingScript, (engine, info) =>
        {
            engine.Debugger.Evaluate("shadowed").AsString().Should().Be("inner");
            engine.Debugger.Evaluate("shadowed", info.CallStack[0]).AsString().Should().Be("inner");
            engine.Debugger.Evaluate("shadowed", info.CallStack[1]).AsString().Should().Be("outer");
        });
    }

    [Test]
    public void WritesBindingsOfTheRequestedFrame()
    {
        var engine = new Engine(options =>
        {
            options.Debugger.Enabled = true;
            options.Debugger.StatementHandling = DebuggerStatementHandling.Script;
        });

        engine.Debugger.Break += (sender, info) =>
        {
            engine.Debugger.Evaluate("written = 'after'", info.CallStack[1]);
            return StepMode.None;
        };

        engine.Evaluate(ShadowingScript).AsString().Should().Be("after");
    }

    [Test]
    public void EvaluatesThisOfTheRequestedFrame()
    {
        var script = @"
            const host = {
                name: 'host',
                run() { helper(); }
            };

            function helper()
            {
                debugger;
            }

            host.run();
            ";

        TestHelpers.TestAtBreak(script, (engine, info) =>
        {
            // helper is called as a plain function, so its own `this` is undefined in strict mode and the
            // global object otherwise - either way it is not the object whose method is one frame down.
            engine.Debugger.Evaluate("this.name", info.CallStack[1]).AsString().Should().Be("host");
        });
    }

    [Test]
    public void EvaluatesArgumentsOfTheRequestedFrame()
    {
        var script = @"
            function outer(a, b)
            {
                inner();
            }

            function inner()
            {
                debugger;
            }

            outer(11, 22);
            ";

        TestHelpers.TestAtBreak(script, (engine, info) =>
        {
            engine.Debugger.Evaluate("arguments.length", info.CallStack[1]).AsNumber().Should().Be(2);
            engine.Debugger.Evaluate("arguments[1]", info.CallStack[1]).AsNumber().Should().Be(22);
        });
    }

    [Test]
    public void EvaluatesInTheGlobalFrame()
    {
        var script = @"
            var globalBinding = 'global';

            function outer()
            {
                const shadowed = 'outer';
                inner();
            }

            function inner()
            {
                const shadowed = 'inner';
                debugger;
            }

            outer();
            ";

        TestHelpers.TestAtBreak(script, (engine, info) =>
        {
            var globalFrame = info.CallStack[info.CallStack.Count - 1];
            globalFrame.FunctionName.Should().Be("(anonymous)");
            engine.Debugger.Evaluate("globalBinding", globalFrame).AsString().Should().Be("global");
            engine.Debugger.Evaluate("typeof shadowed", globalFrame).AsString().Should().Be("undefined");
        });
    }

    [Test]
    public void AcceptsAPreparedScriptForAFrame()
    {
        var prepared = Engine.PrepareScript("shadowed");

        TestHelpers.TestAtBreak(ShadowingScript, (engine, info) =>
        {
            engine.Debugger.Evaluate(prepared, info.CallStack[1]).AsString().Should().Be("outer");
        });
    }

    [Test]
    public void FrameEvaluationErrorLeavesThePauseIntact()
    {
        TestHelpers.TestAtBreak(ShadowingScript, (engine, info) =>
        {
            var callStackSize = engine.CallStack.Count;

            var exception = Invoking(() => engine.Debugger.Evaluate("undefinedFunction()", info.CallStack[1]))
                .Should().ThrowExactly<DebugEvaluationException>().Which;
            exception.InnerException.Should().BeOfType<JavaScriptException>();

            engine.CallStack.Count.Should().Be(callStackSize);
            engine.Debugger.Evaluate("shadowed", info.CallStack[1]).AsString().Should().Be("outer");
            engine.Debugger.Evaluate("shadowed").AsString().Should().Be("inner");
        });
    }

    [Test]
    public void RefusesAFrameFromAnEarlierPause()
    {
        var engine = new Engine(options =>
        {
            options.Debugger.Enabled = true;
            options.Debugger.StatementHandling = DebuggerStatementHandling.Script;
        });

        CallFrame staleFrame = null;
        var breaks = 0;
        engine.Debugger.Break += (sender, info) =>
        {
            breaks++;
            if (staleFrame is null)
            {
                staleFrame = info.CallStack[1];
                // The frame is usable while the pause it came from is still running.
                engine.Debugger.Evaluate("1", staleFrame).AsNumber().Should().Be(1);
            }
            else
            {
                Invoking(() => engine.Debugger.Evaluate("1", staleFrame))
                    .Should().Throw<InvalidOperationException>()
                    .WithMessage("*already left*");
            }

            return StepMode.None;
        };

        engine.Execute(@"
            function inner() { debugger; }
            function outer() { inner(); }
            outer();
            outer();
        ");

        breaks.Should().Be(2);
    }

    [Test]
    public void RefusesAFrameFromAnotherEngine()
    {
        CallFrame foreignFrame = null;
        TestHelpers.TestAtBreak(ShadowingScript, (engine, info) => foreignFrame = info.CallStack[1]);

        TestHelpers.TestAtBreak(ShadowingScript, (engine, info) =>
        {
            Invoking(() => engine.Debugger.Evaluate("1", foreignFrame))
                .Should().Throw<InvalidOperationException>()
                .WithMessage("*different engine*");
        });
    }

    [Test]
    public void RefusesANullFrame()
    {
        TestHelpers.TestAtBreak(ShadowingScript, (engine, info) =>
        {
            Invoking(() => engine.Debugger.Evaluate("1", (CallFrame) null))
                .Should().Throw<ArgumentNullException>();
        });
    }

    [Test]
    public void EvaluatesInAFrameSuspendedAtAnAwait()
    {
        var engine = new Engine(options =>
        {
            options.Debugger.Enabled = true;
            options.Debugger.StatementHandling = DebuggerStatementHandling.Script;
        });
        var gate = engine.Tasks.RegisterPromise();
        engine.SetValue("gate", gate.Promise);

        var breaks = 0;
        engine.Debugger.Break += (sender, info) =>
        {
            breaks++;
            engine.Debugger.Evaluate("captured").AsString().Should().Be("from-helper");
            engine.Debugger.Evaluate("captured", info.CallStack[1]).AsString().Should().Be("from-async");
            return StepMode.None;
        };

        engine.Execute(@"
            async function run(gate) {
                const captured = 'from-async';
                await gate;
                helper();
            }

            function helper() {
                const captured = 'from-helper';
                debugger;
            }

            run(gate);
        ");

        breaks.Should().Be(0, "execution is still suspended at the await");

        gate.Resolve(JsValue.Undefined);

        breaks.Should().Be(1);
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

    [Test]
    public void TheEvaluatedCodeHasTheNamesItDeclares(
        [ValueSource(nameof(_pausedScripts))] string script,
        [ValueSource(nameof(_declarations))] (string Code, string Expected) declaration)
    {
        TestHelpers.TestAtBreak(script, (engine, info) =>
        {
            var prepared = Engine.PrepareScript(declaration.Code);

            // Each evaluation has names of its own, so one can declare what the one before has declared.
            for (var round = 0; round < 3; round++)
            {
                engine.Debugger.Evaluate(declaration.Code).AsString().Should().Be(declaration.Expected);
                engine.Debugger.Evaluate(prepared).AsString().Should().Be(declaration.Expected);
                engine.Debugger.Evaluate(prepared, info.CallStack[info.CallStack.Count - 1]).AsString().Should().Be(declaration.Expected);
                engine.Debugger.Evaluate("typeof q").AsString().Should().Be("undefined");
            }
        });
    }

    [Test]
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
    [TestCase("let taken = 'mine'; taken")]
    [TestCase("const taken = 'mine'; taken")]
    [TestCase("let [taken] = ['mine']; taken")]
    [TestCase("class taken { static toString() { return 'mine'; } } String(taken)")]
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

    [Test]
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

    /// <summary>What <c>x</c> is: "function", another value as a string, or the name of the error.</summary>
    private const string ReadX = "(() => { try { return typeof x === 'function' ? 'function' : String(x); } catch (e) { return e.name; } })()";

    private const string DescribeGlobalX = """
        (() => {
            const property = Object.getOwnPropertyDescriptor(globalThis, 'x');
            return property === undefined ? 'none' : property.configurable ? 'configurable' : 'fixed';
        })()
        """;

    /// <summary>
    /// Pauses at the first <c>debugger</c> statement of <paramref name="script"/>, or of the module when it exports
    /// something, and evaluates each of <paramref name="codes"/> there. Returns their results, with the name of the error
    /// for one that fails, and then what the global <c>x</c> is after the script.
    /// </summary>
    private static string EvaluateInPause(string script, string[] codes, int frame = 0, Action<Options> configure = null)
    {
        var engine = new Engine(options =>
        {
            options.Debugger.Enabled = true;
            options.Debugger.StatementHandling = DebuggerStatementHandling.Script;
            configure?.Invoke(options);
        });
        var seen = new List<string>();
        var paused = false;
        engine.Debugger.Break += (_, info) =>
        {
            if (!paused)
            {
                paused = true;
                foreach (var code in codes)
                {
                    try
                    {
                        seen.Add(engine.Debugger.Evaluate(code, info.CallStack[frame]).ToString());
                    }
                    catch (DebugEvaluationException e)
                    {
                        seen.Add(e.InnerException is JavaScriptException error ? error.Error.Get("name").ToString() : e.InnerException?.GetType().Name);
                    }
                }
            }

            return StepMode.None;
        };

        engine.SetValue("report", new Action<string>(seen.Add));
        if (script.Contains("export "))
        {
            engine.Modules.Add("other", "export let imported = 1;");
            engine.Modules.Add("m", script);
            engine.Modules.Import("m");
        }
        else
        {
            engine.Execute(script);
        }

        paused.Should().BeTrue();
        return string.Join(",", seen);
    }

    private static readonly string[] _scriptsWithX =
    [
        "(function () { let x = 1; debugger; report(READ); })();",
        "(function () { 'use strict'; let x = 1; debugger; report(READ); })();",
        "(function () { let x = 1; { debugger; } report(READ); })();",
        "(function () { { let x = 1; debugger; report(READ); } })();",
        "(function () { for (let x = 1; ;) { debugger; report(READ); break; } })();",
        "(function () { var x = 1; debugger; report(READ); })();",
        "(function (x) { debugger; report(READ); })(1);",
        "(function (a = 1) { var x = 1; debugger; report(READ); })();",
        "(function (x, a = () => x) { debugger; report(READ); })(1);",
        "(function () { try { throw 1; } catch (x) { debugger; report(READ); } })();",
        "(function () { with ({ x: 1 }) { debugger; report(READ); } })();",
        "(function () { var x = 1; (function () { debugger; })(); report(READ); })();",
        "(function () { let x = 1; const inner = () => { x; debugger; }; inner(); report(READ); })();",
        "(function (x) { [0].forEach(() => { debugger; }); report(READ); })(1);",
        "const g = (function* () { let x = 1; yield; debugger; yield; report(READ); })(); [...g];",
        "let x = 1; debugger; report(READ);",
        "let x = 1; (function () { 'use strict'; debugger; })(); report(READ);",
        "{ let x = 1; debugger; report(READ); }",
        "export let x = 1; debugger; report(READ);",
        "let x = 1; export function f() { debugger; } f(); report(READ);",
        "class C { static { let x = 1; debugger; report(READ); } }",
    ];

    /// <summary>
    /// A var or a function of the evaluated code uses the variable that is in scope where the script is paused, and leaves
    /// no property of the global object beside it.
    /// </summary>
    [Test]
    public void AVarOrAFunctionUsesTheVariableThatIsInScope(
        [ValueSource(nameof(_scriptsWithX))] string script,
        [Values("var x = 7;", "var x;", "function x() {}", "{ function x() {} }", "var { x } = { x: 7 };", "for (var x of [7]) { }")] string code)
    {
        var value = "7";
        if (code.Contains("function"))
        {
            value = "function";
        }
        else if (code == "var x;")
        {
            value = "1";
        }

        EvaluateInPause(script.Replace("READ", ReadX), [code + " 'done'", ReadX, DescribeGlobalX])
            .Should().Be($"done,{value},none,{value}");
    }

    /// <summary>
    /// A variable of the global object stays what it was, one that <c>delete</c> removes or not.
    /// </summary>
    [TestCase("var x = 1;", "fixed")]
    [TestCase("globalThis.x = 1;", "configurable")]
    public void AVarOrAFunctionUsesTheVariableOfTheGlobalObject(string declaration, string kind)
    {
        foreach (var pause in new[] { "debugger;", "(function () { debugger; })();", "(function () { 'use strict'; debugger; })();" })
        {
            foreach (var (code, value) in new[] { ("var x = 7;", "7"), ("var x;", "1"), ("function x() {}", "function"), ("{ function x() {} }", "function") })
            {
                EvaluateInPause($"{declaration} {pause} report({ReadX});", [code + " 'done'", ReadX, DescribeGlobalX])
                    .Should().Be($"done,{value},{kind},{value}", $"{declaration} {pause} {code}");
            }
        }
    }

    [Test]
    public void AVarOrAFunctionDoesNotWriteToAConstant(
        [Values(
            "(function () { const x = 1; debugger; report(READ); })();",
            "(function () { const x = 1; const inner = () => { debugger; }; inner(); report(READ); })();",
            "(function () { { const x = 1; debugger; report(READ); } })();",
            "const x = 1; debugger; report(READ);",
            "const x = 1; (function () { debugger; })(); report(READ);",
            "export const x = 1; debugger; report(READ);",
            "import { imported as x } from 'other'; export const y = 1; debugger; report(READ);")]
        string script,
        [Values("var x = 7;", "function x() {}", "{ function x() {} }")] string code)
    {
        EvaluateInPause(script.Replace("READ", ReadX), ["var x; 'done'", code, ReadX, DescribeGlobalX])
            .Should().Be("done,TypeError,1,none,1");
    }

    [Test]
    public void AVarOrAFunctionDoesNotWriteToALetThatTheScriptHasNotReached([Values("var x = 7;", "function x() {}", "{ function x() {} }")] string code)
    {
        EvaluateInPause($"(function () {{ debugger; let x = 1; report({ReadX}); }})();", ["var x; 'done'", code, ReadX, DescribeGlobalX])
            .Should().Be("done,ReferenceError,ReferenceError,none,1");
    }

    private static readonly string[] _scriptsWithoutX =
    [
        "debugger; report(READ); report(DELETE);",
        "(function () { debugger; report(READ); })(); report(DELETE);",
        "(function () { 'use strict'; debugger; report(READ); })(); report(DELETE);",
        "(function (a = 1) { var b; debugger; report(READ); })(); report(DELETE);",
        "(function () { with ({}) { debugger; report(READ); } })(); report(DELETE);",
        "(function () { let captured = 1; (function () { captured; debugger; report(READ); })(); })(); report(DELETE);",
        "(function () { { let x = 1; } debugger; report(READ); })(); report(DELETE);",
        "const g = (function* () { yield; debugger; report(READ); })(); [...g]; report(DELETE);",
        "class C { static { debugger; report(READ); } } report(DELETE);",
        "class C { #p = 1; m() { debugger; report(READ); } } new C().m(); report(DELETE);",
        "export let y = 1; debugger; report(READ); report(DELETE);",
        "export function f() { debugger; report(READ); } f(); report(DELETE);",
    ];

    /// <summary>
    /// A name that is not in scope becomes a property of the global object, also where strict code is paused. An assignment
    /// alone creates none there.
    /// </summary>
    [Test]
    public void ANewVarOrFunctionIsAPropertyOfTheGlobalObject(
        [ValueSource(nameof(_scriptsWithoutX))] string script,
        [Values("var x = 7;", "var x;", "function x() {}", "{ function x() {} }", "if (true) function x() {}", "if (false) { } else function x() {}", "try { } finally { var x = 7; }")] string code)
    {
        var value = "undefined";
        if (code.Contains("function"))
        {
            value = "function";
        }
        else if (code.Contains("7"))
        {
            value = "7";
        }

        script = script.Replace("READ", ReadX).Replace("DELETE", "`${Reflect.deleteProperty(globalThis, 'x')} ${typeof x}`");
        EvaluateInPause(script, [ReadX, code + " 'done'", ReadX, DescribeGlobalX])
            .Should().Be($"ReferenceError,done,{value},configurable,{value},true undefined");
    }

    [TestCase("(function () { 'use strict'; debugger; })();", "ReferenceError,ReferenceError,none")]
    [TestCase("(function () { debugger; })();", "7,7,configurable")]
    public void AnAssignmentToANewNameFollowsThePausedCode(string script, string expected)
    {
        EvaluateInPause(script, ["x = 7", ReadX, DescribeGlobalX]).Should().Be(expected);
    }

    /// <summary>
    /// The host can make all its code strict, which says nothing about what the evaluated code declares.
    /// </summary>
    [Test]
    public void ANewVarStaysInAnEngineThatIsStrict()
    {
        EvaluateInPause($"(function () {{ debugger; }})(); report({ReadX});", ["var x = 7;", ReadX, DescribeGlobalX], configure: options => options.Strict = true)
            .Should().Be("undefined,7,configurable,7");
    }

    /// <summary>
    /// Code that begins with the directive keeps its names to itself, as in a direct eval.
    /// </summary>
    [Test]
    public void ANameOfStrictEvaluatedCodeExistsForTheEvaluationOnly(
        [Values(
            "debugger; report(READ);",
            "(function () { debugger; report(READ); })();",
            "(function () { let x = 1; debugger; report(READ); })();",
            "(function () { 'use strict'; var x = 1; debugger; report(READ); })();",
            "const x = 1; debugger; report(READ);",
            "export let x = 1; debugger; report(READ);")]
        string script,
        [Values("var x = 7;", "function x() {}")] string code)
    {
        var before = script.Contains("x = 1") ? "1" : "ReferenceError";
        EvaluateInPause(script.Replace("READ", ReadX), [$"'use strict'; {code} {ReadX}", ReadX, DescribeGlobalX])
            .Should().Be($"{(code.Contains("function") ? "function" : "7")},{before},none,{before}");
    }

    [TestCase("const seen = x(); function x() { return 'first'; } seen", "first")]
    [TestCase("const seen = x(); function x() { return 'first'; } function x() { return 'last'; } seen", "last")]
    [TestCase("const seen = typeof x; var x = 7; function x() { } seen + x", "function7")]
    [TestCase("const seen = String(x); var x = 7; seen", "undefined")]
    [TestCase("const seen = typeof x; { function x() { } } seen + typeof x", "undefinedfunction")]
    [TestCase("{ function x() { return 'first'; } x = 5; function x() { return 'last'; } } String(x)", "5")]
    [TestCase("let own = 'own'; function x() { return own; } x()", "own")]
    [TestCase("let own = 'own'; { function x() { return own; } } x()", "own")]
    [TestCase("let x = 'outer'; { function x() { } } x", "outer")]
    [TestCase("function x() { return local; } x()", "local")]
    public void TheEvaluatedCodeCanUseItsFunctionsAndVariables(string code, string expected)
    {
        EvaluateInPause("(function () { let local = 'local'; debugger; })();", [code]).Should().Be(expected);
        EvaluateInPause("(function () { 'use strict'; let local = 'local'; debugger; })();", [code]).Should().Be(expected);
    }

    /// <summary>
    /// The scope of the variables of a function with parameter expressions is not the one of its parameters.
    /// </summary>
    [Test]
    public void AVarUsesTheVariableOfTheFrame()
    {
        const string Script = "function stop() { let x = 'inner'; debugger; } (function (a = 1) { var x = 0; stop(); report(READ); })();";

        EvaluateInPause(Script.Replace("READ", ReadX), ["var x = 7;", ReadX, DescribeGlobalX], frame: 1).Should().Be("undefined,7,none,7");
        EvaluateInPause(Script.Replace("READ", ReadX), ["function x() {}", ReadX, DescribeGlobalX], frame: 1).Should().Be("undefined,function,none,function");
        EvaluateInPause(Script.Replace("READ", ReadX), ["{ function x() {} }", ReadX, DescribeGlobalX], frame: 1).Should().Be("undefined,function,none,function");
        EvaluateInPause(Script.Replace("READ", ReadX), ["var x = 7;", ReadX, DescribeGlobalX]).Should().Be("undefined,7,none,0");
    }

    /// <summary>
    /// The paused function has decided about its own block function of that name, and not about the evaluated one.
    /// </summary>
    [TestCase("(function () { debugger; { function x() { return 'script'; } } report(x()); })();", "undefined,evaluated,none,script")]
    [TestCase("(function () { { function x() { return 'script'; } } debugger; report(x()); })();", "undefined,evaluated,none,evaluated")]
    [TestCase("(function () { 'use strict'; { function x() { return 'script'; } } debugger; report(x()); })();", "undefined,evaluated,configurable,evaluated")]
    public void ABlockFunctionIsNotTheOneOfThePausedFunction(string script, string expected)
    {
        EvaluateInPause(script, ["{ function x() { return 'evaluated'; } }", "x()", DescribeGlobalX]).Should().Be(expected);
    }

    [TestCase("var x = 7; throw new RangeError();", "RangeError,7,configurable")]
    [TestCase("throw new RangeError(); var x = 7;", "RangeError,undefined,configurable")]
    public void AnEvaluationThatFailsKeepsWhatItHasWritten(string code, string expected)
    {
        EvaluateInPause("(function () { debugger; })();", [code, ReadX, DescribeGlobalX]).Should().Be(expected);
    }

    /// <summary>
    /// The global object decides about its properties, as for a declaration at the top level of a script.
    /// </summary>
    [TestCase("Object.preventExtensions(globalThis);", "var x = 7;", "TypeError,ReferenceError,none")]
    [TestCase("Object.preventExtensions(globalThis);", "function x() {}", "TypeError,ReferenceError,none")]
    [TestCase("Object.preventExtensions(globalThis);", "{ function x() {} }", "TypeError,ReferenceError,none")]
    [TestCase("Object.defineProperty(globalThis, 'x', { value: 1, configurable: true });", "var x = 7;", "undefined,1,configurable")]
    [TestCase("Object.defineProperty(globalThis, 'x', { value: 1, configurable: true });", "function x() {}", "undefined,function,configurable")]
    [TestCase("Object.defineProperty(globalThis, 'x', { value: 1, configurable: true });", "{ function x() {} }", "undefined,1,configurable")]
    [TestCase("Object.defineProperty(globalThis, 'x', { value: 1 });", "function x() {}", "TypeError,1,fixed")]
    [TestCase("Object.prototype.x = 1;", "var x;", "undefined,undefined,configurable")]
    [TestCase("Object.prototype.x = 1;", "var x = 7;", "undefined,7,configurable")]
    [TestCase("Object.prototype.x = 1;", "function x() {}", "undefined,function,configurable")]
    public void TheGlobalObjectDecidesAboutItsProperties(string before, string code, string expected)
    {
        EvaluateInPause($"{before} (function () {{ debugger; }})();", [code, ReadX, DescribeGlobalX]).Should().Be(expected);
    }

    /// <summary>
    /// The decision about block functions names the syntax tree, so a host that evaluates the prepared script that is
    /// running could meet the one of the script: its function was copied to the global object, and that of another
    /// script with the same text was not.
    /// </summary>
    [Test]
    public void ThePreparedScriptThatIsRunningIsEvaluatedLikeAnyOther([Values] bool same, [Values] bool strict)
    {
        const string Code = """
            var seen = (function () { debugger; return typeof f; })();
            { function f() { } }
            seen + ',' + typeof f
            """;
        var source = strict ? "'use strict'; " + Code : Code;
        var running = Engine.PrepareScript(source);
        var evaluated = same ? running : Engine.PrepareScript(source);
        var engine = new Engine(options =>
        {
            options.Debugger.Enabled = true;
            options.Debugger.StatementHandling = DebuggerStatementHandling.Script;
        });
        var pauses = 0;
        engine.Debugger.Break += (_, _) =>
        {
            if (pauses++ == 0)
            {
                engine.Debugger.Evaluate(evaluated);
            }

            return StepMode.None;
        };

        engine.Evaluate(running).AsString().Should().Be(strict ? "undefined,undefined" : "function,function");
    }

    /// <summary>
    /// Runs <paramref name="script"/> and, before each step at which <paramref name="here"/> holds, evaluates
    /// <paramref name="code"/>. Returns the results and what the script reports.
    /// </summary>
    private static string EvaluateAtSteps(string script, Func<Node, bool> here, string code)
    {
        var engine = new Engine(options =>
        {
            options.Debugger.Enabled = true;
            options.Debugger.InitialStepMode = StepMode.Into;
        });
        var seen = new List<string>();
        engine.Debugger.Step += (_, info) =>
        {
            if (here(info.CurrentNode))
            {
                seen.Add(engine.Debugger.Evaluate(code).ToString());
            }

            return StepMode.Into;
        };

        engine.SetValue("report", new Action<string>(seen.Add));
        engine.Execute(script);
        return string.Join(",", seen);
    }

    /// <summary>
    /// The names that the body of a loop declares are in scope in the body only, not in the test and the update.
    /// </summary>
    [TestCase("let y = 'outer';", "outer,outer,outer,outer,outer")]
    [TestCase("", "ReferenceError,ReferenceError,ReferenceError,ReferenceError,ReferenceError")]
    public void TheHeaderOfALoopDoesNotSeeTheNamesOfItsBody(string before, string expected)
    {
        EvaluateAtSteps(
            $"(function () {{ {before} for (let i = 0; i < 2; i++) {{ let y = 'inner'; y; }} }})();",
            static node => node is BinaryExpression or UpdateExpression,
            "(() => { try { return y; } catch (e) { return e.name; } })()").Should().Be(expected);
    }

    private static readonly string[] _functionsThatReadX =
    [
        "globalThis.K = () => x; 0",
        "function K() { return x; }",
        "var K = eval('() => x'); 0",
        "globalThis.K = { get x() { return x; } }.__lookupGetter__('x'); 0",
        "globalThis.K = class { static read() { return x; } }.read; 0",
        "globalThis.g1 = (function* () { while (true) yield x; })(); g1.next(); globalThis.K = () => g1.next().value; 0",
    ];

    /// <summary>
    /// Scripts that pause where <c>x</c> is 1, or what stands behind the arrow, and then use the scope of <c>x</c> again.
    /// </summary>
    private static readonly string[] _scriptsThatRepeatAScope =
    [
        "function g(p) { { let x = p; debugger; x; } } g(1); g(2);",
        "function g(p) { { let x = p; { let y = p; debugger; y; } x; } } g(1); g(2);",
        "for (let i = 1; i < 4; i++) { let x = i; debugger; }",
        "function g(p) { try { throw p; } catch (x) { debugger; } } g(1); g(2);",
        "for (const x of [1, 2, 3]) { debugger; }",
        "function g(p) { for (const x of [p]) { debugger; } } g(1); g(2);",
        "for (const x in { 1: 0, 2: 0 }) { debugger; }",
        "for (let x = 1; x < 4; x++) { debugger; }",
        "function g(p) { for (let x = p; x < p + 3; x++) { debugger; } } g(1); g(5);",
        "for (let x = 1; x < 4; x++) { let y = x; debugger; y; }",
        "for (let x = 0; x < 30; x++) { if (x === 0) { debugger; } x += 1; }",
        "for (let x = '1'; x.length < 4; x += '1') { debugger; }",
        "function g(x) { debugger; } g(1); g(2);",
        "function g(p) { var x = p; debugger; } g(1); g(2);",
        "function g(p) { let x = p; debugger; } g(1); g(2);",
        "function g(x) { debugger; if (x < 3) { g(x + 1); } } g(1); g(5);",
        "const g = new Function('x', 'debugger;'); g(1); g(2);",
        "function g(x) { 'use strict'; debugger; } g(1); g(2);",
        "function g(p) { 'use strict'; var x = p; debugger; } g(1); g(2);",
        "function g(x) { 'use strict'; debugger; if (x < 3) { g(x + 1); } } g(1); g(5);",
        "const g = new Function('x', '\\'use strict\\'; debugger;'); g(1); g(2);",
        "function* g(p) { for (const x of [p]) { debugger; } } [...g(1)]; [...g(2)];",
        "function* g(p) { for (let x = p; x < p + 3; x++) { debugger; } yield; } [...g(1)]; [...g(5)];",
        "function* g(p) { yield; try { throw p; } catch (x) { debugger; } } [...g(1)]; [...g(2)];",
        "function* g(p) { { let x = p; debugger; x; } yield; } [...g(1)]; [...g(2)];",
        "function* g(p) { { let x = p; yield; debugger; x; } } [...g(1)]; [...g(2)];",
        "function g(p) { 'use strict'; eval('let x = p; for (const i of [0]) { if (x === 1) { debugger; } }'); } g(-2); g(-1); g(0); g(1); g(2); g(3);",
    ];

    /// <summary>
    /// A function that the evaluated code creates keeps the variables it sees, as a function of the script does, and the
    /// script goes on with scopes of its own.
    /// </summary>
    [Test]
    public void AFunctionOfTheEvaluatedCodeKeepsItsScope(
        [ValueSource(nameof(_scriptsThatRepeatAScope))] string script,
        [ValueSource(nameof(_functionsThatReadX))] string code)
    {
        EvaluateInPause(script + " report(String(K()));", [code]).Should().EndWith(",1");
    }

    [Test]
    public void AFunctionOfTheEvaluatedCodeWritesToItsScope([ValueSource(nameof(_scriptsThatRepeatAScope))] string script)
    {
        script = script.Replace("const x", "let x");
        const string Code = "globalThis.K = () => x; globalThis.set = value => { x = value; }; 0";

        // a second run of the script after the write
        EvaluateInPause("function run() { " + script + " } run(); set(7); report(String(K())); run(); report(String(K()));", [Code])
            .Should().Be("0,7,7");
    }

    /// <summary>The script and the function share the variable while the script is in the scope.</summary>
    [TestCase("function g(p) { { let x = p; debugger; x += 10; } } g(1); g(2);", "0,11")]
    [TestCase("for (let x = 1; x < 30; x++) { debugger; x += 10; }", "0,11")]
    [TestCase("for (let x = 1; x < 3; x++) { debugger; set(2); report(String(x)); }", "0,2,2")]
    [TestCase("function g(x) { debugger; x += 10; } g(1); g(2);", "0,11")]
    public void TheScriptAndTheFunctionShareTheVariable(string script, string expected)
    {
        EvaluateInPause(script + " report(String(K()));", ["globalThis.K = () => x; globalThis.set = value => { x = value; }; 0"]).Should().Be(expected);
    }

    [Test]
    public void AFunctionOfTheEvaluatedCodeKeepsThis()
    {
        foreach (var directive in new[] { "", "'use strict';" })
        {
            EvaluateInPause($"function g() {{ {directive} debugger; }} g.call({{ v: 1 }}); g.call({{ v: 2 }}); report(String(K()));", ["globalThis.K = () => this.v; 0"])
                .Should().Be("0,1", directive);
        }
    }

    [TestCase("function stop() { debugger; } function g(p) { { let x = p; stop(); x; } } g(1); g(2);")]
    [TestCase("function stop() { debugger; } function g(x) { stop(); } g(1); g(2);")]
    [TestCase("function stop() { debugger; return 4; } for (let x = 1, end = stop(); x < end; x++) { }")]
    public void AFunctionOfTheEvaluatedCodeKeepsTheScopeOfTheFrame(string script)
    {
        EvaluateInPause(script + " report(String(K()));", ["globalThis.K = () => x; 0"], frame: 1).Should().Be("0,1");
    }

    [TestCase("function g(p) { { let x = p; x; } } g(1); g(2);", "0,0,1")]
    [TestCase("for (let x = 1; x < 3; x++) { x; }", "0,0,1")]
    [TestCase("function g(x) { x; } g(1); g(2);", "0,0,1")]
    [TestCase("for (const x of [1, 2]) { x; }", "0,0,1")]
    public void AFunctionCreatedAtAStepKeepsItsScope(string script, string expected)
    {
        EvaluateAtSteps(
            script + " report(String(K()));",
            static node => node is ExpressionStatement { Expression: Identifier { Name: "x" } },
            "globalThis.K ??= () => x; 0").Should().Be(expected);
    }

    /// <summary>
    /// With the debugger on no scope serves a second time, whether the evaluated code creates a function or not.
    /// </summary>
    [TestCase("x + 1")]
    [TestCase("() => x")]
    public void NoScopeIsUsedAgainAfterAPause(string code)
    {
        var engine = new Engine(options =>
        {
            options.Debugger.Enabled = true;
            options.Debugger.StatementHandling = DebuggerStatementHandling.Script;
        });
        var pauses = 0;
        var scopes = new List<object>();
        engine.Debugger.Break += (_, info) =>
        {
            engine.Debugger.Evaluate(code);
            pauses++;
            foreach (var scope in new object[] { info.CurrentCallFrame.LexicalEnvironment, info.CurrentCallFrame.LexicalEnvironment._outerEnv })
            {
                if (!scopes.Exists(known => ReferenceEquals(known, scope)))
                {
                    scopes.Add(scope);
                }
            }

            return StepMode.None;
        };

        engine.Execute("function g(p) { 'use strict'; for (const x of [p, p]) { debugger; } } g(1); g(2);");

        // two scopes of the loop and one that holds them for each call
        pauses.Should().Be(4);
        scopes.Count.Should().Be(6);
    }

    /// <summary>
    /// The outermost frame follows the code of its script, not the code of the paused function.
    /// </summary>
    [TestCase("'use strict'; (function () { debugger; })();", false, "ReferenceError,ReferenceError,none")]
    [TestCase("(function () { 'use strict'; debugger; })();", false, "7,7,configurable")]
    [TestCase("(function () { debugger; })();", true, "ReferenceError,ReferenceError,none")]
    public void AnAssignmentToANewNameFollowsTheScriptOfTheOutermostFrame(string script, bool strictEngine, string expected)
    {
        EvaluateInPause(script, ["x = 7", ReadX, DescribeGlobalX], frame: 1, options => options.Strict = strictEngine).Should().Be(expected);
    }

    [TestCase("(function () { debugger; })();", "7,true,none")]
    [TestCase("(function () { 'use strict'; debugger; })();", "7,SyntaxError,configurable")]
    public void DeleteRemovesANewVarInSloppyCode(string script, string expected)
    {
        EvaluateInPause(script, ["var x = 7; x", "delete x", DescribeGlobalX]).Should().Be(expected);
        EvaluateInPause(script, ["var x = 7; x", "Reflect.deleteProperty(globalThis, 'x')", DescribeGlobalX]).Should().Be("7,true,none");
    }

    /// <summary>
    /// The name of a function expression is a constant that sloppy code writes to in vain. A pattern writes as an
    /// assignment does.
    /// </summary>
    [TestCase("c = 17;")]
    [TestCase("({ c } = { c: 17 });")]
    [TestCase("({ c = 17 } = {});")]
    [TestCase("[c] = [17];")]
    [TestCase("for (c of [17]) { }")]
    [TestCase("var c = 17;")]
    [TestCase("var { c } = { c: 17 };")]
    [TestCase("var { c = 17 } = {};")]
    [TestCase("var { a: c = 17 } = {};")]
    [TestCase("var { ...c } = {};")]
    [TestCase("var [c] = [17];")]
    [TestCase("var [c = 17] = [];")]
    [TestCase("var [[c]] = [[17]];")]
    [TestCase("for (var c of [17]) { }")]
    [TestCase("for (var { c = 17 } of [{}]) { }")]
    public void AWriteToTheNameOfTheFunctionExpressionFails(string code)
    {
        EvaluateInPause("(function c() { 'use strict'; debugger; })();", [code + " 'done'", "typeof c"]).Should().Be("TypeError,function");
        EvaluateInPause("(function c() { debugger; })();", [code + " 'done'", "typeof c"]).Should().Be("done,function");
    }

    [Test]
    public void AFunctionWithTheNameOfTheFunctionExpressionIsIgnored()
    {
        EvaluateInPause("(function x() { debugger; report(x.length); })();", ["function x(a) {} x.length", DescribeGlobalX]).Should().Be("0,none,0");
    }
}
