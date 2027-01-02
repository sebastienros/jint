#nullable enable

using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Debugger;

namespace Jint.Tests.Runtime;

/// <summary>
/// A function has a frame of its own also when no call expression called it: the callback of a built-in, a getter, a
/// conversion, a trap. The stack of an error, the trace that a host reads and the call stack of the debugger list the same.
/// </summary>
public class CallbackFrameTests
{
    /// <summary>
    /// The code, in which HIT is where an error is thrown or the debugger stops, and the functions from the innermost one.
    /// </summary>
    private static readonly string[][] _cases =
    [
        // callbacks, with and without an environment of their own
        ["[1].map(function cb(x) { HIT });", "cb < map"],
        ["[1].map(function cb() { HIT });", "cb < map"],
        ["[1].map(x => { HIT });", "(anonymous) < map"],
        ["[1].map(() => { HIT });", "(anonymous) < map"],
        ["function run() { [1].map(function cb(x) { HIT }); }\nrun();", "cb < map < run"],
        ["function run() { [1].map(function cb() { HIT }); }\nrun();", "cb < map < run"],
        ["function inner() { HIT }\nfunction cb() { [1].forEach(inner); }\n[1].map(cb);", "inner < forEach < cb < map"],
        ["function inner(x) { HIT }\nfunction cb(x) { [1].forEach(inner); }\n[1].map(cb);", "inner < forEach < cb < map"],
        ["function called() { HIT }\nfunction cb() { called(); }\n[1].map(cb);", "called < cb < map"],
        ["[2, 1].sort(function compare(a, b) { HIT });", "compare < sort"],
        ["[1, 2].reduce(function add(a, b) { HIT });", "add < reduce"],
        ["'a'.replace(/a/, function by() { HIT });", "by < replace"],
        ["Array.from([1], function make(x) { HIT });", "make < from"],
        ["new Map([[1, 1]]).forEach(function each() { HIT });", "each < forEach"],
        ["JSON.parse('[1]', function revive() { HIT });", "revive < parse"],
        ["JSON.stringify({ toJSON() { HIT } });", "toJSON < stringify"],
        ["new Promise(function executor() { HIT });", "executor < Promise", "swallowed"],

        // a function that is called with an own list of arguments
        ["function f() { HIT }\nf.call(null);", "f < call"],
        ["function f(a) { HIT }\nf.apply(null, [1]);", "f < apply"],
        ["function f(a) { HIT }\nReflect.apply(f, null, [1]);", "f < apply"],
        ["function f(a) { HIT }\nf.bind(null)();", "f < bound f"],
        ["function C(a) { HIT }\nReflect.construct(C, []);", "C < construct"],

        // operations
        ["const o = { get x() { HIT } };\nfunction reads() { return o.x; }\nreads();", "get x < reads"],
        ["const o = { set x(v) { HIT } };\nfunction writes() { o.x = 1; }\nwrites();", "set x < writes"],
        ["const o = { valueOf() { HIT } };\nfunction adds() { return o + 1; }\nadds();", "valueOf < adds"],
        ["const o = { toString() { HIT } };\nString(o);", "toString < String"],
        ["const o = { toString() { HIT } };\nfunction writes() { return `${o}`; }\nwrites();", "toString < writes"],
        ["const p = new Proxy({}, { get(t, k) { HIT } });\nfunction reads() { return p.x; }\nreads();", "get < reads"],
        ["const p = new Proxy({}, { has() { HIT } });\nfunction asks() { return 'x' in p; }\nasks();", "has < asks"],
        ["const i = { [Symbol.iterator]() { return this; }, next() { HIT } };\nfunction loops() { for (const x of i) { } }\nloops();", "next < loops"],
        ["let depth = 0;\nfunction f() { if (depth++ > 0) { HIT } return +{ valueOf: f }; }\nf();", "f < f"],
        ["let depth = 0;\nfunction f(a) { if (depth++ > 0) { HIT } return +{ valueOf: f }; }\nf();", "f < f"],

        // constructors
        ["class A { constructor() { HIT } }\nclass B extends A { constructor() { super(); } }\nnew B();", "A < B"],
        ["class A { constructor() { HIT } }\nclass B extends A { }\nclass C extends B { }\nnew C();", "A < C"],

        // code that is resumed in a callback, and a callback in code that is resumed
        ["function* g() { HIT }\n[1].map(function cb() { for (const x of g()) { } });", "g < cb < map"],
        ["function* g() { [1].map(function cb() { HIT }); }\nfunction loops() { for (const x of g()) { } }\nloops();", "cb < map < g < loops"],
        ["Promise.resolve().then(function job() { HIT });", "job", "swallowed"],
        ["Promise.resolve().then(function job() { [1].map(function cb() { HIT }); });", "cb < map < job", "swallowed"],
    ];

