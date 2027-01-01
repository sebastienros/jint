#if NET8_0_OR_GREATER
#nullable enable
#pragma warning disable JINT0002 // the fetch observer is a preview surface

using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jint.Runtime;
using Jint.WebApi.Fetch;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// What a <c>FetchObserver</c> learns of a request that the host's settings refuse before it is sent: which request
/// it was, and why. Script learns neither.
/// </summary>
public class WebApiFetchRefusalTests
{
    private const string Fetch = "fetch(url, { headers: { 'X-Asked': 'yes' } }).catch(() => {});";
    private const string Xhr = "var x = new XMLHttpRequest(); x.open('GET', url); x.setRequestHeader('X-Asked', 'yes'); x.send();";
    private const string SynchronousXhr = "var x = new XMLHttpRequest(); x.open('GET', url, false); x.setRequestHeader('X-Asked', 'yes'); try { x.send(); } catch {}";
    private const string EventSource = "new EventSource(url);";

    public enum Refusal { Scheme, Filter, Port, Limit, NoClient, FailingFactory, ScriptInFactory, ScriptBehindFactory, ScriptAmongFailures }

    private static IEnumerable<TestCaseData> EveryRefusal()
    {
        foreach (var refusal in Enum.GetValues<Refusal>())
        {
            yield return new TestCaseData(Fetch, FetchInitiator.Script, refusal).SetArgDisplayNames("fetch", refusal.ToString());
            yield return new TestCaseData(Xhr, FetchInitiator.XmlHttpRequest, refusal).SetArgDisplayNames("XMLHttpRequest", refusal.ToString());
            yield return new TestCaseData(SynchronousXhr, FetchInitiator.XmlHttpRequest, refusal).SetArgDisplayNames("synchronous XMLHttpRequest", refusal.ToString());
            yield return new TestCaseData(EventSource, FetchInitiator.EventSource, refusal).SetArgDisplayNames("EventSource", refusal.ToString());
        }
    }

    [TestCaseSource(nameof(EveryRefusal))]
    public void TheObserverLearnsWhichRequestWasRefused(string script, FetchInitiator initiator, Refusal refusal)
    {
        var observer = new RefusalObserver();
        var engine = WebEngine(observer, fetch => Configure(fetch, refusal));
        var url = refusal switch
        {
            Refusal.Scheme => "ftp://a.test/x?q=1",
            Refusal.Port => "http://a.test:25/x?q=1",
            _ => "http://a.test/x?q=1",
        };

        engine.SetValue("url", url);
        engine.Execute(script);

        var (request, reason, exception) = observer.Refused.Should().ContainSingle().Which;
        request.Url.Should().Be(new Uri(url));
        request.Method.Should().Be("GET");
        request.Initiator.Should().Be(initiator);
        request.HasBody.Should().BeFalse();
        request.RedirectCount.Should().Be(0);
        request.Headers.Should().Contain(initiator == FetchInitiator.EventSource
            ? new FetchHeader("accept", "text/event-stream")
            : new FetchHeader("x-asked", "yes"));
        reason.Should().ContainEquivalentOf(refusal switch
        {
            Refusal.Port => "BlockBadPorts",
            Refusal.Limit => "already has 0",
            Refusal.NoClient => "factory",
            Refusal.FailingFactory or Refusal.ScriptBehindFactory or Refusal.ScriptAmongFailures => "no client today",
            Refusal.ScriptInFactory => "from script",
            _ => url,
        });

        // A callback may run on any thread, so a value of the engine must not come with it.
        (exception is InvalidOperationException).Should().Be(refusal is Refusal.FailingFactory);
        (exception is null).Should().Be(refusal is Refusal.Limit or Refusal.NoClient or Refusal.ScriptInFactory or Refusal.ScriptBehindFactory or Refusal.ScriptAmongFailures);

        observer.Asked.Should().Be(0);
        observer.Failed.Should().BeEmpty("an override of OnRefused stands in for OnFailed");
    }

    private static void Configure(Options.FetchOptions fetch, Refusal refusal)
    {
        switch (refusal)
        {
            case Refusal.Filter:
                fetch.UrlFilter = static _ => false;
                break;
            case Refusal.Limit:
                fetch.MaxConcurrentRequests = 0;
                break;
            case Refusal.NoClient:
                fetch.HttpClient = null;
                fetch.HttpClientFactory = static _ => null!;
                break;
            case Refusal.FailingFactory:
                fetch.HttpClient = null;
                fetch.HttpClientFactory = static _ => throw new InvalidOperationException("no client today");
                break;
            case Refusal.ScriptInFactory:
                fetch.HttpClient = null;
                fetch.HttpClientFactory = static engine => throw Thrown(engine);
                break;
            case Refusal.ScriptBehindFactory:
                fetch.HttpClient = null;
                fetch.HttpClientFactory = static engine => throw new InvalidOperationException("no client today", Thrown(engine));
                break;
            case Refusal.ScriptAmongFailures:
                fetch.HttpClient = null;
                fetch.HttpClientFactory = static engine => throw new AggregateException("no client today", new TimeoutException(), Thrown(engine));
                break;
        }
    }

    private static JavaScriptException Thrown(Engine engine)
    {
        try
        {
            engine.Evaluate("throw new Error('from script')");
            throw new InvalidOperationException("the script did not throw");
        }
        catch (JavaScriptException thrown)
        {
            return thrown;
        }
    }

