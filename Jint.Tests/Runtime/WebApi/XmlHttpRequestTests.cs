#if NET8_0_OR_GREATER
#nullable enable

using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Jint.Tests.Runtime.WebApi;

/// <summary>
/// <c>XMLHttpRequest</c> against https://xhr.spec.whatwg.org/, driven by a stub
/// <see cref="HttpMessageHandler"/> so that nothing here touches a network.
/// </summary>
/// <remarks>
/// <para>
/// An asynchronous request delivers through event-loop jobs queued from a thread-pool continuation, so those
/// tests pump until they see what they are waiting for rather than asserting straight after <c>Execute</c>.
/// A synchronous one does not: <c>send()</c> has finished before it returns, which is what the sync tests
/// assert without pumping anything at all.
/// </para>
/// <para>
/// Every test that waits hands its body to <see cref="DedicatedThread.RunAsync"/>, so the wait is not itself
/// holding the pool worker the transport needs (sebastienros/jint#3213), and the window is
/// <see cref="TransportSignalCeiling"/> — a bound only a genuine failure to deliver can reach.
/// </para>
/// </remarks>
public class XmlHttpRequestTests
{
    private const string Url = "https://example.org/a";

    /// <summary>
    /// How long a test will wait for a job queued from the transport's own continuation. What is asserted is
    /// always what the request produced, never how long it took.
    /// </summary>
    private static readonly TimeSpan TransportSignalCeiling = TimeSpan.FromMinutes(2);

    /// <summary>
    /// A clock that only moves when a test moves it, so an asynchronous request's <c>timeout</c> comes due when
    /// the test says and not when a slow machine gets there first.
    /// </summary>
    private sealed class ManualClock : TimeProvider
    {
        private long _timestamp;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Volatile.Read(ref _timestamp);

        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(Volatile.Read(ref _timestamp));

        internal void Advance(long milliseconds) => Volatile.Write(ref _timestamp, Volatile.Read(ref _timestamp) + (milliseconds * TimeSpan.TicksPerMillisecond));
    }

    /// <summary>
    /// What one request looked like when the transport sent it — a snapshot rather than the
    /// <see cref="HttpRequestMessage"/>, because <see cref="HttpClient"/> re-serializes a parsed header on
    /// its way to the socket and the message is disposed once the response is in hand.
    /// </summary>
    private sealed record RecordedRequest(string Method, string Url, Dictionary<string, string> Headers, string? Body)
    {
        internal string? Header(string name) => Headers.TryGetValue(name, out var value) ? value : null;
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        internal List<RecordedRequest> Requests { get; } = new();

        internal Func<HttpRequestMessage, HttpResponseMessage>? Responder { get; set; }

        /// <summary>
        /// How long the transport takes to answer, waited for on the cancellation token it was handed — so a
        /// request the engine terminates while this is running fails at once rather than after the delay.
        /// </summary>
        internal TimeSpan Delay { get; set; }

        /// <summary>
        /// Set to make the transport wait for <see cref="Release"/> instead of for a duration, so a test can
        /// say when the response arrives rather than hope it arrives in time. Waited for on the cancellation
        /// token, so a terminated request still fails at once.
        /// </summary>
        internal TaskCompletionSource? Gate { get; set; }

        /// <summary>Lets a gated response through.</summary>
        internal void Release() => Gate!.TrySetResult();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Collect(headers, request.Headers);

            string? body = null;
            if (request.Content is { } content)
            {
                Collect(headers, content.Headers);

                // The bytes, decoded here rather than by ReadAsStringAsync: that overload honours the
                // Content-Type charset, and one of these tests deliberately sends a charset .NET has no
                // encoding registered for. What is being asserted is the bytes the engine produced.
                var bytes = await content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
                body = System.Text.Encoding.UTF8.GetString(bytes);
            }

            Requests.Add(new RecordedRequest(request.Method.Method, request.RequestUri!.ToString(), headers, body));

            if (Gate is { } gate)
            {
                await gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            else if (Delay > TimeSpan.Zero)
            {
                await Task.Delay(Delay, cancellationToken).ConfigureAwait(false);
            }

            return Responder is { } responder
                ? responder(request)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok") };
        }

        internal string? Header(string name) => Requests[0].Header(name);

        private static void Collect(Dictionary<string, string> headers, System.Net.Http.Headers.HttpHeaders source)
        {
            foreach (var header in source.NonValidated)
            {
                headers[header.Key] = header.Value.ToString();
            }
        }
    }

    /// <summary>
    /// An engine with the interface and a network grant, which is the ordinary shape: a host
    /// <see cref="HttpClient"/> is one of the two things that grant it.
    /// </summary>
    private static Engine XhrEngine(HttpMessageHandler handler, Action<Options.FetchOptions>? configure = null, TimeProvider? clock = null)
    {
        return new Engine(options =>
        {
            options.UseXmlHttpRequest(fetch =>
            {
                fetch.HttpClient = new HttpClient(handler);
                configure?.Invoke(fetch);
            });

            if (clock is not null)
            {
                options.WebApi.Timers.TimeProvider = clock;
            }
        });
    }

    private static void Pump(Engine engine, Func<bool> until, string expectation)
    {
        var deadline = DateTime.UtcNow + TransportSignalCeiling;
        while (DateTime.UtcNow < deadline)
        {
            engine.Tasks.ProcessTasks();
            if (until())
            {
                return;
            }

            Thread.Sleep(2);
        }

        throw new TimeoutException($"Timed out waiting for {expectation}. The log holds: {engine.Evaluate("JSON.stringify(log)").AsString()}");
    }

    private static void PumpUntilDone(Engine engine)
        => Pump(engine, () => engine.Evaluate("xhr.readyState").AsNumber() == 4, "the request to reach DONE");

    // ---------------------------------------------------------------- the interface

    [Test]
    public void IsAbsentUnlessTheFeatureIsNamed()
    {
        var engine = new Engine(options => options.UseWebApis());

        engine.Evaluate("typeof XMLHttpRequest").AsString().Should().Be("undefined");
        engine.Evaluate("typeof XMLHttpRequestUpload").AsString().Should().Be("undefined");
        engine.Evaluate("typeof XMLHttpRequestEventTarget").AsString().Should().Be("undefined");

        // ProgressEvent is not one of them any more: FileReader fires one too, so it arrives with
        // WebApiFeatures.Files, which WebApiFeatures.Default includes. Whichever feature brings the first
        // interface that fires one installs it, and the install is non-clobbering, so an engine with both
        // gets the one interface object.
        engine.Evaluate("typeof ProgressEvent").AsString().Should().Be("function");
    }

    /// <summary>
    /// The closure brings the fetch object model, and deliberately not <c>fetch</c> — installing an interface
    /// is not granting the network.
    /// </summary>
    [Test]
    public void BringsTheFetchObjectModelAndNotFetchItself()
    {
        var engine = new Engine(options => options.UseXmlHttpRequest());

        engine.Evaluate("typeof XMLHttpRequest").AsString().Should().Be("function");
        engine.Evaluate("typeof Headers").AsString().Should().Be("function");
        engine.Evaluate("typeof Request").AsString().Should().Be("function");
        engine.Evaluate("typeof Response").AsString().Should().Be("function");
        engine.Evaluate("typeof Blob").AsString().Should().Be("function");
        engine.Evaluate("typeof fetch").AsString().Should().Be("undefined");
    }

