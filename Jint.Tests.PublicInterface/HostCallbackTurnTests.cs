#nullable enable

using Jint.Constraints;
using Jint.Native;
using Jint.Runtime;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// What a wait for a promise or for scheduled work does when the engine's own invited guest has the engine: a
/// host callback, or the settling of a host promise, that took its turn on another thread between
/// <c>Evaluate</c> returning and the host coming back to unwrap or to pump. The wait lets it finish, within its
/// own bound; an ordinary entry of another thread still refuses the wait at once. docs/_content/guide/thread-safety.md
/// states the contract.
/// </summary>
/// <remarks>
/// No order here is left to a delay. The turn is entered before the wait is tried, and it ends when the waiting
/// thread is seen blocked (<see cref="WaitUntilBlocked"/>) or when the test says so, so a wait that is refused
/// reports its refusal while the turn is provably still in progress.
/// </remarks>
public class HostCallbackTurnTests
{
    private static readonly TimeSpan Ceiling = TestBudgets.WedgeCeiling;

    private const string ConcurrentUseMessage = "*already in use by another thread or has an asynchronous operation in progress*";

    /// <summary>
    /// An engine with a promise that only a turn on another thread settles, and that turn, which stays inside
    /// the engine until it is let go.
    /// </summary>
    private sealed class HeldTurn : IDisposable
    {
        private readonly ManualResetEventSlim _entered = new();
        private readonly ManualResetEventSlim _letGo = new();
        private readonly Thread _thread;
        private Action? _inside;

        internal Engine Engine { get; }

        internal JsValue Promise { get; }

        internal Exception? Failure { get; private set; }

        internal HeldTurn(bool settle = false, Action<Options>? configure = null)
        {
            Engine = new Engine(options =>
            {
                options.Constraints.PromiseTimeout = Ceiling;
                configure?.Invoke(options);
            });

            Engine.SetValue("hold", new Action(() =>
            {
                _entered.Set();
                _letGo.Wait(Ceiling);
                _inside?.Invoke();
            }));

            Action turn;
            if (settle)
            {
                var manual = Engine.Tasks.RegisterPromise();
                Engine.SetValue("settledElsewhere", manual.Promise);
                Promise = Engine.Evaluate("settledElsewhere.then(value => { hold(); return value; })");
                turn = () => manual.Resolve(42);
            }
            else
            {
                Action? callback = null;
                Engine.SetValue("later", new Action<Action>(c => callback = c));
                Promise = Engine.Evaluate("new Promise(resolve => later(() => { hold(); resolve(42); }))");
                turn = callback!;
            }

            _thread = new Thread(() => Failure = Caught.Exception(turn)) { IsBackground = true, Name = "the turn" };
            _thread.Start();
            _entered.Wait(Ceiling).Should().BeTrue("the turn has to be inside the engine before anything is tried");
        }

        internal void LetGo() => _letGo.Set();

        /// <summary>Lets the turn go, to do something before it leaves the engine.</summary>
        internal void LetGoAndRun(Action inside)
        {
            _inside = inside;
            LetGo();
        }

        /// <summary>
        /// Lets the turn go once <paramref name="waiter"/> is blocked, or has already come back.
        /// </summary>
        /// <param name="waiter">The thread that is about to wait for the promise.</param>
        /// <param name="cameBack">Whether its wait has ended.</param>
        /// <param name="inside">What the turn does then, before it leaves the engine.</param>
        internal void LetGoOnceBlocked(Thread waiter, Func<bool> cameBack, Action? inside = null)
        {
            LetGoAndRun(() =>
            {
                WaitUntilBlocked(waiter, cameBack);
                inside?.Invoke();
            });
        }

        internal void Join() => HostCallbackTurnTests.Join(_thread);

        public void Dispose()
        {
            LetGo();
            _thread.Join(Ceiling);
            _entered.Dispose();
            _letGo.Dispose();
        }
    }

    /// <summary>
    /// The thread <see cref="WaitUntilBlocked"/> is looking at, for <see cref="Join"/> to name. The tests of a
    /// fixture run one after another.
    /// </summary>
    private static volatile Thread? _watched;

