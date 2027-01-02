using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime.Debugger;

namespace Jint.Tests.Runtime.Debugger;

public class ScopeTests
{
    private static JsValue AssertOnlyScopeContains(DebugScopes scopes, string name, DebugScopeType scopeType)
    {
        var containingScope = scopes.Should().ContainSingle(s => s.ScopeType == scopeType && s.BindingNames.Contains(name)).Which;
        scopes.Should().NotContain(s => s != containingScope && s.BindingNames.Contains(name));

        return containingScope.GetBindingValue(name);
    }

    private static void AssertScope(DebugScope actual, DebugScopeType expectedType, params string[] expectedBindingNames)
    {
        actual.ScopeType.Should().Be(expectedType);
        // Global scope will have a number of intrinsic bindings that are outside the scope [no pun] of these tests
        if (actual.ScopeType != DebugScopeType.Global)
        {
            actual.BindingNames.Should().HaveCount(expectedBindingNames.Length);
        }
        foreach (string expectedName in expectedBindingNames)
        {
            actual.BindingNames.Should().Contain(expectedName);
        }
    }

    [Test]
    public void AllowsInspectionOfUninitializedGlobalBindings()
    {
        string script = @"
                debugger;
                const globalConstant = 'test';
                let globalLet = 'test';
            ";

        TestHelpers.TestAtBreak(script, info =>
        {
            // Uninitialized global block scoped ("script scoped") bindings return null (and, just as importantly, don't throw):
            info.CurrentScopeChain[0].GetBindingValue("globalConstant").Should().BeNull();
            info.CurrentScopeChain[0].GetBindingValue("globalLet").Should().BeNull();
        });
    }

    [Test]
    public void AllowsInspectionOfUninitializedBlockBindings()
    {
        string script = @"
                function test()
                {
                    debugger;
                    const globalConstant = 'test';
                    let globalLet = 'test';
                }
                test();
            ";

        TestHelpers.TestAtBreak(script, info =>
        {
            // Uninitialized block scoped bindings return null (and, just as importantly, don't throw):
            info.CurrentScopeChain[0].GetBindingValue("globalConstant").Should().BeNull();
            info.CurrentScopeChain[0].GetBindingValue("globalLet").Should().BeNull();
        });
    }

    [Test]
    public void ScriptScopeIncludesGlobalConst()
    {
        string script = @"
                const globalConstant = 'test';
                debugger;
            ";

        TestHelpers.TestAtBreak(script, info =>
        {
            var value = AssertOnlyScopeContains(info.CurrentScopeChain, "globalConstant", DebugScopeType.Script);
            value.AsString().Should().Be("test");
        });
    }

    [Test]
    public void ScriptScopeIncludesGlobalLet()
    {
        string script = @"
                let globalLet = 'test';
                debugger;";

        TestHelpers.TestAtBreak(script, info =>
        {
            var value = AssertOnlyScopeContains(info.CurrentScopeChain, "globalLet", DebugScopeType.Script);
            value.AsString().Should().Be("test");
        });
    }

    [Test]
    public void GlobalScopeIncludesGlobalVar()
    {
        string script = @"
                var globalVar = 'test';
                debugger;";

        TestHelpers.TestAtBreak(script, info =>
        {
            var value = AssertOnlyScopeContains(info.CurrentScopeChain, "globalVar", DebugScopeType.Global);
            value.AsString().Should().Be("test");
        });
    }

    [Test]
    public void TopLevelBlockScopeIsIdentified()
    {
        string script = @"
                function test()
                {
                    const localConst = 'test';
                    debugger;
                }
                test();";

        TestHelpers.TestAtBreak(script, info =>
        {
            info.CurrentScopeChain.Should().HaveCount(3);
            info.CurrentScopeChain[0].ScopeType.Should().Be(DebugScopeType.Block);
            info.CurrentScopeChain[0].IsTopLevel.Should().BeTrue();
        });
    }

