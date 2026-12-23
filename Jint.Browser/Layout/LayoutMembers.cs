using Jint.HtmlParser;
using Jint.Browser.Dom;
using Jint.Browser.Dom.Views;
using Jint.Browser.Runtime;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;

namespace Jint.Browser.Layout;

/// <summary>
/// The CSSOM View members a page reads its boxes through, answered from <see cref="FlatLayout"/>.
/// </summary>
/// <remarks>
/// <para>
/// <b>A binding with no page answers zeros.</b> <c>DomBindings.Install</c> on a bare engine — which is what
/// the binding tests use — has no viewport, no scroll offset and no document loop, so every metric is zero
/// and every hit test is <see langword="null"/>. That is the same shape of answer a hidden element gets, and
/// it is the honest one: there is no window for a box to be measured against.
/// </para>
/// <para>
/// <b>The node must belong to the displayed document.</b> A page realm can also wrap documents made by
/// <c>DOMParser</c> and DOM factories. They have no browsing context, so their nodes answer the same zeros,
/// empty lists and null hit tests as a binding with no page and cannot read or move this page's scroll.
/// </para>
/// <para>
/// <b>Only the scrolling element scrolls.</b> <c>scrollTop</c> on <c>document.scrollingElement</c> is the
/// page's virtual scroll offset and writing it scrolls the page; on anything else it reads zero and a write
/// is ignored, because no element here has content larger than its own box. <c>scrollLeft</c> is zero
/// everywhere: horizontal overflow has no scroll range in the synthetic model.
/// </para>
/// </remarks>
internal static class LayoutMembers
{
    /// <summary>https://drafts.csswg.org/cssom-view/#dom-element-getboundingclientrect.</summary>
    internal static JsValue BoundingClientRect(DomRealm realm, Element element)
        => DomRects.Of(realm, ClientBox(realm, element));

    /// <summary>
    /// https://drafts.csswg.org/cssom-view/#dom-element-getclientrects — one rectangle, or none at all.
    /// </summary>
    /// <remarks>
    /// An element with no box has no client rectangles, which is what CSSOM View says and what a page
    /// testing <c>el.getClientRects().length</c> for visibility is asking.
    /// </remarks>
    internal static JsValue ClientRects(DomRealm realm, Element element)
    {
        return PageOf(realm, element)?.Layout.ClientBoxOf(element) is { } box
            ? DomRects.List(realm, DomRects.Of(realm, box))
            : DomRects.List(realm);
    }

    /// <summary>https://drafts.csswg.org/cssom-view/#dom-element-checkvisibility.</summary>
    /// <remarks>
    /// <para>
    /// <b>Having a box is decided from <c>display</c> alone.</b> <see cref="FlatLayout"/> leaves
    /// <c>visibility: hidden|collapse</c> elements without a row, because its rows nest and a visible descendant
    /// of a hidden parent has nowhere to go. CSSOM View step 1 asks whether the element generates a box, and
    /// <c>visibility: hidden</c> does generate one, so this walks the element and its ancestors for the things
    /// that really remove one (metadata elements, the <c>hidden</c> attribute, <c>display: none</c>, and
    /// <c>display: contents</c> on the element itself) instead of asking <c>ClientBoxOf</c>. A detached
    /// element, or one in a document the page does not display, has no box.
    /// </para>
    /// <para>
    /// Modelled: the box test, <c>opacityProperty</c>/<c>checkOpacity</c> (computed opacity 0 on the element or
    /// any ancestor), and <c>visibilityProperty</c>/<c>checkVisibilityCSS</c> (computed <c>visibility</c> other
    /// than <c>visible</c>). Not modelled: <c>content-visibility</c>, which the CSS engine does not compute, so
    /// step 2 only fires for the content of a closed <c>&lt;details&gt;</c>, which HTML's rendering makes
    /// <c>content-visibility: hidden</c>, and <c>contentVisibilityAuto</c> is accepted and ignored. The flat tree is
    /// approximated by the DOM tree plus shadow hosts; slot assignment is not followed. Opacity and
    /// visibility need the CSS cascade; when it is unavailable those options are ignored.
    /// </para>
    /// </remarks>
    internal static JsValue CheckVisibility(DomRealm realm, Element element, JsValue[] arguments)
    {
        var options = arguments.At(0);
        var checkOpacity = false;
        var checkVisibility = false;
        if (!options.IsNullOrUndefined())
        {
            if (options is not ObjectInstance dictionary)
            {
                Throw.TypeError(realm.OwningRealm, "Failed to execute 'checkVisibility' on 'Element': parameter 1 is not a dictionary.");
                return JsBoolean.False;
            }

            // WebIDL dictionary conversion reads every member, in lexicographic order, each an observable [[Get]].
            var legacyOpacity = TypeConverter.ToBoolean(dictionary.Get("checkOpacity"));
            var legacyVisibility = TypeConverter.ToBoolean(dictionary.Get("checkVisibilityCSS"));
            // contentVisibilityAuto: content-visibility is not computed, so there is no skipped subtree.
            _ = TypeConverter.ToBoolean(dictionary.Get("contentVisibilityAuto"));
            var opacity = TypeConverter.ToBoolean(dictionary.Get("opacityProperty"));
            var visibility = TypeConverter.ToBoolean(dictionary.Get("visibilityProperty"));
            checkOpacity = legacyOpacity || opacity;
            checkVisibility = legacyVisibility || visibility;
        }

        return IsCheckVisible(realm, element, checkOpacity, checkVisibility) ? JsBoolean.True : JsBoolean.False;
    }

