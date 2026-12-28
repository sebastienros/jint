using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Jint.HtmlParser;

namespace Jint.Browser.Dom.Collections;

/// <summary>
/// The elements of a document that have a name, by one rule of what names an element. It keeps the last answer, and the live
/// collection of each name that several elements share, so that script gets the same collection each time.
/// </summary>
internal abstract class DomNamedElements
{
    private readonly ConditionalWeakTable<Document, Kept> _keptOf = new();

    /// <summary>The names that an element gives, each null when it gives none.</summary>
    protected abstract void GetNames(Element element, out string? id, out string? name);

    /// <summary>Whether an element of this kind can give a name, asked before its attributes are read.</summary>
    protected virtual bool CanGiveName(Element element) => true;

    /// <summary>Finds the first element that has the name, in tree order, and whether it shares it.</summary>
    internal bool TryFind(DomRealm realm, Document document, string name, [NotNullWhen(true)] out Element? first, out bool isShared)
    {
        var kept = _keptOf.GetValue(document, static _ => new());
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

    /// <summary>The live collection of the elements that share a name.</summary>
    internal DomLiveHtmlCollection SharedList(DomRealm realm, Document document, string name)
    {
        var lists = _keptOf.GetValue(document, static _ => new()).SharedLists;
        if (lists.TryGet(name, out var list)) return list;
        list = Named(document, name);
        lists.Add(name, list, NamesInUse(document, new DomReadWork(realm.NativeReadCheckpoint, realm.CancellationToken)));
        return list;
    }

    /// <summary>The names in tree order, the <c>id</c> of an element before its <c>name</c>, once for each element.</summary>
    internal IEnumerable<string> NamesInUse(Document document, DomReadWork work)
    {
        work.Check();
        foreach (var element in NodeTraversal.DescendantElements(document, work.Check, work.Token))
        {
            work.Step();
            if (!CanGiveName(element)) continue;
            GetNames(element, out var id, out var name);
            work.Account(element.AttributeCount + (id?.Length ?? 0) + (name?.Length ?? 0));
            if (id is not null) yield return id;
            if (name is not null && name != id) yield return name;
        }
        work.Check();
    }

    private DomLiveHtmlCollection Named(Document document, string name) => new(document, new NamedElementFilter(this, name));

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

    private sealed class NamedElementFilter(DomNamedElements rule, string name) : DomElementFilter
    {
        internal override bool Matches(Element element)
        {
            rule.GetNames(element, out var id, out var own);
            return own == name || id == name;
        }

        internal override bool Matches(Element element, DomReadWork work)
        {
            if (!rule.CanGiveName(element)) return false;
            work.Account(element.AttributeCount + name.Length);
            return Matches(element);
        }
    }
}
