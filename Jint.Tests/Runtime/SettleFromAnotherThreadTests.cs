#nullable enable

using System.Collections.Concurrent;
using System.Diagnostics;
using Jint.Native;
using Jint.Native.Promise;
using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// A registered promise that a thread other than the engine's settles. The settling thread runs the jobs
/// itself when the engine is idle, and leaves them to the thread that is in the engine when it is not.
/// </summary>
public class SettleFromAnotherThreadTests
{
    [Fact]
    public void ReactionWaitsForTheScriptAndRunsOnItsThread()
    {
        var engine = CreateEngine();
        var log = Log(engine);
        var gate = Gate(engine);
        var reactionThread = 0;
        engine.SetValue("react", new Action(() => reactionThread = Environment.CurrentManagedThreadId));
        SettleElsewhere(engine, () => gate.Resolve(1));

        engine.Execute("""
            gate.then(() => { react(); log('reaction'); });
            settleElsewhere();
            log('script');
            """);

        log.Should().Equal("script", "reaction");
        reactionThread.Should().Be(Environment.CurrentManagedThreadId);
    }

    [Fact]
    public void PromiseRegisteredByTheRunningScriptWaitsForItToo()
    {
        // The engine's first registered promise, so the call began before there was a turn to take.
        var engine = CreateEngine();
        var log = Log(engine);
        ManualPromise? gate = null;
        engine.SetValue("open", new Func<JsValue>(() => (gate = engine.Advanced.RegisterPromise()).Promise));
        SettleElsewhere(engine, () => gate!.Resolve(1));

        engine.Execute("open().then(() => log('reaction')); settleElsewhere(); log('script');");
        log.Should().Equal("script", "reaction");

        // And that entry let go: a settle on the idle engine runs at once, on the thread that settles.
        engine.Execute("open().then(() => log('next reaction'));");
        OnAnotherThread(() => gate!.Resolve(1));
        log.Should().Equal("script", "reaction", "next reaction");
    }

    [Fact]
    public void AnEntryThatDrainsNothingRunsWhatASettleLeft()
    {
        // Invoke has no drain of its own, so this is a settle after a script's last drain, made certain.
        var engine = CreateEngine();
        var log = Log(engine);
        var gate = Gate(engine);
        SettleElsewhere(engine, () => gate.Resolve(1));
        engine.Execute("gate.then(() => log('reaction')); function f() { settleElsewhere(); log('function'); }");

        engine.Invoke("f");

        log.Should().Equal("function", "reaction");
    }

    [Fact]
    public void TheScriptOfAShadowRealmIsWaitedForToo()
    {
        var engine = CreateEngine();
        var log = Log(engine);
        var gate = Gate(engine);
        engine.Execute("gate.then(() => log('reaction'));");
        var shadowRealm = engine.Intrinsics.ShadowRealm.Construct();
        shadowRealm.SetValue("settleElsewhere", new Action(() => OnAnotherThread(() => gate.Resolve(1))));
        shadowRealm.SetValue("log", new Action<string>(log.Enqueue));

        shadowRealm.Evaluate("settleElsewhere(); log('script');");

        log.Should().Equal("script", "reaction");
    }

    [Fact]
    public void ACallThatFailsLeavesTheReactionToTheNextOne()
    {
        // The host is told of the failure first. Running more script on the way out could replace it by
        // another one, or go on after the constraint that ended the call.
        var engine = CreateEngine();
        var log = Log(engine);
        var gate = Gate(engine);
        SettleElsewhere(engine, () => gate.Resolve(1));
        engine.Execute("gate.then(() => log('reaction')); function f() { settleElsewhere(); throw new Error('f'); } function g() { }");

        Invoking(() => engine.Invoke("f")).Should().ThrowExactly<JavaScriptException>().WithMessage("f");
        log.Should().BeEmpty();

        engine.Invoke("g");
        log.Should().Equal("reaction");
    }

    [Fact]
    public async Task ABlockingWaitRunsWhatASettleLeavesIt()
    {
        var engine = CreateEngine();
        var log = Log(engine);
        var first = Gate(engine, "first");
        var second = Gate(engine, "second");
        engine.SetValue("settleSecondElsewhere", new Action(() => OnAnotherThread(() => second.Resolve(2))));
        var result = engine.Evaluate("""
            second.then(() => log('reaction'));
            first.then(x => { settleSecondElsewhere(); log('job'); return x; });
            """);

        var settling = DedicatedThread.RunAsync(() =>
        {
            Thread.Sleep(20);
            first.Resolve(1);
        });

        result.UnwrapIfPromise(TestBudgets.WedgeCeiling).AsNumber().Should().Be(1);
        await settling;
        log.Should().Equal("job", "reaction");
    }