    /// <summary>
    /// Returns once <paramref name="thread"/> is blocked in a wait, which for a thread inside a Jint call means
    /// that Jint made it wait, or once <paramref name="done"/> says there is nothing left to wait for.
    /// </summary>
    /// <remarks>
    /// Only for a wait that blocks until something ends it. One that polls spins before it blocks each time, and on
    /// a loaded machine the spinning can use up every interval, so that the thread is never seen blocked.
    /// </remarks>
    private static void WaitUntilBlocked(Thread thread, Func<bool> done)
    {
        _watched = thread;
        SpinWait.SpinUntil(() => done() || (thread.ThreadState & ThreadState.WaitSleepJoin) != 0, Ceiling);
        _watched = null;
    }

    private static void Join(Thread thread)
    {
        var ended = thread.Join(Ceiling);
        var watched = _watched;
        ended.Should().BeTrue(
            "{0} has to end; it is {1}, and {2}",
            thread.Name,
            thread.ThreadState,
            watched is null ? "no thread is being watched" : $"{watched.Name}, watched until it blocks, is {watched.ThreadState}");
    }

    /// <summary>
    /// Runs the wait on a thread of its own, so that the turn can watch that thread and nothing else blocks it.
    /// </summary>
    /// <param name="turn">The turn that has the engine, let go once the wait is blocked.</param>
    /// <param name="wait">The wait.</param>
    /// <param name="inside">What the turn does before it leaves the engine.</param>
    /// <param name="afterwards">What ends the wait, when the turn does not.</param>
    private static (T? Value, Exception? Failure) WaitWhileHeld<T>(
        HeldTurn turn,
        Func<T> wait,
        Action? inside = null,
        Action? afterwards = null)
    {
        T? value = default;
        Exception? failure = null;
        var done = false;
        var waiter = new Thread(() =>
        {
            failure = Caught.Exception(() => { value = wait(); });
            Volatile.Write(ref done, true);
        })
        { IsBackground = true, Name = "the wait" };

        waiter.Start();
        turn.LetGoOnceBlocked(waiter, () => Volatile.Read(ref done), inside);
        turn.Join();
        afterwards?.Invoke();
        Join(waiter);
        return (value, failure);
    }

    [TestCase(false, TestName = "UnwrapIfPromiseWaitsForACallbackThatHasTheEngine")]
    [TestCase(true, TestName = "UnwrapIfPromiseWaitsForASettleThatHasTheEngine")]
    public void UnwrapIfPromiseWaitsForTheTurn(bool settle)
    {
        using var turn = new HeldTurn(settle);

        var (value, failure) = WaitWhileHeld(turn, () => turn.Promise.UnwrapIfPromise(Ceiling));

        failure.Should().BeNull();
        turn.Failure.Should().BeNull();
        value!.AsNumber().Should().Be(42);
        turn.Engine.Evaluate("1 + 1").AsNumber().Should().Be(2);
    }

    /// <summary>
    /// The asynchronous form waits without blocking: it hands its task back while the turn is still inside.
    /// </summary>
    [TestCase(false, TestName = "UnwrapIfPromiseAsyncWaitsForACallbackThatHasTheEngine")]
    [TestCase(true, TestName = "UnwrapIfPromiseAsyncWaitsForASettleThatHasTheEngine")]
    public async Task UnwrapIfPromiseAsyncWaitsForTheTurn(bool settle)
    {
        using var turn = new HeldTurn(settle);

        var pending = turn.Promise.UnwrapIfPromiseAsync();
        pending.IsCompleted.Should().BeFalse();
        turn.LetGo();

        (await pending).AsNumber().Should().Be(42);
        turn.Join();
        turn.Failure.Should().BeNull();
        turn.Engine.Evaluate("1 + 1").AsNumber().Should().Be(2);
    }

