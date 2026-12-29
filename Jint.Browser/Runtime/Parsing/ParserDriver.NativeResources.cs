using System.Runtime.CompilerServices;
using Jint.Browser.Dom;
using Jint.Browser.Styling;
using Jint.HtmlParser;
using Jint.HtmlParser.Css.Values;

namespace Jint.Browser.Runtime.Parsing;

// Which resources a document needs, found from native mutation records. A record arrives in the middle of a tree
// change, so the callback only queues it; a drain reads the tree, fetches and runs script once the change is over.
// The document watch leaves out ordinary text, so that parsing costs nothing here.
internal sealed partial class ParserDriver
{
    private readonly ConditionalWeakTable<Node, ResourceWatch> _resourceWatches = new();
    private readonly List<WeakReference<ResourceWatch>> _resourceWatchReferences = [];
    private readonly HashSet<Element> _pendingStyleCompletions = [];
    private readonly ConditionalWeakTable<Element, ResourceSource> _resourceSources = new();
    private readonly LinkedList<PendingFrameDocument> _pendingFrameDocuments = new();
    private LinkedListNode<PendingFrameDocument>? _firstWaitingFrame;
    private readonly HashSet<Element> _inlineStyles = [];
    private readonly HashSet<Element> _changedScripts = [];
    private readonly List<WeakReference<MutationSubscription>> _scriptSubscriptions = [];
    private bool _scriptChangesPosted;
    private int _scriptAttachmentsUntilSweep = 64;
    private int _resourceAttachmentsUntilSweep = 64;
    private uint _resourceRecordChecks;

    private sealed class ResourceWatch(Node root, Document document, MutationSubscription subscription)
    {
        internal Node Root { get; } = root;
        internal Document Document { get; } = document;
        internal MutationSubscription Subscription { get; } = subscription;
        internal bool Active = true;
        internal bool Posted;
        internal bool Deferred;
        // The queued drain, built once per watch: posting a fresh closure for every mutation turn allocated a
        // closure and a delegate each time. It holds the driver weakly, as the subscription's callbacks do.
        internal Action? DrainTask;
    }

    private sealed class ResourceSource
    {
        internal PendingFrameDocument? PendingFrame;
        internal object? LocationNavigation;
        internal object? FrameNavigation;
        internal string? Signature;
        internal Document? FrameOwner;
        internal object? StyleRequest;
        internal Document? StyleRequestDocument;
        internal Node? StyleRequestRoot;
        internal bool StyleLoaded;
        internal bool ModuleStarted;
        internal bool RunsInOrder;
        internal MutationSubscription? ScriptSubscription;
    }

    private sealed class PendingFrameDocument(Element frame, Document document, DomBrowsingContext context, ResourceSource source)
    {
        internal Element Frame { get; } = frame;
        internal Document Document { get; } = document;
        internal DomBrowsingContext Context { get; } = context;
        internal ResourceSource Source { get; } = source;
        internal bool Preparing;
    }

    private ResourceWatch WatchDocument(Document document) => WatchResourceRoot(document);

    private ResourceWatch WatchResourceRoot(Node root)
    {
        var document = root as Document ?? root.OwnerDocument!;
        if (_resourceWatches.TryGetValue(root, out var existing))
        {
            if (ReferenceEquals(existing.Document, document)) return existing;
            RetireResourceWatch(existing);
        }
        var imageSource = root is Element { NamespaceUri: Namespaces.Html, LocalName: "img" or "input" };
        var subscription = document.ObserveMutations(root, new MutationObserverOptions
        {
            ChildList = !imageSource,
            CharacterData = !imageSource,
            Attributes = true,
            Subtree = !imageSource,
            AttributeFilter = imageSource ? ["src", "srcset", "sizes", "type"]
                : ["src", "srcdoc", "srcset", "sizes", "href", "rel", "type", "media"]
        });
        var watch = new ResourceWatch(root, document, subscription);
        var weak = new WeakReference<ParserDriver>(this);
        watch.DrainTask = () =>
        {
            if (weak.TryGetTarget(out var driver)) driver.RunQueuedResourceDrain(watch);
        };
        if (!imageSource)
        {
            subscription.CaptureHtmlMetaInsertions = true;
            // Text runs outside style/script cannot start a fetch or change a sheet; skip their records.
            subscription.OmitInertCharacterRecords = true;
            subscription.CreateCaptureWork = () =>
            {
                if (!weak.TryGetTarget(out var driver) || driver._disposed) return (null, default);
                // Enlist both identities before any budget check can reject the preparation. A
                // moved watched root can publish a ticket in its current document before retirement.
                driver.EnlistNativeNotifications(watch.Document);
                if ((watch.Root as Document ?? watch.Root.OwnerDocument) is { } current)
                    driver.EnlistNativeNotifications(current);
                return (driver._runtime.Dom.NativeReadCheckpoint, driver._runtime.Dom.CancellationToken);
            };
        }
        subscription.PendingRecord = pending =>
        {
            // Freeze cross-root order at arrival. No tree reads, fetch, CSS or script here.
            if (!weak.TryGetTarget(out var driver)) { watch.Subscription.Dispose(); return; }
            if (driver._disposed || !watch.Active) return;
            foreach (var record in pending.TakeRecords()) driver.CaptureResourceRecord(watch, record);
            driver.QueueResourceDrain(watch);
        };
        _resourceWatches.Add(root, watch);
        _resourceWatchReferences.Add(new(watch));
        if (--_resourceAttachmentsUntilSweep == 0) CompactResourceWatches();
        return watch;
    }

    private void CaptureResourceRecord(ResourceWatch watch, MutationRecord record)
    {
        // HTML's stylesheet request is superseded by a later trigger, even when deferred
        // delivery observes the same URL again. Retire its identity at immutable record arrival;
        // a fetching drain must not publish the old response while the replacement waits in FIFO.
        // https://html.spec.whatwg.org/multipage/links.html#link-type-stylesheet
        if (record.Kind == MutationRecordKind.Attributes && record.AttributeNamespace is null &&
            record.AttributeName is "href" or "rel" or "type" &&
            record.Target is Element { NamespaceUri: Namespaces.Html, LocalName: "link" } link &&
            _resourceSources.TryGetValue(link, out var source) &&
            ReferenceEquals(source.StyleRequestDocument, watch.Document) &&
            ReferenceEquals(source.StyleRequestRoot, watch.Root))
        {
            NativeCssStyleSheets.InvalidateImportSourceAtArrival(watch.Document, link);
            InvalidateStyleRequest(source);
        }
        // Freeze delegation on arrival: a later mutator can install an image watch before
        // delivery, but that new subscription did not observe this earlier document record.
        var delegated = watch.Root is not Element && record.Kind == MutationRecordKind.Attributes &&
            record.Target is Element element && _resourceWatches.TryGetValue(element, out var imageWatch) &&
            imageWatch.Active && ReferenceEquals(imageWatch.Document, watch.Document);
        if (_drain.Draining && record is { Kind: MutationRecordKind.ChildList, TargetWasConnected: true, RemovedNodes.Count: > 0 })
            (_drain.Removed ??= []).AddRange(record.RemovedNodes);
        _drain.Records.Enqueue(new(watch, record, delegated));
    }

