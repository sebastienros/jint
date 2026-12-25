#nullable enable

using Jint.Native;
using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// An asynchronous wait whose promise is settled by a drain on another thread. The wait is woken when the
/// settle is queued, can run nothing while the other thread drains, and waits again; settling the promise
/// then queues nothing more, so only the end of that drain can tell it.
/// </summary>
public class AsyncWakeAcrossThreadsTests
{
    [Fact]
    public void ADrainThatRanAJobWakesAWaitRegisteredWhileItRan()
    {
        var engine = new Engine();
        var loop = engine.EventLoop;
        Task? registeredByTheJob = null;
        loop.Enqueue(() => registeredByTheJob = loop.WaitForEventAsync(CancellationToken.None));

        loop.RunAvailableContinuations(engine);

        registeredByTheJob!.IsCompleted.Should().BeTrue("the job may have settled what the wait is for");
    }

    [Fact]
    public void ADrainWhoseJobThrewWakesAWaitRegisteredWhileItRan()
    {
        var engine = new Engine();
        var loop = engine.EventLoop;
        Task? registeredByTheJob = null;
        loop.Enqueue(() =>
        {
            registeredByTheJob = loop.WaitForEventAsync(CancellationToken.None);
            throw new InvalidOperationException("from the job");
        });

        Invoking(() => loop.RunAvailableContinuations(engine)).Should().ThrowExactly<InvalidOperationException>();

        registeredByTheJob!.IsCompleted.Should().BeTrue("a job can settle a promise and then throw");
    }

    [Fact]
    public void ADrainThatRanNoJobWakesNobody()
    {
        // Every wait that wakes drains the loop. If an empty drain woke the others, two waits on one engine
        // would keep each other awake until something settled them.
        var engine = new Engine();
        var loop = engine.EventLoop;
        var wait = loop.WaitForEventAsync(CancellationToken.None);

        loop.RunAvailableContinuations(engine);

        wait.IsCompleted.Should().BeFalse();
    }

    [Fact]
    public async Task EvaluateAsyncCompletesWhenAnotherThreadIsStillDrainingAsItWakes()
    {
        var engine = CreateEngine();
        var manual = engine.Advanced.RegisterPromise();
        engine.SetValue("settledElsewhere", manual.Promise);

        // Runs inside the settling thread's drain, and holds it there long enough for the wait to wake, find
        // the loop taken and wait again. A pause that turns out too short makes this test pass without
        // meeting the race; it can never make it fail.
        engine.SetValue("holdTheDrain", new Action(() => Thread.Sleep(100)));

        var pending = engine.EvaluateAsync("""
            (async () => {
                const value = await settledElsewhere;
                holdTheDrain();
                return value;
            })()
            """);

        await Task.Run(() => manual.Resolve(JsNumber.Create(42)));

        (await pending).AsNumber().Should().Be(42);
    }

    // Many runs, because the last window is a few instructions wide: the drain ends after the wait has found
    // its promise pending and before it has registered.
    [Theory]
    [InlineData("settledElsewhere")]
    [InlineData("(async () => await settledElsewhere)()")]
    [InlineData("settledElsewhere.then(x => x)")]
    public async Task EvaluateAsyncNeverMissesASettleFromAnotherThread(string script)
    {
        const int Runs = 500;
        const int AtATime = 4;

        for (var i = 0; i < Runs; i += AtATime)
        {
            var results = await Task.WhenAll(Enumerable.Range(i, AtATime).Select(n => Task.Run(async () =>
            {
                var engine = CreateEngine();
                var manual = engine.Advanced.RegisterPromise();
                engine.SetValue("settledElsewhere", manual.Promise);

                // The settle starts once the script has returned, so that only the wait overlaps it: an engine
                // runs script on one thread at a time.
                var pending = engine.EvaluateAsync(script);
                _ = Task.Run(() => manual.Resolve(JsNumber.Create(n)));

                return (await pending).AsNumber();
            })));

            results.Should().Equal(Enumerable.Range(i, AtATime).Select(n => (double) n));
        }
    }

    [Fact]
    public async Task EveryWaitOnOneEngineSeesItsPromiseSettledByAnotherWaitsDrain()
    {
        // One wake reaches both waits, one of them drains the loop for both, and the other can only learn of
        // its settle from the end of that drain.
        for (var i = 0; i < 500; i++)
        {
            var engine = CreateEngine();
            var first = engine.Advanced.RegisterPromise();
            var second = engine.Advanced.RegisterPromise();
            var waits = new[] { first.Promise.UnwrapIfPromiseAsync(), second.Promise.UnwrapIfPromiseAsync() };

            await Task.Run(() =>
            {
                first.Resolve(JsNumber.Create(1));
                second.Resolve(JsNumber.Create(2));
            });

            var results = await Task.WhenAll(waits);
            results.Select(x => x.AsNumber()).Should().Equal(1, 2);
        }
    }

    // A miss is reported as the promise timing out, so the budget is a ceiling and never the assertion.
    private static Engine CreateEngine()
        => new(options => options.Constraints.PromiseTimeout = TestBudgets.WedgeCeiling);
}
