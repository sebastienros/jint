#if NET8_0_OR_GREATER
#nullable enable
#pragma warning disable JINT0002 // the fetch observer is a preview surface

using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jint.Runtime;
using Jint.WebApi.Fetch;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// The ports the Fetch Standard blocks, https://fetch.spec.whatwg.org/#port-blocking, for the requests a script
/// makes, and <c>Options.WebApi.Fetch.BlockBadPorts</c>, with which a host turns that off.
/// </summary>
/// <remarks>
/// A stub <see cref="HttpMessageHandler"/> stands for the network, so that "nothing was sent" is something a test
/// can see. The socket half is in <c>Jint.Tests</c>, which can put a transport of its own under a
/// <c>WebSocket</c>.
/// </remarks>
public class WebApiBadPortTests
{
    [Test]
    public void TheyAreBlockedUnlessTheHostSaysOtherwise()
    {
        new Options().WebApi.Fetch.BlockBadPorts.Should().BeTrue();

        var engine = new Engine(options => options.UseFetch());
        var turnOff = () => engine.Options.WebApi.Fetch.BlockBadPorts = false;
        turnOff.Should().Throw<InvalidOperationException>();
    }

    [TestCase("http://example.org:0/")]
    [TestCase("http://example.org:25/")]
    [TestCase("https://example.org:22/")]
    [TestCase("http://example.org:6000/")]
    [TestCase("https://example.org:10080/")]
    public Task AFetchToABadPortIsATypeErrorAndNothingIsSent(string url) => DedicatedThread.RunAsync(() =>
    {
        var handler = new RecordingHandler();

        Fetch(WebEngine(handler), url).Should().Be("TypeError: Failed to fetch");

        handler.Requests.Should().BeEmpty();
    });

    /// <summary>
    /// The default port of a scheme is no bad port, and neither is a port the list does not hold.
    /// </summary>
    [TestCase("http://example.org/")]
    [TestCase("https://example.org/")]
    [TestCase("http://example.org:80/")]
    [TestCase("https://example.org:443/")]
    [TestCase("http://example.org:443/")]
    [TestCase("http://example.org:26/")]
    [TestCase("https://example.org:8080/")]
    public Task ADefaultOrUnlistedPortIsSent(string url) => DedicatedThread.RunAsync(() =>
    {
        var handler = new RecordingHandler();

        Fetch(WebEngine(handler), url).Should().Be("200");

        handler.Requests.Should().ContainSingle();
    });

    [Test]
    public Task TheHostLearnsThePortAndTheSwitch() => DedicatedThread.RunAsync(() =>
    {
        var observer = new FailureObserver();
        var engine = WebEngine(new RecordingHandler(), fetch => fetch.Observer = observer);

        var error = engine.Evaluate("fetch('http://example.org:25/').then(() => null, e => e)").UnwrapIfPromise(TestBudgets.WedgeCeiling);

        JintException.TryGetClrException(new JavaScriptException(error), out var cause).Should().BeTrue();
        cause!.Message.Should().ContainAll("Port 25", "BlockBadPorts");
        observer.Failures.Should().ContainSingle().Which.Should().ContainAll("Port 25", "BlockBadPorts");
        observer.Asked.Should().Be(0);
    });

    /// <summary>
    /// Script learns the network error of any other refused request and no more. The host's observer is told why.
    /// </summary>
    [Test]
    public Task AnXmlHttpRequestToABadPortIsANetworkError() => DedicatedThread.RunAsync(() =>
    {
        var handler = new RecordingHandler();
        var observer = new FailureObserver();
        var engine = WebEngine(handler, fetch => fetch.Observer = observer);

        engine.Evaluate("""
            const blocking = new XMLHttpRequest();
            blocking.open('GET', 'http://example.org:25/', false);
            let outcome;
            try { blocking.send(); outcome = 'sent ' + blocking.status; } catch (e) { outcome = e.name + ': ' + e.message; }
            outcome;
            """).AsString().Should().Be("NetworkError: The request failed.");

        engine.Evaluate("""
            new Promise(resolve => {
                const x = new XMLHttpRequest();
                x.onerror = () => resolve('error ' + x.status);
                x.onload = () => resolve('load ' + x.status);
                x.open('GET', 'https://example.org:6000/');
                x.send();
            })
            """).UnwrapIfPromise(TestBudgets.WedgeCeiling).AsString().Should().Be("error 0");

        handler.Requests.Should().BeEmpty();
        observer.Failures.Should().HaveCount(2).And.OnlyContain(reason => reason.Contains("BlockBadPorts"));
    });

    [Test]
    public Task AnEventSourceToABadPortFailsTheConnection() => DedicatedThread.RunAsync(() =>
    {
        var handler = new RecordingHandler();
        var observer = new FailureObserver();
        var engine = WebEngine(handler, fetch => fetch.Observer = observer);

        engine.Evaluate("""
            new Promise(resolve => {
                const source = new EventSource('http://example.org:6000/');
                source.onerror = () => resolve('error ' + source.readyState);
            })
            """).UnwrapIfPromise(TestBudgets.WedgeCeiling).AsString().Should().Be("error 2");

        handler.Requests.Should().BeEmpty();
        observer.Failures.Should().ContainSingle().Which.Should().ContainAll("Port 6000", "BlockBadPorts");
    });