    /// <summary>
    /// https://xhr.spec.whatwg.org/#interface-xmlhttprequest — the prototype chain and the constants both
    /// interface objects carry.
    /// </summary>
    [Test]
    public void HasTheSpecifiedPrototypeChainAndConstants()
    {
        var engine = new Engine(options => options.UseXmlHttpRequest());

        engine.Evaluate("Object.getPrototypeOf(XMLHttpRequest) === XMLHttpRequestEventTarget").AsBoolean().Should().BeTrue();
        engine.Evaluate("Object.getPrototypeOf(XMLHttpRequestEventTarget) === EventTarget").AsBoolean().Should().BeTrue();
        engine.Evaluate("Object.getPrototypeOf(XMLHttpRequestUpload) === XMLHttpRequestEventTarget").AsBoolean().Should().BeTrue();
        engine.Evaluate("new XMLHttpRequest() instanceof EventTarget").AsBoolean().Should().BeTrue();
        engine.Evaluate("new XMLHttpRequest().upload instanceof XMLHttpRequestUpload").AsBoolean().Should().BeTrue();

        engine.Evaluate("[XMLHttpRequest.UNSENT, XMLHttpRequest.OPENED, XMLHttpRequest.HEADERS_RECEIVED, XMLHttpRequest.LOADING, XMLHttpRequest.DONE].join()")
            .AsString().Should().Be("0,1,2,3,4");
        engine.Evaluate("XMLHttpRequest.prototype.DONE").AsNumber().Should().Be(4);
    }

    /// <summary>
    /// Neither <c>XMLHttpRequestEventTarget</c> nor <c>XMLHttpRequestUpload</c> declares a constructor
    /// operation — https://webidl.spec.whatwg.org/#es-interface-call.
    /// </summary>
    [Test]
    public void TheTwoInterfacesWithoutAConstructorRefuseToConstruct()
    {
        var engine = new Engine(options => options.UseXmlHttpRequest());

        engine.Evaluate("(() => { try { new XMLHttpRequestEventTarget(); } catch (e) { return e.constructor.name; } })()")
            .AsString().Should().Be("TypeError");
        engine.Evaluate("(() => { try { new XMLHttpRequestUpload(); } catch (e) { return e.constructor.name; } })()")
            .AsString().Should().Be("TypeError");
    }

    // ---------------------------------------------------------------- the grant

