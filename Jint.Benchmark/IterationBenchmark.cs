using BenchmarkDotNet.Attributes;
using Jint.Native;

namespace Jint.Benchmark;

/// <summary>
/// Exercises the native iterator step (for-of, spread, destructuring, Map/Set/string iteration). A step hands
/// its value to the consumer directly (IteratorInstance.TryStepValue), so it builds no IteratorResult. An entry
/// step of a Map builds its pair. Only a call of <c>next</c> builds the IteratorResult that it answers, which
/// <see cref="MapEntriesNext"/> measures.
///
/// <para>The rows over 1,000 elements measure the iteration alone: each has one warm engine, and the
/// collection is built with it. <see cref="MapIteration"/> also measures a new engine and the filling of its
/// map. <see cref="MapEntriesDestructure"/> and <see cref="MapValuesIteration"/> are a pair: the gap is the
/// entry array and its destructuring.</para>
/// </summary>
[MemoryDiagnoser]
public class IterationBenchmark
{
    private const int N = 100_000;

    private readonly Prepared<Script> _forOfArray;
    private readonly Prepared<Script> _spreadArray;
    private readonly Prepared<Script> _mapIteration;
    private readonly Prepared<Script> _destructuring;

    private IsolatedScript _setIteration;
    private IsolatedScript _stringIteration;
    private IsolatedScript _mapEntriesDestructure;
    private IsolatedScript _mapValuesIteration;
    private IsolatedScript _mapEntriesNext;
    private IsolatedScript _typedArrayIteration;
    private IsolatedScript _setDestructure;

    public IterationBenchmark()
    {
        _forOfArray = Engine.PrepareScript(
            $"var a=[]; for (var i=0;i<{N};++i) a.push(i); var s=0; for (const x of a) {{ s+=x; }} s;");

        _spreadArray = Engine.PrepareScript(
            $"var a=[]; for (var i=0;i<{N};++i) a.push(i); var s=0; for (var k=0;k<10;++k) {{ var b=[...a]; s+=b.length; }} s;");

        _mapIteration = Engine.PrepareScript(
            $"var m=new Map(); for (var i=0;i<{N};++i) m.set(i,i); var s=0; for (const [k,v] of m) {{ s+=v; }} s;");

        _destructuring = Engine.PrepareScript(
            $"var a=[]; for (var i=0;i<{N};++i) a.push(i); var s=0; for (var k=0;k<{N};++k) {{ var [x,y,z]=a; s+=x+y+z; }} s;");
    }

    /// <summary>
    /// Builds the row's engine with <paramref name="fixture"/>, and warms it with one loop that
    /// must leave <paramref name="expected"/> in <c>s</c>.
    /// </summary>
    private static IsolatedScript WarmLoop(string fixture, string head, string body, int expected) => IsolatedScript.Warm(
        $$"""
        (function () {
            var s = 0;
            for ({{head}}) { {{body}} }
            if (s !== {{expected}}) { throw new Error('wrong result: ' + s); }
            return s;
        })();
        """,
        () => new Engine().Execute(fixture));

    [GlobalSetup]
    public void Setup()
    {
        const string MapFixture = "var map = new Map(); for (var i = 0; i < 1000; i++) { map.set(i, i); }";
        const string SetFixture = "var set = new Set(); for (var i = 0; i < 1000; i++) { set.add(i); }";

        _setIteration = WarmLoop(SetFixture, "const x of set", "s += x;", expected: 499500);

        // 1,000 patterns of two elements each, which leave the rest of the set alone.
        _setDestructure = WarmLoop(SetFixture, "var i = 0; i < 1000; i++", "const [a, b] = set; s += a + b;", expected: 1000);

        _stringIteration = WarmLoop(
            "var text = 'abcdefghij'.repeat(100);",
            "const c of text", "if (c === 'a') { s++; }", expected: 100);

        _mapEntriesDestructure = WarmLoop(MapFixture, "const [k, v] of map", "s += v;", expected: 499500);
        _mapValuesIteration = WarmLoop(MapFixture, "const v of map.values()", "s += v;", expected: 499500);
        _mapEntriesNext = WarmLoop(
            MapFixture,
            "let it = map.entries(), step = it.next(); !step.done; step = it.next()", "s += step.value[1];", expected: 499500);

        _typedArrayIteration = WarmLoop(
            "var typed = new Int32Array(1000); for (var i = 0; i < 1000; i++) { typed[i] = i; }",
            "const x of typed", "s += x;", expected: 499500);
    }

    [Benchmark]
    public void ForOfArray() => new Engine().Evaluate(_forOfArray);

    [Benchmark]
    public void SpreadArray() => new Engine().Evaluate(_spreadArray);

    [Benchmark]
    public void MapIteration() => new Engine().Evaluate(_mapIteration);

    [Benchmark]
    public void Destructuring() => new Engine().Evaluate(_destructuring);

    [Benchmark]
    public JsValue SetIteration() => _setIteration.Run();

    [Benchmark]
    public JsValue StringIteration() => _stringIteration.Run();

    [Benchmark]
    public JsValue MapEntriesDestructure() => _mapEntriesDestructure.Run();

    [Benchmark]
    public JsValue MapValuesIteration() => _mapValuesIteration.Run();

    [Benchmark]
    public JsValue MapEntriesNext() => _mapEntriesNext.Run();

    [Benchmark]
    public JsValue TypedArrayIteration() => _typedArrayIteration.Run();

    [Benchmark]
    public JsValue SetDestructure() => _setDestructure.Run();
}
