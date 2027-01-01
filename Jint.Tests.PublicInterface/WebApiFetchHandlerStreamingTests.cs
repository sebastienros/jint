#if NET8_0_OR_GREATER
#nullable enable

using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jint;
using Jint.Constraints;
using Jint.Runtime;
using Jint.WebApi;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// A fetch handler that answers with a body that only exists as a <c>ReadableStream</c>: what the host reads, when the
/// engine runs for it, and what ends it.
/// </summary>
/// <remarks>
/// <para>
/// <c>polled</c> is <c>InvokeFetchHandler</c>, where a read makes progress only while the host pumps. The other shape is
/// <c>InvokeFetchHandlerAsync</c>, where each read runs the engine.
/// </para>
/// <para>
/// No test sleeps to let something happen: a source gives what the test has put into it, so the order of events is the
/// test's own.
/// </para>
/// </remarks>
public class WebApiFetchHandlerStreamingTests
{
    private const string Preamble = """
        const enc = new TextEncoder();
        let source;
        let cancelledWith = null;
        let aborted = false;
        const streamed = (more, strategy) => new ReadableStream({
            start(controller) { source = controller; },
            cancel(reason) { cancelledWith = reason?.name ?? String(reason); onCancel(); },
            ...more,
        }, strategy);
        """;

    private const string AnswerWithAStream = "function handler() { return new Response(streamed()); }";

    private static Engine Handler(string script, Action<Options>? configure = null)
    {
        var engine = new Engine(options =>
        {
            options.UseWebApis(WebApiFeatures.Default);
            configure?.Invoke(options);
        });
        engine.SetValue("onCancel", new Action(() => { }));
        engine.Execute(Preamble);
        engine.Execute(script);
        engine.WebApi.SetFetchHandler(engine.GetValue("handler"));
        return engine;
    }

    private static HttpRequestMessage Get() => new(HttpMethod.Get, "https://worker.example/in");

    private static void PumpUntil(Engine engine, Func<bool> done)
    {
        var stopwatch = Stopwatch.StartNew();
        while (!done())
        {
            engine.Tasks.ProcessTasks();
            if (stopwatch.Elapsed > TestBudgets.WedgeCeiling)
            {
                Assert.Fail("The engine was pumped and nothing came of it.");
            }

            Thread.Yield();
        }
    }

    private static async Task<HttpResponseMessage> Invoke(Engine engine, bool polled, CancellationToken aborted = default)
    {
        if (!polled)
        {
            return await engine.WebApi.InvokeFetchHandlerAsync(Get(), aborted);
        }

        var operation = engine.WebApi.InvokeFetchHandler(Get(), aborted);
        PumpUntil(engine, () => operation.IsCompleted);
        return operation.GetResult();
    }

    /// <summary>Waits for something that reads a body, pumping for it in the polled shape.</summary>
    private static async Task<T> Finish<T>(Engine engine, bool polled, Task<T> work)
    {
        if (polled)
        {
            PumpUntil(engine, () => work.IsCompleted);
        }

        return await work;
    }

    private static async Task<string?> ReadText(Stream stream, CancellationToken cancellationToken = default, int size = 256)
    {
        var buffer = new byte[size];
        var count = await stream.ReadAsync(buffer, cancellationToken);
        return count == 0 ? null : Encoding.UTF8.GetString(buffer, 0, count);
    }

    private static Task<string?> Read(Engine engine, bool polled, Stream stream, int size = 256)
        => Finish(engine, polled, ReadText(stream, size: size));

    [Test]
    public async Task AStreamedAnswerGivesEachChunkBeforeTheNextExists([Values] bool polled)
    {
        var engine = Handler("""
            function handler() {
                return new Response(streamed(), {
                    status: 201,
                    headers: { 'content-type': 'text/event-stream', 'content-length': '999', 'x-one': '1' },
                });
            }
            """);

        using var response = await Invoke(engine, polled);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/event-stream");
        response.Content.Headers.ContentLength.Should().BeNull("the script's content-length describes nothing that is known");
        response.Headers.GetValues("x-one").Should().Equal("1");

        var stream = await response.Content.ReadAsStreamAsync();
        engine.Execute("source.enqueue(enc.encode('first'))");
        (await Read(engine, polled, stream)).Should().Be("first");

        // Nothing has made the second chunk yet, so nothing was collected before the first one was handed over.
        engine.Execute("source.enqueue(enc.encode('second')); source.close()");
        (await Read(engine, polled, stream)).Should().Be("second");
        (await Read(engine, polled, stream)).Should().BeNull();
        (await Read(engine, polled, stream)).Should().BeNull("the end stays the end");
    }

    [Test]
    public async Task WhatDoesNotFitIsKeptAndAnEmptyChunkIsNotTheEnd([Values] bool polled)
    {
        var engine = Handler(AnswerWithAStream);
        using var response = await Invoke(engine, polled);
        var stream = await response.Content.ReadAsStreamAsync();

        engine.Execute("source.enqueue(enc.encode('abcdef')); source.enqueue(new Uint8Array(0)); source.enqueue(enc.encode('g')); source.close()");

        (await Read(engine, polled, stream, size: 4)).Should().Be("abcd");
        (await Read(engine, polled, stream, size: 4)).Should().Be("ef");
        (await Read(engine, polled, stream, size: 4)).Should().Be("g");
        (await Read(engine, polled, stream, size: 4)).Should().BeNull();
    }

    [Test]
    public async Task TheWholeBodyCanBeReadAtOnce([Values] bool polled)
    {
        var engine = Handler("""
            function handler() {
                let n = 0;
                return new Response(new ReadableStream({
                    pull(c) { c.enqueue(enc.encode(String(++n))); if (n === 5) c.close(); },
                }));
            }
            """);

        using var response = await Invoke(engine, polled);

        (await Finish(engine, polled, response.Content.ReadAsStringAsync())).Should().Be("12345");
        (await response.Content.ReadAsStringAsync()).Should().Be("12345", "HttpContent keeps what it read");
    }

    [Test]
    public async Task ABufferedBodyIsAnsweredAsBefore([Values] bool polled)
    {
        var engine = Handler("function handler() { return new Response('whole'); }");

        using var response = await Invoke(engine, polled);

        response.Content.Should().BeOfType<ByteArrayContent>();
        response.Content.Headers.ContentLength.Should().Be(5);
        (await response.Content.ReadAsStringAsync()).Should().Be("whole");
    }

