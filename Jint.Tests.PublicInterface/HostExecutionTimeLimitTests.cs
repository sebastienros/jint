#if NET8_0_OR_GREATER

#nullable enable

using Jint.Constraints;
using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Interop;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// What <c>LimitExecutionTime</c> measures: the time the engine works, never the time it waits. An entry has the
/// whole interval, and everything that runs after it without an entry of its own shares one more, until the next
/// entry. docs/_content/guide/constraints.md states the contract.
/// </summary>
/// <remarks>
/// The clock is the test's own and moves only when a test or its script says so, and no test lets time pass for
/// a wait before the engine waits. Every script runs more than the 64 statements after which the limit is
/// looked at.
/// </remarks>
public class HostExecutionTimeLimitTests
{
    private const string Loop = "for (let i = 0; i < 200; i++) { }";

    private static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(200);

    /// <summary>
    /// The engine under test. <c>spend(ms)</c> lets time pass while script runs, and <c>wait()</c> is a host task
    /// that ends when the test says so.
    /// </summary>
    private sealed class Host
    {
        private readonly ManualClock _clock = new();
        private readonly TaskCompletionSource _wait = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal Host(bool limitMemory = false)
        {
            Engine = new Engine(options =>
            {
                options.LimitExecutionTime(Limit);
                options.Constraints.TimeProvider = _clock;
                options.Constraints.PromiseTimeout = Timeout.InfiniteTimeSpan;
                options.ExperimentalFeatures = ExperimentalFeature.TaskInterop;
                if (limitMemory)
                {
                    options.LimitMemory(100_000_000);
                }
            });

            Engine.SetValue("spend", new Action<int>(Pass));
            Engine.SetValue("wait", new Func<Task>(() => _wait.Task));
        }

        internal Engine Engine { get; }

        internal void EndWait() => _wait.TrySetResult();

        internal void Pass(int milliseconds) => _clock.Advance(TimeSpan.FromMilliseconds(milliseconds));

        /// <summary>Ends the wait 600 ms after <paramref name="call"/> has returned its task, and awaits it.</summary>
        internal void PassWhileAwaiting(Task call)
        {
            Pass(600);
            EndWait();
            call.GetAwaiter().GetResult();
        }

        /// <summary>Ends the wait once this thread has been blocked in it for 600 ms.</summary>
        internal void PassWhileThisThreadIsBlocked()
        {
            var waiting = Thread.CurrentThread;
            new Thread(() =>
            {
                PassWhileBlocked(waiting);
                EndWait();
            })
            { IsBackground = true }.Start();
        }

        /// <remarks>
        /// In small steps, because a blocked engine looks up every few milliseconds, and time that passes at such
        /// a moment counts. A step or two of it makes no difference to any test here.
        /// </remarks>
        internal void PassWhileBlocked(Thread thread)
        {
            for (var i = 0; i < 60; i++)
            {
                SpinWait.SpinUntil(() => (thread.ThreadState & ThreadState.WaitSleepJoin) != 0, TestBudgets.WedgeCeiling);
                Pass(10);
            }
        }
    }