    private void RetireResourceWatch(ResourceWatch watch)
    {
        watch.Active = false;
        watch.Subscription.Dispose();
        if (_resourceWatches.TryGetValue(watch.Root, out var current) && ReferenceEquals(current, watch))
            _resourceWatches.Remove(watch.Root);
    }

    private void RetireDocumentWatches(Document document) => CompactResourceWatches(document);

    private void CompactResourceWatches(Document? retiringDocument = null)
    {
        var consumed = 0;
        var survivors = 0;
        try
        {
            for (; consumed < _resourceWatchReferences.Count; consumed++)
            {
                _runtime.Engine.Constraints.Check();
                var reference = _resourceWatchReferences[consumed];
                if (!reference.TryGetTarget(out var watch) || !watch.Active) continue;
                if (retiringDocument is not null && ReferenceEquals(watch.Document, retiringDocument))
                {
                    RetireResourceWatch(watch);
                    continue;
                }
                _resourceWatchReferences[survivors++] = reference;
            }
        }
        finally
        {
            // Preserve the untouched suffix when a checkpoint throws during this forward pass.
            _resourceWatchReferences.RemoveRange(survivors, consumed - survivors);
            _resourceAttachmentsUntilSweep = Math.Max(64, _resourceWatchReferences.Count);
        }
    }

    internal void WatchShadowRoot(ShadowRoot root)
    {
        if (_disposed) return;
        var known = _resourceWatches.TryGetValue(root, out var watch) && ReferenceEquals(watch.Document, root.OwnerDocument);
        WatchResourceRoot(root);
        if (!known) ProcessResourceSubtree(root, new HashSet<Node>(ReferenceEqualityComparer.Instance));
    }

    internal void EnsureWatchingNode(Node node)
    {
        if (_disposed) return;
        // HTML's image data updates also apply to detached images in an active document.
        // Install before the write so Attr/NamedNodeMap and reflected setters share one lane.
        if (node is Element { NamespaceUri: Namespaces.Html, LocalName: "img" or "input" } image &&
            PageRuntime.FindBrowsingContext(_runtime.Engine, image.OwnerDocument!) is not null)
            WatchResourceRoot(image);
        var root = ShadowTree.GetRoot(node, composed: false, _runtime.Dom.NativeReadCheckpoint, _cancellationToken);
        if (root is ShadowRoot shadow && IsResourceConnected(shadow.Host)) WatchShadowRoot(shadow);
    }

    // The parser is about to give the host a shadow root, and that leaves no mutation record. The place in the queue keeps the
    // resources of the root in the order of the parser. When the host has a record in the same step, the walk of that record
    // has found the root already. The content of a template has no watch and loads nothing.
    private void RecordCandidateShadowHost(Element host)
    {
        if (_resourceWatches.TryGetValue(host.OwnerDocument!, out var watch))
            _drain.Records.Enqueue(new(watch, Record: null, ImageDelegated: false, ShadowHost: host));
    }

    private void QueueResourceDrain(ResourceWatch watch)
    {
        if (watch.Posted) return;
        watch.Posted = true;
        _runtime.Engine.Tasks.Post(watch.DrainTask!);
    }

    private void RunQueuedResourceDrain(ResourceWatch watch)
    {
        watch.Posted = false;
        if (_disposed || !watch.Active) return;
        if (_nativeParses.ContainsKey(watch.Document)) { watch.Deferred = true; return; }
        DrainResourceRecords();
        InstallInlineStyles(watch.Document);
    }

    internal void CompleteNativeMutation(Node node)
    {
        var document = node as Document ?? node.OwnerDocument;
        if (!_disposed && document is not null)
        {
            EnsureWatchingNode(node);
            DrainResourceRecords();
            InstallInlineStyles(document);
            DrainScriptChanges(document);
        }
    }

    private void ProcessResourceRecords(NativeParse parse)
    {
        WatchDocument(parse.Document);
        DrainResourceRecords();
    }

    private void DrainResourceRecords()
    {
        // The drain that a style sheet interrupts is the current one again when its fetch has ended.
        var drain = _drain;
        if (drain.Draining) { DestroyRemovedFrames(); return; }
        if (drain.Active is null && drain.Records.Count == 0 && _pendingFrameDocuments.Count == 0) return;
        drain.Draining = true;
        try
        {
            // The arrival queue preserves order across ordinary roots and nested page turns.
            var seen = new HashSet<Node>(ReferenceEqualityComparer.Instance);
            var delivered = new HashSet<ResourceWatch>(ReferenceEqualityComparer.Instance);
            while (drain.TryActivate(out var entry))
            {
                if (entry.Record is not { } record)
                {
                    _runtime.Engine.Constraints.Check();
                    if (entry.Watch.Active && entry.ShadowHost!.AttachedShadowRoot is { } root)
                    {
                        WatchResourceRoot(root);
                        ProcessResourceSubtree(root, seen);
                    }
                    drain.Complete();
                    continue;
                }
                var facts = record.HtmlMetaInsertions;
                while (drain.MetaCursor < facts.Count)
                {
                    _runtime.Dom.CancellationToken.ThrowIfCancellationRequested();
                    _runtime.Engine.Constraints.Check();
                    var fact = facts[drain.MetaCursor];
                    NativeCssStyleSheets.SetDefaultStyle(_runtime.Dom.RealmOfDocument(fact.Document), fact.Document, fact.Content);
                    // The selector fact committed; a later resource walk must not replay it on retry.
                    drain.MetaCursor++;
                }
                ProcessResourceRecord(entry, record, seen, delivered);
                drain.Complete();
            }
        }
        finally
        {
            drain.Draining = false;
            drain.Removed = null;
        }
        if (!drain.Recovering) PumpPendingFrameDocuments();
    }

