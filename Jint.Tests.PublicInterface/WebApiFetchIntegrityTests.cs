#if NET8_0_OR_GREATER
#nullable enable
#pragma warning disable JINT0002 // the fetch observer is a preview

using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Jint.Constraints;
using Jint.Runtime;
using Jint.WebApi.Fetch;
using SystemEncoding = System.Text.Encoding;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// <c>fetch</c> with <c>integrity</c>: the metadata as Subresource Integrity reads it,
/// https://w3c.github.io/webappsec-subresource-integrity/, and the check main fetch makes,
/// https://fetch.spec.whatwg.org/#concept-main-fetch. What ends the buffered download is in
/// <see cref="WebApiFetchStreamTests"/>.
/// </summary>
public class WebApiFetchIntegrityTests
{
    /// <summary>What every request here is answered with.</summary>
    private const string Body = "alert('Hello, world.');";

    private static readonly byte[] BodyBytes = SystemEncoding.UTF8.GetBytes(Body);

    private static readonly string Sha256 = Convert.ToBase64String(SHA256.HashData(BodyBytes));
    private static readonly string Sha384 = Convert.ToBase64String(SHA384.HashData(BodyBytes));
    private static readonly string Sha512 = Convert.ToBase64String(SHA512.HashData(BodyBytes));

    /// <summary>
    /// <c>{256}</c>, <c>{384}</c> and <c>{512}</c> stand for the right digest of each algorithm.
    /// </summary>
    private static string Expand(string metadata)
        => metadata
            .Replace("{256}", Sha256)
            .Replace("{384}", Sha384)
            .Replace("{512}", Sha512)
            .Replace("{256url}", Sha256.Replace('+', '-').Replace('/', '_'))
            .Replace("{256unpadded}", Sha256.TrimEnd('='))
            .Replace("{512urlunpadded}", Sha512.Replace('+', '-').Replace('/', '_').TrimEnd('='));

    [TestCase("")]
    [TestCase("sha256-{256}")]
    [TestCase("sha384-{384}")]
    [TestCase("sha512-{512}")]
    [TestCase("SHA256-{256}")]
    [TestCase("Sha512-{512}")]
    // Options after '?' are read and dropped.
    [TestCase("sha256-{256}?ct=application/javascript")]
    [TestCase("sha256-{256}?")]
    // An unknown algorithm is ignored, and metadata with no valid hash lets everything through.
    [TestCase("md5-deadbeef")]
    [TestCase("sha1-deadbeef sha3-256-deadbeef")]
    [TestCase("nonsense")]
    [TestCase("   ")]
    [TestCase("foo-{256} sha256-{256}")]
    // Only the strongest algorithm given counts.
    [TestCase("sha256-wrong sha512-{512}")]
    [TestCase("sha512-{512} sha384-wrong sha256-wrong")]
    // Several hashes of it are alternatives.
    [TestCase("sha256-wrong sha256-{256}")]
    [TestCase("sha256-{256} sha256-wrong")]
    // base64url, with and without padding.
    [TestCase("sha256-{256url}")]
    [TestCase("sha256-{256unpadded}")]
    [TestCase("sha512-{512urlunpadded}")]
    // Any ASCII whitespace separates two hashes.
    [TestCase("sha256-wrong\tsha256-{256}")]
    [TestCase("\nsha256-{256}\r\n")]
    public Task TheBytesMatch(string metadata) => DedicatedThread.RunAsync(() =>
    {
        FetchData(Expand(metadata)).Should().Be("ok:" + Body);
    });

    [TestCase("sha256-wrong")]
    [TestCase("sha256-{384}")]
    [TestCase("sha384-{256}")]
    // The stronger algorithm decides, and it is wrong.
    [TestCase("sha256-{256} sha512-wrong")]
    [TestCase("sha512-wrong sha384-{384}")]
    // A hash of a known algorithm without a value is metadata that nothing matches.
    [TestCase("sha256")]
    [TestCase("sha256-")]
    [TestCase("sha256-{256} sha512")]
    // A digest is compared case-sensitively, and in full.
    [TestCase("sha256-{256}x")]
    [TestCase("sha256-x{256}")]
    public Task TheBytesDoNotMatch(string metadata) => DedicatedThread.RunAsync(() =>
    {
        FetchData(Expand(metadata)).Should().Be("TypeError:Failed to fetch");
    });

