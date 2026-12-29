#if NET8_0_OR_GREATER
#nullable enable

using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Jint.Tests.Runtime.WebApi;

/// <summary>
/// https://html.spec.whatwg.org/multipage/document-lifecycle.html#abort-a-document cancels the requests of a document and drops
/// their tasks: script goes on and hears nothing of them.
/// </summary>
public class DiscardRequestsTests
{
    [Test]
    public Task TheRequestsEndAndScriptHearsNothing() => DedicatedThread.RunAsync(() =>
    {
        var handler = new HeldHandler();
        using var client = new HttpClient(handler);
        using var engine = new Engine(options =>
        {
            options.UseFetch(fetch => fetch.HttpClient = client);
            options.UseXmlHttpRequest(fetch => fetch.HttpClient = client);
        });
        engine.Execute("""
            var log = [];
            fetch('https://example.org/headers').then(() => log.push('fetch'), () => log.push('fetch failed'));
            fetch('https://example.org/body').then(r => { log.push('head'); return r.text(); }).then(() => log.push('text'), () => log.push('text failed'));
            var xhr = new XMLHttpRequest();
            xhr.open('GET', 'https://example.org/headers');
            for (const type of ['readystatechange', 'abort', 'error', 'timeout', 'load', 'loadend']) xhr.addEventListener(type, () => log.push(type));
            xhr.send();
            """);
        Pump(engine, () => Volatile.Read(ref handler.Waiting) == 3);
        Pump(engine, () => engine.Evaluate("log.length").AsNumber() == 1);

        engine._webApi!.DiscardRequests();

        Pump(engine, () => Volatile.Read(ref handler.Cancelled) == 3);
        engine.Execute("fetch('https://example.org/new').then(r => r.text()).then(text => log.push(text)); void 0;");
        Pump(engine, () => engine.Evaluate("log.length").AsNumber() > 1);
        engine.Evaluate("log.join()").AsString().Should().Be("head,ok");
        engine.Evaluate("xhr.readyState").AsNumber().Should().Be(1);
    });

    private static void Pump(Engine engine, Func<bool> until)
        => SpinWait.SpinUntil(() =>
        {
            engine.Tasks.ProcessTasks();
            return until();
        }, TestBudgets.WedgeCeiling).Should().BeTrue();

    /// <summary>Answers <c>/new</c>, and lets the headers or the body of the others wait until they are cancelled.</summary>
    private sealed class HeldHandler : HttpMessageHandler
    {
        internal int Waiting;
        internal int Cancelled;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/new":
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok") };
                case "/body":
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new HeldStream(this)) };
                default:
                    await WaitAsync(cancellationToken).ConfigureAwait(false);
                    throw new InvalidOperationException();
            }
        }

        internal async Task WaitAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Waiting);
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Increment(ref Cancelled);
            }
        }
    }

    private sealed class HeldStream(HeldHandler handler) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await handler.WaitAsync(cancellationToken).ConfigureAwait(false);
            return 0;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush() => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
#endif
