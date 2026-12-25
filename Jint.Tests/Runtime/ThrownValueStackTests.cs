#nullable enable

using Jint.Native;
using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// A throw performs no operation on the value it throws
/// (https://tc39.es/ecma262/#sec-throw-statement-runtime-semantics-evaluation), and neither does carrying it out of
/// a function body, an <c>await</c> (https://tc39.es/ecma262/#await) or a generator
/// (https://tc39.es/ecma262/#sec-generatorresumeabrupt). Recording the call stack a host reads through
/// <see cref="JavaScriptException.JavaScriptStackTrace"/> is the engine's own bookkeeping, so it runs no proxy trap
/// and no <c>stack</c> getter, wherever on the value's prototype chain either sits (issue #4813).
/// </summary>
/// <remarks>
/// Node (V8) agrees on every row: each shape below, thrown out of each boundary below, is caught as itself with
/// nothing logged.
/// </remarks>
public class ThrownValueStackTests
{
    /// <summary>
    /// <c>traps</c> logs every proxy trap a walk of the value could reach; <c>intrinsicStack</c> is the
    /// <c>Error.prototype.stack</c> getter as the engine installed it, kept before any shape replaces it.
    /// </summary>
    private const string Prelude = """
        var log = [];
        var traps = {};
        ['has', 'get', 'getOwnPropertyDescriptor', 'getPrototypeOf', 'ownKeys', 'defineProperty', 'set',
         'deleteProperty', 'isExtensible', 'preventExtensions', 'setPrototypeOf'].forEach(function (name) {
            traps[name] = function (target, key) {
                log.push(arguments.length > 1 && typeof key !== 'object' ? name + ' ' + String(key) : name);
                return Reflect[name].apply(null, arguments);
            };
        });
        var intrinsicStack = Object.getOwnPropertyDescriptor(Error.prototype, 'stack').get;
        var outcome;
        function done(e) { outcome = (e === value) + ' ' + JSON.stringify(log); }
        """;

    private static readonly (string Name, string Script, bool IsError)[] Shapes =
    [
        ("a proxy over an object", "var value = new Proxy({}, traps);", false),
        ("a proxy over an error", "var value = new Proxy(new Error('proxied'), traps);", false),
        ("an object whose prototype is a proxy", "var value = Object.create(new Proxy({}, traps));", false),
        ("an error whose prototype chain holds a proxy", "class Derived extends Error {} Object.setPrototypeOf(Derived.prototype, new Proxy(Error.prototype, traps)); var value = new Derived('derived');", true),
        ("an object with a stack getter", "var value = { get stack() { log.push('get stack'); return 'from getter'; } };", false),
        ("an object with a stack getter that throws", "var value = { get stack() { log.push('get stack'); throw new Error('from getter'); } };", false),
        ("an error with an own stack getter", "var value = Object.defineProperty(new Error('own'), 'stack', { get: function () { log.push('get stack'); return 'from getter'; } });", true),
        ("an error whose class has a stack getter", "class WithStack extends Error { get stack() { log.push('get stack'); return 'from getter'; } } var value = new WithStack('inherited');", true),
        ("an error under a replaced Error.prototype.stack", "Object.defineProperty(Error.prototype, 'stack', { get: function () { log.push('get stack'); return 'from getter'; }, configurable: true }); var value = new Error('replaced');", true),
        ("a non-error under a replaced Error.prototype.stack", "Object.defineProperty(Error.prototype, 'stack', { get: function () { log.push('get stack'); return 'from getter'; }, configurable: true }); var value = Object.create(Error.prototype);", false),
    ];

