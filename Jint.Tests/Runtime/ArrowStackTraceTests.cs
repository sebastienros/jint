#nullable enable

using Jint.Native;
using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// An error raised in an arrow function whose body is an expression belongs to the arrow, as it does when the body is a
/// block with one return. Each script here runs in both forms, with the expression at the same place in the source, so what
/// the script and the host see has to be equal.
/// </summary>
public class ArrowStackTraceTests
{
    private static readonly string[] _failures =
    [
        "a + 1n",
        "a.missing.b",
        "a.missing()",
        "notThere",
        "(1).toFixed(a + 200)",
        "[].reduce((x, y) => x)",
        "JSON.parse('{')",
        "null[a]",
        "inner(a)",
        "1 + inner(a)",
        "hostFails()",
        "[a].map(hostFails)",
        "[a].map(x => hostFails())",
    ];

    private static readonly string[] _parameters =
    [
        "(a)",
        "(a, b = 1)",
        "(a, ...rest)",
        "({ constructor: c }, a = 1)",
    ];

    private static readonly string[] _callers =
    [
        "f(1)",
        "[1].map(f)",
        "[1, 2].reduce(f)",
        "[1, 2].sort(f)",
        "'1'.replace(/1/, f)",
        "f.call(null, 1)",
        "Reflect.apply(f, null, [1])",
        "new Map([[1, 1]]).forEach(f)",
        "Array.from([1], f)",
        "({ get x() { return f(1); } }).x",
        "[1].map(x => f(x))",
    ];

    private static IEnumerable<object[]> ScriptCases()
    {
        foreach (var failure in _failures)
        {
            foreach (var parameters in _parameters)
            {
                yield return [failure, parameters];
            }
        }
    }

    private static string Source(string parameters, string body, bool block, string prefix = "")
    {
        var written = block ? "{ return " + body + "; }" : "         " + body + "   ";
        return $$"""
            const inner = a => { return a.missing.b; };
            var f = {{prefix}}{{parameters}} => {{written}};
            function run(g) {
              return g();
            }
            """;
    }

    /// <summary>
    /// What a block body makes of an error, for an expression body to be compared with. An error that does not say where it
    /// was raised is located at the statement, which is the expression when there is no statement.
    /// </summary>
    private static string AtExpression(string outcome, string source, string body)
    {
        var line = source.Split('\n')[1];
        var start = line.IndexOf("return ", StringComparison.Ordinal);
        var end = start + "return ".Length + body.Length;
        return outcome.Replace($"[2,{start}..{end + 1})", $"[2,{start + "return ".Length}..{end})");
    }

    private static Engine CreateEngine(string source, Action<Options>? configure = null)
    {
        var engine = new Engine(options => configure?.Invoke(options));
        engine.SetValue("hostFails", new Action(static () => throw new InvalidOperationException("host")));
        engine.Execute(source, "a.js");
        return engine;
    }

    private static string Describe(Action action)
    {
        switch (Caught.Exception(action))
        {
            case JavaScriptException e:
                return $"{e.Message} at {e.Location}\n{e.JavaScriptStackTrace}\n{(e.Error.IsObject() ? e.Error.Get("stack") : "")}";
            case InvalidOperationException e:
                JintException.TryGetJavaScriptLocation(e, out var location);
                return $"{e.Message} at {location}\n{e.Data[JintExceptionDataKeys.CallStack]}";
            case var other:
                return $"unexpected: {other}";
        }
    }

    /// <summary>Each caller twice, for the second run to find the handlers and the caches of the first.</summary>
    private static List<string> Outcomes(string source, Action<Options>? configure = null)
    {
        var engine = CreateEngine(source, configure);
        var outcomes = new List<string>();
        for (var i = 0; i < 2; i++)
        {
            foreach (var caller in _callers)
            {
                outcomes.Add(caller + ": " + Describe(() => engine.Evaluate("run(() => { return " + caller + "; })", "b.js")));
            }

            outcomes.Add("Invoke: " + Describe(() => engine.Invoke("f", 1)));
            outcomes.Add("Call: " + Describe(() => engine.Call(engine.Evaluate("f"), JsNumber.Create(1))));
        }

        return outcomes;
    }

    [TestCaseSource(nameof(ScriptCases))]
    public void AnErrorInAnExpressionBodyIsReportedAsInABlockBody(string failure, string parameters)
    {
        var block = Source(parameters, failure, block: true);
        var expected = Outcomes(block).Select(outcome => AtExpression(outcome, block, failure));

        Outcomes(Source(parameters, failure, block: false)).Should().Equal(expected);
    }

