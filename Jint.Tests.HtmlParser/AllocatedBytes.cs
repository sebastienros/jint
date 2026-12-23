#nullable enable
using System.Runtime.CompilerServices;

namespace Jint.Tests.HtmlParser;

/// <summary>Measures what a call allocates, without what the runtime allocates beside it.</summary>
/// <remarks>
/// <see cref="GC.GetAllocatedBytesForCurrentThread"/> counts everything that runs on this thread, the runtime's own work
/// included: a JIT compile, the on-stack replacement of a tier-0 loop, a call-count transition when a tiering delay
/// expires. On a busy runner any of those can fall inside a measurement, and warming the call makes that rare, not
/// impossible. So the loop is here, in a method compiled straight to optimized code and run once before it is measured,
/// and the result is that of the cleanest of a few windows. That cannot hide a call that allocates: it does so in every
/// window, while the runtime's work happens once.
/// </remarks>
internal static class AllocatedBytes
{
    private const int Windows = 5;

    /// <summary>The fewest bytes <paramref name="calls"/> calls of <paramref name="work"/> allocated in one window.</summary>
    internal static long Fewest(Action work, int calls = 1000)
    {
        Run(work, calls);
        var fewest = long.MaxValue;
        for (var window = 0; window < Windows && fewest != 0; window++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            Run(work, calls);
            fewest = Math.Min(fewest, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        return fewest;
    }

    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    private static void Run(Action work, int calls)
    {
        for (var i = 0; i < calls; i++)
        {
            work();
        }
    }
}