    /// <summary>
    /// The ways script runs without an entry of its own. Each lets 600 ms pass while no script runs, and then
    /// runs <c>body</c>.
    /// </summary>
    private static readonly Dictionary<string, Action<Host, string>> WorkAfterAWait = new()
    {
        ["EvaluateAsync, after an await"] = static (host, body) =>
            host.PassWhileAwaiting(host.Engine.EvaluateAsync($"(async () => {{ await wait(); {body} }})()")),

        ["UnwrapIfPromiseAsync, after an await"] = static (host, body) =>
            host.PassWhileAwaiting(host.Engine.Evaluate($"(async () => {{ await wait(); {body} }})()").UnwrapIfPromiseAsync()),

        ["Modules.ImportAsync, after a top-level await"] = static (host, body) =>
        {
            host.Engine.Modules.Add("main", $"await wait(); {body}");
            host.PassWhileAwaiting(host.Engine.Modules.ImportAsync("main"));
        },

        ["UnwrapIfPromise, after an await"] = static (host, body) =>
        {
            var promise = host.Engine.Evaluate($"(async () => {{ await wait(); {body} }})()");
            host.PassWhileThisThreadIsBlocked();
            promise.UnwrapIfPromise();
        },

        ["Modules.Import, after a top-level await"] = static (host, body) =>
        {
            host.Engine.Modules.Add("main", $"await wait(); {body}");
            host.PassWhileThisThreadIsBlocked();
            host.Engine.Modules.Import("main");
        },

        ["ProcessTasks, a job of the host"] = static (host, body) =>
        {
            var pending = host.Engine.Tasks.RegisterPromise();
            host.Engine.Invoke(host.Engine.Evaluate($"(function (p) {{ p.then(() => {{ {body} }}); }})"), pending.Promise);
            host.Pass(600);
            host.Engine.Tasks.Post(() => pending.Resolve(1));
            host.Engine.Tasks.ProcessTasks();
        },

        ["RegisterPromise, settled by the host"] = static (host, body) =>
        {
            var pending = host.Engine.Tasks.RegisterPromise();
            host.Engine.Invoke(host.Engine.Evaluate($"(function (p) {{ p.then(() => {{ {body} }}); }})"), pending.Promise);
            host.Pass(600);
            pending.Resolve(1);
        },

        ["a function converted to a delegate"] = static (host, body) =>
        {
            Action? callback = null;
            host.Engine.SetValue("subscribe", new Action<Action>(action => callback = action));
            host.Engine.Execute($"subscribe(() => {{ {body} }})");
            host.Pass(600);
            callback!();
        },

        ["a getter the host reads"] = static (host, body) =>
        {
            var value = host.Engine.Evaluate($"({{ get x() {{ {body} return 1; }} }})").AsObject();
            host.Pass(600);
            value.Get("x");
        },
    };

    private static IEnumerable<TestCaseData> EveryWay()
        => from way in WorkAfterAWait.Keys
           from limitMemory in new[] { false, true }
           select new TestCaseData(way, limitMemory);

    [TestCaseSource(nameof(EveryWay))]
    public void AWaitDoesNotUseUpTheLimit(string way, bool limitMemory)
    {
        var host = new Host(limitMemory);

        Invoking(() => WorkAfterAWait[way](host, $"spend(150); {Loop}"))
            .Should().NotThrow("600 ms passed while nothing ran, and the script took 150 of its 200 ms");
    }

    [TestCaseSource(nameof(EveryWay))]
    public void ScriptThatRunsTooLongAfterAWaitIsStopped(string way, bool limitMemory)
    {
        var host = new Host(limitMemory);

        Invoking(() => WorkAfterAWait[way](host, "while (true) { spend(1); }"))
            .Should().Throw<TimeoutException>();

        host.Engine.Evaluate($"{Loop} 'usable'").AsString().Should().Be("usable", "the next entry has an interval of its own");
    }

    [Test]
    public void WhatRunsBeforeAnAwaitAndWhatRunsAfterItHaveAnIntervalEach()
    {
        var host = new Host();

        Invoking(() => host.PassWhileAwaiting(
                host.Engine.EvaluateAsync($"(async () => {{ spend(150); {Loop} await wait(); spend(150); {Loop} }})()")))
            .Should().NotThrow();
    }

    [Test]
    public void EveryTurnAfterAnEntrySharesOneInterval()
    {
        var host = new Host();
        var react = host.Engine.Evaluate($"(function (p) {{ p.then(() => {{ spend(60); {Loop} }}); }})");
        var pending = Enumerable.Range(0, 4).Select(_ => host.Engine.Tasks.RegisterPromise()).ToList();
        pending.ForEach(promise => host.Engine.Invoke(react, promise.Promise));

        foreach (var promise in pending.Take(3))
        {
            host.Pass(600);
            Invoking(() => promise.Resolve(1)).Should().NotThrow("three turns take 180 ms");
        }

        host.Pass(600);
        Invoking(() => pending[3].Resolve(1)).Should().Throw<TimeoutException>("the fourth passes 200 ms");
    }

    [Test]
    public void EveryReadOfAGetterSharesOneIntervalUntilTheNextEntry()
    {
        var host = new Host();
        var value = host.Engine.Evaluate($"({{ get x() {{ spend(90); {Loop} return 1; }} }})").AsObject();

        value.Get("x");
        value.Get("x");
        Invoking(() => value.Get("x")).Should().Throw<TimeoutException>("the third read passed 200 ms");

        host.Engine.Evaluate("1");
        Invoking(() => value.Get("x")).Should().NotThrow("an entry leaves a new interval behind");
    }

