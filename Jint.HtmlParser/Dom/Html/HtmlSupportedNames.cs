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
/// join in three ways, and <see cref="HtmlFormAssociation"/> reports each to <see cref="Include"/>: an element enters a tree, which for a form is also a control that the parser placed outside a
/// misnested form; an element gets another <c>id</c> or <c>name</c>; and an element gets the form as its owner, which
/// also covers a custom element that becomes a control without any write to the tree. No other mutation matters, so the
/// values survive a page that adds its elements one by one.
/// <para>
/// Each value that joins those of a document raises <see cref="Document.NameSignal"/>, also one that was there before,
/// because its element can have been away. So does letting go of the values. A host that has asked for a name and found no
/// element can therefore keep that answer until the signal.
/// </para>
/// </remarks>
internal sealed class HtmlSupportedNames
{
    private readonly HashSet<string> _values = new(StringComparer.Ordinal);
    // Weak, so that a form taken out of a document does not keep the document alive. Null for a document, which never
    // gets into another tree.
    private readonly WeakReference<Node>? _root;
    private bool _complete;
    // Zero until the walk that builds the values has ended.
    private int _limit;

    private HtmlSupportedNames(WeakReference<Node>? root) => _root = root;

    internal bool MayContain(string value) => _values.Contains(value);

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
            if (root is Element rootElement) names.AddCounted(rootElement, owner, ref work);
            foreach (var element in NodeTraversal.DescendantElements(root, poll, cancellationToken))
            {
                names.AddCounted(element, owner, ref work);
            }
            work.Finish();
            names._limit = names._values.Count * 2 + 64;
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
        if (id is not null) _values.Add(id);
        if (name is not null) _values.Add(name);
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
        if (id is not null) _values.Add(id);
        if (name is not null) _values.Add(name);
    }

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

    internal static string? NonEmpty(Element element, string attribute)
        => element.GetAttributeNodeNS(null, attribute)?.Value is { Length: > 0 } value ? value : null;
}
