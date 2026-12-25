using Jint.HtmlParser;
using Jint.Browser.Dom;

namespace Jint.Browser.CustomElements;

/// <summary>
/// Collects native tree and attribute mutation records for custom-element reactions.
/// </summary>
/// <remarks>
/// <para>
/// Tree subscriptions watch documents and shadow roots. Per-element attribute subscriptions also watch
/// detached elements and retain old values. Trusted pending-record callbacks only enqueue work;
/// FlushNativeMutations consumes records and the reaction drain decides when script may run.
/// A DOM mutator must finish before delivering reactions, and parser-thread arrivals never run script.
/// </para>
/// <para>
/// <b>Nothing is watched until the first definition.</b> A connected, disconnected, adopted or
/// attribute reaction needs an element in the custom state, which needs a definition, and an upgrade needs
/// one too; <c>define</c> itself walks the document for the elements already there
/// (https://html.spec.whatwg.org/multipage/custom-elements.html#dom-customelementregistry-define step 14,
/// shadow-including tree order). Until then every record a subscription queued would be translated by
/// <see cref="FlushNativeMutations"/> into nothing, so <see cref="EnsureWatchingNode"/> returns before it
/// allocates, walks or subscribes, and a page whose script merely reads <c>customElements</c> pays no
/// <c>MutationRecord</c> and no drain job per DOM mutation. A definition is never removed, so the gate
/// only ever opens. A shadow root holding a custom element is watched from the element's record
/// (<see cref="ObserveAttributes"/>), which <c>define</c>'s upgrades create, so a tree that matters is
/// still watched when its elements are moved out by a receiver in some other tree.
/// </para>
/// </remarks>
internal sealed partial class CustomElementRegistry
{
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Node, MutationSubscription> _trees = new();
    private readonly List<WeakReference<MutationSubscription>> _nativeSubscriptions = [];
    private readonly Queue<MutationSubscription> _pendingNativeMutations = new();
    private readonly HashSet<MutationSubscription> _pendingNativeSubscriptions = new();

    // Built once, because the method-group and closure forms allocate a delegate at every use.
    private readonly Action<int> _constraintCheckpoint;
    private readonly Action<Element> _connectedVisit;
    private readonly Action<Element> _disconnectedVisit;
    private readonly Action<Element> _tryUpgradeVisit;

    internal void EnsureWatching(Document document)
    {
        EnsureWatchingTree(document);
    }

    /// <summary>
    /// Watches the tree <paramref name="node"/> is about to be mutated in, so its reactions are seen. A no-op
    /// until a definition exists; see the type's remarks.
    /// </summary>
    internal void EnsureWatchingNode(Node node)
    {
        if (_byName.Count == 0) return;
        if ((node as Document ?? node.OwnerDocument) is { } document) EnsureWatching(document);
        if (RootOf(node) is ShadowRoot shadow) EnsureWatchingTree(shadow);
    }

    /// <summary>
    /// The root of <paramref name="node"/>'s own tree, checked against the engine's constraints and the
    /// page's cancellation the way every walk over an unbounded depth is.
    /// </summary>
    private Node RootOf(Node node)
    {
        var token = _runtime.Dom.CancellationToken;
        token.ThrowIfCancellationRequested();
        _runtime.Engine.Constraints.Check();
        return ShadowTree.GetRoot(node, composed: false, _constraintCheckpoint, token);
    }

    private void EnsureWatchingTree(Node root)
    {
        if (_trees.TryGetValue(root, out _)) return;
        var subscription = (root as Document ?? root.OwnerDocument!).ObserveMutations(root,
            new MutationObserverOptions { ChildList = true, Subtree = true });
        subscription.PendingRecord = QueueNativeMutation;
        _nativeSubscriptions.Add(new WeakReference<MutationSubscription>(subscription));
        _trees.Add(root, subscription);
    }

