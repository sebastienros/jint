using System.Reflection;
using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Diagnosers;
using BenchmarkDotNet.Exporters;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Loggers;
using BenchmarkDotNet.Running;
using Jint;
using Jint.Benchmark;

if (args.Length > 0 && args[0] == "--list-cases")
{
    // One line per benchmark CASE the remaining arguments select - [Params] expanded - without running
    // anything. BenchmarkDotNet's own `--list flat` prints methods only, which hides the case that matters:
    // its glob also matches parameter values, so `--filter *Dromaeo*` selects EngineComparisonBenchmark's
    // dromaeo-* rows for every engine. measure-paired.ps1 reads this before round 1; the format (a marker
    // line, then tab-separated "case", type, method, parameters) is its contract.
    return ListCases(args.Skip(1).ToArray());
}

if (args.Length > 0 && args[0] == "--validate-http-cache")
{
    return await BrowserHttpCacheBenchmark.ValidateAsync();
}

if (args.Length > 0 && args[0] == "--validate-markup-primitives")
{
    return MarkupPrimitiveData.Validate();
}

if (args.Length > 0 && args[0] == "--profile-memory")
{
    return MemoryProbe.Run(args);
}

if (args.Length > 0 && args[0] == "--validate-html-parser-corpus")
{
    // Parse and inspect every checked-in input without starting a timing run.
    return HtmlParserCorpusBenchmark.ValidateAll();
}

if (args.Length > 0 && args[0] == "--validate-html-parser-comparison")
{
    return HtmlParserComparisonBenchmark.ValidateAll();
}

if (args.Length > 0 && args[0] == "--validate-xml-svg-parser-comparison")
{
    // Compare the two complete XML/SVG trees and run semantic corruption probes without timing.
    return XmlSvgParserComparisonBenchmark.ValidateAll();
}

if (args.Length > 0 && args[0] == "--profile-cpu")
{
    return CpuProfileDriver.Run(args);
}

if (args.Length > 0 && args[0] == "--profile-time")
{
    return TimeProbe.Run(args);
}

if (args.Length > 0 && args[0] == "--profile-alloc-types")
{
    return AllocTypeProbe.Run(args);
}

if (args.Length > 0 && args[0] == "--smoke-webapi")
{
    // Runs every web-API class's [GlobalSetup] and then each of its rows three times, reporting pass/fail
    // per class. Measures nothing: it exists so a Jint/WebApi/ change can prove the rows still run — and
    // still produce the same answer on every operation — in seconds, rather than finding out half an hour
    // into a benchmark session. See Jint.Benchmark/README.md.
    Console.WriteLine("== WEB-API ROW SMOKE TEST — correctness only, no measurement ==");
    return WebApiBenchmarkSupport.Smoke();
}

if (args.Length > 0 && args[0] == "--smoke-comparison")
{
    // Runs every row of the engine comparison once, in this process, without measuring: does each engine run
    // each script and get the right result? An argument limits it to the rows whose name contains it.
    return ComparisonSmoke.Run(args.ElementAtOrDefault(1) ?? "");
}

if (args is ["--export-comparison", var folder, .. var names])
{
    // The sources as the engines get them, for the programs of Jint.Benchmark.NativeAot: <folder>/<engine>/<script>.js
    foreach (var engine in new[] { "Jint", "Jint4x", "NilJS", "Okojo", "YantraJS", "ClearScript" })
    {
        Directory.CreateDirectory(Path.Combine(folder, engine));
        foreach (var name in names)
        {
            File.WriteAllText(Path.Combine(folder, engine, name + ".js"), ComparisonScripts.Load(name, engine));
        }
    }

    return 0;
}

if (args.Length > 0 && args[0] is "--disasm" or "--disasm-hw")
{
    // JIT-asm inspection per lane (ShortRun for turnaround). INSPECTION ONLY: never quote these
    // numbers as benchmark gates — gating runs use the default job.
    Console.WriteLine("== DISASSEMBLY INSPECTION MODE (ShortRun) — asm output only, numbers are NOT gate-quality ==");
    var disasmConfig = ManualConfig.CreateEmpty()
        .AddColumnProvider(DefaultColumnProviders.Instance)
        .AddLogger(ConsoleLogger.Default)
        .AddExporter(MarkdownExporter.GitHub)
        .AddJob(Job.ShortRun)
        .AddDiagnoser(new DisassemblyDiagnoser(new DisassemblyDiagnoserConfig(
            maxDepth: 3,
            printSource: true,
            exportGithubMarkdown: true,
            exportCombinedDisassemblyReport: true)));
    if (args[0] == "--disasm-hw")
    {
        // ETW hardware counters need an elevated shell; optional by design.
        disasmConfig = disasmConfig.AddHardwareCounters(HardwareCounter.BranchMispredictions, HardwareCounter.BranchInstructions);
    }

    BenchmarkSwitcher
        .FromAssembly(typeof(ArrayBenchmark).GetTypeInfo().Assembly)
        .Run(args.Skip(1).ToArray(), disasmConfig);

    return 0;
}

BenchmarkSwitcher
    .FromAssembly(typeof(ArrayBenchmark).GetTypeInfo().Assembly)
    .Run(args, JintBenchmarkConfig.Create(args));

return 0;

// The same parse and the same filtering BenchmarkSwitcher.Run performs, stopped before anything is built.
static int ListCases(string[] commandLine)
{
    var (parsed, config, _) = BenchmarkDotNet.ConsoleArguments.ConfigParser.Parse(commandLine, ConsoleLogger.Default);
    if (!parsed)
    {
        return 2;
    }

    var assembly = typeof(ArrayBenchmark).GetTypeInfo().Assembly;
    var (_, types) = BenchmarkDotNet.Running.TypeFilter.GetTypesWithRunnableBenchmarks([], [assembly], NullLogger.Instance);

    Console.WriteLine("// jint-list-cases v1");
    var seen = new HashSet<string>(StringComparer.Ordinal);
    foreach (var runInfo in BenchmarkDotNet.Running.TypeFilter.Filter(config, types))
    {
        foreach (var benchmarkCase in runInfo.BenchmarksCases)
        {
            var line = string.Join('\t',
                "case",
                benchmarkCase.Descriptor.Type.FullName,
                benchmarkCase.Descriptor.WorkloadMethod.Name,
                benchmarkCase.HasParameters ? benchmarkCase.Parameters.DisplayInfo : string.Empty);
            if (seen.Add(line))
            {
                Console.WriteLine(line);
            }
        }
    }

    return 0;
}
