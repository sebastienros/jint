#if JINT_4X
extern alias Jint4x;
using Engine4x = Jint4x::Jint.Engine;
#endif
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Order;
using Microsoft.ClearScript.V8;
using Okojo.Runtime;
using YantraJS.Emit;
using YantraJS.Runtime;
using NilContext = NiL.JS.Core.Context;
using YantraContext = YantraJS.Core.JSContext;
using YantraDelegate = YantraJS.Core.JSFunctionDelegate;

namespace Jint.Benchmark;

/// <summary>
/// Runs a script from its source in a new engine, and nothing is kept between runs: the cost of a script that
/// the application runs once. It has only scripts whose loading costs about as much as their work, because in
/// the others the difference to <see cref="EngineComparisonBenchmark"/> is lost in the run.
/// </summary>
[Config(typeof(EngineComparisonBenchmark.Config))]
[RankColumn]
[MemoryDiagnoser]
[Orderer(SummaryOrderPolicy.FastestToSlowest)]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByParams)]
[HideColumns("Error", "Gen0", "Gen1", "Gen2")]
[BenchmarkCategory("EngineComparison")]
public class EngineComparisonFirstRunBenchmark
{
    private string _source;

    [Params("minimal", "evaluation-modern", "linq-js")]
    public string FileName { get; set; }

    [GlobalSetup]
    public void Setup() => _source = ComparisonScripts.Load(FileName, engine: null);

    [Benchmark]
    public void Jint() => new Engine(static options => options.Strict = true).Execute(_source);

#if JINT_4X
    [Benchmark]
    public void Jint4x() => new Engine4x(static options => options.Strict = true).Execute(_source);
#endif

    [Benchmark]
    public void NilJS() => new NilContext(strict: true).Eval(_source);

    [Benchmark]
    public void Okojo()
    {
        using var runtime = JsRuntime.Create();
        runtime.Execute(_source);
    }

    [Benchmark]
    public void YantraJS()
    {
        var context = new YantraContext { CodeCache = NoCodeCache.Instance };
        context.Eval(_source, null, context);
    }

    [Benchmark]
    public void ClearScript()
    {
        // A new isolate for each run, so V8 has not seen the source either.
        using var engine = new V8ScriptEngine();
        engine.Execute(_source);
    }

    /// <summary>Compiles each time. The default cache of YantraJS would keep the code after the first run.</summary>
    private sealed class NoCodeCache : ICodeCache
    {
        public static readonly NoCodeCache Instance = new();

        public YantraDelegate GetOrCreate(in JSCode code) => code.Compiler().CompileWithNestedLambdas();
    }
}
