namespace Jint.HtmlParser;

/// <summary>
/// The names that elements give a form or a document. A value that is absent proves that no element gives it. A value
/// that is present proves nothing: it stays when its element leaves or is renamed.
/// </summary>
/// <remarks>
/// A host asks this before it walks the tree for the named getter of a form
/// (https://html.spec.whatwg.org/multipage/forms.html#dom-form-nameditem) or of a document
/// (https://html.spec.whatwg.org/multipage/dom.html#dom-document-nameditem). Those of a document serve its window too, so
/// the <c>name</c> of a <c>frame</c> is among them. It is built on demand by one walk of the tree. After that a value can
/// join in three ways, and <see cref="HtmlFormAssociation"/> reports each to <see cref="Include"/>: an element enters a
/// tree, which for a form is also a control that the parser placed outside a misnested form; an element gets another
/// <c>id</c> or <c>name</c>; and an element gets the form as its owner, which also covers a custom element that becomes a
/// control without any write to the tree. No other mutation matters, so the values survive a page that adds its elements
/// one by one.
/// <para>
/// Each value that joins those of a document raises <see cref="Document.NameSignal"/>, also one that was there before,
/// because its element can have been away. So does letting go of the values. A host that has asked for a name and found no
/// element can therefore keep that answer until the signal.
/// </para>
/// <para>
/// A document also knows the one element that gives a value, as long as no second one was in it with the same value. Every
/// element that starts to give one is reported, so the last one reported is the only one that can, unless the one before it
/// still did.
/// </para>
/// </remarks>
internal sealed class HtmlSupportedNames
{
    // With the element that gives the value to a document, or null when several can. Null for a form, where nobody asks.
    // Weak, so that an element that left can be collected.
    private readonly Dictionary<string, WeakReference<Element>?> _values = new(StringComparer.Ordinal);
    // Weak, so that a form taken out of a document does not keep the document alive. Null for a document, which never
    // gets into another tree.
    private readonly WeakReference<Node>? _root;
    private bool _complete;
    // Zero until the walk that builds the values has ended.
    private int _limit;

    private HtmlSupportedNames(WeakReference<Node>? root) => _root = root;

    internal bool MayContain(string value) => _values.ContainsKey(value);

    /// <summary>
    /// Whether at most one element gives <paramref name="document"/> or its window the name <paramref name="value"/>: that
    /// one, or null. Where several can, only a walk tells.
    /// </summary>
    internal bool TryFindOnly(Document document, string value, out Element? element)
    {
        element = null;
        if (!_values.TryGetValue(value, out var only)) return true;
        if (only is null) return false;
        element = Giver(only, value, document);
        return true;
    }

    /// <summary>The names of <paramref name="document"/>, or null when they were not built.</summary>
    internal static HtmlSupportedNames? For(Document document)
        => document.SupportedNames is { _complete: true } names ? names : null;

    /// <summary>The names of <paramref name="form"/>, or null when they were not built for the tree it is in now.</summary>
    internal static HtmlSupportedNames? For(Element form, Node root)
        => form.SupportedNames is { _complete: true, _root: { } weak } names && weak.TryGetTarget(out var built) && ReferenceEquals(built, root)
            ? names : null;

    internal static void Build(Document document, Action<int>? checkpoint, CancellationToken cancellationToken)
        => Build(document, document, document, new HtmlSupportedNames(null), checkpoint, cancellationToken);

    internal static void Build(Element form, Node root, Action<int>? checkpoint, CancellationToken cancellationToken)
        => Build(form, root, form.OwnerDocument!, new HtmlSupportedNames(new WeakReference<Node>(root)), checkpoint, cancellationToken);

    private static void Build(Node owner, Node root, Document document, HtmlSupportedNames names,
        Action<int>? checkpoint, CancellationToken cancellationToken)
    {
        var stamp = document.MutationStamp;
        // Attached before the walk: an owner that a checkpoint changes moves no stamp and still reaches Include.
        owner.SupportedNames = names;
        try
        {
            var work = new HtmlCheckedWork(null, checkpoint, cancellationToken);
            Action? poll = checkpoint is null ? null : () => checkpoint(0);
            var elements = 0;
            if (root is Element rootElement) names.AddCounted(rootElement, owner, ref work);
            foreach (var element in NodeTraversal.DescendantElements(root, poll, cancellationToken))
            {
                elements++;
                names.AddCounted(element, owner, ref work);
            }
            work.Finish();
            // The next walk visits the whole tree again, so in a large one more names have to join before it: each pays for at
            // most eight elements.
            names._limit = names._values.Count * 2 + 64 + elements / 8;
            names._complete = stamp != ulong.MaxValue && document.MutationStamp == stamp
                && ReferenceEquals(owner as Document ?? owner.OwnerDocument, document);
        }
        finally
        {
            // Values that a change disturbed answer nothing, but they stay attached: the signal comes from Include.
            if (names._limit == 0) Drop(owner);
        }
    }

