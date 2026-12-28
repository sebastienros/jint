#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// The names that sloppy eval code declares, with <c>var</c> or as a function, must not meet a lexical declaration on
/// the way to the scope of its variables
/// (<a href="https://tc39.es/ecma262/#sec-evaldeclarationinstantiation">EvalDeclarationInstantiation</a>). Node gives
/// the same results, except where a comment says so.
/// </summary>
public class EvalFunctionNameConflictTests
{
    private const string Try = "try { RUN; 'accepted' } catch (e) { (e instanceof SyntaxError) + ' ' + e.message }";
    private const string Refused = "true Identifier 'x' has already been declared";

    [Test]
    public void AGlobalLexicalDeclarationRefusesTheNameOfAFunction(
        [Values("let x = 1;", "const x = 1;", "class x {}")] string declaration,
        [Values("eval", "(0, eval)")] string eval,
        [Values("function x() {}", "function* x() {}", "async function x() {}", "function y() {} function x() {}", "l: function x() {}", "var x", "var y, x")] string code)
    {
        var run = Try.Replace("RUN", $"{eval}('{code}')");

        // in a script of its own, and in the script that has the declaration
        var engine = new Engine();
        engine.Execute(declaration);
        engine.Evaluate(run).AsString().Should().Be(Refused);
        new Engine().Evaluate(declaration + run).AsString().Should().Be(Refused);
    }

    [TestCase("(function () { let x; { eval('function x() {}'); } })()")]
    [TestCase("(function () { { let x; eval('function x() {}'); } })()")]
    [TestCase("(function () { { let x; { eval('function x() {}'); } } })()")]
    [TestCase("(function () { { class x {} { eval('function x() {}'); } } })()")]
    [TestCase("(function () { for (let x of [1]) { eval('function x() {}'); } })()")]
    [TestCase("(function () { switch (1) { case 1: let x; eval('function x() {}'); } })()")]
    [TestCase("(function (x, y = eval('function x() {}')) {})()")]
    [TestCase("(function (y = eval('function x() {}'), x) {})()")]
    [TestCase("{ let x; eval('function x() {}'); }")]
    [TestCase("(function () { { let x; { eval('var x'); } } })()")]
    public void AnEnclosingLexicalDeclarationRefusesTheNameOfAFunction(string script)
    {
        new Engine().Evaluate(Try.Replace("RUN", script)).AsString().Should().Be(Refused);
    }

    [TestCase("(function () { eval('function x() {}'); return typeof x; })()", "function")]
    [TestCase("(function () { let z; { (0, eval)('function z() {}'); } return typeof globalThis.z; })()", "function")]
    [TestCase("(function () { var x = 1; eval('function x() {}'); return typeof x; })()", "function")]
    [TestCase("(function (x) { eval('function x() {}'); return typeof x; })(1)", "function")]
    [TestCase("(function () { with ({ x: 1 }) { eval('function x() {}'); } return typeof x; })()", "function")]
    [TestCase("(function () { try { throw 1; } catch (x) { eval('function x() {}'); } return typeof x; })()", "function")]
    // Annex B lets the scope of every catch clause pass; V8 refuses a destructured parameter.
    [TestCase("(function () { try { throw [1]; } catch ([x]) { eval('function x() {}'); } return typeof x; })()", "function")]
    // A strict eval declares in a scope of its own.
    [TestCase("eval('\"use strict\"; function x() {} typeof x')", "function")]
    [TestCase("(0, eval)('\"use strict\"; function x() {} typeof x')", "function")]
    [TestCase("(function () { 'use strict'; let x; { return eval('function x() {} typeof x'); } })()", "function")]
    [TestCase("eval('let x; function y() {} typeof x')", "undefined")]
    // The function of a block is only not copied to a variable; V8 refuses it.
    [TestCase("eval('{ function x() {} }'); typeof x", "number")]
    public void AFunctionThatMeetsNoLexicalDeclarationIsDeclared(string script, string expected)
    {
        var engine = new Engine();
        engine.Execute("let x = 1;");
        engine.Evaluate(script).AsString().Should().Be(expected);
        engine.Evaluate("x").Should().Be(1);
    }

    [TestCase("(function (y = eval('function arguments() {}')) {})()", "true Identifier 'arguments' has already been declared")]
    [TestCase("(function (y = eval('var arguments')) {})()", "true Identifier 'arguments' has already been declared")]
    [TestCase("((y = eval('function arguments() {}')) => {})()", "accepted")]
    public void AParameterCannotDeclareTheArgumentsOfItsFunction(string script, string expected)
    {
        // V8 accepts all three. Test262 has the form with var.
        new Engine().Evaluate(Try.Replace("RUN", script)).AsString().Should().Be(expected);
    }

    [Test]
    public void ARefusedEvalDeclaresNothing()
    {
        new Engine().Evaluate("""
            let x = 1;
            try { eval('var fresh = 1; function other() {} function x() {}'); } catch { }
            [typeof fresh, typeof other, typeof x].join()
            """).AsString().Should().Be("undefined,undefined,number");
    }
}
