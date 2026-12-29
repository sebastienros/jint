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
        engine.SetValue("processTasks", new Action(engine.Advanced.ProcessTasks));
        engine.SetValue("run", new Action<Action>(static callback => callback()));
        engine.SetValue("attempt", new Action<JsValue>(function => Record.Exception(() => engine.Invoke(function))));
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

    [Theory]
    [InlineData("for (const x of iterator(() => evaluate('0'))) hit();")]
    [InlineData("for (const x of iterator(() => processTasks())) hit();")]
    [InlineData("for (const x of iterator(() => evaluate('0'))) run(hit);")]
    [InlineData("for (const x of iterator(() => evaluate('0'))) run(() => run(hit));")]
    [InlineData("evaluateAfter(() => run(hit));")]
    [InlineData("evaluateAfter(hit);")]
    [InlineData("for (const x of iterator(() => { })) evaluateAfter(hit);")]
    public void AReactionWaitsForTheEndOfTheInterruptedCall(string script)
    {
        var engine = CreateEngine();

        Record.Exception(() => engine.Execute(script)).ShouldBeTheInterruption(Interruption.HostException);
        _log.Should().BeEmpty();

        engine.Execute("0");
        _log.Should().Equal("The promise job was interrupted.");
    }

    /// <summary>The promise is rejected already when script adds the reaction.</summary>
    [Fact]
    public void AReactionThatIsAddedOnTheWayOutWaitsAsWell()
    {
        var engine = CreateEngine();

        Record.Exception(() => engine.Execute("""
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

    /// <summary>
    /// The host caught the exception and goes on. Other jobs run where they did before, and the reaction once the script has
    /// ended in which the exception was caught.
    /// </summary>
    [Fact]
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

    [Fact]
    public void AReactionRunsAtTheEndOfTheNestedCallInWhichTheHostCaughtTheException()
    {
        var engine = CreateEngine();

        engine.Execute("""
            evaluate("attempt(hit); record('nested call');");
            record('end');
            """);

        _log.Should().Equal("nested call", "The promise job was interrupted.", "end");
    }

    [Fact]
    public void AReactionRunsAtTheEndOfTheImportInWhichTheHostCaughtTheException()
    {
        var engine = CreateEngine();
        engine.Modules.Add("catches", "attempt(hit); record('module');");

        engine.Modules.Import("catches");

        _log.Should().Equal("module", "The promise job was interrupted.");
    }

    [Fact]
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

    [Fact]
    public void AReactionRunsAfterTheJobInWhichTheHostCaughtTheException()
    {
        var engine = CreateEngine();

        engine.Execute("Promise.resolve().then(() => { attempt(hit); record('job'); });");

        _log.Should().Equal("job", "The promise job was interrupted.");
    }

    /// <summary>What the host waits for can depend on the reaction, and its wait would only end with <c>PromiseTimeout</c>.</summary>
    [Fact]
    public void AHostFunctionCanWaitForWhatWasInterrupted()
    {
        var engine = CreateEngine();
        engine.SetValue("waitFor", new Func<JsValue, string>(promise => promise.UnwrapIfPromise().AsString()));

        engine.Evaluate("attempt(hit); waitFor(state.promise.catch(() => 'waited'));").AsString().Should().Be("waited");
    }

    [Fact]
    public async Task AnAsynchronousCallCanWaitForWhatWasInterrupted()
    {
        var engine = CreateEngine();

        var result = await engine.EvaluateAsync("attempt(hit); state.promise.catch(() => 'waited');");

        result.AsString().Should().Be("waited");
    }

    /// <summary>A function is no script, so nothing but the entry itself runs the queue.</summary>
    [Fact]
    public async Task AnAsynchronousCallOfAFunctionEndsAtOnceWhenNothingElseIsMissing()
    {
        var engine = CreateEngine();
        engine.Execute("function work() { attempt(hit); return state.promise.catch(() => 'waited'); }");

        var task = engine.InvokeAsync("work");

        task.IsCompleted.Should().BeTrue();
        (await task).AsString().Should().Be("waited");
    }
}
