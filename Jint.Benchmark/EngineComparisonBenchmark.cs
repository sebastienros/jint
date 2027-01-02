using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Exporters.Json;
using BenchmarkDotNet.Order;
using BenchmarkDotNet.Reports;

namespace Jint.Benchmark;

/// <summary>
/// Runs each script in a new engine, from the form that the engine can keep between runs: what an
/// application does that runs the same script many times. <see cref="EngineComparisonFirstRunBenchmark"/> has
/// the cost of a script that the engine has not seen.
/// </summary>
/// <remarks>
/// The setup of a row prepares only the script and the engine of that row.
/// The Jint4x rows exist when run-engine-comparison.ps1 has built the 4.x branch under another assembly name.
/// </remarks>
[Config(typeof(Config))]
[RankColumn]
[MemoryDiagnoser]
[Orderer(SummaryOrderPolicy.FastestToSlowest)]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByParams)]
[HideColumns("Error", "Gen0", "Gen1", "Gen2")]
[BenchmarkCategory("EngineComparison")]
public class EngineComparisonBenchmark
{
    public sealed class Config : ManualConfig
    {
        public Config()
        {
            // The full names of the scripts instead of "droma(...)odern [28]".
            WithSummaryStyle(SummaryStyle.Default.WithMaxParameterColumnWidth(40));
            // What collect-engine-comparison.ps1 reads: every measurement, and the process it comes from.
            AddExporter(JsonExporter.Full);
        }
    }

    private Action _run;
    private IDisposable _isolate;

    [Params(
        "minimal",
        "evaluation-modern",
        "linq-queries",
        "modern-language",
        "json-parse-modern",
        "stopwatch-modern",
        "dromaeo-3d-cube-modern",
        "dromaeo-core-eval-modern",
        "dromaeo-object-array-modern",
        "dromaeo-object-regexp-modern",
        "dromaeo-object-string-modern",
        "dromaeo-string-base64-modern")]
    public string FileName { get; set; }

    private string Source(string engine) => ComparisonScripts.Load(FileName, engine);

    [GlobalSetup(Target = nameof(Jint))]
    public void SetupJint() => _run = ComparisonEngines.Jint(Source(nameof(Jint)));

    [Benchmark]
    public void Jint() => _run();

#if JINT_4X
    [GlobalSetup(Target = nameof(Jint4x))]
    public void SetupJint4x() => _run = ComparisonEngines.Jint4x(Source(nameof(Jint4x)));

    [Benchmark]
    public void Jint4x() => _run();
#endif

    [GlobalSetup(Target = nameof(NilJS))]
    public void SetupNilJS() => _run = ComparisonEngines.NilJS(Source(nameof(NilJS)));

    [Benchmark]
    public void NilJS() => _run();

    [GlobalSetup(Target = nameof(Okojo))]
    public void SetupOkojo() => _run = ComparisonEngines.Okojo(Source(nameof(Okojo)));

    [Benchmark]
    public void Okojo() => _run();

    [GlobalSetup(Target = nameof(YantraJS))]
    public void SetupYantraJS() => _run = ComparisonEngines.YantraJS(Source(nameof(YantraJS)));

    [Benchmark]
    public void YantraJS() => _run();

    [GlobalSetup(Target = nameof(ClearScript))]
    public void SetupClearScript() => _run = ComparisonEngines.ClearScript(Source(nameof(ClearScript)), out _isolate);

    [Benchmark]
    public void ClearScript() => _run();

    [GlobalCleanup(Target = nameof(ClearScript))]
    public void CleanupClearScript() => _isolate.Dispose();
}
