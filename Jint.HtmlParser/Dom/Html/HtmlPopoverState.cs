namespace Jint.HtmlParser;

/// <summary>
/// The states of the <c>popover</c> attribute, an enumerated attribute whose missing value default is No Popover,
/// whose invalid value default is Manual and whose empty value default is Auto.
/// </summary>
/// <remarks>https://html.spec.whatwg.org/multipage/popover.html#attr-popover</remarks>
internal enum HtmlPopoverType : byte
{
    None,
    Auto,
    Manual,
    Hint,
}

/// <summary>An HTML element's <i>opened in popover mode</i>: <c>"auto"</c>, <c>"hint"</c>, or null.</summary>
/// <remarks>https://html.spec.whatwg.org/multipage/popover.html#opened-in-popover-mode</remarks>
internal enum HtmlPopoverMode : byte
{
    None,
    Auto,
    Hint,
}

/// <summary>
/// HTML §6.12's native half: the <c>popover</c> attribute's state, every HTML element's popover visibility state
/// and opened mode, and each document's top layer of showing popovers in the order they were shown.
/// </summary>
/// <remarks>
/// <para>
/// <b>The state is native because selectors read it.</b> <c>:popover-open</c> is a native selector, and a
/// stylesheet query must answer it the way a DOM query does, so the visibility state lives beside the other
/// intrinsic HTML state an element carries, in <see cref="HtmlElementState"/>, and costs a closed element nothing.
/// The algorithms that change it — showing, hiding, the auto stack, light dismiss, the events and focus — are
/// the host's; they call <see cref="MarkShowing"/> and <see cref="MarkHidden"/> at the step that sets the state.
/// </para>
/// <para>
/// <b>The removing steps are native too</b>, because they run inside a tree mutation and run no script: HTML hides
/// a removed showing popover "given removedNode, false, false, false, and null" — no focus, no events, no
/// exceptions — and that hide takes the auto popovers stacked above it with it. Every removal pays one field read
/// for it (<see cref="Document.PopoverTopLayer"/>), and only a document with a showing popover pays more.
/// </para>
/// <para>
/// <b>The top layer holds popovers only.</b> There are no modal dialogs and no fullscreen elements in this model,
/// so the document's top layer is exactly its showing popovers, and the showing auto popover list is the ones in
/// it opened in the auto mode, in order.
/// </para>
/// </remarks>
internal static class HtmlPopoverState
{
    /// <summary>The state an attribute value is in.</summary>
    internal static HtmlPopoverType Parse(string? value)
    {
        if (value is null) return HtmlPopoverType.None;
        if (value.Length == 0 || IsKeyword(value, "auto")) return HtmlPopoverType.Auto;
        if (IsKeyword(value, "hint")) return HtmlPopoverType.Hint;
        return HtmlPopoverType.Manual;
    }

    /// <summary>The state of <paramref name="element"/>'s <c>popover</c> attribute; an element outside HTML has none.</summary>
    internal static HtmlPopoverType TypeOf(Element element)
        => element.NamespaceUri == Namespaces.Html ? Parse(element.GetAttributeNS(null, "popover")) : HtmlPopoverType.None;

    /// <summary>Whether <paramref name="element"/>'s popover visibility state is showing; one field read, no allocation.</summary>
    internal static bool IsShowing(Element element) => element.ExistingHtmlState?.PopoverShowing == true;

    /// <summary><paramref name="element"/>'s opened in popover mode.</summary>
    internal static HtmlPopoverMode OpenedMode(Element element) => element.ExistingHtmlState?.PopoverOpenedMode ?? HtmlPopoverMode.None;

    /// <summary>
    /// A revision of <paramref name="document"/>'s popover visibility states: every show and hide, the removing steps'
    /// included, advances it, so a host that retained styles or boxes matched against <c>:popover-open</c> can tell
    /// they are stale. Saturation is permanent.
    /// </summary>
    internal static ulong Revision(Document document) => document.PopoverRevision;

    /// <summary>Whether <paramref name="document"/> has a showing popover at all.</summary>
    internal static bool AnyShowing(Document document) => document.PopoverTopLayer is { Count: > 0 };

    /// <summary><paramref name="document"/>'s top layer, bottom first: a snapshot, for a caller that may hide as it walks.</summary>
    internal static Element[] TopLayer(Document document) => document.PopoverTopLayer?.ToArray() ?? [];

    /// <summary>
    /// <paramref name="document"/>'s top layer read in place, bottom first, for a caller that only looks: no copy, and
    /// invalid the moment anything shows or hides a popover.
    /// </summary>
    internal static IReadOnlyList<Element> TopLayerView(Document document)
        => (IReadOnlyList<Element>?) document.PopoverTopLayer ?? Array.Empty<Element>();