    /// <summary>
    /// The turn exceeds the memory limit after the wait began and before the wait has the engine. That ends what the
    /// wait is for, and only the turn's own thread gets the exception, so the wait has to fail with it as well instead
    /// of running into its timeout.
    /// </summary>
    [TestCase(false, TestName = "UnwrapIfPromiseFailsWithTheLimitThatTheTurnItWaitsForExceeds")]
    [TestCase(true, TestName = "UnwrapIfPromiseAsyncFailsWithTheLimitThatTheTurnItWaitsForExceeds")]
    public async Task UnwrappingFailsWithTheLimitThatTheTurnExceeds(bool asynchronous)
    {
        using var turn = new HeldTurn(configure: options =>
        {
            options.Constraints.PromiseTimeout = TimeSpan.FromSeconds(20);
            options.LimitMemory(1_000_000);
        });

        Exception? failure;
        if (asynchronous)
        {
            var pending = turn.Promise.UnwrapIfPromiseAsync();
            turn.LetGoAndRun(Overrun);
            failure = await Caught.ExceptionAsync(() => pending);
            turn.Join();
        }
        else
        {
            (_, failure) = WaitWhileHeld(turn, () => turn.Promise.UnwrapIfPromise(), Overrun);
        }

        turn.Failure.Should().BeOfType<MemoryLimitExceededException>();
        failure.Should().BeOfType<MemoryLimitExceededException>()
            .Which.Message.Should().EndWith("This ended all pending work of the engine, so this call stopped waiting.");
        turn.Engine.Evaluate("1 + 1").AsNumber().Should().Be(2);

        void Overrun()
        {
            GC.KeepAlive(new byte[2_000_000]);
            turn.Engine.Constraints.Check();
        }
    }

    /// <summary>
    /// A pump that starts during the turn waits for it, and then for work. The ceilings are the two that need a
    /// bound of the wait's own: none at all, and one longer than any single wait of the runtime can be.
    /// </summary>
    [TestCase(false, true, TestName = "WaitForScheduledWorkWaitsForACallbackThatHasTheEngine")]
    [TestCase(true, false, TestName = "WaitForScheduledWorkWaitsForASettleThatHasTheEngine")]
    public void WaitForScheduledWorkWaitsForTheTurn(bool settle, bool noCeiling)
    {
        using var turn = new HeldTurn(settle);
        var ran = false;

        var (available, failure) = WaitWhileHeld(
            turn,
            () => turn.Engine.Tasks.WaitForScheduledWork(noCeiling ? Timeout.InfiniteTimeSpan : TimeSpan.MaxValue),
            afterwards: () => turn.Engine.Tasks.Post(() => ran = true));

        failure.Should().BeNull();
        turn.Failure.Should().BeNull();
        available.Should().BeTrue();
        turn.Engine.Tasks.ProcessTasks();
        ran.Should().BeTrue();
        turn.Promise.UnwrapIfPromise(Ceiling).AsNumber().Should().Be(42);
    }

    [TestCase(false, true, TestName = "WaitForScheduledWorkAsyncWaitsForACallbackThatHasTheEngine")]
    [TestCase(true, false, TestName = "WaitForScheduledWorkAsyncWaitsForASettleThatHasTheEngine")]
    public async Task WaitForScheduledWorkAsyncWaitsForTheTurn(bool settle, bool noCeiling)
    {
        using var turn = new HeldTurn(settle);
        var ran = false;

        var pending = turn.Engine.Tasks.WaitForScheduledWorkAsync(noCeiling ? Timeout.InfiniteTimeSpan : TimeSpan.MaxValue);
        pending.IsCompleted.Should().BeFalse();
        turn.LetGo();
        turn.Join();
        turn.Engine.Tasks.Post(() => ran = true);

        (await pending).Should().BeTrue();
        turn.Failure.Should().BeNull();
        turn.Engine.Tasks.ProcessTasks();
        ran.Should().BeTrue();
        turn.Promise.UnwrapIfPromise(Ceiling).AsNumber().Should().Be(42);
    }

    [TestCase(false, TestName = "ProcessTasksWaitsForACallbackThatHasTheEngine")]
    [TestCase(true, TestName = "ProcessTasksWaitsForASettleThatHasTheEngine")]
    public void ProcessTasksWaitsForTheTurn(bool settle)
    {
        using var turn = new HeldTurn(settle);
        var ran = false;
        turn.Engine.Tasks.Post(() => ran = true);

        var (_, failure) = WaitWhileHeld(turn, () =>
        {
            turn.Engine.Tasks.ProcessTasks();
            return true;
        });

        failure.Should().BeNull();
        turn.Failure.Should().BeNull();
        ran.Should().BeTrue();
    }

