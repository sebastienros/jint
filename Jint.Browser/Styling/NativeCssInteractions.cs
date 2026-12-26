using Jint.HtmlParser;
using Jint.HtmlParser.Css.Selectors;

namespace Jint.Browser.Styling;

internal sealed partial class NativeCssQuery
{
    private void WarmParents(Element element, ref SelectorMatchWork matching)
    {
        Stack<Element>? pending = null;
        var parent = InheritanceParent(element);
        while (parent is not null && StateFor(parent, "display", ref matching, verifyEntry: false).Computed?.ContainsKey("display") != true)
        {
            _work.Charge(1);
            (pending ??= new Stack<Element>()).Push(parent);
            parent = InheritanceParent(parent);
        }
        if (pending is not null)
        {
            while (pending.TryPop(out parent))
            {
                _work.Charge(1);
                GetProperty(parent, "display", ref matching);
            }
        }
    }

    // CSS Display 3 §2.7: preserve the box kinds used by renderless visibility and flex placement.
    // A pseudo-element is never the root, and its parent box is its originating element's.
    private string Display(State state, string value, ref SelectorMatchWork matching)
    {
        var element = state.Element;
        var root = state.Pseudo is null && element.ParentNode is Document;
        if (value == "none") return value;
        if (value == "contents" && !root) return state.Pseudo is null && !SupportsDisplayContents(element) ? "none" : value;
        var parent = state.Pseudo is null ? InheritanceParent(element) : element;
        string? parentDisplay = null;
        while (parent is not null)
        {
            _work.Charge(1);
            parentDisplay = GetProperty(parent, "display", ref matching).Text;
            if (parentDisplay != "contents") break;
            parent = InheritanceParent(parent);
        }
        var positioned = GetProperty(element, state.Pseudo, "position", ref matching).Text is "absolute" or "fixed";
        if (!root && !positioned && parentDisplay is not ("flex" or "grid" or "inline-flex" or "inline-grid")) return value;
        return value switch
        {
            "contents" or "inline" or "inline-block" or "run-in" => "block",
            "inline-flex" => "flex",
            "inline-grid" => "grid",
            "inline-table" => "table",
            _ => value
        };
    }

    /// <summary>
    /// Whether <c>display: contents</c> applies to <paramref name="element"/>, whose content then stands in the place of its
    /// box. Elsewhere it computes to <c>none</c>: replaced elements and form controls are not drawn from their content, and
    /// the content of most SVG elements means nothing outside them (https://drafts.csswg.org/css-display-3/#unbox).
    /// </summary>
    internal static bool SupportsDisplayContents(Element element) => element.NamespaceUri switch
    {
        Namespaces.Html => element.LocalName is not ("br" or "wbr" or "meter" or "progress" or "canvas" or "embed" or "object"
            or "audio" or "iframe" or "img" or "video" or "frame" or "frameset" or "input" or "textarea" or "select"),
        Namespaces.Svg => element.LocalName is "g" or "a" or "switch" or "use" or "tspan" or "textPath"
            || element.LocalName == "svg" && element.ParentNode is Element { NamespaceUri: Namespaces.Svg },
        Namespaces.MathMl => false,
        _ => true,
    };
}
