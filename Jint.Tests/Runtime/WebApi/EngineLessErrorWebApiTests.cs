#if NET8_0_OR_GREATER
#nullable enable

using System.Net.Http;
using Jint.Runtime;
using Jint.WebApi;

namespace Jint.Tests.Runtime.WebApi;

/// <summary>
/// The web-API half of <see cref="EngineLessErrorTests"/>: an operation that rejects a promise with what a callback, a
/// getter or a conversion threw, or reports it, does so for an error a built-in raised with no engine at hand too.
/// </summary>
public class EngineLessErrorWebApiTests
{
    private const string RejectedTypeError = "rejected TypeError";

    // https://streams.spec.whatwg.org/, whose callbacks WebIDL turns into promises:
    // https://webidl.spec.whatwg.org/#call-a-user-objects-operation
    [TestCase("new ReadableStream({ pull: boom }).getReader().read()", RejectedTypeError)]
    [TestCase("new ReadableStream({ pull: boomSyntax }).getReader().read()", "rejected SyntaxError")]
    [TestCase("new ReadableStream({ cancel: boom }).cancel()", RejectedTypeError)]
    [TestCase("ReadableStream.from(asyncIterable({ next: boom })).getReader().read()", RejectedTypeError)]
    [TestCase("ReadableStream.from(asyncIterable({ next: () => boomGetter('done') })).getReader().read()", RejectedTypeError)]
    [TestCase("ReadableStream.from(asyncIterable({ next: () => step(1), return: boom })).cancel()", RejectedTypeError)]
    // https://streams.spec.whatwg.org/#readable-stream-default-controller-enqueue
    [TestCase("(() => { let c; const s = new ReadableStream({ start(x) { c = x; } }, { size: boom }); try { c.enqueue(1); } catch { } return s.getReader().read(); })()", RejectedTypeError)]
    [TestCase("(() => { let c; const s = new ReadableStream({ start(x) { c = x; } }, { size: () => Symbol() }); try { c.enqueue(1); } catch { } return s.getReader().read(); })()", RejectedTypeError)]
    // https://streams.spec.whatwg.org/#writable-stream-default-controller-get-chunk-size
    [TestCase("new WritableStream({}, { size: boom }).getWriter().write(1)", RejectedTypeError)]
    [TestCase("new WritableStream({ write: boom }).getWriter().write(1)", RejectedTypeError)]
    // https://streams.spec.whatwg.org/#ts-default-controller-enqueue
    [TestCase("(() => { const t = new TransformStream({}, {}, { size: boom, highWaterMark: 1 }); return t.writable.getWriter().write(1); })()", RejectedTypeError)]
    [TestCase("(() => { const t = new TransformStream({}, {}, { size: boom, highWaterMark: 1 }); return t.writable.getWriter().write(1).catch(() => t.readable.getReader().read()); })()", RejectedTypeError)]
    // https://encoding.spec.whatwg.org/#encode-and-enqueue-a-chunk
    [TestCase("(() => { const t = new TextEncoderStream(); t.readable.getReader().read().catch(() => { }); return t.writable.getWriter().write(Symbol()); })()", RejectedTypeError)]
    // https://streams.spec.whatwg.org/#rs-pipe-to and https://streams.spec.whatwg.org/#byob-reader-read
    [TestCase("new ReadableStream().pipeTo(new WritableStream(), boomGetter('signal'))", RejectedTypeError)]
    [TestCase("new ReadableStream({ type: 'bytes' }).getReader({ mode: 'byob' }).read(new Uint8Array(1), { min: Symbol() })", RejectedTypeError)]
    // https://streams.spec.whatwg.org/#abstract-opdef-packandpostmessagehandlingerror
    [TestCase("(() => { const s = new ReadableStream({ start(c) { c.enqueue(boomGetter('a')); } }); return structuredClone(s, { transfer: [s] }).getReader().read(); })()", RejectedTypeError)]
    [TestCase("(() => { const s = new ReadableStream({ start(c) { c.error(boomGetter('a')); } }); return structuredClone(s, { transfer: [s] }).getReader().read(); })()", RejectedTypeError)]
    // https://streams.spec.whatwg.org/#abstract-opdef-crossrealmtransformsenderror: of an error that cannot be sent, the other end hears only that the channel is lost.
    [TestCase("(() => { const s = new ReadableStream({ start(c) { c.error({ get a() { throw boomGetter('b'); } }); } }); return structuredClone(s, { transfer: [s] }).getReader().read(); })()", RejectedTypeError)]
    // https://streams.spec.whatwg.org/#ws-abort: without a diagnostics sink a listener's exception comes out of the dispatch.
    [TestCase("(() => { const s = new WritableStream({ start(c) { c.signal.addEventListener('abort', boom); } }); return s.abort(); })()", RejectedTypeError)]
    [TestCase("(() => { const s = new WritableStream({ start(c) { c.signal.addEventListener('abort', boom); } }); return s.getWriter().abort(); })()", RejectedTypeError)]
    // https://w3c.github.io/web-locks/#dom-lockmanager-request
    [TestCase("navigator.locks.request(Symbol(), () => 1)", RejectedTypeError)]
    [TestCase("navigator.locks.request('x', boomGetter('mode'), () => 1)", RejectedTypeError)]
    [TestCase("navigator.locks.request('x', boom)", RejectedTypeError)]
    // https://wicg.github.io/scheduling-apis/#dom-scheduler-posttask
    [TestCase("scheduler.postTask(boom)", RejectedTypeError)]
    [TestCase("scheduler.postTask(() => 1, boomGetter('priority'))", RejectedTypeError)]
    // https://w3c.github.io/webcrypto/#algorithm-normalization-normalize-an-algorithm
    [TestCase("crypto.subtle.digest(boomGetter('name'), new Uint8Array())", RejectedTypeError)]
    [TestCase("crypto.subtle.digest(Object.defineProperty({}, 'name', { get: boomSyntax }), new Uint8Array())", "rejected SyntaxError")]
    // https://w3c.github.io/ServiceWorker/#cache-storage-open
    [TestCase("caches.open({ toString: boom })", RejectedTypeError)]
    [TestCase("caches.open({ toString: boomSyntax })", "rejected SyntaxError")]
    [TestCase("caches.open('c').then(c => c.addAll({ [Symbol.iterator]: boomSyntax }))", "rejected SyntaxError")]
    // https://fetch.spec.whatwg.org/#dom-global-fetch
    [TestCase("fetch({ toString: boom })", RejectedTypeError)]
    [TestCase("fetch({ toString: boomSyntax })", "rejected SyntaxError")]
    // https://fetch.spec.whatwg.org/#concept-body-clone, whose second branch gets a structured clone of each chunk.
    [TestCase("(() => { const r = new Response(new ReadableStream({ start(c) { c.enqueue(boomGetter('a')); } })); return r.clone().body.getReader().read(); })()", RejectedTypeError)]
    public void AnErrorRaisedWithoutAnEngineRejects(string script, string expected)
    {
        var engine = new Engine(options => options.UseWebApis().UseCacheApi().UseFetch(fetch => fetch.HttpClient = new HttpClient(new NoNetwork())));
        engine.Execute(EngineLessErrorTests.Harness);

        engine.Execute($"settle(() => {script});");
        engine.Tasks.ProcessTasks();

        engine.Evaluate("outcome").AsString().Should().Be(expected);
    }

