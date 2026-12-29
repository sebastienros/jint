using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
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
    private readonly Queue<PendingFrameDocument> _pendingFrameDocuments = new();
    // In the order of arrival. The thread of the network adds to it, and only the page loop takes from it.
    private readonly ConcurrentQueue<FrameLoad> _arrivedFrames = new();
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
        internal FrameLoad? FrameLoad;
        internal string? Signature;
        internal Document? FrameOwner;
        internal object? StyleRequest;
        internal Document? StyleRequestDocument;
        internal Node? StyleRequestRoot;
        internal bool StyleLoaded;
        internal bool ModuleStarted;
        internal PreparedModule? Module;
        internal bool RunsInOrder;
        internal MutationSubscription? ScriptSubscription;
    }

    /// <summary>What a module script was when it was prepared.</summary>
    /// <param name="BaseUrl">The base URL of its document.</param>
    /// <param name="Source">Its <c>src</c>, or <see langword="null"/> for an inline one.</param>
    /// <param name="Text">The text of an inline one.</param>
    private sealed record PreparedModule(string BaseUrl, string? Source, string? Text);

    private sealed class PendingFrameDocument(Element frame, Document document, DomBrowsingContext context, ResourceSource source)
    {
        internal Element Frame { get; } = frame;
        internal Document Document { get; } = document;
        internal DomBrowsingContext Context { get; } = context;
        internal ResourceSource Source { get; } = source;
        internal bool Preparing;
    }

    /// <summary>A document on its way to a frame, from <see cref="StartFrame"/> to the end of <see cref="CommitFrame"/>.</summary>
    private sealed class FrameLoad(Element frame, ResourceSource source, FrameCreator creator, string url, string? srcdoc)
    {
        internal Element Frame { get; } = frame;
        internal ResourceSource Source { get; } = source;
        internal FrameCreator Creator { get; } = creator;
        internal string Url { get; } = url;
        internal string? Srcdoc { get; } = srcdoc;
        // Null for a document that comes without a request.
        internal ResourceFetch? Fetch { get; init; }
        // A new frame whose URL is about:blank: the first document stays.
        internal bool KeepsInitialDocument { get; init; }
        // Its turn has come: the document loads further down on the stack, or has ended.
        internal bool Committed;
        internal bool Ended;
        internal CancellationToken Load { get; init; }
        // A navigation from a script ended it before it was shown.
        internal bool Replaced;
    }

    // What a document takes over from the one around its frame. It is read before the fetch, because a task can change it meanwhile.
    private sealed record FrameCreator(DomDocumentOrigin Origin, string Url, string BaseUrl, bool SandboxedOrigin, bool ScriptsBlockedBySandbox)
    {
        internal Document CreateDocument(string url, string contentType = DomContentType.Html, bool unreadable = false,
            DateTimeOffset? lastModified = null)
        {
            var created = new Document(DomContentType.IsXml(contentType) ? DocumentKind.Xml : DocumentKind.Html,
                contentType, new CustomElementRegistryIdentity(isScoped: false));
            DomDocumentMetadata.Initialize(created, SandboxedOrigin || unreadable ? DomDocumentOrigin.Opaque()
                : DomDocumentOrigin.InheritsCreator(url) ? Origin : DomDocumentOrigin.FromUrl(url), lastModified);
            var metadata = DomDocumentState.Of(created);
            metadata.Url = url;
            metadata.Referrer = Url;
            metadata.HasSandboxedOrigin = SandboxedOrigin;
            metadata.ScriptsBlockedBySandbox = ScriptsBlockedBySandbox;
            if (DomDocumentOrigin.InheritsCreator(url)) metadata.AboutBaseUrl = BaseUrl;
            return created;
        }
    }

    private ResourceWatch WatchDocument(Document document) => WatchResourceRoot(document);

    private ResourceWatch WatchResourceRoot(Node root, bool sweep = true)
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
        if (--_resourceAttachmentsUntilSweep <= 0 && sweep) CompactResourceWatches();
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
        // Read on arrival as well: a parser fills the node before the delivery.
        var addedEmpty = record.AddedNodes is [{ FirstChild: null } added] && added is not Element { AttachedShadowRoot: not null };
        _drain.Records.Enqueue(new(watch, record, delegated, addedEmpty));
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
        if (known) return;
        ProcessResourceSubtree(root, new HashSet<Node>(ReferenceEqualityComparer.Instance));
        LoadPendingFrames();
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
        if (root is ShadowRoot shadow && IsResourceConnected(shadow.Host) &&
            PageRuntime.FindBrowsingContext(_runtime.Engine, shadow.OwnerDocument) is not null) WatchShadowRoot(shadow);
    }

    /// <summary>
    /// Watches a shadow root that a parser has just attached. What comes into it has records from the start, and the queue keeps
    /// the order of the parser inside and outside of the root. The document of a template's content has no watch: nothing loads there.
    /// </summary>
    internal void WatchParsedShadowRoot(ShadowRoot root)
    {
        // The parser is in the middle of a step, so no limit may stop it here: the sweep comes after the step.
        if (!_disposed && _resourceWatches.TryGetValue(root.OwnerDocument!, out _)) WatchResourceRoot(root, sweep: false);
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
        if (_resourceAttachmentsUntilSweep <= 0) CompactResourceWatches();
        DrainResourceRecords();
    }

    private void DrainResourceRecords()
    {
        // The drain that a style sheet interrupts is the current one again when its fetch has ended.
        var drain = _drain;
        if (drain.Draining) { DestroyRemovedFrames(); return; }
        if (drain.Active is null && drain.Records.Count == 0 && _pendingFrameDocuments.Count == 0) return;
        drain.Draining = true;
        drain.StartedFrames = null;
        try
        {
            // The arrival queue preserves order across ordinary roots and nested page turns.
            var seen = new HashSet<Node>(ReferenceEqualityComparer.Instance);
            var delivered = new HashSet<ResourceWatch>(ReferenceEqualityComparer.Instance);
            while (drain.TryActivate(out var entry))
            {
                var facts = entry.Record.HtmlMetaInsertions;
                while (drain.MetaCursor < facts.Count)
                {
                    _runtime.Dom.CancellationToken.ThrowIfCancellationRequested();
                    _runtime.Engine.Constraints.Check();
                    var fact = facts[drain.MetaCursor];
                    NativeCssStyleSheets.SetDefaultStyle(_runtime.Dom.RealmOfDocument(fact.Document), fact.Document, fact.Content);
                    // The selector fact committed; a later resource walk must not replay it on retry.
                    drain.MetaCursor++;
                }
                ProcessResourceRecord(entry, seen, delivered);
                drain.Complete();
            }
        }
        finally
        {
            drain.Draining = false;
            drain.Removed = null;
        }
        if (!drain.Recovering) LoadPendingFrames();
    }

    // The drain can wait for a style sheet and run tasks meanwhile. The record of a frame that such a task removes stands in
    // the queue behind that style sheet, but the frame is gone for the next line of the task.
    private void DestroyRemovedFrames()
    {
        if (_drain.Removed is not { } removed) return;
        _drain.Removed = null;
        foreach (var node in removed) DisassociateResourceSubtree(node, node.OwnerDocument!, seen: null);
    }

    /// <summary>
    /// Loads the frames that the last drain found. The parser goes on when they have loaded, and so does a script that inserted
    /// them. A browser waits for neither (<c>Dom/divergences.md</c>).
    /// </summary>
    private void LoadPendingFrames()
    {
        // A document must be able to deliver its own resources before it runs a script, so its parse has to wait for the drain.
        if (_drain.Draining || _drain.Recovering || _drain.Active is not null) return;
        var started = _drain.StartedFrames;
        _drain.StartedFrames = null;
        StartPendingFrames(ref started);
        if (started is not null) WaitForFrames(started);
    }

    /// <summary>Starts all frames that wait, in the order of their insertion. Each one keeps its place until its request is on the way.</summary>
    private void StartPendingFrames(ref List<FrameLoad>? started)
    {
        try
        {
            while (_pendingFrameDocuments.Count != 0)
            {
                _runtime.Dom.CancellationToken.ThrowIfCancellationRequested();
                _runtime.Engine.Constraints.Check();
                _runtime.Dom.CancellationToken.ThrowIfCancellationRequested();
                if (!_pendingFrameDocuments.TryPeek(out var pending) || pending.Preparing) return;
                if (!CurrentFrameRequest(pending)) { CompleteFrameRequest(pending); continue; }
                pending.Preparing = true;
                try
                {
                    if (StartFrame(pending.Frame, pending) is { } load) (started ??= []).Add(load);
                }
                finally { pending.Preparing = false; }
            }
        }
        catch
        {
            // Nobody waits any more for those that are on their way.
            PostArrivedFrames();
            throw;
        }
    }

    /// <summary>
    /// Starts the frames of a turn that was stopped, or of a drain that waits for a style sheet. Only the end of that drain waits
    /// for them. A wait here would run tasks between two steps of a parser, and its document may have no body yet.
    /// </summary>
    private void StartLeftFrames()
    {
        if (_drain.Draining)
        {
            StartPendingFrames(ref _drain.StartedFrames);
            return;
        }
        List<FrameLoad>? started = null;
        StartPendingFrames(ref started);
        if (started is not null) PostArrivedFrames();
    }

    /// <summary>
    /// What a wait of the parser does before each task, so that the task finds the frames that the parser has inserted and the
    /// documents that have arrived.
    /// </summary>
    private void LoadFramesDuringWait()
    {
        // The turn of the wait can have used up its time.
        if (_pendingFrameDocuments.Count != 0) InTurn(StartLeftFrames);
        CommitArrivedFrames();
    }

    private void WaitForFrames(List<FrameLoad> started)
    {
        var loading = _runtime.LoadToken;
        try
        {
            if (_runtime.Engine.IsEvaluationInProgress)
            {
                // Under a running script nothing else may run, so the wait blocks and the documents of other frames stay where they are.
                foreach (var load in started)
                {
                    if (!load.Ended && load.Fetch?.Response is { } response) Task.WhenAny(response).GetAwaiter().GetResult();
                    // The time can be up after the wait. The frame is not lost then: a turn of its own shows the document.
                    _runtime.Engine.Constraints.Check();
                    CommitFrame(load);
                }
                return;
            }
            // Its own first: what is inside a frame belongs to the parse of that frame, and the frames behind it come after both.
            ExceptionDispatchInfo? failure = null;
            foreach (var load in _arrivedFrames)
            {
                if (started.Contains(load)) CommitInTurn(load, ref failure);
            }
            failure?.Throw();
            if (HaveTheirTurn()) return;
            _runtime.Engine.Constraints.Check();
            using (_runtime.Budget.BeginTurn()) _pump.PumpUntil(HaveTheirTurn, TimeSpan.MaxValue, loading);
        }
        catch
        {
            // Nobody waits any more for those that are on their way.
            PostArrivedFrames();
            throw;
        }

        // A navigation from a script ends the load at once, and takes its place in a task, which the memory limit can prevent.
        bool HaveTheirTurn() => started.TrueForAll(load => (load.Committed || load.Ended) &&
            !(load.Replaced && load.Source.LocationNavigation is not null && !_runtime.Budget.CycleEnded));
    }

    /// <summary>
    /// Shows the documents that have arrived, in the order of their arrival, each in a turn of its own. A limit that stops one
    /// ends that one, and the page goes on.
    /// </summary>
    private void CommitArrivedFrames()
    {
        ExceptionDispatchInfo? failure = null;
        while (!_disposed && !_runtime.Engine.IsEvaluationInProgress && _arrivedFrames.TryDequeue(out var load)) CommitInTurn(load, ref failure);
        failure?.Throw();
    }

    // A failure waits for the frames behind it: a task that would show them later is dropped when the memory limit ends the cycle.
    private void CommitInTurn(FrameLoad load, ref ExceptionDispatchInfo? failure)
    {
        if (load.Committed) return;
        try
        {
            // What a stopped turn left can wait for a style sheet and run tasks. They must not find the document without a body.
            try { if (HasPendingNativeRecovery) InTurn(RecoverNativeMutationNotifications); }
            finally { InTurn(() => CommitFrame(load)); }
        }
        catch (Exception exception) when (PageBudget.IsBudgetFailure(exception)) { failure ??= ExceptionDispatchInfo.Capture(exception); }
    }

    /// <summary>
    /// Runs a part of a load in a turn of its own. A limit that stops it is recorded, and the load goes on. The memory limit goes to
    /// the caller: it ends the evaluation cycle too, and nothing is left then to finish the load with.
    /// </summary>
    private void InTurn(Action work)
    {
        try
        {
            using (_runtime.Budget.BeginTurn()) work();
        }
        catch (Exception exception) when (PageBudget.IsBudgetFailure(exception))
        {
            if (_runtime.Budget.CycleEnded)
            {
                // A wait of the parser records what a task throws and goes on, so FinishLoad asks for it.
                _loadFailure ??= ExceptionDispatchInfo.Capture(exception);
                throw;
            }
            OnPumpError(exception);
        }
    }

    // For a document that nobody waits for: the turn that started it was stopped. A wait of the parser takes it as well.
    private void PostArrivedFrames() => _resourceTasks.Post(() =>
    {
        if (!_pump.IsWaiting) CommitArrivedFrames();
    });

    private void EndFrameLoad(FrameLoad load)
    {
        if (load.Ended) return;
        load.Ended = true;
        if (ReferenceEquals(load.Source.FrameLoad, load)) load.Source.FrameLoad = null;
        EndResourceDelay();
    }

    private bool CurrentFrameRequest(PendingFrameDocument pending)
        => !_disposed && ReferenceEquals(pending.Source.PendingFrame, pending) &&
            ReferenceEquals(pending.Frame.OwnerDocument, pending.Document) &&
            ReferenceEquals(pending.Context.Active, pending.Document) &&
            ReferenceEquals(PageRuntime.FindBrowsingContext(_runtime.Engine, pending.Document), _runtime);

    private void CompleteFrameRequest(PendingFrameDocument pending)
    {
        if (_pendingFrameDocuments.TryPeek(out var first) && ReferenceEquals(first, pending)) _pendingFrameDocuments.Dequeue();
        if (ReferenceEquals(pending.Source.PendingFrame, pending)) pending.Source.PendingFrame = null;
        pending.Preparing = false;
    }

    private void ProcessResourceRecord(ResourceEnvelope entry, HashSet<Node> seen, HashSet<ResourceWatch> delivered)
    {
        var record = entry.Record;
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
            if (entry.AddedEmpty)
            {
                // All that is in it now came later and has records of its own. This keeps the order of the insertions, which is
                // not the tree order when a host gets a child before its shadow root, or a table a node in front of it.
                if (addedNodes[0] is Element added && seen.Add(added)) ProcessResourceElement(added);
            }
            else for (var i = 0; i < addedNodes.Count; i++) ProcessResourceSubtree(addedNodes[i], seen);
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
        LoadPendingFrames();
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
    /// later leaves no record, so <see cref="StartFrame"/> asks for the document it was loaded in.
    /// </remarks>
    private void DestroyChildNavigable(Element frame)
    {
        if (_resourceSources.TryGetValue(frame, out var source))
        {
            // A fetch or a navigation on its way must not give the removed frame a document.
            source.Signature = null;
            if (source.FrameLoad is { } load) EndFrameLoad(load);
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
                if (element.OwnerDocument is { } document && DomBrowsingContext.Of(document) is { } context &&
                    ReferenceEquals(PageRuntime.FindBrowsingContext(_runtime.Engine, document), _runtime))
                {
                    var source = _resourceSources.GetValue(element, static _ => new ResourceSource());
                    if (source.PendingFrame is not { } current || current.Preparing || !ReferenceEquals(current.Document, document))
                    {
                        var pending = new PendingFrameDocument(element, document, context, source);
                        source.PendingFrame = pending;
                        _pendingFrameDocuments.Enqueue(pending);
                    }
                }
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
        if (FrameWindows.ElementOf(current) is not { } frame ||
            !ReferenceEquals(DomBrowsingContext.OfFrame(frame)?.Active, current)) return;
        var source = _resourceSources.GetValue(frame, static _ => new ResourceSource());
        // A drain that waits for a style sheet handles the record of an earlier src after this call. That navigation is the older
        // one, so its record must find it done.
        if ((_drain.Draining || _drain.Interrupted is not null || source.PendingFrame is not null) && frame.OwnerDocument is { } owner)
            source.Signature = FrameSource(frame, BaseUrlOf(owner)).Signature;
        var request = new object();
        source.LocationNavigation = request;
        // Before the older one ends: the document around the frame must not load in between.
        BeginResourceDelay();
        // https://html.spec.whatwg.org/multipage/browsing-the-web.html#navigate sets the ongoing navigation in the call, and that
        // ends the older one. Its answer can arrive before the task. A document that is shown already goes on.
        if (source.FrameLoad is { Committed: false } older)
        {
            older.Replaced = true;
            EndFrameLoad(older);
        }
        _runtime.Engine.Tasks.Post(() =>
        {
            try
            {
                if (_disposed || !ReferenceEquals(source.LocationNavigation, request)) return;
                source.LocationNavigation = null;
                if (!ReferenceEquals(DomBrowsingContext.OfFrame(frame)?.Active, current)) return;
                using var mutation = _runtime.Layout.BeginMutation();
                try
                {
                    if (StartFrame(frame, navigationUrl: url) is { } load) WaitForFrames([load]);
                }
                catch when (source.FrameLoad is null && source.LocationNavigation is null)
                {
                    KeepDocument(frame, source);
                    throw;
                }
            }
            finally { EndResourceDelay(); }
        });
    }

    /// <summary>
    /// A navigation that brings no document: it ends the one on its way all the same, and the frame keeps what it shows. When
    /// that is the first <c>about:blank</c>, nothing else comes now, so the frame has loaded.
    /// </summary>
    /// <remarks>https://html.spec.whatwg.org/multipage/browsing-the-web.html#navigate sets the ongoing navigation for every URL.</remarks>
    private void KeepDocument(Element frame, ResourceSource source)
    {
        source.LocationNavigation = null;
        // A document that is shown already goes on, and its own end follows.
        if (source.FrameLoad is { Committed: true }) return;
        if (DomBrowsingContext.OfFrame(frame)?.Active is { } shown && DomDocumentState.Of(shown).IsInitialAboutBlank)
        {
            FinishInitialDocument(shown);
            DomDocumentState.Of(shown).IsInitialAboutBlank = false;
        }
        // It fires nothing for a document that has loaded already, but the document around the frame can go on.
        QueueResourceEvent(frame, "load", afterParse: true);
        // After the event is queued: the document around the frame must not load in between.
        if (source.FrameLoad is { } older) EndFrameLoad(older);
    }

    // https://html.spec.whatwg.org/multipage/document-sequences.html#delaying-load-events-mode
    private bool IsNavigating(Element frame) => _resourceSources.TryGetValue(frame, out var source) &&
        (source.LocationNavigation is not null || source.FrameLoad is not null);

    // The first about:blank stays: it has been complete from the start.
    private void FinishInitialDocument(Document document) => FrameWindows.DocumentRealm(_runtime, document).DomContentLoaded = true;

    /// <summary>
    /// Gives a new frame its first document, <c>about:blank</c>, and asks for the one of its URL. It runs no script and waits for
    /// nothing: <see cref="CommitFrame"/> does the rest when the document has arrived. Answers <see langword="null"/> when the
    /// frame loads nothing.
    /// </summary>
    /// <remarks>
    /// https://html.spec.whatwg.org/multipage/document-sequences.html#create-a-new-child-navigable and
    /// https://html.spec.whatwg.org/multipage/iframe-embed-object.html#process-the-iframe-attributes.
    /// </remarks>
    private FrameLoad? StartFrame(Element frame, PendingFrameDocument? pending = null, string? navigationUrl = null)
    {
        if (pending is not null && !CurrentFrameRequest(pending)) { CompleteFrameRequest(pending); return null; }
        var owner = pending?.Document ?? frame.OwnerDocument!;
        if (DomBrowsingContext.Of(owner) is not { } creatorContext ||
            !ReferenceEquals(PageRuntime.FindBrowsingContext(_runtime.Engine, owner), _runtime))
        {
            if (pending is not null) CompleteFrameRequest(pending);
            return null;
        }
        var ownerStamp = owner.MutationStamp;
        if (!IsResourceConnected(frame)) { if (pending is not null) CompleteFrameRequest(pending); return null; }
        var sandbox = frame.LocalName == "iframe" ? Attribute(frame, "sandbox") : null;
        var ownerState = DomDocumentState.Of(owner);
        var creator = new FrameCreator(ownerState.Origin, ownerState.Url, BaseUrlOf(owner),
            ownerState.HasSandboxedOrigin || HasSandboxedOrigin(sandbox), ownerState.ScriptsBlockedBySandbox || sandbox is not null);
        var (url, srcdoc, signature) = FrameSource(frame, creator.BaseUrl, navigationUrl);
        var source = _resourceSources.GetValue(frame, static _ => new ResourceSource());
        // These two ask for limits, so they come before the last check. A frame that a limit stops here starts again later.
        if (navigationUrl is null && !ReferenceEquals(source.FrameOwner, owner)) DestroyChildNavigable(frame);
        var repeated = navigationUrl is null && source.Signature == signature;
        var ceiling = _runtime.Options.MaxFrameDocuments;
        var refused = ceiling <= 0 || _frameDocuments >= ceiling;
        var initial = repeated || refused || DomBrowsingContext.OfFrame(frame) is not null ? null : CreateInitialDocument(creator);
        _runtime.Dom.CancellationToken.ThrowIfCancellationRequested();
        _runtime.Engine.Constraints.Check();
        _runtime.Dom.CancellationToken.ThrowIfCancellationRequested();
        if (pending is not null && !CurrentFrameRequest(pending) || !ReferenceEquals(frame.OwnerDocument, owner) ||
            !ReferenceEquals(creatorContext.Active, owner))
        {
            if (pending is not null) CompleteFrameRequest(pending);
            return null;
        }
        if (ownerStamp == ulong.MaxValue || owner.MutationStamp != ownerStamp)
            throw new InvalidOperationException("The frame changed during navigation preparation.");
        // No callback and no limit between consuming pending work and the request.
        // A later fetch or parser failure belongs to the started request and is never replayed.
        if (pending is not null) CompleteFrameRequest(pending);
        if (navigationUrl is null)
        {
            source.FrameOwner = owner;
            source.Signature = signature;
            if (repeated) return null;
        }
        // HTML's iframe processing leaves the initial about:blank document active when parsing src fails.
        // https://html.spec.whatwg.org/multipage/iframe-embed-object.html#process-the-iframe-attributes
        url ??= "about:blank";
        // mailto: is for other software, and javascript: is not run in a frame: both leave the frame's document in place.
        // https://html.spec.whatwg.org/multipage/browsing-the-web.html#attempt-to-create-a-non-fetch-scheme-document
        if (!PageUrl.IsFetchScheme(url))
        {
            Report(PageErrorKind.ReportedError, "'" + url + "' is not a URL a frame can load.", url);
            if (DomBrowsingContext.OfFrame(frame) is not null)
            {
                KeepDocument(frame, source);
                return null;
            }
            url = "about:blank";
        }
        if (refused)
        {
            _requests.RecordNotFetched(url, RequestInitiator.Subresource, PageRequestKind.Frame,
                "The BrowserOptions.MaxFrameDocuments limit has been reached.");
            if (DomBrowsingContext.OfFrame(frame) is null) creatorContext.AddRefusedFrame(frame);
            else KeepDocument(frame, source);
            return null;
        }
        _frameDocuments++;
        if (initial is not null) _ = new DomBrowsingContext(initial, creatorContext, frame);
        var blank = srcdoc is null && DomDocumentOrigin.MatchesAboutBlank(url);
        var load = new FrameLoad(frame, source, creator, url, srcdoc)
        {
            KeepsInitialDocument = blank && initial is not null,
            Load = _runtime.LoadToken,
            Fetch = blank || srcdoc is not null ? null : StartFetch(url, frame, "frame document", PageRequestKind.Frame),
        };
        if (source.FrameLoad is { } older) EndFrameLoad(older);
        source.LocationNavigation = null;
        source.FrameLoad = load;
        BeginResourceDelay();
        if (load.Fetch?.Response is { } response)
        {
            response.ContinueWith(_ =>
            {
                _arrivedFrames.Enqueue(load);
                try { PostArrivedFrames(); }
                catch (ObjectDisposedException) { }
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        else _arrivedFrames.Enqueue(load);
        return load;
    }

    /// <summary>What the attributes of <paramref name="frame"/>, or a navigation, ask for. A URL that does not parse is <see langword="null"/>.</summary>
    private (string? Url, string? Srcdoc, string Signature) FrameSource(Element frame, string baseUrl, string? navigationUrl = null)
    {
        // A frame of a frameset has a src only: https://html.spec.whatwg.org/multipage/obsolete.html#process-the-frame-attributes
        // location.reload() of a srcdoc document names about:srcdoc, whose markup is the attribute's.
        var srcdoc = frame.LocalName == "iframe" && (navigationUrl is null || DomDocumentOrigin.MatchesAboutSrcdoc(navigationUrl))
            ? Attribute(frame, "srcdoc") : null;
        var src = Attribute(frame, "src");
        var url = navigationUrl ?? (srcdoc is not null ? "about:srcdoc"
            : string.IsNullOrEmpty(src) ? "about:blank" : PageUrl.Resolve(src, baseUrl));
        return (url, srcdoc, srcdoc is not null ? "srcdoc:" + srcdoc : "src:" + (url ?? "invalid:" + src));
    }

    // A script finds it from the insertion of the frame on. Its realm is made when a script asks for it.
    private Document CreateInitialDocument(FrameCreator creator)
    {
        var blank = creator.CreateDocument("about:blank");
        DomDocumentState.Of(blank).IsInitialAboutBlank = true;
        Accessibility.ContentDom.ParseInto(blank, "", cancellationToken: _cancellationToken);
        WatchDocument(blank);
        return blank;
    }

    /// <summary>
    /// Shows the document that has arrived and runs its scripts. Only <see cref="WaitForFrames"/> and
    /// <see cref="CommitArrivedFrames"/> call it, so that it never runs in the middle of a script that did not ask for it.
    /// </summary>
    private void CommitFrame(FrameLoad load)
    {
        if (load.Committed) return;
        load.Committed = true;
        // A frame whose request ended with the load of the page keeps the document that it shows.
        if (IsStopped(load.Load)) EndFrameLoad(load);
        if (load.Ended)
        {
            load.Fetch?.Dispose();
            return;
        }
        // A style sheet is fetched in the middle of a drain, and a document can arrive meanwhile. Its parse delivers records of
        // its own, so it gets a drain of its own, and the one that waits finds its state as it left it.
        var interrupted = _drain.Draining || _drain.Recovering ? _drain : null;
        if (interrupted is not null) _drain = new ResourceDrain(interrupted);
        try { ShowFrameDocument(load); }
        finally
        {
            if (interrupted is not null)
            {
                _drain.MoveRecordsTo(interrupted);
                _drain = interrupted;
            }
            // A limit can stop this before the document is shown. The frame keeps the first one then, and its load has ended.
            if (!load.Ended && DomBrowsingContext.OfFrame(load.Frame)?.Active is { } shown) DomDocumentState.Of(shown).IsInitialAboutBlank = false;
            if (!load.Ended) QueueResourceEvent(load.Frame, "load", afterParse: true);
            EndFrameLoad(load);
            // A frame that a script inserts gets here without a wait, which would take it out of the queue.
            while (_arrivedFrames.TryPeek(out var arrived) && arrived.Committed) _arrivedFrames.TryDequeue(out _);
        }
    }

    private void ShowFrameDocument(FrameLoad load)
    {
        var frame = load.Frame;
        var url = load.Url;
        var markup = load.Srcdoc ?? "";
        var contentType = DomContentType.Html;
        // HTML shows a document of an opaque origin for a network error and for content without a DOM, and the
        // element hears load as for any other document: a page cannot tell a failure from another origin's document.
        // https://html.spec.whatwg.org/multipage/document-lifecycle.html#read-ua-inline
        var unreadable = false;
        DateTimeOffset? lastModified = null;
        string? defaultStyle = null;
        if (load.Fetch is { } fetch)
        {
            void Failed(string message)
            {
                unreadable = true;
                Report(PageErrorKind.ReportedError, message, load.Url);
            }
            // Nothing failed and nothing came: the page is being left.
            if (EndFetch(fetch, Failed) is not { } body) { if (!unreadable) return; }
            // Neither is a document, so the frame keeps the one it shows. A first about:blank fires no load then.
            // https://html.spec.whatwg.org/multipage/browsing-the-web.html#attempt-to-populate-the-history-entry's-document
            else if (body.IsDownload || DocumentFetch.IsNoContent(body.Status))
            {
                if (body.IsDownload) Report(PageErrorKind.ReportedError, "'" + body.Url + "' is a download, which a frame does not show.", load.Url);
                if (DomBrowsingContext.OfFrame(frame)?.Active is { } shown && DomDocumentState.Of(shown).IsInitialAboutBlank)
                {
                    FinishInitialDocument(shown);
                    FrameWindows.DocumentRealm(_runtime, shown).LoadCompleted = true;
                }
                return;
            }
            else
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
        if (DomBrowsingContext.OfFrame(frame) is not { Active: { } previous } context) return;
        if (load.KeepsInitialDocument && DomDocumentState.Of(previous).IsInitialAboutBlank)
        {
            // https://html.spec.whatwg.org/multipage/iframe-embed-object.html#process-the-iframe-attributes: "If url matches
            // about:blank and initialInsertion is true".
            DomDocumentState.Of(previous).Url = url;
            FinishInitialDocument(previous);
            return;
        }
        var document = load.Creator.CreateDocument(url, contentType, unreadable, lastModified);
        DomDocumentState.Of(document).ReadyState = "loading";
        ApplyDefaultStyle(document, defaultStyle);
        RetireDocumentWatches(previous);
        context.Activate(document);
        FrameWindows.KeepInitialWindow(_runtime, previous, document);
        EndWorkOfInactiveDocuments();
        var dom = FrameWindows.DocumentRealm(_runtime, document);
        dom.AssociateContext(context);
        Parse(document, markup, isSrcdoc: load.Srcdoc is not null);
        // HTML's fragment navigation selects an indicated element from this completed
        // child document, just as FinishLoad does for the principal document.
        DomDocumentState.SelectNavigationTarget(dom, document);
        dom.CreationRealmOf(document);
        dom.AssociateTemplateContents(document);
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
            PrepareModule(modules, script);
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

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/scripting.html#prepare-the-script-element takes the text or the <c>src</c>, and the
    /// base URL of the document for both. The module runs later, and a script or a <c>base</c> element can have changed them by then.
    /// </summary>
    private PreparedModule PrepareModule(PageModuleScriptLoader loader, Element script)
    {
        var source = Attribute(script, "src");
        return _resourceSources.GetValue(script, static _ => new ResourceSource()).Module =
            new PreparedModule(loader.BaseUrl, source, source is null ? ScriptTextOf(script) : null);
    }

    // Only a module can end later than its insertion, so a classic script waits here only behind one. A script delays the load
    // until it leaves the list, and it leaves the list however it ends. The next one gets a task of its own, because the failure
    // of a limit can be on its way to the page loop then.
    private void RunInOrder(PageModuleScriptLoader loader, Element script, Action<Action> run)
    {
        var document = script.OwnerDocument!;
        var load = _runtime.LoadToken;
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
                if (load.IsCancellationRequested)
                {
                    // Those behind it waited for the same load.
                    while (loader.InOrder.TryDequeue(out _))
                    {
                        loader.PendingScripts--;
                        EndResourceDelay();
                    }
                    return;
                }
                if (loader.InOrder.TryPeek(out var next)) _runtime.Engine.Tasks.Post(next);
                // The load of a frame can have waited only for this script. While it parses, CommitFrame does this at the end.
                else if (IsFrameDocument(document) && !_nativeParses.ContainsKey(document))
                    _runtime.Engine.Tasks.Post(() => { if (FrameWindows.ElementOf(document) is { } frame) FinishFrame(frame); });
            }
        }
    }
}