    /// <summary>
    /// The ceiling of a pump covers its wait for the turn. One that allows no waiting answers at once that there
    /// is nothing to run, which is true for as long as the turn has the engine.
    /// </summary>
    [TestCase(50)]
    [TestCase(0)]
    public async Task ThePumpsCeilingCoversTheWaitForTheTurn(int milliseconds)
    {
        using var turn = new HeldTurn();
        var ceiling = TimeSpan.FromMilliseconds(milliseconds);

        turn.Engine.Tasks.WaitForScheduledWork(ceiling).Should().BeFalse();
        (await turn.Engine.Tasks.WaitForScheduledWorkAsync(ceiling)).Should().BeFalse();

        turn.LetGo();
        turn.Join();
        turn.Failure.Should().BeNull("a wait that gave up leaves the turn alone");
    }

    /// <summary>
    /// <c>ProcessTasks</c> names no bound, so a turn that does not end, perhaps because it waits for this very
    /// thread, is reported once <c>PromiseTimeout</c> has passed.
    /// </summary>
    [Test]
    public void ProcessTasksWaitsForTheTurnNoLongerThanThePromiseTimeout()
    {
        using var turn = new HeldTurn(configure: options => options.Constraints.PromiseTimeout = TimeSpan.FromMilliseconds(50));

        Invoking(() => turn.Engine.Tasks.ProcessTasks())
            .Should().ThrowExactly<InvalidOperationException>().WithMessage(ConcurrentUseMessage);

        turn.LetGo();
        turn.Join();
        turn.Failure.Should().BeNull();
        turn.Engine.Tasks.ProcessTasks();
    }

    /// <summary>
    /// A retired engine has nothing to wait for or to run. The pump says so without throwing, as it does when no
    /// callback is involved; the unwrap has a value to deliver and cannot.
    /// </summary>
    [Test]
    public async Task AnEngineRetiredDuringTheTurnEndsTheWaitForIt()
    {
        using (var turn = new HeldTurn())
        {
            turn.Engine.Advanced.Retire();
            var (available, failure) = WaitWhileHeld(turn, () => turn.Engine.Tasks.WaitForScheduledWork(Ceiling));

            failure.Should().BeNull();
            available.Should().BeFalse();
            turn.Engine.Tasks.ProcessTasks();
        }

        using (var turn = new HeldTurn())
        {
            var parked = turn.Engine.Tasks.WaitForScheduledWorkAsync(Ceiling);
            turn.Engine.Advanced.Retire();
            turn.LetGo();

            (await parked).Should().BeFalse();
        }

        using (var turn = new HeldTurn())
        {
            var unwrapped = turn.Promise.UnwrapIfPromiseAsync();
            turn.Engine.Advanced.Retire();
            turn.LetGo();

            await Awaiting(() => unwrapped).Should().ThrowAsync<InvalidOperationException>().WithMessage("*retired*");
        }
    }

    /// <summary>
    /// The wait for the turn is part of the wait the caller bounded, so it ends on that bound with the turn
    /// still inside, and the promise can be unwrapped once the turn is over.
    /// </summary>
    [Test]
    public void TheTimeoutCoversTheWaitForTheTurn()
    {
        using var turn = new HeldTurn();

        Invoking(() => turn.Promise.UnwrapIfPromise(TimeSpan.FromMilliseconds(50)))
            .Should().ThrowExactly<PromiseRejectedException>().WithMessage("*Timeout of 00:00:00.0500000 reached*");

        turn.LetGo();
        turn.Join();
        turn.Failure.Should().BeNull("a wait that gave up leaves the turn alone");
        turn.Promise.UnwrapIfPromise(Ceiling).AsNumber().Should().Be(42);
    }

    [Test]
    public async Task TheTimeoutCoversTheAsynchronousWaitForTheTurn()
    {
        using var turn = new HeldTurn(configure: options => options.Constraints.PromiseTimeout = TimeSpan.FromMilliseconds(50));

        await Awaiting(() => turn.Promise.UnwrapIfPromiseAsync())
            .Should().ThrowExactlyAsync<PromiseRejectedException>().WithMessage("*Timeout of 00:00:00.0500000 reached*");

        turn.LetGo();
        turn.Join();
        turn.Failure.Should().BeNull("a wait that gave up leaves the turn alone");
        (await turn.Promise.UnwrapIfPromiseAsync()).AsNumber().Should().Be(42);
    }

