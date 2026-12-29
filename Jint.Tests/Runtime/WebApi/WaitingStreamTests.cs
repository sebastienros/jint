#if NET8_0_OR_GREATER
#nullable enable

using System.Text;
using Jint.Native.Array;
using Jint.Native.Promise;
using Jint.WebApi;
using Jint.WebApi.Streams;

namespace Jint.Tests.Runtime.WebApi;

/// <summary>
/// Which streams the engine has to find when an evaluation cycle ends. Only the ones that wait for something: an idle
/// stream must not cost a weak handle, and most streams live for one request. What the end of a cycle then does is in
/// <c>HostStreamCycleEndTests</c> of the public interface tests.
/// </summary>
public class WaitingStreamTests
{
    [TestCase("new ReadableStream()")]
    [TestCase("new ReadableStream({ pull(c) { c.enqueue('a'); } })")]
    [TestCase("new ReadableStream({ type: 'bytes' })")]
    [TestCase("new ReadableStream({ start() { throw new RangeError(); } })")]
    [TestCase("new WritableStream()")]
    [TestCase("new TransformStream()")]
    [TestCase("s = new WritableStream(); w = s.getWriter(); w.write('a'); w.close();")]
    [TestCase("s = new WritableStream(); s.abort('stop').catch(() => {});")]
    [TestCase("s = new TransformStream(); s.writable.getWriter().write('a'); s.readable.getReader().read();")]
    [TestCase("s = new TransformStream(); s.readable.cancel('stop');")]
    [TestCase("s = new ReadableStream({ start(c) { c.enqueue('a'); c.close(); } }); s.pipeTo(new WritableStream());")]
    public void AStreamThatWaitsForNothingIsNotListed(string create)
        => CountWaiting($"try {{ {create} }} catch (error) {{ if (!(error instanceof RangeError)) {{ throw error; }} }}", expected: 0);

    [TestCase("kept = new ReadableStream({ start() { return pending; } });", 1)]
    [TestCase("kept = new ReadableStream({ type: 'bytes', start() { return pending; } });", 1)]
    [TestCase("kept = new WritableStream({ start() { return pending; } });", 1)]
    [TestCase("kept = new TransformStream({ start() { return pending; } });", 2)]
    [TestCase("kept = new ReadableStream({ pull() { return pending; } });", 1)]
    [TestCase("kept = new ReadableStream({ type: 'bytes', pull() { return pending; } }, { highWaterMark: 1 });", 1)]
    [TestCase("kept = new WritableStream({ write() { return pending; } }); kept.getWriter().write('a');", 1)]
    [TestCase("kept = new WritableStream({ close() { return pending; } }); kept.close();", 1)]
    [TestCase("kept = new WritableStream({ abort() { return pending; } }); kept.abort('stop');", 1)]
    [TestCase("kept = new TransformStream({ cancel() { return pending; } }); kept.readable.cancel('stop');", 2)]
    [TestCase("kept = new ReadableStream({ cancel() { return pending; } }); kept.cancel('stop');", 1)]
    [TestCase("kept = new TransformStream({ flush() { return pending; } }); kept.writable.close();", 1)]
    public void AStreamIsListedUntilItsSourceOrSinkHasSettled(string create, int expected)
    {
        var engine = CountWaiting(create, expected);

        engine.Execute("settle();");

        engine.WaitingStreams.GetLive().Should().BeEmpty();
    }

    /// <summary>The transformer still works on a chunk when its stream is cancelled, and each call ends its own wait only.</summary>
    [TestCase("settle();", "settleOther();")]
    [TestCase("settleOther();", "settle();")]
    public void AStreamIsListedUntilTheLastOfItsWaitsIsOver(string first, string second)
    {
        var engine = CountWaiting(
            """
            var settleOther, other = new Promise(resolve => { settleOther = resolve; });
            kept = new TransformStream({ transform() { return pending; }, cancel() { return other; } }, {}, { highWaterMark: 1 });
            kept.writable.getWriter().write('a').catch(() => {});
            (async () => { for (let i = 0; i < 20; i++) { await null; } kept.readable.cancel('stop').catch(() => {}); })();
            """,
            expected: 2);

        engine.Execute(first);
        engine.WaitingStreams.GetLive().Should().ContainSingle(static stream => stream is JsWritableStream);
        engine.Execute(second);
        engine.WaitingStreams.GetLive().Should().NotContain(static stream => stream is JsWritableStream);
    }

