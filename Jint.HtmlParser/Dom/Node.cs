namespace Jint.HtmlParser;

/// <summary>The native kinds of nodes in a document tree.</summary>
public enum NodeType
{
    Element = 1,
    Text = 3,
    CDataSection = 4,
    ProcessingInstruction = 7,
    Comment = 8,
    Document = 9,
    DocumentType = 10,
    DocumentFragment = 11
}

/// <summary>A stable-identity node in a mutable document tree.</summary>
/// <remarks>A document and all its nodes are single-owner mutable objects. A host must serialize access.</remarks>
public abstract partial class Node
{
    private Document? _ownerDocument;
    private protected NodeRareData? _rare;
    internal object? _browserWrapper;
    internal object? _browserCreationRealm;
    internal bool _subtreeMayContainMeta;

    internal void MarkSubtreeMayContainMeta()
    {
        for (Node? current = this; current is not null && !current._subtreeMayContainMeta;
            current = current.ParentNode ?? (current as ShadowRoot)?.Host)
        {
            current._subtreeMayContainMeta = true;
        }
    }

    private protected virtual NodeRareData CreateRareData() => new();
    private protected NodeRareData Rare => _rare ??= CreateRareData();

    internal NativeIdIndex IdIndex => Rare.IdIndex ??= new();

    internal HtmlFormIndex? FormIndex
    {
        get => _rare?.FormIndex;
        set { if (value is not null || _rare is not null) Rare.FormIndex = value; }
    }

    internal HtmlRadioGroupIndex? RadioIndex
    {
        get => _rare?.RadioIndex;
        set { if (value is not null || _rare is not null) Rare.RadioIndex = value; }
    }

    // Of a form or a document that was asked for a name none of its elements has.
    internal HtmlSupportedNames? SupportedNames
    {
        get => _rare?.SupportedNames;
        set { if (value is not null || _rare is not null) Rare.SupportedNames = value; }
    }

    internal HtmlFormWorkProbe? FormWorkProbe
    {
        get => _rare?.FormWorkProbe;
        set { if (value is not null || _rare is not null) Rare.FormWorkProbe = value; }
    }

    // Stored distribution and manual intent are separate DOM concepts. A manual
    // link is weak so a detached slottable does not retain an otherwise dead slot.
    internal Element? StoredAssignedSlot
    {
        get => _rare?.StoredAssignedSlot;
        set { if (value is not null || _rare is not null) Rare.StoredAssignedSlot = value; }
    }

    internal WeakReference<Element>? ManualSlot
    {
        get => _rare?.ManualSlot;
        set { if (value is not null || _rare is not null) Rare.ManualSlot = value; }
    }

    internal ShadowRoot? TreeShadowRoot
    {
        get => _rare?.TreeShadowRoot;
        set { if (value is not null || _rare is not null) Rare.TreeShadowRoot = value; }
    }

    internal EndpointBucket? RangeEndpoints
    {
        get => _rare?.RangeEndpoints;
        set { if (value is not null || _rare is not null) Rare.RangeEndpoints = value; }
    }

    internal List<WeakReference<DomNodeIterator>>? RootIterators
    {
        get => _rare?.RootIterators;
        set { if (value is not null || _rare is not null) Rare.RootIterators = value; }
    }

    internal int IteratorRootSweepCursor
    {
        get => _rare?.IteratorRootSweepCursor ?? 0;
        set { if (value != 0 || _rare is not null) Rare.IteratorRootSweepCursor = value; }
    }

    /// <summary>The cursor behind this node's live child list, or null when nothing asked for one.</summary>
    internal ChildNodeCursor? ExistingChildCursor => _rare?.ChildCursor;

    /// <summary>This node's live child-list cursor, created on first use.</summary>
    internal ChildNodeCursor ChildCursor => Rare.ChildCursor ??= new ChildNodeCursor();

    /// <summary>The host's per-node view bundle (Browser's <c>childNodes</c>, <c>children</c>, <c>attributes</c>, <c>classList</c>).</summary>
    /// <remarks>Opaque to native code, which never reads it. The host decides what it holds and clears whatever references an engine when that engine is disposed.</remarks>
    internal object? BrowserViews
    {
        get => _rare?.BrowserViews;
        set { if (value is not null || _rare is not null) Rare.BrowserViews = value; }
    }

