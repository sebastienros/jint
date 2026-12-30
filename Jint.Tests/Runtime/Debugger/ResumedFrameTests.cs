#nullable enable

using Jint.Runtime.Debugger;

namespace Jint.Tests.Runtime.Debugger;

/// <summary>
/// A generator or async function that runs again after a suspension has a frame, as in Node.js, although the call that
/// created it has returned.
/// </summary>
public class ResumedFrameTests
{
    // The expected frames are those of Node.js 26, which does not list the built-ins next(), return() and throw().
    private const string Library = """
        function* g() {
          try { debugger; yield 1; debugger; yield 2; }
          catch (e) { debugger; }
          finally { debugger; }
        }
        function first(i) { i.next(); return i; }
        function again(i) { i.next(); return i; }
        function returns(i) { i.return(5); }
        function throws(i) { i.throw(new Error('t')); }
        function* outer() {
          yield* g();
        }
        async function a() {
          debugger; await null; debugger;
          await inner(); debugger;
        }
        async function inner() { await null; debugger; }
        async function* ag() {
          try { debugger; await null; debugger; yield 1; debugger; }
          finally { debugger; }
        }
        async function* agOuter() {
          yield* ag();
        }

        """;

    [TestCase("first(g());", "g:2 < first:6")]
    [TestCase("again(first(g()));", "g:2 < first:6", "g:2 < again:7")]
    [TestCase("returns(first(g()));", "g:2 < first:6", "g:4 < returns:8")]
    [TestCase("throws(first(g()));", "g:2 < first:6", "g:3 < throws:9", "g:4 < throws:9")]
    [TestCase("again(first(outer()));", "g:2 < outer:11 < first:6", "g:2 < outer:11 < again:7")]
    [TestCase("returns(first(outer()));", "g:2 < outer:11 < first:6", "g:4 < outer:11 < returns:8")]
    [TestCase("throws(first(outer()));", "g:2 < outer:11 < first:6", "g:3 < outer:11 < throws:9", "g:4 < outer:11 < throws:9")]
    [TestCase("function loops() {\n for (const x of g()) { }\n}\nloops();", "g:2 < loops:26", "g:2 < loops:26", "g:4 < loops:26")]
    [TestCase("function spreads() {\n return [...g()];\n}\nspreads();", "g:2 < spreads:26", "g:2 < spreads:26", "g:4 < spreads:26")]
    [TestCase("function takes() {\n const [x] = g();\n}\ntakes();", "g:2 < takes:26", "g:4 < takes:26")]
    [TestCase("function makes() { p(); }\nfunction* p(q = (() => { debugger; })()) { }\nmakes();", "(anonymous):26 < p:26 < makes:25")]
    [TestCase("function calls() { a(); }\ncalls();", "a:14 < calls:25", "a:14", "inner:17", "a:15")]
    [TestCase("first(ag());", "ag:19 < first:6", "ag:19")]
    [TestCase("function twice(i) { i.next(); i.return(1); }\ntwice(ag());", "ag:19 < twice:25", "ag:19", "ag:20")]
    [TestCase("first(agOuter());", "ag:19 < agOuter:23 < first:6", "ag:19")]
    [TestCase("(async function drives() { for await (const x of ag()) {\n} })();", "ag:19 < drives:25", "ag:19", "ag:19 < drives:25", "ag:20 < drives:25")]
    public void ListsTheResumedFunctionAndItsCaller(string code, params string[] expected)
    {
        var engine = CreateEngine();
        var pauses = new List<string>();
        engine.Debugger.Break += (_, info) =>
        {
            // the last frame is the one of the script, which Node.js does not have in a job
            pauses.Add(string.Join(" < ", info.CallStack
                .Take(info.CallStack.Count - 1)
                .Where(frame => frame.FunctionName is not ("next" or "return" or "throw"))
                .Select(frame => $"{frame.FunctionName}:{frame.Location.Start.Line}")));
            return StepMode.None;
        };

        engine.Execute(Library + code);

        pauses.Should().Equal(expected);
    }

    [Test]
    public void EvaluatesInTheFrameOfTheCaller()
    {
        var engine = CreateEngine();
        var results = new List<string>();
        engine.Debugger.Break += (_, info) =>
        {
            foreach (var frame in info.CallStack)
            {
                results.Add(engine.Debugger.Evaluate("where + typeof own", frame).AsString());
            }

            return StepMode.None;
        };

        engine.Execute("""
            const where = 'script ';
            function* g() { const where = 'g ', own = 1; yield; debugger; }
            function caller() { const where = 'caller '; for (const x of g()) { } }
            caller();
            """);

        results.Should().Equal("g number", "caller undefined", "script undefined");
    }

    [Test]
    public void StepOverALoopDoesNotStopInTheGenerator()
    {
        Step("function* g() {\n yield 1;\n yield 2;\n}\ndebugger;\nfor (const x of g()) {\n x;\n}\n'end';", StepMode.Over)
            .Should().Equal(6, 6, 7, 6, 7, 9);
    }

    [Test]
    public void StepOutOfAGeneratorStopsInTheLoop()
    {
        Step("function* g() {\n debugger;\n yield 1;\n yield 2;\n}\nfor (const x of g()) {\n x;\n}\n'end';", StepMode.Out)
            .First().Should().Be(6);
    }

    [Test]
    public void StepOverAnAwaitStopsAfterIt()
    {
        Step("async function a() {\n debugger;\n await null;\n 1;\n}\na();", StepMode.Over)
            .Should().Contain(4);
    }

    /// <summary>
    /// A limit on recursion counts calls, with and without a debugger.
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public void AResumedFunctionDoesNotCountAsACall(bool debug)
    {
        var engine = new Engine(options =>
        {
            options.Debugger.Enabled = debug;
            options.Constraints.MaxRecursionDepth = 1;
        });

        engine.Evaluate("function* walk(n) { yield n; if (n > 0) yield* walk(n - 1); } [...walk(5)].join('')")
            .AsString().Should().Be("543210");
    }

    private static Engine CreateEngine() => new(options =>
    {
        options.Debugger.Enabled = true;
        options.Debugger.StatementHandling = DebuggerStatementHandling.Script;
    });

    /// <summary>
    /// The lines of the steps after the first <c>debugger</c> statement.
    /// </summary>
    private static List<int> Step(string script, StepMode mode)
    {
        var engine = CreateEngine();
        var lines = new List<int>();
        engine.Debugger.Break += (_, _) => mode;
        engine.Debugger.Step += (_, info) =>
        {
            lines.Add(info.Location.Start.Line);
            return mode;
        };

        engine.Execute(script);
        return lines;
    }
}
