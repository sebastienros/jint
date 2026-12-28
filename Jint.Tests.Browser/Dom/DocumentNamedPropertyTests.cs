#nullable enable

using Jint.Browser.Dom;
using Jint.Browser.Dom.Collections;
using Jint.Runtime;

namespace Jint.Tests.Browser.Dom;

using Browser = global::Jint.Browser.Browser;

/// <summary>
/// The names that elements give a document (https://html.spec.whatwg.org/multipage/dom.html#dom-document-nameditem) as its
/// properties: https://webidl.spec.whatwg.org/#js-legacy-platform-objects for an interface that is
/// <c>[LegacyOverrideBuiltIns]</c> and has a named getter and nothing else.
/// </summary>
public sealed class DocumentNamedPropertyTests
{
    private const string Setup = """
        var attempt = action => { try { return String(action()); } catch (e) { return e.name; } };
        var at = id => document.querySelector('#' + id);
        """;

    [TestCase("<embed id=e name=x>", true)]
    [TestCase("<form id=e name=x></form>", true)]
    [TestCase("<iframe id=e name=x></iframe>", true)]
    [TestCase("<img id=e name=x>", true)]
    [TestCase("<object id=e name=x></object>", true)]
    [TestCase("<object id=e><embed name=x></object>", true, "at('e').firstChild", TestName = "An embed inside an object")]
    [TestCase("<object name=x><object id=e name=y></object></object>", true, "at('e').parentNode", TestName = "An object with an object inside")]
    [TestCase("<div id=e name=x></div>", false)]
    [TestCase("<a id=e name=x></a>", false)]
    [TestCase("<input id=e name=x>", false)]
    [TestCase("<svg><image id=e name=x /></svg>", false)]
    [TestCase("<div id=e><template><form name=x></form></template></div>", false, TestName = "A form in a template")]
    [TestCase("<div id=e><template shadowrootmode=open><form name=x></form></template></div>", false, TestName = "A form in a shadow tree")]
    public void TheNameOfFiveKindsOfElementFindsTheElement(string html, bool found, string element = "at('e')")
    {
        using var dom = Create(html);

        dom.Bool($"document.x === {(found ? element : "undefined")}").Should().BeTrue();
        dom.Bool("'x' in document").Should().Be(found);
        dom.Text("Object.keys(document).filter(key => key === 'x').join()").Should().Be(found ? "x" : "");
    }

    /// <summary>An <c>id</c> is a name of an <c>object</c>, and of an <c>img</c> that has a <c>name</c> too.</summary>
    [TestCase("<object id=e></object>", "e")]
    [TestCase("<object id=e name=x></object>", "e,x")]
    [TestCase("<object id=e name=e></object>", "e")]
    [TestCase("<img id=e>", "")]
    [TestCase("<img id=e name>", "")]
    [TestCase("<img id=e name=x>", "e,x")]
    [TestCase("<embed id=e name=x>", "x")]
    [TestCase("<form id=e name=x></form>", "x")]
    [TestCase("<iframe id=e name=x></iframe>", "x")]
    [TestCase("<form name></form><object id></object>", "")]
    [TestCase("<img id=b name=a><form name=c></form><object id=a name=b></object>", "b,a,c")]
    public void TheNamesAreInTreeOrderAndAnIdComesFirst(string html, string names)
    {
        using var dom = Create(html);

        dom.Text("Object.getOwnPropertyNames(document).join()").Should().Be(names.Length == 0 ? "location" : names + ",location");
        dom.Bool("Object.keys(document).every(key => key in document && Object.hasOwn(document, key))").Should().BeTrue();
        dom.Bool("document[''] === undefined && !('' in document)").Should().BeTrue();
    }

    [Test]
    public void ANameIsAReadOnlyPropertyThatEnumerates()
    {
        using var dom = Create("<form name=login></form>");
        dom.Execute("var form = document.forms[0];");

        dom.Text("var d = Object.getOwnPropertyDescriptor(document, 'login'); [d.value === form, d.writable, d.enumerable, d.configurable].join()")
            .Should().Be("true,false,true,true");
        dom.Text("[Reflect.set(document, 'login', 1), Reflect.defineProperty(document, 'login', { value: 1 }), delete document.login].join()")
            .Should().Be("false,false,false");
        dom.Text("[() => { 'use strict'; document.login = 1; }, () => { 'use strict'; delete document.login; }].map(attempt).join()")
            .Should().Be("TypeError,TypeError");
        dom.Bool("document.login === form").Should().BeTrue();

        // An object that inherits the name creates a property of its own.
        dom.Text("var o = Object.create(document); [o.login === form, Reflect.set(o, 'login', 1), o.login].join()").Should().Be("true,true,1");
    }

