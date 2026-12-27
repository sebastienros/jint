using BenchmarkDotNet.Attributes;

namespace Jint.Benchmark;

/// <summary>
/// Reads and writes of own properties. <see cref="UpdateObjectProperty"/> and <see cref="WriteObjectProperty"/>
/// include a new engine per operation. The other rows are shorter, so each runs on one warm engine of its own
/// (<see cref="IsolatedScript"/>), built by a setup that only that row runs.
/// </summary>
[MemoryDiagnoser]
public class ObjectAccessBenchmark
{
    private const int LoopIterations = 20_000;

    private readonly Prepared<Script> _script;
    private readonly Prepared<Script> _writeOnlyScript;
    private IsolatedScript _isolated;

    public ObjectAccessBenchmark()
    {
        // Read-then-write of the same property: exercises both the member-read inline cache and the
        // member-write inline cache on a stable object.
        const string Script = @"const summary = { res: 0 }; for (var i =0; i < 1_000_000; ++i){ summary.res = summary.res + 1; }";
        _script = Engine.PrepareScript(Script);

        // Pure write of an existing property (the LHS node is never read), so the write-side inline cache
        // can only warm up via write-miss population — then hit for the remaining iterations.
        const string WriteOnlyScript = @"const summary = { res: 0 }; for (var i =0; i < 1_000_000; ++i){ summary.res = i; }";
        _writeOnlyScript = Engine.PrepareScript(WriteOnlyScript);
    }

    [Benchmark]
    public void UpdateObjectProperty()
    {
        var engine = new Engine();
        engine.Evaluate(_script);
    }

    [Benchmark]
    public void WriteObjectProperty()
    {
        var engine = new Engine();
        engine.Evaluate(_writeOnlyScript);
    }

    [GlobalSetup(Target = nameof(NestedLengthRead))]
    public void SetupNestedLengthRead() => _isolated = Sum(
        "{ items: [1, 2, 3] }", "total += arg.items.length;", 3 * LoopIterations);

    [GlobalSetup(Target = nameof(OneShapeRead))]
    public void SetupOneShapeRead() => _isolated = SumOverShapes("{ x: 1, a: 0 }, { x: 1, a: 0 }, { x: 1, a: 0 }, { x: 1, a: 0 }");

    [GlobalSetup(Target = nameof(TwoShapeRead))]
    public void SetupTwoShapeRead() => _isolated = SumOverShapes("{ x: 1, a: 0 }, { a: 0, x: 1 }, { x: 1, a: 0 }, { a: 0, x: 1 }");

    [GlobalSetup(Target = nameof(FourShapeRead))]
    public void SetupFourShapeRead() => _isolated = SumOverShapes("{ x: 1, a: 0 }, { a: 0, x: 1 }, { x: 1, b: 0 }, { b: 0, x: 1 }");

    [GlobalSetup(Target = nameof(StringKeyedRead))]
    public void SetupStringKeyedRead() => _isolated = Sum(
        "{ alpha: 0, beta: 1, gamma: 0 }", "total += arg[k];", LoopIterations);

    /// <summary>
    /// The three shape rows run this one script and differ only in the four objects: always four, always two
    /// properties each, so neither the number of receivers nor the size of an object changes with the layouts.
    /// </summary>
    private static IsolatedScript SumOverShapes(string objects) => Sum(
        $"[{objects}]", "var obj = arg[i & 3]; total += obj.x;", LoopIterations);

    private static IsolatedScript Sum(string argument, string body, int expected) => IsolatedScript.Warm(
        $$"""
        (function (arg, k) {
            var total = 0;
            for (var i = 0; i < {{LoopIterations}}; i++) { {{body}} }
            if (total !== {{expected}}) throw new Error('unexpected total ' + total);
            return total;
        })({{argument}}, 'beta');
        """);

    /// <summary><c>o.items.length</c>, where <c>items</c> is an array.</summary>
    [Benchmark]
    public void NestedLengthRead() => _isolated.Run();

    /// <summary>One read site, <c>obj.x</c>, that sees four objects of one layout.</summary>
    [Benchmark]
    public void OneShapeRead() => _isolated.Run();

    /// <summary>The same site with two layouts in turn.</summary>
    [Benchmark]
    public void TwoShapeRead() => _isolated.Run();

    /// <summary>The same site with four layouts in turn.</summary>
    [Benchmark]
    public void FourShapeRead() => _isolated.Run();

    /// <summary><c>obj[k]</c>, where <c>k</c> is a variable that holds the same string all the time.</summary>
    [Benchmark]
    public void StringKeyedRead() => _isolated.Run();
}
