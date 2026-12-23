using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// Plain assignment to slot-stored bindings takes a fast lane; these pin its parity with the
/// materialized AssignToIdentifier path: anonymous function/class naming, abrupt completions,
/// const/TDZ error ordering, and targets rewritten during right-hand side evaluation.
/// </summary>
public class PlainAssignmentTests
{
    [Fact]
    public void AnonymousFunctionAndClassGetAssignedName()
    {
        var engine = new Engine(static options => options.Strict());
        var result = engine.Evaluate("""
            function f() {
                var g = function () {};
                var C = class {};
                var named = function realName() {};
                var arrow = () => {};
                return [g.name, C.name, named.name, arrow.name].join('|');
            }
            f();
            """).AsString();

        result.Should().Be("g|C|realName|arrow");
    }

    [Fact]
    public void ValuePositionAndChainedAssignments()
    {
        var engine = new Engine(static options => options.Strict());
        var result = engine.Evaluate("""
            function f() {
                var a = 1, b, c;
                c = (b = a);
                return '' + b + c;
            }
            f();
            """).AsString();

        result.Should().Be("11");
    }

    [Fact]
    public void ThrowingRightHandSideDoesNotAssign()
    {
        var engine = new Engine(static options => options.Strict());
        var result = engine.Evaluate("""
            function f() {
                var a = 'initial';
                try { a = (function () { throw new Error('x'); })(); } catch (e) { }
                return a;
            }
            f();
            """).AsString();

        result.Should().Be("initial");
    }

    [Fact]
    public void RightHandSideRewritingTargetIsOverwritten()
    {
        var engine = new Engine(static options => options.Strict());
        var result = engine.Evaluate("function f() { var b = 0; b = (b = 5, 9); return b; } f();").AsNumber();

        result.Should().Be(9);
    }

    [Fact]
    public void ConstTargetThrowsTypeErrorAfterEvaluatingRightHandSide()
    {
        var engine = new Engine(static options => options.Strict());

        var ex = Invoking(() => engine.Execute("""
            function f() {
                const c = 1;
                var order = [];
                try { c = (order.push('rhs'), 2); } finally { globalThis.order = order.join(','); }
            }
            f();
            """)).Should().ThrowExactly<JavaScriptException>().Which;
        ex.Error.InstanceofOperator(engine.Intrinsics.TypeError).Should().BeTrue();
        engine.Evaluate("globalThis.order").AsString().Should().Be("rhs");
    }

    [Fact]
    public void AssignmentBeforeLetDeclarationThrowsReferenceError()
    {
        var engine = new Engine(static options => options.Strict());

        var ex = Invoking(() => engine.Execute("function f() { { x = 1; let x; } } f();")).Should().ThrowExactly<JavaScriptException>().Which;
        ex.Error.InstanceofOperator(engine.Intrinsics.ReferenceError).Should().BeTrue();
    }

    /// <summary>
    /// Assignment names an anonymous function whenever its target is an identifier reference, resolvable or not
    /// (https://tc39.es/ecma262/#sec-assignment-operators-runtime-semantics-evaluation, sebastienros/jint#4980).
    /// </summary>
    [Fact]
    public void AnAnonymousFunctionAssignedToAnUndeclaredNameIsNamed()
    {
        new Engine().Evaluate("""
            declared = undefined;
            declared = function () {};
            created = function () {};
            arrow = () => {};
            klass = class {};
            JSON.stringify([declared.name, created.name, arrow.name, klass.name]);
            """).AsString().Should().Be("""["declared","created","arrow","klass"]""");
    }