    [Test]
    public void ANameHidesAMemberOfTheInterfaceButNotItsSetter()
    {
        using var dom = Create("<title>before</title><form name=title></form><img name=getElementById>");

        dom.Bool("document.title === document.forms[0]").Should().BeTrue();
        dom.Text("attempt(() => document.getElementById('x'))").Should().Be("TypeError");
        dom.Execute("document.title = 'after';");
        dom.Text("document.querySelector('title').text").Should().Be("after");
        dom.Execute("document.forms[0].remove(); document.images[0].remove();");
        dom.Text("[document.title, document.getElementById('x')].join()").Should().Be("after,");
    }

    [Test]
    public void APropertyOfTheDocumentComesBeforeAnElementThatIsAddedLater()
    {
        using var dom = Create("<form id=f></form>");
        dom.Execute("""
            var form = at('f'), read = () => document.late, seen = [], note = () => seen.push(read() === form ? 'form' : read());
            note(); note();
            document.late = 5; note(); note();
            form.name = 'late'; note(); note();
            seen.push(Reflect.set(document, 'late', 6), read(), Object.keys(document).join('+'), delete document.late);
            note(); note();
            form.removeAttribute('name'); note();
            """);

        dom.Text("seen.join()").Should().Be(",,5,5,5,5,false,5,location+late,true,form,form,");
    }

    /// <summary>
    /// The collection is the same object as long as the name is shared, so that it can be compared, and it is live.
    /// </summary>
    [Test]
    public void ANameThatElementsShareAnswersOneLiveCollection()
    {
        using var dom = Create("<img id=a name=x><div><form id=b name=x></form></div><object id=x></object><input name=x>");
        dom.Execute("var list = document.x, ids = () => [...list].map(e => e.id).join('+');");

        dom.Text("[list instanceof HTMLCollection, document.x === list, ids(), list.x === at('a')].join()").Should().Be("true,true,a+b+x,true");
        dom.Execute("at('a').remove();");
        dom.Text("[document.x === list, ids()].join()").Should().Be("true,b+x");
        dom.Execute("at('b').name = 'y';");
        dom.Text("[document.x === at('x'), document.y === at('b'), ids()].join()").Should().Be("true,true,x");
        dom.Execute("at('b').name = 'x';");
        dom.Text("[document.x instanceof HTMLCollection, document.x.length, ids()].join()").Should().Be("true,2,b+x");
    }

    /// <summary>
    /// <c>Document</c> has no indexed getter, so a number is a name like any other and is listed where its element stands.
    /// </summary>
    [Test]
    public void AnIndexIsANameToo()
    {
        using var dom = Create("<form name=b></form><form name=42></form><form name=7></form>");

        dom.Text("[document[42] === document.forms[1], document['7'] === document.forms[2], document[0], 0 in document].join()").Should().Be("true,true,,false");
        dom.Text("Object.getOwnPropertyNames(document).join()").Should().Be("b,42,7,location");
        dom.Text("[Reflect.set(document, 7, 1), Reflect.set(document, 3, 1), document[3], delete document[3], document[3]].join()")
            .Should().Be("false,true,1,true,");
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/nav-history-apis.html#dom-document-location is <c>[LegacyUnforgeable]</c>:
    /// https://webidl.spec.whatwg.org/#LegacyUnforgeable.
    /// </summary>
    [Test]
    public async Task NothingHidesTheLocation()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<!doctype html><form name=location></form><img name=other>");

        (await page.EvaluateAsync<string>("""
            (() => {
                const d = Object.getOwnPropertyDescriptor(document, 'location');
                const made = document.implementation.createHTMLDocument('');
                const e = Object.getOwnPropertyDescriptor(made, 'location');
                const attempt = action => { try { return String(action()); } catch (e) { return e.name; } };
                return [
                    document.location === location, d.enumerable, d.configurable, d.get.name, d.set.name, d.set.length,
                    'location' in Document.prototype, d.get === e.get && d.set === e.set,
                    delete document.location, Reflect.defineProperty(document, 'location', { value: 1 }),
                    Reflect.defineProperty(document, 'location', {}), document.location === location,
                    made.location, attempt(() => { made.location = '/x'; }), attempt(() => d.get.call({})),
                    Object.keys(document).join('+'),
                ].join();
            })()
            """)).Should().Be("true,true,false,get location,set location,1,false,true,false,false,true,true,,TypeError,TypeError,other+location");
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task AnAssignmentToTheLocationNavigatesInSpiteOfAFormOfThatName()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<!doctype html><form name=location></form><p>");

        await page.EvaluateAsync("document.location = '#there'");
        (await page.EvaluateAsync<string>("document.location.hash")).Should().Be("#there");
        page.Errors.Should().BeEmpty();
    }

