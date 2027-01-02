using System.Diagnostics;
using System.Reflection;
using BenchmarkDotNet.Attributes;

namespace Jint.Benchmark;

/// <summary>Runs the rows of the engine comparison once each, through the setup and the method that are measured.</summary>
internal static class ComparisonSmoke
{
    private static readonly Type[] _types =
    [
        typeof(EngineComparisonBenchmark),
        typeof(EngineComparisonFirstRunBenchmark),
        typeof(EngineComparisonInteropBenchmark),
        typeof(EngineComparisonHostCallBenchmark),
    ];

    public static int Run(string filter)
    {
        var rows = 0;
        var failures = 0;
        foreach (var type in _types)
        {
            var parameter = type.GetProperty(nameof(EngineComparisonBenchmark.FileName))!;
            var benchmarks = type.GetMethods().Where(static m => m.IsDefined(typeof(BenchmarkAttribute))).ToList();
            foreach (var script in parameter.GetCustomAttribute<ParamsAttribute>()!.Values)
            {
                foreach (var benchmark in benchmarks)
                {
                    var row = $"{type.Name}.{benchmark.Name} {script}";
                    if (!row.Contains(filter, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    rows++;
                    var cannotRun = ComparisonScripts.CannotRun((string) script, benchmark.Name);
                    var instance = Activator.CreateInstance(type);
                    parameter.SetValue(instance, script);
                    var watch = Stopwatch.StartNew();
                    try
                    {
                        Hook<GlobalSetupAttribute>(instance, benchmark);
                        // Twice, because the second run is the first that reuses what the engine kept.
                        benchmark.Invoke(instance, null);
                        benchmark.Invoke(instance, null);
                        Hook<GlobalCleanupAttribute>(instance, benchmark);
                    }
                    catch (TargetInvocationException e)
                    {
                        if (cannotRun)
                        {
                            Console.WriteLine($"ok   {row} cannot run, as comparison-deviations.json says");
                            continue;
                        }

                        failures++;
                        Console.WriteLine($"FAIL {row}: {e.InnerException!.GetType().Name}: {e.InnerException.Message.Split('\n')[0]}");
                        continue;
                    }

                    if (cannotRun)
                    {
                        failures++;
                        Console.WriteLine($"FAIL {row}: runs now, so its entry in comparison-deviations.json is out of date");
                        continue;
                    }

                    Console.WriteLine($"ok   {row} ({watch.ElapsedMilliseconds} ms)");
                }
            }
        }

        Console.WriteLine($"{rows} rows, {failures} failed");
        return failures == 0 && rows > 0 ? 0 : 1;
    }

    private static void Hook<T>(object instance, MethodInfo benchmark) where T : TargetedAttribute
    {
        foreach (var method in instance.GetType().GetMethods())
        {
            if (method.GetCustomAttribute<T>() is { } hook && (hook.Targets.Length == 0 || hook.Targets.Contains(benchmark.Name)))
            {
                method.Invoke(instance, null);
            }
        }
    }
}