    internal Node(Document? ownerDocument) => _ownerDocument = ownerDocument;

    public abstract NodeType NodeType { get; }
    public Document? OwnerDocument => _ownerDocument;
    public Node? ParentNode { get; private set; }
    public Node? FirstChild { get; private set; }
    public Node? LastChild { get; private set; }
    public Node? PreviousSibling { get; private set; }
    public Node? NextSibling { get; private set; }
    public int ChildCount { get; private set; }

    /// <summary>Enumerates the current child links. Mutation during enumeration is unsupported.</summary>
    public IEnumerable<Node> ChildNodes
    {
        get
        {
            for (var child = FirstChild; child is not null; child = child.NextSibling)
            {
                yield return child;
            }
        }
    }

    /// <summary>Creates a detached copy of this node, optionally including descendants.</summary>
    public Node CloneNode(bool deep = false) => NodeCloner.Clone(this, this as Document ?? _ownerDocument!, deep);

    // A clone is already valid by its source tree. Preserve the insertion's
    // assignment steps without repeating public ancestor validation.
    internal void AppendClonedChild(Node child, CancellationToken cancellationToken = default)
        => AppendClonedChild(child, null, cancellationToken);
    internal void AppendClonedChild(Node child, HtmlSelectWorkContext? context, CancellationToken cancellationToken)
    {
        using var rangeMutation = new RangeMutationScope(this as Document ?? _ownerDocument!, child.OwnerDocument);
        LiveTraversalTracking.Insert(this, null, 1);
        LinkBefore(child, null);
        SlotAssignment.AfterInsertion(this, child, null);
        HtmlFormAssociation.Inserted(child);
        HtmlSelectMutations.InsertedWithWork(child, markDocument: false, context, cancellationToken);
        HtmlTextAreaMutations.ChildrenChanged(this, mayShorten: false, markDocument: false);
    }

    // Trusted fresh-node parser insertion. The caller has established the full
    // document shape and host-inclusive cycle conditions before this O(1) link.
    internal void AppendParsedChild(Node child)
    {
        using var rangeMutation = new RangeMutationScope(this as Document ?? _ownerDocument!, child?.OwnerDocument);
        ArgumentNullException.ThrowIfNull(child);
        EnsureContainer();
        EnsureFreshParsedChild(child);
        InsertValidated(child, null, preserveUnobservedAncestry: true);
    }

    // DOM Standard §4.2.3 insertion steps. The parser has already proved
    // document shape and host-inclusive acyclicity.
    // Only directly inspectable preconditions are checked here; an ancestor walk
    // would repeat the same prefix for every fostered insertion.
    internal void InsertParsedBefore(Node child, Node? referenceChild, CancellationToken cancellationToken)
        => InsertParsedBefore(child, referenceChild, null, cancellationToken);

    // Per-invocation checkpoint permits a test to cancel after the complete
    // semantic commit. It is neither stored nor used by production parsing.
    internal void InsertParsedBefore(Node child, Node? referenceChild, Action? afterCommitCheckpoint,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(child);
        EnsureContainer();
        if (referenceChild is not null && !ReferenceEquals(referenceChild.ParentNode, this))
        {
            throw new InvalidOperationException("Parsed insertion requires a child of this destination as its reference.");
        }

        EnsureFreshParsedChild(child);
        cancellationToken.ThrowIfCancellationRequested();
        InsertValidated(child, referenceChild, preserveUnobservedAncestry: true);
        cancellationToken.ThrowIfCancellationRequested();
        afterCommitCheckpoint?.Invoke();
        cancellationToken.ThrowIfCancellationRequested();
    }

    private void EnsureFreshParsedChild(Node child)
    {
        if (ReferenceEquals(child, this) ||
            ReferenceEquals((this as DocumentFragment)?.Host, child) ||
            child is Document or DocumentFragment || child.ParentNode is not null ||
            child.FirstChild is not null || child.LastChild is not null || child.ChildCount != 0 ||
            child.PreviousSibling is not null || child.NextSibling is not null ||
            child.MutationRegistrations is not null ||
            !ReferenceEquals(child.OwnerDocument, this as Document ?? _ownerDocument))
        {
            throw new InvalidOperationException("Parsed insertion requires a fresh detached node with this owner.");
        }
    }

