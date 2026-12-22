using System.Text;
using Jint.HtmlParser;
using Jint.Browser.Dom;
using Jint.Browser.Dom.Views;

namespace Jint.Browser.Accessibility;

/// <summary>
/// The accessible name and description computation of
/// <see href="https://w3c.github.io/accname/">Accessible Name and Description Computation 1.2</see>.
/// </summary>
/// <remarks>
/// Four parts of the algorithm are deliberately simplified, and every one of them needs a layout or a style
/// resolver this package does not have: CSS generated content (<c>::before</c>, <c>::after</c>,
/// <c>::marker</c>) contributes nothing; <c>text-transform</c> is not applied; SVG <c>title</c>/<c>desc</c>
/// children are not read; and the inter-child spacing rule uses HTML's suggested <c>display</c> rather than
/// a used one. Everything else — 2A through 2I, the recursion, the visited guard and the whitespace
/// flattening — is the algorithm as written.
/// </remarks>
internal sealed class AccessibleName
{
    private readonly ElementVisibility _visibility;

    private readonly CssCascade.Traversal? _cascade;

    private Node? _labelRoot;
    private ulong _labelStamp;
    private LabelIndex? _labelIndex;
    private readonly HashSet<Node> _visited = new(ReferenceEqualityComparer.Instance);

    internal AccessibleName(ElementVisibility visibility, CssCascade.Traversal? cascade = null)
    {
        _visibility = visibility;
        _cascade = cascade;
    }

    /// <summary>Computes the accessible name of <paramref name="element"/>, or the empty string.</summary>
    /// <param name="element">The element the computation starts on.</param>
    /// <param name="role">The element's computed role.</param>
    /// <param name="hiddenRoot">
    /// Whether the element is named even when it is hidden, the way a reference names its hidden target —
    /// what a role query that includes hidden elements needs, since step 2A would otherwise name every one
    /// of them the empty string. Hidden descendants still contribute nothing.
    /// </param>
    internal string Compute(Element element, string role, bool hiddenRoot = false)
    {
        _visited.Clear();
        var context = new Context(_visited);
        var name = Flatten(FromElement(element, role, context, referenced: hiddenRoot, descendant: false));

        // Step 2I: a title is the last resort, and only for the element the computation started on.
        if (name.Length == 0)
        {
            name = Flatten(element.GetAttribute("title") ?? string.Empty);
        }

        return name;
    }

    /// <summary>
    /// Computes the accessible description of <paramref name="element"/>, given the name it already has.
    /// </summary>
    /// <remarks>
    /// <c>aria-describedby</c> first, then the fallbacks HTML-AAM names — a <c>title</c> that the name did
    /// not consume, and for a text control a <c>placeholder</c> that the name did not consume.
    /// </remarks>
    internal string ComputeDescription(Element element, string name)
    {
        var describedBy = References(element, "aria-describedby");
        if (describedBy.Count > 0)
        {
            _visited.Clear();
            var context = new Context(_visited);
            var builder = new StringBuilder();
            foreach (var target in describedBy)
            {
                // A referenced node is traversed for its content the same way step 2B's targets are.
                Append(builder, FromNode(target, context, referenced: true, descendant: true));
            }

            var described = Flatten(builder.ToString());
            if (described.Length > 0)
            {
                return described;
            }
        }

        var title = Flatten(element.GetAttribute("title") ?? string.Empty);
        if (title.Length > 0 && !string.Equals(title, name, StringComparison.Ordinal))
        {
            return title;
        }

        var placeholder = Flatten(element.GetAttribute("placeholder") ?? string.Empty);
        if (placeholder.Length > 0 && !string.Equals(placeholder, name, StringComparison.Ordinal))
        {
            return placeholder;
        }

        return string.Empty;
    }

    private string FromNode(Node node, Context context, bool referenced, bool descendant)
    {
        if (node is Text text)
        {
            // Step 2G.
            return text.Data;
        }

        if (node is CDataSection cdata)
        {
            return cdata.Data;
        }

        if (node is not Element element)
        {
            return string.Empty;
        }

        return FromElement(element, ResolveRole(element), context, referenced, descendant);
    }

