using System.Runtime.CompilerServices;
using Jint.HtmlParser;

namespace Jint.Browser.Dom;

/// <summary>Browser-owned facts that can change without a native tree mutation.</summary>
internal static class BrowserSelectorSemanticRevision
{
    private static long _globalEpoch;

    internal static long GlobalEpoch => Volatile.Read(ref _globalEpoch);

    // A selector read on an untouched document neither allocates nor retains an engine.
    internal static ulong Read(Document document)
        => document._browserSemanticRevision;

    internal static void Advance(Document document)
    {
        // Saturation is permanent: no consumer may reuse a view captured at this value.
        if (document._browserSemanticRevision != ulong.MaxValue) document._browserSemanticRevision++;
        Interlocked.Increment(ref _globalEpoch);
    }
}
