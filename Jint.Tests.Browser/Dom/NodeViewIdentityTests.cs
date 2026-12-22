#nullable enable

using Jint.Tests.Browser.Navigation;

namespace Jint.Tests.Browser.Dom;

/// <summary>
/// The per-node views a script reads constantly (<c>childNodes</c>, <c>children</c>, <c>attributes</c>,
/// <c>classList</c>) keep one script object per node, with its expandos, for as long as the node keeps the
/// view, wherever the view is stored.
/// </summary>
/// <remarks>
/// <para>
/// All four are WebIDL <a href="https://webidl.spec.whatwg.org/#SameObject"><c>[SameObject]</c></a>:
/// <a href="https://dom.spec.whatwg.org/#dom-node-childnodes"><c>Node.childNodes</c></a>,
/// <a href="https://dom.spec.whatwg.org/#dom-parentnode-children"><c>ParentNode.children</c></a>,
/// <a href="https://dom.spec.whatwg.org/#dom-element-attributes"><c>Element.attributes</c></a> and
/// <a href="https://dom.spec.whatwg.org/#dom-element-classlist"><c>Element.classList</c></a>, so every read
/// returns the same object. The expected values below follow from that and from the live-collection
/// definitions, not from how any storage behaves; Node has no DOM to compare against.
/// </para>
/// <para>
/// These rows hold for a page runtime, where a view's wrapper is kept on the view, and for standalone
/// <c>DomBindings</c>, where it stays in the engine's table, and they must read the same before and after the
/// storage moved. <see cref="NodeViewTableCostTests"/> holds where each one is kept and
/// <see cref="NodeViewSlotTests"/> what the slot promises.
/// </para>
/// </remarks>
public sealed class NodeViewIdentityTests
{
    private const string Html =
        "<div id=a class='x y' data-k=v><i>0</i><i>1</i><i>2</i><i>3</i><i>4</i><i>5</i><i>6</i><i>7</i></div>"
        + "<div id=b class=z></div>";

    private const string SameObjectScript = """
        (() => {
          const a = document.getElementById('a'), b = document.getElementById('b');
          const first = a.VIEW;
          first.expando = 41;
          const bad = [];
          if (a.VIEW !== first) bad.push('second read');
          if (a.VIEW.expando !== 41) bad.push('expando');
          if (b.VIEW === first) bad.push('shared between nodes');
          if (b.VIEW.expando !== undefined) bad.push('expando leaked to another node');
          if (a.VIEW !== first) bad.push('read after another node');
          return bad.join();
        })()
        """;