    [TestCase("document.implementation.createHTMLDocument('')", "HTMLDocument")]
    [TestCase("document.implementation.createDocument(null, 'r')", "XMLDocument")]
    [TestCase("new Document()", "Document")]
    public void EveryKindOfDocumentHasNames(string document, string kind)
    {
        using var dom = Create("");
        dom.Execute($$"""
            var made = {{document}};
            var form = made.createElementNS('http://www.w3.org/1999/xhtml', 'form'), plain = made.createElementNS(null, 'form');
            form.setAttribute('name', 'x');
            plain.setAttribute('name', 'y');
            var read = () => [made.x === form, made.y].join(), seen = [read()];
            var parent = made.body ?? made.documentElement ?? made;
            parent.append(form);
            seen.push(read());
            form.append(plain);
            seen.push(read(), Object.keys(made).join('+'));
            """);

        dom.Text("Object.prototype.toString.call(made)").Should().Be($"[object {kind}]");
        dom.Text("seen.join(' ')").Should().Be("false, true, true, x+location");
    }

    [Test]
    public async Task TheNameOfOneFrameAnswersItsWindow()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<!doctype html><iframe id=a name=x></iframe><iframe id=b></iframe>");

        (await page.EvaluateAsync<string>("""
            (() => {
                const a = document.querySelector('#a'), b = document.querySelector('#b');
                const read = () => document.x;
                const seen = [read() === a.contentWindow, read() === window.x];
                b.name = 'x';
                seen.push(read() instanceof HTMLCollection && read()[0] === a && read()[1] === b);
                a.remove();
                seen.push(read() === b.contentWindow);
                b.remove();
                seen.push(read() === undefined);
                return seen.join();
            })()
            """)).Should().Be("true,true,true,true,true");
        page.Errors.Should().BeEmpty();
    }

    /// <summary>A frame's document is a document like the page's: no property that the runtime gave it hides a name.</summary>
    [Test]
    public async Task TheDocumentOfAFrameHasNamesToo()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<!doctype html><iframe></iframe>");

        (await page.EvaluateAsync<string>("""
            (() => {
                const inner = frames[0].document;
                const seen = [Object.getOwnPropertyNames(inner).join('+'), inner.defaultView === frames[0], inner.location === frames[0].location];
                inner.body.innerHTML = '<form name=defaultView></form>';
                seen.push(inner.defaultView === inner.forms[0], document.defaultView === window);
                return seen.join();
            })()
            """)).Should().Be("location,true,true,true,true");
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// The names enumerate, so a host that takes the document itself gets them, and a frame's window is a graph with a cycle.
    /// </summary>
    [Test]
    public async Task ADocumentThatAHostTakesHasItsNames()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<!doctype html><form name=login></form><img name=shared><embed name=shared>");

        var converted = (await page.EvaluateAsync("document")).Should().BeAssignableTo<IDictionary<string, object?>>().Subject;
        converted.Keys.Should().Equal("login", "shared", "location");

        await page.SetContentAsync("<!doctype html><iframe name=inner></iframe>");
        await page.Invoking(p => p.EvaluateAsync("document")).Should().ThrowAsync<JavaScriptException>().WithMessage("*yclic*");
    }

    /// <summary>
    /// The parser adds elements after the document was asked, and an event handler attribute looks a name up in the document
    /// before it looks in the global scope
    /// (https://html.spec.whatwg.org/multipage/webappapis.html#getting-the-current-value-of-the-event-handler).
    /// </summary>
    [Test]
    public async Task AScriptFindsWhatTheParserAddsAndSoDoesAHandler()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("""
            <!doctype html>
            <script>
              var seen = [], login = 'global', read = () => seen.push(document.login?.localName ?? 'none');
              read(); read();
            </script>
            <p>text</p><form name=login></form>
            <script>read(); document.write('<img name=written>'); seen.push(document.written === document.images[0]);</script>
            <button onclick="seen.push(login === document.forms[0])"></button>
            <script>document.querySelector('button').click();</script>
            """);

        (await page.EvaluateAsync<string>("seen.join()")).Should().Be("none,none,form,true,true");
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// Compares the document with a model that asks for its names with a walk of the whole tree, while own properties and
    /// elements that share their names come and go. The reads belong to one place in the source for each name, so a cache
    /// or the set of names that goes stale answers here.
    /// </summary>
    [Test]
    public void NoSequenceOfChangesConfusesTheDocument([Range(1, 20)] int seed)
    {
        using var dom = Create("<main></main><div id=shelf></div>");
        dom.Execute("""
            var main = document.querySelector('main'), detached = document.createElement('div');
            var other = document.implementation.createHTMLDocument('');
            var names = ['late', '3', 'title', 'hasFocus'];
            var reads = names.map(name => new Function('return document["' + name + '"]'));
            var pick = n => { var all = [...main.querySelectorAll('*'), ...detached.querySelectorAll('*')]; return all[n % all.length]; };
            var state = () => {
                var values = names.map((name, n) => {
                    var value = reads[n]();
                    if (value instanceof HTMLCollection) return 'list' + value.length;
                    return value instanceof Node ? 'node' : typeof value === 'number' ? value : typeof value;
                });
                // The document remembers its last answer, so this name is read last here and first after the next change.
                reads[0]();
                return values.join() + '|' + keys(false).join() + '|' + keys(true).sort().join();
            };
            var keys = own => Object.keys(document).filter(key => key !== 'location' && Object.getOwnPropertyDescriptor(document, key).writable === own);
            """);

        string[] names = ["late", "3", "title", "hasFocus"];
        string[] kinds = ["embed", "form", "img", "object", "div", "iframe"];
        var realm = DomRealm.Of(dom.Engine);
        var random = new Random(seed);
        var own = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var step = 1; step <= 150; step++)
        {
            var name = names[random.Next(names.Length)];
            var supported = DomDocumentNames.Supported(realm, dom.Document).Contains(name);
            var node = $"pick({random.Next(100)})";
            string action;
            string? expected = null;
            switch (random.Next(10))
            {
                case 0 or 1:
                    action = $"var e = document.createElement('{kinds[random.Next(kinds.Length)]}'); e.setAttribute('name', '{name}'); ({node} ?? main).append(e);";
                    break;
                case 2:
                    action = $"main.insertAdjacentHTML('afterbegin', '<p><b><{kinds[random.Next(4)]} id=\"{name}\"></b>');";
                    break;
                case 3:
                    action = $"{node}?.setAttribute('{(random.Next(2) == 0 ? "id" : "name")}', '{name}');";
                    break;
                case 4:
                    action = $"{node}?.removeAttribute('{(random.Next(2) == 0 ? "id" : "name")}');";
                    break;
                case 5:
                    action = $"{node}?.remove();";
                    break;
                case 6:
                    action = $"var e = {node}; if (e) (main.contains(e) ? detached : main).append(e);";
                    break;
                case 7:
                    action = $"var e = {node}; if (e) {{ other.body.append(e); e.setAttribute('name', '{name}'); main.append(e); }}";
                    break;
                case 8:
                    action = $"Reflect.set(document, '{name}', {step})";
                    // The two members have no use for a number: one is a setter and the other an ordinary method.
                    if (name == "title") continue;
                    expected = supported ? "false" : "true";
                    if (!supported) own[name] = step;
                    break;
                default:
                    action = $"delete document['{name}']";
                    expected = own.Remove(name) || !supported ? "true" : "false";
                    break;
            }

            var because = $"seed {seed}, step {step}: {action}";
            var result = dom.Evaluate(action);
            if (expected is not null) result.ToString().Should().Be(expected, because);

            var now = DomDocumentNames.Supported(realm, dom.Document);
            var values = names.Select(candidate =>
            {
                if (own.TryGetValue(candidate, out var value)) return value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (now.Contains(candidate))
                {
                    var count = Jint.HtmlParser.NodeTraversal.DescendantElements(dom.Document, default)
                        .Count(e => Gives(e, candidate));
                    return count == 1 ? "node" : "list" + count.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
                return candidate switch { "title" => "string", "hasFocus" => "function", _ => "undefined" };
            });
            dom.Text("state()").Should().Be(string.Join(",", values)
                + "|" + string.Join(",", now.Where(key => !own.ContainsKey(key)))
                + "|" + string.Join(",", own.Keys.Order(StringComparer.Ordinal)), because);
        }
    }

    // The rule once more and in other words, so that the model does not repeat a mistake of the implementation.
    private static bool Gives(Jint.HtmlParser.Element element, string value)
        => element.LocalName switch
        {
            "embed" or "form" or "iframe" => element.GetAttribute("name") == value,
            "img" => element.GetAttribute("name") == value || element.GetAttribute("id") == value && !string.IsNullOrEmpty(element.GetAttribute("name")),
            "object" => element.GetAttribute("name") == value || element.GetAttribute("id") == value,
            _ => false,
        };

    private static DomTestFixture Create(string html)
    {
        var dom = DomTestFixture.Create(html);
        dom.Execute(Setup);
        return dom;
    }
}
