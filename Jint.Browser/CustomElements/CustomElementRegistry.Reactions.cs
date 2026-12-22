using Jint.HtmlParser;
using Jint.Browser.Dom;
using Jint.Browser.Runtime;
using Jint.Native;
using Jint.Pooling;
using Jint.Runtime;
using Jint.WebApi.DomException;

namespace Jint.Browser.CustomElements;

/// <summary>
/// The reaction lane: the element queue, the upgrade algorithm and the callback invocations.
/// </summary>
/// <remarks>
/// <para>
/// <b>The queue is HTML's and the drain points are this package's approximation of <c>[CEReactions]</c>.</b>
/// HTML pushes an element queue for every <c>[CEReactions]</c> operation and processes it when that
/// operation returns to script; nothing here can see a generated member return, so the queue is drained at
/// the moment a reaction <i>arrives</i> instead — which, for everything a script does, is inside the DOM
/// call that caused it and therefore before that call returns. Each drain takes the queue the arrivals
/// landed on and leaves a fresh one, so an arrival <i>during</i> a callback is its own queue and runs before
/// that callback returns, which is what the stack buys. What is deliberately not drained on arrival is a
/// reaction that arrived on the parser thread, which waits for the checkpoint.
/// <c>Jint.Browser/AGENTS.md</c> states the approximation and what it costs.
/// </para>
/// <para>
/// The two-level shape — an element queue of elements, each with its own reaction queue — is the
/// specification's rather than a flat list, and the difference is observable: an element that gains a second
/// reaction while its first is running runs both before the next element's, which a flat queue would
/// interleave.
/// </para>
/// </remarks>
internal sealed partial class CustomElementRegistry
{
    private List<Element> _elementQueue = [];
    private ObjectPool<List<Element>>? _elementQueuePool;
    private readonly Action _checkpoint;
    private bool _scheduled;

    /// <summary>The record <paramref name="element"/> already has, or <see langword="null"/>.</summary>
    internal CustomElementRecord? TryGetRecord(Element element)
        => _records.TryGetValue(element, out var record) ? record : null;

