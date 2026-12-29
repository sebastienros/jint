#if NET8_0_OR_GREATER
#nullable enable

using System.IO;
using System.Net.Http;
using System.Threading;
using Jint.Native;
using Jint.Runtime;
using Jint.WebApi;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// An exception that script cannot catch ends a callback of a stream: a limit, or an exception of a host function. The host
/// gets the exception, and whoever waits for the stream in a later call gets an error that stands for it, as after a
/// <c>throw</c> of the callback.
/// </summary>
public class HostStreamInterruptionTests
{
    /// <param name="Name">Which callback stops, and what waits for it.</param>
    /// <param name="Script">Defines <c>work</c>, which answers the promises that have to settle.</param>
    /// <param name="Cloned">The error reaches the promise as a structured clone, which keeps only its message.</param>
    /// <param name="WaitsInScript">
    /// Between the stream and the promise is a reaction of script. The end of the evaluation cycle drops it, as it does for
    /// every promise, and only the stream itself is errored.
    /// </param>
    /// <param name="Message">The message of the error.</param>
    public sealed record Shape(
        string Name,
        string Script,
        bool Cloned = false,
        bool WaitsInScript = false,
        string Message = "The promise job was interrupted.")
    {
        public override string ToString() => Name;
    }

    private static readonly Shape[] _shapes =
    [
        new("pull", """
            function work() { const r = new ReadableStream({ pull(c) { stop(); c.enqueue(1); c.close(); } }).getReader(); return [r.read(), r.closed]; }
            """),
        new("pull that stops later", """
            function work() {
                let pulls = 0;
                const r = new ReadableStream({ pull(c) { if (++pulls > 1) stop(); c.enqueue(1); } }, { highWaterMark: 0 }).getReader();
                return [r.read().then(() => r.read()), closed(r)];
            }
            """, WaitsInScript: true),
        new("pull of a bytes source", """
            function work() {
                const r = new ReadableStream({ type: 'bytes', pull(c) { stop(); c.enqueue(new Uint8Array(1)); c.close(); } }).getReader();
                return [r.read(), r.closed];
            }
            """),
        new("pull of a bytes source for a buffer of the reader", """
            function work() {
                const r = new ReadableStream({ type: 'bytes', pull(c) { stop(); c.byobRequest.respond(1); } }).getReader({ mode: 'byob' });
                return [r.read(new Uint8Array(1))];
            }
            """),
        new("size of a source", """
            // A chunk that a read waits for has no size.
            function work() {
                const r = new ReadableStream({ pull(c) { c.enqueue(1); } }, { highWaterMark: 1, size() { stop(); return 1; } }).getReader();
                return [closed(r)];
            }
            """),
        new("cancel of a source that a pipe calls", """
            function work() {
                const destination = new WritableStream({ start(c) { state.passes ? null : c.error(1); } });
                return [new ReadableStream({ start(c) { state.passes && c.close(); }, cancel() { stop(); } }).pipeTo(destination)];
            }
            """),
        new("cancel of a source that both branches of a tee wait for", """
            function work() {
                const [first, second] = new ReadableStream({ cancel() { stop(); } }).tee();
                const cancelled = first.cancel();
                Promise.resolve().then(() => second.cancel());
                return [cancelled];
            }
            """),
        new("pull of a source that both branches of a tee wait for", """
            function work() {
                const branches = new ReadableStream({ pull(c) { stop(); c.enqueue(1); } }, { highWaterMark: 0 }).tee();
                return branches.map(x => x.getReader().read());
            }
            """),
        new("write", """
            function work() { const w = new WritableStream({ write() { stop(); } }).getWriter(); return [w.write(1), w.write(2), w.close(), w.closed]; }
            """),
        new("size of a sink", """
            function work() {
                const source = new ReadableStream({ start(c) { c.enqueue(1); c.close(); } });
                return [source.pipeTo(new WritableStream({ }, { highWaterMark: 1, size() { stop(); return 1; } }))];
            }
            """),
        new("close of a sink", """
            function work() { const w = new WritableStream({ close() { stop(); } }).getWriter(); return [w.close(), w.closed]; }
            """),
        new("abort of a sink", """
            function work() { return [new WritableStream({ abort() { stop(); } }).getWriter().abort(1)]; }
            """),
        new("write of the sink of a pipe", """
            function work() { return [new ReadableStream({ start(c) { c.enqueue(1); c.close(); } }).pipeTo(new WritableStream({ write() { stop(); } }))]; }
            """),
        new("abort of the sink of a pipe", """
            function work() {
                const source = new ReadableStream({ start(c) { state.passes ? c.close() : c.error(1); } });
                return [source.pipeTo(new WritableStream({ abort() { stop(); } }))];
            }
            """),
        new("transform", """
            function work() {
                const t = new TransformStream({ transform(x, c) { stop(); c.enqueue(x); } });
                const w = t.writable.getWriter();
                return [t.readable.getReader().read(), w.write(1), closed(w)];
            }
            """),
        new("size of the readable side of a transform", """
            function work() {
                const t = new TransformStream({ }, { }, { highWaterMark: 1, size() { stop(); return 1; } });
                const w = t.writable.getWriter(), r = t.readable.getReader();
                return [w.write(1), closed(w), closed(r)];
            }
            """),
        new("flush", """
            function work() {
                const t = new TransformStream({ flush() { stop(); } });
                return [t.writable.getWriter().close(), t.readable.getReader().read()];
            }
            """),
        new("cancel of a transformer when the sink is aborted", """
            function work() {
                const t = new TransformStream({ cancel() { stop(); } });
                const r = t.readable.getReader();
                return [t.writable.abort(1), closed(r)];
            }
            """),
        new("cancel of a transformer when the readable side is cancelled", """
            function work() {
                const t = new TransformStream({ cancel() { stop(); } });
                const w = t.writable.getWriter();
                return [Promise.resolve().then(() => t.readable.cancel(1)), closed(w)];
            }
            """, WaitsInScript: true),
        new("cancel of a transformer when both branches of a tee are cancelled", """
            function work() {
                const [first, second] = new TransformStream({ cancel() { stop(); } }).readable.tee();
                const cancelled = first.cancel();
                Promise.resolve().then(() => second.cancel());
                return [cancelled];
            }
            """),
        new("cancel of a transformer that a pipe calls", """
            function work() {
                const t = new TransformStream({ cancel() { stop(); } });
                state.passes && t.writable.close();
                return [t.readable.pipeTo(new WritableStream({ start(c) { state.passes ? null : c.error(1); } }))];
            }
            """),
        new("next of an iterable", """
            const values = { [Symbol.asyncIterator]() { return { next() { stop(); return { value: 1, done: false }; } }; } };
            function work() { return [ReadableStream.from(values).getReader().read()]; }
            """),
        new("done of an iterable", """
            const values = { [Symbol.asyncIterator]() { return { next() { return { value: 1, get done() { stop(); return false; } }; } }; } };
            function work() { return [ReadableStream.from(values).getReader().read()]; }
            """),
        new("pull for an async iteration", """
            async function sum(stream) { let sum = 0; for await (const x of stream) sum += x; return sum; }
            function work() { return [sum(new ReadableStream({ pull(c) { stop(); c.enqueue(1); c.close(); } }, { highWaterMark: 0 }))]; }
            """, WaitsInScript: true),
        new("cancel when an async iteration is left", """
            async function first(stream) { for await (const x of stream) return x; }
            function work() { return [first(new ReadableStream({ pull(c) { c.enqueue(1); }, cancel() { stop(); } }))]; }
            """, WaitsInScript: true, Message: "The async function was interrupted."),
        new("pull of a transferred source", """
            function work() {
                const source = new ReadableStream({ pull(c) { stop(); c.enqueue(1); } });
                return [structuredClone(source, { transfer: [source] }).getReader().read()];
            }
            """, Cloned: true),
        new("pull of a body", """
            function work() { return [new Response(new ReadableStream({ pull(c) { stop(); c.enqueue(new Uint8Array(1)); c.close(); } }, { highWaterMark: 0 })).text()]; }
            """),
        new("pull while a body reads the chunks that wait", """
            function work() {
                let pulls = 0;
                const source = new ReadableStream({
                    pull(c) {
                        if (++pulls === 1) { c.enqueue(new Uint8Array(1)); c.enqueue(new Uint8Array(1)); return; }
                        stop();
                        c.close();
                    },
                }, { highWaterMark: 1 });
                return [Promise.resolve().then(() => new Response(source).text())];
            }
            """, WaitsInScript: true),
        new("getter of a chunk of a transferred source", """
            function work() {
                const source = new ReadableStream({ start(c) { c.enqueue({ get a() { stop(); return 1; } }); } });
                return [structuredClone(source, { transfer: [source] }).getReader().read()];
            }
            """, Cloned: true),
        new("pull of a source that a pipe takes through a transform", """
            function work() {
                const source = new ReadableStream({ pull(c) { stop(); c.enqueue(1); c.close(); } }, { highWaterMark: 0 });
                return [source.pipeThrough(new TransformStream()).getReader().read()];
            }
            """),
        new("transform behind a pipe", """
            function work() {
                const source = new ReadableStream({ start(c) { c.enqueue(1); c.close(); } });
                const t = new TransformStream({ transform(x, c) { stop(); c.enqueue(x); } });
                return [source.pipeTo(t.writable), t.readable.getReader().read()];
            }
            """),
        new("getter of a chunk that a body clones", """
            function work() {
                const source = new ReadableStream({ start(c) { c.enqueue({ get a() { stop(); return 1; } }); } });
                const response = new Response(source), clone = response.clone();
                return [response.body.getReader().read(), clone.body.getReader().read()];
            }
            """),
    ];

