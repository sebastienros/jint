#if NET8_0_OR_GREATER
#nullable enable

using System;
using System.Collections.Generic;
using Jint.Runtime;
using Jint.WebApi;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// What a stream is once its evaluation cycle has ended. One that waited for work of that cycle is errored, so that script
/// of the next cycle is told at once instead of waiting for ever, and one that waited for nothing stays usable. What the
/// ended cycle itself must not do any more is in <see cref="HostStreamFenceTests"/>.
/// </summary>
/// <param name="end">What ends the cycle.</param>
[TestFixture(CycleEnd.Restore)]
[TestFixture(CycleEnd.MemoryLimit)]
public class HostStreamCycleEndTests(HostStreamCycleEndTests.CycleEnd end)
{
    public enum CycleEnd
    {
        /// <summary><c>Engine.Advanced.RestoreGlobalSnapshot</c>.</summary>
        Restore,

        /// <summary>A script that exceeds <c>Options.LimitMemory</c>.</summary>
        MemoryLimit,
    }

    /// <summary>
    /// <c>kept</c> outlives the end of the cycle. <c>kept.tell</c> writes down how a promise settles, and a callback of a
    /// source, a sink or a transformer writes down that it ran. A promise that stays pending leaves no line.
    /// </summary>
    private const string Arrange = """
        var kept = { log: [] };
        kept.tell = (name, promise) => promise.then(
            value => { kept.log.push(name + ': ' + (value && 'done' in value ? value.done ? 'done' : value.value : 'ok')); },
            error => { kept.log.push(name + ': ' + (error?.name ?? error)); });
        kept.never = () => new Promise(() => {});
        kept.idleSource = () => new ReadableStream({
            start(c) { kept.controller = c; },
            cancel() { kept.log.push('source cancelled'); },
        });
        kept.sink = write => new WritableStream({
            write,
            close() { kept.log.push('sink closed'); },
            abort() { kept.log.push('sink aborted'); },
        });
        """;

    private const string Abandoned = "AbortError";

