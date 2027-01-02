using System.Diagnostics;
using Jint.Benchmark;

// <script>             runs the script once, as a tool does that starts for it
// <script> <seconds>   warms up for that time, measures for that time, and prints the median of a run in nanoseconds
try
{
    Run(args);
    return 0;
}
catch (Exception e)
{
    Console.Error.WriteLine($"{e.GetType().Name}: {e.Message} {e.InnerException?.Message}");
    return 1;
}

static void Run(string[] args)
{
    var source = File.ReadAllText(args[0]);
#if COMPARE_JINT
    var run = ComparisonEngines.Jint(source);
#elif JINT_4X
    var run = ComparisonEngines.Jint4x(source);
#elif COMPARE_NILJS
    var run = ComparisonEngines.NilJS(source);
#elif COMPARE_OKOJO
    var run = ComparisonEngines.Okojo(source);
#elif COMPARE_YANTRAJS
    var run = ComparisonEngines.YantraJS(source);
#elif COMPARE_CLEARSCRIPT
    var run = ComparisonEngines.ClearScript(source, out _);
#endif


    run();
    if (args.Length == 1)
    {
        return;
    }

    var time = TimeSpan.FromSeconds(int.Parse(args[1]));
    var start = Stopwatch.GetTimestamp();
    while (Stopwatch.GetElapsedTime(start) < time)
    {
        run();
    }

    // Short runs are measured in groups of a millisecond, or the clock would be part of the result.
    start = Stopwatch.GetTimestamp();
    var count = 0;
    do
    {
        run();
        count++;
    }
    while (Stopwatch.GetElapsedTime(start).TotalMilliseconds < 1);

    var results = new List<double>();
    start = Stopwatch.GetTimestamp();
    while (Stopwatch.GetElapsedTime(start) < time || results.Count < 5)
    {
        var before = Stopwatch.GetTimestamp();
        for (var i = 0; i < count; i++)
        {
            run();
        }

        results.Add(Stopwatch.GetElapsedTime(before).TotalNanoseconds / count);
    }

    results.Sort();
    Console.WriteLine((long) results[results.Count / 2]);
}
