#nullable enable

using Jint.Browser;
using Jint.Runtime;

namespace Jint.Tests.Browser.Runtime;

/// <summary>
/// Counts the calls that wait for a promise of a page, by asking each of them to end.
/// </summary>
internal static class PageCycle
{
    /// <summary>
    /// Ends the evaluation cycle of the page, as a memory limit does, and answers how many waits were still registered
    /// with it. Each of them asks once for the reason.
    /// </summary>
    internal static Task<int> EndCycleAndCountWaitsAsync(this Page page) => page.RunOnLoopAsync(engine =>
    {
        var waits = 0;
        engine.EventLoop.NextGeneration(new CycleEndReason("The test ended the cycle", message =>
        {
            waits++;
            return new InvalidOperationException(message);
        }));
        return waits;
    });
}