    private static IEnumerable<TestCaseData> PendingWork()
    {
        yield return Case(
            "Pull",
            "kept.stream = new ReadableStream({ pull: kept.never, cancel() { kept.log.push('source cancelled'); } });",
            "kept.tell('read', kept.stream.getReader().read());",
            $"read: {Abandoned}");
        yield return Case(
            "PullOfABytesSource",
            "kept.stream = new ReadableStream({ type: 'bytes', pull: kept.never }, { highWaterMark: 1 });",
            "kept.tell('read', kept.stream.getReader({ mode: 'byob' }).read(new Uint8Array(1)));",
            $"read: {Abandoned}");
        yield return Case(
            "PullForAReadOfTheEndedCycle",
            """
            kept.reader = new ReadableStream({ pull: kept.never }).getReader();
            kept.read = kept.reader.read();
            """,
            "kept.tell('read', kept.read); kept.tell('closed', kept.reader.closed);",
            $"read: {Abandoned}", $"closed: {Abandoned}");
        yield return Case(
            "StartOfASource",
            "kept.stream = new ReadableStream({ start: kept.never });",
            "kept.tell('read', kept.stream.getReader().read());",
            $"read: {Abandoned}");
        yield return Case(
            "StartOfASink",
            "kept.writer = new WritableStream({ start: kept.never }).getWriter(); kept.write = kept.writer.write('a');",
            "kept.tell('first', kept.write); kept.tell('second', kept.writer.write('b'));",
            $"first: {Abandoned}", $"second: {Abandoned}");
        yield return Case(
            "Write",
            """
            kept.writer = kept.sink(kept.never).getWriter();
            kept.first = kept.writer.write('a');
            kept.second = kept.writer.write('b');
            """,
            """
            kept.tell('first', kept.first);
            kept.tell('second', kept.second);
            kept.tell('third', kept.writer.write('c'));
            kept.tell('ready', kept.writer.ready);
            kept.tell('closed', kept.writer.closed);
            """,
            $"first: {Abandoned}", $"second: {Abandoned}", $"third: {Abandoned}", $"ready: {Abandoned}", $"closed: {Abandoned}");
        yield return Case(
            "Close",
            "kept.writer = new WritableStream({ close: kept.never }).getWriter(); kept.close = kept.writer.close();",
            "kept.tell('close', kept.close); kept.tell('closed', kept.writer.closed);",
            $"close: {Abandoned}", $"closed: {Abandoned}");
        yield return Case(
            "Abort",
            "kept.writer = new WritableStream({ abort: kept.never }).getWriter(); kept.writer.abort('stop');",
            "kept.tell('closed', kept.writer.closed); kept.tell('write', kept.writer.write('a'));",
            "closed: stop", "write: stop");
        yield return Case(
            "AbortBehindAWrite",
            """
            kept.writer = kept.sink(() => { kept.abort = kept.writer.abort('stop'); return kept.never(); }).getWriter();
            kept.writer.write('a');
            """,
            "kept.tell('abort', kept.abort); kept.tell('closed', kept.writer.closed);",
            $"abort: {Abandoned}", "closed: stop");
        yield return Case(
            "Transform",
            """
            kept.transform = new TransformStream({ transform: kept.never });
            kept.reader = kept.transform.readable.getReader();
            kept.read = kept.reader.read();
            kept.writer = kept.transform.writable.getWriter();
            kept.write = kept.writer.write('a');
            """,
            "kept.tell('read', kept.read); kept.tell('write', kept.write); kept.tell('next', kept.writer.write('b'));",
            $"read: {Abandoned}", $"write: {Abandoned}", $"next: {Abandoned}");
        yield return Case(
            "Flush",
            """
            kept.transform = new TransformStream({ flush: kept.never });
            kept.close = kept.transform.writable.close();
            """,
            "kept.tell('close', kept.close); kept.tell('read', kept.transform.readable.getReader().read());",
            $"close: {Abandoned}", $"read: {Abandoned}");
        yield return Case(
            "CancelOfATransformer",
            """
            kept.transform = new TransformStream({ cancel: kept.never });
            kept.transform.readable.cancel('stop');
            """,
            "kept.tell('write', kept.transform.writable.getWriter().write('a'));",
            $"write: {Abandoned}");
    }

    private static IEnumerable<TestCaseData> Pipes()
    {
        const string ReadAndWrite = """
            kept.tell('pipe', kept.pipe);
            kept.log.push('locked: ' + [kept.source.locked, kept.destination.locked]);
            kept.tell('read', kept.source.getReader().read());
            kept.tell('write', kept.destination.getWriter().write('new'));
            """;

        yield return Case(
            "Idle",
            """
            kept.source = kept.idleSource();
            kept.destination = kept.sink(chunk => { kept.log.push('sink wrote ' + chunk); });
            kept.pipe = kept.source.pipeTo(kept.destination);
            """,
            ReadAndWrite,
            "locked: false,false", $"pipe: {Abandoned}", $"read: {Abandoned}", $"write: {Abandoned}");
        yield return Case(
            "DuringAWrite",
            """
            kept.source = kept.idleSource();
            kept.destination = kept.sink(kept.never);
            kept.pipe = kept.source.pipeTo(kept.destination);
            kept.controller.enqueue('old');
            """,
            ReadAndWrite,
            "locked: false,false", $"pipe: {Abandoned}", $"read: {Abandoned}", $"write: {Abandoned}");
        yield return Case(
            "PreventCancel",
            """
            kept.source = kept.idleSource();
            kept.destination = kept.sink(chunk => { kept.log.push('sink wrote ' + chunk); });
            kept.pipe = kept.source.pipeTo(kept.destination, { preventCancel: true });
            """,
            ReadAndWrite + "kept.controller.enqueue('new');",
            "locked: false,false", $"pipe: {Abandoned}", $"write: {Abandoned}", "read: new");
        yield return Case(
            "PreventAbort",
            """
            kept.source = kept.idleSource();
            kept.destination = kept.sink(chunk => { kept.log.push('sink wrote ' + chunk); });
            kept.pipe = kept.source.pipeTo(kept.destination, { preventAbort: true });
            """,
            ReadAndWrite,
            "locked: false,false", "sink wrote new", $"pipe: {Abandoned}", $"read: {Abandoned}", "write: ok");
        yield return Case(
            "PipeThrough",
            """
            kept.source = kept.idleSource();
            kept.out = kept.source.pipeThrough(new TransformStream());
            """,
            "kept.log.push('locked: ' + kept.source.locked); kept.tell('read', kept.out.getReader().read());",
            "locked: false", $"read: {Abandoned}");
    }

