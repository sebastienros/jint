#nullable enable

using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Jint.Native;
using Jint.Native.Function;
using Jint.Runtime.Debugger;
using Jint.Runtime.Interpreter;
using Jint.Runtime.Interpreter.Expressions;
using Jint.Runtime.Interpreter.Statements;

namespace Jint.Tests.Runtime.Interpreter;

/// <summary>
/// <see cref="SuspensionPoints"/> keeps a handler's resume bookkeeping off the path that cannot suspend, and a node it
/// wrongly takes for one that cannot repeats side effects without an error. So what it counts and what it skips is
/// pinned here on the shapes the handlers ask about, and every way a body that can suspend comes into being is compared,
/// node by node, with <see cref="CanSuspend"/>, which asks the syntax tree itself.
/// </summary>
public class SuspensionPointsTests
{
    private const string AsyncKinds = "const AsyncFunction = (async () => {}).constructor, GeneratorFunction = (function* () {}).constructor, AsyncGeneratorFunction = (async function* () {}).constructor;";

    /// <summary>
    /// A body with every kind of suspension point that <c>await</c> makes, and beside each something that cannot suspend.
    /// </summary>
    private const string Awaits = """
        let x = 1, s = 0; const o = { p: 1, q: [1, 2] };
        for (let i = 0; i < 3; i++) { s = s + o.q[i & 1]; { let t = s; s = t * 2; } }
        for (let i = 0; i < 2; i++) { { let t = await i; s += t; } { let u = 1; s += u; } }
        if (x < 2) { s += (await 1) + x; } else { s = x; }
        while (x < 3) { x++; if (x === 2) continue; s += await x; }
        do { x--; } while (await (x > 1));
        for (const k in o) { s += k.length; }
        for (const v of [1, 2]) { s += v; }
        for await (const v of [1, 2]) { s += v; }
        switch (x) { case 1: s += await 1; break; case await 2: s++; default: { let w = 1; s += w; } }
        try { s += x; throw await 1; } catch ({ m = await 2 }) { s += m; } finally { s++; }
        try { null.x; } catch (e) { s++; } finally { await 1; }
        label: { s++; if (s) break label; await 3; }
        const { a = 1, [await 'b']: b = 2 } = { b: 3 }, [c = await 4, d = 5] = [];
        const f = async () => await 1, g = () => { x++; }, h = `${s}${await 1}`, j = [1, await 2, ...[3]], k2 = { v: await 1, w: 2 };
        class A { [x + 'y']() { return 1; } z = 1; static { s++; } }
        class B extends (await A) { [await 'n']() { return 1; } }
        s = g(await 1, x) ?? (x ? await 2 : 3); s ||= await 1; s = (x, await s); new A(await 1); x = typeof await x;
        { using r = null; s += 1; } { await using r = null; s += 1; }
        for (await using r of [null]) { s++; } for (await using r = null; x < 0;) { }
        """;

    private const string Yields = """
        let x = 1, s = 0; const o = { p: 1, q: [1, 2] };
        for (let i = 0; i < 3; i++) { s = s + o.q[i & 1]; { let t = s; s = t * 2; } }
        for (let i = 0; i < 2; i++) { { let t = yield i; s += t ?? 1; } { let u = 1; s += u; } }
        const f = function* () { yield 1; }, g = () => { x++; }, h = `${s}${yield 1}`, j = [1, yield* [2, 3]], k = { v: yield 1, w: 2 };
        class A { [x + 'y']() { return 1; } static [yield 'n']() { return 1; } }
        try { s = g(yield) ?? 1; } finally { s += (yield 5) ?? 0; } o.p = x; o.p = yield x; o[yield 'q'] = 1;
        return s;
        """;

    private static readonly string AwaitsAndYields = Awaits + "for (const v of [1]) { yield v; yield* [v]; if (v > 1) return v; } return 7;";

