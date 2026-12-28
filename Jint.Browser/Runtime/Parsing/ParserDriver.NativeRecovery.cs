using System.Runtime.InteropServices;
using Jint.HtmlParser;

namespace Jint.Browser.Runtime.Parsing;

// A drain can end early, by a limit or by a script's exception. What it had not handled stays queued here, and the
// next healthy page entry takes it up again. A catch that dropped it would lose a script, a style or an image.
internal sealed partial class ParserDriver
{
    private readonly Queue<Document> _pendingNativeDocuments = new();
    private readonly HashSet<Document> _pendingNativeDocumentSet = new(ReferenceEqualityComparer.Instance);
    private ResourceEnvelope? _activeResourceRecord;
    private int _activeMetaCursor;
    private bool _drainingResourceRecords;
    private bool _recoveringNativeNotifications;

    internal bool HasPendingNativeRecovery => !_disposed &&
        (_pendingNativeDocuments.Count != 0 || _activeResourceRecord is not null || _resourceRecords.Count != 0 || _pendingFrameDocuments.Count != 0 || HasPendingCssImportRecovery);

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct ResourceEnvelope(ResourceWatch Watch, MutationRecord Record, bool ImageDelegated);

    private void EnlistNativeNotifications(Document document)
    {
        if (_pendingNativeDocumentSet.Add(document)) _pendingNativeDocuments.Enqueue(document);
    }

    /// <summary>
    /// Recovers at the start of a task or of a page request, which may come while the parse of a frame waits for a
    /// script. The frames behind that one load now, so that the turn finds their documents.
    /// </summary>
    internal void RecoverAtTurnStart()
    {
        var waiting = _firstWaitingFrame;
        _firstWaitingFrame = null;
        try { RecoverNativeMutationNotifications(); }
        finally { RestoreWaitingFrames(waiting); }
    }

    /// <summary>
    /// Loads the frames that wait behind the parse of another one, for a script of that parse that looks for them.
    /// </summary>
    internal void LoadWaitingFrames()
    {
        if (_firstWaitingFrame is not null) RecoverAtTurnStart();
    }

    /// <summary>Recovers native scheduling only on a healthy, already budgeted page entry.</summary>
    internal void RecoverNativeMutationNotifications()
    {
        if (!HasPendingNativeRecovery || _recoveringNativeNotifications) return;
        _recoveringNativeNotifications = true;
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
        finally { _recoveringNativeNotifications = false; }
        PumpPendingFrameDocuments();
    }

    private bool TryActivateResourceRecord(out ResourceEnvelope entry)
    {
        if (_activeResourceRecord is { } active) { entry = active; return true; }
        if (!_resourceRecords.TryDequeue(out entry)) return false;
        _activeResourceRecord = entry;
        _activeMetaCursor = 0;
        return true;
    }

    private void ClearNativeRecovery()
    {
        foreach (var document in _pendingNativeDocuments) document.ClearPendingMutationNotifications();
        if (_activeResourceRecord is { } active) ClearCapturedDocuments(active);
        foreach (var entry in _resourceRecords) ClearCapturedDocuments(entry);
        _pendingNativeDocuments.Clear();
        _pendingNativeDocumentSet.Clear();
        _activeResourceRecord = null;
        _activeMetaCursor = 0;
        foreach (var pending in _pendingFrameDocuments)
            if (ReferenceEquals(pending.Source.PendingFrame, pending)) pending.Source.PendingFrame = null;
        _pendingFrameDocuments.Clear();
        _firstWaitingFrame = null;
    }

    private static void ClearCapturedDocuments(ResourceEnvelope entry)
    {
        entry.Watch.Document.ClearPendingMutationNotifications();
        foreach (var fact in entry.Record.HtmlMetaInsertions) fact.Document.ClearPendingMutationNotifications();
    }
}