    private static IEnumerable<Shape> OwnErrors => _shapes.Where(static x => !x.Cloned);

    private static IEnumerable<Shape> WaitsForTheStream => _shapes.Where(static x => !x.WaitsInScript);

    private static Engine CreateEngine(Shape shape, Interruption interruption = Interruption.HostException)
    {
        var engine = InterruptibleEngine.Create(interruption, ConfigureStreams);
        engine.Execute(Closed + shape.Script);
        return engine;
    }

    private static void ConfigureStreams(Options options) => options.UseWebApis().UseFetch(static fetch => fetch.HttpClient = new HttpClient());

    /// <summary>The <c>closed</c> promise of a reader or a writer. Without an interruption it can stay pending.</summary>
    private const string Closed = "function closed(x) { return state.passes ? 1 : x.closed; } ";

    /// <summary>
    /// How each promise of <c>state.promises</c> has settled, asked in a call of its own and not in a way that could wait.
    /// </summary>
    private static string[] Outcomes(Engine engine)
    {
        engine.Execute("""
            state.outcomes = state.promises.map(() => 'pending');
            state.errors = [];
            state.promises.forEach((x, i) => Promise.resolve(x).then(
                () => { state.outcomes[i] = 'fulfilled'; },
                e => { state.outcomes[i] = 'rejected'; state.errors.push(e); }));
            """);
        engine.Tasks.ProcessTasks();
        return engine.Evaluate("state.outcomes.join()").AsString().Split(',');
    }