    // DOM Standard §4.2.3: pre-insert, replace and remove algorithms. Validation
    // precedes link changes so a failed insertion leaves both trees intact.
    public Node AppendChild(Node child) => InsertBefore(child, null);

    internal void EnsurePreInsert(Node child, Node? referenceChild)
    {
        EnsureContainer();
        if (child is ShadowRoot) throw DomException.Hierarchy();
        RejectAncestor(child);
        if (referenceChild is not null && !ReferenceEquals(referenceChild.ParentNode, this)) throw DomException.NotFound();
        ValidateInsertion(CollectIncoming(child), referenceChild, null);
    }

    public Node InsertBefore(Node child, Node? referenceChild)
    {
        using var rangeMutation = new RangeMutationScope(this as Document ?? _ownerDocument!, child?.OwnerDocument);
        ArgumentNullException.ThrowIfNull(child);
        EnsureContainer();
        RejectAncestor(child);
        if (referenceChild is not null && referenceChild.ParentNode != this)
        {
            throw DomException.NotFound();
        }

        if (ReferenceEquals(child, referenceChild))
        {
            referenceChild = child.NextSibling;
        }

        var incoming = CollectIncoming(child);
        ValidateInsertion(incoming, referenceChild, null);
        var destinationDocument = this as Document ?? _ownerDocument!;
        if (child is DocumentFragment)
        {
            if (incoming.Count == 0)
            {
                return child;
            }

            var previousSibling = referenceChild is null ? LastChild : referenceChild.PreviousSibling;
            for (var i = 0; i < incoming.Count; i++)
            {
                Detach(incoming[i], suppressRecord: true);
            }

            MutationTracking.QueueChildList(child, (IReadOnlyList<Node>?) null, incoming.Many, null, null);
            var matches = destinationDocument.MayCaptureHtmlMetaInsertions
                ? MutationTracking.Match(this, MutationRecordKind.ChildList) : null;
            HtmlMetaInsertionCapture? capture = null;
            try
            {
                capture = HtmlMetaInsertionCapture.Reserve(this, incoming[0], matches, incoming.Count,
                    previous: previousSibling, next: referenceChild);
                if (capture is null) LiveTraversalTracking.Insert(this, referenceChild, (uint) incoming.Count);
                for (var i = 0; i < incoming.Count; i++)
                {
                    var node = incoming[i];
                    Adopt(node, destinationDocument);
                    InsertValidated(node, referenceChild, suppressRecord: true, suppressSemantic: true,
                        suppressLiveInsertion: capture is null, insertionCapture: capture);
                }
                if (capture is null) HtmlTextAreaMutations.ChildrenChanged(this, mayShorten: false);
                capture?.MarkPublished();
                MutationTracking.QueueChildList(this, incoming.Many, null, previousSibling, referenceChild, capture is null ? null : matches, capture?.Facts);
            }
            catch
            {
                if (capture is not null || matches is { CaptureHtmlMetaInsertions: true, TargetWasConnected: true })
                    rangeMutation.DeferNotifications();
                capture?.PublishFailure();
                throw;
            }
        }
        else
        {
            Detach(child);
            Adopt(child, destinationDocument);
            InsertValidated(child, referenceChild);
        }

        return child;
    }

