#if NET8_0_OR_GREATER
#nullable enable
#pragma warning disable JINT0002 // the fetch observer is a preview

using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Jint;
using Jint.WebApi.Fetch;
using SystemEncoding = System.Text.Encoding;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// A streaming <c>fetch</c> body seen from outside the assembly: what a host's transport is asked for, when,
/// and what stops it.
/// </summary>
/// <remarks>
/// <para>
/// This project has no <c>InternalsVisibleTo</c>, so everything here goes in through
/// <c>Options.WebApi.Fetch.HttpClient</c> — the same door a host uses for a <c>DelegatingHandler</c> or an
/// <c>IHttpClientFactory</c> client — and comes back out through script.
/// </para>
/// <para>
/// <b>Nothing here races a wall clock.</b> The transport's reads are gated by the test, so what is asserted
/// is how many of them happened and in which order; the waits on a <see cref="ManualResetEventSlim"/> are
/// waits for an event at a deliberately generous bound, not measurements.
/// </para>
/// <para>
/// <b>Every test that reaches the transport runs on <see cref="DedicatedThread.RunAsync"/>.</b> A network
/// response body is pumped by a <c>Task.Run</c> loop inside <c>FetchBodyStream</c>, so each chunk and each
/// cancellation arrives on a thread-pool worker; a body that blocked a pool worker to wait for one
/// would be the resource inversion described on <see cref="DedicatedThread.RunAsync"/>, and the bound would
/// stop being a check and start being a race (sebastienros/jint#3213).
/// </para>
/// </remarks>
public class WebApiFetchStreamTests
{
    /// <summary>
    /// How long a test will wait for the transport. A ceiling only a genuine failure to deliver can reach,
    /// never a budget the pool has to beat: what is asserted is that the read, or the cancel, happens at all.
    /// </summary>
    private static readonly TimeSpan TransportSignalCeiling = TimeSpan.FromMinutes(2);

    /// <summary>
    /// A response body whose reads are served from a channel the test fills, so a read blocks until the test
    /// has said what it should answer with.
    /// </summary>
    private sealed class GatedBody : Stream
    {
        private readonly Channel<byte[]?> _chunks = Channel.CreateUnbounded<byte[]?>();

        private int _readCount;

        internal int ReadCount => Volatile.Read(ref _readCount);

        internal ManualResetEventSlim ReadStarted { get; } = new(false);

        internal ManualResetEventSlim Cancelled { get; } = new(false);

        /// <summary>
        /// Set once the transport lets go of the content, which is after it has posted what became of the body.
        /// </summary>
        internal ManualResetEventSlim Disposed { get; } = new(false);

        /// <summary>What the read that finds the end throws instead of answering it.</summary>
        internal Exception? Failure { get; set; }

        internal void Emit(string text) => _chunks.Writer.TryWrite(SystemEncoding.UTF8.GetBytes(text));

        internal void Complete() => _chunks.Writer.TryWrite(null);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _readCount);
            ReadStarted.Set();

            byte[]? chunk;
            try
            {
                chunk = await _chunks.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Cancelled.Set();
                throw;
            }

            if (chunk is null)
            {
                if (Failure is { } failure)
                {
                    throw failure;
                }

                return 0;
            }

