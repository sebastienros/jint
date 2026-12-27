#nullable enable

using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// A parameter list with an initializer or a computed key runs in a scope that holds none of the body's
/// declarations. Jint keeps one scope for both where no script can tell, so each row here is a way to tell.
/// </summary>
public class ParameterExpressionScopeTests
{
    [Theory]
    // https://tc39.es/ecma262/#sec-functiondeclarationinstantiation
    // The arguments object exists for the parameter list whatever the body declares under the same name.
    [InlineData("function f(a = arguments.length) { let arguments = 'l'; return a + ',' + arguments } f()", "0,l")]
    [InlineData("function f(a, b = arguments.length) { const arguments = 'c'; return b + ',' + arguments } f(1)", "1,c")]
    [InlineData("function f(a = arguments.length) { function arguments() {} return a + ',' + typeof arguments } f()", "0,function")]
    [InlineData("function f(a, b = arguments[0]) { let arguments; return b } f('x')", "x")]
    [InlineData("function f({ [arguments.length]: a }) { let arguments; return a } f({ 1: 'one' })", "one")]
    [InlineData("function f(a = typeof arguments) { let arguments; return a } f()", "object")]
    [InlineData("function f(a = [...arguments]) { let arguments; return a.length } f()", "0")]
    // An arrow has none of its own: the name is the enclosing function's, whatever the arrow's body declares.
    [InlineData("function o() { return ((a = arguments.length) => { var arguments; return a })() } o(1, 2, 3)", "3")]
    // The body's vars and functions do not exist yet, so the name is the outer one.
    [InlineData("var x = 1; function f(a = x) { var x = 2; return a } f()", "1")]
    [InlineData("var x = 1; function f(a = x) { var x; return x + ',' + a } f()", "undefined,1")]
    [InlineData("var x = 'o'; function f(a = x) { function x() {} return a } f()", "o")]
    [InlineData("var x = 'o'; function f(a = x) { { function x() {} } return a } f()", "o")]
    [InlineData("var x = 'o'; function f(a = x) { if (true) { var x = 'i' } return a } f()", "o")]
    [InlineData("var x = 'o'; function f(a = x) { for (var x of []) {} return a } f()", "o")]
    [InlineData("var x = 'o'; function f(a = x) { var { y: x } = {}; return a } f()", "o")]
    [InlineData("var x = 'o'; function f(a = typeof x) { var x; return a } f()", "string")]
    [InlineData("var x = 'outer'; function f(a = x.length) { var x; return a } f()", "5")]
    [InlineData("var x = 1; function f(a = x + 1) { var x; return a } f()", "2")]
    [InlineData("var x = 1; function f(a = -x) { var x; return a } f()", "-1")]
    [InlineData("var x = 'o'; function f(a = `${x}!`) { var x; return a } f()", "o!")]
    [InlineData("var x = 'o'; function f(a = [x]) { var x; return a[0] } f()", "o")]
    [InlineData("var x = 'o'; function f(a = { x }) { var x; return a.x } f()", "o")]
    [InlineData("var x = 'o'; function f(a = { k: [x] }) { var x; return a.k[0] } f()", "o")]
    [InlineData("var x = 'o'; function f(a = [...x]) { var x; return a[0] } f()", "o")]
    [InlineData("var x = 'o'; function f(a = x ?? 'none') { var x; return a } f()", "o")]
    [InlineData("var x = { y: 'o' }; function f(a = x?.y) { var x; return a } f()", "o")]
    [InlineData("var x = true; function f(a = x ? 'then' : 'else') { var x; return a } f()", "then")]
    [InlineData("var x = 'o'; function f(a = (0, x)) { var x; return a } f()", "o")]
    [InlineData("var X = function () { this.v = 'o' }; function f(a = new X) { var X; return a.v } f()", "o")]
    [InlineData("var t = function (s) { return s[0] }; function f(a = t`o`) { var t; return a } f()", "o")]
    [InlineData("var x = 5; function f(a = x++) { var x = 10; return a + ',' + x } f() + ',' + x", "5,10,6")]
    [InlineData("globalThis.x = 1; function f(a = delete x) { var x; return a } f() + ',' + typeof x", "true,undefined")]
    [InlineData("var yield = 'o'; function f(a = yield) { var yield; return a } f()", "o")]
    // Computed keys and defaults inside patterns are parameter expressions too.
    [InlineData("var k = 'p'; function f({ [k]: a }) { var k = 'q'; return a } f({ p: 'P', q: 'Q' })", "P")]
    [InlineData("var k = 0; function f([{ [k]: a }]) { var k; return a } f([['z']])", "z")]
    [InlineData("var x = 'o'; function f({ p = x } = {}) { var x; return p } f()", "o")]
    [InlineData("var x = 'o'; function f([p = x] = []) { var x; return p } f()", "o")]
    [InlineData("var x = 'o'; function f(...[p = x]) { var x; return p } f()", "o")]
    [InlineData("var x = 'o'; function f({ p: { q = x } }) { var x; return q } f({ p: {} })", "o")]
    // What the parameter list leaves behind keeps the parameters' scope, not the body's.
    [InlineData("var x = 'o'; function f(a = class { p = x }) { let x = 'i'; return new a().p } f()", "o")]
    [InlineData("var x = 'o'; function f(a = class { p = x }) { var x = 'i'; return new a().p } f()", "o")]
    [InlineData("var x = 'o'; function f(a = class { static p = x }) { var x = 'i'; return a.p } f()", "o")]
    [InlineData("var B = class { v() { return 'o' } }; function f(a = class extends B {}) { var B; return new a().v() } f()", "o")]
    [InlineData("var x = 'o', p; function f({ [(p = () => x, 'k')]: a }) { var x = 'i'; return p() } f({})", "o")]
    // A body var named like a parameter starts as a copy of it.
    [InlineData("function f(x, a = class { p = x }) { var x = 'body'; return new a().p } f('param')", "param")]
    [InlineData("var p; function f(x, { [(p = () => x, 'k')]: a }) { var x = 'body'; return p() } f('param', {})", "param")]
    [InlineData("function f(x, a = x) { var x; return x + ',' + a } f('p')", "p,p")]
    [InlineData("function f(x, a = () => x) { var x = 'body'; return a() + ',' + x } f('p')", "p,body")]
    [InlineData("function f(a = () => r, ...r) { var r; return r.join() } f(1, 'p', 'q')", "p,q")]
    // A parameter is in its dead zone, whatever the body names a function.
    [InlineData("function f(a = x, x) { function x() {} } try { f(); 'no error' } catch (e) { e.constructor.name }", "ReferenceError")]
    // Every kind of function.
    [InlineData("var x = 'o'; var obj = { m(a = x) { var x; return a } }; obj.m()", "o")]
    [InlineData("var x = 'o'; var r; var obj = { set s(v = x) { var x; r = v } }; obj.s = undefined; r", "o")]
    [InlineData("var x = 'o'; class C { constructor(a = x) { var x; this.a = a } } new C().a", "o")]
    [InlineData("var x = 'o'; class C { static m(a = x) { var x; return a } } C.m()", "o")]
    [InlineData("var x = 'o'; class B {} class C extends B { constructor(a = x) { super(); var x; this.a = a } } new C().a", "o")]
    [InlineData("var x = 'o'; new Function('a = x', 'var x; return a')()", "o")]
    [InlineData("var x = 'o'; ((a = x) => { var x = 'i'; return a + ',' + x })()", "o,i")]
    public void TheParameterListDoesNotSeeTheBodysDeclarations(string script, string expected)
    {
        new Engine().Evaluate(script).ToString().Should().Be(expected);
    }