    [Test]
    public Task ADigestInTheWrongCaseDoesNotMatch() => DedicatedThread.RunAsync(() =>
    {
        var swapped = new string(Sha256.Select(c => char.IsUpper(c) ? char.ToLowerInvariant(c) : char.ToUpperInvariant(c)).ToArray());

        FetchData("sha256-" + swapped).Should().Be("TypeError:Failed to fetch");
    });

    [Test]
    public Task ANetworkResponseWithTheRightHashIsDelivered() => DedicatedThread.RunAsync(() =>
    {
        var observer = new Recorder();
        var engine = WebEngine(new StubHandler(), fetch => fetch.Observer = observer);

        Fetch(engine, "https://example.org/", "sha384-" + Sha384).Should().Be("ok:" + Body);

        observer.Completed.Should().ContainSingle().Which.Should().Be(BodyBytes.Length);
        observer.Failures.Should().BeEmpty();
    });

    /// <summary>
    /// A mismatch is a network error: one <c>TypeError</c> for script, and the host learns why.
    /// </summary>
    [Test]
    public Task AMismatchIsATypeErrorAndTheHostLearnsWhy() => DedicatedThread.RunAsync(() =>
    {
        var observer = new Recorder();
        var engine = WebEngine(new StubHandler(), fetch => fetch.Observer = observer);
        engine.SetValue("integrity", "sha256-wrong");

        var error = engine.Evaluate("fetch('https://example.org/', { integrity }).then(() => null, e => e)")
            .UnwrapIfPromise(TestBudgets.WedgeCeiling);

        error.ToString().Should().Be("TypeError: Failed to fetch");
        JintException.TryGetClrException(new JavaScriptException(error), out var cause).Should().BeTrue();
        cause!.Message.Should().ContainAll("integrity", "https://example.org/");
        observer.Failures.Should().ContainSingle().Which.Should().Contain("integrity");
        observer.Completed.Should().BeEmpty();
    });

    /// <summary>
    /// "If response's body is null, then run processBodyError", which comes before the metadata is read: also hashes of
    /// algorithms nothing knows are too much for a response without a body.
    /// </summary>
    [TestCase("GET", 204)]
    [TestCase("GET", 205)]
    [TestCase("GET", 304)]
    [TestCase("HEAD", 200)]
    public Task AResponseWithoutABodyFailsWhenIntegrityIsGiven(string method, int status) => DedicatedThread.RunAsync(() =>
    {
        var engine = WebEngine(new StubHandler { Status = (HttpStatusCode) status });

        Fetch(engine, "https://example.org/", "md5-deadbeef", method).Should().Be("TypeError:Failed to fetch");
        Fetch(engine, "https://example.org/", "", method).Should().Be("ok:");
    });

    [Test]
    public Task AHeadRequestForADataUrlFailsWhenIntegrityIsGiven() => DedicatedThread.RunAsync(() =>
    {
        var engine = WebEngine(new StubHandler());

        Fetch(engine, "data:,abc", "md5-deadbeef", "HEAD").Should().Be("TypeError:Failed to fetch");
        Fetch(engine, "data:,abc", "", "HEAD").Should().Be("ok:");
    });

    [Test]
    public Task ABlobUrlIsChecked() => DedicatedThread.RunAsync(() =>
    {
        var engine = WebEngine(new StubHandler());
        engine.SetValue("text", Body);
        engine.Execute("var blobUrl = URL.createObjectURL(new Blob([text]));");
        var url = engine.Evaluate("blobUrl").AsString();

        Fetch(engine, url, "sha512-" + Sha512).Should().Be("ok:" + Body);
        Fetch(engine, url, "sha512-wrong").Should().Be("TypeError:Failed to fetch");
    });