            chunk.CopyTo(buffer);
            return chunk.Length;
        }

        protected override void Dispose(bool disposing)
        {
            Disposed.Set();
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

    private sealed class GatedHandler : HttpMessageHandler
    {
        internal GatedBody Body { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(Body) });
    }

    private static Engine WebEngine(HttpMessageHandler handler, Action<Options.FetchOptions>? configure = null)
    {
        var engine = new Engine(options => options.UseFetch(fetch =>
        {
            fetch.HttpClient = new HttpClient(handler);
            configure?.Invoke(fetch);
        }));
        engine.Execute("function dec(u8) { return String.fromCharCode.apply(null, Array.from(u8)); }");
        return engine;
    }

    /// <summary>Fetches into <c>r</c>, with the signal of the controller <c>c</c>. The body is not touched.</summary>
    private static void FetchResponse(Engine engine, string integrity = "")
    {
        engine.SetValue("integrity", integrity);
        engine.Execute("var c = new AbortController(); var r;");
        engine.Evaluate("fetch('https://example.org/', { signal: c.signal, integrity }).then(x => { r = x; })")
            .UnwrapIfPromise(TransportSignalCeiling);
    }

    /// <summary>
    /// Pumps until the transport is done with the body, and then once more for what it posted before that. The engine has
    /// to turn while it waits, because the transport reads on only when the engine has taken the last chunk.
    /// </summary>
    private static void TakeTheEndOfTheBody(Engine engine, GatedHandler handler)
    {
        SpinWait.SpinUntil(() =>
        {
            engine.Tasks.ProcessTasks();
            return handler.Body.Disposed.IsSet;
        }, TransportSignalCeiling).Should().BeTrue("the transport should have let go of the body");
        engine.Tasks.ProcessTasks();
    }

    /// <summary>
    /// What <paramref name="promise"/> has become of once the engine's own jobs have run, without waiting for anything:
    /// <c>pending</c>, <c>resolved:value</c> or <c>name:message</c> of the rejection.
    /// </summary>
    private static string Outcome(Engine engine, string promise)
    {
        engine.Execute($"var outcome = 'pending'; ({promise}).then(v => outcome = 'resolved:' + v, e => outcome = e.name + ':' + e.message);");
        return engine.Evaluate("outcome").AsString();
    }

    /// <summary>What the host's observer is told when a request ends early.</summary>
    private sealed class EndObserver : FetchObserver
    {
        private string? _reason;

        private ManualResetEventSlim Failed { get; } = new(false);

        /// <summary>The exception that came with <see cref="Reason"/>. Read that one first: it waits.</summary>
        internal Exception? Exception { get; private set; }

        internal string? Reason
        {
            get
            {
                Failed.Wait(TransportSignalCeiling).Should().BeTrue("the observer should have heard that the request failed");
                return _reason;
            }
        }

        public override void OnFailed(FetchRequestId id, string reason, Exception? exception)
        {
            _reason = reason;
            Exception = exception;
            Failed.Set();
        }

        public override void OnCompleted(FetchRequestId id, long bodyLength)
        {
            _reason = "completed";
            Failed.Set();
        }
    }

    [Test]
    public void EnablingFetchAlsoGivesTheStreamInterfaces()
    {
        // response.body is a ReadableStream, so the fetch flag brings the Streams feature with it — the same
        // reason it brings Blob and AbortSignal.
        var engine = new Engine(options => options.UseFetch());

        engine.Evaluate("typeof ReadableStream").AsString().Should().Be("function");
        engine.Evaluate("typeof TransformStream").AsString().Should().Be("function");

        // ... and the host's own reading of Features is untouched by the closure.
        var options = new Options().UseFetch();
        options.WebApi.Features.Should().Be(WebApiFeatures.Fetch);
    }

    [Test]
    public Task AHostScriptDrainsTheResponseBodyChunkByChunk() => DedicatedThread.RunAsync(() =>
    {
        var handler = new GatedHandler();
        handler.Body.Emit("first ");
        handler.Body.Emit("second");
        handler.Body.Complete();

        var engine = WebEngine(handler);

        engine.Evaluate(@"(async () => {
                const r = await fetch('https://example.org/');
                const reader = r.body.getReader();
                const seen = [];
                while (true) {
                    const { done, value } = await reader.read();
                    if (done) break;
                    seen.push(dec(value));
                }
                return seen.join('|');
            })()").UnwrapIfPromise(TransportSignalCeiling).AsString().Should().Be("first |second");

        // One read per chunk, plus the one that saw the end of the body.
        handler.Body.ReadCount.Should().Be(3);
    });

    [Test]
    public Task ASmallBodyIsReadAheadWithoutBeingConsumed() => DedicatedThread.RunAsync(() =>
    {
        var handler = new GatedHandler();
        handler.Body.Emit("retained");
        handler.Body.Complete();

        using var engine = WebEngine(handler);
        engine.Execute("var r; fetch('https://example.org/').then(x => r = x);");
        engine.Tasks.ProcessTasks();

        engine.Evaluate("r.status").AsNumber().Should().Be(200);

        SpinWait.SpinUntil(() =>
        {
            engine.Tasks.ProcessTasks();
            return handler.Body.ReadCount == 2;
        }, TransportSignalCeiling).Should().BeTrue("the small body should reach EOF without a consumer");

        engine.Evaluate("r.bodyUsed").AsBoolean().Should().BeFalse();
        engine.Evaluate("r.body.locked").AsBoolean().Should().BeFalse();
        engine.Execute("var reader = r.body.getReader();");
        engine.Evaluate("r.bodyUsed").AsBoolean().Should().BeFalse();

        engine.Evaluate("reader.read().then(x => dec(x.value))").UnwrapIfPromise(TransportSignalCeiling).AsString().Should().Be("retained");
        engine.Evaluate("reader.read().then(x => x.done)").UnwrapIfPromise(TransportSignalCeiling).AsBoolean().Should().BeTrue();
        handler.Body.ReadCount.Should().Be(2, "consuming the queued bytes must not read the transport again");
        engine.Evaluate("r.bodyUsed").AsBoolean().Should().BeTrue();
    });

    [Test]
    public Task CancellingTheBodyLetsGoOfTheConnection() => DedicatedThread.RunAsync(() =>
    {
        // Nothing is emitted, so the transport is parked in a read and only its token can end it.
        var handler = new GatedHandler();
        var engine = WebEngine(handler);

        engine.Execute("var r; fetch('https://example.org/').then(x => r = x);");
        engine.Tasks.ProcessTasks();

        engine.Execute("var reader = r.body.getReader(); reader.read();");
        engine.Tasks.ProcessTasks();

        handler.Body.ReadStarted.Wait(TransportSignalCeiling).Should().BeTrue("the read should have reached the transport");

        engine.Execute("reader.cancel();");
        engine.Tasks.ProcessTasks();

        handler.Body.Cancelled.Wait(TransportSignalCeiling).Should().BeTrue("cancelling the body must cancel the read in flight, not merely close the stream");
    });

    [Test]
    public Task ARestoreLetsGoOfAStreamingBodyMidFlight() => DedicatedThread.RunAsync(() =>
    {
        var handler = new GatedHandler();
        var engine = WebEngine(handler);

        var snapshot = engine.Advanced.CaptureGlobalSnapshot();
        engine.Execute("var r; fetch('https://example.org/').then(x => r = x);");
        engine.Tasks.ProcessTasks();

        engine.Execute("var reader = r.body.getReader(); reader.read();");
        engine.Tasks.ProcessTasks();

        handler.Body.ReadStarted.Wait(TransportSignalCeiling).Should().BeTrue("the read should have reached the transport");

        engine.Advanced.RestoreGlobalSnapshot(snapshot);

        // The socket goes with the cycle that opened it: a body still arriving is not something the restored
        // engine can finish reading, so it is cancelled rather than left holding a connection.
        handler.Body.Cancelled.Wait(TransportSignalCeiling).Should().BeTrue("a restore must cancel the read in flight rather than leave the connection held");

        engine.Evaluate("typeof r").AsString().Should().Be("undefined");
        engine.Evaluate("typeof fetch").AsString().Should().Be("function");
    });

    [Test]
    public Task AResponseBodyCanBePipedThroughATransformStream() => DedicatedThread.RunAsync(() =>
    {
        // The two features meeting: a streaming body driving a TransformStream, all on the engine's own job
        // queue and with nothing but the host's transport off it.
        var handler = new GatedHandler();
        handler.Body.Emit("ab");
        handler.Body.Emit("cd");
        handler.Body.Complete();

        var engine = WebEngine(handler);

        engine.Evaluate(@"(async () => {
                const r = await fetch('https://example.org/');
                const upper = new TransformStream({
                    transform(chunk, controller) { controller.enqueue(dec(chunk).toUpperCase()); },
                });

                let out = '';
                for await (const piece of r.body.pipeThrough(upper)) { out += piece; }
                return out;
            })()").UnwrapIfPromise(TransportSignalCeiling).AsString().Should().Be("ABCD");
    });

    [TestCase("r.text()")]
    [TestCase("r.arrayBuffer()")]
    [TestCase("r.body.getReader().read()")]
    public Task AnAbortBeforeTheBodyIsReadFailsIt(string read) => DedicatedThread.RunAsync(() =>
    {
        var handler = new GatedHandler();
        using var engine = WebEngine(handler);
        FetchResponse(engine);

        engine.Execute("c.abort();");

        Outcome(engine, read).Should().Be("AbortError:signal is aborted without reason");
    });

    [Test]
    public Task AnAbortFailsAReadThatWaits() => DedicatedThread.RunAsync(() =>
    {
        var handler = new GatedHandler();
        var observer = new EndObserver();
        using var engine = WebEngine(handler, fetch => fetch.Observer = observer);
        FetchResponse(engine);

        engine.Execute(@"var reader = r.body.getReader(); var seen = [];
            reader.read().then(() => seen.push('read'), e => seen.push('read:' + e.name));
            reader.closed.then(() => seen.push('closed'), e => seen.push('closed:' + e.name));");
        handler.Body.ReadStarted.Wait(TransportSignalCeiling).Should().BeTrue("the read should have reached the transport");

        engine.Execute("c.abort();");

        engine.Evaluate("seen.sort().join()").AsString().Should().Be("closed:AbortError,read:AbortError");
        handler.Body.Cancelled.Wait(TransportSignalCeiling).Should().BeTrue("the connection goes with the abort");
        observer.Reason.Should().Be("The request was aborted.");
        observer.Exception.Should().BeAssignableTo<OperationCanceledException>("a reason is a sentence, and a host should not have to read it");
    });

    [Test]
    public Task AnAbortReasonIsWhatTheBodyFailsWith() => DedicatedThread.RunAsync(() =>
    {
        var handler = new GatedHandler();
        handler.Body.Emit("partial");
        using var engine = WebEngine(handler);
        FetchResponse(engine);

        engine.Execute("var reason = { mine: true }; var same = 'pending'; c.abort(reason);");
        engine.Execute("r.text().then(() => same = 'resolved', e => same = String(e === reason));");

        engine.Evaluate("same").AsString().Should().Be("true");
    });

    [TestCase(false)]
    [TestCase(true)]
    public Task AnAbortAfterTheWholeBodyArrivedStillFailsIt(bool verified) => DedicatedThread.RunAsync(() =>
    {
        var handler = new GatedHandler();
        handler.Body.Emit("partial");
        handler.Body.Complete();
        using var engine = WebEngine(handler);
        FetchResponse(engine, verified ? Integrity : "");
        TakeTheEndOfTheBody(engine, handler);

        engine.Execute("c.abort();");

        Outcome(engine, "r.text()").Should().Be("AbortError:signal is aborted without reason");
    });

    [Test]
    public Task AnAbortFailsAClonedBodyToo() => DedicatedThread.RunAsync(() =>
    {
        var handler = new GatedHandler();
        handler.Body.Emit("shared");
        handler.Body.Complete();
        using var engine = WebEngine(handler);
        FetchResponse(engine);
        TakeTheEndOfTheBody(engine, handler);

        engine.Execute("var copy = r.clone(); c.abort();");

        Outcome(engine, "r.text()").Should().Be("AbortError:signal is aborted without reason");
        Outcome(engine, "copy.text()").Should().Be("AbortError:signal is aborted without reason");
    });

    [Test]
    public Task AnAbortAfterTheBodyWasReadToItsEndChangesNothing() => DedicatedThread.RunAsync(() =>
    {
        var handler = new GatedHandler();
        handler.Body.Emit("all of it");
        handler.Body.Complete();
        using var engine = WebEngine(handler);
        FetchResponse(engine);

        engine.Evaluate("var reader = r.body.getReader(); reader.read().then(() => reader.read()).then(x => x.done)")
            .UnwrapIfPromise(TransportSignalCeiling).AsBoolean().Should().BeTrue();
        engine.Execute("c.abort();");

        Outcome(engine, "reader.read().then(x => x.done)").Should().Be("resolved:true");
        Outcome(engine, "reader.closed").Should().Be("resolved:undefined");
    });

    /// <summary>
    /// fetch/api/abort/general.any.js: "Stream will not error if body is empty. It's closed with an empty queue before it
    /// errors."
    /// </summary>
    [Test]
    public Task AnAbortDoesNotErrorAnEmptyBodyThatHasArrived() => DedicatedThread.RunAsync(() =>
    {
        var handler = new GatedHandler();
        handler.Body.Complete();
        using var engine = WebEngine(handler);
        FetchResponse(engine);

        engine.Evaluate("r.clone().text()").UnwrapIfPromise(TransportSignalCeiling).AsString().Should().BeEmpty();
        engine.Execute("var reader = r.body.getReader(); c.abort();");

        Outcome(engine, "reader.read().then(x => x.done)").Should().Be("resolved:true");
    });

    [Test]
    public Task AnAbortBetweenTheHeadersAndTheResponseRejectsTheFetch() => DedicatedThread.RunAsync(() =>
    {
        var handler = new GatedHandler();
        var observer = new EndObserver();
        using var engine = WebEngine(handler, fetch => fetch.Observer = observer);

        // This handler answers before fetch() returns, and the Response waits for the next turn of the engine.
        engine.Execute("var c = new AbortController(); var p = fetch('https://example.org/', { signal: c.signal }); c.abort();");

        Outcome(engine, "p").Should().Be("AbortError:signal is aborted without reason");
        observer.Reason.Should().Be("The request was aborted.");
        observer.Exception.Should().BeAssignableTo<OperationCanceledException>("a reason is a sentence, and a host should not have to read it");
    });

    [Test]
    public Task AnAbortBetweenTheHeadersAndTheResponseLeavesOneResourceEntry() => DedicatedThread.RunAsync(() =>
    {
        using var client = new HttpClient(new GatedHandler());
        using var engine = new Engine(options => options
            .UseWebApis(WebApiFeatures.Performance)
            .UseFetch(fetch => fetch.HttpClient = client));

        engine.Execute("var c = new AbortController(); var p = fetch('https://example.org/', { signal: c.signal }); c.abort();");

        Outcome(engine, "p").Should().Be("AbortError:signal is aborted without reason");
        engine.Tasks.ProcessTasks();
        engine.Evaluate("performance.getEntriesByType('resource').length").AsNumber().Should().Be(1);
    });

    [Test]
    public Task ABodyThatScriptDroppedIsNotKeptByItsSignal() => DedicatedThread.RunAsync(() =>
    {
        var handler = new GatedHandler();
        handler.Body.Emit("never read");
        handler.Body.Complete();
        using var engine = WebEngine(handler);

        var body = FetchAndDropTheBody(engine, handler);

        // More than once if need be: the transport's thread can still be on its way out of the read loop, and its frame
        // holds the body until then.
        SpinWait.SpinUntil(() =>
        {
            Collect(engine);
            return !body.IsAlive;
        }, TransportSignalCeiling).Should().BeTrue("the controller lives on, and must not keep a body that nobody has");
        engine.Evaluate("c.signal.aborted").AsBoolean().Should().BeFalse();
    });

    [TestCase("", "r.text()")]
    [TestCase("var held = r.clone(); r = null;", "held.text()")]
    [TestCase("var reader = r.body.getReader(); r = null;", "reader.read()")]
    public Task AnAbortStillFailsABodyThatScriptHoldsAfterACollection(string hold, string read) => DedicatedThread.RunAsync(() =>
    {
        var handler = new GatedHandler();
        handler.Body.Emit("held");
        handler.Body.Complete();
        using var engine = WebEngine(handler);
        FetchResponse(engine);
        TakeTheEndOfTheBody(engine, handler);

        engine.Execute(hold);
        Collect(engine);
        engine.Execute("c.abort();");

        Outcome(engine, read).Should().Be("AbortError:signal is aborted without reason");
    });

    [Test]
    public Task ACancellationThatOnlyTheTransportKnowsOfIsANetworkError() => DedicatedThread.RunAsync(() =>
    {
        var handler = new GatedHandler();
        handler.Body.Failure = new OperationCanceledException("the transport gave up");
        handler.Body.Complete();
        using var engine = WebEngine(handler);
        FetchResponse(engine);
        TakeTheEndOfTheBody(engine, handler);

        Outcome(engine, "r.text()").Should().Be("TypeError:Failed to fetch");
    });

    /// <summary>A method of its own, so that no local of the test holds the body.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference FetchAndDropTheBody(Engine engine, GatedHandler handler)
    {
        FetchResponse(engine);
        TakeTheEndOfTheBody(engine, handler);
        var body = new WeakReference(engine.Evaluate("r.body"));
        engine.Execute("r = null;");
        return body;
    }

    private static void Collect(Engine engine)
    {
        // What a read of a member remembered would hold on to what script has just let go of.
        engine.Advanced.DiscardInterpreterCaches();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
    }

    [Test]
    public Task AnAbortAfterARestoreLeavesAnEarlierCyclesBodyAlone() => DedicatedThread.RunAsync(() =>
    {
        var handler = new GatedHandler();
        handler.Body.Emit("retained");
        handler.Body.Complete();
        using var engine = WebEngine(handler);
        var snapshot = engine.Advanced.CaptureGlobalSnapshot();
        FetchResponse(engine);
        TakeTheEndOfTheBody(engine, handler);
        var controller = engine.Evaluate("c");
        var stream = engine.Evaluate("r.body");

        // The body has arrived and nothing waits for it, so its stream stays usable.
        engine.Advanced.RestoreGlobalSnapshot(snapshot);
        engine.SetValue("c", controller);
        engine.SetValue("body", stream);
        engine.Execute("c.abort();");

        engine.Evaluate("new Response(body).text()").UnwrapIfPromise(TransportSignalCeiling).AsString().Should().Be("retained");
    });

    /// <summary>
    /// A deadline long enough for the headers of a handler that answers at once. Should the runner stall for longer than
    /// this before the response is built, the body fails all the same, so these tests do not depend on it.
    /// </summary>
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(2);

    private static readonly string DeadlineMessage = $"The request exceeded the {Deadline} timeout set by Options.WebApi.Fetch.Timeout.";

    [Test]
    public Task ADeadlineFailsAReadThatWaits() => DedicatedThread.RunAsync(() =>
    {
        var handler = new GatedHandler();
        var observer = new EndObserver();
        using var engine = WebEngine(handler, fetch =>
        {
            fetch.Timeout = Deadline;
            fetch.Observer = observer;
        });
        FetchResponse(engine);

        engine.Execute("var seen = 'pending'; r.text().then(() => seen = 'resolved', e => seen = (e instanceof DOMException) + '|' + e.name + '|' + e.message);");
        TakeTheEndOfTheBody(engine, handler);

        engine.Evaluate("seen").AsString().Should().Be($"true|TimeoutError|{DeadlineMessage}");
        observer.Reason.Should().Be(DeadlineMessage);
    });

    [Test]
    public Task ADeadlineDropsWhatWasNotRead() => DedicatedThread.RunAsync(() =>
    {
        var handler = new GatedHandler();
        handler.Body.Emit("queued");
        using var engine = WebEngine(handler, fetch => fetch.Timeout = Deadline);
        FetchResponse(engine);
        TakeTheEndOfTheBody(engine, handler);

        Outcome(engine, "r.body.getReader().read()").Should().Be($"TimeoutError:{DeadlineMessage}");
    });

    [TestCase(false)]
    [TestCase(true)]
    public async Task ACancelledEngineSettlesNothingAboutTheBody(bool verified)
    {
        var handler = new GatedHandler();
        var observer = new EndObserver();
        using var call = new CancellationTokenSource();
        using var engine = WebEngine(handler, fetch => fetch.Observer = observer);

        // The token of the call goes on reaching the fetch it started, and its body.
        engine.SetValue("integrity", verified ? Integrity : "");
        await engine.EvaluateAsync(
            "var seen = 'pending'; fetch('https://example.org/', { integrity }).then(r => r.text()).then(() => seen = 'resolved', () => seen = 'rejected'); 'started'",
            cancellationToken: call.Token);

        await DedicatedThread.RunAsync(() =>
        {
            SpinWait.SpinUntil(() =>
            {
                engine.Tasks.ProcessTasks();
                return handler.Body.ReadStarted.IsSet;
            }, TransportSignalCeiling).Should().BeTrue("the body should be read");

            call.Cancel();
            TakeTheEndOfTheBody(engine, handler);

            engine.Evaluate("seen").AsString().Should().Be("pending");
            observer.Reason.Should().Be("The engine's execution was cancelled.");
        });
    }

    // With integrity the body is read before fetch resolves (main fetch, "fully read response's body"), so what ends a
    // streamed body ends the promise of fetch instead. The tests below start a download each way and say where it failed.

    /// <summary>A body that is there already, which says on which threads it was read.</summary>
    private sealed class ReadingThreadBody(string text) : MemoryStream(SystemEncoding.UTF8.GetBytes(text))
    {
        internal ConcurrentQueue<int> Threads { get; } = new();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Threads.Enqueue(Environment.CurrentManagedThreadId);
            return new(Read(buffer.Span));
        }
    }

    /// <summary>A body whose read does not listen to the token: it answers when the test says.</summary>
    private sealed class DeafBody(string text) : MemoryStream(SystemEncoding.UTF8.GetBytes(text))
    {
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal ManualResetEventSlim ReadStarted { get; } = new(false);

        internal ManualResetEventSlim Disposed { get; } = new(false);

        internal void Release() => _released.TrySetResult();

        /// <summary>So that the response declares no length, and the bytes have to be read to be counted.</summary>
        public override bool CanSeek => false;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ReadStarted.Set();
            await _released.Task.ConfigureAwait(false);
            return Read(buffer.Span);
        }

        protected override void Dispose(bool disposing)
        {
            Disposed.Set();
            base.Dispose(disposing);
        }
    }

    /// <summary>Answers at once with <paramref name="body"/>.</summary>
    private sealed class ContentHandler(Stream body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) });
    }

    /// <summary>The integrity of "partial", which the verified downloads here are checked against.</summary>
    private static readonly string Integrity = IntegrityOf("partial");

    private static string IntegrityOf(string text) => "sha256-" + Convert.ToBase64String(SHA256.HashData(SystemEncoding.UTF8.GetBytes(text)));

    /// <summary>
    /// Starts a fetch into <c>p</c> with "part" already on the wire, and pumps until the transport waits for the rest, or
    /// has given up because a deadline passed first.
    /// <c>answered</c> says whether <c>fetch</c> itself has resolved.
    /// </summary>
    private static void StartDownload(Engine engine, GatedHandler handler, bool verified)
    {
        handler.Body.Emit("part");
        engine.SetValue("integrity", verified ? Integrity : "");
        engine.Execute("""
            var c = new AbortController();
            var answered = false;
            var p = fetch('https://example.org/', { signal: c.signal, integrity }).then(
                r => { answered = true; return r.text().then(text => 'text:' + text, e => 'body:' + e.name + ':' + e.message); },
                e => 'fetch:' + e.name + ':' + e.message);
            """);
        SpinWait.SpinUntil(() =>
        {
            engine.Tasks.ProcessTasks();
            return handler.Body.ReadCount >= 2 || handler.Body.Disposed.IsSet;
        }, TransportSignalCeiling).Should().BeTrue("the transport should wait for the rest of the body");
    }

    private static string Ending(Engine engine) => engine.Evaluate("p").UnwrapIfPromise(TransportSignalCeiling).AsString();

    [TestCase(false, "body")]
    [TestCase(true, "fetch")]
    public Task AnAbortDuringTheDownloadEndsIt(bool verified, string where) => DedicatedThread.RunAsync(() =>
    {
        var handler = new GatedHandler();
        var observer = new EndObserver();
        using var engine = WebEngine(handler, fetch => fetch.Observer = observer);
        StartDownload(engine, handler, verified);

        engine.Execute("c.abort();");

        Ending(engine).Should().Be($"{where}:AbortError:signal is aborted without reason");
        handler.Body.Cancelled.Wait(TransportSignalCeiling).Should().BeTrue("the connection goes with the abort");
        observer.Reason.Should().Be("The request was aborted.");
        observer.Exception.Should().BeAssignableTo<OperationCanceledException>("a reason is a sentence, and a host should not have to read it");
    });

    [TestCase(false, "body")]
    [TestCase(true, "fetch")]
    public Task ADeadlineDuringTheDownloadEndsIt(bool verified, string where) => DedicatedThread.RunAsync(() =>
    {
        var handler = new GatedHandler();
        var observer = new EndObserver();
        using var engine = WebEngine(handler, fetch =>
        {
            fetch.Timeout = Deadline;
            fetch.Observer = observer;
        });
        StartDownload(engine, handler, verified);

        Ending(engine).Should().Be($"{where}:TimeoutError:{DeadlineMessage}");
        handler.Body.Disposed.Wait(TransportSignalCeiling).Should().BeTrue("the connection goes with the deadline");
        observer.Reason.Should().Be(DeadlineMessage);
    });

    [TestCase(false, "body")]
    [TestCase(true, "fetch")]
    public Task ADownloadOverTheSizeLimitEndsIt(bool verified, string where) => DedicatedThread.RunAsync(() =>
    {
        const string TooLarge = "The response body exceeded the 8 byte limit set by Options.WebApi.Fetch.MaxResponseBytes.";
        var handler = new GatedHandler();
        var observer = new EndObserver();
        using var engine = WebEngine(handler, fetch =>
        {
            fetch.MaxResponseBytes = 8;
            fetch.Observer = observer;
        });
        StartDownload(engine, handler, verified);

        handler.Body.Emit("ial and much more");

        Ending(engine).Should().Be($"{where}:TypeError:Failed to fetch: {TooLarge}");
        handler.Body.Disposed.Wait(TransportSignalCeiling).Should().BeTrue("the connection goes with the refusal");
        observer.Reason.Should().Be(TooLarge);
    });

    [TestCase("ial", "text:partial")]
    [TestCase("iaL", "fetch:TypeError:Failed to fetch")]
    public Task NoByteReachesScriptBeforeTheLastOneIsVerified(string rest, string ending) => DedicatedThread.RunAsync(() =>
    {
        var handler = new GatedHandler();
        using var engine = WebEngine(handler);
        StartDownload(engine, handler, verified: true);
        engine.Evaluate("answered").AsBoolean().Should().BeFalse("fetch resolves only with a verified response");

        handler.Body.Emit(rest);
        handler.Body.Complete();

        Ending(engine).Should().Be(ending);
        handler.Body.Disposed.Wait(TransportSignalCeiling).Should().BeTrue("the connection is let go once the bytes are in");
    });

    [Test]
    public Task ARestoreLetsGoOfAVerifiedDownload() => DedicatedThread.RunAsync(() =>
    {
        var handler = new GatedHandler();
        using var engine = WebEngine(handler);
        var snapshot = engine.Advanced.CaptureGlobalSnapshot();
        StartDownload(engine, handler, verified: true);

        engine.Advanced.RestoreGlobalSnapshot(snapshot);

        handler.Body.Cancelled.Wait(TransportSignalCeiling).Should().BeTrue("a restore must cancel the download");
    });

    /// <summary>
    /// A handler that answers at once, with a body that is there already, leaves nothing to wait for. The body is still
    /// not read and hashed inside script's call of <c>fetch</c>, where no constraint could interrupt it.
    /// </summary>
    [Test]
    public Task AVerifiedBodyIsNotReadOnTheThreadOfTheEngine() => DedicatedThread.RunAsync(() =>
    {
        var body = new ReadingThreadBody("partial");
        using var engine = WebEngine(new ContentHandler(body));
        engine.SetValue("integrity", Integrity);

        engine.Evaluate("fetch('https://example.org/', { integrity }).then(r => r.text())")
            .UnwrapIfPromise(TransportSignalCeiling)
            .AsString().Should().Be("partial");

        body.Threads.Should().NotBeEmpty().And.NotContain(Environment.CurrentManagedThreadId);
    });

    /// <summary>Starts a verified fetch into <c>p</c> whose body waits to be released.</summary>
    private static void StartDeafDownload(Engine engine, DeafBody body)
    {
        engine.SetValue("integrity", Integrity);
        engine.Execute("""
            var c = new AbortController();
            var p = fetch('https://example.org/', { signal: c.signal, integrity }).then(r => 'delivered', e => e.name + ':' + e.message);
            """);
        body.ReadStarted.Wait(TransportSignalCeiling).Should().BeTrue("the download should have begun");
    }

    // A stream that does not listen to its token is read to its end, whatever has ended the request by then. The check
    // has an answer, and the request still ends the way it was ended.

    [TestCase("partial")]
    [TestCase("not the text that was asked for")]
    public Task AnAbortIsNotHiddenByTheCheck(string text) => DedicatedThread.RunAsync(() =>
    {
        var body = new DeafBody(text);
        var observer = new EndObserver();
        using var engine = WebEngine(new ContentHandler(body), fetch => fetch.Observer = observer);
        StartDeafDownload(engine, body);

        engine.Execute("c.abort();");
        body.Release();

        Ending(engine).Should().Be("AbortError:signal is aborted without reason");
        observer.Reason.Should().Be("The request was aborted.");
        observer.Exception.Should().BeAssignableTo<OperationCanceledException>("a reason is a sentence, and a host should not have to read it");
    });

    [Test]
    public Task AnAbortIsNotHiddenByTheSizeLimit() => DedicatedThread.RunAsync(() =>
    {
        var body = new DeafBody("more than the limit allows");
        var observer = new EndObserver();
        using var engine = WebEngine(new ContentHandler(body), fetch =>
        {
            fetch.MaxResponseBytes = 8;
            fetch.Observer = observer;
        });
        StartDeafDownload(engine, body);

        engine.Execute("c.abort();");
        body.Release();

        Ending(engine).Should().Be("AbortError:signal is aborted without reason");
        observer.Reason.Should().Be("The request was aborted.");
        observer.Exception.Should().BeAssignableTo<OperationCanceledException>("a reason is a sentence, and a host should not have to read it");
    });

    [TestCase("partial")]
    [TestCase("not the text that was asked for")]
    public Task ADeadlineIsNotHiddenByTheCheck(string text) => DedicatedThread.RunAsync(() =>
    {
        var body = new DeafBody(text);
        var observer = new EndObserver();
        using var engine = WebEngine(new ContentHandler(body), fetch =>
        {
            fetch.Timeout = Deadline;
            fetch.Observer = observer;
        });
        StartDeafDownload(engine, body);

        Thread.Sleep(Deadline + TimeSpan.FromSeconds(1));
        body.Release();

        Ending(engine).Should().Be($"TimeoutError:{DeadlineMessage}");
        observer.Reason.Should().Be(DeadlineMessage);
    });

    [TestCase("partial")]
    [TestCase("not the text that was asked for")]
    public async Task ACancelledEngineSettlesNothingWhateverTheCheckFinds(string text)
    {
        var body = new DeafBody(text);
        var observer = new EndObserver();
        using var call = new CancellationTokenSource();
        using var engine = WebEngine(new ContentHandler(body), fetch => fetch.Observer = observer);

        engine.SetValue("integrity", Integrity);
        await engine.EvaluateAsync(
            "var seen = 'pending'; fetch('https://example.org/', { integrity }).then(() => seen = 'resolved', () => seen = 'rejected'); 'started'",
            cancellationToken: call.Token);

        await DedicatedThread.RunAsync(() =>
        {
            body.ReadStarted.Wait(TransportSignalCeiling).Should().BeTrue("the download should have begun");

            call.Cancel();
            body.Release();

            observer.Reason.Should().Be("The engine's execution was cancelled.");

            // The job of the end is queued after the observer has heard of it. It settles nothing.
            Thread.Sleep(100);
            engine.Tasks.ProcessTasks();
            engine.Evaluate("seen").AsString().Should().Be("pending");
        });
    }

    /// <summary>Answers that the response fails, when the test says, without listening to the token.</summary>
    private sealed class LateRefusal(string reason) : FetchObserver
    {
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal ManualResetEventSlim Asked { get; } = new(false);

        internal void Release() => _released.TrySetResult();

        public override async ValueTask<FetchResponseInterception?> OnResponseAsync(ObservedFetchResponse response, CancellationToken cancellationToken)
        {
            Asked.Set();
            await _released.Task.ConfigureAwait(false);
            return FetchResponseInterception.Fail(reason);
        }
    }

    /// <summary>
    /// A request that a restore has abandoned has nobody to answer. What became of it is still read, or the runtime
    /// reports it to the host as a failure that no one looked at.
    /// </summary>
    [Test]
    public Task AFailureAfterARestoreIsObserved() => DedicatedThread.RunAsync(() =>
    {
        const string Reason = "refused-after-a-restore";
        var unobserved = new ConcurrentQueue<string>();
        void Record(object? sender, UnobservedTaskExceptionEventArgs e) => unobserved.Enqueue(e.Exception.ToString());

        TaskScheduler.UnobservedTaskException += Record;
        try
        {
            var body = new DeafBody("refused");
            var observer = new LateRefusal(Reason);
            using var engine = WebEngine(new ContentHandler(body), fetch => fetch.Observer = observer);
            var snapshot = engine.Advanced.CaptureGlobalSnapshot();
            engine.Execute("fetch('https://example.org/');");
            observer.Asked.Wait(TransportSignalCeiling).Should().BeTrue("the headers should have arrived");

            engine.Advanced.RestoreGlobalSnapshot(snapshot);
            observer.Release();
            body.Disposed.Wait(TransportSignalCeiling).Should().BeTrue("the refusal lets go of the response");

            // The runtime raises the event from a finalizer, once nothing refers to the task.
            for (var i = 0; i < 20; i++)
            {
                Thread.Sleep(10);
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            unobserved.Should().NotContain(failure => failure.Contains(Reason));
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= Record;
        }
    });

    /// <summary>
    /// A streamed body of this size waits to be read, with the deadline running. A verified one has arrived whole, so the
    /// deadline is met.
    /// </summary>
    [Test]
    public Task ADeadlineThatPassesAfterAVerifiedBodyArrivedChangesNothing() => DedicatedThread.RunAsync(() =>
    {
        // Two chunks: one of the transport's reads takes 64 KiB at most.
        var half = new string('a', 60_000);
        var handler = new GatedHandler();
        handler.Body.Emit(half);
        handler.Body.Emit(half);
        handler.Body.Complete();
        using var engine = WebEngine(handler, fetch => fetch.Timeout = Deadline);
        FetchResponse(engine, IntegrityOf(half + half));

        Thread.Sleep(Deadline + TimeSpan.FromSeconds(1));

        engine.Evaluate("r.text().then(t => t.length)").UnwrapIfPromise(TransportSignalCeiling).AsNumber().Should().Be(120_000);
    });
}
#endif
