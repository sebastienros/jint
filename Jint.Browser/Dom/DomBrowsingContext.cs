using System.Runtime.CompilerServices;
using Jint.HtmlParser;

namespace Jint.Browser.Dom;

/// <summary>Browser-owned association between a browsing context and its active native document.</summary>
/// <remarks>
/// HTML §7.3: a DOMParser result or a manufactured document has no browsing context. The
/// native DOM therefore carries no context field. This table is populated only when the page
/// runtime commits a document or creates a child context, and retains the previous document's
/// association without treating that document as active after replacement.
/// </remarks>
internal sealed class DomBrowsingContext : IDisposable
{
    private static readonly ConditionalWeakTable<Element, DomBrowsingContext> Frames = new();

    internal DomBrowsingContext(Document document, DomBrowsingContext? parent = null, Element? frameElement = null)
    {
        Parent = parent;
        FrameElement = frameElement;
        if (frameElement is not null)
        {
            Frames.Add(frameElement, this);
            (parent!._children ??= []).Add(this);
            Name = frameElement.GetAttribute("name") ?? "";
        }
        Activate(document);
    }

    internal Document? Active { get; private set; }

    internal DomBrowsingContext? Parent { get; }

    internal Element? FrameElement { get; }

    // Of the active document. Those of a document that was replaced are gone with it.
    private List<DomBrowsingContext>? _children;

    // The frames of the active document that have no context, because BrowserOptions.MaxFrameDocuments was reached.
    private HashSet<Element>? _refusedFrames;

    // The answer for the last name that several frames had. The children of a node are a linked list, so a comparison of two
    // places in the tree walks them as well. Good until the document changes, or a frame of it gets a context or a name.
    private (string Name, ulong Stamp, Element Frame)? _firstOfSeveral;

    /// <summary>
    /// The <a href="https://html.spec.whatwg.org/multipage/document-sequences.html#nav-target">target name</a> of a frame's
    /// navigable. The <c>name</c> attribute gives it once, when the frame gets its context, and <c>window.name</c> changes it.
    /// It outlives a navigation, also one to another origin: HTML clears the name of a top-level window only. The page's own
    /// name is on its window handle.
    /// </summary>
    internal string Name
    {
        get;
        set
        {
            field = value;
            Parent?._firstOfSeveral = null;
        }
    } = "";

    /// <summary>
    /// The first frame of <paramref name="document"/>, in tree order, whose navigable has the target name. One that got no
    /// navigable for the limit of the host has its <c>name</c> attribute instead: a page finds its element by it, and a link
    /// or a form to it opens no other page.
    /// </summary>
    internal static Element? FindFrame(DomRealm realm, Document document, string name)
    {
        if (Of(document) is not { } context) return null;
        var stamp = document.MutationStamp;
        if (context._firstOfSeveral is { } kept && kept.Stamp == stamp && kept.Name == name) return kept.Frame;

        Element? only = null;
        HashSet<Element>? several = null;

        // Script reads names that no frame has in a loop, so many frames ask the constraints. An ordinary page needs no object.
        var work = (context._children?.Count ?? 0) + (context._refusedFrames?.Count ?? 0) < 256
            ? null
            : new DomReadWork(realm.NativeReadCheckpoint, realm.CancellationToken);
        if (context._children is { } children)
        {
            foreach (var child in children)
            {
                work?.Step();
                if (child.Name == name) Add(child.FrameElement!);
            }
        }
        if (context._refusedFrames is { } refused)
        {
            foreach (var frame in refused)
            {
                work?.Step();
                if (frame.GetAttribute("name") == name) Add(frame);
            }
        }
        if (several is null) return only;

        // A change during the walk ends it with an exception, so the answer belongs to the stamp.
        foreach (var element in NodeTraversal.DescendantElements(document, realm.NativeCheckpoint, realm.CancellationToken))
        {
            if (!DomFrameMembers.IsFrame(element) || !several.Contains(element)) continue;
            context._firstOfSeveral = (name, stamp, element);
            return element;
        }
        return null;

        void Add(Element frame)
        {
            if (!IsInTreeOf(realm, document, frame)) return;
            if (only is null) only = frame;
            else (several ??= [only]).Add(frame);
        }
    }

    /// <summary>
    /// Whether a frame is in the tree of the document itself. One in a shadow tree has no name that the window knows:
    /// https://html.spec.whatwg.org/multipage/document-sequences.html#document-tree-child-navigables.
    /// </summary>
    internal static bool IsInTreeOf(DomRealm realm, Document document, Element frame) => ReferenceEquals(
        ShadowTree.GetRoot(frame, composed: false, realm.NativeReadCheckpoint, realm.CancellationToken), document);

    /// <summary>
    /// The frames of the active document that have a context, also those in its shadow trees, in the order in which they got it.
    /// A copy, because a listener can remove one.
    /// </summary>
    internal Element[] ChildFrames() => _children is null ? [] : Array.ConvertAll(_children.ToArray(), static child => child.FrameElement!);

    /// <summary>Keeps a frame of the active document that gets no context.</summary>
    internal void AddRefusedFrame(Element frame)
    {
        (_refusedFrames ??= []).Add(frame);
        _firstOfSeveral = null;
    }

    /// <summary>Forgets a frame that leaves the active document.</summary>
    internal void RemoveRefusedFrame(Element frame)
    {
        if (_refusedFrames?.Remove(frame) == true) _firstOfSeveral = null;
    }

    internal void Activate(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document._browserBrowsingContext is DomBrowsingContext existing && !ReferenceEquals(existing, this))
        {
            throw new ArgumentException("The document is associated with another browsing context.", nameof(document));
        }
        if (!ReferenceEquals(Active, document))
        {
            _children = null;
            _refusedFrames = null;
            _firstOfSeveral = null;
        }
        document._browserBrowsingContext = this;
        Active = document;
    }

    /// <summary>The context whose active document is the supplied document, or null for an inert document.</summary>
    internal static DomBrowsingContext? Of(Document? document)
        => document is not null && document._browserBrowsingContext is DomBrowsingContext context && ReferenceEquals(context.Active, document)
            ? context
            : null;

    internal static DomBrowsingContext? OfFrame(Element frame)
        => Frames.TryGetValue(frame, out var context) ? context : null;

    public void Dispose()
    {
        if (Active is { } document) document.PendingRangeChanges = null;
        Active = null;
        if (FrameElement is not null)
        {
            Frames.Remove(FrameElement);
            Parent!._children?.Remove(this);
            Parent._firstOfSeveral = null;
        }
    }
}
