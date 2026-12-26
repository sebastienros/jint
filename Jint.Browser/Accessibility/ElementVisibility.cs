using Jint.HtmlParser;
using Jint.HtmlParser.Css.Model;
using Jint.HtmlParser.Css.Values;
using Jint.HtmlParser.Css.Values.Properties;
using Jint.Browser.Dom;
using Jint.Browser.Dom.Views;
using Jint.Browser.Styling;

namespace Jint.Browser.Accessibility;

/// <summary>
/// What "hidden" means to a browser that never lays a page out.
/// </summary>
/// <remarks>
/// Two things a real browser answers from its layout tree are answered from the cascade instead:
/// <c>display: none</c> is walked down from the ancestors because CSS does not inherit it, and
/// <c>visibility</c> is read per element because CSS does. Nothing here can know that an element is
/// off-screen, clipped or covered — those are layout facts, and a headless browser does not have them.
/// </remarks>
internal sealed class ElementVisibility
{
    private readonly bool _useComputedStyle;
    private readonly DomReadWork? _work;
    private readonly NativeCssQueryDiagnostics? _diagnostics;
    private bool _cascadeAvailable = true;
    private bool _cascadeAnswered;

    internal ElementVisibility(bool useComputedStyle, DomReadWork? work = null,
        NativeCssQueryDiagnostics? diagnostics = null)
    {
        _useComputedStyle = useComputedStyle;
        _work = work;
        _diagnostics = diagnostics;
    }

    internal CssCascade.Traversal? CreateTraversal(Document? document)
    {
        _work?.Check();
        if (!_useComputedStyle || !_cascadeAvailable || document is null)
        {
            return null;
        }

        if (_diagnostics is null && _work is null)
        {
            return CssCascade.Traversal.Current(document);
        }

        Action? checkpoint = _work is null ? null : _work.Check;
        var traversal = CssCascade.Traversal.For(document,
            scope: CssCascade.StyleScope.Visibility, diagnostics: _diagnostics,
            cancellationToken: _work?.Token ?? default, checkpoint: checkpoint);
        _work?.Check();
        return traversal;
    }

    private NativeCssComputedStyle? ComputedOf(Element element, CssCascade.Traversal? traversal) =>
        (traversal ?? CreateTraversal(element.OwnerDocument))?.Of(element);

    /// <summary>
    /// Whether the CSS cascade answered at least once, so a caller can say which source a verdict came from.
    /// </summary>
    internal bool CascadeAvailable => _useComputedStyle && _cascadeAvailable;

    /// <summary>
    /// Returns the reason <paramref name="element"/> is itself hidden, or <see cref="AxIgnoredReason.None"/>.
    /// </summary>
    /// <remarks>
    /// Ancestors are not consulted: the tree walk carries an inherited verdict down, which is both cheaper
    /// than walking up per node and the only way <c>hiddenRoot</c> can name the ancestor that did it.
    /// </remarks>
    internal AxIgnoredReason ReasonFor(Element element, CssCascade.Traversal? traversal = null)
        => ReasonFor(element, ariaHiddenCounts: true, traversal);

    /// <summary>
    /// Returns the reason <paramref name="element"/> is not rendered, or <see cref="AxIgnoredReason.None"/>.
    /// </summary>
    /// <remarks>
    /// The same verdict without <c>aria-hidden</c>, which removes a node from the accessibility tree and
    /// changes nothing about the rendering. It is what the text and markdown extractors ask, because a
    /// decorative marker is still text on the page.
    /// </remarks>
    internal AxIgnoredReason RenderingReasonFor(Element element, CssCascade.Traversal? traversal = null)
        => ReasonFor(element, ariaHiddenCounts: false, traversal);

