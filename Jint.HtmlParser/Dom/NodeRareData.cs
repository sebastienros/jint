namespace Jint.HtmlParser;

// State that only forms, slots, shadow trees, live ranges, iterators, mutation observers and
// a host's per-node views give a node. Parsed documents rarely need any of it, so it lives in
// one lazily allocated object instead of widening every node.
internal class NodeRareData
{
    internal NativeIdIndex? IdIndex;
    internal HtmlFormIndex? FormIndex;
    internal HtmlRadioGroupIndex? RadioIndex;
    internal HtmlFormWorkProbe? FormWorkProbe;
    internal Element? StoredAssignedSlot;
    internal WeakReference<Element>? ManualSlot;
    internal ShadowRoot? TreeShadowRoot;
    internal EndpointBucket? RangeEndpoints;
    internal List<WeakReference<DomNodeIterator>>? RootIterators;
    internal int IteratorRootSweepCursor;
    internal List<NodeMutationRegistration>? MutationRegistrations;

    // The live child-list cursor of a node a host asked for childNodes of (ChildNodeCursor).
    internal ChildNodeCursor? ChildCursor;

    // An opaque, engine-free object the host hangs its per-node views on (Browser's childNodes, children,
    // attributes and classList). Native code never reads it; it exists so those views live and die with
    // the node instead of in a ConditionalWeakTable entry, which costs two GC dependent handles per node.
    internal object? BrowserViews;
}

internal sealed class ElementRareData : NodeRareData
{
    internal object? AttributeStructureIdentity;
    internal HtmlFormAssociationState? FormAssociationState;
    internal HtmlFormControlNames? FormControlNames;
    internal SlotElementState? SlotState;
    internal HtmlTemplatePatchState? TemplatePatchState;
    internal HtmlOptionCore? OptionCore;
    internal HtmlSelectCore? SelectCore;
    internal ShadowRoot? AttachedShadowRoot;
    internal CustomElementRegistryIdentity? CustomElementRegistry;
    internal HtmlElementState? HtmlState;
    internal string? IsValue;
    internal DocumentFragment? TemplateContent;
}
