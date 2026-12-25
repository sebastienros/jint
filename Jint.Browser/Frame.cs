using Jint.HtmlParser;
using Jint.Browser.Dom;
using Jint.Browser.Runtime;

namespace Jint.Browser;

/// <summary>
/// One browsing context of a page: its URL, its name, and the frames nested inside it.
/// </summary>
/// <remarks>
/// <para>
/// A child frame has a <b>document</b> — its <c>src</c> is fetched over the page's own network position and
/// parsed, so <c>contentDocument</c> answers it and <c>load</c> arrives at the element — and a <b>window</b> with
/// a realm of its own (<c>Runtime/FrameWindows</c>). Scripts of a frame of the page's origin run in that realm. A
/// frame of another origin, or one with a <c>sandbox</c> attribute, runs none; <see cref="IsScripted"/> says which.
/// </para>
/// <para>
/// A frame is a snapshot taken when the document finished loading, not a live view: a frame added by script
/// afterwards is not in this tree.
/// </para>
/// </remarks>
public sealed class Frame
{
    private Frame(Page page, Frame? parent, string url, string name, bool isScripted, IReadOnlyList<Frame> frames)
    {
        Page = page;
        Parent = parent;
        Url = url;
        Name = name;
        IsScripted = isScripted;
        Frames = frames;
    }

    /// <summary>The page this frame belongs to.</summary>
    public Page Page { get; }

    /// <summary>The frame this one is nested in, or <c>null</c> for a page's main frame.</summary>
    public Frame? Parent { get; }

    /// <summary>The frame's URL: the document's for a main frame, the element's <c>src</c> for a child.</summary>
    public string Url { get; }

    /// <summary>The frame's <c>name</c> attribute, or the empty string.</summary>
    public string Name { get; }

    /// <summary>The frames nested directly inside this one; empty for a child frame.</summary>
    /// <remarks>
    /// Every frame element in a document is a direct child browsing context of it, however deeply the element
    /// is nested in the markup, so this really is one level of the tree. A child frame's own frames are in its
    /// own document, which <i>is</i> loaded now — this list does not descend into one, because a
    /// <see cref="Frame"/> is a snapshot of what the page's document declares rather than a walk of every
    /// document the load produced.
    /// </remarks>
    public IReadOnlyList<Frame> Frames { get; }

    /// <summary>Whether scripts of this frame's document may run.</summary>
    /// <remarks>
    /// They may in the main frame, and in a child frame of the page's origin whose element has no <c>sandbox</c>
    /// attribute. The document of any other child frame is parsed and its style sheets load, but its scripts are
    /// skipped. When a client of the DevTools protocol has switched scripts off
    /// (<c>Emulation.setScriptExecutionDisabled</c>), no frame runs any.
    /// </remarks>
    public bool IsScripted { get; }

    internal static Frame Detached(Page page, bool isScripted = true) => new(page, parent: null, "about:blank", "", isScripted, []);

    internal static Frame Build(Page page, PageRuntime runtime, Document document, string url)
    {
        // The list is handed to the main frame before it is filled, because a child needs the parent it is
        // being added to. Nothing outside this method sees either until both are complete.
        var children = new List<Frame>();
        var main = new Frame(page, parent: null, url, "", runtime.ScriptingEnabled, children);

        foreach (var element in NodeTraversal.DescendantElements(document, runtime.Engine.Constraints.Check, runtime.Dom.CancellationToken))
        {
            if (element is not { NamespaceUri: Namespaces.Html, LocalName: "iframe" or "frame" }) continue;
            var work = new DomReadWork(runtime.Dom.NativeReadCheckpoint, runtime.Dom.CancellationToken);
            var source = work.Attribute(element, "src");
            var name = work.Attribute(element, "name");
            work.Check();

            var scripted = runtime.ScriptingEnabled
                && DomBrowsingContext.OfFrame(element)?.Active is { } content
                && FrameWindows.CanRunScripts(runtime, content);
            children.Add(new Frame(page, main, source ?? "about:blank", name ?? "", scripted, []));
        }

        return main;
    }
}
