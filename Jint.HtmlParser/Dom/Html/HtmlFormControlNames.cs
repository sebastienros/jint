namespace Jint.HtmlParser;

/// <summary>
/// The <c>id</c> and <c>name</c> values of the elements that a form owns. A value that is absent proves that no such
/// element has it. A value that is present proves nothing: it stays when its element leaves or is renamed.
/// </summary>
/// <remarks>
/// A host asks this before it walks the tree for the form's named getter
/// (https://html.spec.whatwg.org/multipage/forms.html#dom-form-nameditem). It is built on demand by one walk of the
/// form's tree. After that a value can join in three ways, and <see cref="HtmlFormAssociation"/> reports each to
/// <see cref="Include"/>: an element gets the form as its owner, which also covers a custom element that becomes a
/// control without any write to the tree; an owned element gets another <c>id</c> or <c>name</c>; and an element that
/// the form owns already enters the tree, as a control that the parser placed outside a misnested form can. No other
/// mutation matters, so the values survive a page that adds its controls one by one.
/// </remarks>
internal sealed class HtmlFormControlNames
{
    private readonly HashSet<string> _values = new(StringComparer.Ordinal);
    // Weak, so that a form taken out of a document does not keep the document alive.
    private readonly WeakReference<Node> _root;
    private bool _complete;
    private int _limit;

    private HtmlFormControlNames(Node root) => _root = new WeakReference<Node>(root);

    internal bool MayContain(string value) => _values.Contains(value);

    /// <summary>The values of <paramref name="form"/>, or null when they were not built for the tree it is in now.</summary>
    internal static HtmlFormControlNames? For(Element form, Node root)
        => form.FormControlNames is { _complete: true } names && names._root.TryGetTarget(out var built) && ReferenceEquals(built, root)
            ? names : null;

    internal static void Build(Element form, Node root, Action<int>? checkpoint, CancellationToken cancellationToken)
    {
        var document = form.OwnerDocument!;
        var stamp = document.MutationStamp;
        var names = new HtmlFormControlNames(root);
        // Attached before the walk: an owner that a checkpoint changes moves no stamp and still reaches Include.
        form.FormControlNames = names;
        try
        {
            var work = new HtmlCheckedWork(null, checkpoint, cancellationToken);
            Action? poll = checkpoint is null ? null : () => checkpoint(0);
            if (root is Element rootElement) names.AddOwned(rootElement, form, ref work);
            foreach (var element in NodeTraversal.DescendantElements(root, poll, cancellationToken))
            {
                names.AddOwned(element, form, ref work);
            }
            work.Finish();
            names._limit = names._values.Count * 2 + 64;
            names._complete = stamp != ulong.MaxValue && document.MutationStamp == stamp && ReferenceEquals(form.OwnerDocument, document);
        }
        finally
        {
            if (!names._complete) form.FormControlNames = null;
        }
    }

    /// <summary>Adds the values of an element to those of the form that owns it, when that form has any.</summary>
    internal static void Include(Element element)
    {
        if (element.FormAssociationState?.Owner is not { FormControlNames: { } names } form) return;
        foreach (var attribute in element.AttributeSpan)
        {
            if (IsName(attribute)) names._values.Add(attribute.Value);
        }
        // Values of elements that left are never taken out, so the next miss starts again from the tree.
        if (names._complete && names._values.Count > names._limit) form.FormControlNames = null;
    }

    private void AddOwned(Element element, Element form, ref HtmlCheckedWork work)
    {
        work.Step();
        if (!ReferenceEquals(HtmlFormState.GetOwner(element), form)) return;
        foreach (var attribute in element.AttributeSpan)
        {
            work.Step();
            if (!IsName(attribute)) continue;
            var value = attribute.Value;
            for (var i = 0; i < value.Length; i++) work.Step();
            _values.Add(value);
        }
    }

    private static bool IsName(Attr attribute) => attribute.NamespaceUri is null && attribute.LocalName is ("id" or "name");
}
