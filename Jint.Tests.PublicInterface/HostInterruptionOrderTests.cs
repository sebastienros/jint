#nullable enable

using Jint.Native;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// Script hears of an exception that it cannot catch once the call that it ended is over. Script can still run on the way out,
/// where an iterator is closed or a host function has a <c>finally</c>, and either can run the queue.
/// </summary>
public class HostInterruptionOrderTests
{
    private readonly List<string> _log = [];

    /// <summary>
    /// <c>hit()</c> is interrupted while it settles <c>state.promise</c>. <c>iterator(close)</c> never ends by itself, and
    /// calls <c>close</c> when an exception leaves the loop.
    /// </summary>
    private Engine CreateEngine(Interruption interruption = Interruption.HostException, Action<Options>? configure = null)
    {
        var engine = InterruptibleEngine.Create(interruption, configure);
        engine.SetValue("record", new Action<string>(_log.Add));
        engine.SetValue("evaluate", new Action<string>(script => engine.Execute(script)));
        engine.SetValue("processTasks", new Action(engine.Tasks.ProcessTasks));
        engine.SetValue("run", new Action<Action>(static callback => callback()));
        engine.SetValue("attempt", new Action<JsValue>(function => Caught.Exception(() => engine.Invoke(function))));
        engine.SetValue("evaluateAfter", new Action<JsValue>(function =>
        {
            try
            {
                engine.Invoke(function);
            }
            finally
            {
                engine.Execute("0");
            }
        }));
        engine.Execute("""
            var settle;
            state.promise = new Promise(resolve => { settle = resolve; });
            state.promise.catch(e => record(e.message));
            var hit = () => settle({ get then() { stop(); } });

            function iterator(close) {
                return {
                    [Symbol.iterator]() { return this; },
                    next() { return { value: 1, done: false }; },
                    return() { close(); return {}; },
                };
            }
            """);
        return engine;
    }

    [TestCase("for (const x of iterator(() => evaluate('0'))) hit();")]
    [TestCase("for (const x of iterator(() => processTasks())) hit();")]
    [TestCase("for (const x of iterator(() => evaluate('0'))) run(hit);")]
    [TestCase("for (const x of iterator(() => evaluate('0'))) run(() => run(hit));")]
    [TestCase("evaluateAfter(() => run(hit));")]
    [TestCase("evaluateAfter(hit);")]
    [TestCase("for (const x of iterator(() => { })) evaluateAfter(hit);")]
    public void AReactionWaitsForTheEndOfTheInterruptedCall(string script)
    {
        var engine = CreateEngine();

        Caught.Exception(() => engine.Execute(script)).ShouldBeTheInterruption(Interruption.HostException);
        _log.Should().BeEmpty();

        engine.Execute("0");
        _log.Should().Equal("The promise job was interrupted.");
    }

    /// <summary>
    /// A callback on a thread of its own gets its turn when the wait ends, which is before the loop closes its iterator.
    /// </summary>
    [TestCase("waitFor(pending);")]
    [TestCase("evaluate('waitFor(pending)');")]
    public void AReactionWaitsForTheEndOfTheInterruptedCallThatACallbackRunsIn(string wait)
    {
        var engine = CreateEngine();
        Action callback = null!;
        Thread thread = null!;
        engine.SetValue("waitFor", new Action<JsValue>(static promise => promise.UnwrapIfPromise()));
        engine.SetValue("keep", new Action<Action>(function => callback = function));
        engine.SetValue("callOnAnotherThread", new Action(() =>
        {
            thread = new Thread(() => callback()) { IsBackground = true };
            thread.Start();
            SpinWait.SpinUntil(() => (thread.ThreadState & ThreadState.WaitSleepJoin) != 0, TestBudgets.WedgeCeiling)
                .Should().BeTrue("the callback waits for its turn");
        }));

        Caught.Exception(() => engine.Execute($$"""
            const pending = new Promise(() => { });
            for (const x of iterator(() => evaluate("record('closed')"))) {
                Promise.resolve().then(() => { keep(() => record('callback')); callOnAnotherThread(); hit(); });
                {{wait}}
            }
            """)).ShouldBeTheInterruption(Interruption.HostException);
        thread.Join(TestBudgets.WedgeCeiling).Should().BeTrue();
        _log.Should().Equal("callback", "closed");

        engine.Execute("0");
        _log.Should().Equal("callback", "closed", "The promise job was interrupted.");
    }

