using Jint.HtmlParser;
using Jint.Native;

namespace Jint.Browser.Dom.Collections;

/// <summary>
/// The value of a named property of <c>Window</c>:
/// https://html.spec.whatwg.org/multipage/nav-history-apis.html#named-access-on-the-window-object. Which names are visible is
/// for <c>Runtime/WindowNamedProperties</c> to say.
/// </summary>
internal static class DomWindowNames
{
    private static readonly DomNamedElements Elements = new ElementRule();
    private static readonly DomNamedElements Frames = new FrameRule();

    /// <summary>
    /// The window of the first frame that has the name, else the one element that has it, else the collection of those that
    /// share it.
    /// </summary>
    /// <remarks>
    /// A page reads its elements by their <c>id</c> between changes of the document, and every global that a script tests for
    /// and nobody defines asks here too. Neither walks the tree for itself, and nor does a name that one element has alone.
    /// The index of the ids does: it is built again by one walk at the first read after a node came or went.
    /// </remarks>
    internal static bool TryGet(DomRealm realm, Document document, string name, out JsValue value)
    {
        if (Frames.TryFind(realm, document, name, out var frame, out _))
        {
            value = DomFrameMembers.ContentWindow(realm, frame);
            if (!value.IsNull()) return true;
        }

        Elements.TryFind(realm, document, name, out var first, out var isShared);
        if (isShared)
        {
            value = realm.WrapCollection(Elements.SharedList(realm, document, name));
            return true;
        }

        // A frame of another origin shows script no window here, and one without a document has none. Its element is all
        // there is then.
        first ??= frame;
        value = first is null ? JsValue.Undefined : realm.WrapNode(first);
        return first is not null;
    }

    /// <summary>The <c>id</c> of every element, and the <c>name</c> of four kinds.</summary>
    private sealed class ElementRule : DomNamedElements
    {
        protected override void GetNames(Element element, out string? id, out string? name)
        {
            id = element.GetAttributeNodeNS(null, "id")?.Value;
            name = element.NamespaceUri == Namespaces.Html && element.LocalName is "embed" or "form" or "img" or "object"
                ? element.GetAttributeNodeNS(null, "name")?.Value
                : null;
        }

        // The index of the ids knows those of the elements that give no name.
        protected override bool TryFindOnly(DomRealm realm, Document document, string name, out Element? only)
        {
            if (!base.TryFindOnly(realm, document, name, out var named) ||
                !DomDocumentReads.TryFindOnly(realm, document, name, out only))
            {
                only = null;
                return false;
            }

            only ??= named;
            return named is null || ReferenceEquals(named, only);
        }
    }

    /// <summary>
    /// The target name of a child navigable, which is the <c>name</c> of its frame: no script can give it another one here.
    /// </summary>
    private sealed class FrameRule : DomNamedElements
    {
        protected override bool CanGiveName(Element element)
            => element.NamespaceUri == Namespaces.Html && element.LocalName is "iframe" or "frame";

        protected override void GetNames(Element element, out string? id, out string? name)
        {
            id = null;
            name = CanGiveName(element) ? element.GetAttributeNodeNS(null, "name")?.Value : null;
        }
    }
}
