#nullable enable

using Jint.Native;
using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// https://tc39.es/ecma262/#sec-globaldeclarationinstantiation checks every name that a script declares before it creates
/// the first one.
/// </summary>
public class GlobalDeclarationInstantiationTests
{
    /// <summary>
    /// Steps 3 and 4 of https://tc39.es/ecma262/#sec-globaldeclarationinstantiation come before anything is created: a
    /// script that declares a name again is refused as a whole.
    /// </summary>
    [Theory]
    [InlineData("let x = 1;", "let x = 2;")]
    [InlineData("let x = 1;", "const x = 2;")]
    [InlineData("let x = 1;", "class x { }")]
    [InlineData("let x = 1;", "var x = 2;")]
    [InlineData("let x = 1;", "function x() { }")]
    [InlineData("const x = 1;", "let x = 2;")]
    [InlineData("const x = 1;", "var x;")]
    [InlineData("const x = 1;", "if (true) { var x; }")]
    [InlineData("class x { }", "let x = 2;")]
    [InlineData("class x { }", "function x() { }")]
    [InlineData("var x = 1;", "let x = 2;")]
    [InlineData("var x = 1;", "const x = 2;")]
    [InlineData("function x() { }", "class x { }")]
    [InlineData("let p1, p2, p3, p4, p5, p6, p7, p8, x = 1;", "let q1, q2, x = 2;")]
    public void AScriptThatDeclaresANameAgainIsRefusedAndLeavesNothing(string first, string second)
    {
        var engine = new Engine();
        engine.Execute(first);
        engine.Execute("function read() { return typeof x + (typeof x === 'number' ? x : ''); }");
        var before = engine.Evaluate("read()").AsString();
        var names = LexicalNames(engine);

        for (var round = 0; round < 2; round++)
        {
            Invoking(() => engine.Execute($"ran = true; let before = 1; const alsoBefore = 1; {second} let after = 1; var variable = 1; function declared() {{ }}"))
                .Should().ThrowExactly<JavaScriptException>().WithMessage("Identifier 'x' has already been declared")
                .Which.Error.Get("name").AsString().Should().Be("SyntaxError");
        }

        LexicalNames(engine).Should().Equal(names);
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
    [Theory]
    [InlineData("let x = 1; function undefined() { }", "SyntaxError")]
    [InlineData("var x; function undefined() { }", "SyntaxError")]
    [InlineData("function undefined() { } function x() { }", "SyntaxError")]
    [InlineData("function x() { } function undefined() { }", "SyntaxError")]
    [InlineData("let taken; function undefined() { }", "SyntaxError")]
    [InlineData("let y = 1; function undefined() { }", "TypeError")]
    [InlineData("let x = 1; var missing;", "SyntaxError", true)]
    [InlineData("var missing, x;", "SyntaxError", true)]
    [InlineData("var missing; function x() { }", "SyntaxError", true)]
    [InlineData("let y = 1; var missing;", "TypeError", true)]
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

        LexicalNames(engine).Should().Equal("x");
        engine.Evaluate("x + taken").AsNumber().Should().Be(2);
    }

    private static string[] LexicalNames(Engine engine) => engine.Realm.GlobalEnv._declarativeRecord.GetAllBindingNames();
}