    [Test]
    public void NonTopLevelBlockScopeIsIdentified()
    {
        string script = @"
                function test()
                {
                    {
                        const localConst = 'test';
                        debugger;
                    }
                }
                test();";

        TestHelpers.TestAtBreak(script, info =>
        {
            // We only have 3 scopes, because the function top level block scope is empty.
            info.CurrentScopeChain.Should().HaveCount(3);
            info.CurrentScopeChain[0].ScopeType.Should().Be(DebugScopeType.Block);
            info.CurrentScopeChain[0].IsTopLevel.Should().BeFalse();
        });
    }

    [Test]
    public void BlockScopeIncludesLocalConst()
    {
        string script = @"
                function test()
                {
                    {
                        const localConst = 'test';
                        debugger;
                    }
                }
                test();";

        TestHelpers.TestAtBreak(script, info =>
        {
            var value = AssertOnlyScopeContains(info.CurrentScopeChain, "localConst", DebugScopeType.Block);
            value.AsString().Should().Be("test");
        });
    }
    [Test]
    public void BlockScopeIncludesLocalLet()
    {
        string script = @"
                function test()
                {
                    {
                        let localLet = 'test';
                        debugger;
                    }
                }
                test();";

        TestHelpers.TestAtBreak(script, info =>
        {
            var value = AssertOnlyScopeContains(info.CurrentScopeChain, "localLet", DebugScopeType.Block);
            value.AsString().Should().Be("test");
        });
    }

    [Test]
    public void LocalScopeIncludesLocalVar()
    {
        string script = @"
                function test()
                {
                    var localVar = 'test';
                    debugger;
                }
                test();";

        TestHelpers.TestAtBreak(script, info =>
        {
            AssertOnlyScopeContains(info.CurrentScopeChain, "localVar", DebugScopeType.Local);
        });
    }

    [Test]
    public void LocalScopeIncludesBlockVar()
    {
        string script = @"
                function test()
                {
                    debugger;
                    {
                        var localVar = 'test';
                    }
                }
                test();";

        TestHelpers.TestAtBreak(script, info =>
        {
            AssertOnlyScopeContains(info.CurrentScopeChain, "localVar", DebugScopeType.Local);
        });
    }

    [Test]
    public void BlockScopedConstIsVisibleInsideBlock()
    {
        string script = @"
            'dummy statement';
            {
                const blockConst = 'block';
                debugger; // const isn't initialized until declaration
            }";

        TestHelpers.TestAtBreak(script, info =>
        {
            AssertOnlyScopeContains(info.CurrentScopeChain, "blockConst", DebugScopeType.Block);
        });
    }

    [Test]
    public void BlockScopedLetIsVisibleInsideBlock()
    {
        string script = @"
            'dummy statement';
            {
                let blockLet = 'block';
                debugger; // let isn't initialized until declaration
            }";

        TestHelpers.TestAtBreak(script, info =>
        {
            AssertOnlyScopeContains(info.CurrentScopeChain, "blockLet", DebugScopeType.Block);
        });
    }

    [Test]
    public void HasCorrectScopeChainForFunction()
    {
        string script = @"
            function add(a, b)
            {
                debugger;
                return a + b;
            }
            const x = 1;
            const y = 2;
            const z = add(x, y);";

        TestHelpers.TestAtBreak(script, info =>
        {
            info.CurrentScopeChain.Should().SatisfyRespectively(
                scope => AssertScope(scope, DebugScopeType.Local, "arguments", "a", "b"),
                scope => AssertScope(scope, DebugScopeType.Script, "x", "y", "z"),
                scope => AssertScope(scope, DebugScopeType.Global, "add"));
        });
    }

    [Test]
    public void HasCorrectScopeChainForNestedFunction()
    {
        string script = @"
            function add(a, b)
            {
                function power(a)
                {
                    debugger;
                    return a * a;
                }
                return power(a) + b;
            }
            const x = 1;
            const y = 2;
            const z = add(x, y);";

        TestHelpers.TestAtBreak(script, info =>
        {
            info.CurrentScopeChain.Should().SatisfyRespectively(
                scope => AssertScope(scope, DebugScopeType.Local, "arguments", "a"),
                // a, arguments shadowed by local - but still exist in this scope
                scope => AssertScope(scope, DebugScopeType.Closure, "a", "arguments", "b", "power"),
                scope => AssertScope(scope, DebugScopeType.Script, "x", "y", "z"),
                scope => AssertScope(scope, DebugScopeType.Global, "add"));
        });
    }

