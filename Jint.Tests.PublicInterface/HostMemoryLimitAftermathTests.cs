#nullable enable

using Jint.Native;
using Jint.Native.Promise;
using Jint.Runtime;
using Jint.Runtime.Interop;
using Jint.Runtime.Modules;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// A call that exceeded <c>LimitMemory</c> does not make the calls after it fail, whatever it still does between the
/// moment the limit ends the pending work and the moment the call itself fails.
/// </summary>
/// <remarks>
/// That gap is real because a host function can keep the exception of a callback to itself. The script runs on until
/// something checks the budget again.
/// </remarks>
public class HostMemoryLimitAftermathTests
{
    private const int AllocationSize = 2_000_000;
    private const int Limit = 3_500_000;

    private const string Overrun = "() => { allocate(); allocate(); }";
    private const string WithinTheLimit = "() => { allocate(); }";

    /// <summary>
    /// The host function returns a promise that it settles later. The call that got it has failed by then, so settling
    /// it is nobody's failure.
    /// </summary>
    [Test]
    public void APromiseThatAFailedCallGotFromTheHostDoesNotFailLaterCalls(
        [Values("Task", "RegisterPromise")] string kind,
        [Values] bool exceeds)
    {
        var task = new TaskCompletionSource<int>();
        ManualPromise? manual = null;
        var engine = CreateEngine();
        engine.SetValue("host", new Func<Action, object>(callback =>
        {
            Caught.Exception(callback);
            if (kind == "Task")
            {
                return task.Task;
            }

            manual = engine.Tasks.RegisterPromise();
            return manual.Promise;
        }));

        var failure = Caught.Exception(() => engine.Execute(
            $"var settled = 0; host({(exceeds ? Overrun : WithinTheLimit)}).then(value => {{ settled = value; }});"));

        (failure is MemoryLimitExceededException).Should().Be(exceeds);
        Invoking(() =>
        {
            if (manual is null)
            {
                task.SetResult(7);
            }
            else
            {
                manual.Resolve(7);
            }
        }).Should().NotThrow();
        engine.Evaluate("1 + 1").AsNumber().Should().Be(2);
        engine.Evaluate("settled").AsNumber().Should().Be(exceeds ? 0 : 7);
    }

    /// <summary>
    /// The task fails with the limit that its callback exceeded. The call has been told already, and a later one is not
    /// the one to tell.
    /// </summary>
    [Test]
    public void ATaskThatFailsWithTheLimitDoesNotFailLaterCalls([Values] bool restore)
    {
        var task = new TaskCompletionSource<int>();
        Exception? exceeded = null;
        var engine = CreateEngine();
        engine.SetValue("host", new Func<Action, Task<int>>(callback =>
        {
            exceeded = Caught.Exception(callback);
            return task.Task;
        }));

        var snapshot = engine.Advanced.CaptureGlobalSnapshot();
        Invoking(() => engine.Execute($"host({Overrun});")).Should().ThrowExactly<MemoryLimitExceededException>();
        if (restore)
        {
            engine.Advanced.RestoreGlobalSnapshot(snapshot);
        }

        task.SetException(exceeded!);

        engine.Evaluate("1 + 1").AsNumber().Should().Be(2);
    }

