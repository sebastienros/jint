#nullable enable

using System.Reflection;
using Jint.Browser.Accessibility;
using Jint.Browser.Dom;
using Jint.Browser.Dom.Collections;
using Jint.Native;
using Jint.Native.Object;

namespace Jint.Tests.Browser.Dom;

using Browser = global::Jint.Browser.Browser;

/// <summary>
/// Reads of names that the document supplies: the controls of a form, the options of a select, the attributes of an
/// element, the elements a window or the document itself names. A change of the document adds or removes such a name without a write that the
/// engine sees, so a site that has read an inherited member of that name has to notice by itself.
/// https://webidl.spec.whatwg.org/#legacy-platform-object-getownproperty
/// </summary>
public sealed class DocumentNameReadCacheTests
{
    private const string Form = "const form = document.getElementById('f'); const i = document.getElementById('i') ?? document.createElement('input');";
    private const string Select = "const select = document.getElementById('s'); const o = document.createElement('option');";
    private const string Div = "const div = document.getElementById('d');";
    private const string Doc = "const target = document, e = document.querySelector('#e');";

    // A form is [LegacyOverrideBuiltIns]: its names hide the members of its prototypes.
    [TestCase("<form id=f></form>", Form + "const target = form;", "submit",
        "i.name = 'submit'; form.append(i);", "i", TestName = "A control named like a method is appended")]
    [TestCase("<form id=f><input id=i name=other></form>", Form + "const target = form;", "reset",
        "i.name = 'reset';", "i", TestName = "A control is renamed to a method")]
    [TestCase("<form id=f><input id=i name=other></form>", Form + "const target = form;", "elements",
        "i.id = 'elements';", "i", TestName = "A control gets the id of an attribute of the form")]
    [TestCase("<form id=f></form><input id=i name=submit>", Form + "const target = form;", "submit",
        "i.setAttribute('form', 'f');", "i", TestName = "A control outside the form is associated with it")]
    [TestCase("<form id=f><img id=i></form>", Form + "const target = form;", "submit",
        "i.name = 'submit';", "i", TestName = "An image gets the name of a method")]
    [TestCase("<form id=f><x-late name=submit></x-late></form>", Form + "const target = form;", "submit",
        "customElements.define('x-late', class extends HTMLElement { static formAssociated = true; });", "form.firstElementChild",
        TestName = "A custom element becomes a control without a change of the tree")]
    [TestCase("<form id=f></form>", Form + "HTMLFormElement.prototype[0] = 'inherited'; const target = form;", "0",
        "form.append(i);", "i", TestName = "A form gets its first control")]
    [TestCase("<form id=f><input id=i name=submit></form>", Form + "const target = form;", "submit",
        "i.remove();", "HTMLFormElement.prototype.submit", TestName = "A control named like a method is removed")]
    [TestCase("<select id=s></select>", Select + "HTMLSelectElement.prototype[0] = 'inherited'; const target = select;", "0",
        "select.append(o);", "o", TestName = "A select gets its first option")]