    [Test]
    public void HasCorrectScopeChainForBlock()
    {
        string script = @"
            function add(a, b)
            {
                if (a > 0)
                {
                    const y = b / a;
                    debugger;
                }
                return a + b;
            }
            const x = 1;
            const y = 2;
            const z = add(x, y);";

        TestHelpers.TestAtBreak(script, info =>
        {
            info.CurrentScopeChain.Should().SatisfyRespectively(
                scope => AssertScope(scope, DebugScopeType.Block, "y"),
                scope => AssertScope(scope, DebugScopeType.Local, "arguments", "a", "b"),
                scope => AssertScope(scope, DebugScopeType.Script, "x", "y", "z"), // y is shadowed, but still in the scope
                scope => AssertScope(scope, DebugScopeType.Global, "add"));
        });
    }

    [Test]
    public void HasCorrectScopeChainForModule()
    {
        string imported = @"
            function add(a, b)
            {
                debugger;
                return a + b;
            }
            
            export { add };";

        string main = @"
            import { add } from 'imported-module';
            const x = 1;
            const y = 2;
            add(x, y);";
        TestHelpers.TestAtBreak(engine =>
            {
                engine.Modules.Add("imported-module", imported);
                engine.Modules.Add("main", main);
                engine.Modules.Import("main");
            },
            info =>
            {
                info.CurrentScopeChain.Should().SatisfyRespectively(
                    scope => AssertScope(scope, DebugScopeType.Local, "arguments", "a", "b"),
                    scope => AssertScope(scope, DebugScopeType.Module, "add"),
                    scope => AssertScope(scope, DebugScopeType.Global));
            });
    }

    [Test]
    public void HasCorrectScopeChainForNestedBlock()
    {
        string script = @"
            function add(a, b)
            {
                if (a > 0)
                {
                    const y = b / a;
                    if (y > 0)
                    {
                        const x = b / y;
                        debugger;
                    }
                }
                return a + b;
            }
            const x = 1;
            const y = 2;
            const z = add(x, y);";

        TestHelpers.TestAtBreak(script, info =>
        {
            info.CurrentScopeChain.Should().SatisfyRespectively(
                scope => AssertScope(scope, DebugScopeType.Block, "x"),
                scope => AssertScope(scope, DebugScopeType.Block, "y"),
                scope => AssertScope(scope, DebugScopeType.Local, "arguments", "a", "b"),
                scope => AssertScope(scope, DebugScopeType.Script, "x", "y", "z"), // x, y are shadowed, but still in the scope
                scope => AssertScope(scope, DebugScopeType.Global, "add"));
        });
    }

    [Test]
    public void HasCorrectScopeChainForCatch()
    {
        string script = @"
            function func()
            {
                let a = 1;
                try
                {
                    throw new Error('test');
                }
                catch (error)
                {
                    debugger;
                }
            }
            func();";

        TestHelpers.TestAtBreak(script, info =>
        {
            info.CurrentScopeChain.Should().SatisfyRespectively(
                scope => AssertScope(scope, DebugScopeType.Catch, "error"),
                scope => AssertScope(scope, DebugScopeType.Block, "a"),
                scope => AssertScope(scope, DebugScopeType.Local, "arguments"),
                scope => AssertScope(scope, DebugScopeType.Global, "func"));
        });
    }

    [Test]
    public void HasCorrectScopeChainForWith()
    {
        string script = @"
            const obj = { a: 2, b: 4 };
            with (obj)
            {
                const x = a;
                debugger;
            };";

        TestHelpers.TestAtBreak(script, info =>
        {
            info.CurrentScopeChain.Should().SatisfyRespectively(
                scope => AssertScope(scope, DebugScopeType.Block, "x"),
                scope => AssertScope(scope, DebugScopeType.With, "a", "b"),
                scope => AssertScope(scope, DebugScopeType.Script, "obj"),
                scope => AssertScope(scope, DebugScopeType.Global));
        });
    }