    public Node ReplaceChild(Node child, Node oldChild)
    {
        using var rangeMutation = new RangeMutationScope(this as Document ?? _ownerDocument!, child?.OwnerDocument);
        ArgumentNullException.ThrowIfNull(child);
        ArgumentNullException.ThrowIfNull(oldChild);
        EnsureContainer();
        RejectAncestor(child);
        if (oldChild.ParentNode != this) throw DomException.NotFound();
        var incoming = CollectIncoming(child);
        ValidateInsertion(incoming, oldChild, oldChild);
        var destinationDocument = this as Document ?? _ownerDocument!;
        var previous = oldChild.PreviousSibling;
        var anchor = oldChild.NextSibling;
        if (ReferenceEquals(anchor, child)) anchor = anchor.NextSibling;
        var targetMatches = MutationTracking.Match(this, MutationRecordKind.ChildList);
        HtmlMetaInsertionCapture? capture = null;
        try
        {
            capture = HtmlMetaInsertionCapture.ReserveWithRemovedNode(this,
                incoming.Count == 0 ? child : incoming[0], targetMatches, incoming.Count,
                ReferenceEquals(child, oldChild) ? null : oldChild, previous, anchor);
            if (child is DocumentFragment) Adopt(child, destinationDocument);
            else { Detach(child); Adopt(child, destinationDocument); }
            var removed = oldChild.ParentNode is not null;
            if (removed)
            {
                capture?.PrepareRemoval();
                Detach(oldChild, suppressRecord: true, removalCapture: capture);
            }
            if (child is DocumentFragment)
            {
                for (var i = 0; i < incoming.Count; i++) Detach(incoming[i], suppressRecord: true);
                if (incoming.Count != 0)
                    MutationTracking.QueueChildList(child, (IReadOnlyList<Node>?) null, incoming.Many, null, null);
                if (capture is null) LiveTraversalTracking.Insert(this, anchor, (uint) incoming.Count);
                for (var i = 0; i < incoming.Count; i++)
                {
                    var node = incoming[i];
                    Adopt(node, destinationDocument);
                    InsertValidated(node, anchor, suppressRecord: true, suppressSemantic: true,
                        suppressLiveInsertion: capture is null, insertionCapture: capture);
                }
                if (incoming.Count != 0 && capture is null) HtmlTextAreaMutations.ChildrenChanged(this, mayShorten: false);
                capture?.MarkPublished();
                if (targetMatches is not null)
                    MutationTracking.QueueChildList(this, incoming.Many,
                        removed ? new[] { oldChild } : null, previous, anchor, targetMatches, capture?.Facts);
            }
            else
            {
                InsertValidated(child, anchor, suppressRecord: true, insertionCapture: capture);
                capture?.MarkPublished();
                MutationTracking.QueueChildList(this, child, removed ? oldChild : null, previous, anchor,
                    targetMatches, capture?.Facts);
            }
            return oldChild;
        }
        catch
        {
            if (capture is not null || targetMatches is { CaptureHtmlMetaInsertions: true, TargetWasConnected: true })
                rangeMutation.DeferNotifications();
            capture?.PublishFailure();
            throw;
        }
    }

    public Node RemoveChild(Node child)
    {
        using var rangeMutation = new RangeMutationScope(this as Document ?? _ownerDocument!, child?.OwnerDocument);
        ArgumentNullException.ThrowIfNull(child);
        if (child.ParentNode != this)
        {
            throw DomException.NotFound();
        }

        Detach(child);
        return child;
    }