    internal static bool IsCheckVisible(DomRealm realm, Element element, bool checkOpacity, bool checkVisibility)
    {
        if (PageOf(realm, element) is not { } page || element.OwnerDocument is not { } document)
        {
            return false;
        }

        var visibility = page.Layout.Visibility;
        var traversal = visibility.CascadeAvailable ? CssCascade.Traversal.Current(document) : null;
        var connected = false;
        var first = true;
        for (Node? node = element; node is not null; node = node is ShadowRoot root ? root.Host : node.ParentNode)
        {
            if (node is Document)
            {
                connected = ReferenceEquals(node, document);
                break;
            }

            if (node is not Element current)
            {
                continue;
            }

            realm.CancellationToken.ThrowIfCancellationRequested();
            // A closed details' content is content-visibility: hidden, which checkVisibility() always fails.
            if (FlatLayout.IsMetadata(current) || FlatLayout.IsClosedDetailsContent(current))
            {
                return false;
            }

            // The hidden attribute is the UA sheet's display: none, which an author rule may override; only a
            // read without the cascade, or hidden=until-found (content-visibility: hidden), takes its word.
            var hidden = current.GetAttribute("hidden");
            if (hidden is not null && (!visibility.CascadeAvailable
                || string.Equals(hidden.Trim(), "until-found", StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            var (display, computedVisibility) = visibility.Style(current, traversal);
            if (hidden is not null && !visibility.CascadeAvailable)
            {
                // The cascade stopped answering on this very element, so the attribute is all there is.
                return false;
            }
            if (string.Equals(display, "none", StringComparison.OrdinalIgnoreCase)
                || (first && string.Equals(display, "contents", StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            if (first && checkVisibility && computedVisibility is { } v
                && !string.Equals(v, "visible", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (checkOpacity && traversal is not null
                && CssCascade.ValueOf(traversal.Of(current), "opacity") is { } opacity
                && double.TryParse(opacity, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var alpha)
                && alpha == 0)
            {
                return false;
            }

            first = false;
        }

        return connected;
    }

    /// <summary>https://drafts.csswg.org/cssom-view/#dom-element-clientwidth: the padding box, inside the borders.</summary>
    internal static JsValue ClientWidth(DomRealm realm, Element element)
    {
        if (IsScrollingElement(element))
        {
            return JsNumber.Create(Viewport(realm, element).Width);
        }

        return PageOf(realm, element)?.Layout.MeasureSizes() is { } sizes && sizes.HasBox(element)
            ? JsNumber.Create(Round(sizes.PaddingWidth(element)))
            : JsNumber.PositiveZero;
    }

    /// <summary>https://drafts.csswg.org/cssom-view/#dom-element-clientheight.</summary>
    internal static JsValue ClientHeight(DomRealm realm, Element element)
        => JsNumber.Create(IsScrollingElement(element) ? Viewport(realm, element).Height : Round(Extent(realm, element, horizontal: false)));

    /// <summary>https://drafts.csswg.org/cssom-view/#dom-element-scrollwidth.</summary>
    /// <remarks>Horizontal overflow is not measured by the synthetic model.</remarks>
    internal static JsValue ScrollWidth(DomRealm realm, Element element)
        => ClientWidth(realm, element);

    /// <summary>https://drafts.csswg.org/cssom-view/#dom-element-scrollheight.</summary>
    internal static JsValue ScrollHeight(DomRealm realm, Element element)
    {
        if (!IsScrollingElement(element))
        {
            return JsNumber.Create(Round(Extent(realm, element, horizontal: false)));
        }

        var layout = Layout(realm, element);
        return JsNumber.Create(layout is null ? 0 : Round(Math.Max(layout.ContentHeight, layout.ViewportHeight)));
    }

    /// <summary>https://drafts.csswg.org/cssom-view/#dom-element-scrolltop.</summary>
    internal static JsValue ScrollTop(DomRealm realm, Element element)
        => JsNumber.Create(IsScrollingElement(element) && PageOf(realm, element) is { } page ? page.Layout.ScrollY : 0);

    /// <summary>The other half of <see cref="ScrollTop"/>: writing it scrolls the page.</summary>
    internal static JsValue SetScrollTop(DomRealm realm, Element element, JsValue[] arguments)
    {
        if (IsScrollingElement(element) && PageOf(realm, element) is { } page)
        {
            page.Layout.ScrollTo(TypeConverter.ToNumber(arguments.At(0)));
        }

        return JsValue.Undefined;
    }

    /// <summary>https://drafts.csswg.org/cssom-view/#dom-element-scrollleft, which is always zero.</summary>
    /// <remarks>The synthetic model has no horizontal scroll range.</remarks>
    internal static JsValue ScrollLeft(DomRealm realm, Element element) => JsNumber.PositiveZero;

    /// <summary>The other half of <see cref="ScrollLeft"/>, which changes nothing.</summary>
    internal static JsValue SetScrollLeft(DomRealm realm, Element element, JsValue[] arguments) => JsValue.Undefined;

    /// <summary>https://drafts.csswg.org/cssom-view/#dom-element-scroll — only the viewport has a scroll range.</summary>
    internal static JsValue Scroll(DomRealm realm, Element element, JsValue[] arguments, bool relative)
    {
        var fallback = relative ? 0 : TypeConverter.ToNumber(ScrollTop(realm, element));
        var first = arguments.At(0);
        var top = first is ObjectInstance options ? options.Get("top") : arguments.At(1);
        var y = top.IsUndefined() ? fallback : TypeConverter.ToNumber(top);
        if (IsScrollingElement(element) && PageOf(realm, element) is { } page)
        {
            if (relative) page.Layout.ScrollBy(y);
            else page.Layout.ScrollTo(y);
        }
        return JsValue.Undefined;
    }

    /// <summary>
    /// https://drafts.csswg.org/cssom-view/#dom-element-clientleft: the width of the left border, and zero for an element
    /// whose box is inline.
    /// </summary>
    internal static JsValue ClientLeft(DomRealm realm, Element element)
        => PageOf(realm, element)?.Layout.MeasureSizes() is { } sizes && sizes.HasBox(element) && !IsInline(element, sizes)
            ? JsNumber.Create(sizes.BorderLeft(element))
            : JsNumber.PositiveZero;

    // A replaced element is laid out as a box of its own although its display computes to inline.
    private static bool IsInline(Element element, FlatLayout.SizeQuery sizes)
        => sizes.Cascade?.LayoutOf(element) is { } style && CssCascade.ValueOf(style, "display") == "inline"
            && element is not { NamespaceUri: Jint.HtmlParser.Namespaces.Html, LocalName: "img" or "iframe" or "video" or "audio" or "canvas" or "embed" or "object" };

    /// <summary>https://drafts.csswg.org/cssom-view/#dom-element-clienttop, which is always zero.</summary>
    /// <remarks>It is the width of the top border, and a vertical border takes no space here: rows stay rows.</remarks>
    internal static JsValue ClientTop(DomRealm realm, Element element) => JsNumber.PositiveZero;

    /// <summary>https://drafts.csswg.org/cssom-view/#dom-element-scrollintoview.</summary>
    /// <remarks>
    /// The argument is either a boolean — <see langword="true"/> aligning the element to the top of the
    /// window and <see langword="false"/> to the bottom, which is what the legacy signature means — or the
    /// options dictionary, whose <c>block</c> member this reads and whose <c>behavior</c> and <c>inline</c>
    /// members change nothing: there is no smooth scrolling to do and nothing to align horizontally.
    /// </remarks>
    internal static JsValue ScrollIntoView(DomRealm realm, Element element, JsValue[] arguments)
    {
        PageOf(realm, element)?.Layout.ScrollIntoView(element, Block(arguments));
        return JsValue.Undefined;
    }

    /// <summary>https://drafts.csswg.org/cssom-view/#dom-htmlelement-offsetwidth.</summary>
    internal static JsValue OffsetWidth(DomRealm realm, Element element)
        => JsNumber.Create(Round(Extent(realm, element, horizontal: true)));

    /// <summary>https://drafts.csswg.org/cssom-view/#dom-htmlelement-offsetheight.</summary>
    internal static JsValue OffsetHeight(DomRealm realm, Element element)
        => JsNumber.Create(Round(Extent(realm, element, horizontal: false)));

    /// <summary>
    /// https://drafts.csswg.org/cssom-view/#dom-htmlelement-offsetleft — the distance from the left padding edge of the
    /// offset parent, ignoring transforms. Within the body it is from the document's edge, borders of the body included,
    /// as browsers measure it.
    /// </summary>
    internal static JsValue OffsetLeft(DomRealm realm, Element element)
    {
        if (PageOf(realm, element)?.Layout.MeasureSizes() is not { } sizes || !sizes.HasBox(element))
        {
            return JsNumber.PositiveZero;
        }

        var parent = OffsetParentOf(element, sizes);
        var x = sizes.Place(element).X - sizes.TranslationX(element);
        if (parent is not null)
        {
            // A transform of the parent moves both of them.
            x -= sizes.Place(parent).X + (IsBody(parent) ? 0 : sizes.BorderLeft(parent));
        }

        return JsNumber.Create(Round(x));
    }

    /// <summary>
    /// https://drafts.csswg.org/cssom-view/#dom-htmlelement-offsettop — the distance from the top of the
    /// offset parent, in document coordinates rather than viewport ones.
    /// </summary>
    internal static JsValue OffsetTop(DomRealm realm, Element element)
    {
        if (PageOf(realm, element)?.Layout.MeasureSizes() is not { } sizes || !sizes.HasBox(element))
        {
            return JsNumber.PositiveZero;
        }

        var parent = OffsetParentOf(element, sizes);
        var box = sizes.Place(element);
        var origin = parent is not null ? sizes.Place(parent).Y : 0;
        return JsNumber.Create(Round(box.Y - origin));
    }

    /// <summary>
    /// https://drafts.csswg.org/cssom-view/#dom-htmlelement-offsetparent — the nearest positioned ancestor, a table
    /// cell or table around a static element, or the body.
    /// </summary>
    /// <remarks>
    /// The body itself, the document element, a fixed box and an element with no box answer
    /// <see langword="null"/>, as they do in Chrome.
    /// </remarks>
    internal static JsValue OffsetParent(DomRealm realm, Element element)
    {
        if (PageOf(realm, element)?.Layout.MeasureSizes() is not { } sizes || !sizes.HasBox(element))
        {
            return JsValue.Null;
        }

        return OffsetParentOf(element, sizes) is { } parent ? realm.WrapNode(parent) : JsValue.Null;
    }

    /// <summary>https://drafts.csswg.org/cssom-view/#dom-document-elementfrompoint.</summary>
    internal static JsValue ElementFromPoint(DomRealm realm, Document document, JsValue[] arguments)
    {
        var hit = PageOf(realm, document)?.Layout.ReadPoint().ElementFromPoint(Coordinate(arguments, 0), Coordinate(arguments, 1));
        return hit is null ? JsValue.Null : realm.WrapNode(hit);
    }

    /// <summary>
    /// https://drafts.csswg.org/cssom-view/#dom-document-elementsfrompoint — the hit element and every
    /// rendered ancestor above it, innermost first.
    /// </summary>
    internal static JsValue ElementsFromPoint(DomRealm realm, Document document, JsValue[] arguments)
    {
        var hits = new List<Node>();

        if (PageOf(realm, document) is { } page)
        {
            var point = page.Layout.ReadPoint();
            if (point.ElementFromPoint(Coordinate(arguments, 0), Coordinate(arguments, 1)) is { } hit)
            {
                for (Element? element = hit; element is not null; element = (element.ParentNode as Element))
                {
                    if (point.HasBox(element))
                    {
                        hits.Add(element);
                    }
                }
            }
        }

        return DomConvert.NodeSequence(realm, hits);
    }

    /// <summary>
    /// https://drafts.csswg.org/cssom-view/#dom-document-scrollingelement — the document element.
    /// </summary>
    internal static JsValue ScrollingElement(DomRealm realm, Document document)
        => PageOf(realm, document) is null ? JsValue.Null : realm.WrapNodeValue(document.DocumentElement);

    /// <summary>The element whose <c>scrollTop</c> is the page's own scroll offset.</summary>
    internal static bool IsScrollingElement(Element element)
        => ReferenceEquals(element, element.OwnerDocument?.DocumentElement);

    /// <summary>The offset parent of <paramref name="element"/>, which is the body or nothing.</summary>
    // https://drafts.csswg.org/cssom-view/#dom-htmlelement-offsetparent: null for the body, the root and a fixed box;
    // else the nearest ancestor that is positioned — the containing block the layout places an absolute box in — or, for a
    // static element, a td, th or table; else the body.
    private static Element? OffsetParentOf(Element element, FlatLayout.SizeQuery? sizes = null)
    {
        var body = element.OwnerDocument is { } owner ? Dom.DomDocumentElements.Body(owner) : null;
        if (body is null || ReferenceEquals(element, body) || ReferenceEquals(element, element.OwnerDocument?.DocumentElement))
        {
            return null;
        }

        var cascade = sizes?.Cascade;
        var position = cascade?.LayoutOf(element) is { } style ? CssCascade.ValueOf(style, "position") : null;
        if (position == "fixed")
        {
            return null;
        }

        var positioned = sizes?.PositionedAncestor(element);
        if (position is null or "" or "static")
        {
            for (var ancestor = element.ParentNode as Element;
                ancestor is not null && !ReferenceEquals(ancestor, body) && !ReferenceEquals(ancestor, positioned);
                ancestor = ancestor.ParentNode as Element)
            {
                if (ancestor.NamespaceUri == Jint.HtmlParser.Namespaces.Html && ancestor.LocalName is "td" or "th" or "table")
                {
                    return ancestor;
                }
            }
        }

        return positioned ?? body;
    }

    private static bool IsBody(Element element)
        => element.OwnerDocument is { } owner && ReferenceEquals(element, Dom.DomDocumentElements.Body(owner));

    /// <summary>The element's viewport-relative box, or the empty one when it has none.</summary>
    private static FlatBox ClientBox(DomRealm realm, Element element)
        => PageOf(realm, element)?.Layout.ClientBoxOf(element) ?? FlatBox.Empty;

    private static double Extent(DomRealm realm, Element element, bool horizontal)
    {
        var sizes = PageOf(realm, element)?.Layout.MeasureSizes();
        return sizes is null ? 0 : horizontal ? sizes.Width(element) : sizes.Measure(element).Height;
    }

    /// <summary>The layout of the page <paramref name="node"/> belongs to, or <see langword="null"/>.</summary>
    private static FlatLayout? Layout(DomRealm realm, Node node) => PageOf(realm, node)?.Layout.Current();

    private static PageRuntime? PageOf(DomRealm realm, Node node) => PageRuntime.Find(realm.Engine, node);

    private static Viewport Viewport(DomRealm realm, Node node) => PageOf(realm, node)?.Viewport ?? new Viewport(0, 0);

    /// <summary>
    /// CSSOM View declares every one of these <c>long</c>, so the box's <c>double</c> is rounded exactly as
    /// WebIDL's own conversion would round it.
    /// </summary>
    private static double Round(double value) => Math.Round(value, MidpointRounding.ToEven);

    private static double Coordinate(JsValue[] arguments, int index) => TypeConverter.ToNumber(arguments.At(index));

    private static string Block(JsValue[] arguments)
    {
        var argument = arguments.At(0);

        if (argument.IsBoolean())
        {
            return argument.AsBoolean() ? "start" : "end";
        }

        if (argument is ObjectInstance options && options.Get("block") is { } block && !block.IsUndefined())
        {
            return TypeConverter.ToString(block);
        }

        return "start";
    }
}