    [Fact]
    public void ACallFromAnotherThreadMaySettleWhatABlockingWaitWaitsFor()
    {
        // The wait has the engine's turn and only this call can end it, so the call must not wait for the turn.
        // The check holds the wait until the call has returned, because nothing else keeps the two apart: a wait
        // that ran the reaction while the call was still ending would use the engine at the same time.
        var engine = CreateEngine();
        var reactionThread = 0;
        engine.SetValue("react", new Action(() => reactionThread = Environment.CurrentManagedThreadId));
        Gate(engine, "registered");
        var result = (JsPromise) engine.Evaluate("var settle; new Promise(resolve => { settle = resolve; }).then(x => { react(); return x; })");

        var checks = 0;
        var settled = engine.DrainEventLoopUntil(
            _ =>
            {
                // The wait takes the turn after its first check.
                if (++checks == 2)
                {
                    OnAnotherThread(() => engine.Execute("settle(42);"));
                    reactionThread.Should().Be(0, "the waiting thread is the one that runs jobs");
                }

                return result.State != PromiseState.Pending;
            },
            engine,
            completedEvent: null,
            TestBudgets.WedgeCeiling);

        settled.Should().BeTrue();
        result.Value.AsNumber().Should().Be(42);
        reactionThread.Should().Be(Environment.CurrentManagedThreadId, "a blocking wait runs the promise jobs on its own thread");
    }

    [Fact]
    public async Task ABlockingWaitRunsTheJobsAlsoWhileAnAsynchronousOnePends()
    {
        // The settle wakes both waits. Many runs, because either thread may be the first to look at the queue.
        for (var i = 0; i < 500; i++)
        {
            var engine = CreateEngine();
            var gate = Gate(engine);
            var reactionThreads = new ConcurrentQueue<int>();
            engine.SetValue("react", new Action(() => reactionThreads.Enqueue(Environment.CurrentManagedThreadId)));
            const string Script = "gate.then(x => { react(); return x; })";
            var pending = engine.EvaluateAsync(Script);
            var result = engine.Evaluate(Script);
            var settling = Task.Run(() =>
            {
                SpinWait.SpinUntil(() => engine.EventLoop.IsLeftToWaitingThreads, TestBudgets.WedgeCeiling);
                gate.Resolve(1);
            });

            result.UnwrapIfPromise(TestBudgets.WedgeCeiling).AsNumber().Should().Be(1);

            var waitingThread = Environment.CurrentManagedThreadId;
            reactionThreads.Should().Equal(waitingThread, waitingThread);
            (await pending).AsNumber().Should().Be(1);
            await settling;
        }
    }

    [Fact]
    public void ASettleOnTheEnginesOwnThreadStillDrainsAtOnce()
    {
        var engine = CreateEngine();
        var log = Log(engine);
        var gate = Gate(engine);
        engine.SetValue("settleHere", new Action(() => gate.Resolve(1)));

        engine.Execute("gate.then(() => log('reaction')); settleHere(); log('script');");

        log.Should().Equal("reaction", "script");
    }

    [Fact]
    public async Task ASettleDuringACallThatBeganBesideASettlingThreadIsLeftToTheCall()
    {
        var engine = CreateEngine();
        var log = Log(engine);
        var first = Gate(engine, "first");
        var second = Gate(engine, "second");
        var reactionThread = 0;
        using var inJob = new ManualResetEventSlim();
        using var mayGoOn = new ManualResetEventSlim();
        engine.SetValue("react", new Action(() => reactionThread = Environment.CurrentManagedThreadId));
        engine.SetValue("hold", new Action(() =>
        {
            inJob.Set();
            mayGoOn.Wait(TestBudgets.WedgeCeiling);
            log.Enqueue("first reaction");
        }));
        SettleElsewhere(engine, () => second.Resolve(2));
        engine.Execute("first.then(hold); second.then(() => { react(); log('second reaction'); });");

        // On an engine that is idle, so this thread runs the first reaction, and is in it when the call begins.
        var settling = DedicatedThread.RunAsync(() => first.Resolve(1));
        engine.SetValue("waitForFirst", new Action(() =>
        {
            mayGoOn.Set();
            SpinWait.SpinUntil(() => settling.IsCompleted, TestBudgets.WedgeCeiling).Should().BeTrue();
        }));
        inJob.Wait(TestBudgets.WedgeCeiling).Should().BeTrue();
        engine.Execute("settleElsewhere(); waitForFirst(); log('script');");

        await settling;
        log.Should().Equal("first reaction", "script", "second reaction");
        reactionThread.Should().Be(Environment.CurrentManagedThreadId);
    }

