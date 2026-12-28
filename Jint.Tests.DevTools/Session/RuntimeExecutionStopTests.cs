using System.Text.Json;

namespace Jint.Tests.DevTools.Session;

/// <summary>
/// An evaluation an execution limit stopped is answered as a thrown error naming the limit, never as a protocol
/// error and never as the command timing out (#4619).
/// </summary>
/// <remarks>
/// <para>
/// Playwright rewrites every protocol error out of <c>Runtime.evaluate</c> and <c>Runtime.callFunctionOn</c>
/// into "Execution context was destroyed, most likely because of a navigation", so the shape of the answer is
/// the whole of what a client can tell a budget from a navigation by. Both clients surface a thrown error's
/// <c>description</c> verbatim, which is why the limit's sentence is there.
/// </para>
/// <para>
/// The limits here are the engine's own, on an engine target with no page: the rule is the protocol layer's,
/// and <c>Jint.Browser</c> only changes which sentence names a page's budget.
/// </para>
/// </remarks>
public class RuntimeExecutionStopTests
{
    [Test]
    public async Task AnEvaluationThatRunsOutOfTimeIsAThrownErrorNamingTheLimit()
    {
        await using var session = await AttachedSession.CreateAsync(
            configureOptions: options => options.LimitExecutionTime(TimeSpan.FromMilliseconds(100)));

        var result = await session.ResultAsync("Runtime.evaluate", """{"expression":"while (true) { }","returnByValue":true}""");

        AssertStopped(result, expected: null);
    }

    [Test]
    public async Task ACallThatRunsOutOfStatementsIsAThrownErrorNamingTheLimit()
    {
        await using var session = await AttachedSession.CreateAsync(
            configureOptions: options => options.LimitStatements(1_000));

        var result = await session.ResultAsync(
            "Runtime.callFunctionOn",
            """{"functionDeclaration":"() => { for (;;) { } }","executionContextId":1,"returnByValue":true,"awaitPromise":true}""");

        AssertStopped(result, expected: null);
    }

    /// <summary>
    /// The mailbox used to read a <see cref="TimeoutException"/> coming back out of the command as its own wait
    /// running out, and answered "Command timed out" the moment the script stopped — at exactly the budget,
    /// with nothing pointing at it.
    /// </summary>
    [Test]
    public async Task AHostTimeoutIsNotMistakenForTheCommandTimeout()
    {
        await using var session = await AttachedSession.CreateAsync(
            engine => engine.SetValue("hostTimesOut", new Action(() => throw new TimeoutException("the host gave up"))));

        var reply = await session.SendAsync("Runtime.evaluate", """{"expression":"hostTimesOut()"}""");

        reply.TryGetProperty("error", out var error).Should().BeFalse("a stop is the evaluation's answer, and it answered {0}", error);
        AssertStopped(reply.GetProperty("result"), expected: "the host gave up");
    }

    [Test]
    public async Task TheContextSurvivesTheStop()
    {
        await using var session = await AttachedSession.CreateAsync(
            configureOptions: options => options.LimitExecutionTime(TimeSpan.FromMilliseconds(100)));

        await session.ResultAsync("Runtime.evaluate", """{"expression":"globalThis.kept = 'before'"}""");
        await session.ResultAsync("Runtime.evaluate", """{"expression":"while (true) { }"}""");

        var after = await session.EvaluateAsync("kept");
        after.GetProperty("value").GetString().Should().Be("before");
    }

    private const string Pending = "new Promise(resolve => { kept.settle = resolve; })";

    /// <summary>
    /// What ends an evaluation cycle drops the reaction such a command waits on. A client puts no timeout of its own on
    /// the wait, so the command is answered with the reason instead of never.
    /// </summary>
    [Test]
    public async Task ACommandThatAwaitsAPromiseIsAnsweredWhenTheHostEndsTheCycle(
        [Values("Runtime.evaluate", "Runtime.callFunctionOn", "Runtime.awaitPromise")] string method,
        [Values("RestoreGlobalSnapshot", "Retire", "LimitMemory")] string end)
    {
        GlobalSnapshot? snapshot = null;
        await using var session = await AttachedSession.CreateAsync(
            engine =>
            {
                engine.Execute("var kept = {};");
                snapshot = engine.Advanced.CaptureGlobalSnapshot();
            },
            configureOptions: options => options.LimitMemory(20_000_000));

        string parameters;
        switch (method)
        {
            case "Runtime.evaluate":
                parameters = $$"""{"expression":"{{Pending}}","awaitPromise":true}""";
                break;
            case "Runtime.callFunctionOn":
                parameters = $$"""{"functionDeclaration":"() => {{Pending}}","executionContextId":1,"awaitPromise":true}""";
                break;
            default:
                var handle = (await session.EvaluateAsync(Pending)).GetProperty("objectId").GetString();
                parameters = $$"""{"promiseObjectId":"{{handle}}"}""";
                break;
        }

        var reply = session.SendAsync(method, parameters);

        // Commands and posted work run in the order they arrive, so the wait has begun when this has.
        (await session.EvaluateAsync("typeof kept.settle")).GetProperty("value").GetString().Should().Be("function");
        reply.IsCompleted.Should().BeFalse();

        switch (end)
        {
            case "RestoreGlobalSnapshot":
                await session.Target.PostAsync(engine =>
                {
                    engine.Advanced.RestoreGlobalSnapshot(snapshot!);
                    engine.Execute("kept.settle('v')");
                });
                break;
            case "Retire":
                await session.Target.PostAsync(engine => engine.Advanced.Retire());
                break;
            default:
                await session.ResultAsync(
                    "Runtime.evaluate",
                    """{"expression":"var big = []; for (;;) { big.push(new Array(4096).fill(1)); }"}""");
                break;
        }

        var answer = await reply.WaitAsync(TimeSpan.FromSeconds(30));
        AssertStopped(answer.GetProperty("result"), expected: end switch
        {
            "RestoreGlobalSnapshot" => "Engine.Advanced.RestoreGlobalSnapshot ended the evaluation cycle",
            "Retire" => "retired",
            _ => "This ended all pending work of the engine",
        });
    }

    private static void AssertStopped(JsonElement result, string? expected)
    {
        result.TryGetProperty("exceptionDetails", out var details).Should().BeTrue("a stop is reported as a thrown error, and the answer was {0}", result);
        details.GetProperty("text").GetString().Should().Be("Uncaught");

        var exception = details.GetProperty("exception");
        exception.GetProperty("subtype").GetString().Should().Be("error");

        var description = exception.GetProperty("description").GetString();
        description.Should().StartWith("Error: ").And.NotContain("Command timed out");
        if (expected is not null)
        {
            description.Should().Contain(expected);
        }

        result.GetProperty("result").GetProperty("description").GetString().Should().Be(description);
    }
}
