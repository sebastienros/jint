#nullable enable

#pragma warning disable JINT0002 // the sampling profiler is experimental

using System.Threading;
using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Interpreter;

namespace Jint.Tests.Runtime;

/// <summary>
/// <c>sort</c> and <c>toSorted</c> order an array of Numbers without calling a comparison function that returns
/// <c>a - b</c> or <c>b - a</c> (https://tc39.es/ecma262/#sec-sortindexedproperties). The order has to be the one that the
/// calls give, and the calls are made where something can see them.
/// </summary>
public class ArraySortByDifferenceTests
{
    private static readonly string[] _sources =
    [
        "[]",
        "[1]",
        "[3, 1, 2]",
        "[10, 9, 8, 7, 6, 5, 4, 3, 2, 1, 0]",
        "[0.5, 0.25, -0.75, 0.1, 1e-300, -1e-300, 5e-324, -5e-324]",
        "[0, 1, -0, -1, 0, -0, 2, -0]",
        "[-0, 0, -0]",
        "[0, -0, 0]",
        "[5, -0, 3, 0, -2, 0, -0]",
        "[-0, 7]",
        "[Infinity, 1, -Infinity, Infinity, 0, -Infinity, 1.7976931348623157e308, -1.7976931348623157e308]",
        "[3, NaN, 1, NaN, 2]",
        "[3, undefined, 1, undefined, 2]",
        "[3, , 1, , 2]",
        "['10', 9, '1', 2]",
        "[3, null, true, 2]",
        "[3, { valueOf() { return 1; } }, 2]",
        "Array.from({ length: 1000 }, (_, i) => (i * 7919) % 1009 - 500)",
        "Array.from({ length: 1000 }, (_, i) => ((i * 7919) % 11 - 5) * (i % 2 ? 0 : 1))",
    ];

    // Each function, and the same one written so that it has to be called.
    private static readonly (string Function, string Called)[] _functions =
    [
        ("(a, b) => a - b", "(a, b) => { var r = a - b; return r; }"),
        ("(a, b) => b - a", "(a, b) => { var r = b - a; return r; }"),
        ("(a, b) => { return a - b; }", "(a, b) => { var r = a - b; return r; }"),
        ("function (a, b) { return a - b; }", "(a, b) => { var r = a - b; return r; }"),
        ("function (b, a) { return a - b; }", "(a, b) => { var r = b - a; return r; }"),
        ("function a(a, b) { return a - b; }", "(a, b) => { var r = a - b; return r; }"),
        ("({ m(x, y) { return (x - y); } }).m", "(a, b) => { var r = a - b; return r; }"),
        ("(a, b) => a - a", "(a, b) => { var r = a - a; return r; }"),
        ("(a, b) => b - b", "(a, b) => { var r = b - b; return r; }"),
        ("function (a, a) { return a - a; }", "(a, b) => { var r = b - b; return r; }"),
        ("(a, b = 1) => a - b", "(a, b = 1) => { var r = a - b; return r; }"),
        ("(a, b, c) => a - b", "(a, b) => { var r = a - b; return r; }"),
        ("(a, ...b) => a - b", "(a, ...b) => { var r = a - b; return r; }"),
        ("(a, b) => a - other", "(a, b) => { var r = a - other; return r; }"),
        ("(a, b) => a + b", "(a, b) => { var r = a + b; return r; }"),
        ("(a, b) => { a - b; }", "() => undefined"),
        ("(a, b) => { b = 0; return a - b; }", "(a, b) => { b = 0; var r = a - b; return r; }"),
        ("async (a, b) => a - b", "async (a, b) => { var r = a - b; return r; }"),
        ("function* (a, b) { return a - b; }", "function* (a, b) { var r = a - b; return r; }"),
        ("((a, b) => a - b).bind(null)", "(a, b) => { var r = a - b; return r; }"),
    ];

    [Test]
    public void TheOrderIsThatOfTheCalls([ValueSource(nameof(_sources))] string source, [Range(0, 19)] int function)
    {
        var (recognized, called) = _functions[function];
        var engine = new Engine();
        engine.Execute("""
            var other = 2;
            function show(a) {
                var r = [];
                for (var i = 0; i < a.length; i++) {
                    var v = a[i];
                    r.push(!(i in a) ? 'hole' : Object.is(v, -0) ? '-0' : typeof v === 'object' && v !== null ? 'object' : typeof v + ' ' + v);
                }
                return r.join();
            }
            """);

        engine.Evaluate($"show({source}.sort({recognized}))").AsString()
            .Should().Be(engine.Evaluate($"show({source}.sort({called}))").AsString());
        engine.Evaluate($"show({source}.toSorted({recognized}))").AsString()
            .Should().Be(engine.Evaluate($"show({source}.toSorted({called}))").AsString());
    }

    /// <summary>The first seven are recognized, and nothing else is.</summary>
    [Test]
    public void OnlyADifferenceOfBothParametersIsRecognized([Range(0, 19)] int function)
    {
        var engine = new Engine();
        engine.Execute("var other = 2;");
        var compare = (ICallable) engine.Evaluate($"({_functions[function].Function})");

        var recognized = SortExtensions.GetDirectOrder(engine, compare, 3) != ParameterDifference.None;

        recognized.Should().Be(function < 7);
    }