    /// <summary>
    /// Each boundary a throw can leave, written so that <c>done</c> sees what was caught. The asynchronous ones
    /// settle when <see cref="Engine.Execute(string, string?)"/> drains the event loop.
    /// </summary>
    private static readonly (string Name, string Script)[] Boundaries =
    [
        ("a function body", "function thrower(v) { throw v; } log.length = 0; try { thrower(value); } catch (e) { done(e); }"),
        ("an async function body", "async function thrower(v) { throw v; } log.length = 0; thrower(value).then(null, done);"),
        ("an await", "async function awaiter(v) { await Promise.reject(v); } log.length = 0; awaiter(value).then(null, done);"),
        ("a generator body", "function* generator(v) { throw v; } log.length = 0; try { generator(value).next(); } catch (e) { done(e); }"),
        ("a generator resumed by throw", "function* generator() { yield 1; } var g = generator(); g.next(); log.length = 0; try { g.throw(value); } catch (e) { done(e); }"),
        ("an async generator body", "async function* generator(v) { throw v; } log.length = 0; generator(value).next().then(null, done);"),
    ];

    public static TestCases<string, string> ShapesThroughEveryBoundary
    {
        get
        {
            var rows = new TestCases<string, string>();
            foreach (var shape in Shapes)
            {
                foreach (var boundary in Boundaries)
                {
                    rows.Add(shape.Name, boundary.Name);
                }
            }

            return rows;
        }
    }

    public static TestCases<string, string> ShapesThroughHostBoundaries
    {
        get
        {
            var rows = new TestCases<string, string>();
            foreach (var shape in Shapes)
            {
                rows.Add(shape.Name, "function");
                rows.Add(shape.Name, "generator");
            }

            return rows;
        }
    }

    private static Engine EngineWith(string shape)
    {
        var engine = new Engine();
        engine.Execute(Prelude, "prelude.js");
        engine.Execute(Array.Find(Shapes, s => s.Name == shape).Script, "shape.js");
        return engine;
    }

    [TestCaseSource(nameof(ShapesThroughEveryBoundary))]
    public void AThrowRunsNoTrapAndNoGetterAndIsCaughtAsItself(string shape, string boundary)
    {
        var engine = EngineWith(shape);

        engine.Execute(Array.Find(Boundaries, b => b.Name == boundary).Script, "boundary.js");

        engine.Evaluate("String(outcome)").AsString().Should().Be("true []");
    }

    /// <summary>
    /// What the host catches is the value thrown, and the stack it reads is the one no script produced: an
    /// error's own (its <c>[[ErrorData]]</c>, from where it was constructed, which is what the engine's
    /// <c>stack</c> getter answers) and, for anything else, the one recorded where it was thrown — the same an
    /// ordinary object thrown from the same place gets.
    /// </summary>
    [TestCaseSource(nameof(ShapesThroughHostBoundaries))]
    public void TheHostCatchesTheValueWithAStackNoScriptProduced(string shape, string boundary)
    {
        const string Lib = "function thrower(v) { throw v; } function* generator(v) { throw v; }";
        var call = boundary == "function" ? "thrower(value);" : "generator(value).next();";
        var isError = Array.Find(Shapes, s => s.Name == shape).IsError;

        var engine = EngineWith(shape);
        engine.Execute(Lib, "lib.js");
        engine.Execute("log.length = 0;");

        var exception = Invoking(() => engine.Execute(call, "main.js")).Should().ThrowExactly<JavaScriptException>().Which;

        // Compared by reference: an assertion failure would render the value, and rendering a proxy runs its traps.
        ReferenceEquals(exception.Error, engine.GetValue("value")).Should().BeTrue();
        engine.Evaluate("JSON.stringify(log)").AsString().Should().Be("[]");

        if (isError)
        {
            exception.JavaScriptStackTrace.Should().Be(engine.Evaluate("intrinsicStack.call(value)").AsString())
                .And.Contain("shape.js")
                .And.NotContain("lib.js");
        }
        else
        {
            var ordinary = new Engine();
            ordinary.Execute("var value = { a: 1 };", "shape.js");
            ordinary.Execute(Lib, "lib.js");
            var expected = Invoking(() => ordinary.Execute(call, "main.js")).Should().ThrowExactly<JavaScriptException>().Which.JavaScriptStackTrace;

            exception.JavaScriptStackTrace.Should().Be(expected).And.Contain("lib.js");
        }

        // Reading the stack ran nothing either.
        engine.Evaluate("JSON.stringify(log)").AsString().Should().Be("[]");
    }

