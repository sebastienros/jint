#nullable enable

using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// The base of a member call that is itself a member access (<c>o.a.m()</c>, <c>f().x.c()</c>,
/// <c>arr[i].m()</c>) resolves through the member-read lane rather than a Reference, so the call site's
/// first step is the evaluation of an ordinary property access, not of a call.
///
/// <para>
/// Three things have to hold whichever lane serves the call. The base is evaluated <b>exactly once</b>, even
/// when the call then falls back to a Reference for an error or a primitive receiver
/// (https://tc39.es/ecma262/#sec-function-calls-runtime-semantics-evaluation, whose <c>ref</c> is evaluated a
/// single time and then both read and used for its this-value). <c>this</c> is the evaluated base
/// (https://tc39.es/ecma262/#sec-evaluatecall: a property Reference's this-value is its base). And reading a
/// property of <c>undefined</c> or <c>null</c> is a <c>TypeError</c>
/// (https://tc39.es/ecma262/#sec-getvalue) naming the property that could not be read, which is the member
/// access in the middle of the chain, not the call.
/// </para>
/// </summary>
public class ChainedMemberCallBaseTests
{
    // The message names the property the nullish value was asked for, the way every engine does: the base
    // `a` is undefined, so it is `b` that cannot be read. The same wording, and the same member, as Node.
    // The location is that property: `Location.Start.Column` is 0-based, the `:line:column` of a stack frame
    // 1-based, so `var a; a.b.c();` reports column 9 and a frame at 1:10. The Reference path this replaced said
    // "Cannot read property 'b' of undefined" instead.
    [TestCase("var a; a.b.c();", "Cannot read properties of undefined (reading 'b')", 1, 9)]
    [TestCase("var a = null; a.b.c();", "Cannot read properties of null (reading 'b')", 1, 16)]
    [TestCase("function f() {} f().x.c();", "Cannot read properties of undefined (reading 'x')", 1, 20)]
    [TestCase("var o = { a: undefined }; o.a.b.c();", "Cannot read properties of undefined (reading 'b')", 1, 30)]
    public void ANullishLinkInTheChainNamesThePropertyReadFromIt(string script, string message, int line, int column)
    {
        var engine = new Engine();

        var thrown = Caught.Exception(() => engine.Execute(script));

        var error = thrown.Should().BeOfType<JavaScriptException>().Which;
        error.Message.Should().Be(message);
        error.Error.Get("name").AsString().Should().Be("TypeError");
        error.Location.Start.Line.Should().Be(line);
        error.Location.Start.Column.Should().Be(column);
        error.GetJavaScriptErrorString().Should().Contain($"<anonymous>:{line}:{column + 1}");
    }

    // The base of the call is a getter, so every evaluation of it is observable. One call, one evaluation,
    // whatever the base turns out to be and whether or not the call can be made.
    [TestCase("o.a.m()", "1:ok")]
    [TestCase("o.s.toUpperCase()", "1:STR")]
    [TestCase("o.n.toFixed(1)", "1:5.0")]
    [TestCase("o.a.missing()", "1:TypeError")]
    [TestCase("o.s.missing()", "1:TypeError")]
    [TestCase("o.n.missing()", "1:TypeError")]
    [TestCase("o.u.toString()", "1:TypeError")]
    [TestCase("o.nothing.toString()", "1:TypeError")]
    [TestCase("o.arr[0].m()", "1:ok")]
    public void TheBaseOfAChainedCallIsEvaluatedExactlyOnce(string call, string expected)
    {
        var engine = new Engine();
        var result = engine.Evaluate($$"""
            var count = 0;
            var o = {
              get a() { count++; return { m() { return 'ok'; } }; },
              get s() { count++; return 'str'; },
              get n() { count++; return 5; },
              get u() { count++; return undefined; },
              get nothing() { count++; return null; },
              get arr() { count++; return [{ m() { return 'ok'; } }]; },
            };
            var result;
            try { result = {{call}}; } catch (e) { result = e.constructor.name; }
            count + ':' + result;
            """);

        result.AsString().Should().Be(expected);
    }

    // A call site that has been warmed caches the callee, so it is the second and later evaluations that
    // would reveal a base evaluated twice or skipped.
    [Test]
    public void AWarmedChainedCallSiteEvaluatesItsBaseOncePerCall()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            var count = 0;
            var o = { get a() { count++; return { m(x) { return x * 2; } }; } };
            function call(x) { return o.a.m(x); }
            var sum = 0;
            for (var i = 0; i < 5; i++) sum += call(i);
            count + ':' + sum;
            """);

        result.AsString().Should().Be("5:20");
    }

    [TestCase("o.a.m()", "o.a")]
    [TestCase("o.a.b.m()", "o.a.b")]
    [TestCase("o['a'].m()", "o.a")]
    [TestCase("arr[1].m()", "arr[1]")]
    [TestCase("get().m()", "get()")]
    [TestCase("o.a.m?.()", "o.a")]
    public void ThisInAChainedCallIsTheEvaluatedBase(string call, string receiver)
    {
        var engine = new Engine();
        var result = engine.Evaluate($$"""
            var m = function () { return this; };
            var inner = { m: m };
            var o = { a: { m: m, b: inner } };
            var arr = [{ m: m }, inner];
            function get() { return o.a; }
            var receiver = {{receiver}};
            {{call}} === receiver;
            """);

        result.AsBoolean().Should().BeTrue();
    }

    // A primitive base is not boxed for `this` in strict code and is in sloppy code, exactly as it is when the
    // callee is reached through a Reference.
    [Test]
    public void ThisInAChainedCallOnAPrimitiveBaseFollowsTheCalleesStrictness()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            Object.defineProperty(String.prototype, 'strictThis', { value: function () { 'use strict'; return this; }, configurable: true });
            Object.defineProperty(String.prototype, 'sloppyThis', { value: function () { return this; }, configurable: true });
            var o = { s: 'text' };
            [typeof o.s.strictThis(), typeof o.s.sloppyThis(), o.s.strictThis() === 'text', o.s.sloppyThis() instanceof String].join();
            """);

        result.AsString().Should().Be("string,object,true,true");
    }

    // A getter on the base's prototype runs once, with the evaluated base as its receiver, and the callee it
    // returns is called with that same receiver.
    [Test]
    public void ACalleeGetterOnTheChainedBaseSeesTheEvaluatedBaseAsItsReceiver()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            var seen = [];
            var proto = { get m() { seen.push(this); return function () { return this; }; } };
            var o = { a: Object.create(proto) };
            var returned = o.a.m();
            [seen.length, seen[0] === o.a, returned === o.a].join();
            """);

        result.AsString().Should().Be("1,true,true");
    }

    // The callee is read once and then refused (https://tc39.es/ecma262/#sec-evaluatecall): reporting the
    // TypeError must not read it again, which a getter would observe.
    [Test]
    public void ANonCallableCalleeGetterIsReadOnce()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            var n = 0, o = { get m() { n++; return 1; } };
            var error;
            try { o.m(); } catch (e) { error = e.constructor.name; }
            n + ':' + error;
            """);

        result.AsString().Should().Be("1:TypeError");
    }
}