    // The drain can wait for a style sheet and run tasks meanwhile. The record of a frame that such a task removes stands in
    // the queue behind that style sheet, but the frame is gone for the next line of the task.
    private void DestroyRemovedFrames()
    {
        if (_drain.Removed is not { } removed) return;
        _drain.Removed = null;
        foreach (var node in removed) DisassociateResourceSubtree(node, node.OwnerDocument!, seen: null);
    }

    private void PumpPendingFrameDocuments()
    {
        if (_pendingFrameDocuments.Count == 0 || _drain.Draining || _drain.Recovering || _drain.Active is not null) return;
        // A child parser must be able to deliver its own resources before running a script. Start
        // frame documents after releasing both recovery owners, never on failure unwind. Preparation
        // retains the front entry until LoadFrame transfers it into a committed navigation.
        while (true)
        {
            _runtime.Dom.CancellationToken.ThrowIfCancellationRequested();
            _runtime.Engine.Constraints.Check();
            _runtime.Dom.CancellationToken.ThrowIfCancellationRequested();
            if (_pendingFrameDocuments.First is not { } first || ReferenceEquals(first, _firstWaitingFrame) || first.Value.Preparing) return;
            var pending = first.Value;
            if (!CurrentFrameRequest(pending)) { CompleteFrameRequest(pending); continue; }
            pending.Preparing = true;
            try { LoadFrame(pending.Frame, pending); }
            finally { pending.Preparing = false; }
        }
    }

    // One step of the parser can insert several frames, and they load one after the other. While one of them parses, the
    // ones after it wait. Their fetch would run tasks before the parser has given this document its body, and their
    // scripts would run before its own. A frame that this parse inserts goes in front of them.
    // https://html.spec.whatwg.org/multipage/document-sequences.html#create-a-new-child-navigable
    private void ParseFrame(Document document, string markup, bool isSrcdoc)
    {
        var waiting = _firstWaitingFrame;
        _firstWaitingFrame = _pendingFrameDocuments.First;
        try { Parse(document, markup, isSrcdoc); }
        finally { RestoreWaitingFrames(waiting); }
    }

    // A wait in between can have loaded the frame that was the first to wait.
    private void RestoreWaitingFrames(LinkedListNode<PendingFrameDocument>? waiting)
    {
        if (waiting is not { List: null }) _firstWaitingFrame = waiting;
    }

    private void EnqueueFrameDocument(PendingFrameDocument pending)
    {
        if (_firstWaitingFrame is null) _pendingFrameDocuments.AddLast(pending);
        else _pendingFrameDocuments.AddBefore(_firstWaitingFrame, pending);
    }

    private bool CurrentFrameRequest(PendingFrameDocument pending)
        => !_disposed && ReferenceEquals(pending.Source.PendingFrame, pending) &&
            ReferenceEquals(pending.Frame.OwnerDocument, pending.Document) &&
            ReferenceEquals(pending.Context.Active, pending.Document) &&
            ReferenceEquals(PageRuntime.FindBrowsingContext(_runtime.Engine, pending.Document), _runtime);

    private void CompleteFrameRequest(PendingFrameDocument pending)
    {
        if (_pendingFrameDocuments.First is { } first && ReferenceEquals(first.Value, pending))
        {
            if (ReferenceEquals(first, _firstWaitingFrame)) _firstWaitingFrame = first.Next;
            _pendingFrameDocuments.RemoveFirst();
        }
        if (ReferenceEquals(pending.Source.PendingFrame, pending)) pending.Source.PendingFrame = null;
        pending.Preparing = false;
    }

    private void ProcessResourceRecord(ResourceEnvelope entry, MutationRecord record, HashSet<Node> seen, HashSet<ResourceWatch> delivered)
    {
        // A parser slice delivers a record per inserted node; the drain loop's own checks bound it.
        if ((++_resourceRecordChecks & 15) == 0) _runtime.Engine.Constraints.Check();
        if (entry.Watch.Active && delivered.Add(entry.Watch))
        {
            // Capture happens on arrival; transient observation ends at this safe delivery boundary.
            foreach (var remaining in entry.Watch.Subscription.TakeRecordsForDelivery())
                CaptureResourceRecord(entry.Watch, remaining);
        }
        if (!entry.Watch.Active)
        {
            if (record.Kind == MutationRecordKind.ChildList && record.TargetWasConnected)
                foreach (var removed in record.RemovedNodes) DisassociateResourceSubtree(removed, entry.Watch.Document, seen);
            return;
        }
        if (record.Kind == MutationRecordKind.ChildList)
        {
            if (!record.TargetWasConnected) return;
            if (record.Target is Element { NamespaceUri: Namespaces.Html, LocalName: "script" } script)
                ProcessResourceElement(script);
            var removedNodes = record.RemovedNodes;
            for (var i = 0; i < removedNodes.Count; i++) DisassociateResourceSubtree(removedNodes[i], entry.Watch.Document, seen);
            var addedNodes = record.AddedNodes;
            for (var i = 0; i < addedNodes.Count; i++) ProcessResourceSubtree(addedNodes[i], seen);
            if (record.Target is Element { LocalName: "style", NamespaceUri: Namespaces.Html or Namespaces.Svg } style)
            {
                NativeCssStyleSheets.DisassociateOwner(_runtime.Dom.RealmOfDocument(entry.Watch.Document), entry.Watch.Document, style);
                ProcessResourceElement(style);
            }
        }
        else if (record.Kind == MutationRecordKind.CharacterData)
        {
            // A style block reads its child text content: only a direct child's data can change it.
            // https://html.spec.whatwg.org/multipage/semantics.html#update-a-style-block
            if (record.Target.ParentNode is Element { LocalName: "style", NamespaceUri: Namespaces.Html or Namespaces.Svg } style)
            {
                NativeCssStyleSheets.DisassociateOwner(_runtime.Dom.RealmOfDocument(entry.Watch.Document), entry.Watch.Document, style);
                ProcessResourceElement(style);
            }
        }
        else if (record.Kind == MutationRecordKind.Attributes && record.Target is Element element &&
            record.AttributeNamespace is null)
        {
            if (entry.Watch.Root is Element && !ReferenceEquals(element.OwnerDocument, entry.Watch.Document)) return;
            // The element-owned image subscription captures this write as well. Its arrival is
            // guaranteed before the native call returns; process it once, including failed requests.
            if (entry.ImageDelegated) return;
            if (element is { NamespaceUri: Namespaces.Html, LocalName: "script" }
                && (record.AttributeName != "src" || Attribute(element, "src") is null)) return;
            if (element is { LocalName: "style", NamespaceUri: Namespaces.Html or Namespaces.Svg })
            {
                if (record.AttributeName == "type")
                {
                    NativeCssStyleSheets.DisassociateOwner(_runtime.Dom.RealmOfDocument(entry.Watch.Document), entry.Watch.Document, element);
                    ProcessResourceElement(element);
                }
                // Media metadata is read by the producer; it must not replace authored CSSOM rules.
            }
            else ProcessResourceElement(element);
        }
    }

