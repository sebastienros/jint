using Jint.Runtime.Interpreter;

namespace Jint.Tests.Runtime.Interpreter;

public class JintFunctionDefinitionTest
{
    [Theory]
    [InlineData("function f(_ = probeParams = function() { return 42; }) { }", true)]
    [InlineData("function* g(_ = probeParams = function() { return 42; }) { }", true)]
    [InlineData("function x(t = {}) {}", false)]
    [InlineData("function x(e, t = {}) {}", false)]
    [InlineData("function x([t, e]) { }", false)]
    // Stays in one scope: nothing here can tell.
    [InlineData("function f(a = 1, b = -1, c = 'c', d = [1], e = { g: 1 }, h = `t`) {}", false)]
    [InlineData("function f(a = b.c, d = e, g = h + i, j = k ? l : m, n = new O) { var x }", false)]
    [InlineData("function f(a, b = a) { let x; function y() {} }", false)]
    [InlineData("function f({ a = 1 } = {}) { var x }", false)]
    [InlineData("function f({ [k]: a }) { var x }", false)]
    [InlineData("function f(a = x.y, b = { y: 1 }) { var y }", false)]
    [InlineData("function f(a = new.target) { var target }", false)]
    [InlineData("function f(a = arguments.length) {}", false)]
    [InlineData("function f([a]) { eval('') }", false)]
    // Gets a scope of its own.
    [InlineData("function f(a = x) { var x }", true)]
    [InlineData("function f(a = x) { let x }", true)]
    [InlineData("function f(a = x) { function x() {} }", true)]
    [InlineData("function f(a = x) { { function x() {} } }", true)]
    [InlineData("function f(a = { x }) { var x }", true)]
    [InlineData("function f(a = b[x]) { var x }", true)]
    [InlineData("function f(a = arguments) { let arguments }", true)]
    [InlineData("function f({ [k]: a }) { var k }", true)]
    [InlineData("function f(a = class {}) {}", true)]
    [InlineData("function f(a = 1) { eval('') }", true)]
    [InlineData("function f(a = 1) { (() => eval(''))() }", true)]
    [InlineData("function f({ ['k']: a }) { eval('') }", true)]
    public void ShouldDetectParameterExpression(string functionCode, bool hasExpressions)
    {
        var parser = new Parser();
        var script = parser.ParseScript(functionCode);
        var function = (IFunction) script.Body.First();

        var state = JintFunctionDefinition.BuildState(function);
        state.HasParameterExpressions.Should().Be(hasExpressions);
    }

    [Theory]
    [InlineData("function g() { }", false)]
    [InlineData("function* g() { }", false)]
    [InlineData("async function g() { }", false)]
    [InlineData("() => { }", false)]
    [InlineData("async () => { }", false)]
    [InlineData("function g(a) { }", false)]
    [InlineData("function* g(a) { }", false)]
    [InlineData("async function g(a) { }", false)]
    [InlineData("(a) => { }", false)]
    [InlineData("async (a) => { }", false)]
    [InlineData("function g(a) { _ = arguments[0] }", false)]
    [InlineData("function* g(a) { _ = arguments[0] }", true)]
    [InlineData("async function g(a) { _ = arguments[0] }", true)]
    [InlineData("(a) => { _ = arguments[0] }", false)]
    [InlineData("async (a) => { _ = arguments[0] }", true)]
    public void ShouldIndicateArgumentsOwnershipIfNeeded(string functionCode, bool requiresOwnership)
    {
        var parser = new Parser();
        var script = parser.ParseScript(functionCode);
        Node statement = script.Body.First();
        var function = (IFunction) (
            statement is ExpressionStatement expr
                ? expr.Expression
                : statement
        );

        var state = JintFunctionDefinition.BuildState(function);
        state.RequiresInputArgumentsOwnership.Should().Be(requiresOwnership);
    }
}