    /// <summary>The promise is rejected already when script adds the reaction.</summary>
    [Test]
    public void AReactionThatIsAddedOnTheWayOutWaitsAsWell()
    {
        var engine = CreateEngine();

        Caught.Exception(() => engine.Execute("""
            const close = () => {
                state.promise.catch(() => record('added'));
                (async () => { try { await state.promise; } catch { record('awaited'); } })();
                evaluate("Promise.resolve().then(() => record('of script'))");
            };
            for (const x of iterator(close)) hit();
            """)).ShouldBeTheInterruption(Interruption.HostException);
        _log.Should().Equal("of script");

        engine.Execute("0");
        _log.Should().Equal("of script", "The promise job was interrupted.", "added", "awaited");
    }

#if NET8_0_OR_GREATER
    /// <summary>
    /// The host function catches the exception, so the call goes on and the reaction gets into the queue when the job has ended.
    /// The checkpoint has stopped at a task by then, and the reaction stays behind that one.
    /// </summary>
    [Test]
    public void AReactionThatIsReleasedAtATaskRunsAfterIt()
    {
        var engine = CreateEngine(configure: static options => options.UseWebApis(WebApiFeatures.Events));
        engine.SetValue("post", new Action(() => engine.Tasks.Post(() => _log.Add("task"))));
        engine.Execute("""
            var target = new EventTarget();
            target.addEventListener('ping', () => {
                Promise.resolve().then(() => { attempt(hit); record('caught'); });
                post();
            });
            target.addEventListener('ping', () => record('second listener'));
            """);

        engine.Call(engine.Evaluate("EventTarget.prototype.dispatchEvent"), engine.GetValue("target"), [engine.Evaluate("new Event('ping')")]);
        _log.Should().Equal("caught", "second listener");

        engine.Tasks.ProcessTasks();
        _log.Should().Equal("caught", "second listener", "task", "The promise job was interrupted.");
    }

    /// <summary>No script but the event listener is on the stack when it returns, so the queue runs.</summary>
    [Test]
    public void AReactionDoesNotRunAfterAListenerThatIsCalledOnTheWayOut([Values] Interruption interruption)
    {
        var engine = CreateEngine(interruption, static options => options.UseWebApis(WebApiFeatures.Events));

        Caught.Exception(() => engine.Execute("""
            const target = new EventTarget();
            target.addEventListener('ping', () => record('listener'));
            const values = iterator(() => { });
            values.return = target.dispatchEvent.bind(target, new Event('ping'));
            Promise.resolve(values).then(Array.from.bind(Array, values, hit));
            """)).ShouldBeTheInterruption(interruption);
        _log.Should().NotContain("The promise job was interrupted.");

        _log.Clear();
        engine.Execute("0");
        _log.Should().Equal("The promise job was interrupted.");
    }

    /// <summary>The event loop has a queue for tasks of its own then.</summary>
    [Test]
    public void AReactionRunsAfterTheTaskWhoseExceptionTheHostCaught([Values] bool withTaskQueue)
    {
        var features = withTaskQueue ? WebApiFeatures.Events | WebApiFeatures.IndexedDb : WebApiFeatures.Events;
        var engine = CreateEngine(configure: options => options.UseWebApis(features));
        engine.Tasks.Post(() => engine.Execute("attempt(hit); record('first task');"));
        engine.Tasks.Post(() => engine.Execute("record('second task');"));

        engine.Tasks.ProcessTasks();

        _log.Should().BeEquivalentTo("first task", "second task", "The promise job was interrupted.");
        _log.IndexOf("first task").Should().BeLessThan(_log.IndexOf("The promise job was interrupted."));
    }