    private static readonly (string Kind, string Prefix, string Body)[] Kinds =
    [
        ("async", "async function", Awaits + "return s;"),
        ("generator", "function*", Yields),
        ("async generator", "async function*", AwaitsAndYields),
    ];

    /// <summary>
    /// Every way a script can define a function that suspends; <c>made</c> is what the script leaves the function in.
    /// </summary>
    public static IEnumerable<TestCaseData> DefinitionsThatCanSuspend()
    {
        foreach (var (kind, prefix, body) in Kinds)
        {
            var star = prefix.EndsWith("*", StringComparison.Ordinal) ? "*" : "";
            var method = (prefix.StartsWith("async", StringComparison.Ordinal) ? "async " : "") + star;
            var constructor = kind switch { "async" => "AsyncFunction", "generator" => "GeneratorFunction", _ => "AsyncGeneratorFunction" };
            var literal = System.Text.Json.JsonSerializer.Serialize(body);

            yield return Case("declaration", $"{prefix} made() {{ {body} }}");
            yield return Case("declaration in a block", $"var made; {{ {prefix} inner() {{ {body} }} made = inner; }}");
            yield return Case("expression", $"var made = {prefix} () {{ {body} }};");
            yield return Case("strict expression", $"var made = {prefix} () {{ 'use strict'; {body} }};");
            yield return Case("with eval and arguments", $"var made = {prefix} (p = 1, ...rest) {{ eval('1'); arguments; {body} }};");
            yield return Case("object method", $"var made = {{ {method}m() {{ {body} }} }}.m;");
            yield return Case("computed object method", $"var made = {{ {method}['m']() {{ {body} }} }}.m;");
            yield return Case("class method", $"var made = new (class {{ {method}m() {{ {body} }} }})().m;");
            yield return Case("static class method", $"var made = (class {{ static {method}m() {{ {body} }} }}).m;");
            yield return Case("private class method", $"var made = (class {{ static {method}#m() {{ {body} }} static get() {{ return this.#m; }} }}).get();");
            yield return Case("class field", $"var made = new (class {{ m = {prefix} () {{ {body} }}; }})().m;");
            yield return Case("static block", $"var made; class C {{ static {{ made = {prefix} () {{ {body} }}; }} }}");
            yield return Case("default of a parameter", $"var made = (function (m = {prefix} () {{ {body} }}) {{ return m; }})();");
            yield return Case("constructor", $"{AsyncKinds} var made = new {constructor}({literal});");
            yield return Case("constructor, called", $"{AsyncKinds} var made = {constructor}('p', 'q = 1', {literal});");
            yield return Case("direct eval", $"var made = (function () {{ return eval({System.Text.Json.JsonSerializer.Serialize($"({prefix} () {{ {body} }})")}); }})();");
            yield return Case("indirect eval", $"var made = (0, eval)({System.Text.Json.JsonSerializer.Serialize($"({prefix} () {{ {body} }})")});");

            TestCaseData Case(string way, string code) => new TestCaseData(code).SetArgDisplayNames(kind, way);
        }

        yield return new TestCaseData($"var made = async () => {{ {Awaits} }};").SetArgDisplayNames("async", "arrow");
        yield return new TestCaseData("var made = async (x = 1) => [x + 1, await x, { p: x, q: (await x) * 2 }, x => x];").SetArgDisplayNames("async", "arrow with an expression body");
        yield return new TestCaseData("var made = async () => await 1;").SetArgDisplayNames("async", "arrow that is an await");
        yield return new TestCaseData("var made = async () => ({ a: 1 });").SetArgDisplayNames("async", "arrow that cannot suspend");
    }