    [Theory]
    // https://tc39.es/ecma262/#sec-runtime-semantics-iteratorbindinginitialization
    // A parameter its own default names is in its dead zone only when that default is evaluated.
    [InlineData("((a = a) => a)", "1", "undefined")]
    [InlineData("(function (a = a) { return a })", "1", "undefined")]
    [InlineData("(function (a = a) { var a; return a })", "1", "undefined")]
    [InlineData("(({ a = a }) => a)", "{ a: 1 }", "{}")]
    [InlineData("(({ p: a = a }) => a)", "{ p: 1 }", "{}")]
    [InlineData("(function ({ a = a }) { return a })", "{ a: 1 }", "{}")]
    [InlineData("(([a = a]) => a)", "[1]", "[]")]
    [InlineData("(function ([a = a]) { return a })", "[1]", "[]")]
    [InlineData("(([a = a]) => a)", "new Set([1])", "new Set()")]
    [InlineData("((...[a = a]) => a)", "1", "")]
    public void AParameterNamedInItsOwnDefaultTakesAnArgument(string function, string given, string missing)
    {
        // The outer variable of the same name is what the default would find if the parameter did not hide it.
        var engine = new Engine();
        engine.Execute("var a = 'outer'");

        engine.Evaluate($"{function}({given})").Should().Be(1);

        var error = Invoking(() => engine.Evaluate($"{function}({missing})")).Should().ThrowExactly<JavaScriptException>().Which.Error;
        error.InstanceofOperator(engine.Intrinsics.ReferenceError).Should().BeTrue();
    }

