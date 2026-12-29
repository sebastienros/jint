using Jint.HtmlParser;
using Jint.HtmlParser.Css.Selectors;

namespace Jint.Browser.Dom;

internal static class DomDocumentReads
{
    internal static Element? ById(DomRealm realm, Node root, string id)
    {
        if (id.Length == 0) return null;
        var work = MatchWork(realm, root);
        return NativeIdIndex.Find(root, id, ref work);
    }

    /// <summary>
    /// Whether at most one descendant of <paramref name="root"/> has the <c>id</c>: that one, or null.
    /// </summary>
    internal static bool TryFindOnly(DomRealm realm, Node root, string id, out Element? element)
    {
        var work = MatchWork(realm, root);
        return NativeIdIndex.TryFindOnly(root, id, ref work, out element);
    }

    private static SelectorMatchWork MatchWork(DomRealm realm, Node root)
        => new(root, realm.CancellationToken, () => realm.NativeReadCheckpoint(256));

    // Page and protocol consumers use the same actual title algorithm as the binding.
    internal static string Title(DomRealm realm, Document? document)
        => document is null ? "" : DomTitleMembers.Get(realm, document);
}
