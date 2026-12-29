#if NET8_0_OR_GREATER
#nullable enable
#pragma warning disable JINT0002 // the observer is a preview

using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jint.Runtime;
using Jint.WebApi;
using Jint.WebApi.Fetch;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// An exception that script cannot catch ends the <c>pull</c> of a stream that <c>fetch()</c> sends. The request is over then,
/// so it does not count as one in flight any more.
/// </summary>
public class HostUploadInterruptionTests
{
    private static readonly TimeSpan Ceiling = TestBudgets.WedgeCeiling;

    /// <param name="interruption">What ends the callback.</param>
    /// <param name="pull">Which call of it. The first ones come before the request is sent, and the last one while it is.</param>
    [Test]
    public Task TheRequestGivesItsPlaceBack([Values] Interruption interruption, [Values(1, 2, 5)] int pull) => DedicatedThread.RunAsync(() =>
    {
        var observer = new FailureObserver();
        using var client = new HttpClient(new TakingHandler());
        using var engine = InterruptibleEngine.Create(interruption, options => Configure(options, client, observer));
        engine.Execute($$"""
            let pulls = 0;
            const body = new ReadableStream({
                pull(c) { if (++pulls === {{pull}}) { stop(); } c.enqueue(new Uint8Array(1)); },
            }, { highWaterMark: 0 });
            """);

        var failure = Caught.Exception(() => engine.Evaluate(Upload).UnwrapIfPromise(Ceiling));

        failure.ShouldBeTheInterruption(interruption);
        var answer = engine.Evaluate("state.upload && state.upload.catch(e => e.name)").UnwrapIfPromise(Ceiling);
        if (answer.IsUndefined())
        {
            observer.Failures.Should().Equal(failure);
        }
        else
        {
            answer.AsString().Should().Be("TypeError");
            observer.Failures.Should().ContainSingle();
        }

        engine.Evaluate("fetch('https://example.org/').then(r => r.status)").UnwrapIfPromise(Ceiling).AsNumber().Should().Be(200);
    });

    /// <summary>This limit ends the evaluation cycle too, which has already given the request up.</summary>
    [Test]
    public Task AMemoryLimitDoesTheSame() => DedicatedThread.RunAsync(() =>
    {
        var observer = new FailureObserver();
        using var client = new HttpClient(new TakingHandler());
        using var engine = new Engine(options =>
        {
            Configure(options, client, observer);
            options.LimitMemory(16_000_000);
        });
        engine.Execute("""
            var state = { };
            const body = new ReadableStream({
                pull() { const kept = []; for (;;) { kept.push(new Array(1000).fill(kept.length)); } },
            }, { highWaterMark: 0 });
            """);

        Caught.Exception(() => engine.Execute(Upload)).Should().BeOfType<MemoryLimitExceededException>();

        observer.Failures.Should().ContainSingle();
        engine.Evaluate("fetch('https://example.org/').then(r => r.status)").UnwrapIfPromise(Ceiling).AsNumber().Should().Be(200);
    });

    private const string Upload = "state.upload = fetch('https://example.org/', { method: 'POST', body, duplex: 'half' });";

    private static void Configure(Options options, HttpClient client, FetchObserver observer)
    {
        options.Constraints.PromiseTimeout = Ceiling;
        options.UseWebApis().UseFetch(fetch =>
        {
            fetch.HttpClient = client;
            fetch.Observer = observer;
            fetch.MaxConcurrentRequests = 1;
        });
    }

    /// <summary>Reads the whole request before it answers.</summary>
    private sealed class TakingHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Content is { } content)
            {
                await content.CopyToAsync(Stream.Null, cancellationToken).ConfigureAwait(false);
            }

            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    private sealed class FailureObserver : FetchObserver
    {
        private readonly List<Exception?> _failures = [];

        internal List<Exception?> Failures
        {
            get
            {
                lock (_failures)
                {
                    return [.. _failures];
                }
            }
        }

        public override void OnFailed(FetchRequestId id, string reason, Exception? exception)
        {
            lock (_failures)
            {
                _failures.Add(exception);
            }
        }
    }
}
#endif