    /// <summary>
    /// A pipe locks two streams, and neither of them has to wait for anything itself. The source can be closed before the
    /// pipe has written what it read.
    /// </summary>
    [TestCase("start(c) { controller = c; }", "{}", "controller.close();")]
    [TestCase("start(c) { c.enqueue('a'); c.close(); }", "{ write() { return pending; } }", "settle();")]
    public void AStreamIsListedWhileAPipeLocksIt(string source, string sink, string finish)
    {
        var engine = CountWaiting(
            $"kept = new ReadableStream({{ {source} }}); kept.pipeTo(kept.destination = new WritableStream({sink}));",
            expected: 2);

        engine.Execute(finish);

        engine.WaitingStreams.GetLive().Should().BeEmpty();
    }

    /// <summary>Every new stream waits for its <c>start()</c>, so a handle for each would be one more finalizer for each.</summary>
    [Test]
    public void TheListUsesAnEntryAgain()
    {
        var removed = new WeakRegistry<object>();
        var inert = new WeakRegistry<object>(static _ => true);
        var target = new object();
        var first = removed.Add(target);
        removed.Remove(first);

        for (var i = 0; i < 1000; i++)
        {
            var entry = removed.Add(target);
            entry.Should().BeSameAs(first);
            removed.Remove(entry);

            inert.Add(target).Index.Should().BeLessThan(16);
        }

        removed.GetLive().Should().BeEmpty();
    }

    [Test]
    public void TheListKeepsWhatIsAddedWhileOthersAreRemoved()
    {
        var random = new Random(1);
        var registry = new WeakRegistry<object>();
        var expected = new List<(object Target, WeakRegistry<object>.Entry Entry)>();

        for (var i = 0; i < 2000; i++)
        {
            if (expected.Count > 0 && random.Next(5) < 2)
            {
                var index = random.Next(expected.Count);
                registry.Remove(expected[index].Entry);
                expected.RemoveAt(index);
            }
            else
            {
                var target = new object();
                expected.Add((target, registry.Add(target)));
            }

            registry.GetLive().ToHashSet().SetEquals(expected.Select(static x => x.Target)).Should().BeTrue();
        }
    }

    /// <summary>
    /// A source that never answers does not keep its stream alive, nor does a tee that nobody reads. The end of a cycle does
    /// not pay for what a burst of such streams has left behind.
    /// </summary>
    [TestCase("new ReadableStream({ pull() { return new Promise(() => {}); } });")]
    [TestCase("new ReadableStream().tee();")]
    public void AStreamThatWaitsForEverIsCollected(string create)
    {
        var engine = new Engine(static options => options.UseWebApis(WebApiFeatures.Streams));
        var snapshot = engine.Advanced.CaptureGlobalSnapshot();
        AllocatedByARestore();
        var before = AllocatedByARestore();
        engine.Execute($"for (let i = 0; i < 20000; i++) {{ {create} }}");

        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);

        // Script that has just run can leave the last few reachable.
        engine.WaitingStreams.GetLive().Count.Should().BeLessThan(10);
        engine.WaitingStreams.Add((JsStream) engine.Evaluate("new ReadableStream()")).Index.Should().BeLessThan(10);

        engine.Advanced.RestoreGlobalSnapshot(snapshot);
        AllocatedByARestore().Should().BeLessThan(before + 1000);