    [Test]
    public void ALaterCallGetsTheError([Values] Interruption interruption, [ValueSource(nameof(_shapes))] Shape shape)
    {
        var engine = CreateEngine(shape, interruption);

        var failure = Caught.Exception(() => engine.Execute("state.promises = work();"));
        failure.ShouldBeTheInterruption(interruption);

        Outcomes(engine).Should().AllBe("rejected");
        for (var i = 0; i < engine.Evaluate("state.errors.length").AsNumber(); i++)
        {
            var error = Caught.Exception(() => engine.Execute($"throw state.errors[{i}];"));
            error.Should().BeOfType<JavaScriptException>().Which.Message.Should().Be(shape.Message);
            JintException.TryGetClrException(error, out var original).Should().Be(!shape.Cloned);
            original.Should().BeSameAs(shape.Cloned ? null : failure);
        }
    }

    [Test]
    public void ThePromisesAreFulfilledWithoutAnInterruption([ValueSource(nameof(_shapes))] Shape shape)
    {
        var engine = CreateEngine(shape);

        engine.Execute("state.passes = true; state.promises = work();");

        Outcomes(engine).Should().AllBe("fulfilled");
    }

    /// <summary>The host gets the exception, so it does not hear of the same failure as a rejection that nothing handled.</summary>
    [Test]
    public void TheHostHearsOfItOnce([ValueSource(nameof(OwnErrors))] Shape shape)
    {
        var engine = CreateEngine(shape);
        var reports = new List<string>();
        engine.Tasks.PromiseRejectionTracker += (_, args) => reports.Add($"{args.Operation} {args.Value}");

        Caught.Exception(() => engine.Execute("state.promises = work();")).ShouldBeTheInterruption(Interruption.HostException);
        engine.Execute("0");
        engine.Tasks.ProcessTasks();

        reports.Should().BeEmpty();
    }