    // The definitions that are named.
    [Theory]
    [InlineData("f = function* () {}; f.name", "f")]
    [InlineData("f = async function () {}; f.name", "f")]
    [InlineData("f = async function* () {}; f.name", "f")]
    [InlineData("f = async () => {}; f.name", "f")]
    [InlineData("f = (function () {}); f.name", "f")]
    [InlineData("f = g = () => {}; f.name + ',' + g.name", "g,g")]
    [InlineData("arguments = () => {}; arguments.name", "arguments")]
    [InlineData("f = () => {}; JSON.stringify(Object.getOwnPropertyDescriptor(f, 'name'))", """{"value":"f","writable":false,"enumerable":false,"configurable":true}""")]
    // What keeps its own name, or none.
    [InlineData("f = function g() {}; f.name", "g")]
    [InlineData("f = class g {}; f.name", "g")]
    [InlineData("f = class { static name = 'own'; }; f.name", "own")]
    [InlineData("f = class { static name = ''; }; f.name", "")]
    [InlineData("f = (0, function () {}); f.name", "")]
    [InlineData("(f) = function () {}; f.name", "")]
    [InlineData("(f) = class { static x = this.name; }; f.x + f.name", "")]
    [InlineData("var o = {}; o.p = function () {}; o.p.name", "")]
    // Where the assignment runs.
    [InlineData("(function () { f = () => {}; return f.name; })()", "f")]
    [InlineData("(function () { eval('f = () => {}'); return f.name; })()", "f")]
    [InlineData("(0, eval)('f = () => {}'); f.name", "f")]
    [InlineData("with ({}) { f = () => {}; } f.name", "f")]
    [InlineData("for (f = () => {}; false;) ; f.name", "f")]
    [InlineData("var names = []; for (var i = 0; i < 3; i++) { delete globalThis.f; f = () => {}; names.push(f.name); } names.join()", "f,f,f")]
    [InlineData("function* g() { f = () => {}; yield; return f.name; } var it = g(); it.next(); it.next().value", "f")]
    public void OnlyAnAnonymousFunctionDefinitionTakesTheNameOfAnUndeclaredTarget(string source, string expected)
    {
        new Engine().Evaluate(source).AsString().Should().Be(expected);
    }

    [Fact]
    public void AClassAssignedToAnUndeclaredNameHasItsNameBeforeItsStaticElementsRun()
    {
        new Engine().Evaluate("""
            var log = [];
            K = class { static x = this.name; static { log.push(this.name); } };
            with ({}) { L = class { static { log.push(this.name); } }; }
            (function () { eval("M = class { static { log.push(this.name); } }"); })();
            [K.x, K.name, L.name, M.name, log].join();
            """).AsString().Should().Be("K,K,L,M,K,L,M");
    }

    /// <summary>
    /// The reference is resolved before the right-hand side and written after it, so strict code names the class,
    /// runs its static elements and only then throws. A global the right-hand side made does not change that.
    /// </summary>
    [Theory]
    [InlineData("K = class { static { log.push(this.name); } };", "K,ReferenceError:K,undefined")]
    [InlineData("K = class { static { log.push(this.name); globalThis.K = 1; } };", "K,ReferenceError:K,number")]
    [InlineData("K = function () {};", "ReferenceError:K,undefined")]
    public void StrictCodeEvaluatesTheNamedRightHandSideAndThenRefusesTheUndeclaredName(string assignment, string expected)
    {
        var engine = new Engine();

        engine.Execute("var log = [];");
        var ex = Invoking(() => engine.Execute("'use strict';\n" + assignment)).Should().ThrowExactly<JavaScriptException>().Which;

        ex.Location.Start.Line.Should().Be(2);
        ex.Location.Start.Column.Should().Be(0);
        ex.Location.End.Column.Should().Be(1, "the error points at the name");
        engine.SetValue("e", ex.Error);
        engine.Evaluate("log.push(e.name + ':' + e.message.split(' ')[0], typeof K); log.join();").AsString().Should().Be(expected);
    }

    [Theory]
    [InlineData("undeclared =\n  #CLASS#;")]
    [InlineData("[undeclared =\n  #CLASS#] = [];")]
    [InlineData("({ undeclared =\n  #CLASS# } = {});")]
    [InlineData("(function (parameter =\n  #CLASS#) {})();")]
    public void AClassThatCannotBeDefinedIsReportedWhereItStands(string source)
    {
        var ex = Invoking(() => new Engine().Execute(source.Replace("#CLASS#", "class extends 1 {}"))).Should().ThrowExactly<JavaScriptException>().Which;

        ex.Location.Start.Line.Should().Be(2);
        ex.Location.Start.Column.Should().Be(2);
    }

    /// <summary>
    /// Resolving the target asks each object environment once.
    /// </summary>
    [Fact]
    public void AnUndeclaredTargetOfAnAnonymousFunctionIsLookedUpOnce()
    {
        new Engine().Evaluate("""
            var log = [];
            with (new Proxy({}, { has(target, key) { log.push(key); return false; } })) { f = () => {}; }
            f.name + '|' + log.join();
            """).AsString().Should().Be("f|f");
    }
}
