using System.Runtime.InteropServices;
using Jint.Browser.Dom;
using Jint.HtmlParser;

namespace Jint.Browser.Runtime.Parsing;

// A drain can end early, by a limit or by a script's exception. What it had not handled stays queued here, and the
// next healthy page entry takes it up again. A catch that dropped it would lose a script, a style or an image.
internal sealed partial class ParserDriver
{
    private readonly Queue<Document> _pendingNativeDocuments = new();
    private readonly HashSet<Document> _pendingNativeDocumentSet = new(ReferenceEqualityComparer.Instance);
    private ResourceDrain _drain = new(interrupted: null);

    internal bool HasPendingNativeRecovery => !_disposed &&
        (_pendingNativeDocuments.Count != 0 || _drain.Active is not null || _drain.Records.Count != 0 || _pendingFrameDocuments.Count != 0 || HasPendingCssImportRecovery);

    // MetaCursor counts the facts of the record that a drain before this one has handled. A host that the parser gives a
    // shadow root has no record: it stands in the queue itself.
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct ResourceEnvelope(ResourceWatch Watch, MutationRecord? Record, bool ImageDelegated, int MetaCursor = 0,
        Element? ShadowHost = null);

    /// <summary>
    /// The records that wait and how far their delivery is. There is one, and one more for each time that frames load in
    /// the middle of a delivery (<see cref="LoadFramesDuringDrain"/>).
    /// </summary>
    private sealed class ResourceDrain(ResourceDrain? interrupted)
    {
        internal ResourceDrain? Interrupted { get; } = interrupted;
        internal readonly Queue<ResourceEnvelope> Records = new();
        internal ResourceEnvelope? Active;
        internal int MetaCursor;
        internal bool Draining;
        internal bool Recovering;
        internal List<Node>? Removed;

        internal bool TryActivate(out ResourceEnvelope entry)
        {
            if (Active is { } active) { entry = active; return true; }
            if (!Records.TryDequeue(out entry)) return false;
            Active = entry;
            MetaCursor = entry.MetaCursor;
            return true;
        }

        internal void Complete()
        {
            Active = null;
            MetaCursor = 0;
        }

        /// <summary>Hands what a limit left here to the drain that goes on.</summary>
        internal void MoveRecordsTo(ResourceDrain target)
        {
            if (Active is { } active) target.Records.Enqueue(active with { MetaCursor = MetaCursor });
            Complete();
            while (Records.TryDequeue(out var entry)) target.Records.Enqueue(entry);
        }

        internal void Clear()
        {
            if (Active is { } active) ClearCapturedDocuments(active);
            foreach (var entry in Records) ClearCapturedDocuments(entry);
            Complete();
            Records.Clear();
        }
    }

    private void EnlistNativeNotifications(Document document)
    {
        if (_pendingNativeDocumentSet.Add(document)) _pendingNativeDocuments.Enqueue(document);
    }

    /// <summary>
    /// Loads the frames that wait behind the parse of another one: before that parse waits for a script or a style sheet,
    /// so that the tasks that run meanwhile find them, and for a script of that parse that looks for them.
    /// </summary>
    internal void LoadWaitingFrames()
    {
        if (_firstWaitingFrame is not { } waiting) return;
        _firstWaitingFrame = null;
        try
        {
            RecoverNativeMutationNotifications();
            if (_drain.Draining || _drain.Recovering) LoadFramesDuringDrain();
        }
        finally { RestoreWaitingFrames(waiting); }
    }

    /// <summary>
    /// Loads the waiting frames when one of them gives the window of <paramref name="document"/> the name. A script reads
    /// many names that no frame has, and a load runs the scripts of the frames in the middle of it.
    /// </summary>
    internal void LoadWaitingFrames(Document document, string name)
    {
        for (var waiting = _firstWaitingFrame; waiting is not null; waiting = waiting.Next)
        {
            if (!ReferenceEquals(waiting.Value.Document, document) || waiting.Value.Frame.GetAttribute("name") != name ||
                !DomBrowsingContext.IsInTreeOf(_runtime.Dom, document, waiting.Value.Frame)) continue;
            LoadWaitingFrames();
            return;
        }
    }

    // A style sheet is fetched in the middle of a drain. The parse of a frame delivers records of its own, so it gets a drain
    // of its own, and the one that waits finds its state as it left it.
    private void LoadFramesDuringDrain()
    {
        var interrupted = _drain;
        _drain = new ResourceDrain(interrupted);
        try { PumpPendingFrameDocuments(); }
        finally
        {
            _drain.MoveRecordsTo(interrupted);
            _drain = interrupted;
        }
    }

    /// <summary>Recovers native scheduling only on a healthy, already budgeted page entry.</summary>
    internal void RecoverNativeMutationNotifications()
    {
        if (!HasPendingNativeRecovery || _drain.Recovering) return;
        var drain = _drain;
        drain.Recovering = true;
        try
        {
            while (_pendingNativeDocuments.TryPeek(out var document))
            {
                _runtime.Dom.CancellationToken.ThrowIfCancellationRequested();
                _runtime.Engine.Constraints.Check();
                document.FlushPendingMutationNotifications();
                // No callback between successful flush and removal. A reentrant same-document
                // capture stays enlisted throughout the flush, which consumes its new tickets too.
                _pendingNativeDocuments.Dequeue();
                _pendingNativeDocumentSet.Remove(document);
            }
            DrainResourceRecords();
            RecoverCssImportNotifications();
        }
        finally { drain.Recovering = false; }
        PumpPendingFrameDocuments();
    }

    private void ClearNativeRecovery()
    {
        foreach (var document in _pendingNativeDocuments) document.ClearPendingMutationNotifications();
        for (var drain = _drain; drain is not null; drain = drain.Interrupted) drain.Clear();
        _pendingNativeDocuments.Clear();
        _pendingNativeDocumentSet.Clear();
        foreach (var pending in _pendingFrameDocuments)
            if (ReferenceEquals(pending.Source.PendingFrame, pending)) pending.Source.PendingFrame = null;
        _pendingFrameDocuments.Clear();
        _firstWaitingFrame = null;
    }

    private static void ClearCapturedDocuments(ResourceEnvelope entry)
    {
        entry.Watch.Document.ClearPendingMutationNotifications();
        foreach (var fact in entry.Record?.HtmlMetaInsertions ?? []) fact.Document.ClearPendingMutationNotifications();
    }
}