    /// <summary>
    /// The conversion's own message, not the one a failing transport or storage provider is reported with.
    /// </summary>
    [TestCase("caches.open(Symbol())")]
    [TestCase("fetch(Symbol())")]
    public void TheErrorKeepsItsMessage(string script)
    {
        var engine = new Engine(options => options.UseWebApis().UseCacheApi().UseFetch(fetch => fetch.HttpClient = new HttpClient(new NoNetwork())));

        engine.Execute($"var message; {script}.catch(e => {{ message = e.message; }});");
        engine.Tasks.ProcessTasks();

        engine.Evaluate("message").AsString().Should().Be("Cannot convert a Symbol value to a string");
    }

    /// <summary>
    /// https://webidl.spec.whatwg.org/#report-the-exception: with a sink to report to, the queue behind the callback runs on.
    /// </summary>
    [TestCase("setTimeout(boom)", DiagnosticCallbackSource.Timer)]
    [TestCase("queueMicrotask(boom)", DiagnosticCallbackSource.Microtask)]
    [TestCase("requestIdleCallback(boom)", DiagnosticCallbackSource.IdleCallback)]
    [TestCase("new PerformanceObserver(boom).observe({ entryTypes: ['mark'] }); performance.mark('a')", DiagnosticCallbackSource.PerformanceObserver)]
    [TestCase("const t = new EventTarget(); t.addEventListener('x', boom); t.addEventListener('x', () => log.push('next listener')); t.dispatchEvent(new Event('x'))", DiagnosticCallbackSource.EventListener)]
    public void AnErrorRaisedWithoutAnEngineIsReported(string script, DiagnosticCallbackSource source)
    {
        var sink = new RecordingSink();
        var engine = new Engine(options => options.UseWebApis(webApi => webApi.Diagnostics.Sink = sink));
        engine.Execute(EngineLessErrorTests.Harness);
        engine.Execute("var log = []; addEventListener('error', e => log.push(e.error.constructor === TypeError, e.error.message));");

        engine.Execute(script);
        engine.Tasks.ProcessTasks();

        var report = sink.Reports.Should().ContainSingle().Subject;
        report.Kind.Should().Be(DiagnosticEventKind.UncaughtCallbackError);
        report.CallbackSource.Should().Be(source);
        report.Exception!.Message.Should().Be("Cannot convert a Symbol value to a number");
        var log = engine.Evaluate("log.join()").AsString();
        log.Should().StartWith("true,Cannot convert a Symbol value to a number");
        if (source == DiagnosticCallbackSource.EventListener)
        {
            log.Should().EndWith(",next listener");
        }
    }

