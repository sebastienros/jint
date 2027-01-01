using Jint.Browser.Dom;
using Jint.Browser.Dom.Views;
using Jint.Browser.Runtime;
using Jint.Browser.Styling;
using Jint.HtmlParser;
using Jint.HtmlParser.Css.Media;
using Jint.HtmlParser.Css.Model;
using Jint.HtmlParser.Css.Values;

namespace Jint.Tests.Browser.Layout;

/// <summary>
/// The cascade tries each element only against rules whose selector subject could carry one of its names.
/// These cases are the ones where a name comparison or the subject compound is not what it first seems;
/// a missing match here means the index dropped a rule the matcher would have accepted.
/// </summary>
public class CascadeRuleIndexTests
{
    private static async Task<string> ComputedAsync(string markup, string script)
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(markup);
        return (await page.EvaluateAsync<string>(script))!;
    }

    private const string Hidden = "[...document.querySelectorAll('[data-t]')].map(e => e.getAttribute('data-t') + ':' + getComputedStyle(e).display).join(' ')";

    [Test]
    public async Task QuirksModeIdsAndClassesMatchAcrossAsciiCase()
    {
        var result = await ComputedAsync(
            "<style>.Foo{display:none} #Main{display:none}</style><p class='foo' data-t=c></p><p id='main' data-t=i></p>",
            Hidden);
        result.Should().Be("c:none i:none");
    }

    [Test]
    public async Task HtmlTypeSelectorsIgnoreCaseAndForeignOnesKeepTheirCamelCase()
    {
        var result = await ComputedAsync(
            "<!doctype html><style>SECTION{display:none} foreignObject{display:none}</style>"
            + "<section data-t=h></section><svg><foreignObject data-t=f></foreignObject></svg>",
            Hidden);
        result.Should().Be("h:none f:none");
    }

    [Test]
    public async Task SelectorListsMixingKeyedAndUnkeyedBranchesReachEveryElement()
    {
        var result = await ComputedAsync(
            "<!doctype html><style>.a, :is(i){display:none} #x.y{display:none} span:first-child{display:none}</style>"
            + "<div><b class='a' data-t=a></b><i data-t=is></i><u id='x' class='z y' data-t=idc></u></div><div><span data-t=s></span></div>",
            Hidden);
        result.Should().Be("a:none is:none idc:none s:none");
    }

    [Test]
    public async Task LogicalAndNestedSubjectsAreKeyedByTheNamesInsideThem()
    {
        var result = await ComputedAsync(
            "<!doctype html><style>:is(.a, #b, em){display:none} :where(.c){display:none} :is(:where(.d), .e){display:none}"
            + " .card{ & .t{display:none} &.on{display:none} & > :is(.u, .v){display:none} }"
            + " :is(.x, :not(.y)) > i{display:none}</style>"
            + "<p class='a' data-t=a></p><p id='b' data-t=id></p><em data-t=em></em><p class='c' data-t=c></p>"
            + "<p class='d' data-t=d></p><p class='e' data-t=e></p><p class='f' data-t=f></p>"
            + "<div class='card' data-t=card><span class='t' data-t=t></span><span class='v' data-t=v></span></div>"
            + "<div class='card on' data-t=on></div><div class='on' data-t=offcard></div><span class='t' data-t=stray></span>"
            + "<div class='z'><i data-t=not></i></div><div class='y'><i data-t=y></i></div>",
            Hidden);
        result.Should().Be("a:none id:none em:none c:none d:none e:none f:block card:block t:none v:none"
            + " on:none offcard:block stray:inline not:none y:inline");
    }

    [Test]
    public async Task ClassesSeparatedByAnyAsciiWhitespaceAreIndexed()
    {
        var result = await ComputedAsync(
            "<!doctype html><style>.z{display:none}</style><p class='x\ty\n z\f' data-t=w></p><p class='zz' data-t=n></p>",
            Hidden);
        result.Should().Be("w:none n:block");
    }

    // Selectors 4 §6: an attribute selector compares the attribute's local name ASCII case-insensitively on an HTML
    // element in an HTML document and exactly elsewhere, in any namespace the selector allows. Keyed by that name,
    // every rule below must still reach the elements it matched before, and only those.
    [Test]
    public async Task AttributeKeyedRulesMatchInEveryCaseTheMatcherAccepts()
    {
        var result = await ComputedAsync(
            "<!doctype html><style>[DATA-X]{display:none} [data-y='On' i]{display:none} :is([data-a], [data-b]){display:none}"
            + " [dir=rtl] .in{display:none} *[title]{display:none} [viewBox]{display:none} [*|href]{display:none}</style>"
            + "<p data-x data-t=x></p><p data-y=ON data-t=y></p><p data-y=off data-t=y2></p><p data-b data-t=ab></p>"
            + "<div dir=RTL><span class=in data-t=anc></span></div><div><span class=in data-t=anc2></span></div>"
            + "<p title=t data-t=title></p><p hidden data-t=hidden></p><p hidden=until-found data-t=found></p><p data-t=plain></p>"
            + "<svg viewBox='0 0 1 1' data-t=svg></svg><svg><a xlink:href='#x' data-t=xlink></a></svg>",
            Hidden + " + ' ' + getComputedStyle(document.querySelector('[dir]')).direction");
        result.Should().Be("x:none y:none y2:block ab:none anc:none anc2:inline title:none hidden:none found:block plain:block"
            + " svg:none xlink:none rtl");
    }

    // The UA sheet's [popover], [hidden] and [dir] rules and an author attribute rule are tried on the elements that
    // carry the attribute, in whatever case the matcher accepts, and on no other: an element without it pays them
    // no candidate, no match attempt and no allocation.
    [Test]
    public void AttributeKeyedRulesAreCandidatesOnlyForElementsCarryingTheAttribute()
    {
        using var fixture = DomTestFixture.Create(
            "<!doctype html><style>[DATA-FLAG]{display:none} [viewBox]{display:none} [*|href]{display:none}</style>"
            + "<main><div></div><p title=t></p><span data-flag></span><div popover></div><div POPOVER=manual></div>"
            + "<svg viewBox='0 0 1 1'><g viewBox='0 0 1 1'></g><a xlink:href='#x'></a></svg><ul><li>a</li><li>b</li></ul></main>");
        var document = fixture.Document;
        var work = new CssValueWork(default);
        var userAgent = NativeCssParsing.ApplicableRules(NativeCssBrowserDefaults.Sheet(document, work).Sheet, new CssMediaEnvironment(), work)
            .OfType<CssStyleRule>().ToArray();
        var author = NativeCssParsing.ApplicableRules(NativeCssStyleSheets.Get(document, work).Single().Sheet, new CssMediaEnvironment(), work)
            .OfType<CssStyleRule>().ToArray();
        var popoverRules = userAgent.Where(rule => rule.SelectorText.StartsWith("[popover]", StringComparison.Ordinal)).ToArray();
        popoverRules.Should().HaveCount(2);
        var hiddenRule = userAgent.Single(rule => rule.SelectorText.Contains("[hidden]", StringComparison.Ordinal));
        var dirRules = userAgent.Where(rule => rule.SelectorText.StartsWith("[dir=", StringComparison.Ordinal)).ToArray();
        dirRules.Should().HaveCount(2);

        var diagnostics = new NativeCssQueryDiagnostics(captureDetails: true);
        var traversal = CssCascade.Traversal.For(document, CssCascade.StyleScope.Visibility, diagnostics)!;
        var elements = DomSelectors.QuerySelectorAll(NativeCssStyleSheets.RealmOf(document)!, document, "*");
        foreach (var element in elements) traversal.Of(element).GetPropertyValue("display");
        var record = diagnostics.Queries.Single();

        (long Attempts, long Matches) Tried(CssStyleRule rule) =>
            record.Rules!.TryGetValue(rule, out var tried) ? (tried.Attempts, tried.Matches) : (0, 0);

        foreach (var rule in popoverRules) Tried(rule).Should().Be((2, 2), rule.SelectorText + " is tried on the two popovers alone");
        Tried(hiddenRule).Should().Be((0, 0));
        foreach (var rule in dirRules) Tried(rule).Should().Be((0, 0));
        Tried(author[0]).Should().Be((1, 1), "[DATA-FLAG] reaches data-flag on an HTML element, and nothing else");
        Tried(author[1]).Should().Be((2, 2), "[viewBox] reaches the camel-cased SVG attribute it matches exactly");
        Tried(author[2]).Should().Be((1, 1), "[*|href] reaches xlink:href by its local name");
        record.Elements!.Should().ContainKey(elements[0]);
    }

    [Test]
    public async Task SourceOrderAcrossBucketsIsPreserved()
    {
        var result = await ComputedAsync(
            "<!doctype html><style>.b{color:red} p{color:blue} .a{color:green}</style><p class='b a'>x</p>",
            "getComputedStyle(document.querySelector('p')).color");
        result.Should().Be("rgb(0, 128, 0)");
    }

    [Test]
    public async Task HostAndShadowTreeRulesStillMatchTheirSubjects()
    {
        var result = await ComputedAsync(
            "<!doctype html><div id='host'></div>"
            + "<script>const root = host.attachShadow({mode:'open'});"
            + "root.innerHTML = '<style>:host{visibility:hidden} .inner{display:none}</style><p class=inner></p>';</script>",
            "getComputedStyle(host).visibility + ' ' + getComputedStyle(host.shadowRoot.querySelector('p')).display");
        result.Should().Be("hidden none");
    }

    // Separate getComputedStyle reads share one traversal per document; each input it captured must retire it.
    [Test]
    public async Task ASharedTraversalIsRetiredByEveryInputItCaptured()
    {
        var result = await ComputedAsync(
            "<!doctype html><style>.off{display:none} :focus{display:inline}</style>"
            + "<button id=b data-t=b>x</button><p id=p data-t=p></p>",
            """
            (() => {
              const b = document.getElementById('b'), p = document.getElementById('p');
              const live = getComputedStyle(p), out = [];
              const read = () => out.push(getComputedStyle(b).display + '/' + live.display);
              read();
              p.className = 'off'; read();
              document.styleSheets[0].insertRule('p{visibility:hidden}', 0); out.push(live.visibility);
              document.styleSheets[0].cssRules[1].style.display = 'contents'; read();
              b.focus(); read();
              p.style.display = 'flex'; read();
              return out.join(' ');
            })()
            """);
        result.Should().Be("inline-block/block inline-block/none hidden inline-block/contents inline/contents inline/flex");
    }

    // A document with no browsing context has no page witness; the query's own stamps must retire its traversal.
    [Test]
    public async Task ADocumentWithoutABrowsingContextRetiresItsTraversalOnMutation()
    {
        var result = await ComputedAsync(
            "<!doctype html><p></p>",
            """
            (() => {
              const doc = new DOMParser().parseFromString('<!doctype html><p>x</p>', 'text/html');
              const p = doc.querySelector('p'), out = [getComputedStyle(p).display];
              p.setAttribute('style', 'display:none'); out.push(getComputedStyle(p).display);
              p.style.display = 'flex'; out.push(getComputedStyle(p).display);
              return out.join(' ');
            })()
            """);
        result.Should().Be("block none flex");
    }

    [Test]
    public async Task SinglePropertyLookupResolvesInheritedCustomShorthandAndImportantDeclarations()
    {
        var result = await ComputedAsync(
            """
            <!doctype html>
            <style>
              #parent { color: rgb(10, 20, 30); visibility: hidden; direction: rtl; --accent: 12px; }
              #child { margin: 4px 8px 12px 16px; border-top: 2px solid red; }
              .override { color: rgb(1, 2, 3) !important; }
            </style>
            <div id="parent">
              <span id="child" class="override" style="color: rgb(9, 9, 9)">hi</span>
            </div>
            """,
            """
            (() => {
              const cs = getComputedStyle(document.getElementById('child'));
              return [
                cs.getPropertyValue('color'),
                cs.getPropertyValue('visibility'),
                cs.getPropertyValue('direction'),
                cs.getPropertyValue('--accent').trim(),
                cs.getPropertyValue('margin-top'),
                cs.getPropertyValue('margin-left'),
                cs.getPropertyValue('border-top-width')
              ].join('|');
            })()
            """);

        result.Should().Be("rgb(1, 2, 3)|hidden|rtl|12px|4px|16px|2px");
    }

    [Test]
    public async Task SharedUserAgentDefaultsStayIsolatedAcrossPagesAndAuthorOverrides()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var first = await browser.NewPageAsync();
        await first.SetContentAsync("<style>div { display: inline; } head { display: block; }</style><div id='d'>x</div>");
        (await first.EvaluateAsync<string>("getComputedStyle(document.getElementById('d')).display + ',' + getComputedStyle(document.head).display"))
            .Should().Be("inline,block");

        var second = await browser.NewPageAsync();
        await second.SetContentAsync("<div id='d'>x</div><button id='b'>ok</button>");
        (await second.EvaluateAsync<string>(
            "getComputedStyle(document.getElementById('d')).display + ',' + getComputedStyle(document.getElementById('b')).display + ',' + getComputedStyle(document.head).display"))
            .Should().Be("block,inline-block,none");
    }

    private static string MayHaveHeight(DomTestFixture fixture) => MayHaveHeight(fixture.Document);

    private static string MayHaveHeight(Document document)
    {
        var traversal = CssCascade.Traversal.Current(document);
        return string.Join(' ', Select(document, "[data-t]").Where(traversal.MayHaveAuthoredHeight).Select(element => element.GetAttribute("data-t")));
    }

    private static IReadOnlyList<Element> Select(Document document, string selector) =>
        DomSelectors.QuerySelectorAll(NativeCssStyleSheets.RealmOf(document)!, document, selector);

    [TestCase("", "")]
    [TestCase(".a { width: 10px; line-height: 2; min-height: 5px; max-height: 9px }", "")]
    [TestCase(".a::before { height: 10px }", "", TestName = "A pseudo-element's height is not its element's")]
    [TestCase(".elsewhere .a { height: 10px }", "", TestName = "A rule that needs an ancestor the element lacks")]
    [TestCase("#one { height: 10px }", "one")]
    [TestCase(".a { height: 10px }", "one two")]
    [TestCase("p { height: 10px }", "two")]
    [TestCase("[title] { height: 10px }", "three")]
    [TestCase("* { height: 10px }", "one two three four")]
    [TestCase(":not(.a) { height: 10px }", "one two three four", TestName = "A rule without a key counts for every element")]
    [TestCase("main > .a { height: 10px }", "one two")]
    [TestCase("#one, [title] { height: 10px }", "one three")]
    [TestCase(".a { height: var(--h) }", "one two")]
    [TestCase(".a { HEIGHT: 50% !important }", "one two")]
    [TestCase(".a { he\\69ght: 10px }", "one two")]
    [TestCase(".a { block-size: 10px }", "one two")]
    [TestCase(".a { height: inherit }", "one two")]
    [TestCase("@media all { @layer x { .a { height: 10px } } }", "one two")]
    [TestCase("main { & .a { height: 10px } }", "one two")]
    [TestCase("@scope (main) { .a { height: 10px } }", "one two")]
    public void OnlyElementsARuleMayGiveAHeightMayHaveOne(string css, string expected)
    {
        using var fixture = DomTestFixture.Create("<!doctype html><style>" + css + "</style><main><div id=one class=a data-t=one></div>"
            + "<p class='b a' data-t=two></p><div title=t data-t=three></div><div data-t=four></div></main>");

        MayHaveHeight(fixture).Should().Be(expected);
    }

    [TestCase("height: 10px", true)]
    [TestCase("HEIGHT: 10px", true)]
    [TestCase("color: red; height: var(--h)", true)]
    [TestCase("he\\69ght: 10px", true)]
    [TestCase("block-size: 10px", true)]
    [TestCase("all: inherit", true)]
    [TestCase("color: red", false)]
    [TestCase("", false)]
    public void AnInlineStyleMayGiveItsElementAHeight(string style, bool expected)
    {
        using var fixture = DomTestFixture.Create($"<!doctype html><p style='{style}' data-t=styled></p><p data-t=plain></p>");

        MayHaveHeight(fixture).Should().Be(expected ? "styled" : "");
    }

    // An inline style the query has parsed is asked for its declarations, not for its text.
    [Test]
    public void AnInlineStyleThatWasReadAnswersFromItsDeclarations()
    {
        using var fixture = DomTestFixture.Create("<!doctype html><p style='he\\69ght: 10px' data-t=one></p><p style='line-height: 2' data-t=two></p>");
        var traversal = CssCascade.Traversal.Current(fixture.Document);
        foreach (var element in Select(fixture.Document, "p"))
        {
            traversal.Of(element).GetPropertyValue("display");
        }

        MayHaveHeight(fixture).Should().Be("one");
    }

    // No shorthand of CSS sets a height but `all`, which the parser drops (Jint.HtmlParser/CONTRIBUTING.md), so the
    // cascade gives no height for it either. When the parser keeps it, this has to become "p", and
    // RuleIndex.DeclaresHeight already names it.
    [Test]
    public void ARuleWithAllGivesNoHeightWhileTheParserDropsIt()
    {
        using var fixture = DomTestFixture.Create("<!doctype html><style>p { all: inherit }</style><div style='height:10px'><p data-t=p></p></div>");
        var paragraph = Select(fixture.Document, "p").Single();

        CssCascade.Traversal.Current(fixture.Document).Of(paragraph).GetProperty("height").Text.Should().Be("auto");
        MayHaveHeight(fixture).Should().Be("");
    }

    [Test]
    public async Task AHeightThatComesLaterIsSeen()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<!doctype html><style>.a { color: red }</style><p class=a data-t=one></p><p id=two data-t=two></p><p data-t=three></p>");

        async Task<string> After(string script)
        {
            await page.EvaluateAsync(script);
            return await page.RunOnLoopAsync(engine => MayHaveHeight(PageRuntime.Find(engine)!.Document!));
        }

        (await After("")).Should().Be("");
        (await After("document.styleSheets[0].insertRule('.a { height: 10px }', 0)")).Should().Be("one");
        (await After("const s = document.createElement('style'); s.textContent = '#two { height: 10px }'; document.head.append(s)"))
            .Should().Be("one two");
        (await After("document.styleSheets[0].cssRules[0].style.removeProperty('height')")).Should().Be("two");
        (await After("document.styleSheets[0].cssRules[1].style.height = '5px'")).Should().Be("one two");
        (await After("document.querySelector('[data-t=three]').style.height = '1px'")).Should().Be("one two three");
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public void OneHeightRuleCountsForNoOtherElementAndReadsNoStyle()
    {
        using var fixture = DomTestFixture.Create("<!doctype html><style>.icon { height: 20px }</style><main>"
            + string.Concat(Enumerable.Repeat("<div class=row><span class=label>x</span><i class=icon></i></div>", 50)) + "</main>");
        var diagnostics = new NativeCssQueryDiagnostics(captureDetails: true);
        var traversal = CssCascade.Traversal.For(fixture.Document, CssCascade.StyleScope.Layout, diagnostics)!;
        var elements = Select(fixture.Document, "*");

        var found = elements.Where(traversal.MayHaveAuthoredHeight).ToArray();

        elements.Should().HaveCountGreaterThan(150);
        found.Should().HaveCount(50);
        found.Should().OnlyContain(element => element.GetAttribute("class") == "icon");
        diagnostics.Queries.Single().RuleAttempts.Should().Be(0, "the answer matches no rule");
    }

    // A no must be true: wherever the cascade finds a declaration of a height, the answer is yes.
    [TestCase("<!doctype html>")]
    [TestCase("", TestName = "In quirks mode, where ids and classes ignore case")]
    public void NoElementWithADeclaredHeightAnswersNo(string doctype)
    {
        using var fixture = DomTestFixture.Create(doctype
            + "<style>.Foo { height: 1px } SECTION { height: 1px } foreignObject { height: 1px } :is(.b, #c, em) { height: 1px }"
            + " .card { &.on { height: 1px } & > :is(.u, .v) { height: 1px } } .x + .y { height: 1px } :where(.w) ~ i { height: 1px }"
            + " [viewBox] { height: 1px } [*|href] { height: 1px } @scope (.card) to (.stop) { :scope { height: 1px } .t { height: 1px } }"
            + " main:has(.x) .z { height: 1px }</style><main>"
            + "<p class=foo></p><p class=Foo></p><section></section><p class=b></p><p id=c></p><p id=C></p><em></em>"
            + "<div class='card on'><b class=u></b><b class=t></b><div class=stop><b class=t></b></div></div>"
            + "<p class=x></p><p class=y></p><p class='w\tq'></p><i></i><p class=z></p><p popover></p><p style='height:1px'></p>"
            + "<svg viewBox='0 0 1 1'><foreignObject></foreignObject><a xlink:href='#x'></a></svg></main>");
        var traversal = CssCascade.Traversal.For(fixture.Document)!;
        var answers = Select(fixture.Document, "*")
            .Select(element => (Element: element, May: traversal.MayHaveAuthoredHeight(element))).ToArray();

        var declared = answers.Where(answer => traversal.Of(answer.Element).GetProperty("height").Source is not null).ToArray();

        declared.Length.Should().BeGreaterThan(15);
        declared.Should().OnlyContain(answer => answer.May);
    }

    [Test]
    public async Task HostAndShadowTreeRulesMayGiveAHeight()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<!doctype html><div id=host><b></b></div><div id=other></div>");
        await page.EvaluateAsync("document.getElementById('host').attachShadow({ mode: 'open' }).innerHTML ="
            + " '<style>:host { height: 1px } .inner { height: 1px }</style><p class=inner></p>'");

        var result = await page.RunOnLoopAsync(engine =>
        {
            var document = PageRuntime.Find(engine)!.Document!;
            var traversal = CssCascade.Traversal.Current(document);
            var host = Select(document, "#host").Single();
            var inner = host.AttachedShadowRoot!.ChildNodes.OfType<Element>().Single(element => element.LocalName == "p");
            return (Host: traversal.MayHaveAuthoredHeight(host), Inner: traversal.MayHaveAuthoredHeight(inner),
                HostHeight: traversal.Of(host).GetProperty("height").Text, InnerHeight: traversal.Of(inner).GetProperty("height").Text);
        });

        result.Should().Be((true, true, "1px", "1px"));
        page.Errors.Should().BeEmpty();
    }
}
