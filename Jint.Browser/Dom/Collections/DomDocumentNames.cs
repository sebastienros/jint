using Jint.HtmlParser;
using Jint.Native;

namespace Jint.Browser.Dom.Collections;

/// <summary>
/// The named getter of <c>Document</c>, which is what makes <c>&lt;form name=login&gt;</c> reach script as
/// <c>document.login</c>: https://html.spec.whatwg.org/multipage/dom.html#dom-document-nameditem.
/// </summary>
internal static class DomDocumentNames
{
    private static readonly DomNamedElements Elements = new Rule();

    /// <summary>
    /// The window of the one frame that has the name, the one other element that has it, or the collection of those that
    /// share it.
    /// </summary>
    internal static bool TryGet(DomRealm realm, Document document, string name, out JsValue value)
    {
        value = JsValue.Undefined;
        if (IsAbsent(realm, document, name) || !Elements.TryFind(realm, document, name, out var first, out var isShared))
        {
            return false;
        }

        if (isShared)
        {
            value = realm.WrapCollection(Elements.SharedList(realm, document, name));
            return true;
        }

        if (first.LocalName == "iframe")
        {
            value = DomFrameMembers.ContentWindow(realm, first);
            // A frame of another origin shows script no window here, and one without a document has none.
            if (!value.IsNull()) return true;
        }

        value = realm.WrapNode(first);
        return true;
    }

    internal static bool Contains(DomRealm realm, Document document, string name)
        => !IsAbsent(realm, document, name) && Elements.TryFind(realm, document, name, out _, out _);

    /// <summary>
    /// The supported property names: in tree order, the <c>id</c> of an element before its <c>name</c>, without repeats.
    /// </summary>
    internal static IReadOnlyList<string> Supported(DomRealm realm, Document document)
    {
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in Elements.NamesInUse(document, new DomReadWork(realm.NativeReadCheckpoint, realm.CancellationToken)))
        {
            if (seen.Add(name)) names.Add(name);
        }

        return names;
    }

    /// <summary>
    /// Whether no element gives the document the name, and none that can name a window has it in its <c>name</c>. A read of an
    /// inherited member of the document that no cache answers asks for its name first, so this needs no walk.
    /// <see cref="HtmlSupportedNames"/> says why the answer cannot go stale.
    /// </summary>
    internal static bool IsAbsent(DomRealm realm, Document document, string name)
    {
        var names = HtmlSupportedNames.For(document);
        if (names is null)
        {
            HtmlSupportedNames.Build(document, realm.NativeReadCheckpoint, realm.CancellationToken);
            names = HtmlSupportedNames.For(document);
        }

        return names is not null && !names.MayContain(name);
    }

    /// <summary>https://html.spec.whatwg.org/multipage/dom.html#dom-document-nameditem-filter</summary>
    private sealed class Rule : DomNamedElements
    {
        protected override bool CanGiveName(Element element) => HtmlSupportedNames.CanNameDocument(element);

        protected override void GetNames(Element element, out string? id, out string? name)
            => HtmlSupportedNames.GetDocumentNames(element, out id, out name);
    }
}
