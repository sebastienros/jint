#if NET8_0_OR_GREATER
#nullable enable
#pragma warning disable JINT0002 // The observer is a preview.

using System.Threading;
using System.Threading.Tasks;
using Jint.WebApi.Fetch;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// Has the garbage collected in the middle of the end of an evaluation cycle. The engine gives up a request that is in flight
/// when it has let go of the globals, the jobs and the timers of the cycle, and before it closes its message ports. It tells
/// the observer of the host at once, and that one collects.
/// </summary>
internal sealed class CollectionAtCycleEnd : FetchObserver
{
    /// <summary>Script that starts the request.</summary>
    internal const string Begin = "fetch('https://example.org/').catch(() => {});";

    internal bool HasRun { get; private set; }

    /// <summary>Call it right before the cycle ends: a request that has failed already would have collected too early.</summary>
    internal void ExpectNow() => HasRun.Should().BeFalse();

    internal void Install(Options options) => options.UseFetch(fetch => fetch.Observer = this);

    /// <summary>Keeps the request in flight, so nothing goes to the network.</summary>
    public override async ValueTask<FetchInterception?> OnRequestAsync(ObservedFetchRequest request, CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        return null;
    }

    public override void OnFailed(FetchRequestId id, string reason, Exception? exception)
    {
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        HasRun = true;
    }
}
#endif
