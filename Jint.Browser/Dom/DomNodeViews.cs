using Jint.Browser.Dom.Collections;
using Jint.HtmlParser;

namespace Jint.Browser.Dom;

/// <summary>
/// The views Browser keeps per node, stored in the node's own rare data
/// (<see cref="Node.BrowserViews"/>) rather than in a table keyed on it.
/// </summary>
/// <remarks>
/// <para>
/// <b>What lives here.</b> The four views a script reads most: <c>childNodes</c> (with the native cursor that
/// keeps its reads constant-time), <c>children</c> and <c>childElementCount</c>, <c>attributes</c> and
/// <c>classList</c>. A page that reads them on most of the nodes it touches used to pay a
/// <see cref="System.Runtime.CompilerServices.ConditionalWeakTable{TKey,TValue}"/> entry per view, plus one for
/// the view's wrapper, plus one for the cursor. Each entry is a GC dependent handle that every collection has to
/// scan. The rarer per-node tables (<c>dataset</c>, <c>labels</c>, <c>relList</c> and every other token list,
/// <c>validity</c>, popover, dialog and media state) stay where they are: a page reads them on a handful of
/// nodes, not on most.
/// </para>
/// <para>
/// <b>Allocated on the first read of any of them, and only then.</b> A node nothing asked a view of has no rare
/// data and no bundle, so parsing pays nothing, and the parser gains no field on <see cref="Node"/>.
/// </para>
/// <para>
/// <b>Lifetime.</b> Every view holds only native nodes, never an engine, so it lives on the node
/// unconditionally, standalone bindings included. The views' <i>wrappers</i> hold the engine and are kept on the
/// views only when the engine owns its nodes; see <see cref="IDomWrapperSlot"/>. The bundle is never copied or
/// moved: a clone is a new node with a new bundle, and an adopted node keeps its own, which is what identity
/// across adoption requires.
/// </para>
/// </remarks>
internal sealed class DomNodeViews
{
    internal DomChildNodeList? ChildNodes;
    internal DomChildHtmlCollection? Children;
    internal DomNamedNodeMap? Attributes;
    internal DomAttributeTokenList? ClassList;

    /// <summary>The bundle of <paramref name="node"/>, created on first use.</summary>
    internal static DomNodeViews Of(Node node)
    {
        if (node.BrowserViews is DomNodeViews existing)
        {
            return existing;
        }

        var created = new DomNodeViews();
        node.BrowserViews = created;
        return created;
    }

    /// <summary>The bundle of <paramref name="node"/> if a view was ever asked of it; creates none.</summary>
    internal static DomNodeViews? Existing(Node node) => node.BrowserViews as DomNodeViews;
}
