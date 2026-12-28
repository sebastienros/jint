#if NET8_0_OR_GREATER
#nullable enable

using System;
using System.Collections.Generic;
using Jint.WebApi;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// The fence of <see cref="HostEventLoopFenceTests"/> for streams. A stream that outlives
/// <c>Engine.Advanced.RestoreGlobalSnapshot</c> can still have a request of the ended cycle waiting on it, and a chunk of the
/// next one completes that request, so the chunk must not reach what the ended cycle did with it. What becomes of the stream
/// itself is in <see cref="HostStreamCycleEndTests"/>.
/// </summary>
public class HostStreamFenceTests
{
    /// <summary>
    /// <c>kept</c> outlives the restore. Everything it writes down is also written to a global, which is how work of the
    /// ended cycle would show up in the next one.
    /// </summary>
    private const string Arrange = """
        var kept = { seen: [], abort: new AbortController() };
        kept.note = what => { kept.seen.push(what); globalThis.leaked = what; };
        kept.source = new ReadableStream({ start(c) { kept.controller = c; } });
        kept.bytes = new ReadableStream({ type: 'bytes', start(c) { kept.byteController = c; } });
        kept.sink = () => new WritableStream({
            write(chunk) { kept.note('write ' + chunk); },
            close() { kept.note('close'); },
            abort(reason) { kept.note('abort ' + reason); },
        });
        """;

    private const string SendText = "kept.controller.enqueue('a'); kept.controller.enqueue('b'); kept.controller.close();";
    private const string SendBytes = "kept.byteController.enqueue(new Uint8Array([1])); kept.byteController.enqueue(new Uint8Array([2])); kept.byteController.close();";

    private static IEnumerable<TestCaseData> Pipes()
    {
        yield return Case("PipeTo", "kept.source.pipeTo(kept.sink());", SendText, "write a,write b,close");
        yield return Case("PipeToFromBytes", "kept.bytes.pipeTo(kept.sink());", SendBytes, "write 1,write 2,close");
        yield return Case(
            "PipeThrough",
            "kept.source.pipeThrough(new TransformStream({ transform(chunk, c) { kept.note('transform ' + chunk); } }, undefined, { highWaterMark: 9 }));",
            SendText,
            "transform a,transform b");
        yield return Case("PipeToOfATeeBranch", "kept.source.tee()[0].pipeTo(kept.sink());", SendText, "write a,write b,close");
        yield return Case("PipeToOfAByteTeeBranch", "kept.bytes.tee()[0].pipeTo(kept.sink());", SendBytes, "write 1,write 2,close");
        yield return Case(
            "AbortOfThePipe",
            "kept.source.pipeTo(kept.sink(), { signal: kept.abort.signal }).catch(() => {});",
            "kept.abort.abort('stop');",
            "abort stop");
        yield return Case(
            "Read",
            "kept.source.getReader().read().then(r => kept.note('read ' + r.value));",
            SendText,
            "read a");
        yield return Case(
            "AsyncIteration",
            "(async () => { for await (const chunk of kept.source) { kept.note('next ' + chunk); } })();",
            SendText,
            "next a,next b");
        yield return Case("Text", "new Response(kept.bytes).text().then(t => kept.note('text ' + t.length));", SendBytes, "text 2");
        yield return Case(
            "CachePut",
            "caches.open('c').then(c => c.put('https://example.org/', new Response(kept.bytes)));",
            SendBytes + " caches.match('https://example.org/').then(r => { if (r) { kept.note('stored'); } });",
            "stored");

        static TestCaseData Case(string name, string begin, string complete, string seen)
            => new TestCaseData(begin, complete, seen).SetArgDisplayNames(name);
    }

    private static Engine CreateEngine()
        => new(options => options.UseWebApis(WebApiFeatures.Default).UseCacheApi());

    private static string Seen(Engine engine) => engine.Evaluate("kept.seen.join()").AsString();

    [TestCaseSource(nameof(Pipes))]
    public void AChunkOfTheNextCycleDoesNotReachWhatTheEndedOneWaitedWith(string begin, string complete, string seen)
    {
        _ = seen;
        var engine = CreateEngine();
        engine.Execute(Arrange);
        var snapshot = engine.Advanced.CaptureGlobalSnapshot();

        engine.Execute(begin);
        engine.Tasks.ProcessTasks();
        engine.Advanced.RestoreGlobalSnapshot(snapshot);

        // The source of a pipe is errored by then and refuses the chunk.
        engine.Execute($"try {{ {complete} }} catch (error) {{ if (!(error instanceof TypeError)) {{ throw error; }} }}");
        engine.Tasks.ProcessTasks();

        Seen(engine).Should().BeEmpty();
        engine.Evaluate("typeof leaked").AsString().Should().Be("undefined");
    }

    /// <summary>The control: without a restore the same chunk does arrive.</summary>
    [TestCaseSource(nameof(Pipes))]
    public void AChunkOfTheSameCycleArrives(string begin, string complete, string seen)
    {
        var engine = CreateEngine();
        engine.Execute(Arrange);

        engine.Execute(begin);
        engine.Tasks.ProcessTasks();
        engine.Execute(complete);
        engine.Tasks.ProcessTasks();

        Seen(engine).Should().Be(seen);
    }

    /// <summary>
    /// A tee is not work of the cycle that made it: it runs no script, and the stream it reads is of no use to anybody
    /// without it. So branches that outlive a restore go on delivering, to whoever reads them now.
    /// </summary>
    [TestCase("source", SendText, "a", "b")]
    [TestCase("bytes", SendBytes, "1", "2")]
    public void ATeeThatOutlivesTheRestoreServesItsNewReaders(string source, string send, string first, string second)
    {
        var engine = CreateEngine();
        engine.Execute(Arrange);
        var snapshot = engine.Advanced.CaptureGlobalSnapshot();
        engine.Execute($"kept.branches = kept.{source}.tee(); kept.branches[0].getReader().read().then(r => kept.note('old ' + r.value));");
        engine.Tasks.ProcessTasks();

        engine.Advanced.RestoreGlobalSnapshot(snapshot);
        engine.Execute("(async () => { for await (const chunk of kept.branches[1]) { kept.note('new ' + chunk); } kept.note('end'); })();");
        engine.Execute(send);
        engine.Tasks.ProcessTasks();

        Seen(engine).Should().Be($"new {first},new {second},end");
    }
}
#endif
