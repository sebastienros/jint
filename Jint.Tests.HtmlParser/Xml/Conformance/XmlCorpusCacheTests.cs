#nullable enable
using System.Net;

namespace Jint.Tests.HtmlParser.Xml.Conformance;

public class XmlCorpusCacheTests
{
    [Test]
    public async Task DeadlineCancelsStalledBodyAfterSuccessfulHeaders()
    {
        using var body = new StalledBody();
        using var handler = new CorpusHandler(body);
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };

        // The short deadline is the behavior under test; the outer wait only prevents a broken
        // cancellation implementation from wedging the test host.
        var download = XmlCorpusCache.DownloadAsync(client, "https://corpus.invalid/archive", TimeSpan.FromMilliseconds(100));
        try
        {
            await body.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(30));
            await Assert.CatchAsync<OperationCanceledException>(async () => await download.WaitAsync(TimeSpan.FromSeconds(30)));
            body.ReadToken.IsCancellationRequested.Should().BeTrue();
            body.Disposed.Should().BeTrue();
            handler.HeadersReturned.Should().BeTrue();
        }
        finally
        {
            body.Release.TrySetResult();
            try { await download; }
            catch (OperationCanceledException) { }
        }
    }

    [Test]
    public async Task DeadlineAlsoCancelsStalledHeaders()
    {
        using var handler = new CorpusHandler(null);
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var download = XmlCorpusCache.DownloadAsync(client, "https://corpus.invalid/archive", TimeSpan.FromMilliseconds(100));
        await Assert.CatchAsync<OperationCanceledException>(async () => await download.WaitAsync(TimeSpan.FromSeconds(30)));
        handler.RequestToken.IsCancellationRequested.Should().BeTrue();
        handler.HeadersReturned.Should().BeFalse();
    }

    [Test]
    public async Task CompletedBodyPreservesExactArchiveBytes()
    {
        byte[] bytes = [0, 1, 2, 13, 10, 255];
        using var handler = new CorpusHandler(new MemoryStream(bytes));
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var actual = await XmlCorpusCache.DownloadAsync(client, "https://corpus.invalid/archive", TimeSpan.FromSeconds(30));
        actual.Should().Equal(bytes);
    }

    [Test]
    public void CachedArchiveMustStillMatchItsDigest()
    {
        WithCacheFile(static (directory, path, bytes, digest) =>
        {
            XmlCorpusCache.TryReadVerified(path, digest).Should().BeNull();
            XmlCorpusCache.WriteAtomically(path, bytes);
            XmlCorpusCache.TryReadVerified(path, digest).Should().Equal(bytes);
            File.WriteAllBytes(path, [0, 1]);
            XmlCorpusCache.TryReadVerified(path, digest).Should().BeNull();
            XmlCorpusCache.WriteAtomically(path, bytes);
            XmlCorpusCache.TryReadVerified(path, digest).Should().Equal(bytes);
            System.IO.Directory.GetFiles(directory).Should().ContainSingle();
        });
    }

    /// <summary>The handle of a process that has just moved the file into place may delete it.</summary>
    [Test]
    public void AFileThatIsBeingMovedIntoPlaceIsReadAtOnce()
    {
        WithCacheFile(static (_, path, bytes, digest) =>
        {
            XmlCorpusCache.WriteAtomically(path, bytes);
            using var mover = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1, FileOptions.DeleteOnClose);

            XmlCorpusCache.TryReadVerified(path, digest, static () => Assert.Fail("the file was in use")).Should().Equal(bytes);
        });
    }

    /// <summary>The first attempt is refused while another handle has the file for itself.</summary>
    [Test]
    public void AFileThatIsInUseIsReadWhenItIsFree()
    {
        WithCacheFile(static (_, path, bytes, digest) =>
        {
            XmlCorpusCache.WriteAtomically(path, bytes);
            using var other = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);

            XmlCorpusCache.TryReadVerified(path, digest, other.Dispose).Should().Equal(bytes);
        });
    }

    private static void WithCacheFile(Action<string, string, byte[], string> test)
    {
        var directory = Path.Combine(Path.GetTempPath(), "jint-xml-cache-" + Guid.NewGuid().ToString("N"));
        byte[] bytes = [0, 1, 2, 255];
        try
        {
            test(directory, Path.Combine(directory, XmlCorpusCache.ArchiveFileName), bytes, XmlCorpusCache.Hash(bytes));
        }
        finally
        {
            if (System.IO.Directory.Exists(directory)) System.IO.Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class CorpusHandler(Stream? body) : HttpMessageHandler
    {
        internal CancellationToken RequestToken { get; private set; }
        internal bool HeadersReturned { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestToken = cancellationToken;
            if (body is null) await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            HeadersReturned = true;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body!) };
        }
    }

    private sealed class StalledBody : MemoryStream
    {
        internal TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal CancellationToken ReadToken { get; private set; }
        internal bool Disposed { get; private set; }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ReadToken = cancellationToken;
            ReadStarted.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return 0;
        }

        public override Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken)
            => CopyBodyAsync(destination, cancellationToken);

        private async Task CopyBodyAsync(Stream destination, CancellationToken cancellationToken)
        {
            var buffer = new byte[16];
            while (await ReadAsync(buffer.AsMemory(), cancellationToken) is var count && count != 0)
                await destination.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }
}
