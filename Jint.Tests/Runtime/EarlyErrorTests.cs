#nullable enable

using Jint.Native;
using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// Early errors the parser decides, as a script or its host sees them. Every verdict was cross-checked against Node 26.
/// </summary>
public class EarlyErrorTests
{
    /// <summary>
    /// The body of a class static block is a function body: its function declarations are var-scoped, so they may share a
    /// name with a var or with one another (https://tc39.es/ecma262/#sec-static-semantics-toplevelvardeclarednames).
    /// </summary>
    [Theory]
    [InlineData("var a; function a() { return 1; } this.r = a();", 1)]
    [InlineData("function a() { return 1; } var a; this.r = a();", 1)]
    [InlineData("function a() { return 1; } function a() { return 2; } this.r = a();", 2)]
    public void AFunctionInAClassStaticBlockMayShareAName(string body, int expected)
    {
        new Engine().Evaluate("class C { static { " + body + " } } C.r").AsNumber().Should().Be(expected);
        new Engine().Evaluate("'use strict'; class C { static { " + body + " } } C.r").AsNumber().Should().Be(expected);
    }

    [Theory]
    [InlineData("let a; function a() {}")]
    [InlineData("{ function a() {} var a; }")]
    public void AFunctionInAClassStaticBlockStillConflictsWithALexicalName(string body)
    {
        ShouldBeASyntaxError("class C { static { " + body + " } }");
    }

    /// <summary>
    /// ContainsArguments looks through arrow functions, and a class static block may not contain <c>arguments</c>
    /// (https://tc39.es/ecma262/#sec-class-definitions-static-semantics-early-errors).
    /// </summary>
    [Theory]
    [InlineData("() => arguments")]
    [InlineData("() => () => arguments")]
    [InlineData("async () => arguments")]
    [InlineData("{ () => arguments }")]
    public void AnArrowFunctionInAClassStaticBlockMayNotNameArguments(string body)
    {
        ShouldBeASyntaxError("class C { static { " + body + " } }");
    }

    [Fact]
    public void AnOrdinaryFunctionInAClassStaticBlockHasItsOwnArguments()
    {
        new Engine().Evaluate("class C { static { this.r = (function () { return (() => arguments.length)(); })(1, 2); } } C.r")
            .AsNumber().Should().Be(2);
    }

    [Theory]
    [InlineData("var a, b; [...a, b = 1] = [];")]
    [InlineData("var a, b; [...a, b] = [];")]
    [InlineData("([...a, b = 1]) => 0;")]
    public void NothingFollowsTheRestElementOfAnAssignmentPattern(string script)
    {
        ShouldBeASyntaxError(script);
    }

    /// <summary>
    /// A function declaration where only a statement may stand is reported at its first token.
    /// </summary>
    [Theory]
    [InlineData("if (true)\n  async function f() {}")]
    [InlineData("while (false)\n  async function f() {}")]
    [InlineData("while (false)\n  function f() {}")]
    [InlineData("'use strict'; if (true)\n  function f() {}")]
    public void AFunctionDeclarationInStatementPositionIsReportedWhereItStarts(string script)
    {
        var exception = ShouldBeASyntaxError(script);
        exception.Location.Start.Line.Should().Be(2);
        exception.Location.Start.Column.Should().Be(2);
    }

    private static JavaScriptException ShouldBeASyntaxError(string script)
    {
        var engine = new Engine();
        var exception = Invoking(() => engine.Evaluate(script)).Should().ThrowExactly<JavaScriptException>().Which;
        exception.Error.AsObject().Get("name").AsString().Should().Be("SyntaxError");
        return exception;
    }
}
