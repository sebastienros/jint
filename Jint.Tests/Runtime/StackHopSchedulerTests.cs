#nullable enable

using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Jint.Runtime.CallStack;

namespace Jint.Tests.Runtime;

/// <summary>
/// The threads <c>MaxExecutionStackCount</c>'s lane continues a deep recursion on. What the hop promises a host is
/// pinned from outside in <c>HostNativeRecursionGuardTests</c>; these are the two properties of the threads
/// themselves, which no script can observe.
/// </summary>
public class StackHopSchedulerTests
{
    [ThreadStatic]
    private static object? _identity;

    /// <summary>
    /// A thread that has waited long enough leaves just as another hop takes it. With no patience at all every
    /// hand-over meets that moment, and a continuation given to a thread that left would never run: its caller
    /// waits for it without a limit.
    /// </summary>
    [Fact]
    public async Task AContinuationHandedToAThreadThatIsAboutToLeaveStillRuns()
    {
        const int Callers = 4;
        const int HopsPerCaller = 2_000;
        var scheduler = new StackHopScheduler(idleTimeout: TimeSpan.Zero);
        var ran = 0;

        var callers = Enumerable.Range(0, Callers).Select(_ => DedicatedThread.RunAsync(() =>
        {
            for (var i = 0; i < HopsPerCaller; i++)
            {
                if (!Hop(scheduler, () => Interlocked.Increment(ref ran)).Wait(TestBudgets.WedgeCeiling))
                {
                    throw new TimeoutException($"hop {i} was handed over and never ran");
                }
            }
        }));

        await Task.WhenAll(callers);

        ran.Should().Be(Callers * HopsPerCaller);
    }

    /// <summary>
    /// A loop at the edge of the stack hops on every call, so a thread per hop would make it many times slower.
    /// The threads are told apart by an object of their own, because the runtime reuses a managed thread id.
    /// </summary>
    [Fact]
    public async Task AFinishedThreadRunsTheNextContinuation()
    {
        const int Hops = 200;
        var scheduler = new StackHopScheduler(idleTimeout: TestBudgets.WedgeCeiling);
        var threads = new ConcurrentDictionary<object, int>();

        await DedicatedThread.RunAsync(() =>
        {
            for (var i = 0; i < Hops; i++)
            {
                Hop(scheduler, () => threads.AddOrUpdate(_identity ??= new object(), 1, static (_, count) => count + 1)).Wait();
            }
        });

        threads.Values.Sum().Should().Be(Hops);
        threads.Count.Should().BeLessThan(Hops, "a waiting thread is taken before another one is started");
    }

    private static Task Hop(StackHopScheduler scheduler, Action continuation) =>
        Task.Factory.StartNew(continuation, CancellationToken.None, TaskCreationOptions.HideScheduler, scheduler);
}