    private string FromElement(Element element, string role, Context context, bool referenced, bool descendant)
    {
        if (!context.Visited.Add(element))
        {
            return string.Empty;
        }

        try
        {
            // Step 2A. A hidden node contributes nothing unless it is the direct target of the ARIA or
            // native host-language reference that reached it.
            if (!referenced && _visibility.ReasonFor(element, _cascade) != AxIgnoredReason.None)
            {
                return string.Empty;
            }

            // Step 2B.
            if (!context.InLabelledBy)
            {
                var labelledBy = References(element, "aria-labelledby");
                if (labelledBy.Count > 0)
                {
                    var builder = new StringBuilder();
                    var nested = context with { InLabelledBy = true };
                    foreach (var target in labelledBy)
                    {
                        Append(builder, FromNode(target, nested, referenced: true, descendant: true));
                    }

                    var result = Flatten(builder.ToString());
                    if (result.Length > 0)
                    {
                        return result;
                    }
                }
            }

            // Step 2C. Reached from somewhere else, a control contributes its value rather than its label.
            var embedded = descendant && AriaRoles.EmbeddedControl.Contains(role);
            if (embedded)
            {
                var value = ControlValue.For(element, role);
                if (!string.IsNullOrEmpty(value))
                {
                    return value;
                }
            }

            // Step 2D.
            var ariaLabel = element.GetAttribute("aria-label");
            if (!string.IsNullOrWhiteSpace(ariaLabel) && !embedded)
            {
                return Flatten(ariaLabel);
            }

            // Step 2E.
            if (!AriaRoles.IsPresentational(role))
            {
                var native = NativeLabel(element, role, context);
                if (native.Length > 0)
                {
                    return native;
                }
            }

            // Step 2F and 2H. Name from content, either because the role allows it or because the walk got
            // here through a reference or a subtree descent.
            if (descendant || AriaRoles.NameFromContent.Contains(role))
            {
                // https://w3c.github.io/accname/#comp_name_from_content step 2F.v: "return the accumulated text
                // if it is not the empty string". For a node the recursion reached, whitespace is not empty: a
                // `<span class="icon" title="Edit">` holding an aria-hidden glyph and the indentation around it
                // contributes that whitespace, and its title is not reached — what Playwright's and the
                // browsers' implementations answer. The root flattens what its descendants accumulated.
                var accumulated = AccumulatedContent(element, context);

                // A block-level node's content is set apart with whitespace on both sides — what HTML-AAM's
                // rendering asks for, and what Playwright and the browsers do — so even an empty one, a
                // `display: flex` icon holder, has accumulated text and its title is not reached either.
                if (descendant && accumulated.Length == 0
                    && !HtmlDisplay.IsInlineLevel(HtmlDisplay.Resolve(element, _visibility.DisplayOnly(element, _cascade))))
                {
                    accumulated = " ";
                }

                if (descendant ? accumulated.Length > 0 : Flatten(accumulated).Length > 0)
                {
                    return descendant ? accumulated : Flatten(accumulated);
                }
            }

            // Step 2I, for a node the recursion reached rather than the one it started on.
            if (descendant)
            {
                var title = element.GetAttribute("title");
                if (!string.IsNullOrWhiteSpace(title))
                {
                    return Flatten(title);
                }
            }

            return string.Empty;
        }
        finally
        {
            context.Visited.Remove(element);
        }
    }

    private string FromContent(Element element, Context context) => Flatten(AccumulatedContent(element, context));

    /// <summary>Step 2F's accumulated text, whitespace and all, before it is flattened.</summary>
    private string AccumulatedContent(Element element, Context context)
    {
        var first = element.FirstChild;
        if (first is null)
        {
            return string.Empty;
        }

        if (first.NextSibling is null)
        {
            if (first is Text singleText)
            {
                return singleText.Data;
            }

            if (first is CDataSection singleCdata)
            {
                return singleCdata.Data;
            }
        }

        var builder = new StringBuilder();
        for (var child = first; child is not null; child = child.NextSibling)
        {
            if (child is Element childElement)
            {
                if (ImplicitRole.IsMetadataContent(childElement))
                {
                    continue;
                }

                var childRole = ResolveRole(childElement);
                var contribution = FromElement(childElement, childRole, context, referenced: false, descendant: true);

                // Without a used display there is nothing to measure, so HTML's suggested rendering decides
                // whether two children run together: "<b>a</b><b>b</b>" is "ab", "<p>a</p><p>b</p>" is "a b".
                if (!HtmlDisplay.IsInlineLevel(HtmlDisplay.Resolve(childElement, _visibility.DisplayOnly(childElement, _cascade))))
                {
                    Append(builder, contribution);
                }
                else
                {
                    builder.Append(contribution);
                }
            }
            else if (child is Text text)
            {
                builder.Append(text.Data);
            }
            else if (child is CDataSection cdata)
            {
                builder.Append(cdata.Data);
            }
        }

        return builder.ToString();
    }