    /// <summary>
    /// <c>XMLHttpRequest</c> alone opens no socket: the host grants the network with <c>fetch</c> or with a client.
    /// </summary>
    [TestCase(Xhr)]
    [TestCase(SynchronousXhr)]
    public void AnXmlHttpRequestWithoutANetworkGrantIsRefusedToo(string script)
    {
        var observer = new RefusalObserver();
        var engine = new Engine(options =>
        {
            options.UseXmlHttpRequest();
            options.WebApi.Fetch.Observer = observer;
        });

        engine.SetValue("url", "http://a.test/");
        engine.Execute(script);

        observer.Refused.Should().ContainSingle().Which.Reason.Should().Contain("no network grant");
    }

    [TestCase("fetch('http://a.test:25/', { method: 'PUT', body: 'twelve bytes' }).catch(() => {});")]
    [TestCase("var x = new XMLHttpRequest(); x.open('PUT', 'http://a.test:25/'); x.send('twelve bytes');")]
    public void ItCarriesTheMethodAndTheStartOfTheBody(string script)
    {
        var observer = new RefusalObserver { Preview = 6 };
        WebEngine(observer).Execute(script);

        var (request, _, _) = observer.Refused.Should().ContainSingle().Which;
        request.Method.Should().Be("PUT");
        request.HasBody.Should().BeTrue();
        Encoding.UTF8.GetString(request.BodyPreview.Span).Should().Be("twelve");
    }

    /// <summary>A stream has no bytes before it is sent, so only its presence is reported, as for a hop.</summary>
    [Test]
    public void ItSaysThatAStreamIsTheBody()
    {
        var observer = new RefusalObserver { Preview = 6 };
        WebEngine(observer).Execute(
            "fetch('http://a.test:25/', { method: 'POST', duplex: 'half', body: new ReadableStream() }).catch(() => {});");

        var (request, _, _) = observer.Refused.Should().ContainSingle().Which;
        request.HasBody.Should().BeTrue();
        request.BodyPreview.Length.Should().Be(0);
    }

    [Test]
    public void AnObserverWithoutAnOverrideHearsOfTheFailure()
    {
        var observer = new FailureObserver();
        WebEngine(observer, fetch => fetch.UrlFilter = static _ => false).Execute("fetch('http://a.test/').catch(() => {});");

        observer.Failed.Should().ContainSingle().Which.Should().Contain("http://a.test/");
    }

    /// <summary>The URL Standard accepts more hosts than <see cref="Uri"/>, and an observer gets a <see cref="Uri"/>.</summary>
    [Test]
    public void AUrlThatUriCannotRepresentIsAFailureThatNamesIt()
    {
        var observer = new RefusalObserver();
        WebEngine(observer).Execute("fetch('http://a$b/').catch(() => {});");

        observer.Refused.Should().BeEmpty();
        observer.Failed.Should().ContainSingle().Which.Should().Contain("http://a$b/");
    }

    /// <summary>The observer knows the request by then, so the end of it is an ordinary failure.</summary>
    [Test]
    public Task ARefusedRedirectIsAFailureOfTheRequest() => DedicatedThread.RunAsync(() =>
    {
        var observer = new RefusalObserver();
        WebEngine(observer).Evaluate("fetch('http://a.test/redirect').then(() => 'resolved', e => e.name)")
            .UnwrapIfPromise(TestBudgets.WedgeCeiling).AsString().Should().Be("TypeError");

        observer.Asked.Should().Be(1);
        observer.Refused.Should().BeEmpty();
        observer.Failed.Should().ContainSingle().Which.Should().Contain("BlockBadPorts");
    });

    /// <summary>A request with an aborted signal never begins, https://fetch.spec.whatwg.org/#dom-global-fetch step 6.</summary>
    [Test]
    public void ARequestThatWasAbortedBeforehandIsNotRefused()
    {
        var observer = new RefusalObserver();
        WebEngine(observer).Execute("fetch('http://a.test:25/', { signal: AbortSignal.abort() }).catch(() => {});");

        observer.Refused.Should().BeEmpty();
        observer.Failed.Should().ContainSingle().Which.Should().Contain("aborted");
    }

    [Test]
    public void AnObserverThatThrowsChangesNothing()
    {
        var observer = new RefusalObserver { Throws = true };
        WebEngine(observer).Evaluate("fetch('http://a.test:25/').then(() => 'resolved', e => e.name + ': ' + e.message)")
            .UnwrapIfPromise().AsString().Should().Be("TypeError: Failed to fetch");
    }

    private static Engine WebEngine(FetchObserver observer, Action<Options.FetchOptions>? configure = null)
        => new(options => options
            .UseFetch(fetch =>
            {
                fetch.HttpClient = new HttpClient(new RedirectingHandler());
                fetch.Observer = observer;
                configure?.Invoke(fetch);
            })
            .UseXmlHttpRequest()
            .UseEventSource());

    private sealed class RedirectingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.Found);
            response.Headers.Location = new Uri("http://a.test:25/");
            return Task.FromResult(response);
        }
    }

    private class FailureObserver : FetchObserver
    {
        private int _asked;

        internal ConcurrentQueue<string> Failed { get; } = new();

        internal int Asked => Volatile.Read(ref _asked);

        public override ValueTask<FetchInterception?> OnRequestAsync(ObservedFetchRequest request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _asked);
            return default;
        }

        public override void OnFailed(FetchRequestId id, string reason, Exception? exception) => Failed.Enqueue(reason);
    }

    private sealed class RefusalObserver : FailureObserver
    {
        internal ConcurrentQueue<(ObservedFetchRequest Request, string Reason, Exception? Exception)> Refused { get; } = new();

        internal int Preview { get; init; }

        internal bool Throws { get; init; }

        public override int RequestBodyPreviewBytes => Preview;

        public override void OnRefused(ObservedFetchRequest request, string reason, Exception? exception)
        {
            Refused.Enqueue((request, reason, exception));
            if (Throws)
            {
                throw new InvalidOperationException("an observer that fails");
            }
        }
    }
}
#endif