    /// <summary>The record <paramref name="element"/> has, created on first use.</summary>
    internal CustomElementRecord RecordFor(Element element)
    {
        var record = _records.GetValue(element, static _ => new CustomElementRecord());
        ObserveAttributes(element, record);
        return record;
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/custom-elements.html#concept-try-upgrade — look up a definition
    /// for <paramref name="element"/> and, if there is one, enqueue an upgrade reaction.
    /// </summary>
    /// <remarks>
    /// The lookup is given the element's <b>node document</b>, which is the standard's own argument, and it
    /// is what the one gate on a document with no browsing context is asked about: an element a parsed
    /// document holds, or one a member just made in a <c>createHTMLDocument</c>, finds no definition however
    /// many the page has defined. See <see cref="Lookup"/>.
    /// </remarks>
    internal void TryUpgrade(Element element)
    {
        if (_byName.Count == 0 || StateOf(element) != CustomElementState.Undefined)
        {
            return;
        }

        if (Lookup(element.OwnerDocument, element.NamespaceUri, element.LocalName, IsValueOf(element)) is { } definition)
        {
            EnqueueUpgrade(element, definition);
        }
    }

    /// <summary>Tries to upgrade every element of <paramref name="root"/>'s subtree, in tree order.</summary>
    internal void UpgradeSubtree(Node root)
    {
        if (_byName.Count == 0)
        {
            return;
        }

        Walk(root, _tryUpgradeVisit);
    }

    /// <summary>
    /// The fallback scan for candidates not reached through native insertion notifications.
    /// </summary>
    /// <remarks>
    /// The native parser yields after potentially custom element insertions so the driver can drain
    /// reactions before processing children. This scan remains at script and parse-end boundaries.
    /// Creation still upgrades an existing element rather than constructing it before attributes are set.
    /// </remarks>
    internal void UpgradeParsedElements()
    {
        if (_byName.Count == 0 || _runtime.Document is not { } document)
        {
            return;
        }

        EnsureWatching(document);
        Walk(document, _tryUpgradeVisit);
        Drain();
    }

    /// <summary>Adds a reaction to <paramref name="element"/>'s queue and puts it on the element queue.</summary>
    private void Enqueue(Element element, CustomElementRecord record, in CustomElementReaction reaction)
    {
        record.Reactions.Enqueue(reaction);

        if (record.Queued)
        {
            return;
        }

        record.Queued = true;
        _elementQueue.Add(element);
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/custom-elements.html#enqueue-a-custom-element-upgrade-reaction.
    /// </summary>
    private void EnqueueUpgrade(Element element, CustomElementDefinition definition)
        => Enqueue(element, RecordFor(element), new CustomElementReaction(CustomElementReactionKind.Upgrade, definition, null, null, null));

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/custom-elements.html#enqueue-a-custom-element-callback-reaction,
    /// which is a no-op unless the element is custom and the definition has the callback.
    /// </summary>
    private void EnqueueCallback(
        Element element,
        CustomElementRecord record,
        CustomElementReactionKind kind,
        string? name = null,
        string? oldValue = null,
        string? newValue = null,
        Document? oldDocument = null,
        Document? newDocument = null)
    {
        if (record.State != CustomElementState.Custom || record.Definition is not { } definition)
        {
            return;
        }

        var callback = kind switch
        {
            CustomElementReactionKind.Connected => definition.ConnectedCallback,
            CustomElementReactionKind.Disconnected => definition.DisconnectedCallback,
            CustomElementReactionKind.Adopted => definition.AdoptedCallback,
            _ => definition.AttributeChangedCallback,
        };

        if (callback is null)
        {
            return;
        }

        if (kind == CustomElementReactionKind.AttributeChanged && !definition.Observes(name!))
        {
            return;
        }

        Enqueue(element, record, new CustomElementReaction(kind, definition, name, oldValue, newValue, oldDocument, newDocument));
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/custom-elements.html#invoke-custom-element-reactions, for the
    /// whole element queue.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Each drain takes the queue the arrivals landed on and leaves a fresh one behind</b>, which is this
    /// package's reading of HTML's custom element reactions <i>stack</i>: every <c>[CEReactions]</c>
    /// operation pushes an element queue and invokes it when that operation returns, so a reaction caused
    /// from inside a callback belongs to a queue of its own and runs <i>before</i> that callback returns.
    /// Draining one flat queue instead made a nested reaction wait for the enclosing one, and
    /// <c>reaction-timing.html</c> is three tests about exactly that difference: a callback that writes an
    /// attribute on a second element sees that element's callback run inside its own, not after it.
    /// </para>
    /// <para>
    /// An element already on a queue is not added to another — <see cref="CustomElementRecord.Queued"/> is
    /// what says so — so a reaction that arrives for it while it waits joins its own reaction queue and runs
    /// when the queue holding it reaches it. That is also what makes a reaction added for the element
    /// <i>being invoked</i> run before the next element's, which is the specification's own note.
    /// </para>
    /// <para>
    /// A reaction that arrives from another thread — the parser's — is still left on the queue for the
    /// checkpoint job, because nothing may run script there. The queue itself needs no lock for that: the
    /// parser baton parks one holder while the other works, so the parser thread and the loop are never both
    /// inside this class, which is the same property <c>Observers/MutationObserverLane</c> rests on.
    /// </para>
    /// </remarks>
    internal void Drain()
    {
        if (Environment.CurrentManagedThreadId != _runtime.LoopThreadId)
        {
            Schedule();
            return;
        }
        FlushNativeMutations();
        if (_elementQueue.Count == 0)
        {
            return;
        }

        if (Environment.CurrentManagedThreadId != _runtime.LoopThreadId)
        {
            Schedule();
            return;
        }

        var queue = _elementQueue;
        var pool = _elementQueuePool ??= new ObjectPool<List<Element>>(static () => [], size: 4);
        _elementQueue = pool.Allocate();

        try
        {
            for (var i = 0; i < queue.Count; i++)
            {
                var element = queue[i];

                if (!_records.TryGetValue(element, out var record))
                {
                    continue;
                }

                // Queued stays set for the whole of this element's own queue, so a reaction the callbacks add
                // for the same element joins the loop below rather than putting it on a queue a second time.
                while (record.Reactions.Count > 0)
                {
                    Invoke(element, record.Reactions.Dequeue());
                }

                record.Queued = false;
            }
        }
        finally
        {
            // Active drains own distinct queues, including through nested callbacks. Recycle only
            // after unwinding, and release every element even when a fatal exception escapes Invoke.
            queue.Clear();
            // Bound retained backing storage as well as the number of spare queues. Large parser
            // batches are one-off work; their arrays should not live for the registry's lifetime.
            if (queue.Capacity <= 128) pool.Free(queue);
        }
    }

    /// <summary>Puts one drain on the engine's job queue, at most one at a time.</summary>
    private void Schedule()
    {
        if (_scheduled)
        {
            return;
        }

        _scheduled = true;
        _runtime.Engine.AddToEventLoop(_checkpoint, EventLoopJobKind.Microtask);
    }

    private void RunCheckpoint()
    {
        _scheduled = false;
        Drain();
    }

    private void Invoke(Element element, in CustomElementReaction reaction)
    {
        if (reaction.Kind == CustomElementReactionKind.Upgrade)
        {
            Upgrade(element, reaction.Definition);
            return;
        }

        var callback = reaction.Kind switch
        {
            CustomElementReactionKind.Connected => reaction.Definition.ConnectedCallback,
            CustomElementReactionKind.Disconnected => reaction.Definition.DisconnectedCallback,
            CustomElementReactionKind.Adopted => reaction.Definition.AdoptedCallback,
            _ => reaction.Definition.AttributeChangedCallback,
        };

        if (callback is null)
        {
            return;
        }

        var wrapper = _runtime.Dom.WrapNode(element);
        var arguments = ArgumentsFor(reaction);

        try
        {
            callback.Call(wrapper, arguments);
        }
        catch (JavaScriptException exception)
        {
            Report(exception, reaction.Definition.Name);
        }
    }

    /// <summary>
    /// The arguments HTML gives each callback: none for <c>connectedCallback</c> and
    /// <c>disconnectedCallback</c>, the four of
    /// <a href="https://html.spec.whatwg.org/multipage/custom-elements.html#concept-element-attributes-change-ext">an
    /// attribute change</a>, and — the arm that had none until now —
    /// <a href="https://dom.spec.whatwg.org/#concept-node-adopt">adopt</a>'s
    /// <c>« oldDocument, newDocument »</c>.
    /// </summary>
    /// <remarks>
    /// The two documents are wrapped here rather than when the reaction was enqueued, because a wrapper is
    /// an object in the engine's realm and the enqueue may have happened on the parser's thread.
    /// </remarks>
    private JsValue[] ArgumentsFor(in CustomElementReaction reaction)
    {
        if (reaction.Kind == CustomElementReactionKind.AttributeChanged)
        {
            return
            [
                JsString.Create(reaction.Name!),
                reaction.OldValue is null ? JsValue.Null : JsString.Create(reaction.OldValue),
                reaction.NewValue is null ? JsValue.Null : JsString.Create(reaction.NewValue),
                JsValue.Null,
            ];
        }

        if (reaction.Kind == CustomElementReactionKind.Adopted)
        {
            return
            [
                _runtime.Dom.WrapNodeValue(reaction.OldDocument),
                _runtime.Dom.WrapNodeValue(reaction.NewDocument),
            ];
        }

        return [];
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/custom-elements.html#concept-upgrade-an-element.
    /// </summary>
    /// <remarks>
    /// The two enqueues before the construction are the specification's order and they are observable: the
    /// constructor runs first, then one <c>attributeChangedCallback</c> per observed attribute already on the
    /// element, then <c>connectedCallback</c> — because those reactions go on the element's own queue, which
    /// the drain that is running this upgrade continues into.
    /// </remarks>
    internal void Upgrade(Element element, CustomElementDefinition definition)
    {
        var record = RecordFor(element);

        if (record.State is not (CustomElementState.Undefined or CustomElementState.Uncustomized))
        {
            return;
        }

        record.Definition = definition;
        record.State = CustomElementState.Failed;
        record.FormAssociated = definition.IsAutonomous && definition.FormAssociated;
        var succeeded = false;
        var stackPushed = false;
        try
        {
            if (record.FormAssociated) HtmlFormState.SetFormAssociatedCustomElement(element, true);
            Snapshot(element, record, definition);

            if (definition.AttributeChangedCallback is not null)
            {
                foreach (var attribute in element.Attributes)
                {
                    if (definition.Observes(attribute.LocalName))
                    {
                        Enqueue(element, record, new CustomElementReaction(
                            CustomElementReactionKind.AttributeChanged,
                            definition,
                            attribute.LocalName,
                            null,
                            attribute.Value));
                    }
                }
            }

            if (definition.ConnectedCallback is not null && IsConnected(element))
            {
                Enqueue(element, record, new CustomElementReaction(CustomElementReactionKind.Connected, definition, null, null, null));
            }

            // The wrapper is built now rather than by the constructor, because it is what `super()` hands back:
            // the construction stack holds the element being upgraded, and the base constructor returns it.
            var wrapper = _runtime.Dom.WrapNode(element);
            definition.ConstructionStack.Add(wrapper);
            stackPushed = true;

            try
            {
                if (definition.DisableShadow && element.AttachedShadowRoot is not null)
                {
                    var engine = _runtime.Engine;
                    var error = engine._mainRealm.Intrinsics.DomException.CreateException(
                        DomExceptionNames.NotSupported,
                        "The custom element '" + definition.Name + "' disabled shadow, so an element that already has a shadow root cannot be upgraded.");
                    var location = engine._lastSyntaxElement?.Location ?? default;
                    Throw.JavaScriptException(engine, error, in location);
                }

                record.State = CustomElementState.Precustomized;

                var constructed = _runtime.Engine.Construct(definition.Constructor, [], definition.Constructor, null);

                if (!ReferenceEquals(constructed, wrapper))
                {
                    Throw.TypeError(
                        _runtime.Engine._mainRealm,
                        "The custom element constructor for '" + definition.Name + "' did not produce the element being upgraded.");
                }
            }
            catch (JavaScriptException exception)
            {
                // "If any of these steps threw exception: set element's custom element definition to null, empty
                // element's custom element reaction queue, and report the exception." The element stays failed,
                // which is what stops a second attempt from running the constructor again.
                FailUpgrade(element, record);
                Report(exception, definition.Name);
                return;
            }

            // HTML upgrade steps 11 and 12: association is reset after construction,
            // before the element enters the custom state.
            if (record.FormAssociated) HtmlFormState.ResetOwner(element);
            record.State = CustomElementState.Custom;
            succeeded = true;
        }
        finally
        {
            if (stackPushed) definition.ConstructionStack.RemoveAt(definition.ConstructionStack.Count - 1);
            if (!succeeded) FailUpgrade(element, record);
        }
    }

    private static void FailUpgrade(Element element, CustomElementRecord record)
    {
        record.Definition = null;
        record.Reactions.Clear();
        record.State = CustomElementState.Failed;
        if (record.FormAssociated) HtmlFormState.SetFormAssociatedCustomElement(element, false);
        record.FormAssociated = false;
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/webappapis.html#report-the-exception — the <c>error</c> event
    /// at the global scope first, then the page's own recorder, which is the order the parser driver uses for
    /// a script that threw.
    /// </summary>
    private void Report(JavaScriptException exception, string name)
    {
        try
        {
            _runtime.Engine._webApi?.FireGlobalErrorEvent(exception);
        }
        catch (JavaScriptException)
        {
            // A page whose own error handler throws is not a reason to lose the original report.
        }

        _runtime.Recorder.Add(
            PageErrorKind.UncaughtCallbackError,
            PageRecorder.Diagnostics.Describe(exception.Error, exception),
            "custom element '" + name + "'");
    }

    /// <summary>Remembers the current value of every observed attribute, so the next change has an old one.</summary>
    private static void Snapshot(Element element, CustomElementRecord record, CustomElementDefinition definition)
    {
        if (definition.ObservedAttributes.Length == 0)
        {
            return;
        }

        var values = record.Attributes ??= new Dictionary<string, string?>(StringComparer.Ordinal);

        foreach (var observed in definition.ObservedAttributes)
        {
            values[observed] = element.GetAttribute(observed);
        }
    }

    /// <summary>DOM's custom element state for an element that has no record of its own yet.</summary>
    internal CustomElementState StateOf(Element element)
    {
        if (_records.TryGetValue(element, out var record))
        {
            return record.State;
        }

        return IsPotentiallyCustom(element) ? CustomElementState.Undefined : CustomElementState.Uncustomized;
    }

    /// <summary>
    /// Whether an element could ever become custom: an HTML element whose local name is a valid custom
    /// element name, or one carrying an <c>is</c>.
    /// </summary>
    private static bool IsPotentiallyCustom(Element element)
        => string.Equals(element.NamespaceUri, HtmlNamespace, StringComparison.Ordinal)
        && (CustomElementNames.IsValid(element.LocalName) || element.IsValue is not null);

    /// <summary>
    /// The element's <c>is</c> value: the one creation recorded, and otherwise the content attribute — which
    /// is what a parser-created element has, there being no hook on the parser's element creation.
    /// </summary>
    private string? IsValueOf(Element element)
    {
        if (_records.TryGetValue(element, out var record) && record.IsValue is { } recorded)
        {
            return recorded;
        }

        return element.IsValue;
    }

    /// <summary>Whether <paramref name="element"/> would be one of <paramref name="definition"/>'s candidates.</summary>
    private bool Matches(Element element, CustomElementDefinition definition)
        => string.Equals(element.NamespaceUri, HtmlNamespace, StringComparison.Ordinal)
        && string.Equals(element.LocalName, definition.LocalName, StringComparison.Ordinal)
        && StateOf(element) == CustomElementState.Undefined
        && (definition.IsAutonomous || string.Equals(IsValueOf(element), definition.Name, StringComparison.Ordinal));

    /// <summary>https://dom.spec.whatwg.org/#connected, shadow-including.</summary>
    private static bool IsConnected(Node node)
    {
        for (Node? current = node; current is not null;)
        {
            if (current is Document)
            {
                return true;
            }

            current = current is ShadowRoot shadow ? shadow.Host : current.ParentNode;
        }

        return false;
    }

    /// <summary>Every element of <paramref name="root"/>'s inclusive subtree, in tree order.</summary>
    /// <remarks>
    /// An explicit stack rather than recursion, because the depth is a stranger's document's; the children are
    /// pushed in reverse so that popping gives tree order. Nothing it calls runs script — a walk only ever
    /// enqueues — so the tree cannot change under it.
    /// </remarks>
    private void Walk(Node root, Action<Element> visit)
    {
        var pending = new Stack<Node>();
        pending.Push(root);
        while (pending.TryPop(out var node))
        {
            _runtime.Engine.Constraints.Check();
            if (node is Element element)
            {
                visit(element);

            }
            for (var child = node.LastChild; child is not null; child = child.PreviousSibling)
            {
                _runtime.Engine.Constraints.Check();
                pending.Push(child);
            }
            // Shadow-including tree order visits the shadow tree before the host's light children.
            if (node is Element { AttachedShadowRoot: { } shadow }) pending.Push(shadow);
        }
    }
}
