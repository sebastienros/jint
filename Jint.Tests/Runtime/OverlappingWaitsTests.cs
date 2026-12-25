#nullable enable

using Jint.Native;

namespace Jint.Tests.Runtime;

/// <summary>
/// Waits on one engine that overlap without nesting: the first to begin is not the last to end. Whatever the
/// order, once all of them have ended no thread may be left as the only one allowed to run promise jobs.
/// </summary>
public class OverlappingWaitsTests
{
    [Fact]
    public async Task ABlockingWaitThatOutlivesTheAsynchronousWaitItBeganInLeavesTheEngineToEveryThread()
    {
        var engine = CreateEngine();
        var manual = engine.Advanced.RegisterPromise();
        var asynchronousWait = manual.Promise.UnwrapIfPromiseAsync();

        BlockingWait? blockingWait = null;

        // Only queued, so it is the asynchronous wait that wakes for it and runs it.
        engine.AddToEventLoop(() =>
        {
            blockingWait = new BlockingWait(engine);
            manual.Resolve(JsNumber.Create(42));
        });

        (await asynchronousWait).AsNumber().Should().Be(42);
        await blockingWait!.End();

        await AssertAnotherThreadRunsPromiseJobs(engine);
    }

    [Fact]
    public async Task BlockingWaitsThatEndInTheOrderTheyBeganLeaveTheEngineToEveryThread()
    {
        var engine = CreateEngine();
        var first = new BlockingWait(engine);
        var second = new BlockingWait(engine);

        await first.End();
        await second.End();

        await AssertAnotherThreadRunsPromiseJobs(engine);
    }

    [Fact]
    public async Task AsynchronousWaitsThatWakeTogetherLeaveTheEngineToEveryThread()
    {
        const int Waits = 8;
        const int Wakes = 5_000;

        var engine = CreateEngine();
        var promises = Enumerable.Range(0, Waits).Select(_ => engine.Advanced.RegisterPromise()).ToArray();
        var waits = Task.WhenAll(promises.Select(x => x.Promise.UnwrapIfPromiseAsync()));

        // Every job wakes all the waits that are idle, and each of them begins and ends a turn of its own.
        for (var i = 0; i < Wakes; i++)
        {
            engine.AddToEventLoop(static () => { });
            Thread.SpinWait(100);
        }

        engine.AddToEventLoop(() =>
        {
            for (var i = 0; i < promises.Length; i++)
            {
                promises[i].Resolve(JsNumber.Create(i));
            }
        });

        (await waits).Select(x => x.AsNumber()).Should().Equal(Enumerable.Range(0, Waits).Select(x => (double) x));

        await AssertAnotherThreadRunsPromiseJobs(engine);
    }

    private static async Task AssertAnotherThreadRunsPromiseJobs(Engine engine)
    {
        await DedicatedThread.RunAsync(() => engine.Execute("var ran = false; Promise.resolve().then(() => { ran = true; });"));

        engine.GetValue("ran").AsBoolean().Should().BeTrue("no wait is left, so the thread that runs the script runs its promise jobs");
    }

    // The waits here are expected to end, so the budget is a ceiling and never the assertion.
    private static Engine CreateEngine()
        => new(options => options.Constraints.PromiseTimeout = TestBudgets.WedgeCeiling);

    /// <summary>
    /// A blocking wait on a thread of its own, which has begun once this is constructed and lasts until <see cref="End"/>.
    /// </summary>
    private sealed class BlockingWait
    {
        private readonly ManualResetEventSlim _began = new();
        private readonly ManualResetEventSlim _end = new();
        private readonly Task _wait;

        public BlockingWait(Engine engine)
        {
            _wait = DedicatedThread.RunAsync(() => engine.DrainEventLoopUntil(
                _ =>
                {
                    // asked for the first time once the wait has begun
                    _began.Set();
                    return _end.IsSet;
                },
                engine,
                completedEvent: null,
                TestBudgets.WedgeCeiling));

            _began.Wait(TestBudgets.WedgeCeiling);
        }

        public Task End()
        {
            _end.Set();
            return _wait;
        }
    }
}
