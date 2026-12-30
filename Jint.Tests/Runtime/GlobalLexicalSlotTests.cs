#nullable enable

// The memory report is a diagnostic API, see Jint/JintDiagnosticIds.cs.
#pragma warning disable JINT0001

using System.Text;
using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Debugger;

namespace Jint.Tests.Runtime;

/// <summary>
/// What a script declares at its top level with <c>let</c>, <c>const</c> and <c>class</c> is stored in slots, and the
/// lanes for the locals of a function read and write them there. These tests hold that nothing of it shows: such a
/// declaration behaves as https://tc39.es/ecma262/#sec-global-environment-records says, whatever a site has seen before.
/// </summary>
public class GlobalLexicalSlotTests
{
    private const string Declarations = "let n = 5; let a = n * 7 + 3, b = 5 - n, r = 0, s = '', i = 0, m = [[1, 2], [3, n]]; let c = n + 0.5; const d = n * n;";
    private const string State = "[a, b, c, d, r, s, i].join()";

    private static readonly string[] _shapes =
    [
        "for (var k = 0; k < 3; k++) { LANE }",
        "for (let k = 0; k < 3; k++) { const e = k + n; LANE r += e; }",
        "function f() { var own = 1; LANE r += own; } for (var k = 0; k < 3; k++) { f(); }",
        "const make = q => () => { var own = q; { let z1 = own; LANE r += z1; } }; for (var k = 0; k < 3; k++) { make(k)(); }",
        "function* f() { for (var k = 0; k < 3; k++) { LANE yield r; } } for (var y of f()) { r += y; }",
        "for (let k = 0; k < 3; k++) { const e1 = k; { const e2 = e1; { const e3 = e2; { const e4 = e3; { const e5 = e4; LANE r += e5; } } } } }",
        "with ({}) { for (let k = 0; k < 3; k++) { LANE r += k; } }",
    ];

    /// <summary>
    /// The expected answer comes from the same statements in a function with a direct eval, which keeps its bindings off
    /// slots.
    /// </summary>
    [TestCaseSource(typeof(SlotLayoutLookupTests), nameof(SlotLayoutLookupTests.Lanes))]
    public void EveryLaneGivesTheResultOfTheSameCodeInAFunctionWithoutSlots(string lane)
    {
        foreach (var shape in _shapes)
        {
            var body = shape.Replace("LANE", lane);
            var expected = new Engine().Evaluate($"(function () {{ eval(''); {Declarations} {body} {body.Replace("make", "make2")} return {State}; }})()").AsString();

            var oneScript = new Engine();
            oneScript.Execute($"{Declarations} {body} {body.Replace("make", "make2")}");
            oneScript.Evaluate(State).AsString().Should().Be(expected, $"the script is {body}");

            var threeScripts = new Engine();
            threeScripts.Execute(Declarations);
            threeScripts.Execute(body);
            threeScripts.Execute(body.Replace("make", "make2"));
            threeScripts.Evaluate(State).AsString().Should().Be(expected, $"the script is {body}");
        }
    }

    private static readonly string[] _touches =
        ["x + 1", "x++", "--x", "x += 1", "x += 'a'", "x = 5", "x < 3", "x === 3", "x % 2 === 0", "x ^ 1", "x * 2 + x * 3", "x", "typeof x", "x()", "x.y", "[x] = [5]", "x ??= 1"];

    /// <summary>
    /// https://tc39.es/ecma262/#sec-declarative-environment-records-getbindingvalue-n-s and
    /// https://tc39.es/ecma262/#sec-declarative-environment-records-setmutablebinding-n-v-s: the binding exists from the
    /// start of the script and cannot be touched before its declaration has run, also not by a site that has already found
    /// it, in this evaluation of the script or in an earlier one.
    /// </summary>
    [TestCaseSource(nameof(_touches))]
    public void NoSiteReachesABindingBeforeItsDeclarationHasRun(string touch)
    {
        var script = Engine.PrepareScript($$"""
            var out = [];
            function attempt(f) { try { out.push('' + f()); } catch (e) { out.push(e.name + ': ' + e.message); } }
            function touch() { var own = 0; own = ({{touch}}); return own; }
            const nested = () => { for (let k = 0; k < 1; k++) { const own = k; return ({{touch}}); } };
            for (var round = 0; round < 3; round++) { attempt(touch); attempt(nested); try { ({{touch}}); out.push('read'); } catch (e) { out.push(e.name + ': ' + e.message); } }
            let x = 3;
            attempt(touch); attempt(nested);
            out.join('|')
            """);
        var error = new Engine().Evaluate($"(function () {{ eval(''); try {{ ({touch}); }} catch (e) {{ return e.name + ': ' + e.message; }} let x; }})()").AsString();
        var late = new Engine().Evaluate($$"""
            (function () {
                eval('');
                let x = 3, out = [];
                for (var i = 0; i < 2; i++) { try { out.push('' + ({{touch}})); } catch (e) { out.push(e.name + ': ' + e.message); } }
                return out.join('|');
            })()
            """).AsString();
        error.Should().StartWith("ReferenceError");

        var engine = new Engine();
        var snapshot = engine.Advanced.CaptureGlobalSnapshot();
        for (var evaluation = 0; evaluation < 3; evaluation++)
        {
            engine.Evaluate(script).AsString().Should().Be(string.Join("|", Enumerable.Repeat(error, 9)) + "|" + late);
            engine.Advanced.RestoreGlobalSnapshot(snapshot);
        }
    }