    private static IEnumerable<object[]> Cases() => _cases.Select(c => new object[] { c[0], c[1], c.Length > 2 });

    private static string NamesOf(string stack)
    {
        var lines = stack.Split('\n').Select(line => line.Trim()).ToArray();

        // the last line is the script
        return string.Join(" < ", lines.Take(lines.Length - 1).Select(line => line.Substring(3, line.LastIndexOf('(') - 4)));
    }

    [TestCaseSource(nameof(Cases))]
    public void TheStackOfAnErrorNamesTheFunction(string code, string expected, bool swallowed)
    {
        var engine = new Engine();
        var stacks = new List<string>();
        engine.SetValue("note", new Action<string>(stacks.Add));

        // Twice, for the second run to find the caches of the first. `new` is the throw of the script, the operator one of the engine.
        foreach (var failure in new[] { "throw new Error('x');", "1n + 1;", "[].reduce(null);", "{ const e = new Error('x'); note(e.stack); throw e; }" })
        {
            var script = "{ " + code.Replace("HIT", failure) + " }";
            for (var i = 0; i < 2; i++)
            {
                var thrown = Caught.Exception(() => engine.Evaluate(script, "a.js"));
                if (!swallowed)
                {
                    var exception = thrown.Should().BeOfType<JavaScriptException>().Subject;
                    var own = failure == "[].reduce(null);" ? "reduce < " + expected : expected;
                    NamesOf(exception.JavaScriptStackTrace!).Should().Be(own, failure);
                    NamesOf(exception.Error.Get("stack").AsString()).Should().Be(own, failure);
                }
            }
        }

        stacks.Should().HaveCount(2);
        stacks.Select(NamesOf).Should().AllBe(expected);
    }

    [TestCaseSource(nameof(Cases))]
    public void TheDebuggerListsTheFunction(string code, string expected, bool swallowed)
    {
        _ = swallowed;
        var engine = CreateDebuggedEngine();
        var stacks = new List<string>();
        engine.Debugger.Break += (_, info) =>
        {
            stacks.Add(string.Join(" < ", info.CallStack.Take(info.CallStack.Count - 1).Select(frame => frame.FunctionName)));
            return StepMode.None;
        };

        Caught.Exception(() => engine.Evaluate("{ " + code.Replace("HIT", "debugger;") + " }", "a.js"));

        stacks.Should().NotBeEmpty();
        stacks[0].Should().Be(expected);
    }

    [Test]
    public void ABuiltInThatAFunctionWithoutEnvironmentCallsIsInsideOfIt()
    {
        // The stack of calls holds only the built-in, in both cases.
        var engine = new Engine();
        string Stack(string script) => NamesOf(((JavaScriptException) Caught.Exception(() => engine.Evaluate(script, "a.js"))!).JavaScriptStackTrace!);

        Stack("({ get x() { return [].reduce(null); } }).x").Should().Be("reduce < get x");
        Stack("[1].map(() => 1n + 1)").Should().Be("(anonymous) < map");
    }

