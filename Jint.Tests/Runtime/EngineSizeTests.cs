#nullable enable

using System.Threading;
using Jint.Runtime;

namespace Jint.Tests.Runtime;

public class EngineSizeTests
{
#if NET
    /// <summary>
    /// Hosts create an engine per request, so what only some engines need is created when it is first used: the intrinsics of
    /// the web APIs and the queue of jobs.
    /// </summary>
    [Test]
    public void AnEngineAllocatesOnlyWhatEveryEngineNeeds()
    {
        BytesPerEngine(static () => new Engine()).Should().BeLessThan(8500);
    }

    /// <summary>The engine reads the defaults of the groups that the host left alone, and creates none of them.</summary>
    [Test]
    public void OptionsOfItsOwnAddNoGroupsToAnEngine()
    {
        var ofDefaultEngine = BytesPerEngine(static () => new Engine());
        var ofConfiguredEngine = BytesPerEngine(static () => new Engine(static options => options.Strict = true));

        (ofConfiguredEngine - ofDefaultEngine).Should().BeLessThan(600);
    }

    private static long BytesPerEngine(Func<Engine> create)
    {
        const int Count = 100;
        for (var i = 0; i < Count; i++)
        {
            create();
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < Count; i++)
        {
            create();
        }

        return (GC.GetAllocatedBytesForCurrentThread() - before) / Count;
    }
#endif

    /// <summary>Checks <see cref="EventLoop.Enqueue(in EventLoopJob)"/> as a whole, which creates the queue under its lock.</summary>
    [Test]
    public void ThreadsThatAddTheFirstJobTogetherLoseNone()
    {
        const int Threads = 4;
        const int Rounds = 200;
        using var engine = new Engine();
        var loops = new EventLoop[Rounds];
        for (var i = 0; i < Rounds; i++)
        {
            loops[i] = new EventLoop();
            loops[i].IsEmpty.Should().BeTrue();
            loops[i].QueueDepth.Should().Be(0);
        }

        var ran = 0;
        using var barrier = new Barrier(Threads);
        var producers = Enumerable.Range(0, Threads).Select(_ => DedicatedThread.RunAsync(() =>
        {
            foreach (var loop in loops)
            {
                barrier.SignalAndWait();
                loop.Enqueue(() => ran++, EventLoopJobKind.Task);
            }
        })).ToArray();
        Task.WaitAll(producers, TestBudgets.WedgeCeiling).Should().BeTrue();

        foreach (var loop in loops)
        {
            loop.QueueDepth.Should().Be(Threads);
            loop.RunAvailableContinuations(engine);
            loop.IsEmpty.Should().BeTrue();
        }

        ran.Should().Be(Threads * Rounds);
    }
}