    [Fact]
    public void AReactionOnTheSettlingThreadMayCallBackIntoTheEngine()
    {
        var engine = CreateEngine();
        var log = Log(engine);
        var gate = Gate(engine);
        engine.SetValue("callBack", new Action(() => engine.Execute("log('nested');")));
        engine.Execute("gate.then(() => { callBack(); log('reaction'); }).then(() => log('last'));");

        OnAnotherThread(() => gate.Resolve(1));

        log.Should().Equal("nested", "reaction", "last");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AReactionThatWaitsForAnotherThreadsCallIsNotADeadlock(bool isPromiseTimeoutOff)
    {
        // As Control.Invoke does. The call must not wait for the settling thread, not even for a promise's time.
        var engine = isPromiseTimeoutOff
            ? new Engine(options => options.Constraints.PromiseTimeout = Timeout.InfiniteTimeSpan)
            : new Engine();
        var log = Log(engine);
        var gate = Gate(engine);
        engine.SetValue("callFromElsewhere", new Action(() => OnAnotherThread(() => engine.Execute("log('elsewhere');"))));
        engine.Execute("gate.then(() => { callFromElsewhere(); log('reaction'); });");

        var watch = Stopwatch.StartNew();
        gate.Resolve(1);
        log.Should().Equal("elsewhere", "reaction");
        if (!isPromiseTimeoutOff)
        {
            watch.Elapsed.Should().BeLessThan(engine.Options.Constraints.PromiseTimeout);
        }

        // That call gave the turn back: the next settle finds an idle engine and runs at once.
        var next = Gate(engine, "next");
        engine.Execute("next.then(() => log('next'));");
        OnAnotherThread(() => next.Resolve(1));
        log.Should().Equal("elsewhere", "reaction", "next");
    }

    [Fact]
    public void ProcessTasksRunsWhatASettleQueuesMeanwhile()
    {
        // It is not a call that takes the turn: here it is the event loop that lets only one thread run jobs.
        var engine = CreateEngine();
        var log = Log(engine);
        var gate = Gate(engine);
        var reactionThread = 0;
        engine.SetValue("react", new Action(() => reactionThread = Environment.CurrentManagedThreadId));
        engine.Execute("gate.then(() => { react(); log('reaction'); });");
        engine.AddToEventLoop(() =>
        {
            OnAnotherThread(() => gate.Resolve(1));
            log.Enqueue("job");
        });

        engine.Advanced.ProcessTasks();

        log.Should().Equal("job", "reaction");
        reactionThread.Should().Be(Environment.CurrentManagedThreadId);
    }

    [Fact]
    public void ACallNestedInAScriptRunsWhatASettleLeavesIt()
    {
        // The nested call drains as it ends, on the thread that is in the engine, as it does for any other job.
        var engine = CreateEngine();
        var log = Log(engine);
        var gate = Gate(engine);
        SettleElsewhere(engine, () => gate.Resolve(1));
        engine.SetValue("callBack", new Action(() => engine.Execute("settleElsewhere(); log('nested');")));

        engine.Execute("gate.then(() => log('reaction')); callBack(); log('script');");

        log.Should().Equal("nested", "reaction", "script");
    }

    [Theory]
    [InlineData("settleElsewhere(); export const value = await gate;")] // while the module's body runs
    [InlineData("settleLater(); export const value = await gate;")] // while the import waits for it
    [InlineData("settleElsewhere(); callBack(); export const value = await gate;")]
    public async Task AModuleWithTopLevelAwaitIsImported(string module)
    {
        foreach (var asynchronous in new[] { false, true })
        {
            var engine = CreateEngine();
            var gate = Gate(engine);
            SettleElsewhere(engine, () => gate.Resolve(42));
            var settling = SettleLater(engine, () => gate.Resolve(42));
            engine.SetValue("callBack", new Action(() => engine.Execute("1;")));
            engine.Modules.Add("m", module);

            var ns = asynchronous ? await engine.Modules.ImportAsync("m") : engine.Modules.Import("m");

            ns.Get("value").AsNumber().Should().Be(42);
            await settling();
        }
    }

    [Theory]
    [InlineData("settleElsewhere(); gate.then(() => wait())")]
    [InlineData("settleLater(); gate.then(() => wait())")]
    [InlineData("var waiting = wait(); settleElsewhere(); gate.then(() => waiting)")]
    public async Task AnAtomicsWaitTimesOut(string script)
    {
        // Nothing is queued when it does, so the thread that waits has to notice, with or without the turn.
        foreach (var asynchronous in new[] { false, true })
        {
            var engine = CreateEngine();
            var gate = Gate(engine);
            SettleElsewhere(engine, () => gate.Resolve(1));
            var settling = SettleLater(engine, () => gate.Resolve(1));
            engine.Execute("var i32a = new Int32Array(new SharedArrayBuffer(8)); function wait() { return Atomics.waitAsync(i32a, 0, 0, 5).value; }");

            var result = asynchronous
                ? await engine.EvaluateAsync(script)
                : engine.Evaluate(script).UnwrapIfPromise(TestBudgets.WedgeCeiling);

            result.AsString().Should().Be("timed-out");
            await settling();
        }
    }

    [Fact]
    public void AReactionThatThrowsOnTheSettlingThreadLetsGoOfTheEngine()
    {
        var engine = CreateEngine();
        var log = Log(engine);
        var gate = Gate(engine);
        engine.SetValue("fail", new Action(() => throw new InvalidOperationException("from the host")));
        engine.Execute("gate.then(() => fail());");

        OnAnotherThread(() => Invoking(() => gate.Resolve(1)).Should().ThrowExactly<InvalidOperationException>());

        engine.Execute("log('next script');");
        log.Should().Equal("next script");
    }

    // Many runs, because the overlap is a few instructions wide. A miss ends as the promise timing out.
    [Theory]
    [InlineData("(async () => await settledElsewhere())()")]
    [InlineData("settledElsewhere().then(x => x)")]
    [InlineData("settledElsewhere()")]
    public async Task ASettleThatOverlapsTheScriptIsNeverMissed(string script)
    {
        const int Runs = 4000;
        const int AtATime = 4;

        await Task.WhenAll(Enumerable.Range(0, AtATime).Select(worker => Task.Run(async () =>
        {
            for (var i = 0; i < Runs / AtATime; i++)
            {
                var engine = CreateEngine();
                var value = i * AtATime + worker;
                engine.SetValue("settledElsewhere", new Func<JsValue>(() =>
                {
                    var gate = engine.Advanced.RegisterPromise();
                    _ = Task.Run(() => gate.Resolve(value));
                    return gate.Promise;
                }));

                (await engine.EvaluateAsync(script)).AsNumber().Should().Be(value);
            }
        })));
    }

    [Fact]
    public async Task AScriptAndAReactionThatBothWorkDoNotDisturbEachOther()
    {
        // Both use the scopes and the stack of the engine all the time, so an overlap ends in a wrong result or
        // in an error such as "i is not defined".
        const int Runs = 1000;
        const int AtATime = 4;

        await Task.WhenAll(Enumerable.Range(0, AtATime).Select(_ => Task.Run(async () =>
        {
            for (var run = 0; run < Runs / AtATime; run++)
            {
                var engine = CreateEngine();
                var gate = Gate(engine);
                Task? settling = null;
                engine.SetValue("startSettling", new Action(() => settling = Task.Run(() => gate.Resolve(1))));

                engine.Execute("""
                    var a = 0, b = 0;
                    function add(n) { var s = 0; for (var i = 0; i < n; i++) { s += [i, i].length; } return s; }
                    gate.then(() => { b = add(200); });
                    startSettling();
                    a = add(400);
                    """);
                await settling!;

                engine.Evaluate("a + ',' + b").AsString().Should().Be("800,400");
            }
        })));
    }

    [Fact]
    public async Task ASettleThatNothingWaitsForIsNeverLeftInTheQueue()
    {
        // Swept over the end of the call: some settles come before its last drain, some between that drain and
        // its return, and some after it. In every case somebody has to run the reaction.
        for (var i = 0; i < 2000; i++)
        {
            var engine = CreateEngine();
            var gate = Gate(engine);
            var reacted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            engine.SetValue("react", new Action(() => reacted.SetResult(true)));
            var spins = i % 200;
            Task? settling = null;
            engine.SetValue("startSettling", new Action(() => settling = Task.Run(() =>
            {
                Thread.SpinWait(spins);
                gate.Resolve(1);
            })));

            engine.Execute("gate.then(() => react()); startSettling();");
            await settling!;

            var first = await Task.WhenAny(reacted.Task, Task.Delay(TestBudgets.WedgeCeiling));
            first.Should().BeSameAs(reacted.Task, "the reaction has to run although nothing waits for it");
        }
    }

    [Theory]
    [InlineData(1)] // before the wait has run anything or taken the turn
    [InlineData(2)] // after its last drain
    public void ABlockingWaitRunsWhatASettleLeavesAsItEnds(int endsAtCheck)
    {
        var engine = CreateEngine();
        var log = Log(engine);
        var gate = Gate(engine);
        engine.Execute("gate.then(() => log('reaction'));");

        var checks = 0;
        var settled = engine.DrainEventLoopUntil(
            _ =>
            {
                if (++checks != endsAtCheck)
                {
                    return checks > endsAtCheck;
                }

                OnAnotherThread(() => gate.Resolve(1));
                log.Should().BeEmpty("the waiting thread is the one that runs jobs");
                return true;
            },
            engine,
            completedEvent: null,
            TestBudgets.WedgeCeiling);

        settled.Should().BeTrue();
        log.Should().Equal("reaction");
    }

    [Fact]
    public async Task AJobQueuedAsAnotherThreadsDrainEndsIsNotLeft()
    {
        // The drain that queued the job is refused while the other one ends, so that one has to look again.
        const int Rounds = 100_000;
        var engine = CreateEngine();
        var loop = engine.EventLoop;
        var left = 0;
        using var barrier = new Barrier(2, _ => left += loop.IsEmpty ? 0 : 1);

        await Task.WhenAll(
            DedicatedThread.RunAsync(() =>
            {
                for (var i = 0; i < Rounds; i++)
                {
                    barrier.SignalAndWait();
                    loop.RunAvailableContinuations(engine);
                }

                barrier.SignalAndWait();
            }),
            DedicatedThread.RunAsync(() =>
            {
                for (var i = 0; i < Rounds; i++)
                {
                    barrier.SignalAndWait();
                    loop.Enqueue(static () => { });
                    loop.RunAvailableContinuations(engine);
                }

                barrier.SignalAndWait();
            }));

        left.Should().Be(0);
    }

    // A miss is reported as the promise timing out, so the budget is a ceiling and never the assertion.
    private static Engine CreateEngine()
        => new(options => options.Constraints.PromiseTimeout = TestBudgets.WedgeCeiling);

    private static ManualPromise Gate(Engine engine, string name = "gate")
    {
        var gate = engine.Advanced.RegisterPromise();
        engine.SetValue(name, gate.Promise);
        return gate;
    }

    private static ConcurrentQueue<string> Log(Engine engine)
    {
        var log = new ConcurrentQueue<string>();
        engine.SetValue("log", new Action<string>(log.Enqueue));
        return log;
    }

    /// <summary>
    /// Gives script a function that settles on another thread and returns when that thread is done.
    /// </summary>
    private static void SettleElsewhere(Engine engine, Action settle)
        => engine.SetValue("settleElsewhere", new Action(() => OnAnotherThread(settle)));

    /// <summary>
    /// Gives script a function that starts a settle on another thread and returns at once.
    /// </summary>
    /// <returns>Waits for the thread, if script has started it.</returns>
    private static Func<Task> SettleLater(Engine engine, Action settle)
    {
        var settling = Task.CompletedTask;
        engine.SetValue("settleLater", new Action(() => settling = DedicatedThread.RunAsync(() =>
        {
            Thread.Sleep(20);
            settle();
        })));
        return () => settling;
    }

    private static void OnAnotherThread(Action action)
        => DedicatedThread.Run(action, TestBudgets.WedgeCeiling, maxStackSize: DedicatedThread.DefaultStackSize);
}