    /// <summary>This limit ends the evaluation cycle too, which errors the streams that wait.</summary>
    [Test]
    public void AMemoryLimitSettlesThePromisesToo([ValueSource(nameof(WaitsForTheStream))] Shape shape)
    {
        var engine = new Engine(static options =>
        {
            ConfigureStreams(options);
            options.LimitMemory(16_000_000);
        });
        engine.Execute($$"""
            var state = { passes: false };
            function stop() { const kept = []; for (;;) { kept.push(new Array(1000).fill(kept.length)); } }
            {{Closed}}
            {{shape.Script}}
            """);

        Caught.Exception(() => engine.Execute("state.promises = work();")).Should().BeOfType<MemoryLimitExceededException>();

        Outcomes(engine).Should().AllBe("rejected");
    }

    /// <summary>The reason goes to the other end as a clone. The source hears that it is cancelled, whatever ends the clone.</summary>
    [Test]
    public void ATransferredSourceIsCancelledThoughItsReasonIsInterrupted([Values] Interruption interruption)
    {
        var engine = InterruptibleEngine.Create(interruption, ConfigureStreams);

        Caught.Exception(() => engine.Execute("""
            const source = new ReadableStream({ cancel(e) { state.cancelled = e.message; } });
            const reader = structuredClone(source, { transfer: [source] }).getReader();
            reader.cancel({ get a() { stop(); return 1; } });
            """)).ShouldBeTheInterruption(interruption);
        engine.Tasks.ProcessTasks();

        engine.Evaluate("state.cancelled").AsString().Should().Be("The promise job was interrupted.");
    }

    /// <summary>
    /// What a sink does when it is aborted, and whether its <c>abort()</c> hears of it all the same. The exception ends the
    /// first of the steps that end a pipe, and the others still have to be taken. The error of the first is the one that counts.
    /// </summary>
    private static readonly TestCaseData[] _sinksThatStop =
    [
        new TestCaseData("abort() { stop(); }", false).SetArgDisplayNames("abort"),
        new TestCaseData("start(c) { c.signal.addEventListener('abort', () => stop()); }, abort(e) { state.aborted = e; }", true)
            .SetArgDisplayNames("listener of the signal"),
    ];