    /// <summary>Replaces all children with one node or a fragment's children, or clears them.</summary>
    public void ReplaceChildren(Node? replacement = null)
    {
        using var rangeMutation = new RangeMutationScope(this as Document ?? _ownerDocument!, replacement?.OwnerDocument);
        EnsureContainer();
        if (replacement is not null) RejectAncestor(replacement);
        var incoming = replacement is null ? default : CollectIncoming(replacement);
        ValidateReplacement(incoming);
        var destinationDocument = this as Document ?? _ownerDocument!;
        var targetMatches = MutationTracking.Match(this, MutationRecordKind.ChildList);
        List<Node>? removed = null;
        if (targetMatches is not null && ChildCount != 0)
        {
            removed = new List<Node>(ChildCount);
            for (var current = FirstChild; current is not null; current = current.NextSibling) removed.Add(current);
        }
        HtmlMetaInsertionCapture? capture = null;
        try
        {
            capture = HtmlMetaInsertionCapture.Reserve(this, incoming.Count == 0 ? this : incoming[0],
                targetMatches, incoming.Count, removed);
            var removalLengths = HtmlTextAreaMutations.RemovalSuffixLengths(this);
            var removalIndex = 0;
            while (FirstChild is { } child)
            {
                capture?.PrepareRemoval();
                Detach(child, suppressRecord: true, suppressSemantic: true, removalCapture: capture);
                var remainingLength = removalLengths is null ? null :
                    (uint?) (removalIndex + 1 < removalLengths.Length ? removalLengths[removalIndex + 1] : 0);
                HtmlTextAreaMutations.ChildrenChanged(this, knownApiLength: remainingLength);
                removalIndex++;
            }
            if (replacement is DocumentFragment && incoming.Count != 0)
            {
                for (var i = 0; i < incoming.Count; i++) Detach(incoming[i], suppressRecord: true);
                MutationTracking.QueueChildList(replacement, (IReadOnlyList<Node>?) null, incoming.Many, null, null);
            }
            for (var i = 0; i < incoming.Count; i++)
            {
                var node = incoming[i];
                if (replacement is not DocumentFragment) Detach(node);
                Adopt(node, destinationDocument);
                InsertValidated(node, null, suppressRecord: true, suppressSemantic: true, insertionCapture: capture);
            }
            if (incoming.Count != 0 && capture is null) HtmlTextAreaMutations.ChildrenChanged(this, mayShorten: false);
            capture?.MarkPublished();
            if (targetMatches is not null && (incoming.Count != 0 || removed is { Count: > 0 }))
            {
                if (replacement is DocumentFragment)
                    MutationTracking.QueueChildList(this, incoming.Many, removed, null, null, targetMatches, capture?.Facts);
                else if (incoming.Count != 0)
                    MutationTracking.QueueChildList(this, new[] { incoming[0] }, removed, null, null, targetMatches, capture?.Facts);
                else
                    MutationTracking.QueueChildList(this, (IReadOnlyList<Node>?) null, removed, null, null, targetMatches, capture?.Facts);
            }
        }
        catch
        {
            if (capture is not null || targetMatches is { CaptureHtmlMetaInsertions: true, TargetWasConnected: true })
                rangeMutation.DeferNotifications();
            capture?.PublishFailure();
            throw;
        }
    }

    internal void AdoptInto(Document destination)
    {
        using var rangeMutation = new RangeMutationScope(this as Document ?? _ownerDocument!, destination);
        Detach(this);
        Adopt(this, destination);
    }

    private void EnsureContainer()
    {
        if (this is not Document and not Element and not DocumentFragment)
        {
            throw DomException.Hierarchy();
        }
    }

    private void RejectAncestor(Node candidate)
    {
        for (Node? ancestor = this; ancestor is not null; ancestor = ancestor.ParentNode ?? (ancestor as DocumentFragment)?.Host)
        {
            if (ReferenceEquals(ancestor, candidate))
            {
                throw DomException.Hierarchy();
            }
        }
    }

    private static Incoming CollectIncoming(Node child)
    {
        if (child is not DocumentFragment)
        {
            return new Incoming(child);
        }

        var nodes = new List<Node>(child.ChildCount);
        for (var current = child.FirstChild; current is not null; current = current.NextSibling)
        {
            nodes.Add(current);
        }

        return new Incoming(nodes);
    }

    private void ValidateInsertion(Incoming incoming, Node? referenceChild, Node? replacedChild)
    {
        for (var i = 0; i < incoming.Count; i++)
        {
            var node = incoming[i];
            if (node is Document || node is DocumentType && this is not Document)
            {
                throw DomException.Hierarchy();
            }

            if (node is Text or CDataSection && this is Document)
            {
                throw DomException.Hierarchy();
            }

        }

        if (this is Document)
        {
            ValidateDocumentOrder(incoming, referenceChild, replacedChild);
        }
    }

    private void ValidateReplacement(Incoming incoming)
    {
        var seenElement = false;
        var seenDoctype = false;
        for (var i = 0; i < incoming.Count; i++)
        {
            var node = incoming[i];
            if (node is Document || node is DocumentType && this is not Document ||
                node is Text or CDataSection && this is Document)
            {
                throw DomException.Hierarchy();
            }

            if (this is Document)
            {
                if (node is Element)
                {
                    if (seenElement)
                    {
                        throw DomException.Hierarchy();
                    }

                    seenElement = true;
                }
                else if (node is DocumentType)
                {
                    if (seenDoctype || seenElement)
                    {
                        throw DomException.Hierarchy();
                    }

                    seenDoctype = true;
                }
            }
        }
    }

