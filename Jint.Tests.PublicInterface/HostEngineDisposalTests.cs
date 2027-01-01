#nullable enable

namespace Jint.Tests.PublicInterface;

/// <summary>
/// The seam a host holding a reference to somebody else's engine needs: whether that engine is gone
/// (<see cref="Engine.IsDisposed"/>) and a signal that it is going (<see cref="Engine.Disposed"/>).
/// </summary>
/// <remarks>
/// The shape it exists for is a component that subscribes to an engine it does not own — a rejection
/// tracker, a console sink, a debugger — and has to let go of it. Without the two members every release step
/// was a <c>try</c> around a call that might reach a disposed engine, which is guessing rather than asking
/// (https://github.com/sebastienros/jint/issues/3684).
/// </remarks>
public class HostEngineDisposalTests
{
    [Test]
    public void AnEngineReportsItselfLiveUntilItIsDisposed()
    {
        var engine = new Engine();

        engine.IsDisposed.Should().BeFalse();

        engine.Dispose();

        engine.IsDisposed.Should().BeTrue();
    }

    /// <summary>
    /// The event says "this engine is going away", not "it might": the state has already flipped when a
    /// handler runs, so a handler that consults it is never told the engine is live.
    /// </summary>
    [Test]
    public void DisposedFiresOnceWithTheEngineAlreadyReportingItself()
    {
        var engine = new Engine();
        var raised = 0;
        var seen = (bool?) null;

        engine.Disposed += (_, _) =>
        {
            raised++;
            seen = engine.IsDisposed;
        };

        engine.Dispose();
        engine.Dispose();

        raised.Should().Be(1);
        seen.Should().BeTrue();
    }

    /// <summary>
    /// What a subscriber actually does with it: drop its hold on an engine whose owner disposed it, without
    /// a <c>catch</c> around every unsubscription.
    /// </summary>
    [Test]
    public void ASubscriberCanReleaseItsHoldFromTheEvent()
    {
        var engine = new Engine();
        var released = false;

        void OnRejection(object? sender, PromiseRejectionTrackerEventArgs args)
        {
        }

        engine.Tasks.PromiseRejectionTracker += OnRejection;
        engine.Disposed += (_, _) =>
        {
            engine.Tasks.PromiseRejectionTracker -= OnRejection;
            released = true;
        };

        Invoking(engine.Dispose).Should().NotThrow();

        released.Should().BeTrue();
    }

    /// <summary>
    /// A release step that fails does not leave the engine half-disposed, and the failure is not swallowed:
    /// the caller of <see cref="Engine.Dispose"/> sees it.
    /// </summary>
    [Test]
    public void AHandlerThatThrowsStillLeavesTheEngineDisposed()
    {
        var engine = new Engine();
        engine.Disposed += (_, _) => throw new InvalidOperationException("subscriber");

        Invoking(engine.Dispose).Should().Throw<InvalidOperationException>().WithMessage("subscriber");

        engine.IsDisposed.Should().BeTrue();
        Invoking(engine.Dispose).Should().NotThrow();
    }

    /// <summary>
    /// A call that has the engine refuses <see cref="Engine.Dispose"/>. The engine is then not disposed: nobody was
    /// told so, it goes on working, and the next <see cref="Engine.Dispose"/> is the one that counts.
    /// </summary>
    [Test]
    public async Task ADisposeThatIsRefusedChangesNothingAndCanBeRepeated()
    {
        var engine = new Engine(options => options.Constraints.PromiseTimeout = TestBudgets.WedgeCeiling);
        var raised = 0;
        engine.Disposed += (_, _) => raised++;
        var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.SetValue("hostWork", new Func<Task<int>>(() => gate.Task));
        var pending = engine.EvaluateAsync("(async () => await hostWork())()");

        Invoking(engine.Dispose).Should().Throw<InvalidOperationException>().WithMessage("*already in use*");

        engine.IsDisposed.Should().BeFalse();
        raised.Should().Be(0);
        Invoking(() => engine.Tasks.Post(() => { })).Should().NotThrow();

        gate.SetResult(42);
        (await pending).AsNumber().Should().Be(42);
        engine.Evaluate("1 + 1").AsNumber().Should().Be(2);

        engine.Dispose();
        engine.Dispose();

        engine.IsDisposed.Should().BeTrue();
        raised.Should().Be(1);
    }

    /// <summary>
    /// A handler can hand its work to another thread and wait for it, also when that thread disposes or retires
    /// the same engine: both have nothing left to do, so neither waits for the handler nor is refused.
    /// </summary>
    [Test]
    public void AHandlerCanWaitForAnotherThreadThatDisposesOrRetiresTheEngine()
    {
        var engine = new Engine();
        var finished = false;
        engine.Disposed += (_, _) => finished = Task.Run(() =>
        {
            engine.Dispose();
            engine.Advanced.Retire();
        }).Wait(TestBudgets.WedgeCeiling);

        engine.Dispose();

        finished.Should().BeTrue();
    }

    /// <summary>
    /// A host function that was given a callback waits for the engine while the callback runs on another thread. It can
    /// do so in <see cref="Engine.Dispose"/>, and the callback can end the engine itself meanwhile.
    /// </summary>
    [Test]
    public async Task ACallbackCanEndTheEngineWhileItsHostFunctionWaitsToDispose([Values] bool retire)
    {
        var engine = new Engine();
        using var called = new ManualResetEventSlim();
        var disposing = false;
        Thread? hostThread = null;
        engine.SetValue("end", new Action(() =>
        {
            called.Set();
            SpinWait.SpinUntil(
                () => Volatile.Read(ref disposing) && (hostThread!.ThreadState & ThreadState.WaitSleepJoin) != 0,
                TestBudgets.WedgeCeiling).Should().BeTrue("the host function waits for the engine, which this callback has");

            if (retire)
            {
                engine.Advanced.Retire();
            }
            else
            {
                engine.Dispose();
            }
        }));
        engine.SetValue("host", new Action<Action>(callback =>
        {
            hostThread = Thread.CurrentThread;
            var running = Task.Run(callback);
            called.Wait(TestBudgets.WedgeCeiling).Should().BeTrue();
            Volatile.Write(ref disposing, true);
            engine.Dispose();
            running.Wait(TestBudgets.WedgeCeiling).Should().BeTrue();
        }));

        var run = DedicatedThread.RunAsync(() => engine.Execute("host(() => end());"));

        (await Task.WhenAny(run, Task.Delay(TestBudgets.WedgeCeiling))).Should().BeSameAs(run, "neither thread waits for the other");
        await run;
        engine.IsDisposed.Should().BeTrue();
    }

    /// <summary>
    /// The event runs on the disposing thread rather than on the one that last ran script, which is what a
    /// handler needing the engine's thread has to marshal for itself.
    /// </summary>
    [Test]
    public void DisposedRunsOnTheThreadThatDisposes()
    {
        var engine = new Engine();
        engine.Evaluate("var x = 1;");

        var observed = 0;
        engine.Disposed += (_, _) => Volatile.Write(ref observed, Environment.CurrentManagedThreadId);

        var thread = new Thread(engine.Dispose);
        thread.Start();
        thread.Join(TimeSpan.FromSeconds(30)).Should().BeTrue();

        Volatile.Read(ref observed).Should().Be(thread.ManagedThreadId);
    }
}