        long AllocatedByARestore()
        {
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            engine.Advanced.RestoreGlobalSnapshot(snapshot);
            return GC.GetAllocatedBytesForCurrentThread() - allocated;
        }
    }

    /// <summary>
    /// Whether every wait is announced to the engine. Random operations run on streams whose sources, sinks and transformers
    /// answer at once, later or never, break off with an exception of the host, or end the cycle themselves. After each one,
    /// the list has to agree with the slots that the standard keeps for the same thing. After the end of the cycle no stream
    /// may be left waiting. In the end every stream can be cancelled or aborted, whether its cycle has ended or not, and then
    /// every promise that a stream ever answered has settled, also when an exception broke off what it was for.
    /// </summary>
    [Test]
    public void EveryWaitIsListed()
    {
        var restoresInside = 0;
        for (var seed = 0; seed < 150; seed++)
        {
            var random = new Random(seed);
            var trace = new StringBuilder($"seed {seed}:");
            var engine = new Engine(static options => options.UseWebApis(WebApiFeatures.Streams));
            engine.SetValue("pick", new Func<int, int>(random.Next));
            engine.SetValue("trace", new Action<string>(name => trace.Append(' ').Append(name)));
            engine.SetValue("fail", new Action(static () => throw new HostFailureException()));
            GlobalSnapshot? snapshot = null;
            var finishing = false;
            engine.SetValue("endCycle", new Action(() =>
            {
                if (finishing)
                {
                    return;
                }

                try
                {
                    engine.Advanced.RestoreGlobalSnapshot(snapshot!);
                    trace.Append(" (cycle ended)");
                    restoresInside++;
                }
                catch (InvalidOperationException)
                {
                    // Refused while script is on the stack.
                }
            }));
            engine.Execute(RandomOperations);
            snapshot = engine.Advanced.CaptureGlobalSnapshot();
            var streams = (ArrayInstance) engine.Evaluate("streams");

            for (var step = 0; step < 50; step++)
            {
                Try(() => engine.Execute(random.Next(3) == 0 ? "step(); fail();" : "step();"));
                Try(engine.Tasks.ProcessTasks);
                Check(waitsAreOver: false);
            }

            if (seed % 2 == 0)
            {
                trace.Append(" restore");
                engine.Advanced.RestoreGlobalSnapshot(snapshot);
                Check(waitsAreOver: true);
            }

            finishing = true;
            engine.Execute("finish();");
            engine.Evaluate("unsettled").AsNumber().Should().Be(0, "{0}", trace);

            void Try(Action action)
            {
                try
                {
                    action();
                }
                catch (HostFailureException)
                {
                    trace.Append(" (failed)");
                }
            }

            void Check(bool waitsAreOver)
            {
                var listed = engine.WaitingStreams.GetLive();
                foreach (var stream in streams.Cast<JsStream>())
                {
                    var waits = WaitsByTheStandard(stream);
                    var isLocked = stream is JsReadableStream { Reader.Holder: not null } or JsWritableStream { Writer.Holder: not null };

                    stream.HasPendingWork.Should().Be(waits, "{0} is {1}", trace, Describe(stream));
                    listed.Contains(stream).Should().Be(waits || isLocked || IsOfNoInterest(stream), "{0} is {1}", trace, Describe(stream));
                    (waits && waitsAreOver).Should().BeFalse("{0} is {1}", trace, Describe(stream));
                }
            }
        }

        restoresInside.Should().BePositive();
    }

    private static bool WaitsByTheStandard(JsStream stream)
    {
        if (stream is JsReadableStream readable)
        {
            var (started, pulling) = readable.Controller is JsReadableByteStreamController bytes
                ? (bytes.Started, bytes.Pulling)
                : (readable.DefaultController.Started, readable.DefaultController.Pulling);

            // The source's cancel() has no slot of its own.
            return readable.InFlightCancel is not null
                || (readable.State == ReadableStreamState.Readable && !readable.Controller.CloseRequested && (!started || pulling));
        }

        var writable = (JsWritableStream) stream;
        return writable.State switch
        {
            WritableStreamState.Writable => !writable.Controller.Started
                || WritableStreamOperations.HasOperationMarkedInFlight(writable)
                || writable.Transform?.Controller.FinishCapability is { } finish && StreamPromises.PromiseOf(finish).State == PromiseState.Pending,
            WritableStreamState.Erroring => true,

            // The sink's abort() has no slot of its own. A stream has to be listed when somebody waits for it.
            WritableStreamState.Errored => writable.HasPendingWork
                || writable.CloseRequest is not null
                || writable.Writer?.ClosedPromise.State == PromiseState.Pending,
            _ => false,
        };
    }

    /// <summary>A source that still works for a stream that is closed, closing or errored: listed, and left alone.</summary>
    private static bool IsOfNoInterest(JsStream stream)
        => stream is JsReadableStream { InFlightCancel: null } readable
        && (readable.State != ReadableStreamState.Readable || readable.Controller.CloseRequested)
        && stream.Engine.WaitingStreams.GetLive().Contains(stream);

    private static string Describe(JsStream stream) => stream switch
    {
        JsReadableStream readable => $"a readable stream that is {readable.State}",
        JsWritableStream writable => $"a writable stream that is {writable.State}",
        _ => stream.ToString(),
    };

    private const string RandomOperations = """
        var streams = [], transforms = [], readers = [], writers = [], controllers = [], pending = [], asked = [];
        const ask = promise => { if (promise) { asked.push(promise); promise.catch(() => {}); } };
        const any = list => list[pick(list.length)];
        var calm = false, unsettled = 0;
        const answer = () => {
            if (calm) { return; }
            switch (pick(8)) {
                case 0: fail();
                case 1: throw new RangeError();
                case 2: case 3: case 4: return new Promise((resolve, reject) => { pending.push({ resolve, reject }); });
            }
        };
        const source = () => ({
            type: pick(2) ? 'bytes' : undefined,
            start(c) { controllers.push(c); return answer(); }, pull: orEndCycle(), cancel: orEndCycle(),
        });
        const orEndCycle = () => pick(8) ? answer : endCycle;
        const sink = () => ({
            start(c) { controllers.push(c); return answer(); }, write: orEndCycle(), close: orEndCycle(), abort: orEndCycle(),
        });
        const transformer = () => ({
            start(c) { controllers.push(c); return answer(); },
            transform(chunk, c) { c.enqueue(chunk); return answer(); }, flush: orEndCycle(), cancel: orEndCycle(),
        });
        const operations = {
            readable() { streams.push(new ReadableStream(source(), { highWaterMark: pick(3) })); },
            writable() { streams.push(new WritableStream(sink(), { highWaterMark: pick(3) })); },
            transform() {
                const t = new TransformStream(transformer(), { highWaterMark: pick(3) }, { highWaterMark: pick(3) });
                streams.push(t.readable, t.writable);
            },
            reader() { readers.push(any(streams).getReader(pick(3) ? undefined : { mode: 'byob' })); },
            read() { ask(any(readers).read(pick(2) ? undefined : new Uint8Array(2))); },
            releaseReader() { any(readers).releaseLock(); },
            cancelReader() { ask(any(readers).cancel('stop')); },
            writer() { writers.push(any(streams).getWriter()); },
            write() { ask(any(writers).write(new Uint8Array(1))); },
            closeWriter() { ask(any(writers).close()); },
            releaseWriter() { any(writers).releaseLock(); },
            abortWriter() { ask(any(writers).abort('stop')); },
            cancel() { ask(any(streams).cancel('stop')); },
            abort() { ask(any(streams).abort('stop')); },
            close() { ask(any(streams).close()); },
            tee() { streams.push(...any(streams).tee()); },
            pipe() {
                ask(any(streams).pipeTo(any(streams), { preventCancel: !pick(2), preventAbort: !pick(2), preventClose: !pick(2) }));
            },
            enqueue() { any(controllers).enqueue(new Uint8Array(1)); },
            closeController() { any(controllers).close(); },
            errorController() { any(controllers).error('broken'); },
            terminate() { any(controllers).terminate(); },
            settle() {
                const { resolve, reject } = pending.splice(pick(pending.length), 1)[0];
                pick(4) ? resolve() : reject('failed');
            },
        };
        const finish = () => {
            calm = true;
            pending.forEach(x => x.resolve());
            const settle = promise => { unsettled++; promise.then(() => { unsettled--; }, () => { unsettled--; }); };
            for (const s of streams) { settle(s instanceof ReadableStream ? s.cancel('end') : s.abort('end')); }
            for (const r of readers) { settle(r.cancel('end')); settle(r.closed); }
            for (const w of writers) { settle(w.abort('end')); settle(w.closed); }

            // A pipe between two idle streams goes on until one of them ends.
            for (const c of controllers) { try { c.error('end'); } catch { } }
            for (const promise of asked) { settle(promise); }
        };
        const names = Object.keys(operations);
        const step = () => {
            const name = pick(3) ? any(names) : 'settle';
            trace(name);
            try { operations[name](); } catch (error) { if (!(error instanceof TypeError || error instanceof RangeError)) { throw error; } }
        };
        """;

    private sealed class HostFailureException : Exception;

    private static Engine CountWaiting(string script, int expected)
    {
        var engine = new Engine(static options => options.UseWebApis(WebApiFeatures.Streams));
        engine.Execute("var s, w, kept, controller, settle, pending = new Promise(resolve => { settle = resolve; });");

        engine.Execute(script);

        engine.WaitingStreams.GetLive().Should().HaveCount(expected);
        return engine;
    }
}
#endif