    [Test]
    public void ScopeChainIncludesNonEmptyScopes()
    {
        string script = @"
            const x = 2;
            if (x > 0)
            {
                const y = x;
                if (x > 1)
                {
                    const z = x;
                    debugger;
                }
            }";

        TestHelpers.TestAtBreak(script, info =>
        {
            info.CurrentScopeChain.Should().SatisfyRespectively(
                scope => AssertScope(scope, DebugScopeType.Block, "z"),
                scope => AssertScope(scope, DebugScopeType.Block, "y"),
                scope => AssertScope(scope, DebugScopeType.Script, "x"),
                scope => AssertScope(scope, DebugScopeType.Global));
        });
    }

    [Test]
    public void ScopeChainExcludesEmptyScopes()
    {
        string script = @"
            const x = 2;
            if (x > 0)
            {
                if (x > 1)
                {
                    const z = x;
                    debugger;
                }
            }";

        TestHelpers.TestAtBreak(script, info =>
        {
            info.CurrentScopeChain.Should().SatisfyRespectively(
                scope => AssertScope(scope, DebugScopeType.Block, "z"),
                scope => AssertScope(scope, DebugScopeType.Script, "x"),
                scope => AssertScope(scope, DebugScopeType.Global));
        });
    }

    [Test]
    public void ResolvesScopeChainsUpTheCallStack()
    {
        string script = @"
            const x = 1;
            function foo(a, c)
            {
                debugger;
            }
            
            function bar(b)
            {
                foo(b, 2);
            }

            bar(x);";

        TestHelpers.TestAtBreak(script, info =>
        {
            info.CallStack.Should().SatisfyRespectively(
                frame => frame.ScopeChain.Should().SatisfyRespectively(
                    // in foo()
                    scope => AssertScope(scope, DebugScopeType.Local, "arguments", "a", "c"),
                    scope => AssertScope(scope, DebugScopeType.Script, "x"),
                    scope => AssertScope(scope, DebugScopeType.Global, "foo", "bar")
                ),
                frame => frame.ScopeChain.Should().SatisfyRespectively(
                    // in bar()
                    scope => AssertScope(scope, DebugScopeType.Local, "arguments", "b"),
                    scope => AssertScope(scope, DebugScopeType.Script, "x"),
                    scope => AssertScope(scope, DebugScopeType.Global, "foo", "bar")
                ),
                frame => frame.ScopeChain.Should().SatisfyRespectively(
                    // in global
                    scope => AssertScope(scope, DebugScopeType.Script, "x"),
                    scope => AssertScope(scope, DebugScopeType.Global, "foo", "bar")
                )
            );
        });
    }

    [Test]
    public void OrdinaryFunctionListsArgumentsItNeverNames()
    {
        string script = @"
            function f(p)
            {
                debugger;
            }
            let a = 'a', b = 'b';
            f(a, b);";

        TestHelpers.TestAtBreak(script, info =>
        {
            var arguments = AssertOnlyScopeContains(info.CurrentScopeChain, "arguments", DebugScopeType.Local).AsObject();
            arguments.Get("length").AsInteger().Should().Be(2);
            arguments.Get("1").AsString().Should().Be("b");
        });
    }

    [Test]
    public void ArrowHasNoArgumentsOfItsOwnButSeesTheOuterOnes()
    {
        string script = @"
            function outer()
            {
                const inner = (p) =>
                {
                    debugger;
                };
                inner('c');
            }
            outer('a', 'b');";

        TestHelpers.TestAtBreak(script, (engine, info) =>
        {
            info.CurrentScopeChain.Should().SatisfyRespectively(
                scope => AssertScope(scope, DebugScopeType.Local, "p"),
                // the debugger keeps a function's top-level lexical declarations in a scope of their own
                scope => AssertScope(scope, DebugScopeType.Block, "inner"),
                scope => AssertScope(scope, DebugScopeType.Closure, "arguments"),
                scope => AssertScope(scope, DebugScopeType.Global, "outer"));

            engine.Debugger.Evaluate("arguments.length + ':' + arguments[0] + arguments[1]").AsString().Should().Be("2:ab");
        });
    }