    [TestCaseSource(nameof(_failures))]
    public void TheDebuggerIsToldOfAnErrorInAnExpressionBodyAsInABlockBody(string failure)
    {
        List<string> Run(bool block)
        {
            var reports = new List<string>();
            var engine = CreateEngine(Source("(a)", failure, block), o => o.Debugger.Enabled = true);
            engine.Debugger.ExceptionThrown += (_, e) => reports.Add($"{e.ThrownValue} at {e.Location}");
            foreach (var caller in _callers)
            {
                reports.Add(caller + ": " + Describe(() => engine.Evaluate("run(() => { return " + caller + "; })", "b.js")));
            }

            reports.Add("Invoke: " + Describe(() => engine.Invoke("f", 1)));
            return reports;
        }

        var source = Source("(a)", failure, block: true);
        Run(block: false).Should().Equal(Run(block: true).Select(report => AtExpression(report, source, failure)));
    }

    private static readonly string[] _asyncFailures =
    [
        "a + 1n",
        "a.missing.b",
        "JSON.parse('{')",
        "(1).toFixed(a + 200)",
        "inner(a)",
        "(await a) + 1n",
        "(await a).missing.b",
        "JSON.parse(await '{')",
        "inner(await a)",
        "[await a, await inner(a)]",
    ];

    [TestCaseSource(nameof(_asyncFailures))]
    public void AnErrorInAnAsyncExpressionBodyIsReportedAsInABlockBody(string failure)
    {
        string Run(bool block) => CreateEngine(Source("(a)", failure, block, "async "))
            .Evaluate("run(() => { return f(1).then(() => 'no error', e => e.stack); })", "b.js")
            .UnwrapIfPromise(TestBudgets.WedgeCeiling).ToString();

        Run(block: false).Should().Be(Run(block: true)).And.Contain("at f (a.js:2:");
    }

    [TestCaseSource(nameof(_asyncFailures))]
    public void TheDebuggerIsToldOnceOfAnErrorInAnAsyncExpressionBody(string failure)
    {
        List<string> Run(bool block)
        {
            var reports = new List<string>();
            var engine = CreateEngine(Source("(a)", failure, block, "async "), o => o.Debugger.Enabled = true);
            engine.Debugger.ExceptionThrown += (_, e) => reports.Add($"{e.ThrownValue} at {e.Location} in {e.CallStack[0].FunctionName}");
            engine.Evaluate("run(() => { return f(1).then(() => 'no error', e => 'rejected'); })", "b.js")
                .UnwrapIfPromise(TestBudgets.WedgeCeiling).ToString().Should().Be("rejected");
            return reports;
        }

        var source = Source("(a)", failure, block: true, "async ");
        var reports = Run(block: false);

        reports.Should().ContainSingle();
        reports.Should().Equal(Run(block: true).Select(report => AtExpression(report, source, failure)));
    }

    [TestCase("hostFails()")]
    [TestCase("hostFails(await a)")]
    public void AnExceptionOfTheHostInAnAsyncExpressionBodyHasItsLocation(string failure)
    {
        string Run(bool block)
        {
            var engine = CreateEngine(Source("(a)", failure, block, "async "));
            return Describe(() => engine.Evaluate("f(1)", "b.js").UnwrapIfPromise(TestBudgets.WedgeCeiling));
        }

        Run(block: false).Should().Be(Run(block: true)).And.Contain("at f (a.js:2:");
    }

    [Test]
    public void AnErrorInAParameterOfAnArrowIsReportedInTheArrow()
    {
        var engine = new Engine();
        engine.Execute("var f = (a = 1n + 1) => a;", "a.js");

        var thrown = Caught.Exception(() => engine.Evaluate("f()", "b.js")).Should().BeOfType<JavaScriptException>().Subject;

        thrown.JavaScriptStackTrace.Should().Contain("at f (a.js:1:14)").And.Contain("at b.js:1:1");
    }

    [Test]
    public void TheStackNamesTheArrowAndThePlaceOfTheCall()
    {
        var engine = new Engine();
        var stack = engine.Evaluate("""
            const arrow = (a, b) => a + b;
            function t(f) { try { f(1n, 1); } catch (e) { return e.stack; } }
            t(arrow);
            """, "a.js").ToString();

        stack.Should().Contain("at arrow (a.js:1:25)").And.Contain("at t (a.js:2:23)");
    }
}