    [Test]
    public void AFunctionThatIsReplacedOrdersAsTheNewOne()
    {
        new Engine().Evaluate("""
            var f = (a, b) => a - b, r = [];
            for (var i = 0; i < 2; i++) {
                r.push([2, 3, 1].sort(f).join(''));
                f = (a, b) => b - a;
            }
            r.join();
            """).AsString().Should().Be("123,321");
    }

    [Test]
    public void AClassConstructorStillThrows()
    {
        var engine = new Engine();
        engine.Evaluate("""
            class C { constructor(a, b) { return a - b; } }
            try { [2, 1].sort(C); 'sorted'; } catch (e) { e.name; }
            """).AsString().Should().Be("TypeError");
    }

    [Test]
    public void ToSortedLeavesItsSourceAlone()
    {
        new Engine().Evaluate("var a = [3, 1, 2]; a.toSorted((a, b) => a - b).join() + '|' + a.join()")
            .AsString().Should().Be("1,2,3|3,1,2");
    }

    /// <summary>An error of the write that follows is reported where it is with the calls.</summary>
    [Test]
    public void AFrozenArrayFailsAtTheSamePlace()
    {
        Locate("(a, b) => a - b").Should().Be(Locate("(a, b) => +a - b"));

        static string Locate(string compare)
        {
            var exception = Assert.Throws<JavaScriptException>(
                () => new Engine().Execute($"var f = {compare};\nvar a = Object.freeze([2, 1]);\n  a.sort(f);"))!;
            return exception.Message + " " + exception.Location.Start;
        }
    }

    [Test]
    public void CallsAreLeftOutWithoutLimits()
        => new Engine().MayLeaveOutScriptCalls(int.MaxValue).Should().BeTrue();

    private static IEnumerable<TestCaseData> ThingsThatSeeCalls()
    {
        yield return Case("debugger", static options => options.Debugger.Enabled = true);
        yield return Case("coverage", static options => options.Coverage.Enabled = true);
        yield return Case("statement limit", static options => options.LimitStatements(1_000_000));
        yield return Case("memory limit", static options => options.LimitMemory(1_000_000_000));
        yield return Case("constraint of the host", static options => options.AddConstraint(new HostConstraint(amortizable: false)));
        yield return Case("amortizable constraint of the host", static options => options.AddConstraint(new HostConstraint(amortizable: true)));

        static TestCaseData Case(string name, Action<Options> configure)
            => new TestCaseData(configure).SetArgDisplayNames(name);
    }

    [TestCaseSource(nameof(ThingsThatSeeCalls))]
    public void CallsAreMadeWhereSomethingSeesThem(Action<Options> configure)
    {
        var engine = new Engine(configure);

        engine.MayLeaveOutScriptCalls(2).Should().BeFalse();
        engine.Evaluate("[3, 1, 2].sort((a, b) => a - b).join()").AsString().Should().Be("1,2,3");
    }

    /// <summary>The calls of a built-in do not count towards the depth, so leaving them out changes nothing.</summary>
    [TestCase("(a, b) => a - b")]
    [TestCase("(a, b) => +a - b")]
    public void ARecursionLimitOfZeroAllowsTheSort(string compare)
    {
        var engine = new Engine(static options => options.Constraints.MaxRecursionDepth = 0);

        engine.MayLeaveOutScriptCalls(3).Should().BeTrue();
        engine.Evaluate($"[3, 1, 2].sort({compare}).join()").AsString().Should().Be("1,2,3");
        engine.Evaluate($"[3, 1, 2].toSorted({compare}).join()").AsString().Should().Be("1,2,3");
    }

    [Test]
    public void CallsAreMadeWhileAProfileIsTaken()
    {
        var engine = new Engine(static options => options.Profiling.Enabled = true);
        engine.Diagnostics.StartSampling();
        engine.MayLeaveOutScriptCalls(2).Should().BeFalse();

        engine.Diagnostics.StopSampling();
        engine.MayLeaveOutScriptCalls(2).Should().BeTrue();
    }

    [Test]
    public void AStatementLimitCountsTheCalls()
    {
        var engine = new Engine(static options => options.LimitStatements(500));
        engine.Execute("var a = Array.from({ length: 100 }, (_, i) => -i * i % 37);");

        Assert.Throws<StatementsCountOverflowException>(() => engine.Execute("a.sort((a, b) => a - b);"));
    }

    [Test]
    public void ATimeLimitOrACancellationBoundsTheElements([Values] bool cancellation)
    {
        using var source = new CancellationTokenSource();
        var engine = new Engine(options =>
        {
            if (cancellation)
            {
                options.ObserveCancellation(source.Token);
            }
            else
            {
                options.LimitExecutionTime(TimeSpan.FromMinutes(10));
            }
        });

        engine.MayLeaveOutScriptCalls(Engine.MaxElementsWithoutCalls).Should().BeTrue();
        engine.MayLeaveOutScriptCalls(Engine.MaxElementsWithoutCalls + 1).Should().BeFalse();
    }

    private sealed class HostConstraint(bool amortizable) : Constraint
    {
        public override bool IsAmortizable => amortizable;

        public override void Check()
        {
        }

        public override void Reset()
        {
        }
    }
}