    /// <summary>
    /// <a href="https://html.spec.whatwg.org/multipage/popover.html#showing-auto-popover-list">The showing auto popover
    /// list</a>: the top layer's showing popovers opened in the auto mode, bottom first. A snapshot, because the
    /// algorithms that walk it hide as they go.
    /// </summary>
    internal static List<Element> ShowingAutoList(Document document)
    {
        var list = new List<Element>();
        if (document.PopoverTopLayer is not { } layer) return list;
        foreach (var element in layer)
        {
            if (OpenedMode(element) == HtmlPopoverMode.Auto && IsShowing(element)) list.Add(element);
        }

        return list;
    }

    /// <summary>
    /// <a href="https://html.spec.whatwg.org/multipage/popover.html#topmost-auto-popover">The topmost auto or hint
    /// popover</a>: the last of the showing auto popover list, or <see langword="null"/>.
    /// </summary>
    internal static Element? TopmostAuto(Document document)
    {
        if (document.PopoverTopLayer is not { } layer) return null;
        for (var i = layer.Count - 1; i >= 0; i--)
        {
            var element = layer[i];
            if (OpenedMode(element) == HtmlPopoverMode.Auto && IsShowing(element)) return element;
        }

        return null;
    }

    /// <summary>
    /// The show popover steps that add <paramref name="element"/> to its node document's top layer, set its opened
    /// in popover mode and set its popover visibility state to showing.
    /// </summary>
    internal static void MarkShowing(Element element, HtmlPopoverMode mode)
    {
        var state = element.GetHtmlState() ?? throw new ArgumentException("Only an HTML element can be a popover.", nameof(element));
        var document = element.OwnerDocument ?? throw new ArgumentException("A popover needs a node document.", nameof(element));
        var layer = document.PopoverTopLayer ??= [];
        layer.Remove(element);
        layer.Add(element);
        state.PopoverOpenedMode = mode;
        state.PopoverShowing = true;
        Advance(document);
    }

    /// <summary>
    /// The hide popover steps that remove <paramref name="element"/> from the top layer, set its opened in popover mode
    /// to null and its popover visibility state to hidden.
    /// </summary>
    internal static void MarkHidden(Element element)
    {
        if (element.ExistingHtmlState is not { } state) return;
        state.PopoverShowing = false;
        state.PopoverOpenedMode = HtmlPopoverMode.None;
        if (element.OwnerDocument is { } document)
        {
            document.PopoverTopLayer?.Remove(element);
            Advance(document);
        }
    }

    private static void Advance(Document document)
    {
        if (document.PopoverRevision != ulong.MaxValue) document.PopoverRevision++;
    }

    /// <summary>
    /// <a href="https://html.spec.whatwg.org/multipage/infrastructure.html#html-element-removing-steps">The HTML
    /// element removing steps</a> for every showing popover in the subtree <paramref name="removed"/> roots: each is
    /// hidden as the hide popover algorithm hides it "given removedNode, false, false, false, and null".
    /// </summary>
    /// <remarks>
    /// The caller has already detached <paramref name="removed"/>, so a showing popover inside it walks up to it and
    /// stops there. The list is small, and is walked again after every hide because a hide takes the popovers stacked
    /// above it too.
    /// </remarks>
    internal static void Removing(Document document, Node removed)
    {
        var layer = document.PopoverTopLayer;
        if (layer is null) return;
        var showing = layer.ToArray();
        for (var i = 0; i < layer.Count; i++)
        {
            var popover = layer[i];
            if (!IsShadowIncludingInclusiveAncestor(removed, popover)) continue;
            HideWithoutEvents(document, popover);
            layer.Remove(popover);
            i = -1;
        }

        // A popover hidden outside the removed subtree changed state without a mutation of its own; an unknown write
        // tells the host's retained style and layout work so, as the removal itself does for the subtree.
        foreach (var popover in showing)
        {
            if (!IsShowing(popover) && !IsShadowIncludingInclusiveAncestor(removed, popover))
            {
                document.MarkMutation();
                return;
            }
        }
    }

    // The hide popover algorithm with focusPreviousElement, fireEvents and throwExceptions all false: what is left of it
    // is the state. An auto popover first hides the auto popovers stacked above it, topmost first
    // (https://html.spec.whatwg.org/multipage/popover.html#hide-popover-stack-until).
    private static void HideWithoutEvents(Document document, Element element)
    {
        if (!IsShowing(element)) return;
        if (OpenedMode(element) == HtmlPopoverMode.Auto)
        {
            var list = ShowingAutoList(document);
            var index = list.IndexOf(element);
            for (var i = list.Count - 1; i > index && index >= 0; i--)
            {
                HideWithoutEvents(document, list[i]);
            }
        }

        MarkHidden(element);
    }

    private static bool IsShadowIncludingInclusiveAncestor(Node ancestor, Node node)
    {
        for (Node? current = node; current is not null; current = current.ParentNode ?? (current as ShadowRoot)?.Host)
        {
            if (ReferenceEquals(current, ancestor)) return true;
        }

        return false;
    }

    // ASCII case-insensitive, as an enumerated attribute's keywords are matched.
    private static bool IsKeyword(string value, string keyword)
    {
        if (value.Length != keyword.Length) return false;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c is >= 'A' and <= 'Z') c = (char) (c + 32);
            if (c != keyword[i]) return false;
        }

        return true;
    }
}
