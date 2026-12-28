#nullable enable

using Jint.Native;
using Jint.Runtime.Interop;

namespace Jint.Tests.Runtime;

/// <summary>
/// A function disposes what the <c>using</c> declarations of its body registered when the body completes
/// (<see href="https://tc39.es/ecma262/#sec-disposeresources">DisposeResources</see>), also when a call that the
/// parameter list or a statement with a scope of its own makes is the first to need a larger stack of execution
/// contexts. Every case runs in a new engine, because a stack that has grown stays that large.
/// </summary>
public class FunctionBodyDisposalTests
{
    private const string Helpers = """
        const log = [];
        const resource = name => ({ [Symbol.dispose]() { log.push(name) } });
        const deep = n => n === 0 ? 0 : deep(n - 1);

        """;

    private static readonly string[] Functions =
    [
        "function f(PARAMETERS) { BODY } f()",
        "function f(PARAMETERS) { arguments; BODY } f()",
        "const f = (PARAMETERS) => { BODY }; f()",
        "({ m(PARAMETERS) { BODY } }).m()",
        "(function () { 'use strict'; function f(PARAMETERS) { BODY } function g() { return f() } return g() })()",
        "new (class { constructor(PARAMETERS) { BODY } })()",
        "[...(function* (PARAMETERS) { BODY })()]",
        "(async (PARAMETERS) => { BODY })()",
        "(async (PARAMETERS) => { await 0; BODY })()",
        "(async () => { for await (const v of (async function* (PARAMETERS) { BODY })()); })()",
    ];

    public static MatrixTheoryData<string, string> CallsInTheParameterList => new(
        Functions,
        ["a = deep(20)", "{ a = deep(20) } = {}", "{ [deep(20)]: a } = {}"]);

    [Theory]
    [MemberData(nameof(CallsInTheParameterList))]
    public void ACallInTheParameterListMakesTheStackGrow(string function, string parameters)
    {
        Log(function, parameters, "using r = resource('r'); log.push('body')").Should().Be("body,r");
    }

    public static MatrixTheoryData<string, string, string> CallsInsideAScopeOfTheBody => new(
        Functions,
        ["", "a = 1", "a = deep(1)"],
        [
            "{ const x = 1; deep(20) }",
            "for (let i = 0; i < 1; i++) { deep(20) }",
            "for (const i of [1]) { deep(20) }",
            "try { throw 1 } catch (e) { deep(20) }",
            "switch (1) { case 1: const x = 1; deep(20) }",
            "class C { static p = deep(20) }",
            "{ const x = 1; eval('deep(20)') }",
        ]);

    [Theory]
    [MemberData(nameof(CallsInsideAScopeOfTheBody))]
    public void ACallInsideAScopeOfTheBodyMakesTheStackGrow(string function, string parameters, string statement)
    {
        Log(function, parameters, "using r = resource('r'); " + statement + " log.push('body')").Should().Be("body,r");
    }

    [Theory]
    [InlineData("function f() { using r = resource('r'); with ({}) { deep(20) } } f()", "r")]
    [InlineData("function f() { using r = resource('outer'); { using s = resource('inner'); deep(20) } } f()", "inner,outer")]
    [InlineData("function f() { using r = resource('r'); { const x = 1; deep(20) } } f(); f()", "r,r")]
    [InlineData("function f(n) { using r = resource(n); { const x = 1; if (n > 0) f(n - 1) } } f(9)", "0,1,2,3,4,5,6,7,8,9")]
    [InlineData("function f(n, a = n > 0 && f(n - 1)) { using r = resource(n) } f(9)", "0,1,2,3,4,5,6,7,8,9")]
    [InlineData("function f() { using r = resource('r'); { const x = 1; deep(20); return 'v' } } log.push(f())", "r,v")]
    [InlineData("function f() { using r = resource('r'); { const x = 1; deep(20); throw 'e' } } try { f() } catch (e) { log.push(e) }", "r,e")]
    [InlineData("function f(a = deep(20)) { using r = resource('r'); { const x = 1; null.p } } try { f() } catch (e) { log.push(e.name) }", "r,TypeError")]
    [InlineData("function f() { using r = { [Symbol.dispose]() { throw 'd' } }; { const x = 1; deep(20) } } try { f() } catch (e) { log.push(e) }", "d")]
    public void EachResourceIsDisposedOnceAndBeforeTheCallerContinues(string script, string expected)
    {
        Log(script).Should().Be(expected);
    }

    /// <summary>
    /// <see href="https://tc39.es/ecma262/#sec-asyncblockstart">AsyncBlockStart</see> disposes the resources before it
    /// leaves the context of the function. While the disposal awaits, other jobs do not run in that context. A function
    /// of the host has no context of its own, so it sees the one it is called in.
    /// </summary>
    [Theory]
    [InlineData("", "")]
    [InlineData("", " throw 1;")]
    [InlineData("await 0; ", "")]
    [InlineData("await 0; ", " throw 1;")]
    public void AnAsyncFunctionStartsToDisposeInItsOwnContextAndLeavesItWithTheJob(string wait, string end)
    {
        var engine = new Engine();
        var insideTheFunction = new List<bool>();
        engine.Execute("const never = new Promise(() => { });");
        engine.SetValue("observe", new ClrFunction(engine, "observe", (_, _) =>
        {
            insideTheFunction.Add(engine.ExecutionContext.AsyncFunction is not null);
            return engine.Evaluate("never");
        }));

        engine.Execute($$"""
            (async () => { {{wait}}await using r = { [Symbol.asyncDispose]: observe };{{end}} })();
            Promise.resolve().then(() => { }).then(() => { }).then(observe);
            """);

        insideTheFunction.Should().Equal(true, false);
        engine.ExecutionContext.AsyncFunction.Should().BeNull();
    }

    [Theory]
    [InlineData("function f() { using r = resource('r'); { const x = 1; deep(20) } } f()")]
    [InlineData("function f(a = deep(20)) { using r = resource('r') } f()")]
    public void TheDebuggerChangesNothing(string script)
    {
        Log(script, new Engine(options => options.Debugger.Enabled = true)).Should().Be("r");
    }

    private static string Log(string function, string parameters, string body)
        => Log(function.Replace("PARAMETERS", parameters).Replace("BODY", body));

    private static string Log(string script, Engine? engine = null)
    {
        engine ??= new Engine();
        engine.Execute(Helpers + script);
        return engine.Evaluate("log.join()").AsString();
    }
}