    /// <summary>
    /// https://fetch.spec.whatwg.org/#concept-http-redirect-fetch ends in main fetch again, which blocks the next
    /// hop as it does the first.
    /// </summary>
    [Test]
    public Task ARedirectToABadPortIsNotFollowed() => DedicatedThread.RunAsync(() =>
    {
        var handler = new RecordingHandler { RedirectTo = "http://example.org:25/smtp" };
        var observer = new FailureObserver();

        Fetch(WebEngine(handler, fetch => fetch.Observer = observer), "http://example.org/")
            .Should().Be("TypeError: Failed to fetch");

        handler.Requests.Should().Equal("http://example.org/");
        observer.Failures.Should().ContainSingle().Which.Should().ContainAll("Port 25", "BlockBadPorts");
    });

    /// <summary>
    /// The standard blocks in main fetch, before anything could answer the request, so an observer that would
    /// answer it itself is not asked.
    /// </summary>
    [Test]
    public Task AnObserverIsNotAskedToAnswerARequestToABadPort() => DedicatedThread.RunAsync(() =>
    {
        var observer = new FailureObserver { Answer = static _ => FetchInterception.Fulfill(200) };

        Fetch(WebEngine(new RecordingHandler(), fetch => fetch.Observer = observer), "http://example.org:25/")
            .Should().Be("TypeError: Failed to fetch");

        observer.Asked.Should().Be(0);
    });

    [Test]
    public Task AnObserverCannotRewriteARequestToABadPort() => DedicatedThread.RunAsync(() =>
    {
        var handler = new RecordingHandler();
        var observer = new FailureObserver { Answer = static _ => FetchInterception.Continue(url: new Uri("http://example.org:25/")) };

        Fetch(WebEngine(handler, fetch => fetch.Observer = observer), "http://example.org/")
            .Should().Be("TypeError: Failed to fetch");

        handler.Requests.Should().BeEmpty();
        observer.Failures.Should().ContainSingle().Which.Should().ContainAll("Port 25", "BlockBadPorts");
    });

    [Test]
    public Task AHostThatTurnsItOffReachesThePort() => DedicatedThread.RunAsync(() =>
    {
        var handler = new RecordingHandler();
        var engine = WebEngine(handler, fetch => fetch.BlockBadPorts = false);

        Fetch(engine, "http://example.org:25/").Should().Be("200");

        engine.Evaluate("""
            const x = new XMLHttpRequest();
            x.open('GET', 'http://example.org:6000/', false);
            x.send();
            x.status;
            """).AsNumber().Should().Be(200);

        // The stub answers text/plain, which fails the connection: what matters is that it was asked.
        engine.Evaluate("""
            new Promise(resolve => {
                const source = new EventSource('http://example.org:10080/');
                source.onerror = () => resolve(source.readyState);
            })
            """).UnwrapIfPromise(TestBudgets.WedgeCeiling);

        handler.Requests.Should().Equal("http://example.org:25/", "http://example.org:6000/", "http://example.org:10080/");
    });

    private static Engine WebEngine(HttpMessageHandler handler, Action<Options.FetchOptions>? configure = null)
        => new(options => options
            .UseFetch(fetch =>
            {
                fetch.HttpClient = new HttpClient(handler);
                configure?.Invoke(fetch);
            })
            .UseXmlHttpRequest()
            .UseEventSource());

    /// <summary>The status of the response, or the name and message of the error.</summary>
    private static string Fetch(Engine engine, string url)
        => engine.Evaluate($"fetch('{url}').then(r => String(r.status), e => e.name + ': ' + e.message)")
            .UnwrapIfPromise(TestBudgets.WedgeCeiling)
            .AsString();

    private sealed class RecordingHandler : HttpMessageHandler
    {
        internal ConcurrentQueue<string> Requests { get; } = new();

        /// <summary>Where the first request is redirected to, or <see langword="null"/> to answer it.</summary>
        internal string? RedirectTo { get; init; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Enqueue(request.RequestUri!.ToString());

            if (RedirectTo is { } location && Requests.Count == 1)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.TryAddWithoutValidation("location", location);
                return Task.FromResult(redirect);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok") });
        }
    }

    private sealed class FailureObserver : FetchObserver
    {
        private int _asked;

        internal ConcurrentQueue<string> Failures { get; } = new();

        /// <summary>How many hops the observer was asked about.</summary>
        internal int Asked => Volatile.Read(ref _asked);

        internal Func<ObservedFetchRequest, FetchInterception?>? Answer { get; init; }

        public override ValueTask<FetchInterception?> OnRequestAsync(ObservedFetchRequest request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _asked);
            return new ValueTask<FetchInterception?>(Answer?.Invoke(request));
        }

        public override void OnFailed(FetchRequestId id, string reason, Exception? exception)
            => Failures.Enqueue(reason);
    }
}
#endif