    // A document is [LegacyOverrideBuiltIns] as well.
    [TestCase("<form id=e></form>", Doc, "readyState",
        "e.name = 'readyState';", "e", TestName = "A form gets the name of a member of the document")]
    [TestCase("<img id=e>", Doc, "e",
        "e.name = 'other';", "e", TestName = "An image gets a name, and with it its id becomes one")]
    [TestCase("<img id=e name=other>", Doc, "e",
        "e.name = '';", "undefined", TestName = "An image loses its name, and with it its id is none any more")]
    [TestCase("<object></object>", Doc, "links",
        "document.querySelector('object').id = 'links';", "document.querySelector('object')", TestName = "An object gets the id of a member of the document")]
    [TestCase("<iframe hidden></iframe>", Doc, "late",
        "document.querySelector('iframe').name = 'late';", "document.querySelector('iframe').contentWindow", TestName = "A frame gets a name")]
    [TestCase("", Doc + "const form = document.createElement('form'); form.name = 'links';", "links",
        "document.body.append(form);", "form", TestName = "A form without a child is appended")]
    [TestCase("", Doc + "const embed = document.createElement('embed'), div = document.createElement('div'); div.append(document.createElement('p'), embed); embed.name = 'late';", "late",
        "document.body.append(div);", "embed", TestName = "A named embed is appended inside another element")]
    [TestCase("", Doc, "late",
        "document.body.innerHTML = '<div><b><form name=late></form></b></div>';", "document.forms[0]", TestName = "A form arrives in markup")]
    [TestCase("<img id=e>", Doc, "late",
        "const a = document.createAttribute('name'); a.value = 'late'; e.setAttributeNode(a);", "e", TestName = "An image gets an attribute node for a name")]
    [TestCase("", Doc + "const made = document.implementation.createHTMLDocument(''); made.body.innerHTML = '<form name=late></form>';", "late",
        "document.body.append(made.forms[0]);", "document.forms[0]", TestName = "A named form comes from another document")]
    [TestCase("<form id=e name=links></form>", Doc, "links",
        "e.remove();", "Reflect.get(Document.prototype, 'links', document)", TestName = "A form named like a member of the document is removed")]
    [TestCase("<form id=e name=late></form><img name=late>", Doc, "late",
        "e.remove();", "document.images[0]", TestName = "A shared name of the document is left to one element")]
    [TestCase("<form id=e></form>", "const target = Object.create(document), e = document.querySelector('#e');", "write",
        "e.name = 'write';", "e", TestName = "A document in the chain gets the name of a method")]
    [TestCase("<form id=e name=late></form>", "const target = Object.create(document), e = document.querySelector('#e');", "late",
        "e.remove();", "undefined", TestName = "A document in the chain loses a name")]

    // The document keeps the names of elements that left, up to a limit.
    [TestCase("<form id=e name=links></form>", Doc + "document.other; e.remove();", "links",
        "document.body.append(e);", "e", TestName = "A form named like a member of the document returns")]
    [TestCase("<form id=e></form><img id=i>", Doc, "links",
        "const i = document.querySelector('#i'); for (let n = 0; n < 1000; n++) i.name = 'n' + n; e.name = 'links';", "e",
        TestName = "A form gets the name of a member of the document after many other names")]

    // The parser gives a form in a table controls that stand outside it, and they keep it while it is moved.
    [TestCase("<table><form id=f><tr><td><input id=i name=submit></td></tr></form></table>",
        Form + "const target = form, parent = form.parentNode, next = form.nextSibling; form.remove();", "submit",
        "parent.insertBefore(form, next);", "i", TestName = "A form returns to a control that the parser left outside it")]

    // The same objects as the prototype of another one, where nothing asks them again before the cache answers.
    [TestCase("<form id=f></form>", Form + "const target = Object.create(form);", "submit",
        "i.name = 'submit'; form.append(i);", "i", TestName = "A form in the chain gets a control named like a method")]
    [TestCase("<form id=f><input id=i name=late></form>", Form + "const target = Object.create(form);", "late",
        "i.remove();", "undefined", TestName = "A form in the chain loses a control")]
    [TestCase("<form id=f><input id=i name=late><input id=j></form>", Form + "const target = Object.create(form);", "late",
        "i.name = 'other'; document.getElementById('j').name = 'late';", "document.getElementById('j')",
        TestName = "A form in the chain answers another control")]
    [TestCase("<select id=s><option>a</select>", Select + "const target = Object.create(select);", "0",
        "select.prepend(o);", "o", TestName = "A select in the chain gets another first option")]