    [Test]
    public Task ARedirectChecksTheBytesOfTheLastResponse() => DedicatedThread.RunAsync(() =>
    {
        var engine = WebEngine(new StubHandler { RedirectFrom = "https://example.org/old" });

        Fetch(engine, "https://example.org/old", "sha256-" + Sha256).Should().Be("ok:" + Body);
        Fetch(engine, "https://example.org/old", "sha256-wrong").Should().Be("TypeError:Failed to fetch");
    });

    /// <summary>Jint hands a manual redirect over as it came, so its bytes are the ones that are checked.</summary>
    [Test]
    public Task AManualRedirectChecksTheBytesItHandsOver() => DedicatedThread.RunAsync(() =>
    {
        var engine = WebEngine(new StubHandler { RedirectFrom = "https://example.org/old" });
        engine.SetValue("integrity", "sha256-" + Sha256);

        engine.Evaluate("fetch('https://example.org/old', { redirect: 'manual', integrity }).then(r => r.status, e => e.name)")
            .UnwrapIfPromise(TestBudgets.WedgeCeiling)
            .AsString().Should().Be("TypeError");
    });

    [Test]
    public Task AResponseTheObserverFulfillsIsCheckedToo() => DedicatedThread.RunAsync(() =>
    {
        var observer = new Recorder { Answer = static _ => FetchInterception.Fulfill(200, body: "substitute"u8.ToArray()) };
        var engine = WebEngine(new StubHandler(), fetch => fetch.Observer = observer);

        Fetch(engine, "https://example.org/", "sha256-" + Sha256).Should().Be("TypeError:Failed to fetch");
        Fetch(engine, "https://example.org/", "sha256-" + Convert.ToBase64String(SHA256.HashData("substitute"u8)))
            .Should().Be("ok:substitute");
    });

    /// <summary>The size of a body that a few of are too many for <see cref="LimitedEngine"/>.</summary>
    private const int LargeBody = 4 * 1024 * 1024;

    /// <summary>
    /// A verified body is held whole, and the engine's thread allocates none of it, so it is charged to the operation.
    /// </summary>
    [Test]
    public Task VerifiedBodiesCountTowardTheMemoryLimit() => DedicatedThread.RunAsync(() =>
    {
        var engine = LimitedEngine();

        var keepAll = () => engine.Evaluate("""
            (async () => {
                const kept = [];
                for (let i = 0; i < 16; i++) kept.push(await fetch('https://example.org/', { integrity: 'md5-x' }));
            })()
            """).UnwrapIfPromise(TestBudgets.WedgeCeiling);

        keepAll.Should().Throw<MemoryLimitExceededException>();
    });

    [Test]
    public Task AVerifiedBodyWithinTheMemoryLimitIsDelivered() => DedicatedThread.RunAsync(() =>
    {
        var engine = LimitedEngine();
        var memory = engine.Constraints.Find<MemoryLimitConstraint>()!;
        engine.SetValue("allocated", () => memory.AllocatedBytes);

        engine.Evaluate("fetch('https://example.org/', { integrity: 'md5-x' }).then(r => r.ok ? allocated() : -1)")
            .UnwrapIfPromise(TestBudgets.WedgeCeiling)
            .AsNumber().Should().BeGreaterThanOrEqualTo(LargeBody);
    });

    /// <summary>Each entry alone stays within the limit; one window around them adds them up.</summary>
    [Test]
    public Task VerifiedBodiesCountTowardTheMemoryLimitOfAWindow() => DedicatedThread.RunAsync(() =>
    {
        var engine = LimitedEngine();
        var memory = engine.Constraints.Find<MemoryLimitConstraint>()!;
        engine.Execute("var kept = [];");
        memory.Begin();
        var delivered = 0;

        var keepAll = () =>
        {
            for (; delivered < 16; delivered++)
            {
                engine.Evaluate("fetch('https://example.org/', { integrity: 'md5-x' }).then(r => { kept.push(r); })")
                    .UnwrapIfPromise(TestBudgets.WedgeCeiling);
            }
        };

        keepAll.Should().Throw<MemoryLimitExceededException>();
        delivered.Should().BeInRange(1, 7);
        memory.End();
    });