    [Test]
    public async Task TheCallersTokenEndsTheWaitForTheTurn()
    {
        using var turn = new HeldTurn();
        using var request = new CancellationTokenSource();
        request.Cancel();

        Invoking(() => turn.Promise.UnwrapIfPromise(request.Token))
            .Should().Throw<OperationCanceledException>().Which.CancellationToken.Should().Be(request.Token);
        (await Awaiting(() => turn.Promise.UnwrapIfPromiseAsync(request.Token))
            .Should().ThrowAsync<OperationCanceledException>()).Which.CancellationToken.Should().Be(request.Token);
        Invoking(() => turn.Engine.Tasks.WaitForScheduledWork(Ceiling, request.Token))
            .Should().Throw<OperationCanceledException>().Which.CancellationToken.Should().Be(request.Token);
        (await Awaiting(() => turn.Engine.Tasks.WaitForScheduledWorkAsync(Ceiling, request.Token))
            .Should().ThrowAsync<OperationCanceledException>()).Which.CancellationToken.Should().Be(request.Token);
    }

    [Test]
    public async Task ACancelledEngineEndsTheWaitForTheTurn()
    {
        using var shutdown = new CancellationTokenSource();
        using var turn = new HeldTurn(configure: options => options.ObserveCancellation(shutdown.Token));
        shutdown.Cancel();

        Invoking(() => turn.Promise.UnwrapIfPromise(Ceiling)).Should().ThrowExactly<ExecutionCanceledException>();
        Invoking(() => turn.Engine.Tasks.WaitForScheduledWork(Ceiling)).Should().ThrowExactly<ExecutionCanceledException>();
        Invoking(() => turn.Engine.Tasks.ProcessTasks()).Should().ThrowExactly<ExecutionCanceledException>();
        await Awaiting(() => turn.Promise.UnwrapIfPromiseAsync()).Should().ThrowExactlyAsync<ExecutionCanceledException>();
        await Awaiting(() => turn.Engine.Tasks.WaitForScheduledWorkAsync(Ceiling)).Should().ThrowExactlyAsync<ExecutionCanceledException>();
    }

#if NET8_0_OR_GREATER
    /// <summary>
    /// What is left of the timeout is too short to block for, so nothing but the wait itself can look at the token.
    /// A loaded machine does the same to an ordinary timeout.
    /// </summary>
    [Test]
    public void ACancellationIsSeenByAWaitThatNeverBlocks()
    {
        var clock = new AlmostExpiredClock();
        using var shutdown = new CancellationTokenSource();
        using var turn = new HeldTurn(configure: options =>
        {
            options.Constraints.TimeProvider = clock;
            options.ObserveCancellation(shutdown.Token);
        });
        shutdown.Cancel();

        clock.Arm();
        Invoking(() => turn.Promise.UnwrapIfPromise(AlmostExpiredClock.Timeout)).Should().ThrowExactly<ExecutionCanceledException>();
        clock.Arm();
        Invoking(() => turn.Engine.Tasks.WaitForScheduledWork(AlmostExpiredClock.Timeout)).Should().ThrowExactly<ExecutionCanceledException>();
    }

    /// <summary>
    /// Once armed, it stands still with less than one <see cref="TimeSpan"/> tick of <see cref="Timeout"/> left. The
    /// timeout passes only after many more reads than a wait needs that sees its token.
    /// </summary>
    private sealed class AlmostExpiredClock : TimeProvider
    {
        internal static readonly TimeSpan Timeout = TimeSpan.FromTicks(1);

        private int _reads = int.MinValue;

        public override long TimestampFrequency => 1_000_000_000;

        public override long GetTimestamp() => Interlocked.Increment(ref _reads) switch
        {
            <= 1 => 0,
            < 1_000 => 50,
            _ => long.MaxValue / 4,
        };

        internal void Arm() => Volatile.Write(ref _reads, 0);
    }
#endif

