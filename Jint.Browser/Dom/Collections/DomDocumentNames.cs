using System.Runtime.CompilerServices;
using Jint.HtmlParser;
using Jint.Native;

namespace Jint.Browser.Dom.Collections;

/// <summary>
/// The named getter of <c>Document</c>, which is what makes <c>&lt;form name=login&gt;</c> reach script as
/// <c>document.login</c>: https://html.spec.whatwg.org/multipage/dom.html#dom-document-nameditem.
/// </summary>
internal static class DomDocumentNames
{
    private static readonly ConditionalWeakTable<Document, Kept> KeptOf = new();

    /// <summary>
    /// The window of the one frame that has the name, the one other element that has it, or the collection of those that
    /// share it.
    /// </summary>
    internal static bool TryGet(DomRealm realm, Document document, string name, out JsValue value)
    {
        value = JsValue.Undefined;
        if (IsAbsent(realm, document, name) || !TryFind(realm, document, name, out var first, out var isShared))
        {
            return false;
        }

        if (isShared)
        {
            value = realm.WrapCollection(SharedList(realm, document, name));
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
        => !IsAbsent(realm, document, name) && TryFind(realm, document, name, out _, out _);

    /// <summary>
    /// The supported property names: in tree order, the <c>id</c> of an element before its <c>name</c>, without repeats.
    /// </summary>
    internal static IReadOnlyList<string> Supported(DomRealm realm, Document document)
    {
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in NamesInUse(document, new DomReadWork(realm.NativeReadCheckpoint, realm.CancellationToken)))
        {
            if (seen.Add(name)) names.Add(name);
        }

        return names;
    }

    // A read of an inherited member of the document that no cache answers asks for its name first, so a name that no element
    // gives is answered without a walk. HtmlSupportedNames says why that cannot go stale.
    private static bool IsAbsent(DomRealm realm, Document document, string name)
    {
        var names = HtmlSupportedNames.For(document);
        if (names is null)
        {
            HtmlSupportedNames.Build(document, realm.NativeReadCheckpoint, realm.CancellationToken);
            names = HtmlSupportedNames.For(document);
        }

        return names is not null && !names.MayContain(name);
    }

    private static bool TryFind(DomRealm realm, Document document, string name,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Element? first, out bool isShared)
    {
        var kept = KeptOf.GetValue(document, static _ => new());
        var stamp = document.MutationStamp;
        if (kept.Stamp == stamp && kept.Name == name)
        {
            isShared = kept.IsShared;
            return kept.First.TryGetTarget(out first);
        }

        using var matches = Named(document, name).Read(realm).GetEnumerator();
        first = matches.MoveNext() ? matches.Current : null;
        isShared = first is not null && matches.MoveNext();

        // A change during the walk ends it with an exception, so the answer belongs to the stamp.
        kept.Name = name;
        kept.Stamp = stamp;
        kept.First.SetTarget(first);
        kept.IsShared = isShared;
        return first is not null;
    }

    private static DomLiveHtmlCollection SharedList(DomRealm realm, Document document, string name)
    {
        var lists = KeptOf.GetValue(document, static _ => new()).SharedLists;
        if (lists.TryGet(name, out var list)) return list;
        list = Named(document, name);
        lists.Add(name, list, NamesInUse(document, new DomReadWork(realm.NativeReadCheckpoint, realm.CancellationToken)));
        return list;
    }

    private static DomLiveHtmlCollection Named(Document document, string name) => new(document, new NamedElementFilter(name));

    private static IEnumerable<string> NamesInUse(Document document, DomReadWork work)
    {
        work.Check();
        foreach (var element in NodeTraversal.DescendantElements(document, work.Check, work.Token))
        {
            work.Step();
            if (!HtmlSupportedNames.CanNameDocument(element)) continue;
            HtmlSupportedNames.GetDocumentNames(element, out var id, out var name);
            work.Account(element.AttributeCount + (id?.Length ?? 0) + (name?.Length ?? 0));
            if (id is not null) yield return id;
            if (name is not null && name != id) yield return name;
        }
        work.Check();
    }

    /// <summary>
    /// The lists of a document, and its last answer for a name that needed a walk, which is good until the document changes.
    /// </summary>
    private sealed class Kept
    {
        internal readonly DomSharedLists<string, DomLiveHtmlCollection> SharedLists = new();
        internal string? Name;
        internal ulong Stamp;
        // Without a target when no element has the name. Weak, so that an element that left can be collected.
        internal readonly WeakReference<Element?> First = new(null);
        internal bool IsShared;
    }

    private sealed class NamedElementFilter(string name) : DomElementFilter
    {
        internal override bool Matches(Element element)
        {
            HtmlSupportedNames.GetDocumentNames(element, out var id, out var own);
            return own == name || id == name;
        }

        internal override bool Matches(Element element, DomReadWork work)
        {
            if (!HtmlSupportedNames.CanNameDocument(element)) return false;
            work.Account(element.AttributeCount + name.Length);
            return Matches(element);
        }
    }
}