    [Theory]
    // https://tc39.es/ecma262/#sec-functiondeclarationinstantiation
    // Every name of the parameter list is bound before the first default runs, the rest parameter's included.
    [InlineData("(function (a = r, ...r) { return a })()")]
    [InlineData("((a = r, ...r) => a)()")]
    [InlineData("(function ({ a = r }, ...r) { return a })({})")]
    [InlineData("(function (a = typeof r, ...r) { return a })()")]
    [InlineData("(function (a = (r = 1), ...r) { return r })()")]
    public void ADefaultThatReadsTheRestParameterIsInItsDeadZone(string script)
    {
        // The outer variable of the same name is what the default would find if the parameter did not hide it.
        var engine = new Engine();
        engine.Execute("var r = 'outer'");

        var error = Invoking(() => engine.Evaluate(script)).Should().ThrowExactly<JavaScriptException>().Which.Error;
        error.InstanceofOperator(engine.Intrinsics.ReferenceError).Should().BeTrue();
        engine.Evaluate("r").AsString().Should().Be("outer");
    }

    // https://tc39.es/ecma262/#sec-evaldeclarationinstantiation
    // A sloppy eval in the parameter list cannot declare a var named like a parameter.
    [Fact]
    public void AnEvalInADefaultCannotRedeclareTheRestParameter()
    {
        var engine = new Engine();

        var error = Invoking(() => engine.Evaluate("(function (a = eval('var r'), ...r) {})()")).Should().ThrowExactly<JavaScriptException>().Which.Error;
        error.InstanceofOperator(engine.Intrinsics.SyntaxError).Should().BeTrue();
    }

    [Theory]
    [InlineData("var x = 'o'; function* g(a = x) { var x = 'i'; yield a; yield x } [...g()].join()", "o,i")]
    [InlineData("function* g(a = arguments.length) { let arguments = 'l'; yield a; yield arguments } [...g()].join()", "0,l")]
    [InlineData("var x = 'o'; async function h(a = x) { var x = 'i'; await 0; return a + ',' + x } h()", "o,i")]
    [InlineData("async function h(a = arguments.length) { let arguments = 'l'; await 0; return a + ',' + arguments } h()", "0,l")]
    [InlineData("var x = 'o'; const h = async (a = x) => { var x = 'i'; await 0; return a + ',' + x }; h()", "o,i")]
    [InlineData("var x = 'o'; async function* g(a = x) { var x = 'i'; await 0; yield a; yield x } (async () => { const r = []; for await (const v of g()) r.push(v); return r.join() })()", "o,i")]
    // The body's scope has to still be its own after a suspension.
    [InlineData("function* g(x = 1) { yield 0; eval('var x'); yield x } const it = g(); it.next(); String(it.next().value)", "undefined")]
    [InlineData("async function h(x = 1) { await 0; eval('var x'); return String(x) } h()", "undefined")]
    public void GeneratorsAndAsyncFunctionsBindTheSameWay(string script, string expected)
    {
        new Engine().Evaluate(script).UnwrapIfPromise().ToString().Should().Be(expected);
    }