    private void ProcessResources(Document document)
    {
        ProcessResourceSubtree(document, new HashSet<Node>(ReferenceEqualityComparer.Instance));
        InstallInlineStyles(document);
    }

    private void ProcessResourceSubtree(Node root, HashSet<Node> seen)
    {
        if (root.FirstChild is null && root is not Element { AttachedShadowRoot: not null })
        {
            // Most parser records add one childless node; no traversal state is needed. Character
            // data is never a resource and never has one below it, so it takes no seen entry.
            if (root is Element leaf && seen.Add(root)) ProcessResourceElement(leaf);
            return;
        }
        // Processing an element can load a frame and re-enter; a nested walk allocates its own stack.
        var pending = _resourceWalk ?? new Stack<Node>();
        _resourceWalk = null;
        try
        {
            WalkResourceSubtree(root, seen, pending);
        }
        finally
        {
            pending.Clear();
            _resourceWalk = pending;
        }
    }

    private Stack<Node>? _resourceWalk;

    private void WalkResourceSubtree(Node root, HashSet<Node> seen, Stack<Node> pending)
    {
        pending.Push(root);
        var steps = 0;
        while (pending.TryPop(out var node))
        {
            if ((++steps & 255) == 0) _runtime.Engine.Constraints.Check();
            // Added-node records overlap within one parser slice. Visit each real node once.
            if (!seen.Add(node)) continue;
            var element = node as Element;
            if (element is not null) ProcessResourceElement(element);
            for (var child = node.LastChild; child is not null; child = child.PreviousSibling)
            {
                if ((++steps & 255) == 0) _runtime.Engine.Constraints.Check();
                // Only elements can be resources or hold them; shadow roots are pushed below.
                if (child is Element) pending.Push(child);
            }
            // On top of the children: https://dom.spec.whatwg.org/#concept-shadow-including-tree-order
            if (element?.AttachedShadowRoot is { } shadow)
            {
                WatchResourceRoot(shadow);
                pending.Push(shadow);
            }
        }
        _runtime.Engine.Constraints.Check();
    }