    /// <summary>
    /// The other half of the contract: script an ordinary entry started on another thread has undertaken
    /// nothing, so nobody waits for it. Every wait reports it while that entry is still inside.
    /// </summary>
    [Test]
    public void AnOrdinaryEntryOfAnotherThreadIsNotWaitedFor()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var engine = new Engine();
        engine.SetValue("block", new Action(() =>
        {
            entered.Set();
            release.Wait(Ceiling);
        }));
        var promise = engine.Evaluate("new Promise(() => {})");
        var running = DedicatedThread.RunAsync(() => engine.Execute("block()"));
        try
        {
            entered.Wait(Ceiling).Should().BeTrue();

            Invoking(() => promise.UnwrapIfPromise(Ceiling))
                .Should().ThrowExactly<InvalidOperationException>().WithMessage(ConcurrentUseMessage);
            Invoking(() => { _ = promise.UnwrapIfPromiseAsync(); })
                .Should().ThrowExactly<InvalidOperationException>().WithMessage(ConcurrentUseMessage);
            Invoking(() => engine.Tasks.WaitForScheduledWork(Ceiling))
                .Should().ThrowExactly<InvalidOperationException>().WithMessage(ConcurrentUseMessage);
            Invoking(() => { _ = engine.Tasks.WaitForScheduledWorkAsync(Ceiling); })
                .Should().ThrowExactly<InvalidOperationException>().WithMessage(ConcurrentUseMessage);
            Invoking(() => engine.Tasks.ProcessTasks())
                .Should().ThrowExactly<InvalidOperationException>().WithMessage(ConcurrentUseMessage);
        }
        finally
        {
            release.Set();
        }