    /// <summary>
    /// A rejection that nothing handled is reported at the end of the call that made it. A function of the host that
    /// hears of it can exceed the limit there, and keep that to itself.
    /// </summary>
    [Test]
    public void ACallFailsWhenTheReportOfItsRejectionExceedsTheLimit(
        [Values(
            "PromiseRejectionTracker"
#if NET8_0_OR_GREATER
            , "unhandledrejection"
#endif
            )]
        string channel,
        [Values("Execute", "Invoke")] string entry,
        [Values] bool exceeds)
    {
        var reports = 0;
#if NET8_0_OR_GREATER
        var engine = CreateEngine(options => options.UseWebApis());
#else
        var engine = CreateEngine();
#endif
        engine.Execute($"const callback = {(exceeds ? Overrun : WithinTheLimit)}; function reject() {{ Promise.reject(1); }}");
        var callback = engine.Evaluate("callback");
        void Hear()
        {
            reports++;
            Caught.Exception(() => engine.Invoke(callback));
        }

        if (channel == "PromiseRejectionTracker")
        {
            engine.Tasks.PromiseRejectionTracker += (_, _) => Hear();
        }
        else
        {
            engine.SetValue("hear", new ClrFunction(engine, "hear", (_, _) =>
            {
                Hear();
                return JsValue.Undefined;
            }));
            engine.Execute("addEventListener('unhandledrejection', hear);");
        }

        var failure = Caught.Exception(() =>
        {
            if (entry == "Invoke")
            {
                engine.Invoke("reject");
            }
            else
            {
                engine.Execute("reject();");
            }
        });

        reports.Should().Be(1);
        (failure is MemoryLimitExceededException).Should().Be(exceeds);
        engine.Evaluate("1 + 1").AsNumber().Should().Be(2);
    }

    /// <summary>
    /// The callback runs while no call is in progress, so it has a budget of its own and no call has been told. The next
    /// wait for the promise is.
    /// </summary>
    [Test]
    public void AWaitThatStartsAfterItsTaskFailedWithTheLimitIsTold()
    {
        var task = new TaskCompletionSource<int>();
        Action? callback = null;
        var engine = CreateEngine();
        engine.SetValue("host", new Func<Action, Task<int>>(value =>
        {
            callback = value;
            return task.Task;
        }));
        var pending = engine.Evaluate($"(async () => await host({Overrun}))()");

        task.SetException(Caught.Exception(callback!)!);

        Invoking(() => pending.UnwrapIfPromise()).Should().ThrowExactly<MemoryLimitExceededException>();
        engine.Evaluate("1 + 1").AsNumber().Should().Be(2);
    }

    /// <summary>
    /// The callback arrives while its call still runs script, and gets the engine when that is done. It uses the budget
    /// of the call, which has passed its last check by then and succeeds, so the wait is the first to be told.
    /// </summary>
    [Test]
    public void AWaitIsToldWhenTheCallbackExceededTheLimitAtTheEndOfASuccessfulCall()
    {
        var task = new TaskCompletionSource<int>();
        using var mayRun = new ManualResetEventSlim();
        using var arrives = new ManualResetEventSlim();
        Thread? thread = null;
        var engine = CreateEngine();
        engine.SetValue("schedule", new Func<Action, Task<int>>(callback =>
        {
            thread = new Thread(() =>
            {
                mayRun.Wait(TestBudgets.WedgeCeiling);
                arrives.Set();
                task.SetException(Caught.Exception(callback)!);
            })
            {
                IsBackground = true,
            };
            thread.Start();
            return task.Task;
        }));
        engine.SetValue("letTheCallbackArrive", new Action(() =>
        {
            mayRun.Set();
            arrives.Wait(TestBudgets.WedgeCeiling);
            SpinWait.SpinUntil(() => (thread!.ThreadState & ThreadState.WaitSleepJoin) != 0, TestBudgets.WedgeCeiling);
        }));

        var pending = engine.Evaluate(
            $"const running = (async () => await schedule({Overrun}))(); letTheCallbackArrive(); running");

        Invoking(() => pending.UnwrapIfPromise()).Should().ThrowExactly<MemoryLimitExceededException>();
        thread!.Join(TestBudgets.WedgeCeiling).Should().BeTrue();
        engine.Evaluate("1 + 1").AsNumber().Should().Be(2);
    }