    internal static bool HasStyleAttribute(Element element)
    {
        if (element.AttributeCount == 0)
        {
            return false;
        }

        foreach (var attribute in element.AttributeSpan)
        {
            if (attribute.NamespaceUri is null
                && string.Equals(attribute.LocalName, "style", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether <paramref name="element"/> may inherit from an inline <c>style</c>, so the UA-only fast paths
    /// must leave it to the cascade.
    /// </summary>
    /// <remarks>
    /// A shadow host counts as styled: the cascade inherits through the assigned slot
    /// (<c>NativeCssQuery.InheritanceParent</c>), whose ancestors are in the shadow tree and on no
    /// <see cref="Node.ParentNode"/> chain from the slotted element.
    /// </remarks>
    internal static bool HasAncestorStyleAttribute(Element element)
    {
        for (var node = element.ParentNode; node is not null; node = node.ParentNode ?? (node as ShadowRoot)?.Host)
        {
            if (node is Element ancestor && (ancestor.AttachedShadowRoot is not null || HasStyleAttribute(ancestor)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Zero-allocation visibility verdict for a document with only the UA stylesheet
    /// (<see cref="NativeCssBrowserDefaults"/>), no inline <c>style</c> on <paramref name="element"/> or
    /// its ancestors, and no shadow host among those ancestors. Mirrors every <c>display: none</c> rule in
    /// <see cref="NativeCssBrowserDefaults"/>.
    /// </summary>
    internal AxIgnoredReason UserAgentReasonFor(Element element, bool ariaHiddenCounts)
    {
        _cascadeAnswered = true;
        var hasAttrs = element.AttributeCount > 0;
        var hasHidden = false;
        var isHtml = element.NamespaceUri == Namespaces.Html;

        if (hasAttrs)
        {
            var hidden = Attribute(element, "hidden");
            if (hidden is not null)
            {
                if (IsUntilFound(hidden))
                {
                    return AxIgnoredReason.Hidden;
                }

                hasHidden = true;
            }

            if (ariaHiddenCounts
                && string.Equals(Attribute(element, "aria-hidden"), "true", StringComparison.OrdinalIgnoreCase))
            {
                return AxIgnoredReason.AriaHiddenElement;
            }

            if (hasHidden && isHtml)
            {
                return AxIgnoredReason.Hidden;
            }
        }

        if (!isHtml)
        {
            return AxIgnoredReason.None;
        }

        switch (element.LocalName)
        {
            case "head":
            case "base":
            case "basefont":
            case "link":
            case "meta":
            case "title":
            case "style":
            case "script":
            case "template":
            case "area":
            case "datalist":
            case "param":
            case "source":
            case "track":
            case "noframes":
            case "rp":
                return AxIgnoredReason.NotRendered;
            case "input":
                if (hasAttrs && string.Equals(Attribute(element, "type"), "hidden", StringComparison.OrdinalIgnoreCase))
                {
                    return AxIgnoredReason.NotRendered;
                }

                break;
            case "dialog":
                if ((!hasAttrs || !element.HasAttribute("open")) && !HtmlPopoverState.IsShowing(element))
                {
                    return AxIgnoredReason.NotRendered;
                }

                break;
        }

        if (hasAttrs && element.HasAttribute("popover")
            && !HtmlPopoverState.IsShowing(element)
            && !(element.LocalName == "dialog" && element.HasAttribute("open")))
        {
            return AxIgnoredReason.NotRendered;
        }

        return AxIgnoredReason.None;
    }

    private AxIgnoredReason ReasonFor(Element element, bool ariaHiddenCounts, CssCascade.Traversal? traversal)
    {
        if (_useComputedStyle && _cascadeAvailable
            && traversal is not null
            && traversal.CanUseUserAgentVisibilityFastPath(element.OwnerDocument)
            && !HasStyleAttribute(element)
            && !HasAncestorStyleAttribute(element))
        {
            return UserAgentReasonFor(element, ariaHiddenCounts);
        }

        // HTML §15.3.1: the hidden attribute is the UA sheet's [hidden] { display: none }, which an author rule
        // overrides (a search box shown while the page loads with display: block !important). The cascade
        // decides when it can answer; an inline-only read cannot see that rule, and hidden=until-found is
        // content-visibility: hidden, which the cascade does not compute, so those keep the attribute's word.
        var hidden = Attribute(element, "hidden");
        if (hidden is not null && (!CascadeAvailable || IsUntilFound(hidden)))
        {
            return AxIgnoredReason.Hidden;
        }

        if (ariaHiddenCounts && string.Equals(Attribute(element, "aria-hidden"), "true", StringComparison.OrdinalIgnoreCase))
        {
            return AxIgnoredReason.AriaHiddenElement;
        }

        var (display, visibility) = Style(element, traversal);

        if (hidden is not null && (string.Equals(display, "none", StringComparison.OrdinalIgnoreCase) || !CascadeAvailable))
        {
            // Its own display: none, or a cascade that stopped answering on this very element.
            return AxIgnoredReason.Hidden;
        }

        if (string.Equals(display, "none", StringComparison.OrdinalIgnoreCase))
        {
            return AxIgnoredReason.NotRendered;
        }

        if (string.Equals(visibility, "hidden", StringComparison.OrdinalIgnoreCase)
            || string.Equals(visibility, "collapse", StringComparison.OrdinalIgnoreCase))
        {
            return AxIgnoredReason.NotVisible;
        }

        return AxIgnoredReason.None;
    }

    private static bool IsUntilFound(string hidden)
        => string.Equals(hidden.Trim(), "until-found", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Reads the element's <c>display</c> and <c>visibility</c>, from the cascade when it is available and
    /// from the <c>style</c> content attribute when it is not.
    /// </summary>
    internal (string? Display, string? Visibility) Style(Element element, CssCascade.Traversal? traversal = null)
    {
        if (_useComputedStyle && _cascadeAvailable)
        {
            _work?.Check();
            if (ComputedOf(element, traversal) is { } computed
                && Dom.Views.CssCascade.ValueOf(computed, "display") is { } display
                && Dom.Views.CssCascade.ValueOf(computed, "visibility") is { } visibility)
            {
                _work?.Check();
                _cascadeAnswered = true;
                return (display, visibility);
            }

            Latch();
        }

        _work?.Check();
        return InlineStyle(element);
    }

    /// <summary>
    /// Reads only the element's computed <c>display</c> when the cascade is active (ancestors do not need
    /// <c>visibility</c> because computed <c>visibility</c> is already inherited onto the descendant).
    /// </summary>
    internal string? DisplayOnly(Element element, CssCascade.Traversal? traversal)
    {
        if (_useComputedStyle && _cascadeAvailable && traversal is not null)
        {
            if (traversal.CanUseUserAgentVisibilityFastPath(element.OwnerDocument)
                && element.ParentNode is not Document
                && !HasStyleAttribute(element)
                && !HasAncestorStyleAttribute(element)
                && (element.AttributeCount == 0 || !element.HasAttribute("popover")))
            {
                _work?.Check();
                _cascadeAnswered = true;
                return UserAgentDisplayFor(element);
            }

            _work?.Check();
            if (traversal.Of(element) is { } computed
                && Dom.Views.CssCascade.ValueOf(computed, "display") is { } display)
            {
                _work?.Check();
                _cascadeAnswered = true;
                return display;
            }

            Latch();
        }

        return InlineStyle(element).Display;
    }

    private string UserAgentDisplayFor(Element element)
    {
        if (element.NamespaceUri != Namespaces.Html)
        {
            return "inline";
        }

        if (element.AttributeCount > 0)
        {
            var hidden = Attribute(element, "hidden");
            if (hidden is not null && !string.Equals(hidden, "until-found", StringComparison.OrdinalIgnoreCase))
            {
                return "none";
            }
        }

        return element.LocalName switch
        {
            "head" or "base" or "basefont" or "link" or "meta" or "title" or "style" or "script"
                or "template" or "area" or "datalist" or "param" or "source" or "track" or "noframes" or "rp" => "none",
            "input" when element.AttributeCount > 0 && string.Equals(Attribute(element, "type"), "hidden", StringComparison.OrdinalIgnoreCase) => "none",
            "dialog" when (element.AttributeCount == 0 || !element.HasAttribute("open")) && !HtmlPopoverState.IsShowing(element) => "none",
            "button" or "input" or "select" or "textarea" => "inline-block",
            // HtmlDisplay calls these blocks; the UA sheet declares neither, so the cascade says inline.
            "option" or "optgroup" => "inline",
            "slot" => "contents",
            "ruby" => "ruby",
            "rt" => "ruby-text",
            _ => HtmlDisplay.DefaultFor(element),
        };
    }

    /// <summary>
    /// Reads the element's computed <c>white-space-collapse</c>, or <see langword="null"/> when the cascade cannot
    /// answer.
    /// </summary>
    internal string? WhiteSpaceCollapse(Element element, CssCascade.Traversal? traversal = null)
    {
        if (!_useComputedStyle || !_cascadeAvailable)
        {
            return null;
        }

        _work?.Check();
        if (ComputedOf(element, traversal) is { } computed
            && Dom.Views.CssCascade.ValueOf(computed, "white-space-collapse") is { } whiteSpace)
        {
            _work?.Check();
            _cascadeAnswered = true;
            if (whiteSpace.Length != 0) return whiteSpace;
            // The renderless declaration store retains white-space as text, not a typed shorthand.
            return Dom.Views.CssCascade.ValueOf(computed, "white-space") switch
            {
                "pre" or "pre-wrap" or "break-spaces" => "preserve",
                "pre-line" => "preserve-breaks",
                _ => "collapse"
            };
        }

        Latch();
        _work?.Check();
        return null;
    }

    /// <summary>
    /// Stops querying the shared cascade only when it has never answered.
    /// </summary>
    /// <remarks>
    /// Once a cascade has answered, a later element-specific refusal must not disable visibility rules
    /// for the rest of the walk. Only an unavailable cascade may switch the entire query to inline fallback.
    /// </remarks>
    private void Latch()
    {
        if (!_cascadeAnswered)
        {
            _cascadeAvailable = false;
        }
    }

    private string? Attribute(Element element, string name)
        => _work is null ? element.GetAttribute(name) : _work.Attribute(element, name);

    private (string? Display, string? Visibility) InlineStyle(Element element)
    {
        var style = Attribute(element, "style");
        if (string.IsNullOrEmpty(style))
        {
            return (null, null);
        }

        // Charge the captured input to the host read budget; native parsing also polls below.
        if (_work is not null)
        {
            for (var i = 0; i < style.Length; i++) _work.Step();
        }
        // Inline-only extraction uses the same declaration filtering/importance as the cascade.
        var token = _work?.Token ?? default;
        var work = new CssValueWork(token, () => _work?.Check());
        var block = CssDeclarationBlock.Parse(style, CssDeclarationContext.Style, null, work, token);
        var display = block.ResolveProperty("display", work)?.Value;
        if (string.Equals(display, "contents", StringComparison.OrdinalIgnoreCase) && !NativeCssQuery.SupportsDisplayContents(element))
        {
            display = "none";
        }

        var visibility = block.ResolveProperty("visibility", work)?.Value;
        _work?.Check();
        return (display, visibility);
    }
}