    [Test]
    public void ResettingTheConstraintsGivesEveryPumpAnIntervalOfItsOwn()
    {
        var host = new Host();
        var ran = 0;
        host.Engine.SetValue("ran", new Action(() => ran++));
        var react = host.Engine.Evaluate($"(function (p) {{ p.then(() => {{ spend(150); {Loop} ran(); }}); }})");
        var pending = Enumerable.Range(0, 5).Select(_ => host.Engine.Tasks.RegisterPromise()).ToList();
        pending.ForEach(promise => host.Engine.Invoke(react, promise.Promise));

        foreach (var promise in pending)
        {
            host.Pass(600);
            host.Engine.Constraints.Reset();
            promise.Resolve(1);
        }

        ran.Should().Be(5);
    }

    [Test]
    public void AnImportIsChargedForACallbackThatRunsWhileItWaits()
    {
        var host = new Host();
        var failure = RunImportWithCallback(host, spentInCallback: 100, spentAfterwards: 50);
        failure.Should().BeNull("the two took 150 ms, and the wait between them does not count");

        host = new Host();
        failure = RunImportWithCallback(host, spentInCallback: 150, spentAfterwards: 150);
        failure.Should().BeOfType<TimeoutException>("the two took 300 ms");
    }

    private static Exception? RunImportWithCallback(Host host, int spentInCallback, int spentAfterwards)
    {
        var importing = Thread.CurrentThread;
        Thread? thread = null;
        Exception? callbackFailure = null;
        host.Engine.SetValue("callLater", new Action<Action>(callback =>
        {
            thread = new Thread(() =>
            {
                host.PassWhileBlocked(importing);
                callbackFailure = Caught.Exception(callback);
                host.EndWait();
            })
            { IsBackground = true };
            thread.Start();
        }));
        host.Engine.Modules.Add("main", $$"""
            await Promise.race([wait(), new Promise(resolve => callLater(() => { spend({{spentInCallback}}); {{Loop}} resolve(); }))]);
            spend({{spentAfterwards}});
            {{Loop}}
            """);

        var importFailure = Caught.Exception(() => host.Engine.Modules.Import("main"));
        thread!.Join(TestBudgets.WedgeCeiling).Should().BeTrue();
        callbackFailure.Should().BeNull("the callback takes less than the limit");
        return importFailure;
    }

    [Test]
    public void AHostMethodThatBlocksInsideAScriptIsPartOfWhatTheScriptTakes()
    {
        var host = new Host();
        host.Engine.SetValue("block", new Func<JsValue, JsValue>(promise =>
        {
            host.PassWhileThisThreadIsBlocked();
            return promise.UnwrapIfPromise();
        }));

        Invoking(() => host.Engine.Evaluate($"block(wait()); {Loop}")).Should().Throw<TimeoutException>();
    }

    [Test]
    public void ANativeStepAfterAnAwaitIsMeasuredAsAStatementIs()
    {
        // Three callbacks and hardly a statement, so only the check after a native step can see the limit. That
        // check follows the system's coarse clock, which is what the sleep is for.
        var host = new Host();
        var calls = 0;
        host.Engine.SetValue("step", new ClrFunction(host.Engine, "step", (_, _) =>
        {
            calls++;
            Thread.Sleep(40);
            host.Pass(150);
            return JsValue.Undefined;
        }));

        Invoking(() => host.PassWhileAwaiting(host.Engine.EvaluateAsync("(async () => { await wait(); [1, 2, 3].map(step); })()")))
            .Should().Throw<TimeoutException>();
        calls.Should().Be(2, "the first step left 50 ms and the second took them");
    }

    [Test]
    public void ACheckByTheHostBetweenTwoEntriesFindsTheClockStopped()
    {
        var host = new Host();
        host.Engine.Execute(Loop);
        host.Pass(600);

        Invoking(() => host.Engine.Constraints.Check()).Should().NotThrow();
    }

    private sealed class ManualClock : TimeProvider
    {
        private long _timestamp;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Interlocked.Read(ref _timestamp);

        internal void Advance(TimeSpan amount) => Interlocked.Add(ref _timestamp, amount.Ticks);
    }
}

#endif