    private string NativeLabel(Element element, string role, Context context)
    {
        switch (ContentDom.HtmlName(element))
        {
            case "input":
                return InputLabel(element, role, context);

            case "textarea":
            case "select":
            case "progress":
            case "meter":
            case "output":
                return LabelElements(element, context);

            case "img":
            case "area":
                return Flatten(element.GetAttribute("alt") ?? string.Empty);

            case "fieldset":
                return FromFirstChild(element, "legend", context);

            case "table":
                return FromFirstChild(element, "caption", context);

            case "figure":
                return FromFirstChild(element, "figcaption", context);

            case "optgroup":
                return Flatten(element.GetAttribute("label") ?? string.Empty);

            default:
                return string.Empty;
        }
    }

    private string InputLabel(Element element, string role, Context context)
    {
        var type = ContentDom.InputType(element);

        switch (type)
        {
            case "button":
                return Flatten(element.GetAttribute("value") ?? string.Empty);

            case "submit":
                {
                    var value = Flatten(element.GetAttribute("value") ?? string.Empty);
                    return value.Length > 0 ? value : "Submit";
                }

            case "reset":
                {
                    var value = Flatten(element.GetAttribute("value") ?? string.Empty);
                    return value.Length > 0 ? value : "Reset";
                }

            case "image":
                {
                    var alt = Flatten(element.GetAttribute("alt") ?? string.Empty);
                    if (alt.Length > 0)
                    {
                        return alt;
                    }

                    var value = Flatten(element.GetAttribute("value") ?? string.Empty);
                    return value.Length > 0 ? value : "Submit Query";
                }

            default:
                {
                    var label = LabelElements(element, context);
                    if (label.Length > 0)
                    {
                        return label;
                    }

                    // HTML-AAM's last native fallback for a text control.
                    return Flatten(element.GetAttribute("placeholder") ?? string.Empty);
                }
        }
    }