    [TestCaseSource(nameof(DefinitionsThatCanSuspend))]
    public void MarksTheBodyHoweverItIsDefined(string code)
    {
        // Parsed as it runs, prepared with the static analysis, and prepared without it.
        AssertMarked(MadeBy(engine => engine.Execute(code)));
        AssertMarked(MadeBy(engine => engine.Execute(Engine.PrepareScript(code))));
        AssertMarked(MadeBy(engine => engine.Execute(Engine.PrepareScript(code, options: new ScriptPreparationOptions { StaticAnalysis = false }))));
        AssertMarked(MadeBy(engine => engine.Execute(Engine.PrepareScript(new Parser(Engine.BaseParserOptions).ParseScript(code)))));

        static Node MadeBy(Action<Engine> run)
        {
            var engine = new Engine();
            run(engine);
            var made = (Function) engine.GetValue("made");
            var result = engine.Invoke(made);

            // The marks have to outlive what building and running the handlers writes to the tree.
            if (result.AsObject().HasProperty("next"))
            {
                engine.SetValue("it", result);
                engine.Evaluate("(async () => { for await (const v of it); })()").UnwrapIfPromise(TestBudgets.WedgeCeiling);
            }
            else
            {
                result.UnwrapIfPromise(TestBudgets.WedgeCeiling);
            }

            return made._functionDefinition!.Function.Body;
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    public void MarksAModuleWithTopLevelAwait(bool staticAnalysis)
    {
        var prepared = Engine.PrepareModule(Awaits + "export { s }; export default [1, await 2];", options: new ModulePreparationOptions { StaticAnalysis = staticAnalysis });

        ImportResult(prepared, "s").Should().Be(ImportResult(prepared, "s"));

        AssertMarked(prepared.Program!);
    }

    [Test]
    public void ReadsADecoratorAHeritageAndAKeyAsPartOfTheFrameAroundTheClass()
    {
        foreach (var part in new[] { "@(await d) class C {}", "class C extends (await d) {}", "class C { [await d]() {} }", "class C { static [await d] = 1; }", "class C { @(await d) m() {} }", "class C { @(await d) accessor p; }" })
        {
            var script = new Parser(Engine.BaseParserOptions).ParseScript("async function f() { " + part + " class D { [d]() { return async () => await d; } p = async () => { await d; }; } }");
            var body = Mark(script);

            SuspensionPoints.MaySuspend(body.Body[0]).Should().BeTrue(part);
            SuspensionPoints.MaySuspend(body.Body[1]).Should().BeFalse(part);
            AssertMarked(body);
        }
    }

    [Test]
    public void DoesNotMarkWhatRunsInNoFrameThatCanSuspend()
    {
        var prepared = Engine.PrepareScript("function f() { for (let i = 0; i < 2; i++) { g(async () => await i); } } f(); function g() {}");
        new Engine().Execute(prepared);

        foreach (var node in Below(((FunctionDeclaration) prepared.Program!.Body[0]).Body))
        {
            SuspensionPoints.MaySuspend(node).Should().BeFalse();
        }
    }

    /// <summary>
    /// Engines that run the same tree for the first time at the same moment: whichever marks a body, none may build a
    /// handler of it before that is done, or its loop starts over after each suspension and counts too much.
    /// </summary>
    [TestCase(true)]
    [TestCase(false)]
    public void EnginesThatStartOnOneTreeTogetherAllSeeTheMarks(bool staticAnalysis)
    {
        const string Work = """
            let log = 0, n = 0; const o = { v: 0 };
            for (let i = 0; i < 5; i++) { { let t = i + 1; log += t; } { let u = await (log += 100, i); o.v = u + (await (n++, 1)); n += o.v; } }
            log += (n++, 1000) + await 10000;
            """;
        const string Script = "var result; async function f() { " + Work + " return log + n; } function* g() { let s = 0; for (let i = 0; i < 3; i++) { s += i * 2 + ((s++, yield i) ?? 1); } return s; } f().then(v => { const it = g(); let r; while (!(r = it.next()).done); result = v + r.value; });";
        const double Function = 5 * 6 / 2 + 500 + 11000 + 5 + (1 + 2 + 3 + 4 + 5) + 1;

        for (var round = 0; round < 8; round++)
        {
            var script = Engine.PrepareScript(Script, options: new ScriptPreparationOptions { StaticAnalysis = staticAnalysis });
            var module = Engine.PrepareModule(Work + " export const s = log + n;", options: new ModulePreparationOptions { StaticAnalysis = staticAnalysis });

            Together(() =>
            {
                var engine = new Engine();
                engine.Execute(script);
                return engine.GetValue("result").AsNumber();
            }).Should().AllBeEquivalentTo(Function + ExpectedGenerator);
            Together(() => ImportResult(module, "s")).Should().AllBeEquivalentTo(Function);
        }
    }

    // s += i * 2 + (s++, 1): s is read before the increment, which the assignment then overwrites.
    private const double ExpectedGenerator = 0 + 1 + (2 + 1) + (4 + 1);

    [Test]
    public void WhatTheDebuggerEvaluatesInAPausedFrameHasBodiesOfItsOwn()
    {
        const string Watched = "(() => { let s = 0; for (let i = 0; i < 4; i++) { s = s + i * before; } const g = (function* () { for (let i = 0; i < 2; i++) { s += (yield i) ?? 1; } })(); g.next(); g.next(); g.next(); return s; })()";
        var engine = new Engine(options => options.Debugger.Enabled = true);
        var observed = new List<JsValue>();
        engine.Debugger.Break += (_, _) =>
        {
            observed.Add(engine.Debugger.Evaluate(Watched));
            return StepMode.None;
        };
        engine.Debugger.BreakPoints.Set(new BreakPoint(3, 0));

        var result = engine.Evaluate("async function f() { let before = 2, n = 0;\nfor (let i = 0; i < 3; i++) { n += i + await 1;\nn++; }\nreturn n; } f();").UnwrapIfPromise(TestBudgets.WedgeCeiling);

        result.AsNumber().Should().Be(9);
        observed.Should().HaveCount(3).And.AllSatisfy(x => x.AsNumber().Should().Be(14));
    }

    /// <summary>
    /// The check that a frame makes as it suspends, where <c>HostContractVerification</c> is on, has to find the one
    /// node that lost its mark.
    /// </summary>
    [Test]
    public void AFrameThatSuspendsBelowAnUnmarkedNodeIsReported()
    {
        var engine = new Engine();
        var script = Engine.PrepareScript("async function f() { check(); for (;;) { if (true) { return 1 + (await 1); } } } f();");
        var body = ((FunctionDeclaration) script.Program!.Body[0]).Body;
        var suspensionPoint = Find<AwaitExpression>(body);
        var failure = default(Exception);
        engine.SetValue("check", () =>
        {
            failure = Caught.Exception(() => SuspensionPoints.Verify(engine, suspensionPoint));

            // Where the checks are on, the frame itself makes this one as it suspends.
            SuspensionPoints.MarkBody(body, asyncGenerator: false);
        });

        Find<IfStatement>(body).UserData = null;
        engine.Execute(script);
        failure.Should().NotBeNull();
        failure!.Message.Should().Contain("AwaitExpression").And.Contain("IfStatement");

        engine.Execute(script);
        failure.Should().BeNull();
    }

    private static double ImportResult(Prepared<Module> module, string name)
    {
        var engine = new Engine();
        engine.Modules.Add("main", x => x.AddModule(module));
        return engine.Modules.Import("main").Get(name).AsNumber();
    }

    private static List<double> Together(Func<double> run)
    {
        const int Count = 8;
        var arrived = 0;
        var results = new ConcurrentBag<double>();
        Parallel.For(0, Count, new ParallelOptions { MaxDegreeOfParallelism = Count }, _ =>
        {
            // Not a barrier: the pool may give fewer threads, and the test is then only not a race.
            Interlocked.Increment(ref arrived);
            SpinWait.SpinUntil(() => Volatile.Read(ref arrived) == Count, 100);
            results.Add(run());
        });

        results.Should().HaveCount(Count);
        return [.. results];
    }

    /// <summary>
    /// Marks the function that <paramref name="code"/> starts with, as its first call would, and returns its body.
    /// </summary>
    private static FunctionBody Mark(Script code)
    {
        var function = (FunctionDeclaration) code.Body[0];
        new JintFunctionDefinition(function).Initialize();
        return function.Body;
    }

    private static Script Marked(Parser parser, string code)
    {
        var script = parser.ParseScript(code);
        Mark(script);
        return script;
    }

    private static void AssertMarked(Node body)
    {
        var asyncGenerator = Below(body).Any(x => x is AwaitExpression) && Below(body).Any(x => x is YieldExpression);
        foreach (var node in Below(body))
        {
            // The parts of a class are read through the class; nothing builds a handler from these.
            if (node is ClassBody or IClassElement)
            {
                continue;
            }

            SuspensionPoints.MaySuspend(node).Should().Be(CanSuspend(node, asyncGenerator), node.ToString());
        }
    }

    /// <summary>
    /// The nodes that belong to the frame <paramref name="node"/> runs in, itself included.
    /// </summary>
    private static IEnumerable<Node> Below(Node node)
    {
        yield return node;
        if (node is IFunction)
        {
            yield break;
        }

        foreach (var child in node.ChildNodes)
        {
            foreach (var below in Below(child))
            {
                yield return below;
            }
        }
    }

    private static bool CanSuspend(Node node, bool asyncGenerator)
    {
        return Below(node).Any(x => x is AwaitExpression or YieldExpression or ForOfStatement { Await: true } or VariableDeclaration { Kind: VariableDeclarationKind.AwaitUsing }
            || (asyncGenerator && x is ReturnStatement { Argument: not null }));
    }

    /// <summary>
    /// Only the arguments decide: a callee that suspends resumes through its own handler, so a call whose
    /// arguments cannot suspend keeps every fast lane.
    /// </summary>
    [TestCase("async function m() { f(await x); }", true)]
    [TestCase("function* g() { o.m(1).m(yield 0); }", true)]
    [TestCase("async function m() { f(g(h(), await x)); }", true)]
    [TestCase("async function m() { f(...(await x)); }", true)]
    [TestCase("async function m() { f(...[await x]); }", true)]
    [TestCase("async function m() { f(class { [await k]() {} }); }", true)]
    [TestCase("async function m() { (await o).m(1); }", false)]
    [TestCase("async function m() { o[await k](1); }", false)]
    [TestCase("async function m() { f(1, x, o.p, g()); }", false)]
    [TestCase("async function m() { f(async () => await x); }", false)]
    [TestCase("function* g() { f(function* () { yield 1; }); }", false)]
    [TestCase("async function m() { f(); }", false)]
    public void DecidesWhetherACallsArgumentsCanSuspendTheEnclosingFrame(string code, bool maySuspend)
    {
        var call = Find<CallExpression>(Marked(new Parser(), code));

        SuspensionPoints.AnyMaySuspend(call.Arguments.AsSpan()).Should().Be(maySuspend);
    }

    [TestCase("async function m() { new C(1, await x); }", true)]
    [TestCase("function* g() { new C(...(yield 0)); }", true)]
    [TestCase("async function m() { new (await C)(1); }", false)]
    [TestCase("async function m() { new C(1, async () => await x); }", false)]
    [TestCase("async function m() { new C; }", false)]
    public void BuildsTheSuspendableNewHandlerOnlyForArgumentsThatCanSuspend(string code, bool suspendable)
    {
        var expression = Find<NewExpression>(Marked(new Parser(), code));

        JintNewExpression.Build(expression).Should().BeOfType(suspendable ? typeof(JintSuspendableNewExpression) : typeof(JintNewExpression));
    }

    /// <summary>
    /// Either operand decides: a suspension in the options needs the specifier kept, and one in the specifier
    /// needs the call stopped before it loads anything.
    /// </summary>
    [TestCase("async function m() { import(f(), await o); }", true)]
    [TestCase("async function m() { import(await s); }", true)]
    [TestCase("async function m() { import(s, { with: { type: await t } }); }", true)]
    [TestCase("function* g() { import(s, yield 0); }", true)]
    [TestCase("async function* g() { import((yield s), o); }", true)]
    [TestCase("async function m() { import.defer(await s); }", true)]
    [TestCase("async function m() { import.source(await s); }", true)]
    [TestCase("async function m() { import(s, class { [await k]() {} }); }", true)]
    [TestCase("async function m() { import(f(), { with: { type: 'json' } }); }", false)]
    [TestCase("async function m() { import(s, async () => await o); }", false)]
    [TestCase("function* g() { import(s, function* () { yield 0; }); }", false)]
    [TestCase("async function m() { (await import(s)).x; }", false)]
    [TestCase("async function m() { import.defer(s); }", false)]
    public void BuildsTheSuspendableImportHandlerOnlyForOperandsThatCanSuspend(string code, bool suspendable)
    {
        // The engine's own parser options, which enable the import.defer and import.source phases.
        var expression = Find<ImportExpression>(Marked(new Parser(Engine.BaseParserOptions), code));

        JintImportExpression.Build(expression).Should().BeOfType(suspendable ? typeof(JintSuspendableImportExpression) : typeof(JintImportExpression));
    }

    [TestCase("async function m() { let a = await f(); }", true)]
    [TestCase("function* g() { let a = yield 1; }", true)]
    [TestCase("async function m() { let a = (side(), await f()); }", true)]
    [TestCase("async function m() { let a = c ? await f() : 1; }", true)]
    [TestCase("async function m() { let { x = await f() } = o; }", true)]
    [TestCase("async function m() { let [x = await f()] = o; }", true)]
    [TestCase("async function m() { let { [await k]: x } = o; }", true)]
    [TestCase("function* g() { let { x = yield 1 } = o; }", true)]
    [TestCase("async function m() { let a = class { [await k]() {} }; }", true)]
    [TestCase("async function m() { let a = side() + 1; }", false)]
    [TestCase("async function m() { let a; }", false)]
    [TestCase("async function m() { let { x = 1 } = o; }", false)]
    [TestCase("async function m() { let a = async () => await f(); }", false)]
    [TestCase("async function m() { let a = async function () { await f(); }; }", false)]
    [TestCase("function* g() { let a = function* () { yield 1; }; }", false)]
    [TestCase("async function m() { let a = class { m() { return 1; } }; }", false)]
    public void DecidesWhetherADeclaratorCanSuspendTheEnclosingFrame(string code, bool maySuspend)
    {
        var declarator = FirstDeclarator(Marked(new Parser(), code));

        SuspensionPoints.MaySuspend(declarator).Should().Be(maySuspend);
    }

    private static VariableDeclarator FirstDeclarator(Node node)
    {
        return FindDeclarator(node) ?? throw new InvalidOperationException("The snippet declares nothing.");
    }

    /// <summary>
    /// The first <typeparamref name="T"/> in document order, which for the snippets above is the outermost one.
    /// </summary>
    private static T Find<T>(Node node) where T : Node
    {
        return TryFind<T>(node) ?? throw new InvalidOperationException($"The snippet holds no {typeof(T).Name}.");
    }

    private static T? TryFind<T>(Node node) where T : Node
    {
        if (node is T match)
        {
            return match;
        }

        foreach (var child in node.ChildNodes)
        {
            var found = TryFind<T>(child);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private static VariableDeclarator? FindDeclarator(Node node)
    {
        if (node is VariableDeclaration declaration)
        {
            return declaration.Declarations[0];
        }

        foreach (var child in node.ChildNodes)
        {
            var found = FindDeclarator(child);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }
}