    [Test]
    public void TopLevelArrowHasNoArguments()
    {
        string script = @"
            const inner = () =>
            {
                debugger;
            };
            inner();";

        TestHelpers.TestAtBreak(script, (engine, info) =>
        {
            info.CurrentScopeChain.Should().NotContain(scope => scope.ScopeType == DebugScopeType.Local);
            engine.Debugger.Evaluate("typeof arguments").AsString().Should().Be("undefined");
        });
    }

    /// <summary>
    /// The outer function's arguments object is pooled and reads the caller's argument array; both are handed
    /// back when the call ends, so a debugger reading them later must find a snapshot. A function that never
    /// names <c>arguments</c> and one whose source names it but never reads it both have to.
    /// </summary>
    [TestCase("")]
    [TestCase("({ arguments: 1 });")]
    public void ArrowSeesTheOuterArgumentsAfterTheOuterReturned(string outerBody)
    {
        string script = @"
            function noise(x, y, z)
            {
                return arguments.length + arguments[0];
            }
            function outer()
            {
                " + outerBody + @"
                return (p) =>
                {
                    debugger;
                };
            }
            // variables, not literals: a site with literal arguments keeps one array instead of renting it
            let a = 'a', b = 'b', n = 'n';
            const inner = outer(a, b);
            for (let i = 0; i < 20; i++)
            {
                noise(n, n, n);
            }
            inner('c');";

        TestHelpers.TestAtBreak(script, (engine, info) =>
        {
            engine.Debugger.Evaluate("arguments.length + ':' + arguments[0] + arguments[1]").AsString().Should().Be("2:ab");

            var closure = info.CurrentScopeChain.Should().ContainSingle(s => s.ScopeType == DebugScopeType.Closure).Which;
            var arguments = closure.GetBindingValue("arguments")!.AsObject();
            arguments.Get("length").AsInteger().Should().Be(2);
            arguments.Get("0").AsString().Should().Be("a");
            arguments.Get("1").AsString().Should().Be("b");
        });
    }

    [Test]
    public void SuspendedGeneratorKeepsItsArgumentsForTheDebugger()
    {
        // the generator never names `arguments`, so the array behind the object was not copied for it
        string script = @"
            function noise(x, y)
            {
                return x + y;
            }
            function* g()
            {
                debugger;
            }
            let a = 'a', b = 'b', n = 'n';
            const it = g(a, b);
            noise(n, n);
            it.next();";

        TestHelpers.TestAtBreak(script, (engine, info) =>
        {
            engine.Debugger.Evaluate("arguments.length + ':' + arguments[0] + arguments[1]").AsString().Should().Be("2:ab");
        });
    }

    [Test]
    public void ResumedAsyncFunctionKeepsItsArgumentsForTheDebugger()
    {
        string script = @"
            function noise(x, y)
            {
                return x + y;
            }
            async function f()
            {
                await 0;
                debugger;
            }
            let a = 'a', b = 'b', n = 'n';
            f(a, b);
            noise(n, n);";

        TestHelpers.TestAtBreak(script, (engine, info) =>
        {
            engine.Debugger.Evaluate("arguments.length + ':' + arguments[0] + arguments[1]").AsString().Should().Be("2:ab");
        });
    }

    [Test]
    public void InspectsModuleScopedBindings()
    {
        string main = @"const x = 1; debugger;";
        TestHelpers.TestAtBreak(engine =>
            {
                engine.Modules.Add("main", main);
                engine.Modules.Import("main");
            },
            info =>
            {
                // No need for imports - main module is module scoped too, duh.
                var value = AssertOnlyScopeContains(info.CurrentScopeChain, "x", DebugScopeType.Module);
                value.AsInteger().Should().Be(1);
            });
    }

    [Test]
    public void AReturnedCallGivesItsClosureTheBindingsToInspect()
    {
        // The closure reads nothing of the call that made it, so without the debugger that call's environment is reused
        // by the next one and holds no bindings in between. With it, nothing is reused: the names must never come back
        // without values. An arrow, because in debug mode any other function has an arguments binding that keeps its scope
        // in the list, and a breakpoint, because a debugger statement alone keeps the environments around it from reuse.
        const string script = @"const make = (p, q) => {
    var r = p + q;
    return () => {
        return 1;
    };
};
make(1, 2);
make(3, 4);
var last = make(5, 6);
last();";

