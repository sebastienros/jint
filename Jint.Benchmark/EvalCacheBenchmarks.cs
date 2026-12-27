using BenchmarkDotNet.Attributes;
using Jint.Native;

namespace Jint.Benchmark;

/// <summary>
/// Isolates the eval / new Function compile pipeline (dromaeo-core-eval shape).
/// SameSource variants hit a repeated identical source (cacheable); DistinctSources
/// variants generate a unique source per call and guard the cache-miss path.
///
/// <para><b>Engine isolation.</b> Every row gets its own engine, warmed with its own script and nothing
/// else (see <see cref="IsolatedScript"/>). The compile caches this class is about are engine-owned, and
/// the two SameSource rows eval <em>byte-identical</em> source, so on the single engine this used to
/// share, whichever was warmed first populated the cache the other was then measured against — on top of
/// the globals the scripts collide on (all three declare <c>res</c> and <c>n</c>; the SameSource pair also
/// share <c>cmd</c>). The rows still measure the warm pipeline, and engine construction and warm-up stay
/// in <c>[GlobalSetup]</c>, outside the measurement. <b>Numbers from this class are not comparable to any
/// published before the harness changed.</b></para>
///
/// <para><b>Sources in turn.</b> The caches store a source on its second compile, so what they remember of the
/// first one decides whether sources that come in turn are ever stored. The <c>NewFunction…InTurn</c> rows
/// compile as often as <c>NewFunctionSameSource</c>, their control, with two and four sources. The
/// <c>…AcrossEngines</c> rows build their engines inside the measurement, because only a source that every
/// engine sees once depends on what the engines share. <c>EvalTwoSourcesAcrossEngines</c> picks its second
/// source so that the low six bits of the two hashes agree, which is about one pair in 64 and differs from
/// process to process; <c>EvalTwoSourcesApartAcrossEngines</c>, its control, picks one that disagrees in all of
/// the bits that choose a place.</para>
/// </summary>
[MemoryDiagnoser]
[HideColumns("Error", "Gen0", "Gen1", "Gen2")]
public class EvalCacheBenchmarks
{
    private IsolatedScript _evalSameSource;
    private IsolatedScript _newFunctionSameSource;
    private IsolatedScript _evalDistinctSources;
    private IsolatedScript _newFunctionTwoSourcesInTurn;
    private IsolatedScript _newFunctionFourSourcesInTurn;
    private Prepared<Script> _evalTwoSources;
    private Prepared<Script> _evalTwoSourcesApart;

    private const int FreshEngines = 10;

    private static Engine CreateEngine() => new(static options => options.Strict = true);

    [GlobalSetup]
    public void Setup()
    {
        // The eval'd source mirrors dromaeo-core-eval's cmd: parse-heavy relative to its execution.
        const string Source = """
            var cmd = "var s='';for(var i=0;i<50;i++){s+='a';}res=s;";
            """;

        _evalSameSource = IsolatedScript.Warm(Engine.PrepareScript(Source + """
            var res = null;
            for (var n = 0; n < 50; n++) {
                eval(cmd);
            }
            res;
            """, strict: true), CreateEngine);

        _newFunctionSameSource = IsolatedScript.Warm(Engine.PrepareScript(Source + """
            var res = null;
            for (var n = 0; n < 50; n++) {
                (new Function(cmd))();
            }
            res;
            """, strict: true), CreateEngine);

        // globalThis counter keeps every eval'd source unique across benchmark ops so this
        // permanently measures the cache-miss path (including any eviction policy).
        _evalDistinctSources = IsolatedScript.Warm(Engine.PrepareScript("""
            globalThis.__evalCounter = globalThis.__evalCounter || 0;
            var res = null;
            for (var n = 0; n < 50; n++) {
                var u = ++globalThis.__evalCounter;
                res = eval("var v" + u + " = " + u + "; v" + u + " + 1;");
            }
            res;
            """, strict: true), CreateEngine);

        _newFunctionTwoSourcesInTurn = NewFunctionInTurn(2);
        _newFunctionFourSourcesInTurn = NewFunctionInTurn(4);

        var first = EvalSource(0);
        _evalTwoSources = EvalBoth(first, FirstSource(source => ((Hash(source) ^ Hash(first)) & 63) == 0));
        _evalTwoSourcesApart = EvalBoth(first, FirstSource(source => ((Hash(source) ^ Hash(first)) & 63) == 63));
    }

    // The source of the SameSource rows with a number in it, so that every row parses and runs the same amount.
    private static IsolatedScript NewFunctionInTurn(int sources) => IsolatedScript.Warm(Engine.PrepareScript($$"""
        var cmds = [];
        for (var n = 0; n < {{sources}}; n++) {
            cmds.push("var s='" + n + "';for(var i=0;i<50;i++){s+='a';}res=s;");
        }
        var res = null;
        for (var n = 0; n < 50; n++) {
            (new Function(cmds[n % {{sources}}]))();
        }
        res;
        """, strict: true), CreateEngine);

    // Much to parse and little to run: the function is never called.
    private static string EvalSource(int number) => $$"""
        var total = {{number}};
        function unused(items, limit) {
            var result = [];
            for (var i = 0; i < items.length && i < limit; i++) {
                var item = items[i];
                if (item && item.price > 10 && item.name !== 'none') {
                    result.push({ name: item.name, total: item.price * (1 + item.tax) });
                } else if (typeof item === 'string') {
                    result.push({ name: item.trim(), total: total });
                }
            }
            return result.sort(function (a, b) { return a.total - b.total; });
        }
        total;
        """;

    private static int Hash(string source) => StringComparer.Ordinal.GetHashCode(source);

    private static string FirstSource(Func<string, bool> predicate) => Enumerable.Range(1, int.MaxValue - 1).Select(EvalSource).First(predicate);

    private static Prepared<Script> EvalBoth(string first, string second)
        => Engine.PrepareScript($"eval({System.Text.Json.JsonSerializer.Serialize(first)}); eval({System.Text.Json.JsonSerializer.Serialize(second)});");

    private static JsValue RunInFreshEngines(in Prepared<Script> script)
    {
        var result = JsValue.Undefined;
        for (var i = 0; i < FreshEngines; i++)
        {
            using var engine = new Engine();
            result = engine.Evaluate(script);
        }

        return result;
    }

    [Benchmark]
    public JsValue EvalSameSource() => _evalSameSource.Run();

    [Benchmark]
    public JsValue NewFunctionSameSource() => _newFunctionSameSource.Run();

    [Benchmark]
    public JsValue EvalDistinctSources() => _evalDistinctSources.Run();

    [Benchmark]
    public JsValue NewFunctionTwoSourcesInTurn() => _newFunctionTwoSourcesInTurn.Run();

    [Benchmark]
    public JsValue NewFunctionFourSourcesInTurn() => _newFunctionFourSourcesInTurn.Run();

    [Benchmark(OperationsPerInvoke = FreshEngines)]
    public JsValue EvalTwoSourcesAcrossEngines() => RunInFreshEngines(in _evalTwoSources);

    [Benchmark(OperationsPerInvoke = FreshEngines)]
    public JsValue EvalTwoSourcesApartAcrossEngines() => RunInFreshEngines(in _evalTwoSourcesApart);
}