    [Test]
    public async Task TheBodyCanBeTakenOnce([Values] bool polled)
    {
        var engine = Handler("function handler() { return new Response(streamed({ start(c) { c.enqueue(enc.encode('a')); c.close(); } })); }");

        using var streamFirst = await Invoke(engine, polled);
        await streamFirst.Content.ReadAsStreamAsync();
        var copy = () => streamFirst.Content.CopyToAsync(new MemoryStream());
        await copy.Should().ThrowAsync<InvalidOperationException>();

        using var copyFirst = await Invoke(engine, polled);
        var destination = new MemoryStream();
        var copying = copyFirst.Content.CopyToAsync(destination);
        if (polled)
        {
            PumpUntil(engine, () => copying.IsCompleted);
        }

        await copying;
        destination.ToArray().Should().Equal("a"u8.ToArray());
        var take = async () => await copyFirst.Content.ReadAsStreamAsync();
        await take.Should().ThrowAsync<InvalidOperationException>();
    }

    [Test]
    public async Task SynchronousReadsAreRefused([Values] bool polled)
    {
        var engine = Handler(AnswerWithAStream);

        using var first = await Invoke(engine, polled);
        var readAsStream = () => first.Content.ReadAsStream();
        readAsStream.Should().Throw<NotSupportedException>();

        using var second = await Invoke(engine, polled);
        var stream = await second.Content.ReadAsStreamAsync();
        var read = () => stream.Read(new byte[1], 0, 1);
        read.Should().Throw<NotSupportedException>();
    }

    [Test]
    public async Task ASecondReadWhileOneWaitsIsRefused([Values] bool polled)
    {
        var engine = Handler(AnswerWithAStream);
        using var response = await Invoke(engine, polled);
        var stream = await response.Content.ReadAsStreamAsync();

        var first = ReadText(stream);
        var second = () => ReadText(stream);
        await second.Should().ThrowAsync<InvalidOperationException>();

        response.Dispose();
        var waiting = () => Finish(engine, polled, first);
        await waiting.Should().ThrowAsync<ObjectDisposedException>();
    }

    [Test]
    public async Task ACancelledReadLosesNothing([Values] bool polled)
    {
        var engine = Handler(AnswerWithAStream);
        using var response = await Invoke(engine, polled);
        var stream = await response.Content.ReadAsStreamAsync();

        using var cancellation = new CancellationTokenSource();
        var cancelled = ReadText(stream, cancellation.Token);
        if (polled)
        {
            engine.Tasks.ProcessTasks();
        }

        cancellation.Cancel();
        var waiting = () => cancelled;
        (await waiting.Should().ThrowAsync<OperationCanceledException>()).Which.CancellationToken.Should().Be(cancellation.Token);

        engine.Execute("source.enqueue(enc.encode('kept')); source.enqueue(enc.encode('next')); source.close()");

        (await Read(engine, polled, stream)).Should().Be("kept");
        (await Read(engine, polled, stream)).Should().Be("next");
        (await Read(engine, polled, stream)).Should().BeNull();
    }

    [Test]
    public async Task DisposingDuringAReadFailsItAndCancelsTheSource([Values] bool polled)
    {
        var engine = Handler(AnswerWithAStream);
        var response = await Invoke(engine, polled);
        var stream = await response.Content.ReadAsStreamAsync();

        var read = ReadText(stream);
        if (polled)
        {
            engine.Tasks.ProcessTasks();
        }

        response.Dispose();

        // Cancelling closes the stream, which must not reach the read as the end of the body.
        var waiting = () => Finish(engine, polled, read);
        await waiting.Should().ThrowAsync<ObjectDisposedException>();

        engine.Tasks.ProcessTasks();
        engine.Evaluate("cancelledWith").AsString().Should().Be("AbortError");

        var later = () => ReadText(stream);
        await later.Should().ThrowAsync<ObjectDisposedException>();
    }

    [Test]
    public async Task ACopyThatIsCutDoesNotReportACompleteBody([Values] bool polled)
    {
        var engine = Handler(AnswerWithAStream);
        var response = await Invoke(engine, polled);

        var copy = response.Content.CopyToAsync(new MemoryStream());
        if (polled)
        {
            engine.Tasks.ProcessTasks();
        }

        response.Dispose();
        if (polled)
        {
            PumpUntil(engine, () => copy.IsCompleted);
        }

        var finishing = () => copy;
        await finishing.Should().ThrowAsync<Exception>();
        copy.IsCompletedSuccessfully.Should().BeFalse();
    }

    [Test]
    public async Task DisposingAnIdleBodyCancelsTheSourceWhenTheEngineNextRuns([Values] bool polled)
    {
        var engine = Handler(AnswerWithAStream);
        var cancels = 0;
        engine.SetValue("onCancel", new Action(() => cancels++));

        var response = await Invoke(engine, polled);
        response.Dispose();
        response.Dispose();

        // An awaited host may never pump again, so the cancel runs in Dispose. A polled host owns the turns.
        cancels.Should().Be(polled ? 0 : 1);
        engine.Tasks.ProcessTasks();
        cancels.Should().Be(1);
        engine.Evaluate("cancelledWith").AsString().Should().Be("AbortError");
    }

    [Test]
    public async Task DisposingThrowsNothingWhenCancelDoes([Values] bool polled, [Values("throw new Error('no')", "while (true) {}")] string cancel)
    {
        var engine = Handler(
            $"function handler() {{ return new Response(streamed({{ cancel() {{ {cancel}; }} }})); }}",
            options => options.LimitStatements(1000));
        var response = await Invoke(engine, polled);

        var dispose = () => response.Dispose();

        dispose.Should().NotThrow();
    }

    [Test]
    public async Task AnErroredStreamFailsEveryRead([Values] bool polled)
    {
        var engine = Handler(AnswerWithAStream);
        using var response = await Invoke(engine, polled);
        var stream = await response.Content.ReadAsStreamAsync();

        engine.Execute("source.enqueue(enc.encode('a'))");
        (await Read(engine, polled, stream)).Should().Be("a");
        engine.Execute("source.error(new TypeError('broke'))");

        for (var i = 0; i < 2; i++)
        {
            var read = () => Read(engine, polled, stream);
            (await read.Should().ThrowAsync<PromiseRejectedException>())
                .Which.RejectedValue.AsObject().Get("message").AsString().Should().Be("broke");
        }
    }

