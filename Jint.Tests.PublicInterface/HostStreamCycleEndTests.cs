#if NET8_0_OR_GREATER
#nullable enable

using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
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
        kept.transfer = stream => structuredClone(stream, { transfer: [stream] });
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
            "PullThatNeverReturned",
            "kept.stream = new ReadableStream({ pull() { fail(); } });",
            "kept.tell('read', kept.stream.getReader().read());",
            $"read: {Abandoned}");
        yield return Case(
            "WriteThatNeverReturned",
            "kept.writer = new WritableStream({ write() { fail(); } }).getWriter(); kept.write = kept.writer.write('a');",
            "kept.tell('write', kept.write); kept.tell('next', kept.writer.write('b'));",
            $"write: {Abandoned}", $"next: {Abandoned}");
        yield return Case(
            "TransformAndCancelAtOnce",
            """
            kept.transform = new TransformStream({ transform: kept.never, cancel() {} }, {}, { highWaterMark: 1 });
            kept.writer = kept.transform.writable.getWriter();
            kept.write = kept.writer.write('a');
            (async () => { for (let i = 0; i < 20; i++) { await null; } kept.transform.readable.cancel('stop').catch(() => {}); })();
            """,
            "kept.tell('write', kept.write); kept.tell('closed', kept.writer.closed);",
            $"write: {Abandoned}", "closed: stop");
        yield return Case(
            "TeeWithAChunkOnItsWayWhenTheSourceCloses",
            """
            kept.branches = kept.idleSource().tee();
            (async () => { for (let i = 0; i < 20; i++) { await null; } kept.controller.enqueue('a'); kept.controller.close(); fail(); })();
            """,
            "kept.tell('first', kept.branches[0].getReader().read()); kept.tell('second', kept.branches[1].getReader().read());",
            $"first: {Abandoned}", $"second: {Abandoned}");
        yield return Case(
            "PipeThatFlushesAfterItsSourceHasClosed",
            """
            kept.source = new ReadableStream({ start(c) { c.enqueue('a'); c.close(); } });
            kept.destination = new WritableStream({ write: kept.never });
            kept.pipe = kept.source.pipeTo(kept.destination);
            """,
            "kept.log.push(`locked: ${kept.source.locked},${kept.destination.locked}`); kept.tell('pipe', kept.pipe); kept.tell('write', kept.destination.getWriter().write('b'));",
            "locked: false,false", $"pipe: {Abandoned}", $"write: {Abandoned}");
        yield return Case(
            "PullOfATeedSource",
            "kept.branches = new ReadableStream({ pull: kept.never }).tee(); kept.reader = kept.branches[0].getReader(); kept.read = kept.reader.read();",
            "kept.tell('first', kept.read); kept.tell('second', kept.branches[1].getReader().read());",
            $"first: {Abandoned}", $"second: {Abandoned}");
        yield return Case(
            "AsyncIterator",
            "kept.iterator = new ReadableStream({ pull: kept.never })[Symbol.asyncIterator](); kept.iterator.next();",
            "kept.tell('next', kept.iterator.next()); kept.tell('after', kept.iterator.next());",
            $"next: {Abandoned}", "after: done");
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
            "kept.writer = new WritableStream({ abort: kept.never }).getWriter(); kept.abort = kept.writer.abort('stop');",
            "kept.tell('abort', kept.abort); kept.tell('closed', kept.writer.closed); kept.tell('write', kept.writer.write('a'));",
            $"abort: {Abandoned}", "closed: stop", "write: stop");
        yield return Case(
            "Cancel",
            "kept.stream = new ReadableStream({ cancel: kept.never }); kept.cancel = kept.stream.cancel('stop');",
            "kept.tell('cancel', kept.cancel); kept.tell('read', kept.stream.getReader().read());",
            $"cancel: {Abandoned}", "read: done");
        yield return Case(
            "CancelOfBothBranchesOfATee",
            "kept.branches = new ReadableStream({ cancel: kept.never }).tee(); kept.cancels = kept.branches.map(x => x.cancel('stop'));",
            "kept.tell('first', kept.cancels[0]); kept.tell('second', kept.cancels[1]);",
            $"first: {Abandoned}", $"second: {Abandoned}");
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
            "BackpressureOfATransform",
            "kept.transform = new TransformStream(); kept.writer = kept.transform.writable.getWriter(); kept.write = kept.writer.write('a');",
            "kept.tell('write', kept.write); kept.tell('read', kept.transform.readable.getReader().read());",
            $"write: {Abandoned}", $"read: {Abandoned}");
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
            kept.cancel = kept.transform.readable.cancel('stop');
            """,
            "kept.tell('cancel', kept.cancel); kept.tell('write', kept.transform.writable.getWriter().write('a'));",
            $"cancel: {Abandoned}", $"write: {Abandoned}");
    }

    /// <summary>The channel of a transferred stream belongs to its cycle, so the stream ends with it even when it is idle.</summary>
    private static IEnumerable<TestCaseData> TransferredStreams()
    {
        yield return Case(
            "IdleSink",
            "kept.stream = kept.transfer(kept.sink(() => {}));",
            // An errored stream refuses a close with a TypeError, and `closed` tells the reason.
            "kept.tell('close', kept.stream.close()); kept.tell('closed', kept.stream.getWriter().closed);",
            "close: TypeError", $"closed: {Abandoned}");
        yield return Case(
            "SinkWithAWriter",
            "kept.writer = kept.transfer(kept.sink(() => {})).getWriter();",
            "kept.tell('closed', kept.writer.closed); kept.tell('ready', kept.writer.ready); kept.tell('write', kept.writer.write('a'));",
            $"closed: {Abandoned}", $"ready: {Abandoned}", $"write: {Abandoned}");
        yield return Case(
            "SinkThatTakesNoMore",
            """
            kept.writer = kept.transfer(kept.sink(kept.never)).getWriter();
            kept.writes = ['a', 'b', 'c'].map(chunk => kept.writer.write(chunk));
            kept.close = kept.writer.close();
            """,
            "kept.tell('last', kept.writes[2]); kept.tell('close', kept.close);",
            $"last: {Abandoned}", $"close: {Abandoned}");
        yield return Case(
            "IdleSource",
            "kept.reader = kept.transfer(kept.idleSource()).getReader();",
            "kept.tell('closed', kept.reader.closed); kept.tell('read', kept.reader.read());",
            $"closed: {Abandoned}", $"read: {Abandoned}");
        yield return Case(
            "SourceWithAReadOfTheEndedCycle",
            "kept.read = kept.transfer(kept.idleSource()).getReader().read();",
            "kept.tell('read', kept.read);",
            $"read: {Abandoned}");
        yield return Case(
            "Transform",
            "kept.stream = kept.transfer(new TransformStream()); kept.read = kept.stream.readable.getReader().read();",
            "kept.tell('read', kept.read); kept.tell('closed', kept.stream.writable.getWriter().closed);",
            $"read: {Abandoned}", $"closed: {Abandoned}");
        yield return Case(
            "SourceThatIsTeed",
            "kept.branches = kept.transfer(kept.idleSource()).tee(); kept.read = kept.branches[0].getReader().read();",
            "kept.tell('first', kept.read); kept.tell('second', kept.branches[1].getReader().closed);",
            $"first: {Abandoned}", $"second: {Abandoned}");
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
            "WaitingForADestinationThatIsNotReady",
            """
            kept.source = kept.idleSource();
            kept.destination = new WritableStream({ write(chunk) { kept.log.push('sink wrote ' + chunk); } }, { highWaterMark: 0 });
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
            "ByteSourceWithAByobReadOfTheEndedCycle",
            """
            kept.source = new ReadableStream({ type: 'bytes', start(c) { kept.controller = c; } });
            kept.read = kept.source.getReader({ mode: 'byob' }).read(new Uint8Array(1));
            """,
            "kept.tell('read', kept.read); kept.controller.byobRequest.view[0] = 7; kept.controller.byobRequest.respond(1);",
            "read: 7");
        yield return Case(
            "SinkWhoseWriterWaitsForReady",
            """
            kept.writer = new WritableStream({ write(chunk) { kept.log.push('sink wrote ' + chunk); } }, { highWaterMark: 0 }).getWriter();
            kept.ready = kept.writer.ready;
            """,
            "kept.tell('write', kept.writer.write('a')); kept.tell('close', kept.writer.close()); kept.tell('closed', kept.writer.closed);",
            "sink wrote a", "write: ok", "close: ok", "closed: ok");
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
            "AsyncIteratorWhoseSourceGoesOnFirst",
            "kept.iterator = kept.idleSource()[Symbol.asyncIterator](); kept.iterator.next();",
            "kept.controller.enqueue('a'); kept.controller.enqueue('b'); kept.tell('first', kept.iterator.next()); kept.tell('second', kept.iterator.next());",
            "first: a", "second: b");
        yield return Case(
            "AsyncIteratorWithAChunkThatNobodyGot",
            """
            kept.iterator = new ReadableStream({ start(c) { kept.controller = c; } }, { highWaterMark: 0 })[Symbol.asyncIterator]();
            kept.iterator.next();
            (async () => { for (let i = 0; i < 20; i++) { await null; } kept.controller.enqueue('a'); fail(); })();
            """,
            "kept.tell('first', kept.iterator.next()); kept.tell('second', kept.iterator.next()); kept.controller.enqueue('b');",
            "first: a", "second: b");
        yield return Case(
            "ReturnOfAnAsyncIterator",
            "kept.iterator = kept.idleSource()[Symbol.asyncIterator](); kept.iterator.next();",
            "kept.tell('return', kept.iterator.return()); kept.controller.enqueue('a');",
            "source cancelled", "return: done");
        yield return Case(
            "AsyncIteratorOfAStreamThatHasEnded",
            "kept.iterator = kept.idleSource()[Symbol.asyncIterator](); kept.iterator.next(); kept.controller.close(); fail();",
            "kept.tell('next', kept.iterator.next());",
            "next: done");
        yield return Case(
            "TransferredSourceThatHasEnded",
            """
            kept.reader = kept.transfer(new ReadableStream({ start(c) { c.enqueue('a'); c.close(); } })).getReader();
            kept.first = kept.reader.read();
            kept.second = kept.reader.read();
            """,
            "kept.tell('first', kept.first); kept.tell('second', kept.second); kept.tell('closed', kept.reader.closed); kept.tell('next', kept.reader.read());",
            "first: a", "second: done", "closed: ok", "next: done");
        yield return Case(
            "TransferredSinkThatHasEnded",
            "kept.writer = kept.transfer(kept.sink(() => {})).getWriter(); kept.writer.close();",
            "kept.tell('closed', kept.writer.closed);",
            "sink closed", "closed: ok");
    }

    private static TestCaseData Case(string name, string begin, string use, params string[] log)
        => new TestCaseData(begin, use, log).SetArgDisplayNames(name);

    [TestCaseSource(nameof(PendingWork))]
    public void AStreamThatWaitedForItsSourceOrSinkIsErrored(string begin, string use, string[] log)
        => Run(begin, use).Should().BeEquivalentTo(log);

    [TestCaseSource(nameof(TransferredStreams))]
    public void ATransferredStreamIsErrored(string begin, string use, string[] log)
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
    /// A branch can have work pending alone, its own or that of its pipe. The other one stays usable, and it does not wait for
    /// the first when it is cancelled.
    /// </summary>
    [Test]
    public void ABranchThatIsErroredAloneLeavesTheOtherOneUsable(
        [Values("{}", "{ type: 'bytes' }")] string source,
        [Values("kept.first = kept.branches[0].getReader(); kept.first.read(); fail();", "kept.branches[0].pipeTo(kept.sink());")] string work)
        => Run(
            $$"""
            kept.source = new ReadableStream({ ...{{source}}, start(c) { kept.controller = c; }, cancel() { kept.log.push('source cancelled'); } });
            kept.branches = kept.source.tee();
            kept.second = kept.branches[1].getReader();
            kept.read = kept.second.read();
            (async () => { for (let i = 0; i < 20; i++) { await null; } {{work}} })();
            """,
            """
            kept.tell('first', (kept.first ?? kept.branches[0].getReader()).closed);
            kept.read.then(result => { kept.log.push('second: ' + result.value.length); });
            kept.controller.enqueue(new Uint8Array(3));
            kept.read.then(() => { kept.tell('cancel', kept.second.cancel()); });
            """)
            .Should().BeEquivalentTo($"first: {Abandoned}", "second: 3", "source cancelled", "cancel: ok");

    /// <summary>A transport that takes no more of the body has stopped the reads, and nothing else tells the writer.</summary>
    [TestCase(
        "kept.source = new ReadableStream({ type: 'bytes', start(c) { kept.controller = c; } }); kept.upload(kept.source);",
        "kept.log.push('locked: ' + kept.source.locked); kept.tell('read', kept.source.getReader().read());",
        "locked: false", "read: AbortError")]
    [TestCase(
        """
        kept.transform = new TransformStream();
        kept.writer = kept.transform.writable.getWriter();
        kept.upload(kept.transform.readable);
        for (let i = 0; i < 4; i++) { kept.writer.write(new Uint8Array(1)).catch(() => {}); }
        """,
        "kept.log.push('locked: ' + kept.transform.readable.locked); kept.tell('write', kept.writer.write(new Uint8Array(1)));",
        "locked: false", "write: AbortError")]
    public void AnUploadLetsGoOfItsBody(string begin, string use, string locked, string outcome)
    {
        var engine = CreateEngine(static options => options.UseFetch(static fetch => fetch.HttpClient = new HttpClient(new PendingHandler())));
        engine.Execute("kept.upload = body => { fetch('https://example.org/', { method: 'POST', body, duplex: 'half' }).catch(() => {}); };");

        Run(engine, begin, use).Should().BeEquivalentTo(locked, outcome);
    }

    /// <summary>
    /// A source or a sink of the host runs without script on the stack, so it can end the cycle and then return normally.
    /// Nothing may take its answer for that of an operation that is still in flight. Only a restore can do this: an exceeded
    /// limit leaves the call with an exception.
    /// </summary>
    [TestCase("kept.stream = new ReadableStream({ pull: endCycle });", "kept.tell('read', kept.stream.getReader().read());", "read: AbortError")]
    [TestCase(
        "kept.writer = new WritableStream({ write: endCycle }).getWriter(); kept.first = kept.writer.write('a');",
        "kept.tell('first', kept.first); kept.tell('second', kept.writer.write('b'));",
        "first: AbortError", "second: AbortError")]
    [TestCase(
        "kept.writer = new WritableStream({ close: endCycle }).getWriter(); kept.first = kept.writer.close();",
        "kept.tell('close', kept.first); kept.tell('closed', kept.writer.closed);",
        "close: AbortError", "closed: AbortError")]
    [TestCase(
        "kept.writer = new WritableStream({ abort: endCycle }).getWriter(); kept.writer.abort('stop');",
        "kept.tell('closed', kept.writer.closed);",
        "closed: stop")]
    [TestCase(
        "kept.source = kept.idleSource(); kept.pipe = kept.source.pipeTo(new WritableStream({ write: endCycle })); kept.controller.enqueue('a');",
        "kept.tell('pipe', kept.pipe); kept.log.push('locked: ' + kept.source.locked);",
        "pipe: AbortError", "locked: false")]
    [TestCase(
        "kept.pipe = new ReadableStream({ start(c) { c.close(); } }).pipeTo(new WritableStream({ close: endCycle }));",
        "kept.tell('pipe', kept.pipe);",
        "pipe: AbortError")]
    [TestCase(
        "kept.pipe = new ReadableStream({ start(c) { c.enqueue('a'); c.close(); } }).pipeTo(new WritableStream({ close: endCycle }));",
        "kept.tell('pipe', kept.pipe);",
        "pipe: AbortError")]
    [TestCase(
        "kept.pipe = new ReadableStream({ start(c) { c.error('broken'); } }).pipeTo(new WritableStream({ abort: endCycle }));",
        "kept.tell('pipe', kept.pipe);",
        "pipe: AbortError")]
    [TestCase(
        "kept.pipe = new ReadableStream({ cancel: endCycle }).pipeTo(new WritableStream({ start(c) { c.error('broken'); } }));",
        "kept.tell('pipe', kept.pipe);",
        "pipe: AbortError")]
    public void ACycleCanEndInsideASourceOrSinkOfTheHost(string begin, string use, params string[] log)
    {
        var engine = CreateEngine();
        GlobalSnapshot? snapshot = null;
        var ended = 0;
        engine.SetValue("endCycle", new Action(() =>
        {
            engine.Advanced.RestoreGlobalSnapshot(snapshot!);
            ended++;
        }));
        snapshot = engine.Advanced.CaptureGlobalSnapshot();
        Invoking(() => engine.Execute(begin + " fail();")).Should().ThrowExactly<InterruptedException>();

        engine.Tasks.ProcessTasks();

        ended.Should().Be(1);
        engine.Execute(use);
        engine.Evaluate("kept.log.join('\\n')").AsString().Split('\n').Should().BeEquivalentTo(log);
    }

    /// <summary>
    /// A tee that lost nothing goes on, and that includes an error of the original: the reaction that carried it to the
    /// branches ended with the cycle. A branch is told at once, not only when it is read.
    /// </summary>
    [Test]
    public void AnErrorOfALaterCycleReachesTheBranchesOfATee(
        [Values("{}", "{ type: 'bytes' }")] string source,
        [Values("closed", "read()")] string wait,
        [Values(1, 2)] int cycles)
    {
        var engine = CreateEngine();
        EndCycleAfter(engine, $$"""
            kept.source = new ReadableStream({ ...{{source}}, start(c) { kept.controller = c; } });
            kept.branches = kept.source.tee();
            """);
        for (var i = 1; i < cycles; i++)
        {
            EndCycleAfter(engine, "");
        }

        Use(engine, $$"""
            kept.tell('first', kept.branches[0].getReader().{{wait}});
            kept.tell('second', kept.branches[1].getReader().{{wait}});
            kept.controller.error(new RangeError());
            """).Should().BeEquivalentTo("first: RangeError", "second: RangeError");
    }

    /// <summary>The original has failed, and the reaction that tells the branches is dropped before it runs.</summary>
    [TestCase("{}")]
    [TestCase("{ type: 'bytes' }")]
    public void AnErrorOfTheEndedCycleReachesTheBranchesOfATee(string source)
        => Run(
            $$"""
            kept.source = new ReadableStream({ ...{{source}}, start(c) { kept.controller = c; } });
            kept.branches = kept.source.tee();
            (async () => { for (let i = 0; i < 20; i++) { await null; } kept.controller.error(new RangeError()); fail(); })();
            """,
            "kept.branches.forEach(branch => kept.tell('closed', branch.getReader().closed));")
            .Should().BeEquivalentTo("closed: RangeError", "closed: RangeError");

    /// <summary>Nobody has read a branch, so no read of the original fails that could tell them.</summary>
    [Test]
    public void TheBranchesOfATeeAreErroredWithTheirOriginal()
        => Run(
            "kept.branches = new ReadableStream({ type: 'bytes', pull: kept.never }, { highWaterMark: 1 }).tee();",
            "kept.branches.forEach(branch => kept.tell('closed', branch.getReader().closed));")
            .Should().BeEquivalentTo($"closed: {Abandoned}", $"closed: {Abandoned}");

    /// <summary>The limit ends the cycle while the engine is inside the source, before its promise exists.</summary>
    [TestCase("start() { allocate(); allocate(); }", "")]
    [TestCase("pull() { allocate(); allocate(); }", "read: AbortError")]
    [TestCase("start(c) { c.enqueue('a'); }, pull() { allocate(); allocate(); }", "read: AbortError")]
    public void AStreamIsErroredWhenItsSourceExceedsTheMemoryLimit(string source, string log)
    {
        var engine = CreateEngine();
        Invoking(() => engine.Execute($"kept.stream = new ReadableStream({{ {source} }}, {{ highWaterMark: 2 }});"))
            .Should().ThrowExactly<MemoryLimitExceededException>();
        EndCycleAfter(engine, "");

        engine.Execute("if (kept.stream) { kept.tell('read', kept.stream.getReader().read()); }");

        engine.Evaluate("kept.log.join()").AsString().Should().Be(log);
    }

    /// <summary>
    /// The original of a tee follows its branches, and it can be a branch itself. No depth may end the process, so the way down
    /// takes no more stack for more levels.
    /// </summary>
    [Test]
    public void AbandoningNestedTeesNeedsNoStackPerLevel()
    {
        DedicatedThread.Run(() =>
        {
            // The first round compiles methods, which needs stack of its own.
            EndCycleOfNestedTees(1000);
            var few = EndCycleOfNestedTees(100);
            var many = EndCycleOfNestedTees(1000);

            TestContext.Out.WriteLine($"STACK {few} | {many}");
            // A call for each level took 170 KB more. With the loop it still varies, by up to 17 KB.
            many.Should().BeLessThan(few + 64 * 1024);
        }, maxStackSize: DedicatedThread.LargeStackSize);
    }

    /// <summary>The way down from the branches ends at a transform stream, and takes its writable side along.</summary>
    [Test]
    public void ATransformStreamIsErroredWithTheNestedTeesOfItsReadableSide()
        => Run(
            """
            kept.transform = new TransformStream();
            const [first, second] = kept.transform.readable.tee(), [third, fourth] = first.tee();
            for (const x of [third, fourth, second]) x.pipeTo(kept.sink());
            """,
            "kept.tell('closed', kept.transform.writable.getWriter().closed);")
            .Should().Equal($"closed: {Abandoned}");

    /// <summary>The bytes of stack that the end of the cycle needs.</summary>
    private long EndCycleOfNestedTees(int depth)
    {
        var engine = CreateEngine();
        var snapshot = engine.Advanced.CaptureGlobalSnapshot();
        engine.Execute("kept.outer = kept.idleSource(); kept.others = []; kept.all = [];");

        // The memory limit is one for each call.
        for (var i = 0; i < depth; i += 50)
        {
            engine.Execute("for (let i = 0; i < 50; i++) { const [x, y] = kept.outer.tee(); kept.others.push(y); kept.all.push(y); kept.outer = x; }");
        }

        // The streams that wait are abandoned from the last one to the first, and the outermost has to take the chain with it.
        engine.Execute("kept.outer.pipeTo(new WritableStream()).catch(() => { });");
        for (var i = 0; i < depth; i += 50)
        {
            engine.Execute("for (const y of kept.others.splice(0, 50)) y.pipeTo(new WritableStream()).catch(() => { });");
        }

        engine.Evaluate("kept.controller.desiredSize").IsNumber().Should().BeTrue();

        var used = StackUse.Of(() => EndCycle(engine, snapshot));

        // The size is null for a stream that is errored. The originals in between are locked for good, so script cannot ask
        // them, but the way to the source goes only through those that are errored.
        engine.Evaluate("kept.controller.desiredSize").IsNull().Should().BeTrue("the innermost source of {0} levels has to be reached", depth);
        engine.Execute("var errored = 0; for (const x of [kept.outer, ...kept.all]) x.getReader().closed.catch(e => { errored += e.name === 'AbortError'; });");
        engine.Tasks.ProcessTasks();
        engine.Evaluate("errored").AsNumber().Should().Be(depth + 1);
        return used;
    }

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

    /// <summary>
    /// Only a timer of the ended cycle holds the stream, and the garbage is collected while the cycle ends. The promise is kept,
    /// and it does not lead to the stream.
    /// </summary>
    [Test]
    public void ACollectionWhileTheCycleEndsLosesNoStream()
    {
        var collection = new CollectionAtCycleEnd();
        var engine = CreateEngine(options =>
        {
            options.UseWebApis(WebApiFeatures.Timers);
            collection.Install(options);
        });

        EndCycleAfter(engine, """
            (() => {
              const reader = new ReadableStream({ pull: kept.never }).getReader();
              kept.read = reader.read();
              setTimeout(() => reader.releaseLock(), 1e6);
            })();
            """ + CollectionAtCycleEnd.Begin, collection);

        collection.HasRun.Should().BeTrue();
        Use(engine, "kept.tell('read', kept.read);").Should().Equal($"read: {Abandoned}");
    }

    private static Engine CreateEngine(Action<Options>? configure = null)
    {
        var engine = new Engine(options =>
        {
            options.UseWebApis(WebApiFeatures.Streams | WebApiFeatures.StructuredClone).LimitMemory(3_500_000);
            configure?.Invoke(options);
        });
        engine.SetValue("allocate", new Action(static () => GC.KeepAlive(new byte[2_000_000])));

        // Not a script error: it leaves the engine from inside a job, and the jobs behind it stay queued.
        engine.SetValue("fail", new Action(static () => throw new InterruptedException()));
        engine.Execute(Arrange);
        return engine;
    }

    private void EndCycleAfter(Engine engine, string begin, CollectionAtCycleEnd? collection = null)
    {
        var snapshot = engine.Advanced.CaptureGlobalSnapshot();
        try
        {
            engine.Execute(begin);
        }
        catch (InterruptedException)
        {
        }

        // They can keep an object alive that nothing else of the cycle holds.
        engine.Advanced.DiscardInterpreterCaches();

        collection?.ExpectNow();
        EndCycle(engine, snapshot);
    }

    private void EndCycle(Engine engine, GlobalSnapshot snapshot)
    {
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
    private string[] Run(string begin, string use) => Run(CreateEngine(), begin, use);

    private string[] Run(Engine engine, string begin, string use)
    {
        EndCycleAfter(engine, begin);

        return Use(engine, use);
    }

    private static string[] Use(Engine engine, string use)
    {
        engine.Execute(use);
        engine.Tasks.ProcessTasks();

        return engine.Evaluate("kept.log.join('\\n')").AsString().Split('\n');
    }

    private sealed class InterruptedException : Exception;

    /// <summary>Takes a request and neither reads its body nor answers.</summary>
    private sealed class PendingHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("The pending request should have been cancelled.");
        }
    }
}
#endif