    [Test]
    public void EachFrameShowsWhereItIs()
    {
        var engine = new Engine();
        var thrown = (JavaScriptException) Caught.Exception(() => engine.Evaluate("""
            function run(list) {
              return list.map(x => 1n + x);
            }
            const o = {
              get x() { return run([1]); },
            };
            function reads() {
              const before = 1;
              return o.x;
            }
            reads();
            """, "a.js"))!;

        // A built-in is shown where it was called. Nothing keeps where `reads` used the getter: the trace
        // shows the getter instead, as it does for a function that the host called.
        thrown.JavaScriptStackTrace!.Split('\n').Select(line => line.Trim()).Should().Equal(
            "at (anonymous) (a.js:2:24)",
            "at map (a.js:2:15)",
            "at run (a.js:2:15)",
            "at get x (a.js:5:20)",
            "at reads (a.js:5:8)",
            "at a.js:11:1");
    }

    [Test]
    public void AHostFunctionInACallbackStartsAFrameOfItsOwn()
    {
        var engine = new Engine();
        engine.SetValue("host", new Func<string, JsValue>(script => engine.Evaluate(script, "inner.js")));

        var stack = engine.Evaluate("[1].map(function cb() { return host('[1].map(function other() { return new Error().stack; })[0]'); })[0]", "a.js").AsString();

        NamesOf(stack).Should().Be("other < map < delegate < cb < map");
    }

    [Test]
    public void ACallbackInTheInitializerOfAFieldHasAFrame()
    {
        var engine = new Engine();

        // the initializer itself is called like a function without a name
        NamesOf(engine.Evaluate("class B { x = [1].map(() => new Error().stack)[0]; } new B().x", "a.js").AsString()).Should().Be("(anonymous) < map < (anonymous) < B");
    }

    [Test]
    public void TheDebuggerEvaluatesInTheScopeOfEachFrame()
    {
        var engine = CreateDebuggedEngine();
        var results = new List<string>();
        engine.Debugger.Break += (_, info) =>
        {
            foreach (var frame in info.CallStack)
            {
                results.Add(frame.FunctionName + ": " + engine.Debugger.Evaluate("where + typeof own", frame).AsString());
            }

            return StepMode.None;
        };

        engine.Execute("""
            const where = 'script ';
            function run() {
              const where = 'run ';
              [1].map(function cb(own) { const where = 'cb '; debugger; });
            }
            run();
            """);

        // A built-in has no scope of its own, so its frame shows the one of its caller.
        results.Should().Equal("cb: cb number", "map: run undefined", "run: run undefined", "(anonymous): script undefined");
    }

    [TestCase("debugger;\n[1, 2].map(x =>\n  x + 1);\n'end';", StepMode.Over, new[] { 2, 4 })]
    [TestCase("[1].map(x => {\n  debugger;\n  x;\n  return x; });\n'end';", StepMode.Out, new[] { 5 })]
    [TestCase("const o = { get x() {\n  debugger;\n  return 1; } };\no.x;\n'end';", StepMode.Out, new[] { 5 })]
    [TestCase("function f() {\n  [1].map(x => {\n    debugger;\n    return x; });\n  'after';\n}\nf();", StepMode.Out, new[] { 5 })]
    public void SteppingOverAndOutOfACallback(string script, StepMode mode, int[] expected)
    {
        var engine = CreateDebuggedEngine();
        var lines = new List<int>();
        engine.Debugger.Break += (_, _) => mode;
        engine.Debugger.Step += (_, info) =>
        {
            lines.Add(info.Location.Start.Line);
            return mode;
        };

        engine.Execute(script);

        lines.Take(expected.Length).Should().Equal(expected);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ACallbackDoesNotCountAsACall(bool debug)
    {
        var engine = new Engine(options =>
        {
            options.Debugger.Enabled = debug;
            options.Constraints.MaxRecursionDepth = 1;
        });

        // `down` runs six times inside itself, and no call expression calls it.
        engine.Evaluate("let n = 5; const o = { valueOf: down }; function down() { return n-- > 0 ? +o + 1 : 0; } +o").AsNumber().Should().Be(5);
    }

    private static Engine CreateDebuggedEngine() => new(options =>
    {
        options.Debugger.Enabled = true;
        options.Debugger.StatementHandling = DebuggerStatementHandling.Script;
    });
}