    private static IEnumerable<TestCaseData> IdleStreams()
    {
        yield return Case(
            "Source",
            "kept.source = kept.idleSource(); kept.reader = kept.source.getReader();",
            "kept.tell('read', kept.reader.read()); kept.controller.enqueue('a');",
            "read: a");
        yield return Case(
            "SourceWithAReadOfTheEndedCycle",
            "kept.source = kept.idleSource(); kept.reader = kept.source.getReader(); kept.first = kept.reader.read();",
            "kept.tell('first', kept.first); kept.tell('second', kept.reader.read()); kept.controller.enqueue('a'); kept.controller.enqueue('b');",
            "first: a", "second: b");
        yield return Case(
            "SourceWithAChunkLeft",
            "kept.source = new ReadableStream({ start(c) { c.enqueue('a'); c.close(); }, pull: kept.never });",
            "kept.reader = kept.source.getReader(); kept.tell('first', kept.reader.read()); kept.tell('second', kept.reader.read());",
            "first: a", "second: done");
        yield return Case(
            "Sink",
            "kept.writer = kept.sink(chunk => { kept.log.push('sink wrote ' + chunk); }).getWriter();",
            "kept.tell('write', kept.writer.write('a')); kept.tell('close', kept.writer.close());",
            "sink wrote a", "write: ok", "sink closed", "close: ok");
        yield return Case(
            "Transform",
            "kept.transform = new TransformStream({ transform(chunk, c) { c.enqueue(chunk + chunk); } });",
            "kept.tell('read', kept.transform.readable.getReader().read()); kept.tell('write', kept.transform.writable.getWriter().write('a'));",
            "read: aa", "write: ok");
        yield return Case(
            "AsyncIterator",
            "kept.iterator = kept.idleSource()[Symbol.asyncIterator](); kept.iterator.next();",
            "kept.tell('next', kept.iterator.next()); kept.controller.enqueue('a');",
            "next: a");
        yield return Case(
            "AsyncIteratorOfAStreamThatHasEnded",
            "kept.iterator = kept.idleSource()[Symbol.asyncIterator](); kept.iterator.next(); kept.controller.close(); fail();",
            "kept.tell('next', kept.iterator.next());",
            "next: done");
    }

    private static TestCaseData Case(string name, string begin, string use, params string[] log)
        => new TestCaseData(begin, use, log).SetArgDisplayNames(name);

    [TestCaseSource(nameof(PendingWork))]
    public void AStreamThatWaitedForItsSourceOrSinkIsErrored(string begin, string use, string[] log)
        => Run(begin, use).Should().BeEquivalentTo(log);

    [TestCaseSource(nameof(Pipes))]
    public void APipeLetsGoOfItsStreams(string begin, string use, string[] log)
        => Run(begin, use).Should().BeEquivalentTo(log);

    [TestCaseSource(nameof(IdleStreams))]
    public void AStreamThatWaitedForNothingStaysUsable(string begin, string use, string[] log)
        => Run(begin, use).Should().BeEquivalentTo(log);

    /// <summary>
    /// The chunk is read from the original, and the job that passes it on is dropped. The branches would miss a chunk and
    /// never read again.
    /// </summary>
    [TestCase("{}")]
    [TestCase("{ type: 'bytes' }")]
    public void ATeeThatLostAChunkIsErrored(string source)
        => Run(
            $$"""
            kept.source = new ReadableStream({ ...{{source}}, start(c) { kept.controller = c; } });
            kept.branches = kept.source.tee();
            kept.first = kept.branches[0].getReader();
            kept.read = kept.first.read();
            Promise.resolve().then(() => {
                kept.controller.enqueue(new Uint8Array([1]));
                fail();
            });
            """,
            """
            kept.tell('old', kept.read);
            kept.tell('first', kept.first.read());
            kept.tell('second', kept.branches[1].getReader().read());
            try { kept.controller.enqueue(new Uint8Array([2])); } catch (error) { kept.log.push('enqueue: ' + error.name); }
            """)
            .Should().BeEquivalentTo("enqueue: TypeError", $"old: {Abandoned}", $"first: {Abandoned}", $"second: {Abandoned}");