        running.Wait(Ceiling).Should().BeTrue();
    }

    /// <summary>
    /// An entry that starts new work is not a wait: it is refused while a callback has the engine, as it is
    /// while anything else does.
    /// </summary>
    [Test]
    public void AnEntryThatStartsNewWorkIsRefusedDuringTheTurn()
    {
        using var turn = new HeldTurn();

        Invoking(() => turn.Engine.Evaluate("1"))
            .Should().ThrowExactly<InvalidOperationException>().WithMessage(ConcurrentUseMessage);
        Invoking(() => turn.Engine.Modules.Import("anything"))
            .Should().ThrowExactly<InvalidOperationException>().WithMessage(ConcurrentUseMessage);
        Invoking(() => { _ = turn.Engine.Modules.ImportAsync("anything"); })
            .Should().ThrowExactly<InvalidOperationException>().WithMessage(ConcurrentUseMessage);
    }

    /// <summary>
    /// A drain that waits for one callback is outstanding, which is all a second callback needs to be served.
    /// It arrives while the first is still inside, before the drain could open its admission window.
    /// </summary>
    [TestCase(false, TestName = "ASecondCallbackIsServedWhileTheUnwrapIsBehindTheFirst")]
    [TestCase(true, TestName = "ASecondCallbackIsServedWhileThePumpIsBehindTheFirst")]
    public void ASecondCallbackIsServedWhileTheWaitIsBehindTheFirst(bool pump)
    {
        using var turn = new HeldTurn();
        Action? second = null;
        var served = false;
        Exception? refusal = null;
        Thread? secondThread = null;

        // Runs inside the first turn, on its thread, so it may use the engine.
        void DispatchTheSecond()
        {
            turn.Engine.SetValue("alsoLater", new Action<Action>(c => second = c));
            turn.Engine.SetValue("markServed", new Action(() => served = true));
            turn.Engine.Execute("alsoLater(() => markServed())");

            var ended = false;
            secondThread = new Thread(() =>
            {
                refusal = Caught.Exception(second!);
                Volatile.Write(ref ended, true);
            })
            { IsBackground = true, Name = "the second callback" };
            secondThread.Start();
            WaitUntilBlocked(secondThread, () => Volatile.Read(ref ended));
        }

        var (_, failure) = WaitWhileHeld(
            turn,
            () => pump ? turn.Engine.Tasks.WaitForScheduledWork(Ceiling) : turn.Promise.UnwrapIfPromise(Ceiling).AsNumber() == 42,
            DispatchTheSecond,
            afterwards: () =>
            {
                Join(secondThread!);
                turn.Engine.Tasks.Post(static () => { });
            });

        failure.Should().BeNull();
        refusal.Should().BeNull("the drain it could wait for was outstanding");
        served.Should().BeTrue();
    }

    /// <summary>
    /// The end of a drain: the promise has settled and the window is closed, but a callback it admitted still
    /// runs, and another one arrives. The first is dispatched from the drain's own last turn, so the drain
    /// finds it outstanding when it closes, and it dispatches the second once the drain is blocked on that.
    /// </summary>
    [Test]
    public void ACallbackThatArrivesWhileTheDrainIsEndingIsServed()
    {
        var engine = new Engine(options => options.Constraints.PromiseTimeout = Ceiling);
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Action? first = null;
        Action? second = null;
        Thread? waiter = null;
        var unwrapped = false;
        var served = false;
        var threads = new List<(Thread Thread, Func<Exception?> Refusal)>();

        void DispatchAndWaitUntilBlocked(Action callback, string name)
        {
            var ended = false;
            Exception? refusal = null;
            var thread = new Thread(() =>
            {
                refusal = Caught.Exception(callback);
                Volatile.Write(ref ended, true);
            })
            { IsBackground = true, Name = name };
            threads.Add((thread, () => refusal));
            thread.Start();
            WaitUntilBlocked(thread, () => Volatile.Read(ref ended));
        }

        engine.SetValue("later", new Action<Action, Action>((a, b) => (first, second) = (a, b)));
        engine.SetValue("gate", new Func<Task>(() => gate.Task));
        engine.SetValue("dispatchFirst", new Action(() => DispatchAndWaitUntilBlocked(first!, "the first callback")));
        engine.SetValue("dispatchSecondOnceTheDrainIsClosing", new Action(() =>
        {
            WaitUntilBlocked(waiter!, () => Volatile.Read(ref unwrapped));
            DispatchAndWaitUntilBlocked(second!, "the second callback");
        }));
        engine.SetValue("markServed", new Action(() => served = true));

        var promise = engine.Evaluate("""
            later(() => dispatchSecondOnceTheDrainIsClosing(), () => markServed());
            (async () => {
                await gate();
                dispatchFirst();
                return 42;
            })();
            """);

        JsValue? value = null;
        Exception? failure = null;
        waiter = new Thread(() =>
        {
            failure = Caught.Exception(() => { value = promise.UnwrapIfPromise(Ceiling); });
            Volatile.Write(ref unwrapped, true);
        })
        { IsBackground = true, Name = "the drain" };

        // The drain runs this first, so once it has run, whatever the gate lets through runs in the drain too.
        using var draining = new ManualResetEventSlim();
        engine.Tasks.Post(draining.Set);
        waiter.Start();
        draining.Wait(Ceiling).Should().BeTrue("a drain runs what is queued");
        gate.SetResult(true);

        Join(waiter);
        failure.Should().BeNull();
        value!.AsNumber().Should().Be(42);
        threads.Should().HaveCount(2);
        foreach (var (thread, refusal) in threads)
        {
            Join(thread);
            refusal().Should().BeNull("the drain was outstanding when the callback arrived");
        }

        served.Should().BeTrue();
    }

    /// <summary>
    /// The callback comes after the asynchronous wait has begun, and belongs to the <c>Evaluate</c> that made
    /// the promise - the only operation that could have handed it out. The wait admits it, as the blocking one
    /// always has.
    /// </summary>
    [Test]
    public async Task UnwrapIfPromiseAsyncAdmitsTheCallbackOfTheEvaluationThatMadeThePromise()
    {
        var engine = new Engine(options => options.Constraints.PromiseTimeout = Ceiling);
        Action? callback = null;
        engine.SetValue("later", new Action<Action>(c => callback = c));
        var promise = engine.Evaluate("new Promise(resolve => later(() => resolve(42)))");

        var pending = promise.UnwrapIfPromiseAsync();
        await DedicatedThread.RunAsync(() => callback!());

        (await pending).AsNumber().Should().Be(42);
        engine.Evaluate("1 + 1").AsNumber().Should().Be(2);
    }

    /// <summary>
    /// A callback that settles the awaited promise itself queues no job, so the end of its turn is the only
    /// thing that can wake the wait.
    /// </summary>
    [Test]
    public async Task ACallbackThatSettlesTheAwaitedPromiseWakesEvaluateAsync()
    {
        var engine = new Engine(options => options.Constraints.PromiseTimeout = Ceiling);
        Action? callback = null;
        engine.SetValue("later", new Action<Action>(c => callback = c));

        var pending = engine.EvaluateAsync("new Promise(resolve => later(() => resolve(42)))");
        pending.IsCompleted.Should().BeFalse();
        await DedicatedThread.RunAsync(() => callback!());

        (await pending).AsNumber().Should().Be(42);
        engine.Evaluate("1 + 1").AsNumber().Should().Be(2);
    }

    /// <summary>
    /// A callback that has to wait for its engine just as the entry that handed it out ends. The first one that
    /// ever waits for an engine is the one that can be missed.
    /// </summary>
    [Test]
    public void ACallbackThatArrivesAsTheEntryEndsIsWoken()
    {
        var script = Engine.PrepareScript("later(() => { }); hold();");

        MeetOnManyEngines(arrive =>
        {
            Action? callback = null;
            var engine = new Engine();
            engine.SetValue("later", new Action<Action>(c => callback = c));

            // One that comes only when the entry is over already may be refused. It may not be left waiting.
            engine.SetValue("hold", new Action(() => arrive(() => Caught.Exception(callback!))));
            engine.Execute(script);
        });
    }

    /// <summary>
    /// A wait that finds a callback in the engine just as that callback ends.
    /// </summary>
    [Test]
    public void AWaitThatArrivesAsTheTurnEndsIsWoken()
    {
        var script = Engine.PrepareScript("new Promise(resolve => later(() => { hold(); resolve(42); }))");

        MeetOnManyEngines(arrive =>
        {
            Action? callback = null;
            JsValue? promise = null;
            var engine = new Engine();
            engine.SetValue("later", new Action<Action>(c => callback = c));
            engine.SetValue("hold", new Action(() => arrive(() => promise!.UnwrapIfPromise(Ceiling))));
            promise = engine.Evaluate(script);
            callback!();
        });
    }

    /// <summary>
    /// Has a second thread arrive at an engine that is just being let go. A wake-up can be missed only within some
    /// nanoseconds, so the two meet on many engines, a little earlier or later on each.
    /// </summary>
    /// <param name="occupy">
    /// Occupies an engine of its own, and calls its argument from inside with what the other thread is to do.
    /// </param>
    private static void MeetOnManyEngines(Action<Action<Action>> occupy)
    {
        const int Engines = 20_000;
        const int DelaySteps = 300;

        // On a loaded machine every meeting can cost a time slice, so their number alone must not decide how long
        // this takes.
        var meetingTime = TimeSpan.FromSeconds(5);

        Action? offered = null;
        var stopped = false;

        void SpinUntil(Func<bool> condition)
        {
            for (var spins = 1; !condition() && !Volatile.Read(ref stopped); spins++)
            {
                if (spins % 1_000 == 0)
                {
                    Thread.Yield();
                }
            }
        }

        void RunOccupants()
        {
            var meeting = System.Diagnostics.Stopwatch.StartNew();
            for (var i = 0; i < Engines && meeting.Elapsed < meetingTime; i++)
            {
                var delay = i % DelaySteps;
                occupy(arrival =>
                {
                    Volatile.Write(ref offered, arrival);
                    SpinUntil(() => Volatile.Read(ref offered) is null);
                    Thread.SpinWait(delay);
                });
            }
        }

        void RunArrivals()
        {
            while (true)
            {
                Action? arrival = null;
                SpinUntil(() => (arrival = Volatile.Read(ref offered)) is not null);
                if (arrival is null)
                {
                    return;
                }

                Volatile.Write(ref offered, null);
                arrival();
            }
        }

        Task UntilStopped(Action run) => DedicatedThread.RunAsync(() =>
        {
            try
            {
                run();
            }
            finally
            {
                Volatile.Write(ref stopped, true);
            }
        });

        try
        {
            Task.WaitAll([UntilStopped(RunOccupants), UntilStopped(RunArrivals)], Ceiling)
                .Should().BeTrue("letting go of an engine wakes whoever waits for it");
        }
        finally
        {
            Volatile.Write(ref stopped, true);
        }
    }
}