    [Test]
    public void AReactionRunsInTheCheckpointInWhichTheHostCaughtTheException()
    {
        var engine = CreateEngine(configure: static options => options.UseWebApis(WebApiFeatures.Events));
        engine.Execute("""
            var target = new EventTarget(), ping = new Event('ping');
            target.addEventListener('ping', () => { Promise.resolve().then(() => { attempt(hit); record('job'); }); });
            target.addEventListener('ping', () => record('second listener'));
            """);

        engine.Call(engine.Evaluate("target.dispatchEvent"), engine.GetValue("target"), [engine.GetValue("ping")]);

        _log.Should().Equal("job", "The promise job was interrupted.", "second listener");
    }
#endif

    /// <summary>
    /// The host caught the exception and goes on. Other jobs run where they did before, and the reaction once the script has
    /// ended in which the exception was caught.
    /// </summary>
    [Test]
    public void AReactionRunsAtTheEndOfTheCallInWhichTheHostCaughtTheException()
    {
        var engine = CreateEngine();

        engine.Execute("""
            attempt(hit);
            evaluate("Promise.resolve().then(() => record('nested call'))");
            record('end');
            """);

        _log.Should().Equal("nested call", "end", "The promise job was interrupted.");
    }

    [Test]
    public void AReactionRunsAtTheEndOfTheNestedCallInWhichTheHostCaughtTheException()
    {
        var engine = CreateEngine();

        engine.Execute("""
            evaluate("attempt(hit); record('nested call');");
            record('end');
            """);

        _log.Should().Equal("nested call", "The promise job was interrupted.", "end");
    }

    [Test]
    public void AReactionRunsAtTheEndOfTheImportInWhichTheHostCaughtTheException()
    {
        var engine = CreateEngine();
        engine.Modules.Add("catches", "attempt(hit); record('module');");

        engine.Modules.Import("catches");

        _log.Should().Equal("module", "The promise job was interrupted.");
    }

    [Test]
    public void AReactionRunsAtTheEndOfTheImportOfAShadowRealmInWhichTheHostCaughtTheException()
    {
        var engine = CreateEngine();
        engine.Modules.Add("catches", "attempt(hit); record('module'); export const value = 1;");
        var shadowRealm = engine.Intrinsics.ShadowRealm.Construct();
        foreach (var name in new[] { "attempt", "hit", "record" })
        {
            shadowRealm.SetValue(name, engine.GetValue(name));
        }

        shadowRealm.ImportValue("catches", "value");

        _log.Should().Equal("module", "The promise job was interrupted.");
    }

    [Test]
    public void AReactionRunsAfterTheJobInWhichTheHostCaughtTheException()
    {
        var engine = CreateEngine();

        engine.Execute("Promise.resolve().then(() => { attempt(hit); record('job'); });");

        _log.Should().Equal("job", "The promise job was interrupted.");
    }

    /// <summary>What the host waits for can depend on the reaction, and its wait would only end with <c>PromiseTimeout</c>.</summary>
    [Test]
    public void AHostFunctionCanWaitForWhatWasInterrupted()
    {
        var engine = CreateEngine();
        engine.SetValue("waitFor", new Func<JsValue, string>(promise => promise.UnwrapIfPromise().AsString()));

        engine.Evaluate("attempt(hit); waitFor(state.promise.catch(() => 'waited'));").AsString().Should().Be("waited");
    }

    [Test]
    public async Task AnAsynchronousCallCanWaitForWhatWasInterrupted()
    {
        var engine = CreateEngine();

        var result = await engine.EvaluateAsync("attempt(hit); state.promise.catch(() => 'waited');");

        result.AsString().Should().Be("waited");
    }

    /// <summary>A function is no script, so nothing but the entry itself runs the queue.</summary>
    [Test]
    public async Task AnAsynchronousCallOfAFunctionEndsAtOnceWhenNothingElseIsMissing()
    {
        var engine = CreateEngine();
        engine.Execute("function work() { attempt(hit); return state.promise.catch(() => 'waited'); }");

        var task = engine.InvokeAsync("work");

        task.IsCompleted.Should().BeTrue();
        (await task).AsString().Should().Be("waited");
    }
}