    // Trusted native scheduling only. Reactions are delivered after the complete DOM call.
    private void QueueNativeMutation(MutationSubscription source)
    {
        if (_pendingNativeSubscriptions.Add(source)) _pendingNativeMutations.Enqueue(source);
        Schedule();
    }

    private void ObserveAttributes(Element element, CustomElementRecord record)
    {
        EnsureWatching(element.OwnerDocument!);
        var root = RootOf(element);
        if (root is ShadowRoot) EnsureWatchingTree(root);
        if (record.NativeAttributes is not null) return;
        var subscription = element.OwnerDocument!.ObserveMutations(element,
            new MutationObserverOptions { Attributes = true, AttributeOldValue = true });
        subscription.PendingRecord = QueueNativeMutation;
        record.NativeAttributes = subscription;
        _nativeSubscriptions.Add(new WeakReference<MutationSubscription>(subscription));
    }

    private void ReleaseNativeSubscriptions()
    {
        foreach (var weak in _nativeSubscriptions)
        {
            if (weak.TryGetTarget(out var subscription)) subscription.Dispose();
        }
        _nativeSubscriptions.Clear();
        _pendingNativeMutations.Clear();
        _pendingNativeSubscriptions.Clear();
        _trees.Clear();
    }

    internal void FlushNativeMutations()
    {
        while (_pendingNativeMutations.TryDequeue(out var source))
        {
            _pendingNativeSubscriptions.Remove(source);
            var records = source.TakeRecordsForDelivery();
            for (var i = 0; i < records.Count; i++)
            {
                _runtime.Engine.Constraints.Check();
                var mutation = records[i];
                if (mutation.Kind == MutationRecordKind.ChildList)
                {
                    if (!mutation.TargetWasConnected) continue;
                    foreach (var removed in mutation.RemovedNodes) Walk(removed, _disconnectedVisit);
                    foreach (var added in mutation.AddedNodes) Walk(added, _connectedVisit);
                }
                else if (mutation.Kind == MutationRecordKind.Attributes && mutation.Target is Element element
                    && TryGetRecord(element) is { State: CustomElementState.Custom } record)
                {
                    var name = mutation.AttributeName!;
                    var value = element.GetAttributeNS(mutation.AttributeNamespace, name);
                    // The next record's old value is this mutation's new value, including removals.
                    for (var j = i + 1; j < records.Count; j++)
                    {
                        if ((j & 255) == 0) _runtime.Engine.Constraints.Check();
                        var next = records[j];
                        if (ReferenceEquals(next.Target, element) && next.AttributeName == name
                            && next.AttributeNamespace == mutation.AttributeNamespace)
                        {
                            value = next.OldValue;
                            break;
                        }
                    }
                    EnqueueCallback(element, record, CustomElementReactionKind.AttributeChanged,
                        name, mutation.OldValue, value);
                }
            }
        }
    }

    private void Connected(Element element)
    {
        if (TryGetRecord(element) is { State: CustomElementState.Custom } record)
        {
            ObserveAttributes(element, record);
            EnqueueCallback(element, record, CustomElementReactionKind.Connected);
            return;
        }

        TryUpgrade(element);
    }

    private void Disconnected(Element element)
    {
        if (TryGetRecord(element) is { State: CustomElementState.Custom } record)
        {
            EnqueueCallback(element, record, CustomElementReactionKind.Disconnected);
        }
    }

