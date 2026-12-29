#if NET8_0_OR_GREATER
#nullable enable

using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jint;
using Jint.Native;
using Jint.Runtime;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// <c>fetch</c> seen from outside the assembly: the policy a host writes, the failures it produces and the
/// threads its promise settles on.
/// </summary>
/// <remarks>
/// <para>
/// This project has no <c>InternalsVisibleTo</c>, so everything here is reachable by a third party — the
/// stub transport goes in through <c>Options.WebApi.Fetch.HttpClient</c>, which is the same door a host uses
/// for a <c>DelegatingHandler</c> or an <c>IHttpClientFactory</c> client.
/// </para>
/// <para>
/// <b>A test that waits for the transport runs on <see cref="DedicatedThread.RunAsync"/>.</b> Two things here
/// only finish on a thread-pool worker: a hanging handler resuming from <c>Task.Delay</c> when its token
/// fires, and a response body, which the engine pumps from the <c>Task.Run</c> loop inside
/// <c>FetchBodyStream</c>. Blocking a pool worker to wait for one is the resource inversion described
/// on <see cref="DedicatedThread.RunAsync"/> — a saturated pool injects workers at roughly one per 500 ms —
/// and it is why every window in this class is now <see cref="TransportSignalCeiling"/>, a bound only a
/// genuine failure can reach, rather than the five and ten second intervals a loaded runner could lose
/// (sebastienros/jint#3213). Tests whose promise settles at the response headers wait for nothing and stay
/// where they are.
/// </para>
/// </remarks>
public class WebApiFetchTests
{
    /// <summary>
    /// How long a test will wait for the transport: a request settling, a body arriving, a cancelled request
    /// seeing its token. The claim is always that it happens at all, never how quickly.
    /// </summary>
    private static readonly TimeSpan TransportSignalCeiling = TestBudgets.WedgeCeiling;

    /// <summary>
    /// A handler that answers immediately or hangs until its token is cancelled, and remembers which.
    /// </summary>
    private sealed class StubHandler : HttpMessageHandler
    {
        internal List<string> Urls { get; } = new();

        internal bool WasCalled
        {
            get
            {
                lock (Urls)
                {
                    return Urls.Count > 0;
                }
            }
        }

        internal bool Hang { get; init; }

        internal Func<string, HttpResponseMessage> Responder { get; init; } =
            static _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok") };

        /// <summary>Set when the handler saw its cancellation token fire — the proof an abort reached the socket.</summary>
        internal ManualResetEventSlim Cancelled { get; } = new(false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (Urls)
            {
                Urls.Add(request.RequestUri!.ToString());
            }

            if (!Hang)
            {
                return Responder(request.RequestUri!.ToString());
            }

            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Cancelled.Set();
                throw;
            }