    // Collections, maps and the window derive from a shape that the engine asks on every read.
    [TestCase("<div id=d></div>", Div + "const target = div.dataset;", "toString",
        "div.setAttribute('data-to-string', 'late');", "'late'", TestName = "A dataset gets the name of a method")]
    [TestCase("<div id=d data-late=one></div>", Div + "const target = Object.create(div.dataset);", "late",
        "div.setAttribute('data-late', 'two');", "'two'", TestName = "A dataset in the chain changes")]
    [TestCase("<div id=d late=one></div>", Div + "const target = Object.create(div.attributes);", "late",
        "div.removeAttribute('late');", "undefined", TestName = "An attribute map in the chain loses a name")]
    [TestCase("<div id=d></div>", Div + "const target = Object.create(document.getElementsByTagName('p'));", "late",
        "const p = document.createElement('p'); p.id = 'late'; div.append(p);", "p", TestName = "A collection in the chain gets a name")]
    [TestCase("<div id=d class='one'></div>", Div + "const target = Object.create(div.classList);", "0",
        "div.className = 'two';", "'two'", TestName = "A token list in the chain changes")]
    [TestCase("<div id=d style='color: red'></div>", Div + "const target = Object.create(div.style);", "0",
        "div.style.cssText = 'width: 1px';", "'width'", TestName = "A style declaration in the chain changes")]
    [TestCase("<div id=d></div>", Div + "const target = Object.create(window);", "late",
        "div.id = 'late';", "div", TestName = "A window in the chain names an element")]
    [TestCase("<div id=late></div>", "const div = document.getElementById('late'); const target = Object.create(window);", "late",
        "div.remove();", "undefined", TestName = "A window in the chain names an element no longer")]
    [TestCase("<div id=d></div>", Div + "const target = window;", "late",
        "div.id = 'late';", "div", TestName = "The window names an element")]
    [TestCase("<div id=late></div>", "const div = document.getElementById('late'); const target = Object.getPrototypeOf(Window.prototype);", "late",
        "div.remove();", "undefined", TestName = "The named properties object names an element no longer")]
    [TestCase("<div id=late></div><form name=late></form>", "const div = document.getElementById('late'); const target = window;", "late",
        "div.remove();", "document.forms[0]", TestName = "A shared name of the window is left to one element")]
    public async Task AWarmedReadSeesTheChange(string html, string setup, string name, string change, string expected)
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<!doctype html><body>" + html);

        // Each cache belongs to one place in the source, so the reads before and after the change share a function.
        var problems = await page.EvaluateAsync<string>($$"""
            (() => {
                {{setup}}
                const read = () => target['{{name}}'];
                let warm;
                for (let n = 0; n < 4; n++) warm = read();
                {{change}}
                const after = read();
                const expected = {{expected}};
                const problems = [];
                if (warm === expected) problems.push('the change changes nothing');
                if (after !== expected) problems.push('the warmed read answers ' + (after === warm ? 'what it answered before' : typeof after));
                if (Reflect.get(target, '{{name}}') !== expected) problems.push('an uncached read differs');
                return problems.join(', ');
            })()
            """);

        problems.Should().BeEmpty();
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task AWarmedCallOfAFormMethodSeesTheControlThatHidesIt()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<!doctype html><form id=f></form>");