    /// <summary>
    /// A <c>stack</c> that data properties alone decide is still the stack the host reads: an own or inherited
    /// string, and the own string the <c>Error.prototype.stack</c> setter or <c>defineProperty</c> leaves on an error.
    /// </summary>
    [TestCase("throw { stack: 'own string' };", "own string")]
    [TestCase("throw Object.create({ stack: 'inherited string' });", "inherited string")]
    [TestCase("var e = new Error('x'); e.stack = 'assigned'; throw e;", "assigned")]
    [TestCase("throw Object.defineProperty(new Error('x'), 'stack', { value: 'defined' });", "defined")]
    public void AStringStackInADataPropertyIsTheStackTheHostReads(string throwStatement, string expected)
    {
        foreach (var throughAFunction in new[] { false, true })
        {
            var engine = new Engine();
            var script = throughAFunction ? "function thrower() { " + throwStatement + " } thrower();" : throwStatement;

            var exception = Invoking(() => engine.Execute(script)).Should().ThrowExactly<JavaScriptException>().Which;

            exception.JavaScriptStackTrace.Should().Be(expected);
        }
    }

    /// <summary>
    /// A proxy takes the engine's side table like any other object that is not an error, so it still reaches the
    /// host with the frames from where it was thrown, through every body it leaves, and gains nothing on the way.
    /// </summary>
    [Test]
    public void AThrownProxyKeepsItsInnermostStackThroughTwoFunctions()
    {
        var engine = new Engine();
        engine.Execute(Prelude, "prelude.js");
        engine.Execute("""
            var value = new Proxy({}, traps);
            function inner() { throw value; }
            function outer() { inner(); }
            """, "lib.js");

        var exception = Invoking(() => engine.Execute("outer();", "main.js")).Should().ThrowExactly<JavaScriptException>().Which;

        exception.JavaScriptStackTrace!.Replace("\r\n", "\n").Should().Be("""
                at inner (lib.js:2:26)
                at outer (lib.js:3:20)
                at main.js:1:1
            """.Replace("\r\n", "\n"));
        engine.Evaluate("JSON.stringify(log)").AsString().Should().Be("[]");
    }

    /// <summary>
    /// Leaving a getter uncalled leaves the error's <c>[[ErrorData]]</c> as it was: a subclass whose <c>stack</c>
    /// builds on <c>super.stack</c> reads where the error was constructed, after the throw as before it.
    /// </summary>
    [Test]
    public void AStackGetterBuildingOnSuperStillReadsWhereTheErrorWasConstructed()
    {
        var engine = new Engine();
        engine.Execute("""
            var ran = 0;
            class Prefixed extends Error { get stack() { ran++; return 'prefixed ' + super.stack; } }
            function make() { return new Prefixed('x'); }
            function thrower(e) { throw e; }
            """, "lib.js");

        var stack = engine.Evaluate("""
            var error = make();
            try { thrower(error); } catch (e) { e.stack; }
            """, "main.js").AsString();

        stack.Should().StartWith("prefixed ").And.Contain("at make (lib.js:3:").And.NotContain("thrower");
        engine.Evaluate("ran").AsNumber().Should().Be(1);
    }

#if NET8_0_OR_GREATER
    /// <summary>
    /// A <c>DOMException</c> carries its <c>stack</c> as an own data property that renders on first read, which
    /// is the engine's code, so the host reads it as before.
    /// </summary>
    [Test]
    public void ADomExceptionKeepsItsOwnStack()
    {
        var engine = new Engine(options => options.UseWebApis());
        engine.Execute("function make() { return new DOMException('aborted', 'AbortError'); } var value = make();", "lib.js");

        var exception = Invoking(() => engine.Execute("function thrower() { throw value; } thrower();", "main.js"))
            .Should().ThrowExactly<JavaScriptException>().Which;

        exception.JavaScriptStackTrace.Should().Be(engine.Evaluate("value.stack").AsString()).And.Contain("at make (lib.js:1:");
    }
#endif
}