    private void ValidateDocumentOrder(Incoming incoming, Node? referenceChild, Node? replacedChild)
    {
        // Appending comments and processing instructions is common while parsing a
        // document, including in fragments. They cannot affect its one-element/doctype
        // order, so avoid a whole-document copy for every such append.
        if (referenceChild is null && replacedChild is null)
        {
            var ancillaryOnly = true;
            for (var i = 0; i < incoming.Count; i++)
            {
                if (incoming[i] is not Comment and not ProcessingInstruction)
                {
                    ancillaryOnly = false;
                    break;
                }
            }

            if (ancillaryOnly)
            {
                return;
            }
        }

        var resulting = new List<Node>(ChildCount + incoming.Count);
        var moved = incoming.Count > 8 ? incoming.ToSet() : null;
        var insertionIndex = 0;
        for (var current = FirstChild; current is not null; current = current.NextSibling)
        {
            if (ReferenceEquals(current, referenceChild))
            {
                insertionIndex = resulting.Count;
            }

            if (!ReferenceEquals(current, replacedChild) && !(moved?.Contains(current) ?? incoming.Contains(current)))
            {
                resulting.Add(current);
            }
        }

        // A moved node before the insertion point was removed from the candidate list.
        if (referenceChild is null)
        {
            insertionIndex = resulting.Count;
        }

        incoming.InsertInto(resulting, insertionIndex);
        var seenElement = false;
        var seenDoctype = false;
        foreach (var node in resulting)
        {
            switch (node)
            {
                case Element:
                    if (seenElement)
                    {
                        throw DomException.Hierarchy();
                    }

                    seenElement = true;
                    break;
                case DocumentType:
                    if (seenDoctype || seenElement)
                    {
                        throw DomException.Hierarchy();
                    }

                    seenDoctype = true;
                    break;
            }
        }
    }

    /// <summary>Removes empty Text nodes and merges adjacent exclusive Text nodes in this ordinary subtree.</summary>
    /// <remarks>CDATA sections separate merge runs. Live ranges and mutation records follow the DOM normalization steps.</remarks>
    public void Normalize() => NativeCharacterData.Normalize(this);

    internal void RemoveForNormalization(uint index)
    {
        using var rangeMutation = new RangeMutationScope(_ownerDocument!);
        Detach(this, knownIndex: index);
    }

    private static void Detach(Node node, bool suppressRecord = false, bool suppressSemantic = false, uint? knownIndex = null,
        HtmlMetaInsertionCapture? removalCapture = null)
    {
        var parent = node.ParentNode;
        if (parent is null)
        {
            return;
        }

        LiveTraversalTracking.Remove(node, parent, knownIndex);
        IteratorTracking.Remove(node, parent as Document ?? parent.OwnerDocument!);
        var formRemoval = HtmlFormAssociation.BeforeRemoval(node, parent);
        var previousSibling = node.PreviousSibling;
        var nextSibling = node.NextSibling;
        var matches = suppressRecord ? null : MutationTracking.Match(parent, MutationRecordKind.ChildList, changedChild: node);
        MutationTracking.CaptureTransients(parent, node);

        ChildNodeCursor.Removing(parent, node);
        if (node.PreviousSibling is { } previous)
        {
            previous.NextSibling = node.NextSibling;
        }
        else
        {
            parent.FirstChild = node.NextSibling;
        }

        if (node.NextSibling is { } next)
        {
            next.PreviousSibling = node.PreviousSibling;
        }
        else
        {
            parent.LastChild = node.PreviousSibling;
        }

        (parent as Document ?? parent._ownerDocument!).MarkTreeMutation(node);
        parent.ChildCount--;
        node.ParentNode = null;
        node.PreviousSibling = null;
        node.NextSibling = null;
        removalCapture?.CommittedRemoval(node);
        var owner = parent as Document ?? parent._ownerDocument!;
        // HTML's removing steps hide a showing popover in the removed subtree; a document with none pays a null check.
        if (owner.PopoverTopLayer is { Count: > 0 }) HtmlPopoverState.Removing(owner, node);
        owner.MarkMutation(parent, NativeMutationKind.ChildList, changedChild: node);
        SlotAssignment.AfterRemoval(parent, node);
        HtmlFormAssociation.Removed(node, formRemoval);
        HtmlSelectMutations.Removed(node, parent);
        if (!suppressSemantic) HtmlTextAreaMutations.ChildrenChanged(parent);
        if (!suppressRecord)
        {
            MutationTracking.QueueChildList(parent, null, node, previousSibling, nextSibling, matches);
        }
    }