    [Test]
    public void ABindingWhoseDeclarationNeverRanStaysUninitialized()
    {
        // the script ends before the declaration, and no later script can declare the name again
        var engine = new Engine();
        engine.Execute("function read() { return x; } function write() { x = 1; }");
        Invoking(() => engine.Execute("throw new Error('stop'); let x = 1;")).Should().Throw<JavaScriptException>().WithMessage("stop");

        for (var round = 0; round < 3; round++)
        {
            engine.Evaluate("try { read() } catch (e) { e.name }").AsString().Should().Be("ReferenceError");
            engine.Evaluate("try { write() } catch (e) { e.name }").AsString().Should().Be("ReferenceError");
            engine.Evaluate("try { typeof x } catch (e) { e.name }").AsString().Should().Be("ReferenceError");
        }

        Invoking(() => engine.Execute("let x = 1;")).Should().Throw<JavaScriptException>().WithMessage("*already been declared*");
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-declarative-environment-records-setmutablebinding-n-v-s
    /// </summary>
    [TestCase("x = 5"), TestCase("x++"), TestCase("--x"), TestCase("x += 1"), TestCase("x += 'a'"), TestCase("x ^= 1"), TestCase("[x] = [5]"), TestCase("for (x of [5]) { }"), TestCase("for (x = 5; false; ) { }")]
    public void AWriteToAConstantThrowsAndChangesNothing(string write)
    {
        foreach (var value in (string[]) ["3", "'text'", "0.5"])
        {
            foreach (var prefix in (string[]) ["", "'use strict'; "])
            {
                var engine = new Engine();
                engine.Execute($$"""
                    {{prefix}}const x = {{value}};
                    var out = [];
                    function own() { {{write}}; }
                    const nested = () => { for (let k = 0; k < 1; k++) { const y = k; {{write}}; } };
                    for (var round = 0; round < 3; round++) {
                        try { own(); out.push('written'); } catch (e) { out.push(e.name); }
                        try { nested(); out.push('written'); } catch (e) { out.push(e.name); }
                        try { {{write}}; out.push('written'); } catch (e) { out.push(e.name); }
                    }
                    """);

                engine.Evaluate("out.join()").AsString().Should().Be(string.Join(",", Enumerable.Repeat("TypeError", 9)));
                engine.Evaluate("x === " + value).AsBoolean().Should().BeTrue();
            }
        }
    }

    /// <summary>
    /// Steps 3 and 4 of https://tc39.es/ecma262/#sec-globaldeclarationinstantiation come before anything is created: a
    /// script that declares a name again is refused as a whole.
    /// </summary>
    [TestCase("let x = 1;", "let x = 2;")]
    [TestCase("let x = 1;", "const x = 2;")]
    [TestCase("let x = 1;", "class x { }")]
    [TestCase("let x = 1;", "var x = 2;")]
    [TestCase("let x = 1;", "function x() { }")]
    [TestCase("const x = 1;", "let x = 2;")]
    [TestCase("const x = 1;", "var x;")]
    [TestCase("const x = 1;", "if (true) { var x; }")]
    [TestCase("class x { }", "let x = 2;")]
    [TestCase("class x { }", "function x() { }")]
    [TestCase("var x = 1;", "let x = 2;")]
    [TestCase("var x = 1;", "const x = 2;")]
    [TestCase("function x() { }", "class x { }")]
    [TestCase("let p1, p2, p3, p4, p5, p6, p7, p8, x = 1;", "let q1, q2, x = 2;")]
    public void AScriptThatDeclaresANameAgainIsRefusedAndLeavesNothing(string first, string second)
    {
        var engine = new Engine();
        engine.Execute(first);
        engine.Execute("function read() { return typeof x + (typeof x === 'number' ? x : ''); }");
        var before = engine.Evaluate("read()").AsString();
        var names = engine.Advanced.GetGlobalLexicalNames();

        for (var round = 0; round < 2; round++)
        {
            Invoking(() => engine.Execute($"ran = true; let before = 1; const alsoBefore = 1; {second} let after = 1; var variable = 1; function declared() {{ }}"))
                .Should().ThrowExactly<JavaScriptException>().WithMessage("Identifier 'x' has already been declared")
                .Which.Error.Get("name").AsString().Should().Be("SyntaxError");
        }

        engine.Advanced.GetGlobalLexicalNames().Should().Equal(names);
        engine.Evaluate("['ran', 'before', 'alsoBefore', 'after', 'variable', 'declared'].filter(name => name in globalThis).length").AsNumber().Should().Be(0);
        engine.Evaluate("read()").AsString().Should().Be(before);

        // so the names are free
        engine.Execute("let before = 2; const alsoBefore = 3, after = 4; var variable = 5; function declared() { return 6; }");
        engine.Evaluate("[before, alsoBefore, after, variable, declared()].join()").AsString().Should().Be("2,3,4,5,6");
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-globaldeclarationinstantiation refuses a name that is taken with a SyntaxError in steps 3
    /// and 4, before it asks in steps 8 and 10 whether the global object can get the functions and variables, which is a
    /// TypeError.
    /// </summary>
    [TestCase("let x = 1; function undefined() { }", "SyntaxError")]
    [TestCase("var x; function undefined() { }", "SyntaxError")]
    [TestCase("function undefined() { } function x() { }", "SyntaxError")]
    [TestCase("function x() { } function undefined() { }", "SyntaxError")]
    [TestCase("let taken; function undefined() { }", "SyntaxError")]
    [TestCase("let y = 1; function undefined() { }", "TypeError")]
    [TestCase("let x = 1; var missing;", "SyntaxError", true)]
    [TestCase("var missing, x;", "SyntaxError", true)]
    [TestCase("var missing; function x() { }", "SyntaxError", true)]
    [TestCase("let y = 1; var missing;", "TypeError", true)]
    public void ANameThatIsTakenIsReportedBeforeOneTheGlobalObjectRefuses(string script, string error, bool notExtensible = false)
    {
        var engine = new Engine();
        engine.Execute("let x = 1; var taken = 1;");
        if (notExtensible)
        {
            engine.Execute("Object.preventExtensions(globalThis);");
        }

        Invoking(() => engine.Execute(script))
            .Should().ThrowExactly<JavaScriptException>()
            .Which.Error.Get("name").AsString().Should().Be(error);

        engine.Advanced.GetGlobalLexicalNames().Should().Equal("x");
        engine.Evaluate("x + taken").AsNumber().Should().Be(2);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-scripts-static-semantics-early-errors: no name twice in one script.
    /// </summary>
    [TestCase("let x = 1; let x = 2;")]
    [TestCase("let x = 1; const x = 2;")]
    [TestCase("class x { } let x = 2;")]
    [TestCase("let x = 1; var x = 2;")]
    [TestCase("var x = 1; let x = 2;")]
    [TestCase("let x = 1; function x() { }")]
    [TestCase("function x() { } const x = 1;")]
    [TestCase("let x = 1; { var x = 2; }")]
    [TestCase("let [x, x] = [1, 2];")]
    [TestCase("let p1, p2, p3, p4, p5, p6, p7, p8, x = 1, x = 2;")]
    public void AScriptThatDeclaresANameTwiceIsRefused(string script)
    {
        var engine = new Engine();

        Caught.Exception(() => engine.Execute("ran = true; " + script)).Should().NotBeNull();

        engine.Advanced.GetGlobalLexicalNames().Should().BeEmpty();
        engine.Evaluate("'ran' in globalThis || 'x' in globalThis").AsBoolean().Should().BeFalse();
        engine.Evaluate("try { (0, eval)(" + JsonText(script) + "); 'accepted' } catch (e) { e.name }").AsString().Should().Be("SyntaxError");
    }

    private static string JsonText(string text) => "'" + text.Replace("'", "\\'") + "'";

    /// <summary>
    /// https://tc39.es/ecma262/#sec-global-environment-records-getbindingvalue-n-s asks the declarative record first, and
    /// what is in it is no property of the global object.
    /// </summary>
    [Test]
    public void ALexicalDeclarationShadowsAPropertyThatEverySiteHasRead()
    {
        var engine = new Engine();
        var snapshot = engine.Advanced.CaptureGlobalSnapshot();
        var functions = Engine.PrepareScript("""
            function own() { return x; }
            const nested = () => { for (let k = 0; k < 1; k++) { const y = k; return x + y; } };
            function add() { x += 1; return x; }
            function count() { x++; return x; }
            function set(v) { x = v; return x; }
            function kind() { return typeof x; }
            const all = () => [own(), nested(), add(), count(), set(x + 10), kind(), own()].join();
            """);

        for (var round = 0; round < 3; round++)
        {
            engine.Execute(functions);
            engine.Execute("globalThis.x = 1;");
            engine.Evaluate("all()").AsString().Should().Be("1,1,2,3,13,number,13");
            engine.Evaluate("all()").AsString().Should().Be("13,13,14,15,25,number,25");

            engine.Execute("let x = 100;");
            engine.Evaluate("all()").AsString().Should().Be("100,100,101,102,112,number,112");
            engine.Evaluate("globalThis.x").AsNumber().Should().Be(25);
            engine.Evaluate("delete globalThis.x && !('x' in globalThis) && x === 112").AsBoolean().Should().BeTrue();

            engine.Execute("globalThis.x = 'property';");
            engine.Evaluate("all()").AsString().Should().Be("112,112,113,114,124,number,124");
            engine.Evaluate("globalThis.x").AsString().Should().Be("property");
            engine.Evaluate("delete x").AsBoolean().Should().BeFalse("https://tc39.es/ecma262/#sec-global-environment-records-deletebinding-n");
            engine.Evaluate("own()").AsNumber().Should().Be(124);

            engine.Advanced.RestoreGlobalSnapshot(snapshot);
        }
    }

    [Test]
    public void AnUnresolvableNameIsFoundOnceAScriptDeclaresIt()
    {
        var engine = new Engine();
        engine.Execute("function kind() { return typeof x; } function read() { try { return x; } catch (e) { return e.name; } } function write(v) { 'use strict'; try { x = v; return 'written'; } catch (e) { return e.name; } }");
        for (var round = 0; round < 3; round++)
        {
            engine.Evaluate("[kind(), read(), write(1)].join()").AsString().Should().Be("undefined,ReferenceError,ReferenceError");
        }

        engine.Execute("let x = 1;");
        for (var round = 0; round < 3; round++)
        {
            engine.Evaluate("[kind(), write(2), read()].join()").AsString().Should().Be("number,written,2");
        }
    }

    [Test]
    public void ASiteInTheGlobalCodeOfAPreparedScriptFollowsTheNameToWhereverItIs()
    {
        // one handler tree, and the name is a property, then lexical, then a property again
        var engine = new Engine();
        var snapshot = engine.Advanced.CaptureGlobalSnapshot();
        var script = Engine.PrepareScript("x = x + 1; x += 1; x++; for (var k = 0; k < 3; k++) { if (x < 100) { x += k; } } x;");

        for (var round = 0; round < 4; round++)
        {
            engine.Execute("var x = 1;");
            engine.Evaluate(script).AsNumber().Should().Be(7);
            engine.Evaluate(script).AsNumber().Should().Be(13);
            engine.Advanced.RestoreGlobalSnapshot(snapshot);

            engine.Execute("let x = 10;");
            engine.Evaluate(script).AsNumber().Should().Be(16);
            engine.Evaluate(script).AsNumber().Should().Be(22);
            engine.Evaluate("'x' in globalThis").AsBoolean().Should().BeFalse();
            engine.Advanced.RestoreGlobalSnapshot(snapshot);
        }
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-evaldeclarationinstantiation
    /// </summary>
    [Test]
    public void AnEvalAtTheTopLevelReadsWritesAndRespectsTheBinding()
    {
        var engine = new Engine();
        engine.Execute("let x = 1; const y = 2; var out = [];");
        engine.Execute("""
            for (var i = 0; i < 3; i++) {
                x = 1;
                out.push(eval('x + y'), eval('x = 5; x += 1; x'), x, (0, eval)('x += 10; x'), x);
                out.push(eval('let x = 40; x += y; x'), (0, eval)('const x = 50; x + y'), x);
                try { eval('var x = 7'); out.push('declared'); } catch (e) { out.push(e.name); }
                try { (0, eval)('var x = 7'); out.push('declared'); } catch (e) { out.push(e.name); }
                out.push(x);
            }
            """);

        const string Round = "3,6,6,16,16,42,52,16,SyntaxError,SyntaxError,16";
        engine.Evaluate("out.join()").AsString().Should().Be($"{Round},{Round},{Round}");
        engine.Evaluate("(0, eval)('let fromEval = 1'); typeof fromEval").AsString().Should().Be("undefined");
        engine.Advanced.GetGlobalLexicalNames().Should().Equal("x", "y");
    }

    [Test]
    public void AVariableThatAnEvalAddsToAFunctionShadowsTheBinding()
    {
        var engine = new Engine();
        engine.Execute("""
            let x = 'global';
            function direct(code) { eval(code); return x; }
            function outer(code) { const read = () => { var own = 0; return x; }; const before = read(); eval(code); return before + '/' + read(); }
            """);

        const string Calls = "[direct(''), direct('var x = \"local\"'), direct(''), outer(''), outer('var x = \"local\"'), outer('')].join()";
        for (var round = 0; round < 3; round++)
        {
            engine.Evaluate(Calls).AsString().Should().Be("global,local,global,global/global,global/local,global/global");
        }
    }

    [Test]
    public void TheObjectOfAWithStatementShadowsTheBinding()
    {
        new Engine().Evaluate("""
            let x = 'global';
            function read(o) { with (o) { return (() => { var own = 0; return x; })(); } }
            var o = {}, out = '';
            for (var i = 0; i < 4; i++) { if (i === 2) { o.x = 'with'; } out += read(o) + ' ' + read({}) + ' '; }
            with (o) { x += '!'; }
            out + o.x + ' ' + x
            """).AsString().Should().Be("global global global global with global with global with! global");
    }

    /// <summary>
    /// A site far below the global scope has a longer path than others, and one inside a <c>with</c> statement has none and
    /// looks the binding up each time. Both see what every other site sees.
    /// </summary>
    [TestCase("{ const e1 = 1; { const e2 = 1; { const e3 = 1; { const e4 = 1; { const e5 = 1; BODY } } } } }")]
    [TestCase("with ({}) { BODY }")]
    [TestCase("with ({}) { const e1 = 1; { const e2 = 1; { const e3 = 1; { const e4 = 1; BODY } } } }")]
    public void ASiteFarBelowTheGlobalScopeOrInsideAWithStatementFollowsTheBinding(string scopes)
    {
        var engine = new Engine();
        engine.Execute($$"""
            function attempt(f) { try { return '' + f(); } catch (e) { return e.name; } }
            var read = () => { for (var i = 0; i < 3; i++) { {{scopes.Replace("BODY", "if (i === 2) { return typeof x + ' ' + x; }")}} } };
            var add = () => { for (var i = 0; i < 3; i++) { {{scopes.Replace("BODY", "x = x + 1; x += 1; x++;")}} } return 'added'; };
            var both = () => [attempt(read), attempt(add), attempt(read)].join();
            """);
        var undeclared = engine.Advanced.CaptureGlobalSnapshot();

        for (var round = 0; round < 3; round++)
        {
            engine.Evaluate("both()").AsString().Should().Be("ReferenceError,ReferenceError,ReferenceError");
            engine.Evaluate("var early = both(); let x = 1; early + ' ' + both()").AsString()
                .Should().Be("ReferenceError,ReferenceError,ReferenceError number 1,added,number 10");

            engine.Advanced.RestoreGlobalSnapshot(undeclared);
            engine.Evaluate("const x = 'c'; both()").AsString().Should().Be("string c,TypeError,string c");

            engine.Advanced.RestoreGlobalSnapshot(undeclared);
            engine.Evaluate("var x = 5; both()").AsString().Should().Be("number 5,added,number 14");

            engine.Advanced.RestoreGlobalSnapshot(undeclared);
        }
    }

    /// <summary>
    /// One eval source has one set of sites, which run at every depth it is evaluated at.
    /// </summary>
    [Test]
    public void AnEvalThatRunsAtSeveralDepthsFindsTheBindingAtEach()
    {
        const string Script = """
            var near = () => eval(source);
            var far = () => { const e1 = 1; { const e2 = 1; { const e3 = 1; { const e4 = 1; { const e5 = 1; return eval(source); } } } } };
            var local = q => { let x = q; return (() => eval(source))(); };
            var inWith = o => { with (o) { return eval(source); } };
            var out = [];
            for (var i = 0; i < 4; i++) { out.push(near(), far(), near(), local(10 * i), local(10 * i + 5), inWith({}), inWith({ x: 7 }), far()); }
            out.join()
            """;

        foreach (var source in new[] { "x", "x + 1", "(function () { return x + 1; })()", "x += 1", "x++", "x = x + 1", "x < 6" })
        {
            var expected = new Engine().Evaluate($"(function () {{ eval(''); var source = '{source}'; let x = 1; {Script.Replace("out.join()", "return out.join();")} }})()").AsString();
            new Engine().Evaluate($"var source = '{source}'; let x = 1; {Script}").AsString().Should().Be(expected, source);
        }
    }

    [Test]
    public void APreparedScriptRunsAgainAfterEveryRestore()
    {
        var engine = new Engine();
        var snapshot = engine.Advanced.CaptureGlobalSnapshot();
        var script = Engine.PrepareScript("""
            let total = 0.5, text = '';
            const step = 2, names = ['a', 'b'];
            class Counter { static calls = 0; next() { Counter.calls++; total += step; return this; } }
            const counter = new Counter();
            for (let i = 0; i < 10; i++) { counter.next(); text += names[i % 2]; }
            (() => { for (var i = 0; i < 10; i++) { total -= 1; text += i; } })();
            [total, text, Counter.calls].join()
            """);

        for (var round = 0; round < 5; round++)
        {
            engine.Evaluate(script).AsString().Should().Be("10.5,ababababab0123456789,10");
            engine.Advanced.RestoreGlobalSnapshot(snapshot);
        }
    }

    [Test]
    public void ARestoreBringsBackTheValuesAndTheStateOfEveryBinding()
    {
        var engine = new Engine();
        engine.Execute("""
            let number = 0.5, text = 'a', empty;
            const constant = 7;
            class C { }
            const original = C;
            function change() { number += 1; text += 'b'; empty = {}; C = null; return number + text; }
            function writeConstant() { constant = 1; }
            function readLate() { return late; }
            """);
        Caught.Exception(() => engine.Execute("throw 1; let late;")).Should().NotBeNull();
        var snapshot = engine.Advanced.CaptureGlobalSnapshot();

        for (var round = 0; round < 3; round++)
        {
            engine.Evaluate("change(); change()").AsString().Should().Be("2.5abb");
            engine.Execute("let added = 1; const added2 = 2;");

            engine.Advanced.RestoreGlobalSnapshot(snapshot);

            engine.Evaluate("[number, text, empty, constant, C === original].join()").AsString().Should().Be("0.5,a,,7,true");
            Invoking(() => engine.Evaluate("writeConstant()")).Should().Throw<JavaScriptException>().Which.Error.Get("name").AsString().Should().Be("TypeError");
            Invoking(() => engine.Evaluate("readLate()")).Should().Throw<JavaScriptException>().Which.Error.Get("name").AsString().Should().Be("ReferenceError");
            engine.Advanced.GetGlobalLexicalNames().Should().Equal("number", "text", "empty", "constant", "C", "original", "late");
        }
    }

    [Test]
    public void TwoSnapshotsCanBeRestoredInAnyOrder()
    {
        var engine = new Engine();
        engine.Execute("function read() { return [typeof a === 'undefined' ? '-' : a, typeof b === 'undefined' ? '-' : b].join(); }");
        var none = engine.Advanced.CaptureGlobalSnapshot();
        engine.Execute("let a = 1;");
        var one = engine.Advanced.CaptureGlobalSnapshot();
        engine.Execute("a = 2; let b = 3;");
        var two = engine.Advanced.CaptureGlobalSnapshot();

        var random = new Random(17);
        for (var step = 0; step < 60; step++)
        {
            switch (random.Next(3))
            {
                case 0:
                    engine.Advanced.RestoreGlobalSnapshot(none);
                    engine.Evaluate("read()").AsString().Should().Be("-,-");
                    engine.Evaluate("let b = 'other'; read()").AsString().Should().Be("-,other");
                    break;
                case 1:
                    engine.Advanced.RestoreGlobalSnapshot(one);
                    engine.Evaluate("read()").AsString().Should().Be("1,-");
                    engine.Evaluate("a++; const b = a * 10; read()").AsString().Should().Be("2,20");
                    break;
                default:
                    engine.Advanced.RestoreGlobalSnapshot(two);
                    engine.Evaluate("read()").AsString().Should().Be("2,3");
                    engine.Evaluate("a += b; b++; read()").AsString().Should().Be("5,4");
                    break;
            }
        }
    }

    [Test]
    public void AFunctionThatOutlivesARestoreDoesNotSeeTheOldBinding()
    {
        var engine = new Engine();
        var snapshot = engine.Advanced.CaptureGlobalSnapshot();
        var read = engine.Evaluate("let secret = 'first'; (() => { var own = 0; try { return secret; } catch (e) { return e.name; } })");
        engine.Invoke(read).AsString().Should().Be("first");
        engine.Invoke(read).AsString().Should().Be("first");

        engine.Advanced.RestoreGlobalSnapshot(snapshot);

        engine.Invoke(read).AsString().Should().Be("ReferenceError");
        engine.Execute("let other = 1, secret = 'second';");
        engine.Invoke(read).AsString().Should().Be("second");
    }

    [Test]
    public void TheDebuggerListsReadsAndWritesTheBindings()
    {
        string? names = null;
        Debugger.TestHelpers.TestAtBreak(
            engine =>
            {
                engine.Execute("let first = 1.5, text = 'a'; function bump() { first += 1; text += 'b'; return first + text; } bump();");
                engine.Execute("const second = bump(); debugger; let third = bump(); var result = [first, text, second, third].join();");
                engine.Evaluate("result").AsString().Should().Be("11,xb,3.5abb,11xb");
            },
            (_, info) =>
            {
                var scope = info.CurrentScopeChain.Should().ContainSingle(s => s.ScopeType == DebugScopeType.Script).Which;
                names = string.Join(",", scope.BindingNames);
                scope.GetBindingValue("first")!.AsNumber().Should().Be(3.5);
                scope.GetBindingValue("text")!.AsString().Should().Be("abb");
                scope.GetBindingValue("third").Should().BeNull("its declaration has not run");
                scope.SetBindingValue("first", JsNumber.Create(10));
                scope.SetBindingValue("text", new JsString("x"));
                Invoking(() => scope.SetBindingValue("second", JsNumber.Create(1))).Should().Throw<JavaScriptException>();
            });

        names.Should().Be("first,text,second,third");
    }

    [Test]
    public void AHostReadsTheCurrentValue()
    {
        var engine = new Engine();
        engine.Execute("let number = 0, text = ''; function run(n) { for (var i = 0; i < n; i++) { number += 0.5; text += i; } }");

        engine.Invoke("run", 3);
        engine.Evaluate("number").AsNumber().Should().Be(1.5);
        var text = engine.Evaluate("text");
        engine.Invoke("run", 2);

        text.AsString().Should().Be("012", "a value that the host has read does not change");
        engine.Evaluate("number").AsNumber().Should().Be(2.5);
        engine.Evaluate("text").AsString().Should().Be("01201");

        // GetValue and SetValue are about properties of the global object, which the declaration shadows
        engine.GetValue("number").Should().Be(JsValue.Undefined);
        engine.SetValue("number", 100);
        engine.GetValue("number").AsNumber().Should().Be(100);
        engine.Evaluate("number + ',' + globalThis.number").AsString().Should().Be("2.5,100");
        engine.Invoke("run", 1);
        engine.Evaluate("number + ',' + globalThis.number").AsString().Should().Be("3,100");
    }

    [Test]
    public void ManyNamesOverManyScriptsAreAllFound()
    {
        var engine = new Engine();
        var expected = new List<string>();
        for (var i = 0; i < 40; i++)
        {
            engine.Execute($"let a{i} = {i}, b{i} = a{i} + 1; const c{i} = a{i} + b{i}; function get{i}() {{ a{i}++; return a{i} + b{i} + c{i}; }}");
            expected.Add($"a{i}");
            expected.Add($"b{i}");
            expected.Add($"c{i}");

            for (var j = 0; j <= i; j++)
            {
                engine.Evaluate($"get{j}() - (a{j} + b{j} + c{j}) + b{j}").AsNumber().Should().Be(j + 1);
            }
        }

        engine.Advanced.GetGlobalLexicalNames().Should().Equal(expected);
        engine.Evaluate("a0 + ',' + a39").AsString().Should().Be("40,40");
        engine.Diagnostics.GetMemoryReport().LexicalGlobalBindingCount.Should().Be(120);

        var script = new StringBuilder("var sum = 0;");
        for (var i = 0; i < 300; i++)
        {
            script.Append($"let v{i} = {i}; sum += v{i};");
        }

        new Engine().Evaluate(script + "sum").AsNumber().Should().Be(299 * 300 / 2);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-assignment-operators-runtime-semantics-evaluation: the reference is resolved before the
    /// right-hand side runs. What that runs can be other scripts, which declare names of their own.
    /// </summary>
    [TestCase("x = (declare(), 5);", "x", "5")]
    [TestCase("x += (declare(), 5);", "x", "6")]
    [TestCase("x += (x = 100, declare(), 5);", "x", "6")]
    [TestCase("x += (declare(), 'a');", "x", "1a")]
    [TestCase("s += (declare(), 'b');", "s", "ab")]
    [TestCase("s += (s = 'z', declare(), 'b');", "s", "ab")]
    [TestCase("s += (s += 'c', declare(), 'b');", "s", "ab")]
    [TestCase("x = x + (declare(), 5) * x;", "x", "6")]
    [TestCase("let y = (declare(), 5);", "y + x", "6")]
    [TestCase("const y = (declare(), 'k');", "y + x", "k1")]
    [TestCase("class y { static z = (declare(), 5); }", "y.z + x", "6")]
    [TestCase("[x, s] = [(declare(), 5), 'q'];", "x + s", "5q")]
    [TestCase("x ||= (declare(), 5); s &&= (declare(), 6);", "x + s", "7")]
    public void TheRightHandSideMayRunOtherScripts(string statement, string result, string expected)
    {
        foreach (var script in (string[]) [$"{statement} '' + ({result})", $"(function () {{ {statement} return '' + ({result}); }})()"])
        {
            var engine = new Engine();
            var count = 0;
            engine.SetValue("declare", new Action(() =>
            {
                // enough names to move the record from comparing names to a dictionary
                for (var last = count + 3; count < last;)
                {
                    count++;
                    engine.Execute($"let e{count} = {count}, f{count} = 'f', g{count}; const h{count} = e{count};");
                }
            }));

            engine.Execute("let x = 1, s = 'a';");

            engine.Evaluate(script).AsString().Should().Be(expected, $"the script is {script}");
            count.Should().BeGreaterThan(0);
            engine.Evaluate("[e1, f1, g1, h3].join()").AsString().Should().Be("1,f,,3");
        }
    }

    [Test]
    public void EnginesThatShareAPreparedScriptKeepTheirOwnBindings()
    {
        var script = Engine.PrepareScript("""
            let x = base, text = '' + base;
            const step = base / 10;
            function next() { x += step; text += '.'; return x + text; }
            next();
            """);
        var next = Engine.PrepareScript("next()");
        var first = new Engine().SetValue("base", 10);
        var second = new Engine().SetValue("base", 1000);

        first.Evaluate(script).AsString().Should().Be("1110.");
        second.Evaluate(script).AsString().Should().Be("11001000.");
        for (var round = 2; round < 6; round++)
        {
            first.Evaluate(next).AsString().Should().Be(10 + round + "10" + new string('.', round));
            second.Evaluate(next).AsString().Should().Be(1000 + round * 100 + "1000" + new string('.', round));
        }
    }

    [Test]
    public void EveryRealmHasItsOwnBindings()
    {
        // $262.createRealm is the one way for script to run a script, and not an eval, in another realm
        var engine = new Engine();
        Test262Object.Install(engine, engine.Realm);
        engine.Execute("""
            const inner = $262.createRealm();
            const code = 'let x = 1, text = "a"; const step = 2; function next() { x += step; text += "."; return x + text; } () => next()';
            const otherNext = inner.evalScript(code);
            const kind = inner.evalScript('() => typeof onlyOuter');
            """);
        engine.Execute("let onlyOuter = 1; let x = 100, text = 'b'; const step = 10; function next() { x += step; text += '!'; return x + text; }");

        engine.Evaluate("[otherNext(), next(), otherNext(), next(), kind(), inner.evalScript('x'), x].join()").AsString()
            .Should().Be("3a.,110b!,5a..,120b!!,undefined,5,120");
        engine.Evaluate("try { inner.evalScript('let x = 2'); } catch (e) { e.name }").AsString().Should().Be("SyntaxError");
        engine.Evaluate("inner.evalScript('let onlyOuter = 5; onlyOuter') + onlyOuter + kind()").AsString().Should().Be("6number");
    }

    [Test]
    public void AModuleReadsTheBindingsOfTheScriptsBesideIt()
    {
        var engine = new Engine();
        engine.Execute("let shared = 1; const limit = 3; function current() { return shared; }");
        engine.Modules.Add("reader", "let calls = 0; export function run() { while (calls < limit) { calls++; shared += calls; } return shared + ',' + current(); }");

        engine.Modules.Import("reader").Get("run").Call().AsString().Should().Be("7,7");
        engine.Evaluate("shared").AsNumber().Should().Be(7);
    }

    [Test]
    public void AGeneratorAndAnAsyncFunctionKeepWritingToTheBinding()
    {
        var engine = new Engine();
        engine.Execute("""
            let total = 0, text = '';
            const step = 2;
            function* count() { for (let i = 0; i < 3; i++) { total += yield total; text += yield text; } }
            async function add() { for (let i = 0; i < 3; i++) { total += await step; text += await 'x'; } }
            """);

        engine.Execute("const counter = count(); for (let k = 0; k < 8; k++) { counter.next(k); total = total + 1; }");
        var expected = new Engine().Evaluate("""
            (function () {
                eval('');
                let total = 0, text = '';
                function* count() { for (let i = 0; i < 3; i++) { total += yield total; text += yield text; } }
                const counter = count(); for (let k = 0; k < 8; k++) { counter.next(k); total = total + 1; }
                return total + '/' + text;
            })()
            """).AsString();
        engine.Evaluate("total + '/' + text").AsString().Should().Be(expected);

        engine.Execute("total = 0; text = ''; add();");
        engine.Evaluate("total + '/' + text").AsString().Should().Be("6/xxx");
    }

#if NET
    /// <summary>
    /// A number that a function writes to a script's variable is stored as a number, as in a local, and not in an object.
    /// </summary>
    [TestCase("total = total + 1.5;", TestName = "{m}(assignment)")]
    [TestCase("total += 1.5;", TestName = "{m}(compound assignment)")]
    [TestCase("total++;", TestName = "{m}(update)")]
    [TestCase("if (total % 2 === 0) { total += step; } else { total = total + step; }", TestName = "{m}(comparison and constant)")]
    public void ANumberWrittenInALoopAllocatesNothing(string statement)
    {
        const int Iterations = 100_000;
        var engine = new Engine();
        engine.Execute($"let total = 5000.5; const step = 3; function run(n) {{ for (var i = 0; i < n; i++) {{ {statement} }} }}");
        engine.Invoke("run", 100);

        var before = GC.GetAllocatedBytesForCurrentThread();
        engine.Invoke("run", Iterations);
        var perIteration = (GC.GetAllocatedBytesForCurrentThread() - before) / (double) Iterations;

        perIteration.Should().BeLessThan(1);
    }
#endif
}