    /// <summary>
    /// The flag alone installs the interface and grants nothing: an asynchronous <c>send()</c> fails the way
    /// a blocked <c>fetch</c> does, as a network error reported through the <c>error</c> event.
    /// </summary>
    [Test]
    public void WithoutANetworkGrantAnAsynchronousSendReportsANetworkError()
    {
        var engine = new Engine(options => options.UseXmlHttpRequest());

        engine.Execute($@"
            var log = [];
            var xhr = new XMLHttpRequest();
            for (const t of ['error', 'load', 'loadend']) xhr.addEventListener(t, e => log.push(e.type));
            xhr.open('GET', '{Url}');
            xhr.send();");

        Pump(engine, () => engine.Evaluate("log.length").AsNumber() >= 2, "the error and loadend events");
        engine.Evaluate("log.join()").AsString().Should().Be("error,loadend");
        engine.Evaluate("xhr.readyState").AsNumber().Should().Be(4);
        engine.Evaluate("xhr.status").AsNumber().Should().Be(0);
    }

    /// <summary>
    /// The synchronous half of the same rule: the request error steps throw for a synchronous request, so
    /// <c>send()</c> answers with a <c>NetworkError</c> <c>DOMException</c> the caller can catch.
    /// </summary>
    [Test]
    public void WithoutANetworkGrantASynchronousSendThrowsANetworkError()
    {
        var engine = new Engine(options => options.UseXmlHttpRequest());

        engine.Evaluate($@"(() => {{
            const xhr = new XMLHttpRequest();
            xhr.open('GET', '{Url}', false);
            try {{ xhr.send(); }} catch (e) {{ return e.name + ':' + (e instanceof DOMException); }}
            return 'no throw';
        }})()").AsString().Should().Be("NetworkError:true");
    }

    /// <summary>
    /// <see cref="WebApiFeatures.Fetch"/> is the other grant, and it is enough on its own — no host
    /// <c>HttpClient</c> needed for the interface to be willing to try.
    /// </summary>
    [Test]
    public void TheFetchFlagIsAlsoTheGrant()
    {
        var handler = new StubHandler();
        var engine = new Engine(options => options
            .UseFetch(fetch => fetch.HttpClient = new HttpClient(handler))
            .UseXmlHttpRequest());

        engine.Execute($"var log = []; var xhr = new XMLHttpRequest(); xhr.open('GET', '{Url}'); xhr.send();");
        PumpUntilDone(engine);

        engine.Evaluate("xhr.status").AsNumber().Should().Be(200);
    }

    // ---------------------------------------------------------------- open()

    /// <summary>
    /// https://xhr.spec.whatwg.org/#dom-xmlhttprequest-open steps 2 and 3 — a grammar error and a refusal,
    /// reported as two different <c>DOMException</c>s.
    /// </summary>
    [Test]
    public void OpenRefusesABadMethodAndAForbiddenOne()
    {
        var engine = new Engine(options => options.UseXmlHttpRequest());

        engine.Evaluate($"(() => {{ try {{ new XMLHttpRequest().open('G E T', '{Url}'); }} catch (e) {{ return e.name; }} }})()")
            .AsString().Should().Be("SyntaxError");
        engine.Evaluate($"(() => {{ try {{ new XMLHttpRequest().open('CONNECT', '{Url}'); }} catch (e) {{ return e.name; }} }})()")
            .AsString().Should().Be("SecurityError");
        engine.Evaluate($"(() => {{ try {{ new XMLHttpRequest().open('TRACE', '{Url}'); }} catch (e) {{ return e.name; }} }})()")
            .AsString().Should().Be("SecurityError");
    }

    /// <summary>
    /// https://fetch.spec.whatwg.org/#concept-method-normalize — six methods are case-corrected and no
    /// others, so <c>patch</c> stays lowercase exactly as it does in a browser.
    /// </summary>
    [Test]
    public void OpenNormalizesTheSixMethodsAndNoOthers()
    {
        var handler = new StubHandler();
        var engine = XhrEngine(handler);

        engine.Execute($"var log = []; var xhr = new XMLHttpRequest(); xhr.open('post', '{Url}'); xhr.send('x');");
        PumpUntilDone(engine);
        handler.Requests[0].Method.Should().Be("POST");

        engine.Execute($"xhr = new XMLHttpRequest(); xhr.open('patch', '{Url}'); xhr.send('x');");
        PumpUntilDone(engine);
        handler.Requests[1].Method.Should().Be("patch");
    }

    /// <summary>
    /// A relative URL needs an API base URL, which an engine has only when the host set
    /// <c>Options.WebApi.Fetch.BaseUrl</c>; without one it is the specification's parse failure.
    /// </summary>
    [Test]
    public void ARelativeUrlNeedsTheApiBaseUrl()
    {
        var handler = new StubHandler();

        XhrEngine(handler).Evaluate("(() => { try { new XMLHttpRequest().open('GET', '/a'); } catch (e) { return e.name; } return 'parsed'; })()")
            .AsString().Should().Be("SyntaxError");

        var engine = XhrEngine(handler, fetch => fetch.BaseUrl = new Uri("https://example.org/base/"));
        engine.Execute("var log = []; var xhr = new XMLHttpRequest(); xhr.open('GET', 'sub/a'); xhr.send();");
        PumpUntilDone(engine);

        handler.Requests[0].Url.Should().Be("https://example.org/base/sub/a");
    }

    // ---------------------------------------------------------------- setRequestHeader()

    /// <summary>
    /// https://xhr.spec.whatwg.org/#dom-xmlhttprequest-setrequestheader step 6: a repeated name is
    /// <i>combined</i> rather than appended, so one header goes on the wire.
    /// </summary>
    [Test]
    public void SetRequestHeaderCombinesOnRepeat()
    {
        var handler = new StubHandler();
        var engine = XhrEngine(handler);

        engine.Execute($@"
            var log = [];
            var xhr = new XMLHttpRequest();
            xhr.open('GET', '{Url}');
            xhr.setRequestHeader('x-a', '1');
            xhr.setRequestHeader('X-A', '2');
            xhr.send();");
        PumpUntilDone(engine);

        handler.Header("x-a").Should().Be("1, 2");
    }

    /// <summary>
    /// The state checks: <c>setRequestHeader</c> before <c>open()</c> and after <c>send()</c> are both
    /// <c>InvalidStateError</c>, and a name or value that is not one is a <c>SyntaxError</c>.
    /// </summary>
    [Test]
    public void SetRequestHeaderChecksItsStateAndItsArguments()
    {
        var engine = XhrEngine(new StubHandler());

        engine.Evaluate("(() => { try { new XMLHttpRequest().setRequestHeader('a', 'b'); } catch (e) { return e.name; } })()")
            .AsString().Should().Be("InvalidStateError");
        engine.Evaluate($"(() => {{ const x = new XMLHttpRequest(); x.open('GET', '{Url}'); try {{ x.setRequestHeader('a b', 'c'); }} catch (e) {{ return e.name; }} }})()")
            .AsString().Should().Be("SyntaxError");
    }

    // ---------------------------------------------------------------- the event sequence

    /// <summary>
    /// https://xhr.spec.whatwg.org/#the-send()-method — the whole asynchronous sequence for a request with no
    /// upload, in the order the standard fires it.
    /// </summary>
    [Test]
    public Task FiresTheSpecifiedEventSequenceForAnAsynchronousRequest() => DedicatedThread.RunAsync(() =>
    {
        var handler = new StubHandler
        {
            Responder = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("hello") },
        };

        var engine = XhrEngine(handler);
        engine.Execute($@"
            var log = [];
            var xhr = new XMLHttpRequest();
            xhr.onreadystatechange = () => log.push('rsc:' + xhr.readyState);
            for (const t of ['loadstart', 'progress', 'load', 'loadend', 'error', 'abort', 'timeout']) {{
                xhr.addEventListener(t, e => log.push(t + ':' + (e instanceof ProgressEvent)));
            }}
            xhr.open('GET', '{Url}');
            xhr.send();");

        PumpUntilDone(engine);
        Pump(engine, () => engine.Evaluate("log.indexOf('loadend:true') >= 0").AsBoolean(), "loadend");

        var log = engine.Evaluate("log.join('|')").AsString();

        // readystatechange for OPENED comes from open(), then the head, then the body, then DONE.
        log.Should().StartWith("rsc:1|loadstart:true|rsc:2|");
        log.Should().EndWith("rsc:4|load:true|loadend:true");
        log.Should().Contain("progress:true");
        log.Should().NotContain("error");
        engine.Evaluate("xhr.responseText").AsString().Should().Be("hello");
    });

    /// <summary>
    /// https://xhr.spec.whatwg.org/#handle-response-end-of-body fires <c>load</c> and <c>loadend</c> from one
    /// task, and a browser still runs a microtask checkpoint in between, because each listener returns to an
    /// empty JavaScript execution context stack —
    /// https://html.spec.whatwg.org/multipage/webappapis.html#clean-up-after-running-script. So an
    /// <c>await</c> resumed by the <c>load</c> handler runs before <c>loadend</c> is dispatched, which is
    /// what an <c>EventWatcher</c> asking for the two in order depends on (sebastienros/jint#3668).
    /// </summary>
    /// <remarks>
    /// Upstream's own XHR suites use plain handlers rather than an <c>EventWatcher</c>, which is why the
    /// divergence this pins was latent rather than red.
    /// </remarks>
    [Test]
    public Task AMicrotaskQueuedByTheLoadListenerRunsBeforeLoadend() => DedicatedThread.RunAsync(() =>
    {
        var engine = XhrEngine(new StubHandler());

        engine.Execute($@"
            var log = [];
            var xhr = new XMLHttpRequest();
            xhr.addEventListener('load', () => {{
                log.push('load');
                Promise.resolve().then(() => log.push('microtask'));
            }});
            xhr.addEventListener('loadend', () => log.push('loadend'));
            xhr.open('GET', '{Url}');
            xhr.send();");

        PumpUntilDone(engine);
        Pump(engine, () => engine.Evaluate("log.indexOf('loadend') >= 0").AsBoolean(), "loadend");

        engine.Evaluate("log.join('|')").AsString().Should().Be("load|microtask|loadend");
    });

    /// <summary>
    /// The upload object gets its own sequence, and only when it has a listener — the standard's
    /// <i>upload listener flag</i>.
    /// </summary>
    [Test]
    public Task FiresTheUploadSequenceWhenTheUploadObjectHasAListener() => DedicatedThread.RunAsync(() =>
    {
        var handler = new StubHandler();
        var engine = XhrEngine(handler);

        engine.Execute($@"
            var log = [];
            var xhr = new XMLHttpRequest();
            for (const t of ['loadstart', 'progress', 'load', 'loadend']) {{
                xhr.upload.addEventListener(t, e => log.push('up:' + t));
            }}
            xhr.open('POST', '{Url}');
            xhr.send('hello');");

        PumpUntilDone(engine);
        Pump(engine, () => engine.Evaluate("log.indexOf('up:loadend') >= 0").AsBoolean(), "the upload loadend");

        var log = engine.Evaluate("log.join('|')").AsString();
        log.Should().StartWith("up:loadstart|");
        log.Should().EndWith("up:load|up:loadend");
    });

    // ---------------------------------------------------------------- abort()

    /// <summary>
    /// https://xhr.spec.whatwg.org/#dom-xmlhttprequest-abort — the request error steps run in the caller's
    /// own stack, so the events are already in the log when <c>abort()</c> returns.
    /// </summary>
    [Test]
    public void AbortFiresItsEventsSynchronously()
    {
        var handler = new StubHandler();
        var engine = XhrEngine(handler);

        engine.Execute($@"
            var log = [];
            var xhr = new XMLHttpRequest();
            xhr.onreadystatechange = () => log.push('rsc:' + xhr.readyState);
            for (const t of ['abort', 'loadend', 'error', 'load']) xhr.addEventListener(t, () => log.push(t));
            xhr.open('GET', '{Url}');
            xhr.send();
            xhr.abort();");

        engine.Evaluate("log.join('|')").AsString().Should().Be("rsc:1|rsc:4|abort|loadend");

        // Step 3: a DONE object goes back to UNSENT, and no event says so.
        engine.Evaluate("xhr.readyState").AsNumber().Should().Be(0);
    }

    // ---------------------------------------------------------------- responses

    /// <summary>
    /// https://xhr.spec.whatwg.org/#dom-xmlhttprequest-getallresponseheaders — sorted, combined and joined
    /// with CRLF, one line per distinct name.
    /// </summary>
    [Test]
    public void GetAllResponseHeadersIsSortedAndCrlfJoined()
    {
        var handler = new StubHandler
        {
            Responder = _ =>
            {
                var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("x") };
                response.Headers.TryAddWithoutValidation("X-Zed", "1");
                response.Headers.TryAddWithoutValidation("X-Alpha", "2");
                return response;
            },
        };

        var engine = XhrEngine(handler);
        engine.Execute($"var log = []; var xhr = new XMLHttpRequest(); xhr.open('GET', '{Url}'); xhr.send();");
        PumpUntilDone(engine);

        var headers = engine.Evaluate("xhr.getAllResponseHeaders()").AsString();
        headers.Should().Contain("x-alpha: 2\r\n");
        headers.Should().Contain("x-zed: 1\r\n");
        headers.IndexOf("x-alpha", StringComparison.Ordinal).Should().BeLessThan(headers.IndexOf("x-zed", StringComparison.Ordinal));

        engine.Evaluate("xhr.getResponseHeader('X-ALPHA')").AsString().Should().Be("2");
        engine.Evaluate("xhr.getResponseHeader('x-missing')").IsNull().Should().BeTrue();
    }

    /// <summary>
    /// https://xhr.spec.whatwg.org/#dom-xmlhttprequest-response — each <c>responseType</c> and the object it
    /// answers with.
    /// </summary>
    [Test]
    public void ResponseTypeDecidesWhatResponseAnswers()
    {
        var handler = new StubHandler
        {
            Responder = _ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"a\":1}", System.Text.Encoding.UTF8, "application/json"),
            },
        };

        Read("json", "typeof xhr.response + ':' + xhr.response.a").Should().Be("object:1");
        Read("text", "xhr.response").Should().Be("{\"a\":1}");
        Read("arraybuffer", "xhr.response.constructor.name + ':' + xhr.response.byteLength").Should().Be("ArrayBuffer:7");
        Read("blob", "xhr.response.constructor.name + ':' + xhr.response.size + ':' + xhr.response.type").Should().Be("Blob:7:application/json;charset=utf-8");

        // No DocumentParser, so the document response is the specification's failure: null.
        Read("document", "String(xhr.response) + ':' + String(xhr.responseXML)").Should().Be("null:null");

        string Read(string responseType, string expression)
        {
            var engine = XhrEngine(handler);
            engine.Execute($"var log = []; var xhr = new XMLHttpRequest(); xhr.open('GET', '{Url}'); xhr.responseType = '{responseType}'; xhr.send();");
            PumpUntilDone(engine);
            return engine.Evaluate(expression).AsString();
        }
    }

    /// <summary>
    /// <c>responseText</c> and <c>responseXML</c> are readable only for the response types the standard
    /// names, and refuse the rest with an <c>InvalidStateError</c>.
    /// </summary>
    [Test]
    public void TheTwoLegacyResponseGettersRefuseTheWrongResponseType()
    {
        var engine = XhrEngine(new StubHandler());
        engine.Execute("var x = new XMLHttpRequest(); x.responseType = 'blob';");

        engine.Evaluate("(() => { try { x.responseText; } catch (e) { return e.name; } })()").AsString().Should().Be("InvalidStateError");
        engine.Evaluate("(() => { try { x.responseXML; } catch (e) { return e.name; } })()").AsString().Should().Be("InvalidStateError");
    }

    /// <summary>
    /// <c>Options.WebApi.Xhr.DocumentParser</c> is what makes <c>responseXML</c> answer anything at all; it
    /// receives the decoded body and the essence of the final MIME type. An HTML response is a document only
    /// for the <c>document</c> response type — see <see cref="AnHtmlResponseIsADocumentOnlyForTheDocumentResponseType"/>.
    /// </summary>
    [Test]
    public void TheDocumentParserHookBuildsTheDocumentResponse()
    {
        var handler = new StubHandler
        {
            Responder = _ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<p>hi</p>", System.Text.Encoding.UTF8, "text/html"),
            },
        };

        var engine = new Engine(options =>
        {
            options.UseXmlHttpRequest(fetch => fetch.HttpClient = new HttpClient(handler));
            options.WebApi.Xhr.DocumentParser = (e, text, mime) => e.Evaluate($"({{ mime: {System.Text.Json.JsonSerializer.Serialize(mime)}, text: {System.Text.Json.JsonSerializer.Serialize(text)} }})");
        });

        engine.Execute($"var log = []; var xhr = new XMLHttpRequest(); xhr.open('GET', '{Url}'); xhr.responseType = 'document'; xhr.send();");
        PumpUntilDone(engine);

        engine.Evaluate("xhr.responseXML.mime + '|' + xhr.responseXML.text").AsString().Should().Be("text/html|<p>hi</p>");

        // The object is cached, so two reads answer the same one, and both getters answer it.
        engine.Evaluate("xhr.responseXML === xhr.responseXML && xhr.response === xhr.responseXML").AsBoolean().Should().BeTrue();
    }

    /// <summary>
    /// <c>overrideMimeType</c> replaces the final MIME type, which is what the response is decoded and typed
    /// with — and it is refused once the state is LOADING or DONE.
    /// </summary>
    [Test]
    public void OverrideMimeTypeReplacesTheFinalMimeType()
    {
        var handler = new StubHandler
        {
            Responder = _ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("x", System.Text.Encoding.UTF8, "text/plain"),
            },
        };

        var engine = XhrEngine(handler);
        engine.Execute($@"
            var log = [];
            var xhr = new XMLHttpRequest();
            xhr.open('GET', '{Url}');
            xhr.overrideMimeType('application/octet-stream');
            xhr.responseType = 'blob';
            xhr.send();");
        PumpUntilDone(engine);

        engine.Evaluate("xhr.response.type").AsString().Should().Be("application/octet-stream");
        engine.Evaluate("(() => { try { xhr.overrideMimeType('text/plain'); } catch (e) { return e.name; } })()")
            .AsString().Should().Be("InvalidStateError");
    }

    // ---------------------------------------------------------------- decoding the response

    /// <summary>
    /// https://xhr.spec.whatwg.org/#text-response ends in Encoding's <i>decode</i>
    /// (https://encoding.spec.whatwg.org/#decode), whose BOM sniff overrides the charset: <c>FF FE</c> is
    /// UTF-16LE even under a label "get an encoding" does not know, where the fallback is UTF-8 — and the two
    /// bytes of the mark are consumed rather than decoded. Both getters and both text response types read it.
    /// </summary>
    [Test]
    public Task AUtf16LeByteOrderMarkOverridesAnUnknownCharset() => DedicatedThread.RunAsync(() =>
    {
        byte[] body = [0xFF, 0xFE, 0x41, 0x00, 0x42, 0x00];

        CodeUnits(body, "text/plain;charset=utf-32").Should().Be("U+0041/U+0042");
        CodeUnits(body, "text/plain;charset=utf-32", "xhr.response").Should().Be("U+0041/U+0042");
        CodeUnits(body, "text/plain;charset=utf-32", "xhr.response", responseType: "text").Should().Be("U+0041/U+0042");

        // No charset at all is the same fallback, and the sniff wins over it the same way.
        CodeUnits(body, "text/plain").Should().Be("U+0041/U+0042");
    });

    /// <summary>
    /// <c>EF BB BF</c> makes the body UTF-8 whatever the charset named, and the mark is stripped — where a
    /// <c>windows-1252</c> decode would have read it as <c>ï»¿</c> and the rest as mojibake.
    /// </summary>
    [Test]
    public Task AUtf8ByteOrderMarkOverridesALegacyCharsetAndIsStripped() => DedicatedThread.RunAsync(() =>
    {
        byte[] body = [0xEF, 0xBB, 0xBF, 0x68, 0xC3, 0xA9];

        CodeUnits(body, "text/plain;charset=windows-1252").Should().Be("U+0068/U+00E9");

        // Decode reads one mark and no more, so a second is content.
        CodeUnits([0xEF, 0xBB, 0xBF, 0xEF, 0xBB, 0xBF, 0x41], "text/plain;charset=windows-1252").Should().Be("U+FEFF/U+0041");
    });

    /// <summary>
    /// <c>FE FF</c> is UTF-16BE, over a UTF-8 charset and over a UTF-16LE one alike: the declared endianness
    /// loses to the mark.
    /// </summary>
    [Test]
    public Task AUtf16BeByteOrderMarkOverridesTheCharset() => DedicatedThread.RunAsync(() =>
    {
        byte[] body = [0xFE, 0xFF, 0x00, 0x41, 0x00, 0x42];

        CodeUnits(body, "text/plain;charset=utf-8").Should().Be("U+0041/U+0042");
        CodeUnits(body, "text/plain;charset=utf-16le").Should().Be("U+0041/U+0042");
    });

    /// <summary>
    /// Without a mark the charset still decides — the sniff overrides it only when it finds one, and
    /// <c>00 00 FE FF</c> (a UTF-32BE mark) is not one.
    /// </summary>
    [Test]
    public Task ABodyWithoutAByteOrderMarkIsDecodedWithItsCharset() => DedicatedThread.RunAsync(() =>
    {
        CodeUnits([0x68, 0xE9, 0x80], "text/plain;charset=windows-1252").Should().Be("U+0068/U+00E9/U+20AC");
        CodeUnits([0x41, 0x00, 0x42, 0x00], "text/plain;charset=utf-16le").Should().Be("U+0041/U+0042");
        CodeUnits([0x00, 0x00, 0xFE, 0xFF], "text/plain;charset=utf-32be").Should().Be("U+0000/U+0000/U+FFFD/U+FFFD");
    });

    /// <summary>
    /// https://xhr.spec.whatwg.org/#json-response parses JSON from bytes, whose decode is Encoding's
    /// <i>UTF-8 decode</i> (https://encoding.spec.whatwg.org/#utf-8-decode): the charset is ignored, a UTF-8
    /// mark is stripped, and nothing else is sniffed — so a UTF-16 body is not JSON and the response is
    /// <c>null</c>, which is what <c>xhr/json.any.js</c> asserts over a file.
    /// </summary>
    [Test]
    public Task TheJsonResponseStripsAUtf8ByteOrderMarkAndSniffsNoOther() => DedicatedThread.RunAsync(() =>
    {
        ReadSync([0xEF, 0xBB, 0xBF, .. "{\"a\":1}"u8], "application/json;charset=utf-16le", "json", "String(xhr.response?.a)")
            .Should().Be("1");

        ReadSync([0xFF, 0xFE, .. System.Text.Encoding.Unicode.GetBytes("{\"a\":1}")], "application/json;charset=utf-16le", "json", "String(xhr.response)")
            .Should().Be("null");
    });

    /// <summary>
    /// https://xhr.spec.whatwg.org/#document-response decodes before it parses, so the host's
    /// <c>DocumentParser</c> is handed the sniffed text rather than the charset's reading of the mark.
    /// </summary>
    [Test]
    public Task TheDocumentParserIsHandedTheSniffedText() => DedicatedThread.RunAsync(() =>
    {
        var handler = new StubHandler { Responder = _ => BytesResponse([0xEF, 0xBB, 0xBF, .. "<p>é</p>"u8], "text/html;charset=windows-1252") };

        var engine = new Engine(options =>
        {
            options.UseXmlHttpRequest(fetch => fetch.HttpClient = new HttpClient(handler));
            options.WebApi.Xhr.DocumentParser = (e, text, _) => e.Evaluate($"({{ text: {System.Text.Json.JsonSerializer.Serialize(text)} }})");
        });

        engine.Execute($"var xhr = new XMLHttpRequest(); xhr.open('GET', '{Url}', false); xhr.responseType = 'document'; xhr.send();");

        engine.Evaluate("xhr.response.text").AsString().Should().Be("<p>é</p>");
    });

    // ---------------------------------------------------------------- the final encoding

    /// <summary>
    /// https://xhr.spec.whatwg.org/#final-charset: the response MIME type's <c>charset</c> is the label, and the
    /// override MIME type replaces it only with a <c>charset</c> of its own — so an override that names none
    /// keeps the response's.
    /// </summary>
    [Test]
    public Task AnOverrideMimeTypeWithoutACharsetKeepsTheResponseCharset() => DedicatedThread.RunAsync(() =>
    {
        byte[] body = [0x68, 0xE9];

        CodeUnits(body, "text/plain;charset=windows-1252", overrideMimeType: "text/plain").Should().Be("U+0068/U+00E9");
        CodeUnits(body, "text/plain;charset=windows-1252", overrideMimeType: "application/octet-stream").Should().Be("U+0068/U+00E9");

        // An override's charset applies where the response named none, and replaces one the response named.
        CodeUnits(body, "text/plain", overrideMimeType: "text/plain;charset=windows-1252").Should().Be("U+0068/U+00E9");
        CodeUnits([0x68, 0xC3, 0xA9], "text/plain;charset=windows-1252", overrideMimeType: "text/plain;charset=utf-8").Should().Be("U+0068/U+00E9");

        // The label is replaced before it is resolved, so an override charset that names no encoding is step 7's
        // failure — UTF-8 — rather than a way back to the response's.
        CodeUnits(body, "text/plain;charset=windows-1252", overrideMimeType: "text/plain;charset=bogus").Should().Be("U+0068/U+FFFD");
    });

    // ---------------------------------------------------------------- the document response

    /// <summary>
    /// https://xhr.spec.whatwg.org/#document-response step 3: a final MIME type that is neither an HTML nor an
    /// XML MIME type makes no document, and the host's parser is never asked. The override MIME type is the
    /// final MIME type, so it decides in both directions.
    /// </summary>
    [Test]
    public Task AMimeTypeThatIsNeitherHtmlNorXmlIsNoDocument() => DedicatedThread.RunAsync(() =>
    {
        var plain = ReadDocument("hi"u8.ToArray(), "text/plain", "document", "String(xhr.response)");
        plain.Value.Should().Be("null");
        plain.ParserCalls.Should().BeEmpty();

        ReadDocument("{}"u8.ToArray(), "application/json", "document").ParserCalls.Should().BeEmpty();
        ReadDocument("<a/>"u8.ToArray(), "application/xml", "document", overrideMimeType: "text/plain").ParserCalls.Should().BeEmpty();
        ReadDocument("<a/>"u8.ToArray(), "text/plain", "document", overrideMimeType: "application/xml").ParserCalls.Should().Equal("application/xml|<a/>");
    });

    /// <summary>
    /// Step 4: under the empty response type an HTML response is no document — <c>responseXML</c> is
    /// <c>null</c> and the parser is never asked — while <c>responseType = "document"</c> parses it.
    /// </summary>
    [Test]
    public Task AnHtmlResponseIsADocumentOnlyForTheDocumentResponseType() => DedicatedThread.RunAsync(() =>
    {
        var empty = ReadDocument("<p>hi</p>"u8.ToArray(), "text/html;charset=utf-8", "");
        empty.Value.Should().Be("null");
        empty.ParserCalls.Should().BeEmpty();

        var document = ReadDocument("<p>hi</p>"u8.ToArray(), "text/html;charset=utf-8", "document");
        document.Value.Should().Be("document");
        document.ParserCalls.Should().Equal("text/html|<p>hi</p>");
    });

    /// <summary>
    /// An XML MIME type — <c>text/xml</c>, <c>application/xml</c>, or any subtype ending in <c>+xml</c>
    /// (https://mimesniff.spec.whatwg.org/#xml-mime-type) — is a document under both response types.
    /// </summary>
    [Test]
    public Task AnXmlResponseIsADocumentUnderBothResponseTypes() => DedicatedThread.RunAsync(() =>
    {
        foreach (var type in new[] { "text/xml", "application/xml", "image/svg+xml" })
        {
            foreach (var responseType in new[] { "", "document" })
            {
                ReadDocument("<a/>"u8.ToArray(), type, responseType).ParserCalls.Should().Equal(type + "|<a/>");
            }
        }
    });

    /// <summary>
    /// Steps 5.1 to 5.3: an HTML response with no final encoding is prescanned
    /// (https://html.spec.whatwg.org/multipage/parsing.html#prescan-a-byte-stream-to-determine-its-encoding), so
    /// an encoding declaration in its first 1024 bytes decides how the text handed to the parser is decoded.
    /// </summary>
    [Test]
    public Task AnHtmlDocumentWithoutAFinalEncodingIsPrescannedForItsDeclaration() => DedicatedThread.RunAsync(() =>
    {
        ReadDocument([.. "<meta charset=\"windows-1252\"><p>"u8, 0xE9, .. "</p>"u8], "text/html", "document")
            .ParserCalls.Should().Equal("text/html|<meta charset=\"windows-1252\"><p>é</p>");

        ReadDocument([.. "<meta http-equiv=\"Content-Type\" content=\"text/html; charset=windows-1252\"><p>"u8, 0xE9, .. "</p>"u8], "text/html", "document")
            .ParserCalls.Should().Equal("text/html|<meta http-equiv=\"Content-Type\" content=\"text/html; charset=windows-1252\"><p>é</p>");

        // A label for UTF-16 means UTF-8: a document that can declare its encoding in ASCII bytes is not UTF-16.
        ReadDocument([.. "<meta charset=\"utf-16\"><p>"u8, 0xC3, 0xA9, .. "</p>"u8], "text/html", "document")
            .ParserCalls.Should().Equal("text/html|<meta charset=\"utf-16\"><p>é</p>");

        // A label that names no encoding is passed over, and the scan goes on to the next declaration.
        ReadDocument([.. "<meta charset=\"bogus\"><meta charset=\"windows-1252\"><p>"u8, 0xE9, .. "</p>"u8], "text/html", "document")
            .ParserCalls.Should().Equal("text/html|<meta charset=\"bogus\"><meta charset=\"windows-1252\"><p>é</p>");

        // A charset the registry does not know is no final encoding either, so the prescan runs.
        ReadDocument([.. "<meta charset=\"windows-1252\"><p>"u8, 0xE9, .. "</p>"u8], "text/html;charset=bogus", "document")
            .ParserCalls.Should().Equal("text/html|<meta charset=\"windows-1252\"><p>é</p>");
    });

    /// <summary>
    /// The prescan is the fallback for "no final encoding" and for nothing else: a charset on the response or
    /// on the override beats the declaration, a byte order mark beats all three, and the text response —
    /// which has no prescan step — decodes the same bytes as UTF-8.
    /// </summary>
    [Test]
    public Task ThePrescanAppliesOnlyWhereThereIsNoFinalEncoding() => DedicatedThread.RunAsync(() =>
    {
        byte[] utf8 = [.. "<meta charset=\"windows-1252\"><p>"u8, 0xC3, 0xA9, .. "</p>"u8];
        var expected = "text/html|<meta charset=\"windows-1252\"><p>é</p>";

        ReadDocument(utf8, "text/html;charset=utf-8", "document").ParserCalls.Should().Equal(expected);
        ReadDocument(utf8, "text/html", "document", overrideMimeType: "text/html;charset=utf-8").ParserCalls.Should().Equal(expected);
        ReadDocument([0xEF, 0xBB, 0xBF, .. utf8], "text/html", "document").ParserCalls.Should().Equal(expected);

        ReadSync([.. "<meta charset=\"windows-1252\"><p>"u8, 0xE9], "text/html", "", "String(xhr.responseText.endsWith('\\uFFFD'))")
            .Should().Be("true");
    });

    /// <summary>
    /// The text a synchronous request answered with <paramref name="body"/> under <paramref name="contentType"/>
    /// decodes to, read through <paramref name="expression"/> as code units — so a leading U+FEFF, or a U+FFFD
    /// standing in for a byte of a mark, is visible in the assertion.
    /// </summary>
    private static string CodeUnits(byte[] body, string contentType, string expression = "xhr.responseText", string responseType = "", string? overrideMimeType = null)
        => ReadSync(body, contentType, responseType, $"Array.from({expression}, c => 'U+' + c.charCodeAt(0).toString(16).toUpperCase().padStart(4, '0')).join('/')", overrideMimeType);

    private static string ReadSync(byte[] body, string contentType, string responseType, string expression, string? overrideMimeType = null)
    {
        var handler = new StubHandler { Responder = _ => BytesResponse(body, contentType) };
        var engine = XhrEngine(handler);
        engine.Execute(SyncRequest(responseType, overrideMimeType));
        return engine.Evaluate(expression).AsString();
    }

    /// <summary>
    /// What a synchronous request answered with <paramref name="body"/> under <paramref name="contentType"/>
    /// makes of its document response: the value <paramref name="expression"/> reads, and every call the
    /// host's <c>DocumentParser</c> received, as <c>essence|text</c> — none at all when the engine never asked.
    /// </summary>
    private static DocumentRead ReadDocument(
        byte[] body,
        string contentType,
        string responseType,
        string expression = "String(xhr.responseXML)",
        string? overrideMimeType = null)
    {
        var calls = new List<string>();
        var handler = new StubHandler { Responder = _ => BytesResponse(body, contentType) };
        var engine = new Engine(options =>
        {
            options.UseXmlHttpRequest(fetch => fetch.HttpClient = new HttpClient(handler));
            options.WebApi.Xhr.DocumentParser = (e, text, mime) =>
            {
                calls.Add(mime + "|" + text);
                return e.Evaluate("({ toString() { return 'document'; } })");
            };
        });

        engine.Execute(SyncRequest(responseType, overrideMimeType));
        return new DocumentRead(engine.Evaluate(expression).AsString(), calls);
    }

    private sealed record DocumentRead(string Value, List<string> ParserCalls);

    private static string SyncRequest(string responseType, string? overrideMimeType)
    {
        var overriding = overrideMimeType is null ? string.Empty : $"xhr.overrideMimeType('{overrideMimeType}');";
        return $"var xhr = new XMLHttpRequest(); xhr.open('GET', '{Url}', false); {overriding} xhr.responseType = '{responseType}'; xhr.send();";
    }

    /// <summary>
    /// A 200 whose body is exactly <paramref name="body"/> and whose <c>Content-Type</c> is exactly
    /// <paramref name="contentType"/>, unvalidated — <see cref="StringContent"/> would encode a string and
    /// pick the charset itself.
    /// </summary>
    private static HttpResponseMessage BytesResponse(byte[] body, string contentType)
    {
        var content = new ByteArrayContent(body);
        content.Headers.TryAddWithoutValidation("Content-Type", contentType);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    // ---------------------------------------------------------------- send() bodies

    /// <summary>
    /// https://xhr.spec.whatwg.org/#dom-xmlhttprequest-send step 5: the body decides the <c>Content-Type</c>
    /// when the author set none, and every <c>XMLHttpRequestBodyInit</c> arm goes through the fetch object
    /// model's own extract-a-body.
    /// </summary>
    [Test]
    public void EachBodyTypeIsExtractedAndTypedTheWayFetchExtractsIt()
    {
        Send("'hi'").Should().Be("hi|text/plain;charset=UTF-8");
        Send("new Blob(['hi'], { type: 'text/x-a' })").Should().Be("hi|text/x-a");
        Send("new URLSearchParams({ a: '1' })").Should().Be("a=1|application/x-www-form-urlencoded;charset=UTF-8");
        Send("new Uint8Array([104, 105])").Should().Be("hi|");

        // A GET drops the body outright rather than refusing it, which is the difference from `new Request`.
        SendWith("GET", "'hi'").Should().Be("|");

        string Send(string body) => SendWith("POST", body);

        string SendWith(string method, string body)
        {
            var handler = new StubHandler();
            var engine = XhrEngine(handler);
            engine.Execute($"var log = []; var xhr = new XMLHttpRequest(); xhr.open('{method}', '{Url}'); xhr.send({body});");
            PumpUntilDone(engine);

            return (handler.Requests[0].Body ?? string.Empty) + "|" + (handler.Header("content-type") ?? string.Empty);
        }
    }

    /// <summary>
    /// Step 5.5: an author <c>Content-Type</c> keeps its essence but has its charset forced to UTF-8 for a
    /// string body — and is left alone for every other body type.
    /// </summary>
    [Test]
    public void AnAuthorContentTypeIsForcedToUtf8ForAStringBodyOnly()
    {
        Send("'hi'", "text/plain;charset=windows-1252").Should().Be("text/plain;charset=UTF-8");
        Send("'hi'", "text/plain").Should().Be("text/plain");
        Send("new Blob(['hi'])", "text/plain;charset=windows-1252").Should().Be("text/plain;charset=windows-1252");

        string Send(string body, string contentType)
        {
            var handler = new StubHandler();
            var engine = XhrEngine(handler);
            engine.Execute($@"
                var log = [];
                var xhr = new XMLHttpRequest();
                xhr.open('POST', '{Url}');
                xhr.setRequestHeader('Content-Type', '{contentType}');
                xhr.send({body});");
            PumpUntilDone(engine);

            return handler.Header("content-type")!;
        }
    }

    // ---------------------------------------------------------------- synchronous

    /// <summary>
    /// <c>open(…, false)</c> finishes before <c>send()</c> returns: the response is readable with nothing
    /// pumped at all, which is the whole point of supporting it.
    /// </summary>
    [Test]
    public Task ASynchronousRequestCompletesWithoutAnyPump() => DedicatedThread.RunAsync(() =>
    {
        var handler = new StubHandler
        {
            Responder = _ => new HttpResponseMessage(HttpStatusCode.Created) { Content = new StringContent("sync") },
        };

        var engine = XhrEngine(handler);
        engine.Execute($@"
            var log = [];
            var xhr = new XMLHttpRequest();
            xhr.onreadystatechange = () => log.push('rsc:' + xhr.readyState);
            for (const t of ['loadstart', 'progress', 'load', 'loadend']) xhr.addEventListener(t, () => log.push(t));
            xhr.open('GET', '{Url}', false);
            xhr.send();");

        // Nothing has been pumped, and the request is over.
        engine.Evaluate("xhr.readyState").AsNumber().Should().Be(4);
        engine.Evaluate("xhr.status").AsNumber().Should().Be(201);
        engine.Evaluate("xhr.responseText").AsString().Should().Be("sync");

        // https://xhr.spec.whatwg.org/#handle-response-end-of-body: a synchronous request fires no
        // loadstart and no progress — only the three events that say it is over.
        engine.Evaluate("log.join('|')").AsString().Should().Be("rsc:1|rsc:4|load|loadend");
    });

    /// <summary>
    /// A synchronous request the transport refuses throws rather than firing anything, because the request
    /// error steps stop at "if the synchronous flag is set, throw exception".
    /// </summary>
    [Test]
    public Task ASynchronousRequestReportsAFailureByThrowing() => DedicatedThread.RunAsync(() =>
    {
        var handler = new StubHandler { Responder = _ => throw new HttpRequestException("no route") };
        var engine = XhrEngine(handler);

        engine.Evaluate($@"(() => {{
            const log = [];
            const xhr = new XMLHttpRequest();
            for (const t of ['error', 'loadend']) xhr.addEventListener(t, () => log.push(t));
            xhr.open('GET', '{Url}', false);
            try {{ xhr.send(); }} catch (e) {{ return e.name + ':' + log.length + ':' + xhr.readyState; }}
            return 'no throw';
        }})()").AsString().Should().Be("NetworkError:0:4");
    });

    /// <summary>
    /// The synchronous wait is on the transport, which never touches the engine — so it does not need the
    /// engine to be pumped and cannot deadlock with a host loop that is not running.
    /// </summary>
    /// <remarks>
    /// The handler answers only once a background task has released it, which is the shape that would
    /// deadlock if the wait were a pump: nothing on the engine's own queue can make the response arrive.
    /// </remarks>
    [Test]
    public Task ASynchronousRequestDoesNotNeedTheEngineToBePumped() => DedicatedThread.RunAsync(() =>
    {
        using var released = new ManualResetEventSlim(false);
        var handler = new StubHandler
        {
            Responder = _ =>
            {
                released.Wait(TransportSignalCeiling);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("late") };
            },
        };

        _ = Task.Run(async () =>
        {
            await Task.Delay(50).ConfigureAwait(false);
            released.Set();
        });

        var engine = XhrEngine(handler);
        engine.Evaluate($@"(() => {{
            const xhr = new XMLHttpRequest();
            xhr.open('GET', '{Url}', false);
            xhr.send();
            return xhr.responseText;
        }})()").AsString().Should().Be("late");
    });

    /// <summary>
    /// The two <c>InvalidAccessError</c> rules that hold only "if the current global object is a
    /// <c>Window</c>" do not apply here, because this global is not one — the position a worker is in.
    /// </summary>
    [Test]
    public Task ASynchronousRequestMaySetTimeoutAndResponseType() => DedicatedThread.RunAsync(() =>
    {
        var handler = new StubHandler
        {
            Responder = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"a\":1}") },
        };

        var engine = XhrEngine(handler);
        engine.Evaluate($@"(() => {{
            const xhr = new XMLHttpRequest();
            xhr.open('GET', '{Url}', false);
            xhr.timeout = 30000;
            xhr.responseType = 'json';
            xhr.send();
            return xhr.response.a;
        }})()").AsNumber().Should().Be(1);
    });

    // ---------------------------------------------------------------- timeout and withCredentials

    /// <summary>
    /// https://xhr.spec.whatwg.org/#dom-xmlhttprequest-timeout — the deadline fires the <c>timeout</c> event
    /// rather than <c>error</c>, from a task on the engine's own event loop. The transport here never answers
    /// at all, so what is pinned is that the deadline still settles the request.
    /// </summary>
    [Test]
    public Task TheTimeoutAttributeFiresTheTimeoutEvent() => DedicatedThread.RunAsync(() =>
    {
        // Gated rather than slow: a transport that sleeps answers on whichever thread the pipeline happens to
        // put it on, so whether its response was queued before the deadline came due was up to the machine —
        // and macOS and ARM answered differently from Linux. A gate nothing releases cannot answer at all, so
        // the deadline is the only thing that can settle the request, which is what this test is about.
        var handler = new StubHandler { Gate = new TaskCompletionSource() };

        var engine = XhrEngine(handler);
        engine.Execute($@"
            var log = [];
            var xhr = new XMLHttpRequest();
            for (const t of ['timeout', 'error', 'load', 'loadend']) xhr.addEventListener(t, () => log.push(t));
            xhr.open('GET', '{Url}');
            xhr.timeout = 50;
            xhr.send();");

        Pump(engine, () => engine.Evaluate("log.length").AsNumber() >= 2, "the timeout and loadend events");
        engine.Evaluate("log.join('|')").AsString().Should().Be("timeout|loadend");
        engine.Evaluate("xhr.readyState").AsNumber().Should().Be(4);
    });

    /// <summary>
    /// https://xhr.spec.whatwg.org/#the-timeout-attribute — the asynchronous deadline is a task on the
    /// engine's own event loop, so it comes due rather than fires: a loop that is not running cannot run it,
    /// and a response that arrived first is delivered before it is reached.
    /// </summary>
    /// <remarks>
    /// This is what web-platform-tests' <c>xhr/xhr-timeout-longtask.any.js</c> asserts, written so that it
    /// cannot depend on the machine — which is why that file itself stays out of the vendored corpus. The
    /// transport is gated rather than delayed, and the timer queue's clock stands still until <c>Execute</c>
    /// has returned: <c>Execute</c> runs what is due before it returns, so on the system clock a script slower
    /// than the deadline would time out in there. Nothing then pumps the engine for four times the deadline,
    /// on both clocks: a wall-clock deadline on a cancellation token terminates the request in that window,
    /// and a task on the timer queue is still sitting behind the response when the loop next runs.
    /// </remarks>
    [Test]
    public Task ADeadlineComingDueWhileNothingPumpsDoesNotTerminateTheRequest() => DedicatedThread.RunAsync(() =>
    {
        var handler = new StubHandler { Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };

        var clock = new ManualClock();
        var engine = XhrEngine(handler, clock: clock);
        engine.Execute($@"
            var log = [];
            var xhr = new XMLHttpRequest();
            for (const t of ['timeout', 'error', 'load', 'loadend']) xhr.addEventListener(t, () => log.push(t));
            xhr.open('GET', '{Url}');
            xhr.timeout = 50;
            xhr.send();");

        // Four times the deadline with the loop stopped, which is what a long task looks like from here.
        clock.Advance(200);
        Thread.Sleep(200);
        handler.Release();

        // Releasing the transport does not mean its continuation has queued the response yet. Keep the
        // loop stopped until this two-byte response has posted its head, body chunk and completion;
        // otherwise the pump can promote the overdue timer before the transport gets a pool worker.
        SpinWait.SpinUntil(() => engine.EventLoop.QueueDepth == 3, TransportSignalCeiling)
            .Should().BeTrue("the complete response must be queued before the stopped loop resumes");

        Pump(engine, () => engine.Evaluate("log.length").AsNumber() >= 2, "the load and loadend events");
        engine.Evaluate("log.join('|')").AsString().Should().Be("load|loadend");
        engine.Evaluate("xhr.responseText").AsString().Should().Be("ok");
    });

    /// <summary>
    /// https://xhr.spec.whatwg.org/#dom-xmlhttprequest-timeout — a <c>timeout</c> assigned while the request is
    /// in flight is "measured relative to the start of fetching", on the clock the timer queue runs on.
    /// </summary>
    [Test]
    public void ATimeoutAssignedInFlightIsMeasuredFromTheStartOfTheRequest()
    {
        var clock = new ManualClock();
        var engine = XhrEngine(new StubHandler { Gate = new TaskCompletionSource() }, clock: clock);
        engine.Execute($@"
            var log = [];
            var xhr = new XMLHttpRequest();
            for (const t of ['timeout', 'error', 'load', 'loadend']) xhr.addEventListener(t, () => log.push(t));
            xhr.open('GET', '{Url}');
            xhr.timeout = 5000;
            xhr.send();");

        clock.Advance(600);
        engine.Execute("xhr.timeout = 1000;");

        clock.Advance(399);
        engine.Tasks.ProcessTasks();
        engine.Evaluate("log.join('|')").AsString().Should().BeEmpty();

        clock.Advance(1);
        engine.Tasks.ProcessTasks();
        engine.Evaluate("log.join('|')").AsString().Should().Be("timeout|loadend");
    }

    /// <summary>
    /// <c>withCredentials</c> is remembered, is refused once the request is in flight, and selects the
    /// <c>include</c> credentials mode — which is what makes a host cookie jar travel.
    /// </summary>
    [Test]
    public void WithCredentialsIsRememberedAndGuarded()
    {
        var engine = XhrEngine(new StubHandler());

        engine.Evaluate($@"(() => {{
            const xhr = new XMLHttpRequest();
            xhr.open('GET', '{Url}');
            xhr.withCredentials = true;
            xhr.send();
            try {{ xhr.withCredentials = false; }} catch (e) {{ return xhr.withCredentials + ':' + e.name; }}
            return 'no throw';
        }})()").AsString().Should().Be("true:InvalidStateError");
    }

    // ---------------------------------------------------------------- resource bounds

    /// <summary>
    /// The destination policy is <c>fetch</c>'s, so a <c>UrlFilter</c> a host wrote once refuses an
    /// <c>XMLHttpRequest</c> too — reported as a network error, with no detail about why.
    /// </summary>
    [Test]
    public void TheUrlFilterRefusesAnXmlHttpRequestToo()
    {
        var handler = new StubHandler();
        var engine = XhrEngine(handler, fetch => fetch.UrlFilter = uri => uri.Host == "allowed.example");

        engine.Execute($@"
            var log = [];
            var xhr = new XMLHttpRequest();
            xhr.addEventListener('error', () => log.push('error'));
            xhr.open('GET', '{Url}');
            xhr.send();");

        Pump(engine, () => engine.Evaluate("log.length").AsNumber() >= 1, "the error event");
        handler.Requests.Should().BeEmpty();
    }
}
#endif
