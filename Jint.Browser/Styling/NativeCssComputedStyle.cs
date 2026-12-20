using Jint.HtmlParser;
using Jint.HtmlParser.Css.Selectors;

namespace Jint.Browser.Styling;

// A read-only view for one synchronous Browser query. A live script wrapper creates a fresh
// query on each read; traversal callers share this view only while its snapshots are current.
internal sealed partial class NativeCssComputedStyle(NativeCssQuery query, Element element, SelectorMatchWork matching, Action? witness = null)
{
    private SelectorMatchWork _matching = matching;
    internal Jint.HtmlParser.Css.Values.CssValueWork Work => query.Work;
    internal void VerifyRead()
    {
        _matching.VerifyRead();
        query.Verify();
        witness?.Invoke();
    }
    internal Element Element { get; } = element;
    // Set when this view answers for a pseudo-element of Element (its originating element) rather than Element.
    internal SelectorPseudoElement? Pseudo { get; init; }
    internal string GetPropertyValue(string name) => query.GetProperty(Element, Pseudo, name, ref _matching).Text;
    internal string GetNormalizedPropertyValue(string name) => query.GetNormalizedProperty(Element, Pseudo, name, ref _matching).Text;
    internal NativeCssProperty GetProperty(string name) => query.GetProperty(Element, Pseudo, name, ref _matching);
    internal NativeCssProperty GetNormalizedProperty(string name) => query.GetNormalizedProperty(Element, Pseudo, name, ref _matching);
    internal bool HasPropertyInput(string name) => query.HasPropertyInput(Element, Pseudo, name, ref _matching);
    // Which of two winning declarations of this element the cascade orders first (NativeCssQuery.CompareWinners).
    internal int CompareWinners(NativeCssProperty left, NativeCssProperty right) => query.CompareWinners(left, right);
    internal NativeCssComputedStyle For(Element target)
    {
        var view = new NativeCssComputedStyle(query, target, _matching, witness);
        CopyBrowserReadContext(view);
        return view;
    }
    partial void CopyBrowserReadContext(NativeCssComputedStyle view);
    // The view a value inherits from: a pseudo-element's originating element, else the cascade's inheritance parent.
    internal NativeCssComputedStyle? InheritanceParent() =>
        Pseudo is not null ? For(Element) : query.InheritanceParent(Element) is { } parent ? For(parent) : null;
    internal string GetPropertyPriority(string name)
    {
        query.GetProperty(Element, Pseudo, name, ref _matching);
        return "";
    }
    // CSSOM's computed flag makes cssText empty, even though individual values are readable.
    internal string CssText
    {
        get
        {
            _matching.VerifyRead();
            return "";
        }
    }
    internal int Length => Enumerate().Count;
    internal string this[int index]
    {
        get
        {
            var properties = Enumerate();
            return (uint) index < (uint) properties.Count ? properties[index].Name : "";
        }
    }
    internal IReadOnlyList<NativeCssProperty> Enumerate() => query.Enumerate(Element, Pseudo, ref _matching);
    internal IReadOnlyList<Jint.HtmlParser.Css.Model.CssStyleRule> MatchedRules() =>
        query.MatchedRules(Element, Pseudo, ref _matching);
}