    [TestCase("childNodes")]
    [TestCase("children")]
    [TestCase("attributes")]
    [TestCase("classList")]
    public async Task APageNodeReturnsTheSameViewWithItsExpandosOnEveryRead(string view)
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Html);
        (await page.EvaluateAsync<string>(SameObjectScript.Replace("VIEW", view))).Should().BeEmpty();
    }

    [TestCase("childNodes")]
    [TestCase("children")]
    [TestCase("attributes")]
    [TestCase("classList")]
    public void AStandaloneNodeReturnsTheSameViewWithItsExpandosOnEveryRead(string view)
    {
        using var fixture = DomTestFixture.Create(Html);
        fixture.Text(SameObjectScript.Replace("VIEW", view)).Should().BeEmpty();
    }

    [Test]
    public async Task ADocumentAndAFragmentKeepTheirChildViewsToo()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Html);
        (await page.EvaluateAsync<bool>("""
            (() => {
              const fragment = document.createDocumentFragment();
              fragment.appendChild(document.createElement('p'));
              const nodes = document.childNodes, kids = document.children, own = fragment.childNodes, fk = fragment.children;
              nodes.mark = 1; own.mark = 2;
              return document.childNodes === nodes && document.children === kids && nodes.mark === 1
                && fragment.childNodes === own && fragment.children === fk && own.mark === 2
                && nodes !== own && kids !== fk && own.length === 1 && fk.length === 1;
            })()
            """)).Should().BeTrue();
    }

    /// <summary>
    /// A view is live: it answers for the tree as it is now, and mutating the tree does not hand the page a
    /// second object. The read positions are what the list's cursor must keep right across an insertion and a
    /// removal (https://dom.spec.whatwg.org/#concept-collection, which makes a live collection's members
    /// whatever the tree currently says).
    /// </summary>
    [Test]
    public async Task ViewsFollowTheTreeAndKeepTheirIdentityAcrossMutation()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Html);
        (await page.EvaluateAsync<string>("""
            (() => {
              const root = document.getElementById('a');
              const nodes = root.childNodes, kids = root.children, attrs = root.attributes, classes = root.classList;
              const bad = [];
              const check = (name, ok) => { if (!ok) bad.push(name); };

              check('initial lengths', nodes.length === 8 && kids.length === 8 && attrs.length === 3 && classes.length === 2);
              check('read at 5', nodes[5].textContent === '5');                 // parks the cursor at 5

              root.removeChild(nodes[2]);                                          // [0 1 3 4 5 6 7]
              check('after removal', nodes.length === 7 && nodes[4].textContent === '5' && kids[4].textContent === '5');
              check('removed node is gone', Array.from(nodes).every(n => n.textContent !== '2'));

              root.insertBefore(document.createElement('b'), nodes[0]);            // [b 0 1 3 4 5 6 7]
              check('after insertion', nodes.length === 8 && nodes[0].localName === 'b' && nodes[5].textContent === '5');
              check('children skip nothing here', kids.length === 8 && kids[0].localName === 'b');

              root.appendChild(document.createTextNode('tail'));                   // text is a node, not an element
              check('text counts as a node only', nodes.length === 9 && kids.length === 8 && nodes[8].data === 'tail');
              root.removeChild(root.lastChild);

              root.setAttribute('extra', '1');
              check('attributes follow', attrs.length === 4 && attrs.extra.value === '1' && attrs.getNamedItem('extra') === attrs[3]);
              root.removeAttribute('data-k');
              check('attribute removal', attrs.length === 3 && attrs['data-k'] === undefined);

              root.className = 'p q r';
              check('classList follows className', classes.length === 3 && classes.contains('q') && classes[2] === 'r');
              classes.add('s');
              check('classList writes through', root.className === 'p q r s' && classes.length === 4);

              check('same objects throughout',
                root.childNodes === nodes && root.children === kids && root.attributes === attrs && root.classList === classes);
              return bad.join();
            })()
            """)).Should().BeEmpty();
    }

    /// <summary>
    /// A frame's node read through either window is one node, and its view is one object whichever realm's
    /// accessor read it. Nothing about where a view is stored may make the parent window and the frame disagree.
    /// </summary>
    [TestCase("childNodes", "Node", "NodeList")]
    [TestCase("children", "Element", "HTMLCollection")]
    [TestCase("attributes", "Element", "NamedNodeMap")]
    [TestCase("classList", "Element", "DOMTokenList")]
    public async Task AFramesViewIsOneObjectFromBothWindows(string view, string receiver, string brand)
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/child", "<!doctype html><body><div id=parsed class='x y'>text<!--comment--><i></i></div>")
            .MapHtml("/", "<!doctype html><body><iframe src=/child></iframe>"));
        await loopback.Page.NavigateAsync(loopback.Url("/"));
        (await loopback.Page.EvaluateAsync<string>($$"""
            (() => {
              const frame = frames[0], node = frame.document.getElementById('parsed');
              const own = node.{{view}};
              own.mark = 7;
              const parentGetter = Object.getOwnPropertyDescriptor({{receiver}}.prototype, '{{view}}').get;
              const frameGetter = Object.getOwnPropertyDescriptor(frame.{{receiver}}.prototype, '{{view}}').get;
              const bad = [];
              if (node.{{view}} !== own) bad.push('second read');
              if (parentGetter.call(node) !== own) bad.push('parent window accessor');
              if (frameGetter.call(node) !== own) bad.push('frame accessor');
              if (own.mark !== 7) bad.push('expando');
              if (!(own instanceof frame.{{brand}})) bad.push('brand is not the frame\'s');
              return bad.join();
            })()
            """)).Should().BeEmpty();
    }

    /// <summary>
    /// https://dom.spec.whatwg.org/#concept-node-adopt - adoption changes the node document and nothing else, so
    /// the node keeps the objects script already holds for it, across documents of other realms and back.
    /// </summary>
    [Test]
    public async Task AdoptionAcrossDocumentsKeepsEveryViewObject()
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/child", "<!doctype html><body><div id=parsed class='x y' title=t>text<!--comment--><i></i></div>")
            .MapHtml("/", "<!doctype html><body><iframe src=/child></iframe><iframe src=/child></iframe>"));
        await loopback.Page.NavigateAsync(loopback.Url("/"));
        (await loopback.Page.EvaluateAsync<string>("""
            (() => {
              const a = frames[0], b = frames[1];
              const node = a.document.getElementById('parsed');
              const nodes = node.childNodes, kids = node.children, attrs = node.attributes, classes = node.classList;
              nodes.mark = 1; kids.mark = 2; attrs.mark = 3; classes.mark = 4;
              const bad = [];
              const same = (where) => {
                if (node.childNodes !== nodes || nodes.mark !== 1) bad.push(where + ': childNodes');
                if (node.children !== kids || kids.mark !== 2) bad.push(where + ': children');
                if (node.attributes !== attrs || attrs.mark !== 3) bad.push(where + ': attributes');
                if (node.classList !== classes || classes.mark !== 4) bad.push(where + ': classList');
                if (nodes.length !== 3 || kids.length !== 1 || attrs.length !== 3 || classes.length !== 2) bad.push(where + ': live content');
              };
              document.adoptNode(node);
              if (node.ownerDocument !== document) bad.push('adoptNode did not adopt');
              same('into the top document');
              b.document.body.appendChild(node);
              if (node.ownerDocument !== b.document) bad.push('appendChild did not adopt');
              same('into the sibling frame');
              const created = document.implementation.createHTMLDocument('other');
              created.adoptNode(node);
              same('into a created document');
              return bad.join();
            })()
            """)).Should().BeEmpty();
    }

    /// <summary>
    /// A clone is a different node, so it has views of its own, and what the original's views were told
    /// stays with the original.
    /// </summary>
    [Test]
    public async Task ACloneDoesNotShareTheViewsOfItsOriginal()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Html);
        (await page.EvaluateAsync<bool>("""
            (() => {
              const a = document.getElementById('a'), copy = a.cloneNode(true);
              a.childNodes.mark = 1; a.children.mark = 1; a.attributes.mark = 1; a.classList.mark = 1;
              return copy.childNodes !== a.childNodes && copy.children !== a.children
                && copy.attributes !== a.attributes && copy.classList !== a.classList
                && copy.childNodes.mark === undefined && copy.children.mark === undefined
                && copy.attributes.mark === undefined && copy.classList.mark === undefined
                && copy.childNodes.length === 8 && copy.classList.length === 2;
            })()
            """)).Should().BeTrue();
    }
}