    /// <summary>
    /// A callback that the host calls after its call failed is an entry of its own. It must not take the pending work of
    /// the calls in between with it.
    /// </summary>
    [Test]
    public void ALateCallbackOfAFailedCallLeavesTheWorkOfLaterCallsAlone()
    {
        var task = new TaskCompletionSource<int>();
        Action? callback = null;
        var engine = CreateEngine();
        engine.SetValue("keep", new Action<Action>(value => callback = value));
        engine.SetValue("host", new Func<Task<int>>(() => task.Task));
        engine.Execute("var fromCallback = 0, fromLaterCall = 0;");
        Invoking(() => engine.Execute("keep(() => { host().then(value => { fromCallback = value; }); }); allocate(); allocate();"))
            .Should().ThrowExactly<MemoryLimitExceededException>();
        engine.Execute("host().then(value => { fromLaterCall = value; });");

        callback!();
        task.SetResult(7);

        engine.Tasks.ProcessTasks();
        engine.Evaluate("[fromCallback, fromLaterCall].join()").AsString().Should().Be("7,7");
    }

    /// <summary>
    /// The engine loads a module once and lets every import of it wait for that load. A load that ended with the failed
    /// call must not be the one that a later import waits for.
    /// </summary>
    [Test]
    public void AModuleThatAFailedCallImportedAfterTheLimitCanBeImportedAgain()
    {
        var loader = new HeldModuleLoader();
        var engine = CreateEngine(options => options.UseModules(loader));
        engine.SetValue("attempt", SwallowFailures(engine));

        Invoking(() => engine.Execute($"attempt({Overrun}), import('m');"))
            .Should().ThrowExactly<MemoryLimitExceededException>();
        engine.Execute("var value = 0; import('m').then(m => { value = m.value; });");
        foreach (var load in loader.Loads)
        {
            load.SetSource("export const value = 7;");
        }

        engine.Tasks.ProcessTasks();
        engine.Evaluate("value").AsNumber().Should().Be(7);
    }

