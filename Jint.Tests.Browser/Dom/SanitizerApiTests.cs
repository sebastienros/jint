using Jint.Browser.Events;
using Jint.HtmlParser.Sanitization;
using Jint.Tests.Browser.Navigation;

namespace Jint.Tests.Browser.Dom;

using Browser = global::Jint.Browser.Browser;

// HTML §8.6, https://html.spec.whatwg.org/multipage/dynamic-markup-insertion.html#html-sanitization-api;
// upstream wpt sanitizer-api is the conformance source, these pin the Browser projection.
public sealed class SanitizerApiTests
{
    [Test]
    public void SetHtmlUsesTheSafeDefault()
    {
        using var fixture = DomTestFixture.Create("<main></main>");
        fixture.Execute("var m = document.querySelector('main'); m.setHTML(\"<p onclick='x()'>a<script>b</script><b>c</b></p><!--d-->\");");
        fixture.Text("m.innerHTML").Should().Be("<p>a<b>c</b></p>");
    }

    [Test]
    public void SetHtmlUnsafeKeepsEverythingWithoutASanitizer()
    {
        using var fixture = DomTestFixture.Create("<main></main>");
        fixture.Execute("var m = document.querySelector('main'); m.setHTMLUnsafe(\"<p onclick='x()'>a</p><!--d-->\");");
        fixture.Text("m.innerHTML").Should().Be("<p onclick=\"x()\">a</p><!--d-->");
    }