        TestHelpers.TestAtBreak(engine =>
        {
            engine.Debugger.BreakPoints.Set(new BreakPoint(4, 8));
            engine.Execute(script);
        }, (engine, info) =>
        {
            var scope = info.CurrentScopeChain.Should().ContainSingle(s => s.ScopeType == DebugScopeType.Closure).Which;
            scope.BindingNames.Should().BeEquivalentTo("p", "q", "r");
            engine.Debugger.Evaluate("[p, q, r].join()").AsString().Should().Be("5,6,11");
        });
    }

    /// <summary>
    /// The functions stop at breakpoints: a <c>debugger</c> statement in one changes how its scope is stored.
    /// </summary>
    [TestCase("function f(a) { var v = 2; let l = 3; const c = 4; class K {}\nreturn a; } f(1);",
        "Block: K=function c=4 l=3 | Local: a=1 arguments=object v=2")]
    [TestCase("function f(a) { var v = 2;\nlet l = 3; const c = 4; return a; } f(1);",
        "Block: c=none l=none | Local: a=1 arguments=object v=2")]
    [TestCase("function f({ a }, b = 2, ...r) { var v = 3; let l = 4;\nreturn l; } f({ a: 1 });",
        "Block: l=4 | Local: a=1 arguments=object b=2 r=object v=3")]
    [TestCase("function f(a) { let l = 2; function g() { var x = 3;\nreturn a + l + x; } return g(); } f(1);",
        "Local: arguments=object x=3 | Block: l=2 | Closure: a=1 arguments=object g=function")]
    [TestCase("const f = a => { let l = 2;\nreturn a + l; }; f(1);",
        "Block: l=2 | Local: a=1")]
    [TestCase("function f(a, b = 2) { var v = 3; function g() {}\nreturn a; } f(1);",
        "Local: a=1 arguments=object b=2 g=function v=3")]
    public void LexicalNamesOfAFunctionAreListedInOneScope(string script, string expected)
    {
        var prepared = Engine.PrepareScript(script);

        // The same prepared script ran without a debugger before.
        new Engine().Execute(prepared);

        string actual = null;
        TestHelpers.TestAtBreak(engine =>
        {
            engine.Debugger.BreakPoints.Set(new BreakPoint(2, 0));
            engine.Execute(prepared);
        }, (_, info) =>
        {
            actual = string.Join(" | ", info.CurrentScopeChain
                .Where(static x => x.ScopeType is DebugScopeType.Local or DebugScopeType.Block or DebugScopeType.Closure)
                .Select(static x => $"{x.ScopeType}: {string.Join(" ", x.BindingNames.OrderBy(static n => n, StringComparer.Ordinal).Select(n => $"{n}={Show(x.GetBindingValue(n))}"))}"));
        });

        actual.Should().Be(expected);

        static string Show(JsValue value) => value switch
        {
            null => "none",
            ICallable => "function",
            ObjectInstance => "object",
            _ => value.ToString(),
        };
    }

    /// <summary>
    /// A function without lexical names keeps its slots with a debugger, and they come before what is added later.
    /// </summary>
    [TestCase("function f(a, b) { var v = 3;\nreturn a; } f(1);", "a b v arguments")]
    [TestCase("function f(a, b = 2) { var v = 3;\nreturn a; } f(1);", "a b v arguments")]
    public void AFunctionWithoutLexicalNamesListsItsArgumentsObjectLast(string script, string expected)
    {
        string actual = null;
        TestHelpers.TestAtBreak(engine =>
        {
            engine.Debugger.BreakPoints.Set(new BreakPoint(2, 0));
            engine.Execute(script);
        }, (_, info) => actual = string.Join(" ", info.CurrentScopeChain.Single(static x => x.ScopeType == DebugScopeType.Local).BindingNames));

        actual.Should().Be(expected);
    }
}