    /// <summary>
    /// A tee that lost nothing goes on, and that includes an error of the original: the reaction that carried it to the
    /// branches ended with the cycle.
    /// </summary>
    [TestCase("{}")]
    [TestCase("{ type: 'bytes' }")]
    public void AnErrorOfTheNextCycleReachesTheBranchesOfATee(string source)
        => Run(
            $$"""
            kept.source = new ReadableStream({ ...{{source}}, start(c) { kept.controller = c; } });
            kept.branches = kept.source.tee();
            """,
            """
            kept.tell('first', kept.branches[0].getReader().read());
            kept.tell('second', kept.branches[1].getReader().read());
            kept.controller.error(new RangeError());
            """)
            .Should().BeEquivalentTo("first: RangeError", "second: RangeError");

    [Test]
    public void TheErrorSaysWhatEndedTheStream()
    {
        var engine = CreateEngine();
        EndCycleAfter(engine, "kept.stream = new ReadableStream({ pull: kept.never });");

        var message = engine.Evaluate("kept.stream.getReader().read().then(() => '', error => error.message)")
            .UnwrapIfPromise().AsString();

        message.Should().StartWith("The stream was abandoned: ").And.Contain(end == CycleEnd.Restore
            ? "RestoreGlobalSnapshot ended the evaluation cycle"
            : "This ended all pending work of the engine.");
    }

    /// <summary>Script that could have handled the rejections is gone, so nobody is told that they are unhandled.</summary>
    [Test]
    public void TheRejectionsAreNotReportedAsUnhandled()
    {
        var engine = CreateEngine();
        var reported = 0;
        engine.Tasks.PromiseRejectionTracker += (_, _) => reported++;

        EndCycleAfter(engine, """
            kept.writer = kept.sink(kept.never).getWriter();
            kept.writer.write('a');
            kept.pipe = kept.idleSource().pipeTo(kept.sink());
            kept.read = new ReadableStream({ pull: kept.never }).getReader().read();
            """);
        engine.Tasks.ProcessTasks();

        reported.Should().Be(0);
    }

    private static Engine CreateEngine()
    {
        var engine = new Engine(options => options.UseWebApis(WebApiFeatures.Streams).LimitMemory(3_500_000));
        engine.SetValue("allocate", new Action(static () => GC.KeepAlive(new byte[2_000_000])));

        // Not a script error: it leaves the engine from inside a job, and the jobs behind it stay queued.
        engine.SetValue("fail", new Action(static () => throw new InterruptedException()));
        engine.Execute(Arrange);
        return engine;
    }

    private void EndCycleAfter(Engine engine, string begin)
    {
        var snapshot = engine.Advanced.CaptureGlobalSnapshot();
        try
        {
            engine.Execute(begin);
        }
        catch (InterruptedException)
        {
        }

        if (end == CycleEnd.Restore)
        {
            engine.Advanced.RestoreGlobalSnapshot(snapshot);
        }
        else
        {
            Invoking(() => engine.Execute("allocate(); allocate();")).Should().ThrowExactly<MemoryLimitExceededException>();
        }
    }

    /// <summary>Runs <paramref name="use"/> in the cycle after that of <paramref name="begin"/> and returns the log.</summary>
    private string[] Run(string begin, string use)
    {
        var engine = CreateEngine();
        EndCycleAfter(engine, begin);

        engine.Execute(use);
        engine.Tasks.ProcessTasks();

        return engine.Evaluate("kept.log.join('\\n')").AsString().Split('\n');
    }

    private sealed class InterruptedException : Exception;
}
#endif
