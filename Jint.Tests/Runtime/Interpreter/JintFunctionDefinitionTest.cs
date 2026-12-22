using Jint.Runtime.Interpreter;

namespace Jint.Tests.Runtime.Interpreter;

public class JintFunctionDefinitionTest
{
    [TestCase("function f(_ = probeParams = function() { return 42; }) { }", true)]
    [TestCase("function* g(_ = probeParams = function() { return 42; }) { }", true)]
    [TestCase("function x(t = {}) {}", false)]
    [TestCase("function x(e, t = {}) {}", false)]
    [TestCase("function x([t, e]) { }", false)]
    // Stays in one scope: nothing here can tell.
    [TestCase("function f(a = 1, b = -1, c = 'c', d = [1], e = { g: 1 }, h = `t`) {}", false)]
    [TestCase("function f(a = b.c, d = e, g = h + i, j = k ? l : m, n = new O) { var x }", false)]
    [TestCase("function f(a, b = a) { let x; function y() {} }", false)]
    [TestCase("function f({ a = 1 } = {}) { var x }", false)]
    [TestCase("function f({ [k]: a }) { var x }", false)]
    [TestCase("function f(a = x.y, b = { y: 1 }) { var y }", false)]
    [TestCase("function f(a = new.target) { var target }", false)]
    [TestCase("function f(a = arguments.length) {}", false)]
    [TestCase("function f([a]) { eval('') }", false)]
    // Gets a scope of its own.
    [TestCase("function f(a = x) { var x }", true)]
    [TestCase("function f(a = x) { let x }", true)]
    [TestCase("function f(a = x) { function x() {} }", true)]
    [TestCase("function f(a = x) { { function x() {} } }", true)]
    [TestCase("function f(a = { x }) { var x }", true)]
    [TestCase("function f(a = b[x]) { var x }", true)]
    [TestCase("function f(a = arguments) { let arguments }", true)]
    [TestCase("function f({ [k]: a }) { var k }", true)]
    [TestCase("function f(a = class {}) {}", true)]
    [TestCase("function f(a = 1) { eval('') }", true)]
    [TestCase("function f(a = 1) { (() => eval(''))() }", true)]
    [TestCase("function f({ ['k']: a }) { eval('') }", true)]
    public void ShouldDetectParameterExpression(string functionCode, bool hasExpressions)
    {
        var parser = new Parser();
        var script = parser.ParseScript(functionCode);
        var function = (IFunction) script.Body.First();

        var state = JintFunctionDefinition.BuildState(function);
        state.HasParameterExpressions.Should().Be(hasExpressions);
    }

    [TestCase("function g() { }", false)]
    [TestCase("function* g() { }", false)]
    [TestCase("async function g() { }", false)]
    [TestCase("() => { }", false)]
    [TestCase("async () => { }", false)]
    [TestCase("function g(a) { }", false)]
    [TestCase("function* g(a) { }", false)]
    [TestCase("async function g(a) { }", false)]
    [TestCase("(a) => { }", false)]
    [TestCase("async (a) => { }", false)]
    [TestCase("function g(a) { _ = arguments[0] }", false)]
    [TestCase("function* g(a) { _ = arguments[0] }", true)]
    [TestCase("async function g(a) { _ = arguments[0] }", true)]
    [TestCase("(a) => { _ = arguments[0] }", false)]
    [TestCase("async (a) => { _ = arguments[0] }", true)]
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