    private void LinkBefore(Node node, Node? referenceChild)
    {
        ChildNodeCursor.Inserting(this, referenceChild);
        node.ParentNode = this;
        node.NextSibling = referenceChild;
        node.PreviousSibling = referenceChild?.PreviousSibling ?? (referenceChild is null ? LastChild : null);
        if (node.PreviousSibling is { } previous)
        {
            previous.NextSibling = node;
        }
        else
        {
            FirstChild = node;
        }

        if (referenceChild is not null)
        {
            referenceChild.PreviousSibling = node;
        }
        else
        {
            LastChild = node;
        }

        if (node._subtreeMayContainMeta)
        {
            MarkSubtreeMayContainMeta();
        }

        (this as Document ?? _ownerDocument!).MarkTreeMutation(node);
        ChildCount++;
    }

    private void InsertValidated(Node node, Node? referenceChild, bool suppressRecord = false,
        bool suppressSemantic = false, bool suppressLiveInsertion = false,
        HtmlMetaInsertionCapture? insertionCapture = null, bool preserveUnobservedAncestry = false)
    {
        using var rangeMutation = new RangeMutationScope(this as Document ?? _ownerDocument!);
        var previousSibling = referenceChild is null ? LastChild : referenceChild.PreviousSibling;
        // A subtree that cannot contain a meta element has no default-style facts to capture,
        // which is every freshly parsed leaf; ordinary record queuing covers it.
        var matches = suppressRecord || !(this as Document ?? _ownerDocument!).MayCaptureHtmlMetaInsertions ||
            !HtmlMetaInsertionCapture.MayContainMeta(node)
            ? null : MutationTracking.Match(this, MutationRecordKind.ChildList);
        HtmlMetaInsertionCapture? ownCapture = null;
        var capture = insertionCapture;
        try
        {
            if (!suppressRecord)
                ownCapture = HtmlMetaInsertionCapture.Reserve(this, node, matches, 1,
                    previous: previousSibling, next: referenceChild);
            capture ??= ownCapture;
            capture?.Prepare(this, node);
            if (!suppressLiveInsertion) LiveTraversalTracking.Insert(this, referenceChild, 1);
            LinkBefore(node, referenceChild);
            capture?.Committed(node);
            (this as Document ?? _ownerDocument!).MarkMutation(this, NativeMutationKind.ChildList,
                changedChild: node,
                preserveUnobservedAncestry: preserveUnobservedAncestry);
            if (capture is not null && suppressSemantic)
                HtmlTextAreaMutations.ChildrenChanged(this, mayShorten: false);
            SlotAssignment.AfterInsertion(this, node, referenceChild);
            HtmlFormAssociation.Inserted(node);
            HtmlSelectMutations.Inserted(node);
            if (!suppressSemantic) HtmlTextAreaMutations.ChildrenChanged(this, mayShorten: false);
            if (!suppressRecord)
            {
                ownCapture?.MarkPublished();
                MutationTracking.QueueChildList(this, node, null, previousSibling, referenceChild, ownCapture is null ? null : matches, ownCapture?.Facts);
            }
        }
        catch
        {
            if (capture is not null || matches is { CaptureHtmlMetaInsertions: true, TargetWasConnected: true })
                rangeMutation.DeferNotifications();
            ownCapture?.PublishFailure();
            throw;
        }
    }