    /// <summary>
    /// The callback runs on a thread of its own, and the host keeps its failure to itself. During the call the script
    /// finds its budget used up. During the wait the budget is not looked at any more, and what the call waits for was
    /// dropped, so the wait itself has to fail instead of running into <c>PromiseTimeout</c>. Either way the task ends
    /// after the call, and the next call must not notice.
    /// </summary>
    [TestCase("EvaluateAsync", false, false)]
    [TestCase("EvaluateAsync", false, true)]
    [TestCase("EvaluateAsync", true, false)]
    [TestCase("EvaluateAsync", true, true)]
    [TestCase("InvokeAsync", false, false)]
    [TestCase("InvokeAsync", false, true)]
    [TestCase("InvokeAsync", true, false)]
    [TestCase("InvokeAsync", true, true)]
    [TestCase("UnwrapIfPromise", true, false)]
    [TestCase("UnwrapIfPromise", true, true)]
    public async Task ACallFailsWithTheLimitThatItsCallbackExceedsOnAnotherThread(
        string entry,
        bool duringTheWait,
        bool taskFails)
    {
        var task = new TaskCompletionSource<int>();
        Exception? exceeded = null;
        Task? turn = null;
        using var mayRun = new ManualResetEventSlim(initialState: !duringTheWait);
        var engine = CreateEngine();
        engine.SetValue("schedule", new Func<Action, Task<int>>(callback =>
        {
            turn = Task.Run(() =>
            {
                mayRun.Wait(TestBudgets.WedgeCeiling);
                exceeded = Caught.Exception(callback);
            });
            if (!duringTheWait)
            {
                turn.Wait(TestBudgets.WedgeCeiling);
            }

            return task.Task;
        }));
        engine.Execute($"async function run() {{ return await schedule({Overrun}); }}");

        Exception? failure;
        if (entry == "UnwrapIfPromise")
        {
            // The engine is free between the two calls. Only a job of the wait itself lets the callback start.
            var pending = engine.Evaluate("run()");
            engine.Tasks.Post(mayRun.Set);
            failure = Caught.Exception(() => pending.UnwrapIfPromise());
        }
        else
        {
            var pending = entry == "InvokeAsync" ? engine.InvokeAsync("run") : engine.EvaluateAsync("run()");
            mayRun.Set();
            failure = await Caught.ExceptionAsync(() => pending);
        }

        // The wait can end before the callback's own thread has its exception.
        await turn!;
        exceeded.Should().BeOfType<MemoryLimitExceededException>();
        failure.Should().BeOfType<MemoryLimitExceededException>().Which.Message.Should().EndWith(
            duringTheWait
                ? "This ended all pending work of the engine, so this call stopped waiting."
                : $"but is limited to {Limit}");

        if (taskFails)
        {
            task.SetException(exceeded!);
        }
        else
        {
            task.SetResult(1);
        }

        engine.Evaluate("1 + 1").AsNumber().Should().Be(2);
    }

#if NET8_0_OR_GREATER
    /// <summary>
    /// The same for what the script itself registers in the rest of the statement. A function that the host made as a
    /// <see cref="ClrFunction"/> is not followed by a check, so there is a rest. Everything is registered twice, because
    /// the first job in the queue may be what makes the call itself fail.
    /// </summary>
    [Test]
    public void WhatAFailedCallSchedulesAfterTheLimitDoesNotRun(
        [Values(
            "setTimeout(mark, 1)",
            "setInterval(mark, 1)",
            "queueMicrotask(mark)",
            "Promise.resolve().then(mark)",
            "scheduler.postTask(mark)",
            "requestIdleCallback(mark)")]
        string schedule,
        [Values] bool exceeds)
    {
        var clock = new ManualClock();
        var marks = 0;
        var engine = CreateEngine(options => options.UseWebApis(webApi => webApi.Timers.TimeProvider = clock));
        engine.SetValue("mark", new Action(() => marks++));
        engine.SetValue("attempt", SwallowFailures(engine));

        var failure = Caught.Exception(() => engine.Execute(
            $"attempt({(exceeds ? Overrun : WithinTheLimit)}), {schedule}, {schedule};"));

        (failure is MemoryLimitExceededException).Should().Be(exceeds);
        clock.Advance(5);
        Invoking(engine.Tasks.ProcessTasks).Should().NotThrow();
        marks.Should().Be(exceeds ? 0 : 2);
        engine.Evaluate("1 + 1").AsNumber().Should().Be(2);
    }
#endif

    private static ClrFunction SwallowFailures(Engine engine)
        => new(engine, "attempt", (_, arguments) =>
        {
            Caught.Exception(() => engine.Invoke(arguments[0]));
            return JsValue.Undefined;
        });

    private static Engine CreateEngine(Action<Options>? configure = null)
    {
        var engine = new Engine(options =>
        {
            options.LimitMemory(Limit);
            options.Constraints.PromiseTimeout = TestBudgets.WedgeCeiling;
            configure?.Invoke(options);
        });
        engine.SetValue("allocate", new Action(() => GC.KeepAlive(new byte[AllocationSize])));
        return engine;
    }

    private sealed class HeldModuleLoader : IAsyncModuleLoader
    {
        internal List<ModuleLoadCompletion> Loads { get; } = [];

        public ResolvedSpecifier Resolve(string? referencingModuleLocation, ModuleRequest moduleRequest)
            => new(moduleRequest, moduleRequest.Specifier, Uri: null, SpecifierType.Bare);

        public ModuleRecord LoadModule(Engine engine, ResolvedSpecifier resolved)
            => throw new InvalidOperationException("The asynchronous loader path was expected.");

        public void LoadModuleAsync(Engine engine, ResolvedSpecifier resolved, ModuleLoadCompletion completion)
            => Loads.Add(completion);
    }

#if NET8_0_OR_GREATER
    private sealed class ManualClock : TimeProvider
    {
        private long _timestamp;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _timestamp;

        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(_timestamp);

        internal void Advance(int milliseconds) => _timestamp += milliseconds * TimeSpan.TicksPerMillisecond;
    }
#endif
}