    [Test]
    public async Task AChunkThatIsNoUint8ArrayFailsTheBodyAndCancelsTheSource([Values] bool polled, [Values("'text'", "new ArrayBuffer(2)")] string chunk)
    {
        var engine = Handler(AnswerWithAStream);
        using var response = await Invoke(engine, polled);
        var stream = await response.Content.ReadAsStreamAsync();

        engine.Execute($"source.enqueue({chunk})");

        for (var i = 0; i < 2; i++)
        {
            var read = () => Read(engine, polled, stream);
            (await read.Should().ThrowAsync<PromiseRejectedException>())
                .Which.RejectedValue.AsObject().Get("name").AsString().Should().Be("TypeError");
        }

        engine.Evaluate("cancelledWith").AsString().Should().Be("TypeError");
    }

    [Test]
    public async Task ABodyThatTheScriptReadOrLockedFailsTheInvocation(
        [Values] bool polled,
        [Values("response.body.getReader();", "await response.text();", "await response.body.getReader().read(); response.body.locked;")] string use)
    {
        var engine = Handler($$"""
            async function handler() {
                const response = new Response(streamed({ start(c) { c.enqueue(enc.encode('a')); c.close(); } }));
                {{use}}
                return response;
            }
            """);

        var invoke = () => Invoke(engine, polled);

        await invoke.Should().ThrowAsync<InvalidOperationException>().WithMessage("*response.clone()*");
    }

    [Test]
    public async Task ACloneTakenFirstIsAnswered([Values] bool polled)
    {
        var engine = Handler("""
            async function handler() {
                const response = new Response(streamed({ start(c) { c.enqueue(enc.encode('both')); c.close(); } }));
                const copy = response.clone();
                await response.text();
                return copy;
            }
            """);

        using var response = await Invoke(engine, polled);

        (await Finish(engine, polled, response.Content.ReadAsStringAsync())).Should().Be("both");
    }

    [Test]
    public async Task ALimitThatPullHitsIsWhatTheAwaitedReadThrows()
    {
        var engine = Handler(
            "function handler() { return new Response(streamed({ pull() { while (true) {} } }, { highWaterMark: 0 })); }",
            options => options.LimitStatements(1000));
        using var response = await Invoke(engine, polled: false);
        var stream = await response.Content.ReadAsStreamAsync();

        var read = () => ReadText(stream);
        await read.Should().ThrowExactlyAsync<StatementsCountOverflowException>();

        var later = () => ReadText(stream);
        await later.Should().ThrowAsync<PromiseRejectedException>();
    }

    [Test]
    public async Task ALimitThatPullHitsLeavesThePolledHostWithAFailedRead()
    {
        var engine = Handler(
            "function handler() { return new Response(streamed({ pull() { while (true) {} } }, { highWaterMark: 0 })); }",
            options => options.LimitStatements(1000));
        using var response = await Invoke(engine, polled: true);
        var stream = await response.Content.ReadAsStreamAsync();

        var read = ReadText(stream);
        var pump = () => PumpUntil(engine, () => read.IsCompleted);
        pump.Should().ThrowExactly<StatementsCountOverflowException>();

        // The host may well stop pumping here, so the read must not depend on another turn.
        var waiting = () => read.WaitAsync(TestBudgets.WedgeCeiling);
        await waiting.Should().ThrowExactlyAsync<PromiseRejectedException>();
    }

    [Test]
    public async Task EachReadHasLimitsOfItsOwn()
    {
        var engine = Handler(
            """
            function handler() {
                let n = 0;
                return new Response(new ReadableStream({
                    pull(c) { for (let i = 0; i < 100; i++) {} c.enqueue(enc.encode('x')); if (++n === 20) c.close(); },
                }, { highWaterMark: 0 }));
            }
            """,
            options => options.LimitStatements(500));
        using var response = await Invoke(engine, polled: false);

        (await response.Content.ReadAsStringAsync()).Should().Be(new string('x', 20));
    }

    [Test]
    public async Task PromiseTimeoutBoundsTheWaitOfARead()
    {
        var engine = Handler(AnswerWithAStream, options => options.Constraints.PromiseTimeout = TimeSpan.FromMilliseconds(100));
        using var response = await Invoke(engine, polled: false);
        var stream = await response.Content.ReadAsStreamAsync();

        var read = () => ReadText(stream);
        await read.Should().ThrowAsync<PromiseRejectedException>().WithMessage("*Timeout*");

        engine.Execute("source.enqueue(enc.encode('late')); source.close()");
        (await ReadText(stream)).Should().Be("late", "the request that timed out is still the one the stream answers");
    }

    // The token of the invocation covers the body too: the client it was for has gone, whatever token a read has.
    [Test]
    public async Task TheTokenOfTheInvocationEndsAWaitingRead()
    {
        var engine = Handler(AnswerWithAStream, options => options.Constraints.PromiseTimeout = TimeSpan.FromHours(1));
        using var client = new CancellationTokenSource();
        using var response = await Invoke(engine, polled: false, client.Token);
        var stream = await response.Content.ReadAsStreamAsync();

        var read = ReadText(stream);
        client.Cancel();

        var waiting = () => read.WaitAsync(TestBudgets.WedgeCeiling);
        (await waiting.Should().ThrowAsync<OperationCanceledException>()).Which.CancellationToken.Should().Be(client.Token);
    }

    [Test]
    public async Task AReadAfterTheTokenOfTheInvocationHasFiredIsCanceled()
    {
        var engine = Handler(AnswerWithAStream);
        using var client = new CancellationTokenSource();
        using var response = await Invoke(engine, polled: false, client.Token);
        var stream = await response.Content.ReadAsStreamAsync();
        engine.Execute("source.enqueue(enc.encode('ready'))");
        (await ReadText(stream, size: 2)).Should().Be("re");
        client.Cancel();

        // Also for what an earlier read left over.
        var read = () => ReadText(stream);
        (await read.Should().ThrowAsync<OperationCanceledException>()).Which.CancellationToken.Should().Be(client.Token);
    }