    /// <summary>
    /// https://dom.spec.whatwg.org/#dom-document-adoptnode: <c>Adopt</c>, and then
    /// <a href="https://dom.spec.whatwg.org/#concept-node-adopt">adopt</a>'s step 3.2 — "for each
    /// inclusiveDescendant ... that is custom, enqueue a custom element callback reaction with callback name
    /// <c>adoptedCallback</c> and « oldDocument, document »".
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>What that leaves is the adoption a page performs by inserting</b> —
    /// <c>otherDocument.body.appendChild(el)</c> and its siblings, where DOM's pre-insert adopts on the way
    /// past. Those enqueue no adopted reaction here. Generated mutators now call
    /// <c>DomFailures.PrepareMutation</c>, which watches the receiver's current document before
    /// insertion, so foreign-document connection and disconnection no longer require a new observation
    /// policy. The implicit adopted reaction remains a separate gap; explicit round trips and temporary
    /// document collection are covered by <c>CustomElementForeignDocumentTests</c>.
    /// </para>
    /// <para>
    /// The removal that adopting a <i>connected</i> node performs still reports itself the ordinary way, so
    /// the disconnection record is translated before <c>adoptedCallback</c> is enqueued. Both reactions
    /// are delivered in that order after the native adoption completes.
    /// </para>
    /// </remarks>
    internal static Node Adopt(Dom.DomRealm realm, Document document, Node node)
    {
        if (Of(realm.Engine) is not { HasDefinitions: true } registry)
        {
            return document.AdoptNode(node);
        }

        var oldDocument = node.OwnerDocument;
        var adopted = document.AdoptNode(node);
        registry.FlushNativeMutations();

        if (oldDocument is not null && !ReferenceEquals(oldDocument, document))
        {
            registry.Adopted(adopted, oldDocument, document);
            registry.Drain();
        }

        return adopted;
    }

    /// <summary>Step 3.2 itself, over the adopted node's subtree in tree order.</summary>
    private void Adopted(Node root, Document oldDocument, Document newDocument)
    {
        Walk(root, element =>
        {
            if (TryGetRecord(element) is { State: CustomElementState.Custom } record)
            {
                EnqueueCallback(element, record, CustomElementReactionKind.Adopted, oldDocument: oldDocument, newDocument: newDocument);
            }
        });
    }

    /// <summary>
    /// https://dom.spec.whatwg.org/#handle-attribute-changes — queues attributeChangedCallback for an observed attribute name.
    /// </summary>
    /// <remarks>
    /// The service reports the element, the local name and the <b>new</b> value; the old one comes from the
    /// record's snapshot, which the upgrade seeded and every call since has kept current. A namespace is
    /// always reported as <see langword="null"/>, because the service does not carry one — see this file's
    /// remarks.
    /// </remarks>
    internal void AttributeChanged(Element element, string name, string? value)
    {
        if (_byName.Count == 0 || TryGetRecord(element) is not { State: CustomElementState.Custom } record)
        {
            return;
        }

        if (record.Definition is not { } definition || !definition.Observes(name))
        {
            return;
        }

        var values = record.Attributes ??= new Dictionary<string, string?>(StringComparer.Ordinal);
        values.TryGetValue(name, out var old);
        values[name] = value;

        EnqueueCallback(element, record, CustomElementReactionKind.AttributeChanged, name, old, value);
        Drain();
    }

    /// <summary>
    /// Upgrades whatever a member just created — a parsed fragment, a clone — then runs the reactions
    /// before that member returns.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The walk is skipped outright when nothing has been defined, which is what keeps <c>innerHTML</c> free
    /// for every page that has no custom elements.
    /// </para>
    /// </remarks>
    internal static void SubtreeCreated(Dom.DomRealm realm, Node? root)
    {
        if (root is null || Of(realm.Engine) is not { HasDefinitions: true } registry)
        {
            return;
        }

        // Translate completed removal/insertion records before queuing upgrades for the
        // new subtree, so old disconnection reactions precede new connection reactions.
        registry.FlushNativeMutations();
        registry.UpgradeSubtree(root);
        registry.Drain();
    }

    /// <summary>
    /// https://dom.spec.whatwg.org/#concept-node-clone: a copy is created with <b>node's is value</b>, and
    /// then upgraded the way <see cref="SubtreeCreated"/> upgrades anything else a member just made.
    /// </summary>
    internal static void Cloned(Dom.DomRealm realm, Node source, Node copy)
    {
        if (Of(realm.Engine) is not { } registry)
        {
            return;
        }

        if (registry.HasDefinitions)
        {
            registry.UpgradeSubtree(copy);
            registry.Drain();
        }
    }

}