    /// <summary>
    /// With no sink the failure comes out of whatever pumps, as a script callback's does.
    /// </summary>
    [Test]
    public void WithoutASinkTheErrorStillErupts()
    {
        var engine = new Engine(options => options.UseWebApis());

        var run = () => engine.Execute("setTimeout(isNaN.bind(null, Symbol()))");

        run.Should().Throw<JintException>().WithMessage("Cannot convert a Symbol value to a number");
    }

    /// <summary>
    /// https://w3c.github.io/IndexedDB/#fire-a-success-event: a listener that throws aborts the transaction, and nothing
    /// else: the database stays open.
    /// </summary>
    [TestCase(true)]
    [TestCase(false)]
    public void ARequestListenerThatThrowsAbortsItsTransactionAlone(bool withSink)
    {
        var engine = new Engine(options =>
        {
            options.UseWebApis(WebApiFeatures.IndexedDb);
            if (withSink)
            {
                options.WebApi.Diagnostics.Sink = new RecordingSink();
            }
        });
        engine.Execute(EngineLessErrorTests.Harness);
        engine.Execute("""
            var log = [], db;
            const open = indexedDB.open('db', 1);
            open.onupgradeneeded = () => { open.result.createObjectStore('s'); };
            open.onsuccess = () => { db = open.result; };
            """);
        engine.Tasks.ProcessTasks();

        Caught.Exception(() =>
        {
            engine.Execute("""
                const t = db.transaction('s', 'readwrite');
                t.oncomplete = () => log.push('complete');
                t.onabort = () => log.push(t.error.name);
                t.objectStore('s').put('x', 1).onsuccess = boom;
                """);
            engine.Tasks.ProcessTasks();
        });
        engine.Tasks.ProcessTasks();

        engine.Evaluate("log.join()").AsString().Should().Be("AbortError");
        engine.Evaluate("db.transaction('s').mode").AsString().Should().Be("readonly");
    }

    private sealed class RecordingSink : DiagnosticsSink
    {
        internal List<DiagnosticEvent> Reports { get; } = [];

        public override void Report(DiagnosticEvent report) => Reports.Add(report);
    }

    private sealed class NoNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new HttpRequestException("No network in a test.");
    }
}
#endif