    private string LabelElements(Element element, Context context)
    {
        if (element.NamespaceUri != Namespaces.Html)
        {
            return string.Empty;
        }

        var labels = GetLabelsFor(element);
        if (labels is null || labels.Count == 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        for (var i = 0; i < labels.Count; i++)
        {
            Append(builder, FromElement(labels[i], AriaRoles.Generic, context, referenced: true, descendant: true));
        }

        return Flatten(builder.ToString());
    }

    internal bool LabelsAControl(Element label)
    {
        if (label.OwnerDocument is { MayHaveLabelElement: false })
        {
            return false;
        }

        return GetLabelIndex(label).ActiveLabels.Contains(label);
    }

    private List<Element>? GetLabelsFor(Element control)
    {
        if (control.OwnerDocument is { MayHaveLabelElement: false } || !HtmlLabelAssociation.IsLabelable(control))
        {
            return null;
        }

        return GetLabelIndex(control).ByControl.TryGetValue(control, out var labels) ? labels : null;
    }

    private LabelIndex GetLabelIndex(Element element)
    {
        Node root = element;
        while (root.ParentNode is { } parent)
        {
            root = parent;
        }

        var document = root as Document ?? element.OwnerDocument;
        var stamp = document?.MutationStamp ?? ulong.MaxValue;
        if (_labelIndex is not null && ReferenceEquals(_labelRoot, root) && stamp != ulong.MaxValue && _labelStamp == stamp)
        {
            return _labelIndex;
        }

        var byControl = new Dictionary<Element, List<Element>>(ReferenceEqualityComparer.Instance);
        var activeLabels = new HashSet<Element>(ReferenceEqualityComparer.Instance);
        if (root is Element rootElement && rootElement is { NamespaceUri: Namespaces.Html, LocalName: "label" })
        {
            IndexLabel(rootElement, byControl, activeLabels);
        }

        foreach (var candidate in ContentDom.Descendants(root))
        {
            if (candidate is { NamespaceUri: Namespaces.Html, LocalName: "label" })
            {
                IndexLabel(candidate, byControl, activeLabels);
            }
        }

        var built = new LabelIndex(byControl, activeLabels);
        _labelRoot = root;
        _labelStamp = stamp;
        _labelIndex = built;
        return built;

        static void IndexLabel(Element label, Dictionary<Element, List<Element>> byControl, HashSet<Element> activeLabels)
        {
            if (HtmlLabelAssociation.ControlFor(label) is not { } control)
            {
                return;
            }

            activeLabels.Add(label);
            if (!byControl.TryGetValue(control, out var list))
            {
                byControl[control] = list = [];
            }

            list.Add(label);
        }
    }

    private sealed record LabelIndex(
        Dictionary<Element, List<Element>> ByControl,
        HashSet<Element> ActiveLabels);

    private string FromFirstChild(Element element, string localName, Context context)
    {
        foreach (var child in ContentDom.Children(element))
        {
            if (string.Equals(child.LocalName, localName, StringComparison.Ordinal))
            {
                return FromElement(child, AriaRoles.Generic, context, referenced: false, descendant: true);
            }
        }

        return string.Empty;
    }

    /// <summary>
    /// The elements an <c>aria-labelledby</c>/<c>aria-describedby</c> relationship points at: the ones a page
    /// set through the IDL attribute if it did, and the content attribute's idrefs otherwise.
    /// </summary>
    /// <remarks>
    /// <b>The IDL half has to be asked first, and cannot be inferred from the attribute.</b> Setting
    /// <c>el.ariaLabelledByElements</c> writes the <b>empty string</b> to the content attribute and holds the
    /// elements by reference, precisely so that a page may name an element no id could name — so reading the
    /// attribute alone answers "no references" for exactly the case a page went out of its way to express.
    /// <c>Dom/AriaElementReferences</c> is engine-free for this: it takes an <c>Element</c> and nothing else,
    /// the same standing <c>Dom/Views/CssCascade</c> has, so this file's "neither touches an engine" holds.
    /// The idref path below is untouched, and a relationship written as ids still resolves through it.
    /// </remarks>
    internal static IReadOnlyList<Node> References(Element element, string attribute)
    {
        if (Dom.AriaElementReferences.Explicit(element, attribute) is { } associated)
        {
            return associated;
        }

        if (element.AttributeCount == 0)
        {
            return Array.Empty<Node>();
        }

        var value = element.GetAttribute(attribute);
        if (string.IsNullOrWhiteSpace(value))
        {
            return Array.Empty<Node>();
        }

        var document = element.OwnerDocument;
        if (document is null)
        {
            return Array.Empty<Node>();
        }

        var span = value.AsSpan().Trim();
        var hasWhitespace = false;
        foreach (var ch in span)
        {
            if (char.IsWhiteSpace(ch))
            {
                hasWhitespace = true;
                break;
            }
        }

        if (!hasWhitespace)
        {
            var singleId = span.Length == value.Length ? value : span.ToString();
            return ContentDom.ElementById(document, singleId) is { } singleTarget
                ? [singleTarget]
                : Array.Empty<Node>();
        }

        var targets = new List<Node>();
        foreach (var idref in value.Split((char[]?) null, StringSplitOptions.RemoveEmptyEntries))
        {
            var target = ContentDom.ElementById(document, idref);
            if (target is not null)
            {
                targets.Add(target);
            }
        }

        return targets;
    }

    /// <summary>Resolves a role the way the tree builder does, so a name computation agrees with it.</summary>
    internal static string ResolveRole(Element element) =>
        AriaRoles.Explicit(element.GetAttribute("role")) ?? ImplicitRole.For(element) ?? AriaRoles.Generic;

    private static void Append(StringBuilder builder, string text)
    {
        if (text.Length == 0)
        {
            return;
        }

        if (builder.Length > 0)
        {
            builder.Append(' ');
        }

        builder.Append(text);
    }

    /// <summary>Collapses every run of white space to one space and trims the ends, as accname requires.</summary>
    internal static string Flatten(string text)
    {
        if (text.Length == 0)
        {
            return string.Empty;
        }

        // Fast scan: return `text` directly without allocating when already trimmed with only single ASCII spaces.
        if (!char.IsWhiteSpace(text[0]) && !char.IsWhiteSpace(text[^1]))
        {
            var needsFlatten = false;
            var prevSpace = false;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (c == ' ')
                {
                    if (prevSpace)
                    {
                        needsFlatten = true;
                        break;
                    }

                    prevSpace = true;
                }
                else if (char.IsWhiteSpace(c))
                {
                    needsFlatten = true;
                    break;
                }
                else
                {
                    prevSpace = false;
                }
            }

            if (!needsFlatten)
            {
                return text;
            }
        }

        var builder = new StringBuilder(text.Length);
        var pendingSpace = false;

        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(c);
        }

        return builder.ToString();
    }

    private readonly record struct Context(HashSet<Node> Visited)
    {
        internal bool InLabelledBy { get; init; }
    }
}