    // Without a set of seen nodes it ends the frames only, and leaves the rest to the walk of the record itself.
    private void DisassociateResourceSubtree(Node root, Document document, HashSet<Node>? seen)
    {
        var pending = new Stack<Node>();
        pending.Push(root);
        while (pending.TryPop(out var node))
        {
            _runtime.Engine.Constraints.Check();
            seen?.Remove(node);
            if (seen is not null && node is ShadowRoot shadowRoot && _resourceWatches.TryGetValue(node, out var watch) &&
                ReferenceEquals(watch.Document, document) &&
                !(ReferenceEquals(shadowRoot.OwnerDocument, document) &&
                  ReferenceEquals(shadowRoot.Host.AttachedShadowRoot, shadowRoot) && IsResourceConnected(shadowRoot.Host)))
                RetireResourceWatch(watch);
            if (node is Element element)
            {
                if (DomFrameMembers.IsFrame(element)) DestroyChildNavigable(element);
                if (seen is not null && (element.LocalName == "style" && element.NamespaceUri is Namespaces.Html or Namespaces.Svg ||
                    element is { LocalName: "link", NamespaceUri: Namespaces.Html }))
                {
                    var preserve = element.LocalName == "link" &&
                        _resourceSources.TryGetValue(element, out var current) && current.StyleLoaded &&
                        ReferenceEquals(current.StyleRequestDocument, document) && current.StyleRequest is { } request &&
                        CurrentStyleSheetSource(element, document, current, request, current.Signature);
                    // A move completed before delivery can retain its sheet and edited CSSOM rules.
                    // A separately delivered detached state, changed root, URL or owner still invalidates.
                    if (!preserve)
                    {
                        NativeCssStyleSheets.DisassociateOwner(_runtime.Dom.RealmOfDocument(document), document, element);
                        if (_resourceSources.TryGetValue(element, out var source) &&
                            ReferenceEquals(source.StyleRequestDocument, document)) InvalidateStyleRequest(source);
                    }
                }
                if (element.AttachedShadowRoot is { } shadow) pending.Push(shadow);
            }
            for (var child = node.LastChild; child is not null; child = child.PreviousSibling)
            {
                _runtime.Engine.Constraints.Check();
                pending.Push(child);
            }
        }
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/document-sequences.html#destroy-a-child-navigable: a frame that leaves its
    /// document takes its browsing context with it. One that comes back, or only moves, loads its document again.
    /// </summary>
    /// <remarks>
    /// The frames inside need no walk: a context whose container is not active is not either. One that is moved out of there
    /// later leaves no record, so <see cref="LoadFrame"/> asks for the document it was loaded in.
    /// </remarks>
    private void DestroyChildNavigable(Element frame)
    {
        if (_resourceSources.TryGetValue(frame, out var source))
        {
            // A fetch or a navigation on its way must not give the removed frame a document.
            source.Signature = null;
            source.FrameNavigation = null;
            source.LocationNavigation = null;
            DomBrowsingContext.Of(source.FrameOwner)?.RemoveRefusedFrame(frame);
        }
        if (DomBrowsingContext.OfFrame(frame) is not { } context) return;
        if (context.Active is { } document) RetireDocumentWatches(document);
        var container = context.Parent?.FrameElement;
        context.Dispose();
        EndWorkOfInactiveDocuments();
        // The document around it can have waited for this one only. A task, because this can be in the middle of a change to
        // the tree.
        if (container is not null) QueueResourceEvent(container, "load", afterParse: true);
    }

    private void ProcessResourceElement(Element element)
    {
        if (element.LocalName == "style" && element.NamespaceUri is Namespaces.Html or Namespaces.Svg)
        {
            NativeCssStyleSheets.PrepareOwner(_runtime.Dom.RealmOfDocument(element.OwnerDocument!), element);
            _inlineStyles.Add(element);
            InstallInlineStyle(element);
            return;
        }
        if (element.NamespaceUri != Namespaces.Html) return;
        switch (element.LocalName)
        {
            case "link":
                LoadStyleSheet(element);
                return;
            case "iframe" or "frame":
                if (_drain.Draining)
                {
                    if (element.OwnerDocument is { } document && DomBrowsingContext.Of(document) is { } context &&
                        ReferenceEquals(PageRuntime.FindBrowsingContext(_runtime.Engine, document), _runtime))
                    {
                        var source = _resourceSources.GetValue(element, static _ => new ResourceSource());
                        if (source.PendingFrame is not { } current || current.Preparing || !ReferenceEquals(current.Document, document))
                        {
                            var pending = new PendingFrameDocument(element, document, context, source);
                            source.PendingFrame = pending;
                            EnqueueFrameDocument(pending);
                        }
                    }
                }
                else LoadFrame(element);
                return;
            case "embed":
                // HTML §4.8.6 needs a plugin host. Preserve the refused reference in the request
                // log without opening a transport or announcing a resource event.
                var requested = Attribute(element, "src");
                if (!IsResourceConnected(element)) return;
                var reference = _resourceSources.GetValue(element, static _ => new ResourceSource());
                if (reference.Signature == requested) return;
                if (!string.IsNullOrEmpty(requested))
                    _requests.RecordNotFetched(requested, RequestInitiator.Subresource, PageRequestKind.Other,
                        "an <embed> is not fetched: no plugin host is available");
                reference.Signature = requested;
                return;
            case "img":
                FetchImage(element, Attribute(element, "src") ?? "");
                return;
            case "input" when HtmlInputTypes.Parse(Attribute(element, "type")) == HtmlInputType.Image:
                FetchImage(element, Attribute(element, "src") ?? "");
                return;
            case "script":
                // The HTML tokenizer's own request prepares parser-inserted scripts.
                if (_xmlParsingDocuments.Contains(element.OwnerDocument!))
                    element.GetHtmlState()!.Script!.AlreadyStarted = true;
                else if (!element.GetHtmlState()!.Script!.ParserInserted)
                {
                    ObserveUnstartedScript(element);
                    PrepareDynamicScript(element);
                }
                return;
        }
    }

    private bool IsResourceConnected(Element element)
        => ShadowTree.GetRoot(element, composed: true, _runtime.Dom.NativeReadCheckpoint, _cancellationToken) is Document;

    private bool StyleIsPending(Element style) => _pendingStyleCompletions.Contains(style) ||
        style.OwnerDocument is { } document && _nativeParses.TryGetValue(document, out var parse) && parse.Session.IsStyleOpen(style);

    private void InstallInlineStyle(Element style)
    {
        if (StyleIsPending(style)) return;
        _inlineStyles.Remove(style);
        if (style.OwnerDocument is { } document && IsResourceConnected(style))
        {
            var work = new CssValueWork(_cancellationToken, _runtime.Engine.Constraints.Check);
            if (NativeCssStyleSheets.EligibleOwner(style, new DomReadWork(work.Charge, work.Token), work))
            {
                WatchInlineImportSource(style, document);
                NativeCssStyleSheets.Install(_runtime.Dom.RealmOfDocument(document), style,
                    TextOf(style), DomDocumentState.Of(document).Url);
                var result = LoadCssImports(style,
                    () => ReferenceEquals(style.OwnerDocument, document) && IsResourceConnected(style) &&
                        NativeCssStyleSheets.EligibleOwner(style, new DomReadWork(work.Charge, work.Token), work),
                    mayPump: !_runtime.Engine.IsEvaluationInProgress);
                // Once the sheet is processed and its critical subresources (its imports) are obtained, a style
                // block fires load, or error if one of them failed; a stale result belongs to a later update.
                // https://html.spec.whatwg.org/multipage/semantics.html#update-a-style-block
                if (result != CssImportLoadResult.Stale)
                    QueueResourceEvent(style, result == CssImportLoadResult.Failed ? "error" : "load", afterParse: false,
                        () => ReferenceEquals(style.OwnerDocument, document) && IsResourceConnected(style));
            }
        }
    }

    private void InstallInlineStyles(Document document)
    {
        foreach (var style in _inlineStyles.ToArray())
        {
            if (ReferenceEquals(style.OwnerDocument, document)) InstallInlineStyle(style);
        }
    }

    private void LoadStyleSheet(Element link)
    {
        var document = link.OwnerDocument!;
        var realm = _runtime.Dom.RealmOfDocument(document);
        NativeCssStyleSheets.PrepareOwner(realm, link);
        var source = _resourceSources.GetValue(link, static _ => new ResourceSource());
        void Disassociate()
        {
            NativeCssStyleSheets.DisassociateOwner(realm, document, link);
            InvalidateStyleRequest(source);
        }
        if (!IsResourceConnected(link)) { Disassociate(); return; }
        var href = Attribute(link, "href");
        if (string.IsNullOrEmpty(href)) { Disassociate(); return; }
        var work = new CssValueWork(_cancellationToken, _runtime.Engine.Constraints.Check);
        if (!NativeCssStyleSheets.EligibleOwner(link, new DomReadWork(work.Charge, work.Token), work))
        {
            // Every other <link> (icon, canonical, preload, manifest...) names no resource this browser would
            // ever load, so it is not a request at all rather than a refused one.
            Disassociate();
            return;
        }
        var url = PageUrl.Resolve(href, BaseUrlOf(document));
        var root = ShadowTree.GetRoot(link, composed: false, _runtime.Dom.NativeReadCheckpoint, _cancellationToken);
        if (source.Signature == url && source.StyleRequest is not null &&
            ReferenceEquals(source.StyleRequestDocument, document) && ReferenceEquals(source.StyleRequestRoot, root)) return;
        // A changed request removes the old sheet before the new fetch can pump a page turn.
        NativeCssStyleSheets.DisassociateOwner(realm, document, link);
        var request = new object();
        source.StyleRequest = request;
        source.StyleRequestDocument = document;
        source.StyleRequestRoot = root;
        source.StyleLoaded = false;
        source.Signature = url;
        bool Current() => CurrentStyleSheetSource(link, document, source, request, url);
        if (url is null)
        {
            FailSubresource(link, href, "The stylesheet URL is invalid.", Current);
            return;
        }
        void Failed(string message)
        {
            if (!Current()) return;
            // A failed current request can be retried. Keep its identity until a replacement
            // starts so its queued error still belongs to this request.
            source.Signature = null;
            FailSubresource(link, url, message, Current);
        }
        var fetched = FetchBytes(url, link, "stylesheet", PageRequestKind.Stylesheet,
            mayPump: !_runtime.Engine.IsEvaluationInProgress, onFailure: Failed);
        if (fetched is not { } body || !Current())
        {
            if (ReferenceEquals(source.StyleRequest, request)) source.Signature = null;
            return;
        }
        var (text, sheetEncoding) = CssStyleSheetDecoding.Decode(body.Bytes, body.ContentType,
            DomDocumentState.Of(document).CharacterSet);
        NativeCssStyleSheets.Install(_runtime.Dom.RealmOfDocument(document), link, text, body.Url);
        var imports = LoadCssImports(link, Current, mayPump: !_runtime.Engine.IsEvaluationInProgress,
            inheritedCharset: sheetEncoding,
            ownerRequestIdentityIsCurrent: () => ReferenceEquals(source.StyleRequest, request));
        if (imports != CssImportLoadResult.Stale && Current())
        {
            source.StyleLoaded = true;
            QueueResourceEvent(link, imports == CssImportLoadResult.Failed ? "error" : "load", afterParse: false, Current);
        }
    }

    private static void InvalidateStyleRequest(ResourceSource source)
    {
        source.StyleRequest = null;
        source.StyleRequestDocument = null;
        source.StyleRequestRoot = null;
        source.StyleLoaded = false;
        source.Signature = null;
    }

    private bool CurrentStyleSheetSource(Element link, Document document, ResourceSource source, object request, string? url)
    {
        var work = new CssValueWork(_cancellationToken, _runtime.Engine.Constraints.Check);
        var reads = new DomReadWork(work.Charge, _cancellationToken);
        while (true)
        {
            var stamp = document.MutationStamp;
            if (stamp == ulong.MaxValue) throw new InvalidOperationException(NativeCssQuery.Invalidated);
            if (!ReferenceEquals(source.StyleRequest, request) || !ReferenceEquals(link.OwnerDocument, document)) return false;
            var connected = IsResourceConnected(link);
            var root = ShadowTree.GetRoot(link, composed: false, _runtime.Dom.NativeReadCheckpoint, _cancellationToken);
            var eligible = NativeCssStyleSheets.EligibleOwner(link, reads, work);
            var currentUrl = PageUrl.Resolve(reads.Attribute(link, "href") ?? "", BaseUrlOf(document));
            work.CheckCancellation();
            if (stamp != document.MutationStamp) continue;
            return ReferenceEquals(link.OwnerDocument, document) && connected && eligible &&
                ReferenceEquals(source.StyleRequest, request) && ReferenceEquals(source.StyleRequestRoot, root) && currentUrl == url;
        }
    }

    // https://html.spec.whatwg.org/multipage/nav-history-apis.html#location-object-navigate
    internal void NavigateFrame(Document current, string url)
    {
        if (FrameWindows.ElementOf(current) is not { } frame) return;
        var source = _resourceSources.GetValue(frame, static _ => new ResourceSource());
        var request = new object();
        source.LocationNavigation = request;
        _runtime.Engine.Tasks.Post(() =>
        {
            if (_disposed || !ReferenceEquals(source.LocationNavigation, request)
                || !ReferenceEquals(DomBrowsingContext.OfFrame(frame)?.Active, current)) return;
            source.LocationNavigation = null;
            using var mutation = _runtime.Layout.BeginMutation();
            LoadFrame(frame, navigationUrl: url);
        });
    }

    private void LoadFrame(Element frame, PendingFrameDocument? pending = null, string? navigationUrl = null)
    {
        if (pending is not null && !CurrentFrameRequest(pending)) { CompleteFrameRequest(pending); return; }
        var owner = pending?.Document ?? frame.OwnerDocument!;
        if (DomBrowsingContext.Of(owner) is not { } creatorContext ||
            !ReferenceEquals(PageRuntime.FindBrowsingContext(_runtime.Engine, owner), _runtime))
        {
            if (pending is not null) CompleteFrameRequest(pending);
            return;
        }
        var ownerStamp = owner.MutationStamp;
        if (!IsResourceConnected(frame)) { if (pending is not null) CompleteFrameRequest(pending); return; }
        // Freeze origin and sandbox facts before fetching can pump a later page turn.
        var creatorOrigin = DomDocumentState.Of(owner).Origin;
        var creatorUrl = DomDocumentState.Of(owner).Url;
        var creatorBaseUrl = BaseUrlOf(owner);
        // A frame of a frameset has a src only.
        // https://html.spec.whatwg.org/multipage/obsolete.html#process-the-frame-attributes
        var isIframe = frame.LocalName == "iframe";
        var sandbox = isIframe ? Attribute(frame, "sandbox") : null;
        var sandboxedOrigin = DomDocumentState.Of(owner).HasSandboxedOrigin || HasSandboxedOrigin(sandbox);
        var scriptsBlockedBySandbox = DomDocumentState.Of(owner).ScriptsBlockedBySandbox || sandbox is not null;
        // location.reload() of a srcdoc document names about:srcdoc, whose markup is the attribute's.
        var srcdoc = isIframe && (navigationUrl is null || DomDocumentOrigin.MatchesAboutSrcdoc(navigationUrl)) ? Attribute(frame, "srcdoc") : null;
        var src = Attribute(frame, "src");
        var url = navigationUrl ?? (srcdoc is not null ? "about:srcdoc"
            : string.IsNullOrEmpty(src) ? "about:blank" : PageUrl.Resolve(src, creatorBaseUrl));
        var signature = srcdoc is not null ? "srcdoc:" + srcdoc : "src:" + (url ?? "invalid:" + src);
        var source = _resourceSources.GetValue(frame, static _ => new ResourceSource());
        _runtime.Dom.CancellationToken.ThrowIfCancellationRequested();
        _runtime.Engine.Constraints.Check();
        _runtime.Dom.CancellationToken.ThrowIfCancellationRequested();
        if (pending is not null && !CurrentFrameRequest(pending) || !ReferenceEquals(frame.OwnerDocument, owner) ||
            !ReferenceEquals(creatorContext.Active, owner))
        {
            if (pending is not null) CompleteFrameRequest(pending);
            return;
        }
        if (ownerStamp == ulong.MaxValue || owner.MutationStamp != ownerStamp)
            throw new InvalidOperationException("The frame changed during navigation preparation.");
        // No callback between consuming pending work and committing its navigation signature.
        // A later fetch or parser failure belongs to the started request and is never replayed.
        if (pending is not null) CompleteFrameRequest(pending);
        if (navigationUrl is null)
        {
            if (!ReferenceEquals(source.FrameOwner, owner)) DestroyChildNavigable(frame);
            source.FrameOwner = owner;
            if (source.Signature == signature) return;
            source.Signature = signature;
        }
        // HTML's iframe processing leaves the initial about:blank document active when parsing src
        // fails. Create its actual navigable, with the creator's origin and sandbox policy, below.
        // https://html.spec.whatwg.org/multipage/iframe-embed-object.html#process-the-iframe-attributes
        url ??= "about:blank";
        // mailto: is for other software, and javascript: is not run in a frame: both leave the frame's document in place.
        // https://html.spec.whatwg.org/multipage/browsing-the-web.html#attempt-to-create-a-non-fetch-scheme-document
        if (!PageUrl.IsFetchScheme(url))
        {
            Report(PageErrorKind.ReportedError, "'" + url + "' is not a URL a frame can load.", url);
            if (DomBrowsingContext.OfFrame(frame) is not null) return;
            // A new frame has about:blank from its insertion on, whatever its URL is, and nothing takes the place of it here.
            // https://html.spec.whatwg.org/multipage/document-sequences.html#create-a-new-child-navigable
            url = "about:blank";
        }
        var ceiling = _runtime.Options.MaxFrameDocuments;
        if (ceiling <= 0 || _frameDocuments >= ceiling)
        {
            _requests.RecordNotFetched(url, RequestInitiator.Subresource, PageRequestKind.Frame,
                "The BrowserOptions.MaxFrameDocuments limit has been reached.");
            if (DomBrowsingContext.OfFrame(frame) is null) creatorContext.AddRefusedFrame(frame);
            return;
        }
        _frameDocuments++;
        var navigation = source.FrameNavigation = new object();
        var markup = srcdoc ?? "";
        var contentType = DomContentType.Html;
        // HTML shows a document of an opaque origin for a network error and for content without a DOM, and the
        // element hears load as for any other document: a page cannot tell a failure from another origin's document.
        // https://html.spec.whatwg.org/multipage/document-lifecycle.html#read-ua-inline
        var unreadable = false;
        DateTimeOffset? lastModified = null;
        string? defaultStyle = null;
        if (srcdoc is null && !DomDocumentOrigin.MatchesAboutBlank(url))
        {
            var requested = url;
            void Failed(string message)
            {
                unreadable = true;
                Report(PageErrorKind.ReportedError, message, requested);
            }
            // Under a running script the fetch blocks, and nobody could see the document in between.
            var mayPump = !_runtime.Engine.IsEvaluationInProgress;
            if (mayPump && DomBrowsingContext.OfFrame(frame)?.Active is null) ShowInitialDocument();
            var fetched = FetchBytes(requested, frame, "frame document", PageRequestKind.Frame, mayPump, Failed);
            // Nothing failed and nothing came: the page is being left. Or the wait ran a task that navigated the
            // frame again, and the newer navigation has its document already.
            if (fetched is null && !unreadable || !ReferenceEquals(source.FrameNavigation, navigation)) return;
            if (fetched is { } body)
            {
                url = body.Url;
                try
                {
                    (markup, contentType) = DocumentFetch.Decode(body.Bytes, body.ContentType, body.Url);
                    lastModified = body.LastModified;
                    defaultStyle = body.DefaultStyle;
                }
                catch (NavigationFailedException failure)
                {
                    Failed(failure.Message);
                }
            }
        }
        var document = Create(url);
        DomDocumentState.Of(document).ReadyState = "loading";
        ApplyDefaultStyle(document, defaultStyle);
        if (DomBrowsingContext.OfFrame(frame) is { } context)
        {
            if (context.Active is { } previous) RetireDocumentWatches(previous);
            context.Activate(document);
            EndWorkOfInactiveDocuments();
        }
        else context = new DomBrowsingContext(document, creatorContext, frame);
        var dom = FrameWindows.DocumentRealm(_runtime, document);
        dom.AssociateContext(context);
        ParseFrame(document, markup, isSrcdoc: srcdoc is not null);
        // HTML's fragment navigation selects an indicated element from this completed
        // child document, just as FinishLoad does for the principal document.
        DomDocumentState.SelectNavigationTarget(dom, document);
        dom.CreationRealmOf(document);
        dom.AssociateTemplateContents(document);
        QueueResourceEvent(frame, "load", afterParse: true);

        Document Create(string address)
        {
            var created = new Document(DomContentType.IsXml(contentType) ? DocumentKind.Xml : DocumentKind.Html,
                contentType, new CustomElementRegistryIdentity(isScoped: false));
            DomDocumentMetadata.Initialize(created, sandboxedOrigin || unreadable ? DomDocumentOrigin.Opaque()
                : DomDocumentOrigin.InheritsCreator(address) ? creatorOrigin : DomDocumentOrigin.FromUrl(address), lastModified);
            var metadata = DomDocumentState.Of(created);
            metadata.Url = address;
            metadata.Referrer = creatorUrl;
            metadata.HasSandboxedOrigin = sandboxedOrigin;
            metadata.ScriptsBlockedBySandbox = scriptsBlockedBySandbox;
            if (DomDocumentOrigin.InheritsCreator(address)) metadata.AboutBaseUrl = creatorBaseUrl;
            return created;
        }

        // The fetch can run tasks, and they find the document that a frame has from its insertion on. Its realm is made when
        // a script asks for it. https://html.spec.whatwg.org/multipage/document-sequences.html#create-a-new-child-navigable
        void ShowInitialDocument()
        {
            var blank = Create("about:blank");
            DomDocumentState.Of(blank).IsInitialAboutBlank = true;
            Accessibility.ContentDom.ParseInto(blank, "", cancellationToken: _cancellationToken);
            WatchDocument(blank);
            _ = new DomBrowsingContext(blank, creatorContext, frame);
        }
    }

    // https://html.spec.whatwg.org/multipage/origin.html#sandboxed-origin-browsing-context-flag
    private bool HasSandboxedOrigin(string? sandbox)
    {
        if (sandbox is null) return false;
        var start = 0;
        for (var i = 0; i <= sandbox.Length; i++)
        {
            if ((i & 4095) == 0) _runtime.Engine.Constraints.Check();
            if (i != sandbox.Length && sandbox[i] is not (' ' or '\t' or '\n' or '\r' or '\f')) continue;
            if (sandbox.AsSpan(start, i - start).Equals("allow-same-origin", StringComparison.OrdinalIgnoreCase)) return false;
            start = i + 1;
        }
        return true;
    }

    private void ObserveUnstartedScript(Element script)
    {
        if (script.GetHtmlState()!.Script!.AlreadyStarted) return;
        var state = _resourceSources.GetValue(script, static _ => new ResourceSource());
        if (state.ScriptSubscription is not null) return;
        PruneScriptSubscriptions();
        var subscription = script.OwnerDocument!.ObserveMutations(script,
            new MutationObserverOptions { CharacterData = true, Subtree = true });
        state.ScriptSubscription = subscription;
        _scriptSubscriptions.Add(new WeakReference<MutationSubscription>(subscription));
        var owner = new WeakReference<ParserDriver>(this);
        var target = new WeakReference<Element>(script);
        subscription.PendingRecord = _ =>
        {
            if (!owner.TryGetTarget(out var driver) || !target.TryGetTarget(out var element))
            {
                subscription.Dispose();
                return;
            }
            if (driver._disposed) return;
            // Metadata only: preparation and DOM reads happen after the native mutation returns.
            driver._changedScripts.Add(element);
            if (driver._scriptChangesPosted) return;
            driver._scriptChangesPosted = true;
            driver._resourceTasks.Post(() =>
            {
                driver._scriptChangesPosted = false;
                if (!driver._disposed) driver.DrainScriptChanges(null);
            });
        };
    }

    private void PruneScriptSubscriptions()
    {
        if (--_scriptAttachmentsUntilSweep > 0) return;
        var survivors = 0;
        var consumed = 0;
        try
        {
            for (; consumed < _scriptSubscriptions.Count; consumed++)
            {
                if ((consumed & 255) == 0) _runtime.Engine.Constraints.Check();
                var weak = _scriptSubscriptions[consumed];
                if (weak.TryGetTarget(out _)) _scriptSubscriptions[survivors++] = weak;
            }
        }
        finally
        {
            _scriptSubscriptions.RemoveRange(survivors, consumed - survivors);
            _scriptAttachmentsUntilSweep = Math.Max(64, _scriptSubscriptions.Count);
        }
    }

    private void DrainScriptChanges(Document? document)
    {
        foreach (var script in _changedScripts.ToArray())
        {
            _runtime.Engine.Constraints.Check();
            if (document is not null && !ReferenceEquals(script.OwnerDocument, document)) continue;
            _changedScripts.Remove(script);
            if (_resourceSources.TryGetValue(script, out var state)) state.ScriptSubscription?.TakeRecordsForDelivery();
            PrepareDynamicScript(script);
        }
    }

    private void PrepareDynamicScript(Element script)
    {
        var flags = script.GetHtmlState()!.Script!;
        if (flags.AlreadyStarted || !IsResourceConnected(script)) return;
        var type = ScriptType(script);
        var src = Attribute(script, "src");
        if (type == NativeScriptType.Data || src is null && ScriptTextOf(script).Length == 0) return;
        flags.AlreadyStarted = true;
        if (_resourceSources.TryGetValue(script, out var state) && state.ScriptSubscription is { } subscription)
        {
            subscription.Dispose();
            state.ScriptSubscription = null;
        }
        flags.PreparationTimeDocument = script.OwnerDocument;
        if (!_runtime.ScriptingEnabled || IsFrameDocument(script.OwnerDocument!) && !CanRunFrame(script.OwnerDocument!)) return;
        if (type == NativeScriptType.ImportMap)
        {
            ReadImportMapEarly(script.OwnerDocument!);
            return;
        }
        if (type == NativeScriptType.Module)
        {
            if (ModulesFor(script.OwnerDocument!) is not { } modules) return;
            if (IsAsync()) RunModule(modules, script);
            else RunInOrder(modules, script, ended => RunModule(modules, script, ended, evaluationPending: ended));
            return;
        }
        if (Attribute(script, "nomodule") is not null) return;
        if (src is null) RunNativeClassic(script, null);
        else if (src.Length == 0) FireAt(script, "error");
        else if (!IsAsync() && ModulesFor(script.OwnerDocument!) is { InOrder.Count: > 0 } before)
            RunInOrder(before, script, ended => { RunExternal(); ended(); });
        else RunExternal();

        bool IsAsync() => flags.ForceAsync || Attribute(script, "async") is not null;

        void RunExternal()
        {
            if (FetchScriptSource(script, mayPump: false) is { } body) RunNativeClassic(script, body);
        }
    }

    // Only a module can end later than its insertion, so a classic script waits here only behind one. A script delays the load
    // until it leaves the list, and it leaves the list however it ends. The next one gets a task of its own, because the failure
    // of a limit can be on its way to the page loop then.
    private void RunInOrder(PageModuleScriptLoader loader, Element script, Action<Action> run)
    {
        var document = script.OwnerDocument!;
        _resourceSources.GetValue(script, static _ => new ResourceSource()).RunsInOrder = true;
        loader.PendingScripts++;
        BeginResourceDelay();
        loader.InOrder.Enqueue(Run);
        if (loader.InOrder.Count == 1) Run();

        void Run()
        {
            var ended = false;
            try { run(End); }
            catch { End(); throw; }

            void End()
            {
                if (ended) return;
                ended = true;
                loader.InOrder.Dequeue();
                loader.PendingScripts--;
                EndResourceDelay();
                if (_disposed || _cancellationToken.IsCancellationRequested) return;
                if (loader.InOrder.TryPeek(out var next)) _runtime.Engine.Tasks.Post(next);
                // The load of a frame can have waited only for this script. While it parses, LoadFrame does this at the end.
                else if (IsFrameDocument(document) && !_nativeParses.ContainsKey(document))
                    _runtime.Engine.Tasks.Post(() => { if (FrameWindows.ElementOf(document) is { } frame) FinishFrame(frame); });
            }
        }
    }
}