        (await page.EvaluateAsync<string>("""
            (() => {
                const form = document.getElementById('f');
                const call = () => { try { return String(form.checkValidity()); } catch (e) { return e.name; } };
                const seen = [call(), call(), call()];
                const input = document.createElement('input');
                input.name = 'checkValidity';
                form.append(input);
                seen.push(call());
                input.remove();
                seen.push(call());
                return seen.join(',');
            })()
            """)).Should().Be("true,true,true,TypeError,true");
    }

    /// <summary>
    /// An id moves from one element to another without a write that the engine sees, so a site that reads it as a member of
    /// the window asks each time. https://html.spec.whatwg.org/multipage/nav-history-apis.html#named-access-on-the-window-object
    /// </summary>
    [Test]
    public async Task AWarmedReadOfANameOfTheWindowFollowsTheIdToAnotherElement()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<!doctype html><div id=a class=first></div><div id=b class=second></div>");

        (await page.EvaluateAsync<string>("""
            (() => {
                const first = document.getElementById('a'), second = document.getElementById('b');
                const read = () => window.a;
                const seen = [];
                const warm = () => { for (let n = 0; n < 4; n++) seen.push(read()?.className ?? 'none'); };
                warm();
                first.remove();
                warm();
                second.id = 'a';
                warm();
                return seen.join(' ');
            })()
            """)).Should().Be("first first first first none none none none second second second second");
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// The form answers a new list for each read of a name that several controls share, so two reads of it are never the
    /// same object. https://html.spec.whatwg.org/multipage/forms.html#dom-form-nameditem
    /// </summary>
    [Test]
    public async Task ANameThatSeveralControlsShareIsAnsweredOnEveryRead()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<!doctype html><form id=f><input type=radio name=g id=a><input type=radio name=g id=b></form>");

        (await page.EvaluateAsync<string>("""
            (() => {
                const form = document.getElementById('f');
                const read = () => form.g;
                const seen = [];
                for (let n = 0; n < 3; n++) seen.push(read() instanceof RadioNodeList && read().length);
                document.getElementById('a').remove();
                seen.push(read() === document.getElementById('b'));
                return seen.join(',');
            })()
            """)).Should().Be("2,2,2,true");
    }

    /// <summary>Scripts read members of the document all the time, so a warmed read asks for no name.</summary>
    [Test]
    public void AWarmedReadOfAMemberOfTheDocumentAsksForNoName()
    {
        using var dom = DomTestFixture.Create("<form name=login></form>");
        dom.Execute("var read = () => document.nodeType;");
        for (var i = 0; i < 4; i++) dom.Number("read()").Should().Be(9);
        dom.Text("document.login.localName").Should().Be("form");

        // A read that asks for a name builds the names again.
        dom.Document.SupportedNames.Should().NotBeNull();
        dom.Document.SupportedNames = null;
        dom.Number("read()").Should().Be(9);
        dom.Document.SupportedNames.Should().BeNull();
    }

    /// <summary>
    /// The same of the frames: a walk only finds the first of several, and once for each change of the document, of a name or
    /// of the frames that have a window.
    /// </summary>
    [Test]
    public void AReadOfTheNameOfAFrameWalksTheTreeOnlyWhenSeveralFramesShareIt()
    {
        var checks = new CheckCounter();
        using var engine = new Engine(options => options.UseWebApis().AddConstraint(checks));
        var document = ContentDom.Parse(string.Concat(Enumerable.Repeat("<p>text</p>", 2000)) + string.Concat(Enumerable.Repeat("<iframe></iframe>", 4)));
        DomBindings.Install(engine);
        var realm = DomRealm.Of(engine);
        var page = new DomBrowsingContext(document);
        var frames = Jint.HtmlParser.NodeTraversal.DescendantElements(document, default).Where(e => e.LocalName == "iframe").ToArray();
        // The order in which they get their windows is not that of the tree.
        var last = Load(3, "s");
        var second = Load(1, "s");
        Load(2, "own");

        Read("own", frames[2], walks: false);
        Read("nobody", null, walks: false);
        Read("s", frames[1], walks: true);
        Read("own", frames[2], walks: false);
        Read("s", frames[1], walks: false);

        frames[2].SetAttribute("class", "changed");
        Read("s", frames[1], walks: true);
        Read("s", frames[1], walks: false);

        var first = Load(0, "s");
        Read("s", frames[0], walks: true);
        first.Name = "own";
        Read("s", frames[1], walks: true);
        Read("own", frames[0], walks: true);
        first.Dispose();
        Read("own", frames[2], walks: false);
        Read("s", frames[1], walks: true);
        second.Name = "";
        Read("s", frames[3], walks: false);
        last.Dispose();
        Read("s", null, walks: false);

        DomBrowsingContext Load(int index, string name)
        {
            var context = new DomBrowsingContext(ContentDom.Parse(""), page, frames[index]);
            context.Name = name;
            return context;
        }

        void Read(string name, object? expected, bool walks)
        {
            var before = checks.Count;
            DomBrowsingContext.FindFrame(realm, document, name).Should().BeSameAs(expected);
            var asked = checks.Count - before;
            if (walks) asked.Should().BeGreaterThan(7, "only a walk finds the first of several");
            else asked.Should().BeLessThan(3, $"'{name}' is known without a walk");
        }
    }

    /// <summary>A read of a name that no frame has looks at each of them, so many of them ask the constraints of the host.</summary>
    [Test]
    public void AReadOfANameThatNoneOfManyFramesHasAsksTheConstraints([Values] bool refused)
    {
        var checks = new CheckCounter();
        using var engine = new Engine(options => options.UseWebApis().AddConstraint(checks));
        var document = ContentDom.Parse(string.Concat(Enumerable.Repeat("<iframe name=s></iframe>", 2000)));
        DomBindings.Install(engine);
        var realm = DomRealm.Of(engine);
        var page = new DomBrowsingContext(document);
        foreach (var frame in Jint.HtmlParser.NodeTraversal.DescendantElements(document, default).Where(e => e.LocalName == "iframe").ToArray())
        {
            if (refused) page.AddRefusedFrame(frame);
            else _ = new DomBrowsingContext(ContentDom.Parse(""), page, frame);
        }

        var before = checks.Count;
        DomBrowsingContext.FindFrame(realm, document, "nobody").Should().BeNull();
        (checks.Count - before).Should().BeGreaterThan(6);
    }

    /// <summary>
    /// A walk of the tree asks the constraints of the host every few hundred nodes, so they tell whether a read made one. A
    /// name that nobody or one element has needs none, also after a change and after the read of another name. A name that
    /// several share needs one after each change.
    /// </summary>
    [Test]
    public void AReadOfANameWalksTheTreeOnlyWhenSeveralElementsShareIt([Values] bool ofWindow)
    {
        const string Names = "<form id=f name=f></form><form id=g name=g></form><form name=login></form><div id=only></div><img name=s>";
        var checks = new CheckCounter();
        using var engine = new Engine(options => options.UseWebApis().AddConstraint(checks));
        var document = ContentDom.Parse(Names + string.Concat(Enumerable.Repeat("<p>text</p>", 2000)) + "<form name=s></form>");
        DomBindings.Install(engine);
        var realm = DomRealm.Of(engine);
        var changed = Jint.HtmlParser.NodeTraversal.DescendantElements(document, default).First(e => e.LocalName == "p");
        string[] alone = ["f", "g", "login", "only", "nobody"];
        // The first reads build what the later ones ask, and the collection of the shared name.
        foreach (var name in (string[]) [.. alone, "s"]) Checks(name);

        for (var i = 0; i < 3; i++)
        {
            changed.SetAttribute("class", $"changed-{i}");
            foreach (var name in alone) Checks(name).Should().BeLessThan(3, $"'{name}' is known without a walk");
            Checks("s").Should().BeGreaterThan(7, "only a walk finds the first of several");
            Checks("s").Should().BeLessThan(3, "nothing changed since the last answer");
        }

        int Checks(string name)
        {
            var before = checks.Count;
            var found = ofWindow
                ? DomWindowNames.TryGet(realm, document, name, out _)
                : DomDocumentNames.TryGet(realm, document, name, out _);
            found.Should().Be(name != "nobody" && (ofWindow || name != "only"), name);
            return checks.Count - before;
        }
    }

    private sealed class CheckCounter : Constraint
    {
        internal int Count { get; private set; }
        public override void Check() => Count++;
        public override void Reset() { }
    }

    [Test]
    public void TwoEnginesThatWrapOneDocumentBothSeeTheChange()
    {
        using var first = DomTestFixture.Create("<form></form>");
        using var second = new Engine(options => options.UseWebApis());
        DomBindings.Install(second);
        second.SetValue("document", DomBindings.Wrap(second, first.Document));
        Engine[] engines = [first.Engine, second];
        foreach (var engine in engines)
        {
            engine.Execute("var read = () => document.late;");
            for (var i = 0; i < 4; i++) engine.Evaluate("read()").IsUndefined().Should().BeTrue();
        }

        first.Execute("document.forms[0].name = 'late';");
        foreach (var engine in engines) engine.Evaluate("read() === document.forms[0]").AsBoolean().Should().BeTrue();
    }

    /// <summary>
    /// A wrapper that answers names of its own has to tell the member caches, which otherwise take its version as proof
    /// that no name has appeared. A new override fails here until somebody has decided how it tells them.
    /// </summary>
    [Test]
    public void EveryWrapperThatAnswersNamesOfItsOwnIsClassified()
    {
        var overriders = typeof(Browser).Assembly.GetTypes()
            .Where(t => typeof(ObjectInstance).IsAssignableFrom(t))
            .Where(t => t.GetMethod(
                nameof(ObjectInstance.GetOwnProperty),
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly,
                binder: null,
                [typeof(JsValue)],
                modifiers: null) is not null)
            .Select(t => t.FullName!)
            .Order(StringComparer.Ordinal);

        overriders.Should().Equal(
            // Declares PropertyAccessSemantics.Ordinary, so it is asked on every read. For a document each name that joins
            // moves the version instead, and one that is there is never cached.
            "Jint.Browser.Dom.Collections.DomIndexedNodeObject",
            // Overrides Get, so the engine derives Exotic and caches nothing.
            "Jint.Browser.Runtime.CrossPageObject",
            // Overrides TryGetOwnPropertyValue and not Get, so the engine derives Ordinary with OwnValueHook: it is asked on
            // every read, and every cached prototype chain leaves it out.
            "Jint.Browser.Runtime.WindowNamedProperties");
    }
}