    /// <summary>
    /// The metadata is the script's, as long as it likes. A <c>data:</c> URL is checked inside the call of
    /// <c>fetch</c>, so what the check allocates is counted on this thread, and does not grow with the hashes.
    /// </summary>
    [TestCase("a ", "ok")]
    [TestCase("sha256-a ", "TypeError")]
    public Task LongMetadataIsNotCopiedPieceByPiece(string item, string ending) => DedicatedThread.RunAsync(() =>
    {
        var engine = WebEngine(new StubHandler());
        engine.Execute("function start(integrity) { return fetch('data:,abc', { integrity }).then(() => 'ok', e => e.name); }");
        var integrity = string.Concat(Enumerable.Repeat(item, 500_000));

        // The first call pays for what is made once.
        engine.Invoke("start", item).UnwrapIfPromise(TestBudgets.WedgeCeiling).AsString().Should().Be(ending);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var result = engine.Invoke("start", integrity).UnwrapIfPromise(TestBudgets.WedgeCeiling);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        result.AsString().Should().Be(ending);
        allocated.Should().BeLessThan(256 * 1024);
    });

    private static Engine LimitedEngine()
    {
        // Later, so that the body arrives on another thread, whose allocations are nobody's operation.
        var handler = new StubHandler { Bytes = new byte[LargeBody], Later = true };
        return new Engine(options => options
            .LimitMemory(32 * 1024 * 1024)
            .UseFetch(fetch => fetch.HttpClient = new HttpClient(handler)));
    }

    private static string FetchData(string integrity)
        => Fetch(WebEngine(new StubHandler()), "data:text/javascript;base64," + Convert.ToBase64String(BodyBytes), integrity);

    /// <summary><c>ok:</c> and the text of the response, or the name and message of the error.</summary>
    private static string Fetch(Engine engine, string url, string integrity, string method = "GET")
    {
        engine.SetValue("url", url);
        engine.SetValue("integrity", integrity);
        engine.SetValue("method", method);

        return engine.Evaluate("fetch(url, { method, integrity }).then(r => r.text()).then(t => 'ok:' + t, e => e.name + ':' + e.message)")
            .UnwrapIfPromise(TestBudgets.WedgeCeiling)
            .AsString();
    }

    private static Engine WebEngine(HttpMessageHandler handler, Action<Options.FetchOptions>? configure = null)
        => new(options => options.UseFetch(fetch =>
        {
            fetch.HttpClient = new HttpClient(handler);
            configure?.Invoke(fetch);
        }));

    private sealed class StubHandler : HttpMessageHandler
    {
        internal HttpStatusCode Status { get; init; } = HttpStatusCode.OK;

        internal byte[] Bytes { get; init; } = BodyBytes;

        /// <summary>Whether the answer comes later, as one from a network does.</summary>
        internal bool Later { get; init; }

        /// <summary>A URL that is answered with a redirect, whose body is not <see cref="Body"/>.</summary>
        internal string? RedirectFrom { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Later)
            {
                await Task.Delay(20, cancellationToken).ConfigureAwait(false);
            }

            if (string.Equals(request.RequestUri!.ToString(), RedirectFrom, StringComparison.Ordinal))
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found) { Content = new StringContent("moved") };
                redirect.Headers.TryAddWithoutValidation("location", "https://example.org/new");
                return redirect;
            }

            var empty = (int) Status is 204 or 205 or 304 || request.Method == HttpMethod.Head;
            return new HttpResponseMessage(Status) { Content = new ByteArrayContent(empty ? [] : Bytes) };
        }
    }

    private sealed class Recorder : FetchObserver
    {
        internal ConcurrentQueue<string> Failures { get; } = new();

        internal ConcurrentQueue<long> Completed { get; } = new();

        internal Func<ObservedFetchRequest, FetchInterception?>? Answer { get; init; }

        public override ValueTask<FetchInterception?> OnRequestAsync(ObservedFetchRequest request, CancellationToken cancellationToken)
            => new(Answer?.Invoke(request));

        public override void OnCompleted(FetchRequestId id, long bodyLength) => Completed.Enqueue(bodyLength);

        public override void OnFailed(FetchRequestId id, string reason, Exception? exception) => Failures.Enqueue(reason);
    }
}
#endif