    [Theory]
    // https://tc39.es/ecma262/#sec-evaldeclarationinstantiation
    // The body's scope is not the parameters', so a sloppy eval redeclaring a parameter there makes a new binding,
    // however plain the initializer.
    [InlineData("function f(x = 1) { eval('var x'); return x } String(f())", "undefined")]
    [InlineData("function f(x = 1) { eval('var x'); return x } String(f(5))", "undefined")]
    [InlineData("function f(x, y = 1) { eval('var x'); return x } String(f('p'))", "undefined")]
    [InlineData("function f(x = 1) { eval('var x = 2'); delete x; return x } f()", "1")]
    [InlineData("function f(a = 1) { eval('var arguments'); return typeof arguments } f()", "undefined")]
    [InlineData("String(((x = 1) => { eval('var x'); return x })())", "undefined")]
    [InlineData("String(((x = 1) => (eval('var x'), x))())", "undefined")]
    [InlineData("function f({ ['x']: x }) { eval('var x'); return x } String(f({ x: 1 }))", "undefined")]
    // Without an initializer or a computed key there is one scope, and a strict eval declares nothing in it.
    // V8 answers "undefined" for the pattern row, separating the scopes for any non-simple list; the specification
    // does so only for one that holds an expression.
    [InlineData("function f(x) { eval('var x'); return x } f('kept')", "kept")]
    [InlineData("function f([x]) { eval('var x'); return x } f(['kept'])", "kept")]
    [InlineData("'use strict'; function f(x = 1) { eval('var x'); return x } f()", "1")]
    public void ADirectEvalInTheBodyDeclaresInTheBodysScope(string script, string expected)
    {
        new Engine().Evaluate(script).ToString().Should().Be(expected);
    }

    [Theory]
    [InlineData("function f(a = arguments.length) { let arguments = 'l'; return a } f()", "0")]
    [InlineData("var x = 'o'; function f(a = x) { var x = 'i'; return a } f()", "o")]
    public void TheDebuggerChangesNothing(string script, string expected)
    {
        var engine = new Engine(options => options.Debugger.Enabled = true);

        engine.Evaluate(script).ToString().Should().Be(expected);
    }

    [Fact]
    public void APreparedScriptBindsTheSameWayInEveryEngine()
    {
        var script = Engine.PrepareScript("var x = 'o'; function f(a = x) { var x = 'i'; return a + ',' + x } f()");

        new Engine().Evaluate(script).ToString().Should().Be("o,i");
        new Engine().Evaluate(script).ToString().Should().Be("o,i");
    }

    private const string Resource = "const log = []; const resource = { [Symbol.dispose]() { log.push('disposed') } };";

    [Theory]
    // https://tc39.es/ecma262/#sec-functiondeclarationinstantiation
    // A constructor whose parameters have a scope of their own registers its `using` in the body's.
    [InlineData("var x = 1; class C { constructor(a = x) { var x; using r = resource; log.push(a) } } new C(); log.join()")]
    [InlineData("class C { constructor(a = Number('1')) { using r = resource; log.push(a) } } new C(); log.join()")]
    [InlineData("class C { constructor(a = Number('1')) { using r = resource; { (function g(n) { if (n) g(n - 1) })(20) } log.push(a) } } new C(); log.join()")]
    [InlineData("function F(a = 1) { using r = resource; eval('log.push(a)') } new F(); log.join()")]
    [InlineData("function F() { using r = resource; eval('log.push(1)') } new F(); log.join()")]
    public void AConstructorDisposesWhatItsBodyRegistered(string script)
    {
        new Engine().Evaluate(Resource + script).ToString().Should().Be("1,disposed");
    }

    [Fact]
    public void AConstructorDisposesWhatItsBodyRegisteredUnderTheDebugger()
    {
        var engine = new Engine(options => options.Debugger.Enabled = true);

        engine.Evaluate(Resource + "class C { constructor() { using r = resource; log.push(1) } } new C(); log.join()")
            .ToString().Should().Be("1,disposed");
    }
}