    [TestCaseSource(nameof(_sinksThatStop))]
    public void AnAbortedPipeCancelsItsSourceThoughTheSinkIsInterrupted(string sink, bool hearsOfTheAbort)
    {
        foreach (var interruption in Enum.GetValues<Interruption>())
        {
            var engine = InterruptibleEngine.Create(interruption, ConfigureStreams);
            var reports = new List<string>();
            engine.Tasks.PromiseRejectionTracker += (_, args) => reports.Add($"{args.Operation} {args.Value}");
            engine.Execute($$"""
                const source = new ReadableStream({ cancel(e) { state.cancelled = e; throw new Error('of cancel'); } });
                const destination = new WritableStream({ {{sink}} });
                const controller = new AbortController();
                state.promises = [source.pipeTo(destination, { signal: controller.signal })];
                """);

            Caught.Exception(() => engine.Execute("controller.abort('enough');")).ShouldBeTheInterruption(interruption);
            engine.Tasks.ProcessTasks();

            reports.Should().BeEmpty();
            Outcomes(engine).Should().Equal("rejected");
            engine.Evaluate("state.errors[0].message").AsString().Should().Be("The promise job was interrupted.");
            engine.Evaluate("state.cancelled").Should().Be((JsValue) "enough");
            engine.Evaluate("state.aborted").Should().Be(hearsOfTheAbort ? "enough" : JsValue.Undefined);
            engine.Evaluate("source.locked || destination.locked").AsBoolean().Should().BeFalse();
        }
    }

    [Test]
    public void ASinkIsAbortedThoughAListenerOfItsSignalIsInterrupted([Values] Interruption interruption)
    {
        var engine = InterruptibleEngine.Create(interruption, ConfigureStreams);
        engine.Execute("""
            const writer = new WritableStream({
                start(c) { c.signal.addEventListener('abort', () => stop()); },
                abort(e) { state.aborted = e; },
            }).getWriter();
            state.promises = [writer.closed];
            """);

        Caught.Exception(() => engine.Execute("writer.abort('enough');")).ShouldBeTheInterruption(interruption);

        Outcomes(engine).Should().Equal("rejected");
        engine.Evaluate("state.errors[0]").AsString().Should().Be("enough");
        engine.Evaluate("state.aborted").AsString().Should().Be("enough");
    }

    /// <summary>
    /// The call has no promise that script could have handled, so the host does not hear of one that is rejected. The other
    /// case is a listener that throws, whose error is what <c>abort()</c> answers.
    /// </summary>
    [Test]
    public void AnAbortThatFailsAfterAListenerDidIsNotReported([Values("stop()", "throw 'of the listener'")] string end)
    {
        var engine = InterruptibleEngine.Create(Interruption.HostException, ConfigureStreams);
        var reports = new List<string>();
        engine.Tasks.PromiseRejectionTracker += (_, args) => reports.Add($"{args.Operation} {args.Value}");
        engine.Execute($$"""
            const writer = new WritableStream({
                start(c) { c.signal.addEventListener('abort', () => { {{end}}; }); },
                abort() { state.called = true; throw new Error('of the sink'); },
            }).getWriter();
            """);

        var failure = Caught.Exception(() => engine.Execute("writer.abort('enough').catch(e => { state.answer = e; });"));
        engine.Tasks.ProcessTasks();

        engine.Evaluate("state.called").AsBoolean().Should().BeTrue();
        reports.Should().BeEmpty();
        if (end == "stop()")
        {
            failure.ShouldBeTheInterruption(Interruption.HostException);
        }
        else
        {
            engine.Evaluate("state.answer").AsString().Should().Be("of the listener");
        }
    }

    /// <summary>Without a <see cref="DiagnosticsSink"/>, the promise of <c>abort()</c> is where its error goes.</summary>
    [Test]
    public void ASinkIsAbortedThoughAListenerOfItsSignalThrows()
    {
        var engine = new Engine(ConfigureStreams);
        engine.Execute("""
            const state = { };
            const sink = { start(c) { c.signal.addEventListener('abort', () => { throw 'of the listener'; }); }, abort(e) { state.aborted = e; } };
            const writer = new WritableStream(sink).getWriter();
            const controller = new AbortController();
            const source = new ReadableStream({ cancel(e) { state.cancelled = e; } });
            state.promises = [writer.closed, source.pipeTo(new WritableStream(sink), { signal: controller.signal })];
            """);

        engine.Execute("state.promises.push(writer.abort('enough'));");
        engine.Evaluate("state.aborted").AsString().Should().Be("enough");
        engine.Execute("state.aborted = undefined; controller.abort('too much');");

        Outcomes(engine).Should().AllBe("rejected");
        engine.Evaluate("state.errors.join()").AsString().Should().Be("enough,of the listener,of the listener");
        engine.Evaluate("state.aborted + ',' + state.cancelled").AsString().Should().Be("too much,too much");
    }