            return Responder(request.RequestUri!.ToString());
        }
    }

    private static Engine WebEngine(HttpMessageHandler handler, Action<Options.FetchOptions>? configure = null, Action<Options>? extra = null)
    {
        return new Engine(options =>
        {
            options.Constraints.PromiseTimeout = TransportSignalCeiling;
            options.UseWebApis(WebApiFeatures.Timers).UseFetch(fetch =>
            {
                fetch.HttpClient = new HttpClient(handler);
                configure?.Invoke(fetch);
            });

            extra?.Invoke(options);
        });
    }

    [Test]
    public void ADefaultEngineAndAUseWebApisEngineHaveNoFetch()
    {
        new Engine().Evaluate("typeof fetch").AsString().Should().Be("undefined");
        new Engine(options => options.UseWebApis()).Evaluate("typeof fetch").AsString().Should().Be("undefined");
        new Engine(options => options.UseWebApis(WebApiFeatures.Default)).Evaluate("'fetch' in globalThis").AsBoolean().Should().BeFalse();

        // UseFetch is the only call that grants it.
        new Engine(options => options.UseFetch()).Evaluate("typeof fetch").AsString().Should().Be("function");
    }

    [Test]
    public void TheFetchGlobalCarriesTheAttributesWebIdlAsksFor()
    {
        var engine = new Engine(options => options.UseFetch());

        // https://webidl.spec.whatwg.org/#es-operations — a global operation is a writable, enumerable,
        // configurable data property, unlike an interface object.
        var descriptor = engine.Evaluate("Object.getOwnPropertyDescriptor(globalThis, 'fetch')").AsObject();
        descriptor.Get("writable").AsBoolean().Should().BeTrue();
        descriptor.Get("enumerable").AsBoolean().Should().BeTrue();
        descriptor.Get("configurable").AsBoolean().Should().BeTrue();

        engine.Evaluate("fetch.length").AsNumber().Should().Be(1);
        engine.Evaluate("fetch.name").AsString().Should().Be("fetch");

        // ... and never inside a shadow realm.
        engine.Evaluate("new ShadowRealm().evaluate('typeof fetch')").AsString().Should().Be("undefined");
    }

    [Test]
    public void RefusesASchemeTheHostDidNotAllow()
    {
        var handler = new StubHandler();
        var engine = WebEngine(handler, f => f.AllowedSchemes.Remove("http"));

        engine.Evaluate("fetch('http://example.org/').then(() => 'resolved', e => e.constructor.name + ': ' + e.message)")
            .UnwrapIfPromise(TransportSignalCeiling).AsString().Should().Be("TypeError: Failed to fetch");

        // Refused before a socket was opened.
        handler.Urls.Should().BeEmpty();

        // https is still allowed.
        engine.Evaluate("fetch('https://example.org/').then(r => r.status)").UnwrapIfPromise(TransportSignalCeiling).AsNumber().Should().Be(200);
    }

    [Test]
    public void RefusesAUrlTheHostFilterRejects()
    {
        var handler = new StubHandler();
        var engine = WebEngine(handler, f => f.UrlFilter = uri => uri.Host.EndsWith(".example.org", StringComparison.OrdinalIgnoreCase));

        engine.Evaluate("fetch('https://169.254.169.254/latest/meta-data/').then(() => 'resolved', e => e.message)")
            .UnwrapIfPromise(TransportSignalCeiling).AsString().Should().Be("Failed to fetch");

        handler.Urls.Should().BeEmpty();

        engine.Evaluate("fetch('https://api.example.org/').then(r => r.status)").UnwrapIfPromise(TransportSignalCeiling).AsNumber().Should().Be(200);
    }

    [Test]
    public void ReRunsTheFilterOnEveryRedirectHop()
    {
        // The SSRF shape: the first URL passes the filter and the server answers with a redirect to a URL
        // that does not. An HttpClient following redirects itself would have reached it.
        var handler = new StubHandler
        {
            Responder = url =>
            {
                var response = new HttpResponseMessage(HttpStatusCode.Found);
                response.Headers.TryAddWithoutValidation("location", "http://169.254.169.254/latest/meta-data/");
                return response;
            },
        };

        var seen = new List<string>();
        var engine = WebEngine(handler, f => f.UrlFilter = uri =>
        {
            lock (seen)
            {
                seen.Add(uri.ToString());
            }

            return uri.Host.EndsWith(".example.org", StringComparison.OrdinalIgnoreCase);
        });

        engine.Evaluate("fetch('https://api.example.org/a').then(() => 'resolved', e => e.constructor.name + ': ' + e.message)")
            .UnwrapIfPromise(TransportSignalCeiling).AsString().Should().Be("TypeError: Failed to fetch");

        // The filter saw both hops, and only the first reached the transport.
        seen.Should().Equal("https://api.example.org/a", "http://169.254.169.254/latest/meta-data/");
        handler.Urls.Should().Equal("https://api.example.org/a");
    }

    [Test]
    public void CapsTheResponseBodyWhenContentLengthDeclaresIt()
    {
        var handler = new StubHandler
        {
            Responder = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(new string('x', 4096)) },
        };

        var engine = WebEngine(handler, f => f.MaxResponseBytes = 1024);

        engine.Evaluate("fetch('https://example.org/').then(() => 'resolved', e => e.constructor.name + '|' + e.message)")
            .UnwrapIfPromise(TransportSignalCeiling).AsString().Should()
            .Be("TypeError|Failed to fetch: The response body exceeded the 1024 byte limit set by Options.WebApi.Fetch.MaxResponseBytes.");
    }

    [Test]
    public Task CapsTheResponseBodyWithoutAContentLengthWhileItStreams() => DedicatedThread.RunAsync(() =>
    {
        // A server that lies about the length, or uses chunked encoding, is caught by the running total
        // rather than by the declared one.
        //
        // Where that failure surfaces changed when response bodies became streams: the fetch promise
        // resolves as soon as the headers are in — which is what the standard prescribes and what a browser
        // does — so a cap that is only broken later can no longer reject it. It errors the body stream
        // instead, and every consumer of that body reports it. The connection is still dropped at the chunk
        // that crossed the line, so what the cap actually bounds is unchanged.
        var handler = new StubHandler
        {
            Responder = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new UnknownLengthContent(4096) },
        };

        var engine = WebEngine(handler, f => f.MaxResponseBytes = 1024);

        engine.Evaluate("fetch('https://example.org/').then(r => r.text()).then(() => 'resolved', e => e.constructor.name + '|' + e.message)")
            .UnwrapIfPromise(TransportSignalCeiling).AsString().Should().Be("TypeError|Failed to fetch: The response body exceeded the 1024 byte limit set by Options.WebApi.Fetch.MaxResponseBytes.");
    });

    [Test]
    public Task TheCapReachesAConsumerThatReadsTheStreamItself() => DedicatedThread.RunAsync(() =>
    {
        // The same failure through the other door: a script draining response.body chunk by chunk sees the
        // reader's promise reject rather than a body mixin method's.
        var handler = new StubHandler
        {
            Responder = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new UnknownLengthContent(4096) },
        };

        var engine = WebEngine(handler, f => f.MaxResponseBytes = 1024);

        engine.Evaluate(@"(async () => {
                const r = await fetch('https://example.org/');
                const reader = r.body.getReader();
                let seen = 0;
                try
                {
                    while (true) {
                        const { done, value } = await reader.read();
                        if (done) return 'closed after ' + seen;
                        seen += value.length;
                    }
                }
                catch (e) { return e.constructor.name + ' after ' + seen; }
            })()")
            // How many bytes arrived first depends on how the transport chunked them; that the read ends in
            // a TypeError rather than in a close is the pin.
            .UnwrapIfPromise(TransportSignalCeiling).AsString().Should().StartWith("TypeError after ");
    });

    /// <summary>
    /// Content that streams its bytes and refuses to say how many there are, which is what a chunked
    /// response looks like.
    /// </summary>
    private sealed class UnknownLengthContent : HttpContent
    {
        private readonly int _length;

        internal UnknownLengthContent(int length) => _length = length;

        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context)
            => stream.WriteAsync(new byte[_length], 0, _length);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    [Test]
    public Task ABodyUnderTheCapIsReadInFull() => DedicatedThread.RunAsync(() =>
    {
        var handler = new StubHandler
        {
            Responder = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(new string('x', 1024)) },
        };

        var engine = WebEngine(handler, f => f.MaxResponseBytes = 1024);
        engine.Evaluate("fetch('https://example.org/').then(r => r.text()).then(t => t.length)")
            .UnwrapIfPromise(TransportSignalCeiling).AsNumber().Should().Be(1024);
    });

    [Test]
    public Task AnAbortMidFlightRejectsWithTheReasonAndCancelsTheRequest() => DedicatedThread.RunAsync(() =>
    {
        var handler = new StubHandler { Hang = true };
        var engine = WebEngine(handler);

        var outcome = engine.Evaluate(@"(() => {
                const c = new AbortController();
                setTimeout(() => c.abort('stop'), 0);
                return fetch('https://example.org/', { signal: c.signal }).then(() => 'resolved', e => e);
            })()").UnwrapIfPromise(TransportSignalCeiling);

        outcome.AsString().Should().Be("stop");

        // The abort reached the socket, not just the promise.
        handler.Cancelled.Wait(TransportSignalCeiling).Should().BeTrue("aborting a fetch must cancel the request in flight, not merely reject the promise");
    });

    [Test]
    public Task ADeadlineRejectsWithATimeoutErrorDomException() => DedicatedThread.RunAsync(() =>
    {
        var handler = new StubHandler { Hang = true };
        var engine = WebEngine(handler, f => f.Timeout = TimeSpan.FromMilliseconds(50));

        // The deadline starts before the handler is called, so on a busy machine it can pass first. Such a request was never in
        // flight and shows only half of this, so another one is sent.
        var waited = Stopwatch.StartNew();
        do
        {
            engine.Evaluate("fetch('https://example.org/').then(() => 'resolved', e => e.name + '|' + (e instanceof Error))")
                .UnwrapIfPromise(TransportSignalCeiling).AsString().Should().Be("TimeoutError|true");
        }
        while (!handler.WasCalled && waited.Elapsed < TransportSignalCeiling);

        handler.WasCalled.Should().BeTrue("one of the requests has to be in flight when its deadline passes");
        handler.Cancelled.Wait(TransportSignalCeiling).Should().BeTrue("the deadline must reach the request in flight, not merely reject the promise");
    });

    [Test]
    public void RefusesMoreConcurrentRequestsThanTheHostAllows()
    {
        var handler = new StubHandler { Hang = true };

        // The deadline runs before the handler is called, so a short one can pass first on a busy machine. The two
        // requests in flight end when the engine is disposed.
        using var engine = WebEngine(handler, f =>
        {
            f.MaxConcurrentRequests = 2;
            f.Timeout = TransportSignalCeiling;
        });

        // Three at once: the third is refused rather than queued.
        engine.Execute("var outcome; fetch('https://example.org/1'); fetch('https://example.org/2'); fetch('https://example.org/3').then(() => outcome = 'resolved', e => outcome = e.message);");
        engine.Tasks.ProcessTasks();

        engine.Evaluate("outcome").AsString().Should()
            .Be("Failed to fetch: the engine already has 2 requests in flight, which is its Options.WebApi.Fetch.MaxConcurrentRequests limit.");

        lock (handler.Urls)
        {
            handler.Urls.Should().Equal("https://example.org/1", "https://example.org/2");
        }
    }

    [Test]
    public void ASlotIsFreedWhenARequestSettles()
    {
        var handler = new StubHandler();
        var engine = WebEngine(handler, f => f.MaxConcurrentRequests = 1);

        for (var i = 0; i < 3; i++)
        {
            engine.Evaluate($"fetch('https://example.org/{i}').then(r => r.status)").UnwrapIfPromise(TransportSignalCeiling).AsNumber().Should().Be(200);
        }

        handler.Urls.Should().HaveCount(3);
    }

    [Test]
    public Task ARestoreCancelsTheRequestAndTheOldPromiseNeverSettles() => DedicatedThread.RunAsync(() =>
    {
        var handler = new StubHandler { Hang = true };
        var settled = 0;

        var engine = WebEngine(handler, extra: options => options.Configure(e =>
            e.SetValue("record", new Action(() => Interlocked.Increment(ref settled)))));

        var snapshot = engine.Advanced.CaptureGlobalSnapshot();
        engine.Execute("fetch('https://example.org/').then(record, record);");

        engine.Advanced.RestoreGlobalSnapshot(snapshot);

        // The socket is let go at once...
        handler.Cancelled.Wait(TransportSignalCeiling).Should().BeTrue("a restore must cancel the request in flight rather than leave the socket held");

        // ... and nothing from the ended cycle ever settles into the restored engine.
        for (var i = 0; i < 20; i++)
        {
            engine.Tasks.ProcessTasks();
            Thread.Sleep(5);
        }

        Volatile.Read(ref settled).Should().Be(0);

        // The engine is perfectly usable afterwards.
        engine.Evaluate("typeof fetch").AsString().Should().Be("function");
    });

    /// <summary>
    /// What a host's own <c>HttpClient</c> — or the <c>DelegatingHandler</c> in front of it — sees of a
    /// request the engine composed.
    /// </summary>
    [Test]
    public void AHostsHandlerSeesTheStandardsAcceptAndABodilessRequestsContentHeaders()
    {
        var handler = new RecordingHandler();
        var engine = WebEngine(handler);

        engine.Evaluate("fetch('https://example.org/a', { headers: { 'Content-Language': 'en-US' } }).then(r => r.status)")
            .UnwrapIfPromise(TransportSignalCeiling).AsNumber().Should().Be(200);

        var request = handler.Requests.Should().ContainSingle().Subject;

        // https://fetch.spec.whatwg.org/#concept-fetch step 12 — appended by the engine, not by the script,
        // and not by HttpClient either: SocketsHttpHandler adds no Accept of its own.
        request.Accept.Should().Be("*/*");

        // The Fetch header list is one list; the BCL's is two, and Content-Language lives in the half that
        // belongs to the content — so a request with no body is given an empty one to carry it. A handler
        // that reads Content on a GET will find it, and it reads as the zero bytes it is.
        request.HasContent.Should().BeTrue();
        request.ContentLanguage.Should().Be("en-US");

        // No length, because the standard appends Content-Length only for a body or for a bodiless POST or
        // PUT — this is what decides the framing HttpClient writes.
        request.ContentLength.Should().BeNull();
    }

    private sealed record RecordedRequest(string? Accept, string? ContentLanguage, bool HasContent, long? ContentLength);

    /// <summary>
    /// Records the few facts about a request that outlive it — the message and its content are disposed as
    /// soon as the transport has its answer.
    /// </summary>
    private sealed class RecordingHandler : HttpMessageHandler
    {
        internal List<RecordedRequest> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(new RecordedRequest(
                First(request.Headers, "accept"),
                request.Content is { } content ? First(content.Headers, "content-language") : null,
                request.Content is not null,
                request.Content?.Headers.ContentLength));

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok") });
        }

        /// <remarks>
        /// Through <c>NonValidated</c>, which answers the bytes that will go out rather than
        /// <see cref="HttpClient"/>'s re-serialization of its parsed form.
        /// </remarks>
        private static string? First(System.Net.Http.Headers.HttpHeaders headers, string name)
            => headers.NonValidated.TryGetValues(name, out var values) ? values.ToString() : null;
    }

    [Test]
    public Task AnEngineCancellationSettlesNothingAtAll() => DedicatedThread.RunAsync(() =>
    {
        // A constraint that became a promise rejection would no longer bound anything: script would observe
        // an ordinary failed fetch and carry on.
        var handler = new StubHandler { Hang = true };
        using var cancellation = new CancellationTokenSource();
        var settled = 0;

        var engine = WebEngine(
            handler,
            extra: options => options
                .ObserveCancellation(cancellation.Token)
                .Configure(e => e.SetValue("record", new Action(() => Interlocked.Increment(ref settled)))));

        engine.Execute("fetch('https://example.org/').then(record, record);");

        cancellation.Cancel();
        handler.Cancelled.Wait(TransportSignalCeiling).Should().BeTrue("an engine cancellation must reach the request in flight");

        for (var i = 0; i < 20; i++)
        {
            engine.Tasks.ProcessTasks();
            Thread.Sleep(5);
        }

        Volatile.Read(ref settled).Should().Be(0);
    });

    /// <summary>
    /// The token handed to an <c>*Async</c> call reaches a fetch that call started, and keeps reaching it after
    /// the call has returned — with nothing registered on the options. Cancelled, the request is abandoned and
    /// settles nothing, exactly as it is for an engine cancellation.
    /// </summary>
    [Test]
    public async Task TheCallsTokenReachesAFetchThatOutlivesTheCall()
    {
        var handler = new StubHandler { Hang = true };
        using var request = new CancellationTokenSource();
        var settled = 0;

        // No deadline of either kind, so the token is the only thing that can ever cancel the request.
        var engine = WebEngine(
            handler,
            fetch =>
            {
                fetch.Timeout = Timeout.InfiniteTimeSpan;
                fetch.HttpClient!.Timeout = Timeout.InfiniteTimeSpan;
            },
            extra: options => options.Configure(e => e.SetValue("record", new Action(() => Interlocked.Increment(ref settled)))));

        (await engine.EvaluateAsync("fetch('https://example.org/').then(record, record); 'started'", cancellationToken: request.Token))
            .AsString().Should().Be("started");

        await DedicatedThread.RunAsync(() =>
        {
            request.Cancel();
            handler.Cancelled.Wait(TransportSignalCeiling).Should().BeTrue("the call's token must reach the request it started");

            for (var i = 0; i < 20; i++)
            {
                engine.Tasks.ProcessTasks();
                Thread.Sleep(5);
            }
        });

        Volatile.Read(ref settled).Should().Be(0);
    }

    [Test]
    public Task CompletesUnderABlockingUnwrap() => DedicatedThread.RunAsync(() =>
    {
        var handler = new StubHandler();
        var engine = WebEngine(handler);

        engine.Evaluate("(async () => { const r = await fetch('https://example.org/'); return await r.text(); })()")
            .UnwrapIfPromise(TransportSignalCeiling).AsString().Should().Be("ok");
    });

    [Test]
    public async Task CompletesUnderEvaluateAsync()
    {
        var handler = new StubHandler();
        var engine = WebEngine(handler);

        var result = await engine.EvaluateAsync("(async () => { const r = await fetch('https://example.org/'); return await r.text(); })()");
        result.AsString().Should().Be("ok");
    }

    [Test]
    public Task CompletesUnderAHostProcessTasksLoop() => DedicatedThread.RunAsync(() =>
    {
        // The shape a game loop or a message pump uses: every turn provably runs on the host's own thread,
        // and nothing here ever blocks on the engine.
        var handler = new StubHandler();
        var engine = WebEngine(handler);

        engine.Execute("var text, done = false; fetch('https://example.org/').then(r => r.text()).then(t => { text = t; done = true; });");

        // The loop turns until the body has arrived. Its bound is a ceiling rather than a budget: the body is
        // delivered by a pool worker, so how many turns that takes is the runner's business and not the
        // claim — which is that a host driving nothing but ProcessTasks eventually sees the text.
        var deadline = DateTime.UtcNow + TransportSignalCeiling;
        while (DateTime.UtcNow < deadline && !engine.Evaluate("done").AsBoolean())
        {
            engine.Tasks.ProcessTasks();
            Thread.Sleep(5);
        }

        engine.Evaluate("text").AsString().Should().Be("ok");
    });

    [Test]
    public void TheHostReadsTheClrExceptionBehindAFailure()
    {
        // The script sees only "Failed to fetch"; the host gets the real cause off the error value.
        var handler = new ThrowingHandler();
        var engine = WebEngine(handler);

        engine.Execute("var error; fetch('https://example.org/').then(() => {}, e => error = e);");
        engine.Tasks.ProcessTasks();

        var error = engine.Evaluate("error");
        error.AsObject().Get("message").AsString().Should().Be("Failed to fetch");

        JintException.TryGetClrException(new JavaScriptException(error), out var clrException).Should().BeTrue();
        clrException!.ToString().Should().Contain("no such host is known");
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new HttpRequestException("no such host is known");
    }

    [Test]
    public void TheHostClientFactoryWinsAndSeesTheEngine()
    {
        var byFactory = new StubHandler { Responder = _ => new HttpResponseMessage(HttpStatusCode.Accepted) };
        var byProperty = new StubHandler();
        var seen = new List<object?>();

        var engine = new Engine(options => options
            .UseFetch(fetch =>
            {
                fetch.HttpClient = new HttpClient(byProperty);
                fetch.HttpClientFactory = e =>
                {
                    // Called on the engine thread, so per-request host state is reachable.
                    seen.Add(e.HostDefined);
                    return new HttpClient(byFactory);
                };
            }));

        engine.HostDefined = "tenant-a";
        engine.Evaluate("fetch('https://example.org/').then(r => r.status)").UnwrapIfPromise(TransportSignalCeiling).AsNumber().Should().Be(202);

        seen.Should().Equal("tenant-a");
        byProperty.Urls.Should().BeEmpty();
    }

    [Test]
    public void SeveralEnginesFromOneOptionsInstanceCountTheirRequestsSeparately()
    {
        var handler = new StubHandler { Hang = true };
        var options = new Options().UseFetch(fetch =>
        {
            fetch.HttpClient = new HttpClient(handler);
            fetch.MaxConcurrentRequests = 1;
            fetch.Timeout = TransportSignalCeiling;
        });

        // The requests in flight end when their engines are disposed.
        using var first = new Engine(options);
        using var second = new Engine(options);

        first.Execute("fetch('https://example.org/1');");
        second.Execute("var outcome; fetch('https://example.org/2').then(() => outcome = 'resolved', e => outcome = e.name);");
        second.Tasks.ProcessTasks();

        // The second engine's request was not refused by the first engine's slot being taken.
        second.Evaluate("typeof outcome").AsString().Should().Be("undefined");

        lock (handler.Urls)
        {
            handler.Urls.Should().HaveCount(2);
        }
    }
}
#endif
