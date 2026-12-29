#if NET8_0_OR_GREATER
#nullable enable

using Jint.Runtime;
using Jint.WebApi;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// An abort takes many steps, and each can be script. One that ends with an exception, which script can catch or not, does
/// not keep the others from being taken.
/// </summary>
public class HostAbortInterruptionTests
{
    private const string Setup = """
        const log = [];
        const controller = new AbortController();
        const first = AbortSignal.any([controller.signal]), second = AbortSignal.any([controller.signal]);
        function listen(signal, name) { signal.addEventListener('abort', () => { log.push(name + ': ' + signal.reason); }); }
        """;

    [Test]
    public void TheOtherSignalsAreAbortedAfterAnInterruption(
        [Values] Interruption interruption,
        [Values("controller.signal", "first")] string interrupted)
    {
        var engine = InterruptibleEngine.Create(interruption, static options => options.UseWebApis());
        engine.Execute(Setup + $$"""
            {{interrupted}}.addEventListener('abort', () => stop());
            listen(second, 'second');
            new ReadableStream({ cancel(e) { log.push('cancel: ' + e); } })
                .pipeTo(new WritableStream(), { signal: second }).catch(e => { log.push('pipe: ' + e); });
            """);

        Caught.Exception(() => engine.Execute("controller.abort('enough');")).ShouldBeTheInterruption(interruption);
        engine.Tasks.ProcessTasks();

        engine.Evaluate("log.join()").AsString().Should().Be("second: enough,cancel: enough,pipe: enough");
    }

    /// <summary>
    /// Without a <see cref="DiagnosticsSink"/>, the error of a listener comes out of <c>abort()</c>, and of several the first one.
    /// </summary>
    [Test]
    public void TheOtherSignalsAreAbortedAfterAnError()
    {
        var engine = new Engine(static options => options.UseWebApis());
        engine.Execute(Setup + """
            controller.signal.addEventListener('abort', () => { throw 'of the source'; });
            first.addEventListener('abort', () => { throw 'of the first'; });
            listen(second, 'second');
            try { controller.abort('enough'); } catch (e) { log.push('error: ' + e); }
            """);

        engine.Evaluate("log.join()").AsString().Should().Be("second: enough,error: of the source");
    }

    /// <summary>The sink is erroring and has a write in flight, so the pipe has nothing to wait for and cancels its source at once.</summary>
    [Test]
    public void TheListenersAreCalledAfterAnInterruptedPipe([Values] Interruption interruption)
    {
        var engine = InterruptibleEngine.Create(interruption, static options => options.UseWebApis());
        engine.Execute(Setup + """
            let sink;
            const destination = new WritableStream({ start(c) { sink = c; }, write() { return new Promise(() => { }); } });
            const source = new ReadableStream({ start(c) { c.enqueue(1); }, cancel() { stop(); } });
            source.pipeTo(destination, { signal: controller.signal }).catch(() => { });
            listen(controller.signal, 'source');
            listen(first, 'first');
            """);
        engine.Execute("sink.error('broken');");

        Caught.Exception(() => engine.Execute("controller.abort('enough');")).ShouldBeTheInterruption(interruption);
        engine.Tasks.ProcessTasks();

        engine.Evaluate("log.join()").AsString().Should().Be("source: enough,first: enough");
    }
}
#endif