    [Test]
    public async Task AReadWithATokenOfItsOwnEndsWithEitherAndSaysWhich()
    {
        var engine = Handler(AnswerWithAStream, options => options.Constraints.PromiseTimeout = TimeSpan.FromHours(1));
        using var client = new CancellationTokenSource();
        using var first = new CancellationTokenSource();
        using var second = new CancellationTokenSource();
        using var response = await Invoke(engine, polled: false, client.Token);
        var stream = await response.Content.ReadAsStreamAsync();

        var read = ReadText(stream, first.Token);
        first.Cancel();
        var waiting = () => read.WaitAsync(TestBudgets.WedgeCeiling);
        (await waiting.Should().ThrowAsync<OperationCanceledException>()).Which.CancellationToken.Should().Be(first.Token);

        read = ReadText(stream, second.Token);
        client.Cancel();
        (await waiting.Should().ThrowAsync<OperationCanceledException>()).Which.CancellationToken.Should().Be(client.Token);
    }

    /// <summary>A destination that behaves as the response of a client that has left: it takes writes and drops them.</summary>
    private sealed class ClientThatLeaves(CancellationTokenSource client) : MemoryStream
    {
        private int _writes;

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (++_writes == 10)
            {
                client.Cancel();
            }

            return default;
        }
    }

    [Test]
    public async Task ACopyThatWasNotGivenTheTokenEndsWhenTheInvocationsFires()
    {
        var engine = Handler("""
            function handler() {
                let n = 0;
                return new Response(new ReadableStream({ pull(c) { c.enqueue(enc.encode('x')); if (++n === 2000) c.close(); } }));
            }
            """);
        using var client = new CancellationTokenSource();
        using var response = await Invoke(engine, polled: false, client.Token);

        var copy = () => response.Content.CopyToAsync(new ClientThatLeaves(client));
        (await copy.Should().ThrowAsync<OperationCanceledException>()).Which.CancellationToken.Should().Be(client.Token);
    }

    private static async Task<long> ReadToEnd(HttpResponseMessage response)
    {
        var stream = await response.Content.ReadAsStreamAsync();
        var buffer = new byte[64 * 1024];
        long total = 0;
        int count;
        while ((count = await stream.ReadAsync(buffer)) > 0)
        {
            total += count;
        }

        return total;
    }

    /// <summary>A response body of many chunks, none of which is there when it is asked for.</summary>
    private sealed class ChunkedBody(int chunks, int size) : Stream
    {
        private int _left = chunks;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            if (_left == 0)
            {
                return 0;
            }

            _left--;
            var count = System.Math.Min(size, buffer.Length);
            buffer.Span.Slice(0, count).Clear();
            return count;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private const int BodyLength = 16 * 1024 * 1024;

    /// <summary>An engine that may allocate a quarter of <see cref="BodyLength"/> at a time.</summary>
    private static Engine Limited(HttpClient client, string handler) => Handler(handler, options =>
    {
        options.LimitMemory(BodyLength / 4);
        options.UseFetch(fetch => fetch.HttpClient = client);
    });

    private static HttpClient Large() => new(new Upstream(_ => new HttpResponseMessage(HttpStatusCode.OK)
    {
        Content = new StreamContent(new ChunkedBody(BodyLength / (16 * 1024), 16 * 1024)),
    }));

    [TestCase(false, "return new Response(new ReadableStream({ pull(c) { c.enqueue(new Uint8Array(65536)); if (++n === 256) c.close(); } }));")]
    [TestCase(true, "return new Response(new ReadableStream({ pull(c) { c.enqueue(new Uint8Array(65536)); if (++n === 256) c.close(); } }));")]
    [TestCase(false, "return new Response(new ReadableStream({ async pull(c) { await new Promise(r => setTimeout(r, 0)); c.enqueue(new Uint8Array(65536)); if (++n === 256) c.close(); } }));")]
    [TestCase(true, "return new Response(new ReadableStream({ async pull(c) { await new Promise(r => setTimeout(r, 0)); c.enqueue(new Uint8Array(65536)); if (++n === 256) c.close(); } }));")]
    [TestCase(false, "return fetch('https://example.com');")]
    [TestCase(true, "return fetch('https://example.com');")]
    [TestCase(false, "return fetch('https://example.com').then(r => new Response(r.body.pipeThrough(new TransformStream())));")]
    [TestCase(true, "return fetch('https://example.com').then(r => new Response(r.body.pipeThrough(new TransformStream())));")]
    public Task ABodyMayBeLargerThanTheMemoryLimit(bool polled, string handler) => DedicatedThread.RunAsync(() =>
    {
        using var client = Large();
        using var engine = Limited(client, "let n = 0; function handler() { " + handler + " }");

        using var response = Invoke(engine, polled).GetAwaiter().GetResult();

        Finish(engine, polled, ReadToEnd(response)).GetAwaiter().GetResult().Should().Be(BodyLength);
    });

    // What the handler allocated is not carried into a read: each has a budget of its own.
    [Test]
    public async Task AReadDoesNotInheritWhatTheHandlerAllocated([Values] bool polled)
    {
        var engine = Handler(
            """
            let kept;
            function handler() {
                kept = new Uint8Array(3_000_000);
                return new Response(new ReadableStream({
                    pull(c) { kept = new Uint8Array(3_000_000); c.enqueue(enc.encode('x')); c.close(); },
                }, { highWaterMark: 0 }));
            }
            """,
            options => options.LimitMemory(4_000_000));
        using var response = await Invoke(engine, polled);

        (await Finish(engine, polled, response.Content.ReadAsStringAsync())).Should().Be("x");
    }

    // A host that wants one budget for the whole body arms it, and no chunk starts it over.
    [Test]
    public async Task AWindowTheHostArmedBoundsTheWholeBody([Values] bool polled)
    {
        var engine = Handler(
            "function handler() { let n = 0; return new Response(new ReadableStream({ pull(c) { c.enqueue(new Uint8Array(65536)); if (++n === 256) c.close(); } })); }",
            options => options.LimitMemory(4_000_000));
        var window = engine.Constraints.Find<MemoryLimitConstraint>()!;

        window.Begin();
        try
        {
            var send = async () =>
            {
                using var response = await Invoke(engine, polled);
                await Finish(engine, polled, ReadToEnd(response));
            };

            await send.Should().ThrowAsync<MemoryLimitExceededException>();
        }
        finally
        {
            window.End();
        }
    }

    // The limit is checked before a chunk starts the budget over, so what the chunk cost is not forgotten. Nothing is
    // queued ahead, so pull() runs with the read waiting and its chunk is the host's at once.
    [TestCase(false, "c.enqueue(new Uint8Array(50_000_000));")]
    [TestCase(true, "c.enqueue(new Uint8Array(50_000_000));")]
    [TestCase(false, "c.enqueue((kept = [new Uint8Array(30e6), new Uint8Array(30e6)], new Uint8Array(1)));")]
    [TestCase(true, "c.enqueue((kept = [new Uint8Array(30e6), new Uint8Array(30e6)], new Uint8Array(1)));")]
    public async Task AChunkDoesNotHideWhatWentOverTheLimit(bool polled, string enqueue)
    {
        var engine = Handler(
            "let kept; function handler() { return new Response(new ReadableStream({ pull(c) { " + enqueue + " c.close(); } }, { highWaterMark: 0 })); }",
            options => options.LimitMemory(4_000_000));

        var send = async () =>
        {
            using var response = await Invoke(engine, polled);
            await Finish(engine, polled, ReadToEnd(response));
        };

        await send.Should().ThrowAsync<MemoryLimitExceededException>();
    }

    // A chunk that waited in the queue is taken on the budget of the read, while what made it goes on under its own. That
    // one starts over too, or the producer fails although the host has taken all of it. Here it is a loop that waits for
    // nobody, and a pull() that is asked for more before it has ended.
    [Test]
    public async Task AProducerWhoseChunksWaitedStartsOverToo(
        [Values] bool polled,
        [Values("", "type: 'bytes',")] string type,
        [Values(
            "start(c) { (async () => { while (true) { c.enqueue(new Uint8Array(65536)); await step(); } })(); }",
            "async pull(c) { c.enqueue(new Uint8Array(65536)); await step(); }")] string source)
    {
        var strategy = type.Length == 0 ? "{ highWaterMark: 1 }" : "{ highWaterMark: 65536 }";
        using var engine = Handler(
            $$"""
            let next;
            const step = () => new Promise(resolve => { next = resolve; });
            function handler() { return new Response(new ReadableStream({ {{type}} {{source}} }, {{strategy}})); }
            """,
            options => options.LimitMemory(4_000_000));
        using var response = await Invoke(engine, polled);
        var stream = await response.Content.ReadAsStreamAsync();
        var buffer = new byte[65536];

        for (var i = 0; i < 128; i++)
        {
            (await Finish(engine, polled, stream.ReadAsync(buffer).AsTask())).Should().Be(buffer.Length);
            engine.Execute("next()");
        }
    }

    // Something stands between the producer and the host, so the chunk that the host takes is not the producer's. What the
    // handler started goes on under the budget that the stream of the answer was made on, and so does what a read of the
    // host starts: a generator that makes its source when it is first asked, and another one later.
    [Test]
    public async Task AProducerBehindAnotherStreamStartsOverToo(
        [Values] bool polled,
        [Values("", "type: 'bytes',")] string type,
        [Values(
            "const r = new Response(make()); const copy = r.clone(); r.body.cancel(); return copy;",
            "const r = new Response(make()); r.clone().body.cancel(); return r;",
            "const [a, b] = make().tee(); b.cancel(); return new Response(a);",
            "const reader = make().getReader(); return new Response(new ReadableStream({ async pull(c) { c.enqueue((await reader.read()).value); } }));",
            "let reader; return new Response(new ReadableStream({ type: 'bytes', async pull(c) { reader ??= make().getReader(); c.enqueue((await reader.read()).value); } }));",
            "return new Response(ReadableStream.from((async function* () { for await (const chunk of make()) yield chunk; })()));",
            "return new Response(ReadableStream.from((async function* () { let n = 0; for await (const chunk of make()) { yield chunk; if (++n === 8) break; } yield* make(); })()));")] string answer)
    {
        using var engine = Handler(
            $$"""
            let next = () => {};
            const step = () => new Promise(resolve => { next = resolve; });
            const make = () => new ReadableStream({
                {{type}}
                start(c) { (async () => { while (true) { c.enqueue(new Uint8Array(65536)); await step(); } })(); },
            });
            function handler() { {{answer}} }
            """,
            options => options.LimitMemory(4_000_000));
        using var response = await Invoke(engine, polled);
        var stream = await response.Content.ReadAsStreamAsync();
        var buffer = new byte[65536];

        for (var i = 0; i < 128; i++)
        {
            // One ahead of the read, so that each chunk waits in the queue of the source.
            engine.Execute("next()");
            (await Finish(engine, polled, stream.ReadAsync(buffer).AsTask())).Should().Be(buffer.Length);
        }
    }

    // The producer can be in the middle of a turn, which nothing has checked yet.
    [Test]
    public async Task AChunkThatWaitedDoesNotHideThatItsProducerWentOverTheLimit()
    {
        using var engine = Handler("let kept; " + AnswerWithAStream, options => options.LimitMemory(4_000_000));
        using var response = await Invoke(engine, polled: true);
        var stream = await response.Content.ReadAsStreamAsync();
        string? taken = null;
        engine.SetValue("take", new Action(() => taken = Read(engine, polled: true, stream).GetAwaiter().GetResult()));

        var produce = () => engine.Execute(
            "source.enqueue(enc.encode('x')), kept = [new Uint8Array(30e6), new Uint8Array(30e6)], take();");

        produce.Should().Throw<MemoryLimitExceededException>();
        taken.Should().Be("x");
    }

    // Work the handler started keeps the operation of its call, which no chunk may start over while a window is armed.
    [TestCase(false, "return new Response(chunks().pipeThrough(new TransformStream()));")]
    [TestCase(true, "return new Response(chunks().pipeThrough(new TransformStream()));")]
    [TestCase(false, "const { readable, writable } = new TransformStream(); const writer = writable.getWriter(); (async () => { for (let i = 0; i < 1024; i++) await writer.write(new Uint8Array(65536)); await writer.close(); })(); return new Response(readable);")]
    [TestCase(true, "const { readable, writable } = new TransformStream(); const writer = writable.getWriter(); (async () => { for (let i = 0; i < 1024; i++) await writer.write(new Uint8Array(65536)); await writer.close(); })(); return new Response(readable);")]
    public async Task AWindowArmedAfterTheInvocationBoundsWhatTheHandlerStarted(bool polled, string answer)
    {
        var engine = Handler(
            "let n = 0; const chunks = () => new ReadableStream({ pull(c) { c.enqueue(new Uint8Array(65536)); if (++n === 1024) c.close(); } }); function handler() { " + answer + " }",
            options => options.LimitMemory(4_000_000));
        var window = engine.Constraints.Find<MemoryLimitConstraint>()!;
        using var response = await Invoke(engine, polled);

        window.Begin();
        try
        {
            var send = () => Finish(engine, polled, ReadToEnd(response));
            await send.Should().ThrowAsync<MemoryLimitExceededException>();
        }
        finally
        {
            window.End();
        }
    }

    // A dispose on another thread meets a read at any point of it. The read fails as disposed, and the source is cancelled
    // without waiting for the engine's next turn.
    [Test]
    public async Task ADisposeThatRacesAReadCancelsTheSourceAtOnce()
    {
        const int Rounds = 4000;
        var engine = Handler("function handler() { return new Response(streamed({ pull(c) { c.enqueue(new Uint8Array(1)); } }, { highWaterMark: 0 })); }");
        var cancelled = 0;
        engine.SetValue("onCancel", new Action(() => cancelled++));

        using var together = new Barrier(2);
        HttpResponseMessage response = null!;
        var disposer = DedicatedThread.RunAsync(() =>
        {
            for (var i = 0; i < Rounds && together.SignalAndWait(TestBudgets.WedgeCeiling); i++)
            {
                response.Dispose();
                together.SignalAndWait(TestBudgets.WedgeCeiling);
            }
        });

        var failures = new List<string>();
        var leftOpen = 0;
        for (var i = 0; i < Rounds; i++)
        {
            response = await Invoke(engine, polled: false);
            var stream = await response.Content.ReadAsStreamAsync();
            var before = cancelled;

            together.SignalAndWait(TestBudgets.WedgeCeiling);
            Thread.SpinWait(i % 512); // sweeps the dispose across the read
            var failure = await Caught.ExceptionAsync(() => ReadText(stream));
            together.SignalAndWait(TestBudgets.WedgeCeiling);

            if (failure is not null and not ObjectDisposedException)
            {
                failures.Add(failure.Message);
            }

            if (cancelled == before)
            {
                leftOpen++;
            }
        }

        await disposer;
        failures.Should().BeEmpty();
        leftOpen.Should().Be(0);
    }

    // What the script reads in one call is its own to pay for.
    [TestCase(false, "await r.arrayBuffer();")]
    [TestCase(true, "await r.arrayBuffer();")]
    [TestCase(false, "const all = []; for await (const chunk of r.body) { all.push(chunk.slice()); }")]
    [TestCase(true, "const all = []; for await (const chunk of r.body) { all.push(chunk.slice()); }")]
    public Task ABodyThatTheScriptReadsWholeIsChargedToIt(bool polled, string read) => DedicatedThread.RunAsync(() =>
    {
        using var client = Large();
        using var engine = Limited(client, "async function handler() { const r = await fetch('https://example.com'); " + read + " return new Response('read'); }");

        var invoke = () => Invoke(engine, polled).GetAwaiter().GetResult();

        invoke.Should().Throw<MemoryLimitExceededException>();
    });

    // A read is a job of the host's pump, and those share one budget of statements until the next call, or a reset.
    [Test]
    public async Task APolledHostResetsTheLimitsForALongBody([Values] bool reset)
    {
        var engine = Handler(
            """
            function handler() {
                let n = 0;
                return new Response(new ReadableStream({
                    pull(c) { for (let i = 0; i < 100; i++) {} c.enqueue(enc.encode('x')); if (++n === 100) c.close(); },
                }, { highWaterMark: 0 }));
            }
            """,
            options => options.LimitStatements(2000));
        using var response = await Invoke(engine, polled: true);
        var stream = await response.Content.ReadAsStreamAsync();

        var chunks = 0;
        Action readAll = () =>
        {
            while (true)
            {
                var read = ReadText(stream);
                while (!read.IsCompleted)
                {
                    if (reset)
                    {
                        engine.Constraints.Reset();
                    }

                    engine.Tasks.ProcessTasks();
                }

                if (read.GetAwaiter().GetResult() is null)
                {
                    return;
                }

                chunks++;
            }
        };

        if (reset)
        {
            readAll.Should().NotThrow();
            chunks.Should().Be(100);
        }
        else
        {
            readAll.Should().ThrowExactly<StatementsCountOverflowException>();
            chunks.Should().BeInRange(1, 99);
        }
    }

    // The limit ends the cycle, and the body with it, whether the script or another call of the host reached it.
    [Test]
    public async Task AMemoryLimitThatPullReachesLaterEndsTheBody([Values] bool polled)
    {
        var engine = Handler(
            "function handler() { return new Response(streamed({ async pull() { await new Promise(r => setTimeout(r, 10)); const big = []; for (;;) big.push(new Array(10000)); } })); }",
            options => options.LimitMemory(4_000_000));
        using var response = await Invoke(engine, polled);
        var stream = await response.Content.ReadAsStreamAsync();

        var read = ReadText(stream);
        var first = () => Finish(engine, polled, read);
        await first.Should().ThrowExactlyAsync<MemoryLimitExceededException>();

        if (polled)
        {
            // The limit surfaced from the pump, and the read ends on another thread: the next one waits for it.
            var waiting = () => read.WaitAsync(TestBudgets.WedgeCeiling);
            await waiting.Should().ThrowAsync<InvalidOperationException>().WithMessage(Expected(Ending.LimitMemory));
        }

        var later = () => ReadText(stream);
        await later.Should().ThrowAsync<InvalidOperationException>().WithMessage(Expected(Ending.LimitMemory));
    }

    public enum Ending
    {
        Restore,
        Retire,
        Dispose,
        LimitMemory,
    }

    private static string Expected(Ending ending)
        => ending == Ending.LimitMemory ? "*limited to*abort the response*" : "*Send the body first*";

    private static void End(Engine engine, GlobalSnapshot snapshot, Ending ending)
    {
        switch (ending)
        {
            case Ending.Restore:
                engine.Advanced.RestoreGlobalSnapshot(snapshot);
                break;
            case Ending.Retire:
                engine.Advanced.Retire();
                break;
            case Ending.LimitMemory:
                var hog = () => engine.Execute("const big = []; for (;;) big.push(new Array(10000));");
                hog.Should().Throw<MemoryLimitExceededException>();
                break;
            default:
                engine.Dispose();
                break;
        }
    }

    [Test]
    public async Task ABodyThatWasNotSentCannotBeReadAfterTheEngineLetItGo([Values] bool polled, [Values] Ending ending)
    {
        var engine = Handler(AnswerWithAStream, options => options.LimitMemory(4_000_000));
        var snapshot = engine.Advanced.CaptureGlobalSnapshot();
        using var response = await Invoke(engine, polled);
        var stream = await response.Content.ReadAsStreamAsync();

        End(engine, snapshot, ending);

        var read = () => ReadText(stream);
        await read.Should().ThrowAsync<InvalidOperationException>().WithMessage(Expected(ending));
    }

    // Restore and Dispose are refused while an awaited read has the engine, so only the polled shape meets them there.
    [TestCase(true, Ending.Restore)]
    [TestCase(true, Ending.Retire)]
    [TestCase(true, Ending.Dispose)]
    [TestCase(true, Ending.LimitMemory)]
    [TestCase(false, Ending.Retire)]
    public async Task AWaitingReadHearsThatTheEngineLetTheBodyGo(bool polled, Ending ending)
    {
        var engine = Handler(AnswerWithAStream, options => options.LimitMemory(4_000_000));
        var snapshot = engine.Advanced.CaptureGlobalSnapshot();
        using var response = await Invoke(engine, polled);
        var stream = await response.Content.ReadAsStreamAsync();

        var read = ReadText(stream);
        if (polled)
        {
            engine.Tasks.ProcessTasks();
        }

        End(engine, snapshot, ending);

        var waiting = () => read.WaitAsync(TestBudgets.WedgeCeiling);
        await waiting.Should().ThrowAsync<InvalidOperationException>().WithMessage(Expected(ending));

        var later = () => ReadText(stream);
        await later.Should().ThrowAsync<InvalidOperationException>().WithMessage(Expected(ending));
    }

    [Test]
    public async Task ARestoreAfterTheBodyWasSentChangesNothing([Values] bool polled)
    {
        var engine = Handler("function handler() { return new Response(streamed({ start(c) { c.enqueue(enc.encode('a')); c.close(); } })); }");
        var snapshot = engine.Advanced.CaptureGlobalSnapshot();
        using var response = await Invoke(engine, polled);
        var stream = await response.Content.ReadAsStreamAsync();
        (await Read(engine, polled, stream)).Should().Be("a");
        (await Read(engine, polled, stream)).Should().BeNull();

        engine.Advanced.RestoreGlobalSnapshot(snapshot);

        (await ReadText(stream)).Should().BeNull();
    }

    [Test]
    public async Task TheRequestSignalFollowsTheClientUntilTheBodyEnds([Values] bool polled, [Values] bool bodyEnded)
    {
        var engine = Handler("""
            function handler(request) {
                request.signal.addEventListener('abort', () => { aborted = true; });
                return new Response(streamed());
            }
            """);
        using var client = new CancellationTokenSource();
        using var response = await Invoke(engine, polled, client.Token);
        var stream = await response.Content.ReadAsStreamAsync();

        if (bodyEnded)
        {
            engine.Execute("source.close()");
            (await Read(engine, polled, stream)).Should().BeNull();
        }

        client.Cancel();
        engine.Tasks.ProcessTasks();

        engine.Evaluate("aborted").AsBoolean().Should().Be(!bodyEnded);
    }

    private sealed class Upstream(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        internal List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (Requests)
            {
                Requests.Add(request);
            }

            return Task.FromResult(answer(request));
        }
    }

    private static HttpResponseMessage UpstreamAnswer()
    {
        var response = new HttpResponseMessage(HttpStatusCode.Created)
        {
            ReasonPhrase = "Created Upstream",
            Content = new StringContent("upstream-body"),
        };
        response.Headers.Add("X-Upstream", "yes");
        return response;
    }

    private static string PassThrough(string body) => "export default { async fetch() { " + body + " } };";

    [TestCase(false, "return await fetch('https://example.com', { headers: { 'X-Source': 'worker' } });")]
    [TestCase(true, "return await fetch('https://example.com', { headers: { 'X-Source': 'worker' } });")]
    [TestCase(false, "const r = await fetch('https://api.example.com/large'); return new Response(r.body, r);")]
    [TestCase(true, "const r = await fetch('https://api.example.com/large'); return new Response(r.body, r);")]
    [TestCase(false, "const r = await fetch('https://example.org', { headers: new Headers({ 'Accept-Encoding': 'br, gzip' }) }); return new Response(r.body, { status: r.status, statusText: r.statusText, headers: r.headers });")]
    [TestCase(true, "const r = await fetch('https://example.org'); return new Response(r.body, { status: r.status, statusText: r.statusText, headers: r.headers });")]
    public Task AModuleHandlerCanAnswerWithWhatItFetched(bool polled, string body) => DedicatedThread.RunAsync(() =>
    {
        using var client = new HttpClient(new Upstream(_ => UpstreamAnswer()));
        using var engine = new Engine(options => options.UseFetch(fetch => fetch.HttpClient = client));
        engine.Modules.Add("worker.mjs", PassThrough(body));
        engine.WebApi.SetFetchHandler(engine.Modules.Import("worker.mjs"));

        using var response = Invoke(engine, polled).GetAwaiter().GetResult();

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        response.ReasonPhrase.Should().Be("Created Upstream");
        response.Headers.GetValues("X-Upstream").Should().Equal("yes");
        Finish(engine, polled, response.Content.ReadAsStringAsync()).GetAwaiter().GetResult().Should().Be("upstream-body");
    });

    [TestCase(false)]
    [TestCase(true)]
    public Task AFetchListenerCanAnswerWithWhatItFetched(bool polled) => DedicatedThread.RunAsync(() =>
    {
        var upstream = new Upstream(_ => UpstreamAnswer());
        using var client = new HttpClient(upstream);
        using var engine = new Engine(options =>
        {
            options.UseFetch(fetch => fetch.HttpClient = client);
            options.UseWebApis(WebApiFeatures.FetchEvents);
        });
        engine.Execute("""
            addEventListener('fetch', (event) => event.respondWith(answer(event)));
            async function answer(event) { return await fetch(event.request); }
            """);

        using var response = Invoke(engine, polled).GetAwaiter().GetResult();

        Finish(engine, polled, response.Content.ReadAsStringAsync()).GetAwaiter().GetResult().Should().Be("upstream-body");
        upstream.Requests.Should().ContainSingle().Which.RequestUri!.AbsoluteUri.Should().Be("https://worker.example/in");
    });

    [TestCase(false)]
    [TestCase(true)]
    public Task SeveralFetchedBodiesCanBePipedIntoOneAnswer(bool polled) => DedicatedThread.RunAsync(() =>
    {
        using var client = new HttpClient(new Upstream(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(request.RequestUri!.AbsolutePath["/part-".Length..]),
        }));
        using var engine = new Engine(options =>
        {
            options.UseFetch(fetch => fetch.HttpClient = client);
            options.UseWebApis(WebApiFeatures.Default);
        });
        engine.Modules.Add("worker.mjs", PassThrough("""
            const { readable, writable } = new TransformStream();
            (async () => {
                for (const n of [1, 2, 3]) {
                    const response = await fetch('https://api.example.com/part-' + n);
                    await response.body.pipeTo(writable, { preventClose: true });
                }
                await writable.close();
            })();
            return new Response(readable, { headers: { 'Content-Type': 'application/octet-stream' } });
            """));
        engine.WebApi.SetFetchHandler(engine.Modules.Import("worker.mjs"));

        using var response = Invoke(engine, polled).GetAwaiter().GetResult();

        response.Content.Headers.ContentType!.MediaType.Should().Be("application/octet-stream");
        Finish(engine, polled, response.Content.ReadAsStringAsync()).GetAwaiter().GetResult().Should().Be("123");
    });

    /// <summary>A response body that never ends, and that says when the transport has let go of it.</summary>
    private sealed class EndlessBody : Stream
    {
        private bool _first = true;

        internal ManualResetEventSlim LetGo { get; } = new(false);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_first)
            {
                _first = false;
                "first"u8.CopyTo(buffer.Span);
                return 5;
            }

            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            return 0;
        }

        protected override void Dispose(bool disposing)
        {
            LetGo.Set();
            base.Dispose(disposing);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>
    /// A module that answers with what it fetched, over a client whose answer never ends. The timeout of the fetch is out
    /// of reach, so that it is not what lets go of the body.
    /// </summary>
    private static Engine PassingThrough(HttpClient client, string answer)
    {
        var engine = new Engine(options =>
        {
            options.UseFetch(fetch =>
            {
                fetch.HttpClient = client;
                fetch.Timeout = TimeSpan.FromHours(1);
            });
            options.UseWebApis(WebApiFeatures.Default);
        });
        engine.Modules.Add("worker.mjs", PassThrough("const r = await fetch('https://example.com'); " + answer));
        engine.WebApi.SetFetchHandler(engine.Modules.Import("worker.mjs"));
        return engine;
    }

    private static HttpClient Endless(EndlessBody body)
        => new(new Upstream(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) }));

    [TestCase(false, "return new Response(r.body);")]
    [TestCase(true, "return new Response(r.body);")]
    [TestCase(false, "return new Response(r.body.pipeThrough(new TransformStream()));")]
    [TestCase(true, "return new Response(r.body.pipeThrough(new TransformStream()));")]
    public Task DisposingTheResponseEarlyClosesTheUpstreamConnection(bool polled, string answer) => DedicatedThread.RunAsync(() =>
    {
        var body = new EndlessBody();
        using var client = Endless(body);
        using var engine = PassingThrough(client, answer);

        var response = Invoke(engine, polled).GetAwaiter().GetResult();
        var stream = response.Content.ReadAsStreamAsync().GetAwaiter().GetResult();
        Read(engine, polled, stream).GetAwaiter().GetResult().Should().Be("first");

        response.Dispose();
        if (polled)
        {
            PumpUntil(engine, () => body.LetGo.IsSet);
        }

        body.LetGo.Wait(TestBudgets.WedgeCeiling).Should().BeTrue("the transport should have let go of the body");
    });

    // The answer reads from a fetched body, which the engine errors too. The host hears how the answer ended, not that.
    [TestCase(true, Ending.Restore)]
    [TestCase(true, Ending.Retire)]
    [TestCase(true, Ending.Dispose)]
    [TestCase(false, Ending.Retire)]
    public Task AWaitingReadOfAFetchedBodyHearsThatTheEngineLetItGo(bool polled, Ending ending) => DedicatedThread.RunAsync(() =>
    {
        var body = new EndlessBody();
        using var client = Endless(body);
        using var engine = PassingThrough(client, "return new Response(r.body);");
        var snapshot = engine.Advanced.CaptureGlobalSnapshot();

        using var response = Invoke(engine, polled).GetAwaiter().GetResult();
        var stream = response.Content.ReadAsStreamAsync().GetAwaiter().GetResult();
        Read(engine, polled, stream).GetAwaiter().GetResult().Should().Be("first");

        var read = ReadText(stream);
        if (polled)
        {
            engine.Tasks.ProcessTasks();
        }

        End(engine, snapshot, ending);

        var waiting = () => read.WaitAsync(TestBudgets.WedgeCeiling).GetAwaiter().GetResult();
        waiting.Should().Throw<InvalidOperationException>().WithMessage("*Send the body first*");
        body.LetGo.Wait(TestBudgets.WedgeCeiling).Should().BeTrue();
    });

    [TestCase(false)]
    [TestCase(true)]
    public Task DisposingTheEngineClosesTheUpstreamConnection(bool polled) => DedicatedThread.RunAsync(() =>
    {
        var body = new EndlessBody();
        using var client = Endless(body);
        var engine = PassingThrough(client, "return new Response(r.body);");

        using var response = Invoke(engine, polled).GetAwaiter().GetResult();
        var stream = response.Content.ReadAsStreamAsync().GetAwaiter().GetResult();
        Read(engine, polled, stream).GetAwaiter().GetResult().Should().Be("first");

        engine.Dispose();

        body.LetGo.Wait(TestBudgets.WedgeCeiling).Should().BeTrue("nothing is going to read the rest");
    });
}
#endif