    /// <summary>The copy fails with its own error, and the script can have the source back.</summary>
    [Test]
    public void ACancelledCopyEndsThoughTheSourceIsInterrupted([Values] Interruption interruption)
    {
        var engine = InterruptibleEngine.Create(interruption, ConfigureStreams);
        using var cancellation = new CancellationTokenSource();
        var copy = StartCopyOfASourceThatStops(engine, cancellation.Token);

        cancellation.Cancel();
        Caught.Exception(engine.Tasks.ProcessTasks).ShouldBeTheInterruption(interruption);
        engine.Tasks.ProcessTasks();

        copy.IsFaulted.Should().BeTrue();
        copy.Error!.Get("name").AsString().Should().Be("AbortError");
        engine.Evaluate("source.locked").AsBoolean().Should().BeFalse();
        Outcomes(engine).Should().Equal("rejected");
        engine.Evaluate("state.errors[0]").Should().BeSameAs(copy.Error);
    }

    /// <summary>This limit ends the evaluation cycle too, and the copy with it.</summary>
    [Test]
    public void AMemoryLimitEndsACancelledCopyToo()
    {
        var engine = new Engine(static options =>
        {
            ConfigureStreams(options);
            options.LimitMemory(16_000_000);
        });
        engine.Execute("""
            var state = { };
            function stop() { const kept = []; for (;;) { kept.push(new Array(1000).fill(kept.length)); } }
            """);
        using var cancellation = new CancellationTokenSource();
        var copy = StartCopyOfASourceThatStops(engine, cancellation.Token);

        cancellation.Cancel();
        Caught.Exception(engine.Tasks.ProcessTasks).Should().BeOfType<MemoryLimitExceededException>();

        copy.IsFaulted.Should().BeTrue();
        engine.Evaluate("source.locked").AsBoolean().Should().BeFalse();
        Outcomes(engine).Should().Equal("rejected");
    }

    private static HostStreamCopyOperation StartCopyOfASourceThatStops(Engine engine, CancellationToken cancellationToken)
    {
        engine.Execute("const source = new ReadableStream({ cancel() { stop(); } });");
        var copy = engine.WebApi.StartReadableStreamCopy(
            engine.Evaluate("source"),
            new MemoryStream(),
            cancellationToken: cancellationToken);
        engine.SetValue("copied", copy.Promise);
        engine.Execute("state.promises = [copied];");
        return copy;
    }

    /// <summary>
    /// A stream can be the source of another one, as deep as script likes, and an exception passes all of them. It must not be
    /// thrown again from inside a handler at each, or the frames below fill the stack.
    /// </summary>
    [Test]
    public void AnInterruptionPassesDeeplyNestedStreams(
        [Values] Interruption interruption,
        [Values("stream.tee()[0]", "wrap(stream.getReader())")] string level)
    {
        DedicatedThread.Run(() =>
        {
            var engine = InterruptibleEngine.Create(interruption, ConfigureStreams);
            engine.Execute($$"""
                function wrap(reader) { return new ReadableStream({ pull(c) { reader.read(); } }, { highWaterMark: 0 }); }
                state.passes = true;
                let stream = new ReadableStream({ pull(c) { stop(); c.enqueue(1); } }, { highWaterMark: 0 });
                for (let i = 0; i < 100; i++) { stream = {{level}}; }
                const reader = stream.getReader();
                """);
            engine.Execute("state.passes = false;");

            Caught.Exception(() => engine.Execute("reader.read(); reader.read();")).ShouldBeTheInterruption(interruption);

            engine.Evaluate("6 * 7").AsNumber().Should().Be(42);
        }, maxStackSize: 1024 * 1024);
    }
}
#endif
