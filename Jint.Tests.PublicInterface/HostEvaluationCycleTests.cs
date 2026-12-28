#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jint.Native;
using Jint.Native.Promise;
using Jint.Runtime;
using Jint.Runtime.Interop;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// <c>Engine.Tasks.EvaluationCycleEnded</c>: how a host that waits for something of the engine on another thread learns
/// that the engine has dropped it.
/// </summary>
public class HostEvaluationCycleTests
{
    private const string Overrun = "var big = []; for (;;) { big.push(new Array(4096).fill(1)); }";

    private static Engine CreateEngine() => new(options => options.LimitMemory(20_000_000));

    private static List<Exception> Record(Engine engine)
    {
        var reasons = new List<Exception>();
        engine.Tasks.EvaluationCycleEnded += (sender, e) =>
        {
            sender.Should().BeSameAs(engine);
            reasons.Add(e.Reason);
        };
        return reasons;
    }

    [Test]
    public void ARestoreIsReportedOnceEach()
    {
        var engine = CreateEngine();
        var snapshot = engine.Advanced.CaptureGlobalSnapshot();
        var reasons = Record(engine);

        engine.Execute("var x = 1; Promise.resolve().then(() => { x = 2; });");
        engine.Tasks.ProcessTasks();
        reasons.Should().BeEmpty("neither a run nor a turn of the event loop ends a cycle");

        engine.Advanced.RestoreGlobalSnapshot(snapshot);
        reasons.Should().ContainSingle().Which.Should().BeOfType<InvalidOperationException>()
            .Which.Message.Should().StartWith("Engine.Advanced.RestoreGlobalSnapshot ended the evaluation cycle");

        engine.Advanced.RestoreGlobalSnapshot(snapshot);
        reasons.Should().HaveCount(2);
    }

    [Test]
    public void AMemoryLimitIsReportedWithTheLimit()
    {
        var engine = CreateEngine();
        var reasons = Record(engine);

        var failure = Invoking(() => engine.Execute(Overrun)).Should().Throw<MemoryLimitExceededException>().Which;

        reasons.Should().ContainSingle().Which.Should().BeOfType<MemoryLimitExceededException>()
            .Which.Message.Should().StartWith(failure.Message);
    }

    [Test]
    public void RetiringIsReportedOnceAndDisposingIsNot()
    {
        var engine = CreateEngine();
        var reasons = Record(engine);

        engine.Advanced.Retire();
        engine.Advanced.Retire();
        engine.Dispose();

        reasons.Should().ContainSingle().Which.Should().BeOfType<InvalidOperationException>()
            .Which.Message.Should().Contain("retired");

        var disposed = CreateEngine();
        var none = Record(disposed);
        disposed.Dispose();
        none.Should().BeEmpty();
    }

    /// <summary>The use the event exists for: a wait on another thread fails with the reason instead of never ending.</summary>
    [Test]
    public async Task AWaitOnAnotherThreadFailsWithTheReason()
    {
        var engine = CreateEngine();
        engine.Execute("var kept = {};");
        var snapshot = engine.Advanced.CaptureGlobalSnapshot();
        var wait = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnEnded(object? sender, EvaluationCycleEndedEventArgs e) => wait.TrySetException(e.Reason);

        engine.SetValue("done", new Action<string>(value => wait.TrySetResult(value)));
        engine.Execute("new Promise(resolve => { kept.settle = resolve; }).then(done);");
        engine.Tasks.EvaluationCycleEnded += OnEnded;
        var waiting = Task.Run(async () =>
        {
            try
            {
                return await wait.Task;
            }
            finally
            {
                engine.Tasks.EvaluationCycleEnded -= OnEnded;
            }
        });

        engine.Advanced.RestoreGlobalSnapshot(snapshot);
        engine.Execute("kept.settle('late');");

        (await Caught.ExceptionAsync(() => waiting)).Should().BeOfType<InvalidOperationException>();
    }

    [Test]
    public void WhatAHandlerPostsBelongsToTheNextCycle()
    {
        var engine = CreateEngine();
        var snapshot = engine.Advanced.CaptureGlobalSnapshot();
        engine.Tasks.EvaluationCycleEnded += (_, _) => engine.Tasks.Post(() => engine.Execute("var posted = true;"));

        engine.Tasks.Post(() => engine.Execute("var stale = true;"));
        engine.Advanced.RestoreGlobalSnapshot(snapshot);
        engine.Tasks.ProcessTasks();

        engine.Evaluate("typeof stale + ',' + typeof posted").AsString().Should().Be("undefined,boolean");
    }

    /// <summary>
    /// A host function that keeps the failure of a callback to itself lets the script run on. When that registers more
    /// work, the engine drops it at the end of the call, and with it what a handler has started again until then.
    /// </summary>
    [Test]
    public void WhatAHandlerStartsAgainAfterAMemoryLimitWorks([Values] bool scriptRunsOn)
    {
        var engine = CreateEngine();
        var reasons = Record(engine);
        ManualPromise? work = null;
        engine.Tasks.EvaluationCycleEnded += (_, _) =>
        {
            var started = engine.Tasks.RegisterPromise();
            work = started;
            engine.Tasks.Post(() =>
            {
                engine.SetValue("work", started.Promise);
                engine.Execute("work.then(value => { results.push(value); });");
            });
        };
        engine.SetValue("attempt", new ClrFunction(engine, "attempt", (_, arguments) =>
        {
            Caught.Exception(() => engine.Invoke(arguments[0]));
            return JsValue.Undefined;
        }));
        engine.Execute($"var results = []; function overrun() {{ {Overrun} }}");

        Invoking(() => engine.Execute(scriptRunsOn ? "attempt(overrun), Promise.resolve().then(() => {});" : "overrun();"))
            .Should().ThrowExactly<MemoryLimitExceededException>();
        engine.Tasks.ProcessTasks();
        work!.Resolve(7);
        engine.Tasks.ProcessTasks();

        reasons.Should().HaveCount(scriptRunsOn ? 2 : 1).And.AllBeOfType<MemoryLimitExceededException>();
        engine.Evaluate("results.join()").AsString().Should().Be("7");
    }

    [Test]
    public void AHandlerThatThrowsDoesNotKeepTheOthersFromHearing([Values("restore", "retire", "memory")] string end)
    {
        var engine = CreateEngine();
        engine.Execute("var x = 1;");
        var snapshot = engine.Advanced.CaptureGlobalSnapshot();
        var thrown = new NotSupportedException("first");
        engine.Tasks.EvaluationCycleEnded += (_, _) => throw thrown;
        engine.Tasks.EvaluationCycleEnded += (_, _) => throw new NotSupportedException("second");
        var reasons = Record(engine);

        switch (end)
        {
            case "restore":
                engine.Execute("x = 2;");
                Invoking(() => engine.Advanced.RestoreGlobalSnapshot(snapshot)).Should().Throw<NotSupportedException>().Which.Should().BeSameAs(thrown);
                engine.Evaluate("x").AsNumber().Should().Be(1, "the restore was complete before the handlers ran");
                break;
            case "retire":
                Invoking(() => engine.Advanced.Retire()).Should().Throw<NotSupportedException>().Which.Should().BeSameAs(thrown);
                engine.IsRetired.Should().BeTrue();
                break;
            default:
                Invoking(() => engine.Execute(Overrun)).Should().Throw<MemoryLimitExceededException>()
                    .Which.InnerException.Should().BeSameAs(thrown);
                break;
        }

        reasons.Should().ContainSingle();
    }
}