    private static void Adopt(Node node, Document destination)
    {
        // Only a changed node document runs template adoption hooks. Explicit
        // same-document AdoptNode still detaches the node before reaching here.
        if (ReferenceEquals(node._ownerDocument, destination))
        {
            return;
        }

        var pending = new Stack<(Node Node, Document Owner, bool TemplateBoundary)>();
        pending.Push((node, destination, false));
        while (pending.TryPop(out var current))
        {
            // An already-owned template content fragment is a separate inert-owner
            // boundary. An already-owned shadow root or ordinary descendant is
            // still visited: the outer host's changed-document adoption walks
            // every shadow-including descendant, regardless of individual owners.
            var sameOwner = ReferenceEquals(current.Node._ownerDocument, current.Owner);
            if (current.TemplateBoundary && sameOwner)
            {
                continue;
            }

            // A shadow or detached ordinary root can retain its form index across
            // adoption. Its new node document must know that ID edits can reach it.
            if (current.Node.FormIndex is not null)
            {
                current.Owner.HasFormIndex = true;
            }

            if (!sameOwner)
            {
                var oldDocument = current.Node._ownerDocument;
                oldDocument?.AdoptionObserver?.Adopting(current.Node);
                if (oldDocument is not null) current.Owner.RecordCreatedElementKinds(oldDocument.CreatedElementKinds);
                current.Node._ownerDocument = current.Owner;
                LiveTraversalTracking.Rehome(current.Node.RangeEndpoints, current.Owner);
                IteratorTracking.Rehome(current.Node.RootIterators, current.Owner);
                if (current.Node.MutationRegistrations is not null)
                {
                    current.Owner.MarkMutationRegistrationsPresent();
                    if (oldDocument?.MayCaptureHtmlMetaInsertions == true)
                    {
                        var registrations = current.Node.MutationRegistrations;
                        for (var i = 0; i < registrations.Count; i++)
                            if (registrations[i].Registration.Subscription.CaptureHtmlMetaInsertions)
                                current.Owner.MarkHtmlMetaCapturePresent();
                    }
                }

                oldDocument?.MarkMutation();
                current.Owner.MarkMutation();
            }

            if (current.Node is Element element)
            {
                element.AdoptAttributes(current.Owner);
                if (element.CustomElementRegistry is null || !element.CustomElementRegistry.IsScoped)
                {
                    var parent = element.ParentNode;
                    var registry = element.CustomElementRegistry is not null || parent is null ||
                                   parent is DocumentFragment and not ShadowRoot
                        ? current.Owner.CustomElementRegistry
                        : parent switch
                        {
                            Element parentElement => parentElement.CustomElementRegistry,
                            ShadowRoot parentShadow => parentShadow.CustomElementRegistry,
                            Document parentDocument => parentDocument.CustomElementRegistry,
                            _ => null
                        };
                    element.SetCustomElementRegistry(EffectiveGlobalRegistry(registry));
                }

                if (element.AttachedShadowRoot is { } shadowRoot)
                {
                    pending.Push((shadowRoot, current.Owner, false));
                }

                if (element.TemplateContent is { } content && content is not ShadowRoot)
                {
                    pending.Push((content, current.Owner.GetTemplateContentsOwnerDocument(), true));
                }
            }
            else if (current.Node is ShadowRoot shadow &&
                     (shadow.CustomElementRegistry is null && !shadow.KeepCustomElementRegistryNull ||
                      shadow.CustomElementRegistry is { IsScoped: false }))
            {
                shadow.SetCustomElementRegistry(EffectiveGlobalRegistry(current.Owner.CustomElementRegistry));
            }

            for (var child = current.Node.FirstChild; child is not null; child = child.NextSibling)
            {
                pending.Push((child, current.Owner, false));
            }
        }
    }

    private static CustomElementRegistryIdentity? EffectiveGlobalRegistry(CustomElementRegistryIdentity? registry)
        => registry is { IsScoped: false } ? registry : null;

    // The normal element append needs no incoming-node collection allocation. A fragment
    // snapshots its children because detaching them changes the linked list as it is consumed.
    private readonly struct Incoming
    {
        private readonly Node? _single;
        private readonly List<Node>? _many;

        internal Incoming(Node single) => _single = single;
        internal Incoming(List<Node> many) => _many = many;
        internal int Count => _many?.Count ?? (_single is null ? 0 : 1);
        internal Node this[int index] => _many is null ? index == 0 ? _single! : throw new ArgumentOutOfRangeException(nameof(index)) : _many[index];
        internal bool Contains(Node node) => _many?.Contains(node) ?? ReferenceEquals(_single, node);
        internal IReadOnlyList<Node>? Many => _many;
        internal HashSet<Node> ToSet() => _many is null ? [_single!] : new HashSet<Node>(_many);
        internal void InsertInto(List<Node> destination, int index)
        {
            if (_many is not null)
            {
                destination.InsertRange(index, _many);
            }
            else if (_single is not null)
            {
                destination.Insert(index, _single);
            }
        }
    }
}
