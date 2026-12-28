#nullable enable

using System.Runtime.CompilerServices;
using Jint.Browser.Accessibility;
using Jint.Browser.Dom;
using Jint.Browser.Dom.Collections;
using Jint.Browser.Runtime;
using Jint.HtmlParser;
using Jint.Native.Object;

namespace Jint.Tests.Browser.Dom;

/// <summary>
/// The promises a node's view slot makes: a view lives on the node and holds no engine; its wrapper lives on
/// the view only when the engine owns its nodes; a wrapper another engine stored is never returned; and
/// disposing the engine lets go of what it stored where a host-retained document can still reach it.
/// </summary>
/// <remarks>
/// <see cref="NodeViewIdentityTests"/> holds what a script observes and <see cref="NodeViewTableCostTests"/>
/// that no table is used; these are the rows that need the internals to say where the objects are.
/// </remarks>
[NonParallelizable]
public sealed class NodeViewSlotTests
{
    private const string Html = "<div id=a class='x y'>text<i></i></div><div id=b></div><div id=c></div>";

    private const string ReadViews = """
        (() => {
          const e = document.getElementById('a');
          return [e.childNodes, e.children, e.attributes, e.classList].length;
        })()
        """;

    [Test]
    public async Task APageRuntimeKeepsEachWrapperOnItsViewAndNothingIsAllocatedUntilAViewIsAsked()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Html);
        (await page.RunOnLoopAsync(engine =>
        {
            var bad = new List<string>();
            var document = PageRuntime.Find(engine)!.Document!;
            var element = ContentDom.ElementById(document, "a")!;
            if (!DomRealm.Of(engine).CanUseNodeHostSlots) bad.Add("a page runtime owns its nodes");
            if (element.BrowserViews is not null) bad.Add("a parsed node has no bundle before a view is asked");

            var nodes = engine.Evaluate("document.getElementById('a').childNodes");
            var kids = engine.Evaluate("document.getElementById('a').children");
            var attrs = engine.Evaluate("document.getElementById('a').attributes");
            var classes = engine.Evaluate("document.getElementById('a').classList");
            if (DomNodeViews.Existing(element) is not { } views)
            {
                bad.Add("no bundle after the views were read");
            }
            else
            {
                if (!ReferenceEquals(Slot(views.ChildNodes), nodes.AsObject())) bad.Add("childNodes wrapper not on its view");
                if (!ReferenceEquals(Slot(views.Children), kids.AsObject())) bad.Add("children wrapper not on its view");
                if (!ReferenceEquals(Slot(views.Attributes), attrs.AsObject())) bad.Add("attributes wrapper not on its view");
                if (!ReferenceEquals(Slot(views.ClassList), classes.AsObject())) bad.Add("classList wrapper not on its view");
                if (!ReferenceEquals(views.ChildNodes, DomChildNodeList.Of(element))) bad.Add("childNodes view not stable");
                if (!ReferenceEquals(views.ClassList, DomAttributeTokenList.Of(element, "class"))) bad.Add("classList view not stable");
            }

            if (element.ExistingChildCursor is null) bad.Add("childNodes has no native cursor");
            if (ContentDom.ElementById(document, "b")!.BrowserViews is not null) bad.Add("a view read on one node allocated on another");
            return string.Join(", ", bad);
        })).Should().BeEmpty();
    }

    [Test]
    public void StandaloneBindingsKeepTheViewOnTheNodeAndTheWrapperInTheirOwnTable()
    {
        using var fixture = DomTestFixture.Create(Html);
        fixture.Number(ReadViews).Should().Be(4);
        var element = ContentDom.ElementById(fixture.Document, "a")!;

        DomRealm.Of(fixture.Engine).CanUseNodeHostSlots.Should().BeFalse();
        var views = DomNodeViews.Existing(element)!;
        views.Should().NotBeNull();
        views.ChildNodes.Should().BeSameAs(DomChildNodeList.Of(element));
        views.Children.Should().BeSameAs(DomChildHtmlCollection.Of(element));
        views.Attributes.Should().BeSameAs(DomNamedNodeMap.Of(element));
        views.ClassList.Should().BeSameAs(DomAttributeTokenList.Of(element, "class"));
        foreach (var view in new IDomWrapperSlot?[] { views.ChildNodes, views.Children, views.Attributes, views.ClassList })
        {
            view!.Wrapper.Should().BeNull("a standalone engine must not be reachable from a native node it does not own");
        }

        fixture.Bool("document.getElementById('a').childNodes === document.getElementById('a').childNodes").Should().BeTrue();
    }

    /// <summary>
    /// A wrapper holds its engine, so the engine that did not store it must neither return it nor overwrite it.
    /// The node is the same native node and the view is the same view; only the wrapper is the engine's.
    /// </summary>
    [Test]
    public async Task AWrapperAnotherEngineStoredIsNeverReturned()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Html);
        (await page.RunOnLoopAsync(engine =>
        {
            var bad = new List<string>();
            var document = PageRuntime.Find(engine)!.Document!;
            using var other = new Engine(options => options.UseWebApis());
            DomBindings.Install(other);
            var theirs = DomRealm.Of(other);
            theirs.CanUseNodeHostSlots = true;

            // The other engine stores first: the page's own read must still be the page's.
            var b = ContentDom.ElementById(document, "b")!;
            var theirList = theirs.Wrap(DomChildNodeList.Of(b), DomInterfaces.NodeList).AsObject();
            var mine = engine.Evaluate("document.getElementById('b').childNodes").AsObject();
            if (ReferenceEquals(mine, theirList)) bad.Add("page returned the other engine's wrapper");
            if (!ReferenceEquals(((IDomWrapper) mine).DomRealm.Engine, engine)) bad.Add("page wrapper belongs to the wrong engine");
            if (!ReferenceEquals(((IDomWrapper) theirList).DomRealm.Engine, other)) bad.Add("other wrapper belongs to the wrong engine");
            if (!ReferenceEquals(engine.Evaluate("document.getElementById('b').childNodes").AsObject(), mine)) bad.Add("page identity lost");
            if (!ReferenceEquals(theirs.Wrap(DomChildNodeList.Of(b), DomInterfaces.NodeList).AsObject(), theirList)) bad.Add("other identity lost");

            // The page stores first: the other engine's read must still be its own.
            var c = ContentDom.ElementById(document, "c")!;
            var pageList = engine.Evaluate("document.getElementById('c').childNodes").AsObject();
            var otherList = theirs.Wrap(DomChildNodeList.Of(c), DomInterfaces.NodeList).AsObject();
            if (ReferenceEquals(pageList, otherList)) bad.Add("other engine returned the page's wrapper");
            if (!ReferenceEquals(((IDomWrapper) otherList).DomRealm.Engine, other)) bad.Add("other wrapper belongs to the wrong engine (2)");
            if (!ReferenceEquals(engine.Evaluate("document.getElementById('c').childNodes").AsObject(), pageList)) bad.Add("page identity lost (2)");
            if (!ReferenceEquals(theirs.Wrap(DomChildNodeList.Of(c), DomInterfaces.NodeList).AsObject(), otherList)) bad.Add("other identity lost (2)");
            return string.Join(", ", bad);
        })).Should().BeEmpty();
    }

    /// <summary>
    /// A document may outlive the engine that ran its page, which is why disposal already lets go of the
    /// document's own wrapper. Its child views hold wrappers too, and must not be the way back to the engine.
    /// </summary>
    [Test]
    public async Task DisposingThePageEngineClearsTheWrappersOnADocumentsViews()
    {
        var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Html);
        (await page.EvaluateAsync<int>("[document.childNodes, document.children].length")).Should().Be(2);
        var document = await page.RunOnLoopAsync(engine => PageRuntime.Find(engine)!.Document!);
        var views = DomNodeViews.Existing(document)!;
        Slot(views.ChildNodes).Should().NotBeNull();
        Slot(views.Children).Should().NotBeNull();

        await browser.DisposeAsync();

        Slot(views.ChildNodes).Should().BeNull();
        Slot(views.Children).Should().BeNull();
        DomNodeViews.Existing(document).Should().BeSameAs(views, "the views themselves hold no engine and stay");
    }

    /// <summary>
    /// An <see cref="Attr"/> is not a native node and has no rare data to hang a view on, so its (empty) child
    /// list keeps its table. It must still be one object per attribute.
    /// </summary>
    [Test]
    public async Task AnAttributesChildNodesStayOneObject()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Html);
        (await page.EvaluateAsync<bool>("""
            (() => {
              const id = document.getElementById('a').getAttributeNode('id'), other = document.getElementById('a').getAttributeNode('class');
              const nodes = id.childNodes;
              nodes.mark = 1;
              return id.childNodes === nodes && nodes.mark === 1 && nodes.length === 0 && other.childNodes !== nodes;
            })()
            """)).Should().BeTrue();
        (await page.RunOnLoopAsync(engine =>
        {
            var attribute = ContentDom.ElementById(PageRuntime.Find(engine)!.Document!, "a")!.GetAttributeNode("id")!;
            return ReferenceEquals(DomChildNodeList.Of(attribute), DomChildNodeList.Of(attribute));
        })).Should().BeTrue();
    }

    /// <summary>
    /// A host that keeps a standalone document must not keep the disposed engine alive through any view it
    /// read: the views live on the document's nodes, so they must hold no engine, and their wrappers stay in
    /// the engine's own table. This extends <c>CreationRealmTests.RetainedStandaloneDocumentDoesNotRetainDisposedEngine</c>
    /// to the views.
    /// </summary>
    [Test]
    public void ARetainedStandaloneDocumentWithReadViewsDoesNotRetainADisposedEngine()
    {
        var document = MarkupParser.ParseHtml("<!doctype html><html><body><div id=a class='x y'>text<i></i></div></body></html>");
        var engine = BindReadAndDispose(document);

        for (var i = 0; i < 3; i++)
        {
            GC.Collect(2, GCCollectionMode.Forced, blocking: true);
            GC.WaitForPendingFinalizers();
        }

        GC.Collect(2, GCCollectionMode.Forced, blocking: true);

        engine.IsAlive.Should().BeFalse("a host-retained native Document must not keep a disposed standalone Engine alive through a view");
        DomNodeViews.Existing(ContentDom.ElementById(document, "a")!).Should().NotBeNull("the views stay on the retained nodes");
        GC.KeepAlive(document);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference BindReadAndDispose(Document document)
        {
            var engine = new Engine(options => options.UseWebApis());
            DomBindings.Install(engine);
            DomRealm.Of(engine).AssociateDocument(document, associatedGlobal: true);
            engine.SetValue("document", DomBindings.Wrap(engine, document));
            engine.Execute("""
                const e = document.getElementById('a');
                e.childNodes.mark = 1; e.children.mark = 1; e.attributes.mark = 1; e.classList.mark = 1;
                document.childNodes.mark = 1; document.children.mark = 1;
                """);
            engine.Dispose();
            return new WeakReference(engine);
        }
    }

    /// <summary>
    /// The views and their wrappers are reachable from the node and from nothing else, so a node the tree and
    /// the script have both let go of is collectable together with them. Nothing in a page runtime roots it.
    /// </summary>
    /// <remarks>
    /// Deliberately read-only: the script adds no property to the node's wrapper or to a view's, and sets the
    /// class with <c>setAttribute</c>. After an own property is added to a wrapper, or <c>className</c> is set on
    /// a node, the native node stays reachable until later assignments reuse the entry of the engine's
    /// <c>ReferencePool</c> that names it; the pool holds at most ten. That is the engine's and not the views'
    /// doing, whether or not any view was read, and it is measured the same on code that keeps the views in tables.
    /// </remarks>
    [Test]
    public async Task ADetachedNodeWithItsViewsAndWrappersIsCollected()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Html);
        var element = await page.RunOnLoopAsync(engine => CreateReadAndDrop(engine));
        (await page.EvaluateAsync<int>("0")).Should().Be(0);

        for (var i = 0; i < 3; i++)
        {
            GC.Collect(2, GCCollectionMode.Forced, blocking: true);
            GC.WaitForPendingFinalizers();
        }

        element.TryGetTarget(out _).Should().BeFalse("the node's views and wrappers must not root it");

        // The garbage is built here and nowhere a local of the test can keep it alive.
        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference<Element> CreateReadAndDrop(Engine engine)
        {
            var element = PageRuntime.Find(engine)!.Document!.CreateElement("div");
            engine.SetValue("tmp", DomRealm.Of(engine).WrapNode(element));
            engine.Execute("""
                tmp.setAttribute('class', 'q'); tmp.appendChild(document.createElement('i'));
                [tmp.childNodes.length, tmp.childNodes[0], tmp.children.length, tmp.children[0],
                 tmp.attributes.length, tmp.attributes[0], tmp.classList.length, tmp.classList[0]];
                tmp = undefined;
                """);

            // The views and their wrappers exist, so a pass means they do not root the node rather than that nothing ran.
            var views = DomNodeViews.Existing(element)!;
            if (Slot(views.ChildNodes) is null || Slot(views.Children) is null || Slot(views.Attributes) is null || Slot(views.ClassList) is null)
            {
                throw new InvalidOperationException("The views and their wrappers were not created.");
            }

            return new WeakReference<Element>(element);
        }
    }

    private static ObjectInstance? Slot(IDomWrapperSlot? view) => view?.Wrapper;
}