    /// <summary>Adds the names of an element to those of its form owner and of its document, when these have any.</summary>
    internal static void Include(Element element)
    {
        if (element.FormAssociationState?.Owner is { SupportedNames: { } ofForm } form) ofForm.Add(element, form);
        if (element.OwnerDocument is { SupportedNames: { } ofDocument } document) ofDocument.Add(element, document);
    }

    private void Add(Element element, Node owner)
    {
        GetNames(element, owner, out var id, out var name);
        if (id is null && name is null) return;
        Add(id, element, owner);
        Add(name, element, owner);
        // Values of elements that left are never taken out, so the next miss starts again from the tree.
        if (_limit != 0 && _values.Count > _limit) Drop(owner);
        else Signal(owner);
    }

    private static void Drop(Node owner)
    {
        owner.SupportedNames = null;
        Signal(owner);
    }

    private static void Signal(Node owner) => (owner as Document)?.NameSignal?.Invoke();

    private void AddCounted(Element element, Node owner, ref HtmlCheckedWork work)
    {
        work.Step();
        if (owner is not Document && !ReferenceEquals(HtmlFormState.GetOwner(element), owner)) return;
        GetNames(element, owner, out var id, out var name);
        var units = element.AttributeCount + (id?.Length ?? 0) + (name?.Length ?? 0);
        for (var i = 0; i < units; i++) work.Step();
        Add(id, element, owner);
        Add(name, element, owner);
    }

    private void Add(string? value, Element element, Node owner)
    {
        if (value is null) return;
        if (!_values.TryGetValue(value, out var only))
        {
            _values.Add(value, owner is Document ? new WeakReference<Element>(element) : null);
            return;
        }

        // Most reports are of the element that is known already: it has moved, or its value was written again.
        if (only is null || only.TryGetTarget(out var known) && ReferenceEquals(known, element)) return;
        var document = (Document) owner;
        if (Giver(only, value, document) is null) only.SetTarget(element);
        // An element outside the document gives nothing yet. It is reported again when it enters.
        else if (IsIn(element, document)) _values[value] = null;
    }

    // The element, when it is still in the document and has the value.
    private static Element? Giver(WeakReference<Element> only, string value, Document document)
    {
        if (!only.TryGetTarget(out var element)) return null;
        GetNames(element, document, out var id, out var name);
        return (id == value || name == value) && IsIn(element, document) ? element : null;
    }

    private static bool IsIn(Element element, Document document)
        => ReferenceEquals(HtmlFormAssociation.OrdinaryRoot(element), document);

    private static void GetNames(Element element, Node owner, out string? id, out string? name)
    {
        if (owner is Document)
        {
            GetDocumentNames(element, out id, out name);
            // Only a window takes this one.
            if (IsFrame(element)) name = NonEmpty(element, "name");
            return;
        }

        id = element.GetAttributeNodeNS(null, "id")?.Value;
        name = element.GetAttributeNodeNS(null, "name")?.Value;
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/dom.html#dom-document-nameditem-filter: the names that an element gives its
    /// document, each null when it gives none. The <c>id</c> of an <c>object</c> counts, that of an <c>img</c> only beside
    /// a <c>name</c>, and that of the other three never.
    /// </summary>
    internal static void GetDocumentNames(Element element, out string? id, out string? name)
    {
        id = null;
        name = null;
        if (!CanNameDocument(element)) return;
        name = NonEmpty(element, "name");
        if (element.LocalName == "object" || element.LocalName == "img" && name is not null) id = NonEmpty(element, "id");
    }

    internal static bool CanNameDocument(Element element)
        => element.NamespaceUri == Namespaces.Html && element.LocalName is "embed" or "form" or "iframe" or "img" or "object";

    /// <summary>Whether an element can add to the names of a document that has them.</summary>
    internal static bool CanGiveDocument(Element element) => CanNameDocument(element) || IsFrame(element);

    private static bool IsFrame(Element element) => element.LocalName == "frame" && element.NamespaceUri == Namespaces.Html;

    private static string? NonEmpty(Element element, string attribute)
        => element.GetAttributeNodeNS(null, attribute)?.Value is { Length: > 0 } value ? value : null;
}