    [Test]
    public async Task SafeMethodsRemoveUnsafeEvenFromAPermissiveSanitizer()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<main></main>");
        await page.EvaluateAsync("""
            var m = document.querySelector('main');
            var s = new Sanitizer({ elements: ['p', 'script'], attributes: ['onclick'] });
            m.setHTML("<p onclick='x()'>a</p><script>b</script>", { sanitizer: s });
            """);
        (await page.EvaluateAsync<string>("m.innerHTML")).Should().Be("<p>a</p>");
        (await page.EvaluateAsync<double>("s.get().elements.length")).Should().Be(2);
        (await page.EvaluateAsync<string>("m.setHTMLUnsafe(\"<p onclick='x()'>a</p><script>b</script><i>c</i>\", { sanitizer: s }), m.innerHTML"))
            .Should().Be("<p onclick=\"x()\">a</p><script>b</script>");
    }

    [Test]
    public async Task SanitizerModifiersAndGet()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<main></main>");
        await page.EvaluateAsync("var s = new Sanitizer({}); s.removeElement('b'); s.replaceElementWithChildren('i'); s.setComments(false);");
        (await page.EvaluateAsync<string>("JSON.stringify(s.get().removeElements)"))
            .Should().Be("[{\"name\":\"b\",\"namespace\":\"http://www.w3.org/1999/xhtml\"}]");
        (await page.EvaluateAsync<bool>("s.get().comments")).Should().BeFalse();
        (await page.EvaluateAsync<string>("var m = document.querySelector('main'); m.setHTMLUnsafe('<b>1</b><i>2</i><!--3-->', { sanitizer: s }); m.innerHTML"))
            .Should().Be("2");
        (await page.EvaluateAsync<bool>("(() => { try { new Sanitizer({ elements: [], removeElements: [] }); return false; } catch (e) { return e instanceof TypeError; } })()"))
            .Should().BeTrue();
    }

    [Test]
    public void ParseHtmlCreatesASanitizedDocument()
    {
        using var fixture = DomTestFixture.Create("<main></main>");
        fixture.Execute("var d = Document.parseHTML('<title>t</title><p>a<script>b</script></p>');");
        fixture.Text("d.body.innerHTML").Should().Be("<p>a</p>");
        fixture.Text("d.title").Should().Be("t");
        fixture.Bool("d instanceof Document && d !== document").Should().BeTrue();
        fixture.Text("Document.parseHTMLUnsafe('<p>a<script>b</script></p>').body.innerHTML").Should().Be("<p>a<script>b</script></p>");
    }

    [Test]
    public void DeclarativeShadowRootsAreParsedSanitizedAndSerialized()
    {
        using var fixture = DomTestFixture.Create("<main></main>");
        fixture.Execute("""
            var m = document.querySelector('main');
            m.setHTML("<div><template shadowrootmode='open' shadowrootserializable><b>x</b><script>y</script></template></div>");
            """);
        fixture.Text("m.firstChild.shadowRoot.innerHTML").Should().Be("<b>x</b>");
        fixture.Text("m.getHTML({ serializableShadowRoots: true })")
            .Should().Be("<div><template shadowrootmode=\"open\" shadowrootserializable=\"\"><b>x</b></template></div>");
        fixture.Text("m.getHTML()").Should().Be("<div></div>");
    }

    private const string Bad = "<img src=x onerror='top.ran = 1'><b onclick='top.ran = 1'>b</b><script>top.ran = 1</script>";

    // Wherever the markup puts its content, the walk looks into every root and every template that it lets stand. The payload
    // loads and runs in a page, so a handler that is left also shows in what ran.
    [TestCase("<template shadowrootmode=open>BAD</template>")]
    [TestCase("<template shadowrootmode=closed>BAD</template>")]
    [TestCase("<template shadowrootmode=open><template shadowrootmode=open>BAD</template></template>")]
    [TestCase("<template shadowrootmode=open><div><template shadowrootmode=open>BAD</template></div></template>")]
    [TestCase("<div><template shadowrootmode=open>BAD</template></div>")]
    [TestCase("<div><template shadowrootmode=closed>BAD</template></div>")]
    [TestCase("<div><template shadowrootmode=open>BAD<div><template shadowrootmode=closed>BAD</template></div></template></div>")]
    [TestCase("<div><template shadowrootmode=open></template><template shadowrootmode=open>BAD</template></div>")]
    [TestCase("<div><template><div><template shadowrootmode=open>BAD</template></div></template></div>")]
    [TestCase("<template><template>BAD</template></template>")]
    [TestCase("<svg><foreignObject><div><template shadowrootmode=open>BAD</template></div></foreignObject></svg>")]
    [TestCase("<svg><template shadowrootmode=open>BAD</template></svg>")]
    [TestCase("<math><mi><div><template shadowrootmode=open>BAD</template></div></mi></math>")]
    [TestCase("<table><template shadowrootmode=open>BAD</template><tr><td><div><template shadowrootmode=open>BAD</template></div></table>")]
    [TestCase("<?start name=a?>BAD<?end?><template for=a>BAD<div><template shadowrootmode=open>BAD</template></div></template>")]
    [TestCase("</div></body></html><template shadowrootmode=open>BAD</template>")]
    public async Task TheSafeMethodsLeaveNoScriptInAnyTree(string markup)
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<div id=light></div><div id=host></div><p id=text></p>");
        var left = await page.EvaluateAsync<string>($$"""
            (() => {
                // Every root is kept as the page gets it, also a closed one: the walk below asks the serializer for them.
                const markup = {{System.Text.Json.JsonSerializer.Serialize(markup.Replace("BAD", Bad, StringComparison.Ordinal))}};
                const serializable = markup.replaceAll('shadowrootmode', 'shadowrootserializable shadowrootmode');
                const all = { sanitizer: {} };
                const root = document.getElementById('host').attachShadow({ mode: 'open', serializable: true });
                const seen = [];
                for (const text of [markup, serializable]) {
                    for (const options of [undefined, all]) {
                        for (const target of [light, root, document.getElementById('text')]) {
                            target.setHTML(text, options);
                            if (target.shadowRoot) seen.push('root on the target');
                            seen.push(target.getHTML({ serializableShadowRoots: true }));
                        }
                        const parsed = Document.parseHTML(text, options);
                        if (parsed.documentElement.shadowRoot) seen.push('root on html');
                        seen.push(parsed.documentElement.getHTML({ serializableShadowRoots: true }));
                    }
                }
                return seen.filter(s => /onerror|onclick|<script|root on/.test(s)).join('\n');
            })()
            """);
        await page.WaitForIdleAsync(TestBudgets.WedgeCeiling);

        left.Should().BeEmpty();
        (await page.EvaluateAsync<string>("typeof ran")).Should().Be("undefined");
    }

    // HTML lets setHTMLUnsafe attach a root to an element in the markup, never to the element that gets the markup. Only the
    // methods of the Sanitizer API allow roots at all.
    [TestCase("q.setHTML(markup, { sanitizer: {} })", "false,true")]
    [TestCase("q.setHTMLUnsafe(markup)", "false,true")]
    [TestCase("q.innerHTML = markup", "false,false")]
    [TestCase("q.insertAdjacentHTML('beforeend', markup)", "false,false")]
    [TestCase("q.firstChild.outerHTML = markup", "false,false")]
    public void ATopLevelTemplateGivesTheElementNoShadowRoot(string insert, string expected)
    {
        using var fixture = DomTestFixture.Create("<main><p></p></main>");
        fixture.Execute($$"""
            var q = document.querySelector('main');
            var markup = "<template shadowrootmode=open><b>x</b></template><div><template shadowrootmode=open><i>y</i></template></div>";
            {{insert}};
            """);
        fixture.Text("[!!q.shadowRoot, !!q.querySelector('div').shadowRoot].join()").Should().Be(expected);
        fixture.Text("q.querySelector('template').content.firstChild.localName + q.querySelector('template').getAttribute('shadowrootmode')")
            .Should().Be("bopen");
    }

    // The parser gives a host its root before the sanitizer runs. A host that is removed, alone or with what is around it,
    // keeps that root, and nothing in it may load or run. The image that stays shows that the page loads images at all.
    [TestCase("<x-y>ROOT</x-y>", "undefined")]
    [TestCase("<x-y>ROOT</x-y>", "{ sanitizer: { removeElements: ['x-y'] } }")]
    [TestCase("<nobr><div>ROOT</div></nobr>", "undefined")]
    [TestCase("<x-y><template shadowrootmode=open><div>ROOT</div></template></x-y>", "undefined")]
    [TestCase("<object><div>ROOT</div></object>", "{ sanitizer: {} }")]
    [TestCase("<div>ROOT</div>", "{ sanitizer: { removeElements: ['div'] } }")]
    [TestCase("<div>ROOT</div>", "{ sanitizer: { replaceWithChildrenElements: ['div'] } }")]
    [TestCase("<div>ROOT</div>", "{ sanitizer: { removeElements: ['div'] } }", "setHTMLUnsafe")]
    public async Task NothingLoadsInTheShadowRootOfARemovedHost(string markup, string options, string method = "setHTML")
    {
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/", "<div id=light></div><div id=host></div>"));
        await fixture.Page.NavigateAsync(fixture.Url("/"));
        await fixture.Page.EvaluateAsync($$"""
            globalThis.ran = 0;
            for (const mode of ['open', 'closed']) {
                const root = `<template shadowrootmode=${mode}><img src="/removed" onerror="top.ran++"><img src="data:image/gif;base64,R0lGODlhAQABAAAAACw=" onload="top.ran++" onerror="top.ran++"><input type=image src="/removed" onload="top.ran++" onerror="top.ran++"><svg><image href="/removed" onload="top.ran++" onerror="top.ran++"></image></svg></template>`;
                const shadow = host.shadowRoot ?? host.attachShadow({ mode: 'open' });
                for (const target of [light, shadow, document.createElement('div')])
                    target.{{method}}({{System.Text.Json.JsonSerializer.Serialize(markup)}}.replace('ROOT', root), {{options}});
            }
            light.setHTML('<section><template shadowrootmode=open><img src="/kept"></template></section>', { sanitizer: {} });
            """);
        await fixture.Page.WaitForNetworkIdleAsync(TestBudgets.WedgeCeiling);

        (await fixture.Page.EvaluateAsync<int>("ran")).Should().Be(0);
        var requested = fixture.Server.Received.Select(request => request.Path).ToArray();
        requested.Should().Contain("/kept").And.NotContain("/removed");
    }

    // A host that stays loads its images, also when the target is in no document.
    [Test]
    public async Task TheShadowRootOfAHostThatStaysLoadsInADetachedTarget()
    {
        await using var fixture = await LoopbackPage.CreateAsync(server => server.MapHtml("/", ""));
        await fixture.Page.NavigateAsync(fixture.Url("/"));
        await fixture.Page.EvaluateAsync("""
            document.createElement('div').setHTML(`<div><template shadowrootmode=open><img src="/kept"></template></div>
                <object><div><template shadowrootmode=open><img src="/removed"></template></div></object>`, { sanitizer: {} });
            """);
        await fixture.Page.WaitForNetworkIdleAsync(TestBudgets.WedgeCeiling);

        fixture.Server.Received.Select(request => request.Path).Should().Contain("/kept").And.NotContain("/removed");
    }

    // The parser gives an inner host its root before the sanitizer runs. Nothing may load or run for what the sanitizer removes.
    [TestCase("undefined", "")]
    [TestCase("{ sanitizer: { removeElements: ['img'] } }", "")]
    [TestCase("{ sanitizer: {} }", "/image.png")]
    public async Task NothingLoadsForWhatTheSanitizerRemovesFromAShadowRoot(string options, string expected)
    {
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/", "<div id=q></div>").MapHtml("/frame", "<script>top.ran = 2</script>"));
        await fixture.Page.NavigateAsync(fixture.Url("/"));
        await fixture.Page.EvaluateAsync($$"""
            q.setHTML(`<div><template shadowrootmode=open><p>kept</p><img src="/image.png" onerror="top.ran = 1">
                <iframe src="/frame"></iframe><script src="/script.js"></script></template></div>`, {{options}})
            """);
        await fixture.Page.WaitForNetworkIdleAsync(TestBudgets.WedgeCeiling);

        (await fixture.Page.EvaluateAsync<string>("q.firstChild.shadowRoot.querySelector('p').textContent + typeof ran")).Should().Be("keptundefined");
        fixture.Server.Received.Select(request => request.Path).Where(path => path is not ("/" or "/favicon.ico"))
            .Should().Equal(expected.Split(',', StringSplitOptions.RemoveEmptyEntries));
    }

    [Test]
    public void SetHtmlOnAScriptElementDoesNothing()
    {
        using var fixture = DomTestFixture.Create("<main></main>");
        fixture.Execute("var sc = document.createElement('script'); sc.setHTML('alert(1)');");
        fixture.Text("sc.textContent").Should().Be("");
    }

    // HTML checks href on every MathML element, with and without the XLink namespace, so its list of navigating URL attributes
    // does not name the MathML a.
    [TestCase("href='/x' hreflang='en' type='t' title='u'", "undefined", "href=\"/x\" hreflang=\"en\" type=\"t\" title=\"u\"")]
    [TestCase("href='javascript:x()' type='t'", "undefined", "type=\"t\"")]
    [TestCase("href=' java&#10;script:x()' type='t'", "undefined", "type=\"t\"")]
    [TestCase("href='javascript:x()' type='t'", "{ sanitizer: {} }", "type=\"t\"")]
    [TestCase("xlink:href='javascript:x()' type='t'", "{ sanitizer: {} }", "type=\"t\"")]
    public void SetHtmlKeepsAMathMlLinkWithoutAJavascriptUrl(string attributes, string options, string expected)
    {
        using var fixture = DomTestFixture.Create("<main></main>");
        fixture.Execute($$"""
            var m = document.querySelector('main');
            m.setHTML("<math><a {{attributes}}><mi>b</mi></a></math>", {{options}});
            """);
        fixture.Text("m.innerHTML").Should().Be($"<math><a {expected}><mi>b</mi></a></math>");
    }

    // Jint runs none of these. A browser that shows the sanitized markup does.
    [TestCase("onanimationstart")]
    [TestCase("ongotpointercapture")]
    [TestCase("onlostpointercapture")]
    [TestCase("onpointerrawupdate")]
    [TestCase("onfullscreenchange")]
    [TestCase("onwebkitanimationend")]
    [TestCase("onbegin")]
    [TestCase("onend")]
    [TestCase("onrepeat")]
    [TestCase("onfocusin")]
    [TestCase("onbeforecopy")]
    [TestCase("oncontentvisibilityautostatechange")]
    [TestCase("ongesturestart")]
    [TestCase("onbeforescriptexecute")]
    [TestCase("onsnapchanged")]
    public void SetHtmlRemovesTheHandlersOfOtherSpecifications(string name)
    {
        using var fixture = DomTestFixture.Create("<main></main>");
        fixture.Execute($$"""
            var m = document.querySelector('main');
            m.setHTML('<p {{name}}="x()" title="t">a</p><svg><set {{name}}="x()"></set></svg>', { sanitizer: {} });
            """);
        fixture.Text("m.innerHTML").Should().Be("<p title=\"t\">a</p><svg><set></set></svg>");
    }

    [Test]
    public void SanitizerHandlerListCoversEveryBrowserEventHandlerAttribute()
    {
        var sanitizer = new HashSet<string>(SanitizerBuiltins.EventHandlerContentAttributes, StringComparer.Ordinal);
        var missing = EventHandlerContentAttributes.ElementHandlers
            .Concat(EventHandlerContentAttributes.BodyHandlersOwnedByTheWindow)
            .Concat(EventHandlerContentAttributes.TouchHandlers)
            .Select(type => "on" + type)
            .Where(name => !sanitizer.Contains(name))
            .ToArray();
        missing.Should().BeEmpty("the safe sanitizer must strip every handler the Browser would compile");
    }
}
