using Jint.Browser;
using Jint.Browser.Dom;
using Jint.Browser.Dom.Views;
using Jint.Browser.Runtime;

namespace Jint.Tests.Browser.Layout;

/// <summary>
/// The flat box model, as a page reads it.
/// </summary>
/// <remarks>
/// <para>
/// Every assertion here is arithmetic on one number — the row height — and on tree order, which is the whole
/// point of the model: a client and a page can both work out where a box will be without a layout engine
/// having laid anything out. The document a <c>SetContentAsync</c> produces is
/// <c>html &gt; head, body &gt; …</c>, and <c>&lt;head&gt;</c> is not rendered, so the first three rows are
/// always <c>html</c>, <c>body</c> and whatever the fixture put first in the body.
/// </para>
/// <para>
/// The viewport is small on purpose in the scrolling tests: a document has to be taller than its window
/// before a scroll offset can be anything but zero.
/// </para>
/// </remarks>
public class FlatLayoutTests
{
    private const int Row = 16;

    [Test]
    public async Task NearestScrollOfAVisibleTargetDoesNotPrepareUnrelatedHitTestBoxes()
    {
        await using var browser = new global::Jint.Browser.Browser(
            new BrowserOptions { Viewport = new Viewport(800, 64) });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<style>#unrelated{display:block}</style><button id='target'>Save</button>"
            + "<main id='unrelated'>" + string.Concat(Enumerable.Repeat("<div>row</div>", 100)) + "</main>");
        var used = await page.RunOnLoopAsync(engine =>
        {
            var runtime = PageRuntime.Find(engine)!;
            var document = runtime.Document!;
            var tracker = new CssRuleUsageTracker();
            tracker.Rebind(document);
            CssRuleUsage.Arm(tracker);
            try
            {
                runtime.Layout.ScrollIntoView(DomDocumentReads.ById(runtime.Dom, document, "target")!, "nearest");
                return tracker.TakeDelta().Select(rule => rule.SelectorText).ToArray();
            }
            finally { CssRuleUsage.Disarm(tracker); }
        });
        used.Should().NotContain("#unrelated");
        (await page.EvaluateAsync<double>("scrollY")).Should().Be(0);
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task TargetScrollClampsAfterDocumentShrinkAndHandlesNonfiniteOffsets()
    {
        await using var browser = new global::Jint.Browser.Browser(
            new BrowserOptions { Viewport = new Viewport(800, 64) });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Rows(20));
        (await page.EvaluateAsync<string>("""
            (() => {
              const out=[];
              scrollTo(0, Infinity); out.push(scrollY);
              scrollTo(0, NaN); out.push(scrollY);
              scrollTo(0, -Infinity); out.push(scrollY);
              scrollTo(0, 1000); out.push(scrollY);
              document.body.innerHTML='<button id="short">Save</button>';
              document.getElementById('short').scrollIntoView({block:'nearest'});
              out.push(scrollY);
              return out.join(',');
            })()
            """)).Should().Be("288,0,0,288,0");
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task AnUnscrolledRectangleDoesNotMatchUnrelatedDocumentBranches()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<style>#unrelated { display: block }</style><button id='target'>Save</button>"
            + "<main id='unrelated'>" + string.Concat(Enumerable.Repeat("<div>row</div>", 100)) + "</main>");

        var result = await page.RunOnLoopAsync(engine =>
        {
            var runtime = PageRuntime.Find(engine)!;
            var document = runtime.Document!;
            var tracker = new CssRuleUsageTracker();
            tracker.Rebind(document);
            CssRuleUsage.Arm(tracker);
            try
            {
                var box = runtime.Layout.ClientBoxOf(DomDocumentReads.ById(runtime.Dom, document, "target")!)!.Value;
                return (box.Height, runtime.Layout.ScrollY, Used: tracker.TakeDelta().Select(rule => rule.SelectorText).ToArray());
            }
            finally
            {
                CssRuleUsage.Disarm(tracker);
            }
        });

        result.Height.Should().Be(Row);
        result.ScrollY.Should().Be(0);
        result.Used.Should().NotContain("#unrelated", "an unscrolled leaf's rectangle needs no document-height clamp");
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task ARectangleCoveringTheViewportDoesNotMeasureAnUnrelatedFlexSubtreeToClampScroll()
    {
        await using var browser = new global::Jint.Browser.Browser(
            new BrowserOptions { Viewport = new Viewport(800, 64) });
        var page = await browser.NewPageAsync();
        var rows = string.Concat(Enumerable.Repeat("<div>row</div>", 100));
        await page.SetContentAsync("<style>#unrelated-child { display:block }</style>"
            + "<main style='display:flex;align-items:flex-start'><aside><div id='unrelated-child'>" + rows
            + "</div></aside><section id='target'>" + rows + "</section></main>");
        await page.EvaluateAsync("scrollTo(0, 500)");

        var result = await page.RunOnLoopAsync(engine =>
        {
            var runtime = PageRuntime.Find(engine)!;
            var document = runtime.Document!;
            var tracker = new CssRuleUsageTracker();
            tracker.Rebind(document);
            CssRuleUsage.Arm(tracker);
            try
            {
                var box = runtime.Layout.ClientBoxOf(DomDocumentReads.ById(runtime.Dom, document, "target")!)!.Value;
                return (box.Bottom, runtime.Layout.ScrollY, Used: tracker.TakeDelta().Select(rule => rule.SelectorText).ToArray());
            }
            finally
            {
                CssRuleUsage.Disarm(tracker);
            }
        });

        result.Bottom.Should().BeGreaterThan(64);
        result.ScrollY.Should().Be(500);
        result.Used.Should().NotContain("#unrelated-child", "the requested box already proves the scroll offset remains valid");
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task AHiddenRectangleStillClampsScrollAfterTheDocumentShrinks()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<main id='content'>"
            + string.Concat(Enumerable.Repeat("<div>row</div>", 100)) + "</main>");
        await page.EvaluateAsync("scrollTo(0, 500)");
        (await page.EvaluateAsync<double>("scrollY")).Should().Be(500);
        await page.EvaluateAsync("document.getElementById('content').hidden = true; document.getElementById('content').getBoundingClientRect()");
        (await page.EvaluateAsync<double>("scrollY")).Should().Be(0);
    }

    [TestCase("block")]
    [TestCase("flex")]
    public async Task PlacingBeforeClampingAgreesWithTheFullLayoutAfterMutations(string display)
    {
        await using var browser = new global::Jint.Browser.Browser(
            new BrowserOptions { Viewport = new Viewport(800, 64) });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync($"<main style='display:{display};align-items:center'>"
            + "<section id='content'>" + string.Concat(Enumerable.Repeat("<div>row</div>", 100))
            + "</section><button id='target'>Save</button></main>");

        foreach (var mutation in new[] { "", "document.getElementById('content').innerHTML = '<span>short</span>'",
                     "document.getElementById('target').hidden = true" })
        {
            await page.EvaluateAsync("scrollTo(0, 500);" + mutation);
            await page.RunOnLoopAsync(engine =>
            {
                var runtime = PageRuntime.Find(engine)!;
                var target = DomDocumentReads.ById(runtime.Dom, runtime.Document!, "target")!;
                var box = runtime.Layout.ClientBoxOf(target);
                var scroll = runtime.Layout.ScrollY;
                var full = runtime.Layout.Current();
                box.Should().Be(full.ClientBoxOf(target));
                runtime.Layout.ScrollY.Should().Be(scroll);
                return true;
            });
        }
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task AFailedRootComputationDoesNotForgetThatTheCascadePreviouslyAnswered()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<style>.gone { display: none }</style><button class='gone' id='target'>Save</button>");

        (await page.EvaluateAsync<string>(
            """
            (() => {
              const target = document.getElementById('target');
              const before = target.getBoundingClientRect().height;
              document.documentElement.style.width = '20ch';
              return before + ',' + target.getBoundingClientRect().height;
            })()
            """)).Should().Be("0,0");
        page.Errors.Should().BeEmpty();
    }

    [TestCase("target.classList.add('gone')")]
    [TestCase("target.style.display = 'none'")]
    [TestCase("target.hidden = true")]
    [TestCase("document.body.setAttribute('data-hide', '')")]
    [TestCase("document.querySelector('style').textContent = '.target { display: none }'")]
    [TestCase("document.styleSheets[0].insertRule('.target { display: none }', 0)")]
    [TestCase("document.styleSheets[0].cssRules[0].selectorText = '.target'")]
    [TestCase("document.getElementById('trigger').addEventListener('focus', () => target.style.display = 'none'); document.getElementById('trigger').focus()")]
    [TestCase("document.getElementById('trigger').checked = true")]
    [TestCase("document.getElementById('hidden-parent').appendChild(target)")]
    public async Task ANewQuerySeesMutationsAndControlStateWithinTheSameTurn(string mutation)
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(
            """
            <style>
              .unmatched { display: none }
              .gone, [data-hide] .target, input:focus ~ .target, input:checked ~ .target { display: none }
            </style>
            <input id="trigger" type="checkbox"><button id="target" class="target">Save</button>
            <div id="hidden-parent" hidden></div>
            """);

        (await page.EvaluateAsync<string>(
            $$"""
            (() => {
              const target = document.getElementById('target');
              const dimensions = () => [
                target.clientWidth, target.clientHeight, target.offsetWidth, target.offsetHeight,
                target.scrollWidth, target.scrollHeight, getComputedStyle(target).width, getComputedStyle(target).height,
                target.offsetParent !== null
              ].join(',');
              const before = target.getBoundingClientRect().height;
              const sizesBefore = dimensions();
              {{mutation}};
              return before + ',' + target.getBoundingClientRect().height + '|' + sizesBefore + '|' + dimensions();
            })()
            """)).Should().Be("16,0|1280,16,1280,16,1280,16,1280px,16px,true|0,0,0,0,0,0,auto,auto,false");
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task ANewQuerySeesRuleDeletionAndViewportChanges()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(
            """
            <style>
              button { display: none }
              @media (max-width: 600px) { button { display: none } }
            </style>
            <button id="target">Save</button>
            """);

        (await page.EvaluateAsync<string>(
            """
            (() => {
              const target = document.getElementById('target');
              const before = target.getBoundingClientRect().height;
              document.styleSheets[0].deleteRule(0);
              return before + ',' + target.getBoundingClientRect().height;
            })()
            """)).Should().Be("0,16");

        (await page.RunOnLoopAsync(engine =>
        {
            var runtime = PageRuntime.Find(engine)!;
            var before = runtime.Layout.Current().Count;
            page.Emulation.SetViewport(new Viewport(400, 800), runtime);
            return before - runtime.Layout.Current().Count;
        })).Should().Be(1);
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task EveryRenderedElementOwnsOneRowAndAContainerSpansItsSubtree()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync("<div id='outer'><span id='inner'>hello</span></div>");

        // html, body, div, span: four rendered elements, so the document is four rows tall.
        (await Rect(page, "document.documentElement")).Should().Be($"0,0,1280,{4 * Row}");
        (await Rect(page, "document.body")).Should().Be($"0,{Row},1280,{3 * Row}");
        (await Rect(page, "document.getElementById('outer')")).Should().Be($"0,{2 * Row},1280,{2 * Row}");
        (await Rect(page, "document.getElementById('inner')")).Should().Be($"0,{3 * Row},1280,{Row}");
    }

    /// <summary>
    /// One model answers every reader of a box: what the host reads, what script reads, what an observer reports and what
    /// a pointer hits. Edge puts the button at the same x.
    /// </summary>
    [TestCase("<div style='padding-left:40px'>{0}</div>", 40, 1240)]
    [TestCase("<div style='padding-right:40px'>{0}</div>", 0, 1240)]
    [TestCase("<div style='border:3px solid'>{0}</div>", 3, 1274)]
    [TestCase("<div style='border-left:3px solid;padding:0 5px 0 10%'>{0}</div>", 131, 1144)]
    [TestCase("<div style='padding-left:40px;width:300px'>{0}</div>", 40, 300)]
    public async Task EveryReaderOfABoxInsideAPaddedParentAgrees(string parent, double x, double width)
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<body style='margin:0'>" + string.Format(parent, "<div id=target>go</div>"));

        var box = (await page.BoundingBoxAsync("#target"))!.Value;
        (box.X, box.Width).Should().Be((x, width));
        (await Rect(page, "document.getElementById('target')")).Should().Be($"{box.X},{box.Y},{box.Width},{box.Height}");
        await page.EvaluateAsync("""
            new IntersectionObserver(entries => {
              const r = entries[0].boundingClientRect;
              window.observed = [r.x, r.y, r.width, r.height].join();
            }).observe(document.getElementById('target'));
            document.addEventListener('mousedown', e => window.pressed = e.target.id);
            void 0
            """);
        (await page.EvaluateAsync<string>("observed")).Should().Be($"{box.X},{box.Y},{box.Width},{box.Height}");

        foreach (var (at, hit) in new[] { (box.X - 1, false), (box.X, true), (box.X + box.Width - 1, true), (box.X + box.Width, false) })
        {
            if (at is < 0 or >= 1280) continue;
            await page.MouseMoveAsync(at, box.Y + 1);
            await page.MouseDownAsync();
            await page.MouseUpAsync();
            (await page.EvaluateAsync<string>("pressed")).Should().Be(hit ? "target" : "", $"the press is at {at}");
            (await page.RunOnLoopAsync(engine => PageRuntime.Find(engine)!.Layout.Current().ElementFromPoint(at, box.Y + 1)?.GetAttribute("id")))
                .Should().Be(hit ? "target" : null, $"a finger is at {at}");
        }

        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task SizeOnlyQueriesMeasureLiveSubtreesAndZeroWidthViewports()
    {
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { Viewport = new Viewport(800, 64) });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<div id='target'><span>first</span></div><aside><p>unrelated</p></aside>");

        (await page.EvaluateAsync<string>(
            """
            (() => {
              const target = document.getElementById('target');
              const sizes = () => [
                target.clientWidth, target.clientHeight, target.offsetWidth, target.offsetHeight,
                target.scrollWidth, target.scrollHeight, getComputedStyle(target).width, getComputedStyle(target).height
              ].join(',');
              const before = sizes();
              target.appendChild(document.createElement('span'));
              const appended = sizes();
              target.firstChild.style.display = 'none';
              return [before, appended, sizes()].join('|');
            })()
            """)).Should().Be(
                "800,32,800,32,800,32,800px,32px|800,48,800,48,800,48,800px,48px|800,32,800,32,800,32,800px,32px");

        await page.RunOnLoopAsync(engine =>
        {
            page.Emulation.SetViewport(new Viewport(0, 64), PageRuntime.Find(engine));
            return 0;
        });
        (await page.EvaluateAsync<string>("getComputedStyle(document.getElementById('target')).width")).Should().Be("0px");
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task BoxesNestAndNeverStraddle()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync("<div id='a'><p id='b'></p><p id='c'></p></div><div id='d'></div>");

        var nested = await page.EvaluateAsync<bool>(
            """
            (() => {
              const box = id => document.getElementById(id).getBoundingClientRect();
              const inside = (child, parent) => child.top >= parent.top && child.bottom <= parent.bottom;
              const a = box('a'), b = box('b'), c = box('c'), d = box('d');
              return inside(b, a) && inside(c, a) && b.bottom <= c.top && a.bottom <= d.top;
            })()
            """);

        nested.Should().BeTrue("a container's box covers its subtree and two siblings never overlap");
    }

    [Test]
    public async Task AnElementWithNoBoxAnswersZerosAndNoClientRects()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync(
            """
            <div id="shown">a</div>
            <div id="hidden" hidden><span id="child">b</span></div>
            <div id="none" style="display: none">c</div>
            <script id="code">void 0;</script>
            """);

        foreach (var id in new[] { "hidden", "child", "none", "code" })
        {
            (await Rect(page, $"document.getElementById('{id}')")).Should().Be("0,0,0,0", "'{0}' is not rendered", id);
            (await page.EvaluateAsync<int>($"document.getElementById('{id}').getClientRects().length"))
                .Should().Be(0, "'{0}' has no box, so it covers no client rectangles", id);
            (await page.EvaluateAsync<int>($"document.getElementById('{id}').offsetHeight")).Should().Be(0);
        }

        // And the one that is rendered still is, on the row right after the body.
        (await Rect(page, "document.getElementById('shown')")).Should().Be($"0,{2 * Row},1280,{Row}");
    }

    /// <summary>
    /// https://www.w3.org/TR/CSS2/visufx.html#visibility — a <c>visibility: hidden</c> box is invisible but
    /// still affects layout, so hiding one moves nothing after it; a hit test passes through it.
    /// </summary>
    [Test]
    public async Task AnInvisibleBoxKeepsItsPlaceAndIsNotHit()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync(
            """
            <div id="wrapper"><div id="invisible" style="visibility: hidden">d</div></div>
            <div id="overlay" style="position: absolute; visibility: hidden">out of flow</div>
            <div id="layer" style="visibility: hidden"><span id="caret" style="position: absolute">|</span></div>
            <div id="after">e</div>
            """);

        (await Rect(page, "document.getElementById('invisible')")).Should().Be($"0,{3 * Row},1280,{Row}");
        (await page.EvaluateAsync<int>("document.getElementById('invisible').getClientRects().length")).Should().Be(1);

        // An out-of-flow one takes no space in a browser, so it has no rows to keep.
        (await page.EvaluateAsync<int>("document.getElementById('overlay').getClientRects().length")).Should().Be(0);

        // One hidden with its layer keeps its rows, as the layer does, so showing the layer moves nothing.
        (await page.EvaluateAsync<int>("document.getElementById('caret').getClientRects().length")).Should().Be(1);
        (await Rect(page, "document.getElementById('after')")).Should().Be($"0,{6 * Row},1280,{Row}");
        (await page.EvaluateAsync<string>($"document.elementFromPoint(640, {3.5 * Row}).id")).Should().Be("wrapper");

        // Showing it again moves nothing either.
        await page.EvaluateAsync("document.getElementById('invisible').style.visibility = 'visible'; document.getElementById('layer').style.visibility = 'visible'");
        (await Rect(page, "document.getElementById('after')")).Should().Be($"0,{6 * Row},1280,{Row}");
        (await page.EvaluateAsync<string>($"document.elementFromPoint(640, {3.5 * Row}).id")).Should().Be("invisible");
    }

    /// <summary>
    /// https://www.w3.org/TR/CSS2/visudet.html#abs-non-replaced-height — an absolutely positioned box with its
    /// top and bottom set and an auto height ends its bottom offset above its containing block's bottom: a
    /// caption laid over a card's artwork with <c>inset: 1rem 1rem 3.25rem</c> stays clear of the badge below it.
    /// </summary>
    [TestCase("0", 0)]
    [TestCase("48px", 48)]
    [TestCase("3rem", 48)]
    [TestCase("25%", 48)]
    public async Task AStretchedPositionedBoxEndsAtItsBottomOffset(string bottom, int offset)
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync(
            $"""
            <div id="host" style="position: relative"><div id="layer" style="position: absolute; top: 0; bottom: {bottom}">x</div>{Rows(10)}</div>
            """);

        // The host is its own row, the layer's and ten more: 192 px, of which 25% is 48 px.
        var host = await page.EvaluateAsync<double>("document.getElementById('host').getBoundingClientRect().bottom");
        var layer = await page.EvaluateAsync<double>("document.getElementById('layer').getBoundingClientRect().bottom");
        (await page.EvaluateAsync<double>("document.getElementById('host').getBoundingClientRect().height")).Should().Be(12 * Row);
        layer.Should().Be(host - offset);
    }

    /// <summary>
    /// A radio laid over its label with <c>position: absolute; inset: 0; height: 100%</c>, beside the label's icon,
    /// as on a sort control: the flat model stacks the two in rows, and its hit test does not paint a positioned
    /// box above the content after it, so the radio keeps its own row and a click on it reaches it.
    /// </summary>
    [Test]
    public async Task AnInputLaidOverItsLabelWithAPercentageHeightStaysClickable()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync(
            """
            <label style="position: relative; display: grid; width: 1.75rem; height: 1.75rem">
              <input type="radio" id="radio" name="sort" style="position: absolute; inset: 0; width: 100%; height: 100%; margin: 0; opacity: 0">
              <span id="icon" style="display: block; width: 18px; height: 18px">i</span>
            </label>
            """);

        await page.ClickAsync("#radio");
        (await page.EvaluateAsync<bool>("document.getElementById('radio').checked")).Should().BeTrue();
    }

    /// <summary>
    /// https://www.w3.org/TR/CSS2/visudet.html#abs-non-replaced-width — an absolutely positioned box takes its
    /// width, min-width and max-width in any unit getComputedStyle resolves to pixels, not only in px: a dropdown
    /// panel with <c>width: 15rem</c> is 240 px wide rather than shrinking to one row.
    /// </summary>
    [TestCase("width: 15rem", 240)]
    [TestCase("width: calc(10rem + 16px)", 176)]
    [TestCase("width: 15rem; max-width: calc(100vw - 1200px)", 80)]
    [TestCase("width: 2px; min-width: 20vw", 256)]
    [TestCase("width: 10em; font-size: 20px", 200)]
    public async Task APositionedBoxTakesItsWidthInAnyAbsoluteUnit(string style, int width)
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync(
            $"""
            <div style="position: relative"><span>anchor</span><div id="panel" style="position: absolute; top: 100%; left: 0; {style}">menu</div></div>
            """);

        (await page.EvaluateAsync<double>("document.getElementById('panel').getBoundingClientRect().width")).Should().Be(width);
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/rendering.html#the-details-and-summary-elements — a closed
    /// <c>&lt;details&gt;</c> shows its summary alone: its content is <c>content-visibility: hidden</c>, so it is
    /// neither hit nor visible to <c>checkVisibility()</c>, and the details is no taller than its summary. A
    /// second summary is content like the rest. Opening it, by script or by a click on its summary, gives the
    /// content its rows again.
    /// </summary>
    [Test]
    public async Task AClosedDetailsShowsOnlyItsSummary()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync(
            """
            <details id="details"><summary id="summary">Language</summary><div id="panel"><label><input type="checkbox" id="box"> C#</label></div><summary id="second">More</summary></details>
            <div id="after">after</div>
            """);

        // html, body, details, its summary, then what follows.
        (await Rect(page, "document.getElementById('after')")).Should().Be($"0,{4 * Row},1280,{Row}");
        (await Rect(page, "document.getElementById('details')")).Should().Be($"0,{2 * Row},1280,{2 * Row}");
        (await page.EvaluateAsync<int>("document.getElementById('panel').getClientRects().length")).Should().Be(0);
        (await page.EvaluateAsync<int>("document.getElementById('second').getClientRects().length")).Should().Be(0);
        (await page.EvaluateAsync<bool>("document.getElementById('box').checkVisibility()")).Should().BeFalse();
        (await page.EvaluateAsync<bool>("document.getElementById('summary').checkVisibility()")).Should().BeTrue();
        (await page.EvaluateAsync<string>($"document.elementFromPoint(640, {3.5 * Row}).id")).Should().Be("summary");
        (await page.EvaluateAsync<string>($"document.elementFromPoint(640, {4.5 * Row}).id")).Should().Be("after");

        // Opened by script: details, summary, panel, label, checkbox, second summary.
        await page.EvaluateAsync("document.getElementById('details').open = true");
        (await Rect(page, "document.getElementById('after')")).Should().Be($"0,{8 * Row},1280,{Row}");
        (await page.EvaluateAsync<bool>("document.getElementById('box').checkVisibility()")).Should().BeTrue();
        (await page.EvaluateAsync<string>($"document.elementFromPoint(640, {4.5 * Row}).id")).Should().NotBe("after");

        // Closed and opened again by its summary's activation behaviour.
        await page.EvaluateAsync("document.getElementById('details').removeAttribute('open')");
        (await Rect(page, "document.getElementById('after')")).Should().Be($"0,{4 * Row},1280,{Row}");
        await page.ClickAsync("#summary");
        (await page.EvaluateAsync<bool>("document.getElementById('details').open")).Should().BeTrue();
        (await Rect(page, "document.getElementById('after')")).Should().Be($"0,{8 * Row},1280,{Row}");
    }

    /// <summary>
    /// A closed dropdown's absolutely positioned panel lies over the open dropdown beside it, as on a filter bar
    /// whose panels sit at their details' left edge: a click on the open panel's checkbox reaches the checkbox.
    /// </summary>
    [Test]
    public async Task AClosedDetailsPanelDoesNotInterceptAClickOnTheOpenOne()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync(
            """
            <style>.bar { display: flex } details { position: relative; width: 50px } .panel { position: absolute; top: 100%; left: 0; width: 200px }</style>
            <div class="bar">
              <details open><summary>Type</summary><div class="panel"><label><input type="checkbox" id="quickstart"> Quickstart</label></div></details>
              <details id="language"><summary>Language</summary><div class="panel" id="closed"><label><input type="checkbox"> C#</label><label><input type="checkbox"> Go</label></div></details>
            </div>
            """);

        await page.ClickAsync("#quickstart");
        (await page.EvaluateAsync<bool>("document.getElementById('quickstart').checked")).Should().BeTrue();
        (await page.EvaluateAsync<int>("document.getElementById('closed').getClientRects().length")).Should().Be(0);
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/rendering.html#hidden-elements — the <c>hidden</c> attribute is the UA
    /// sheet's <c>display: none</c>, which an author rule overrides: a search box shown while the page loads with
    /// <c>display: block !important</c> keeps its box, and <c>checkVisibility()</c> says so. A plain
    /// <c>hidden</c>, and <c>hidden="until-found"</c> (content-visibility: hidden), still have none.
    /// </summary>
    [Test]
    public async Task AnAuthorRuleOverridesTheHiddenAttribute()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync(
            """
            <style>.loading[hidden] { display: block !important }</style>
            <div id="shown" class="loading" hidden>search</div>
            <div id="gone" hidden>gone</div>
            <div id="found" hidden="until-found">found</div>
            <div id="after">after</div>
            """);

        (await Rect(page, "document.getElementById('shown')")).Should().Be($"0,{2 * Row},1280,{Row}");
        (await Rect(page, "document.getElementById('after')")).Should().Be($"0,{3 * Row},1280,{Row}");
        (await page.EvaluateAsync<int>("document.getElementById('gone').getClientRects().length")).Should().Be(0);
        (await page.EvaluateAsync<int>("document.getElementById('found').getClientRects().length")).Should().Be(0);
        (await page.EvaluateAsync<bool>("document.getElementById('shown').checkVisibility()")).Should().BeTrue();
        (await page.EvaluateAsync<bool>("document.getElementById('gone').checkVisibility()")).Should().BeFalse();

        // Without the author rule the attribute hides it again.
        await page.EvaluateAsync("document.getElementById('shown').classList.remove('loading')");
        (await page.EvaluateAsync<int>("document.getElementById('shown').getClientRects().length")).Should().Be(0);
        (await Rect(page, "document.getElementById('after')")).Should().Be($"0,{2 * Row},1280,{Row}");
    }

    /// <summary>
    /// https://drafts.csswg.org/css-sizing-4/#aspect-ratio — a box with an authored aspect ratio and an auto height
    /// is its used width divided by the ratio, reported exactly, and takes the rows that height covers: a card's
    /// 16:9 image header as wide as the card. Taller content still wins, and an authored height is kept.
    /// </summary>
    [TestCase("aspect-ratio: 16 / 9", 180)]
    [TestCase("aspect-ratio: 16/9", 180)]
    [TestCase("aspect-ratio: auto 2 / 1", 160)]
    [TestCase("aspect-ratio: 1.6", 200)]
    [TestCase("aspect-ratio: 10", 48)]
    [TestCase("aspect-ratio: 16 / 9; height: 40px", 48)]
    public async Task AnAspectRatioGivesABoxItsHeight(string style, double height)
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync(
            $"""
            <div style="width: 320px"><div id="art" style="{style}"><b>a</b><b>b</b></div><p id="after">after</p></div>
            """);

        // html, body, the card, then the header at 3 rows; its content is three rows (48 px).
        (await Rect(page, "document.getElementById('art')")).Should().Be($"0,{3 * Row},320,{height}");
        // What follows it starts where it ends.
        (await Rect(page, "document.getElementById('after')")).Should().Be($"0,{(3 * Row) + height},320,{Row}");
        (await page.EvaluateAsync<string>($"document.elementFromPoint(100, {(3 * Row) + height + 4}).id")).Should().Be("after");

        // The space below its content is the header's own.
        if (height > 3 * Row)
        {
            (await page.EvaluateAsync<string>($"document.elementFromPoint(100, {(3 * Row) + height - 4}).id")).Should().Be("art");
        }
    }

    /// <summary>
    /// https://www.w3.org/TR/CSS2/visudet.html#abs-non-replaced-height — an absolutely positioned box with a
    /// <c>top</c> sits that far below its containing block's top, and one with only a <c>bottom</c> ends that far
    /// above its bottom, its descendants with it: badges laid along the bottom of a card's 16:9 header. One the
    /// inset would move out of its containing block — a dropdown panel at <c>top: 100%</c> — keeps its row.
    /// </summary>
    [Test]
    public async Task AnAbsoluteBoxIsPlacedByItsVerticalInsetInsideItsContainingBlock()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync(
            """
            <div style="width: 320px"><div id="art" style="position: relative; aspect-ratio: 16 / 9">
              <div id="caption" style="position: absolute; top: 40px">caption</div>
              <div id="badges" style="position: absolute; bottom: 12px; left: 12px"><span id="kind">kind</span></div>
              <div id="menu" style="position: absolute; top: 100%">menu</div>
            </div></div>
            """);

        // html, body, the card, then the header at 48 px, 180 px tall.
        (await Rect(page, "document.getElementById('art')")).Should().Be($"0,{3 * Row},320,180");
        (await page.EvaluateAsync<double>("document.getElementById('caption').getBoundingClientRect().top")).Should().Be((3 * Row) + 40);

        // The badges are two rows: their own and the kind's. They end 12 px above the header's bottom.
        var bottom = (3 * Row) + 180 - 12;
        (await page.EvaluateAsync<double>("document.getElementById('badges').getBoundingClientRect().bottom")).Should().Be(bottom);
        (await page.EvaluateAsync<double>("document.getElementById('kind').getBoundingClientRect().top")).Should().Be(bottom - Row);
        (await page.EvaluateAsync<string>($"document.elementFromPoint(20, {bottom - 4}).id")).Should().Be("kind");

        // top: 100% would put it below the header, so it keeps its row, the header's fourth.
        (await page.EvaluateAsync<double>("document.getElementById('menu').getBoundingClientRect().top")).Should().Be((3 * Row) + (4 * Row));
    }

    /// <summary>
    /// https://www.w3.org/TR/CSS2/visudet.html#containing-block-details — a box's children are laid out in its
    /// content box, inset by its left and right padding and border, and an authored width sizes the content under
    /// the initial <c>box-sizing: content-box</c> and the whole box under <c>border-box</c>. A border with no style
    /// draws nothing and insets nothing.
    /// </summary>
    [Test]
    public async Task ChildrenAreLaidOutInTheirParentsContentBox()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync(
            """
            <div id="card" style="width: 20rem; border: 1px solid; padding: 0 1rem"><p id="copy">copy</p></div>
            <div id="sized" style="width: 100px; padding: 0 10px; border-left: 2px solid">x</div>
            <div id="sizedBox" style="box-sizing: border-box; width: 100px; padding: 0 10px"><b id="inner">x</b></div>
            <div id="unstyled" style="border-left-width: 6px; padding-left: 4px"><b id="plain">x</b></div>
            <div style="display: flex; box-sizing: border-box; width: 200px; padding-left: 8px"><span id="item" style="flex: 1">i</span></div>
            <nav style="display: flex"><button id="first" style="box-sizing: border-box; min-width: 2.5rem; padding: 0 0.65rem; border: 1px solid"><span id="icon" style="display: block">i</span></button></nav>
            """);

        static string Box(double x, double width) => $"{x},{width}";
        async Task<string> XAndWidth(string id)
            => await page.EvaluateAsync<string>($"(() => {{ const r = document.getElementById('{id}').getBoundingClientRect(); const round = (v) => Math.round(v * 100) / 100; return round(r.x) + ',' + round(r.width); }})()") ?? "";

        (await XAndWidth("card")).Should().Be(Box(0, 320 + 32 + 2));
        (await XAndWidth("copy")).Should().Be(Box(17, 320));
        (await XAndWidth("sized")).Should().Be(Box(0, 100 + 20 + 2));
        (await XAndWidth("sizedBox")).Should().Be(Box(0, 100));
        (await XAndWidth("inner")).Should().Be(Box(10, 80));
        (await XAndWidth("plain")).Should().Be(Box(4, 1276));
        (await XAndWidth("item")).Should().Be(Box(8, 192));

        // A flex item's min-width in rem holds, and its content box is what its padding and border leave.
        (await XAndWidth("first")).Should().Be(Box(0, 40));
        (await XAndWidth("icon")).Should().Be(Box(11.4, 17.2));
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/rendering.html#form-controls and #tables-2 — a button, a select, a
    /// button-like input and a table are <c>border-box</c> unless the author says otherwise, so an authored width is
    /// the whole box's; a text input and a textarea are too in quirks mode only. The values are Edge's.
    /// </summary>
    [TestCase("<button></button>", "border-box,100", "border-box,100")]
    [TestCase("<select></select>", "border-box,100", "border-box,100")]
    [TestCase("<input type=submit>", "border-box,100", "border-box,100")]
    [TestCase("<input type=SUBMIT>", "border-box,100", "border-box,100")]
    [TestCase("<input type=reset>", "border-box,100", "border-box,100")]
    [TestCase("<input type=button>", "border-box,100", "border-box,100")]
    [TestCase("<input type=checkbox>", "border-box,100", "border-box,100")]
    [TestCase("<input type=radio>", "border-box,100", "border-box,100")]
    [TestCase("<input type=color>", "border-box,100", "border-box,100")]
    [TestCase("<input type=search>", "border-box,100", "border-box,100")]
    [TestCase("<table></table>", "border-box,100", "border-box,100")]
    [TestCase("<input>", "content-box,124", "border-box,100")]
    [TestCase("<input type=text>", "content-box,124", "border-box,100")]
    [TestCase("<input type=range>", "content-box,124", "border-box,100")]
    [TestCase("<input type=file>", "content-box,124", "border-box,100")]
    [TestCase("<textarea></textarea>", "content-box,124", "border-box,100")]
    [TestCase("<input type=image>", "content-box,124", "content-box,124")]
    [TestCase("<div></div>", "content-box,124", "content-box,124")]
    [TestCase("<button style='box-sizing: content-box'></button>", "content-box,124", "content-box,124")]
    [TestCase("<button style='box-sizing: initial'></button>", "content-box,124", "content-box,124")]
    [TestCase("<button style='box-sizing: revert'></button>", "border-box,100", "border-box,100")]
    public async Task ControlsAndTablesAreSizedByTheirBorderBoxByDefault(string control, string expected, string expectedInQuirksMode)
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();

        async Task<string?> SizingAndWidth(string doctype)
        {
            await page.SetContentAsync(
                $$"""
                {{doctype}}<style>#row > * { flex: none; width: 100px; padding: 0 10px; border: 2px solid }</style>
                <div id="row" style="display: flex; width: 400px">{{control}}</div>
                """);
            return await page.EvaluateAsync<string>(
                "(e => getComputedStyle(e).boxSizing + ',' + e.getBoundingClientRect().width)(document.getElementById('row').firstElementChild)");
        }

        (await SizingAndWidth("<!doctype html>")).Should().Be(expected);
        (await SizingAndWidth("")).Should().Be(expectedInQuirksMode);
    }

    /// <summary>
    /// A button's padding and border are inside its authored width wherever that width is used: in flow, where its
    /// content gets what they leave, and in a wrapping toolbar, whose buttons keep the line they share in a browser.
    /// </summary>
    [Test]
    public async Task AButtonsPaddingIsInsideItsAuthoredWidth()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync(
            """
            <!doctype html>
            <button id="own" style="display: block; width: 100px; padding: 0 10px; border: 2px solid"><span id="label" style="display: block">x</span></button>
            <button id="capped" style="display: block; max-width: 100px; padding: 0 10px; border: 2px solid">a label too long for one line of its button</button>
            <div style="display: flex; flex-wrap: wrap; width: 220px">
              <button id="cut" style="width: 110px; padding: 0 10px">Cut</button><button id="copy" style="width: 110px; padding: 0 10px">Copy</button>
            </div>
            """);

        async Task<string?> XAndWidth(string id)
            => await page.EvaluateAsync<string>($"(r => r.x + ',' + r.width)(document.getElementById('{id}').getBoundingClientRect())");

        (await XAndWidth("own")).Should().Be("0,100");
        (await XAndWidth("label")).Should().Be("12,76");
        (await XAndWidth("capped")).Should().Be("0,100");
        (await XAndWidth("cut")).Should().Be("0,110");
        (await XAndWidth("copy")).Should().Be("110,110");
        (await page.EvaluateAsync<bool>("document.getElementById('cut').offsetTop === document.getElementById('copy').offsetTop")).Should().BeTrue();
    }

    /// <summary>
    /// https://www.w3.org/TR/CSS2/box.html#padding-properties — a percentage padding is of the containing block's width,
    /// where the box's own width is added up and where its content is placed. The box and its content as "x,width";
    /// every value is Edge's, in a 400px parent.
    /// </summary>
    [TestCase("<div id=x style='width:100px;padding:0 10%'>{0}</div>", "0,180", "40,100")]
    [TestCase("<div id=x style='width:100px;padding-left:10%'>{0}</div>", "0,140", "40,100")]
    [TestCase("<div id=x style='padding:0 10%'>{0}</div>", "0,400", "40,320")]
    [TestCase("<div id=x style='max-width:200px;padding:0 10%'>{0}</div>", "0,280", "40,200")]
    [TestCase("<div id=x style='box-sizing:border-box;width:100px;padding:0 10%'>{0}</div>", "0,100", "40,20")]
    [TestCase("<div id=x style='width:100px;padding:0 calc(5% + 3px);border:2px solid'>{0}</div>", "0,150", "25,100")]
    [TestCase("<div style='width:200px;padding:0 10%'><div id=x style='width:50px;padding:0 10%'>{0}</div></div>", "40,90", "60,50")]
    [TestCase("<div style='display:flex'><div id=x style='flex:0 0 100px;padding:0 10%'>{0}</div></div>", "0,180", "40,100")]
    [TestCase("<div style='display:flex'><div id=x style='box-sizing:border-box;flex:0 0 100px;padding:0 10%'>{0}</div></div>", "0,100", "40,20")]
    [TestCase("<div style='display:flex'><div id=x style='flex:1;padding:0 10%'>{0}</div><div style='flex:1'></div></div>", "0,240", "40,160")]
    [TestCase("<div style='display:flex;padding:0 50px'><div id=x style='flex:0 0 100px;padding:0 10%'>{0}</div></div>", "50,160", "80,100")]
    [TestCase("<div style='display:flex;flex-direction:column'><div id=x style='width:100px;padding:0 10%'>{0}</div></div>", "0,180", "40,100")]
    [TestCase("<div style='display:grid;grid-template-columns:100px 200px'><div></div><div id=x style='padding:0 10%'>{0}</div></div>", "100,200", "120,160")]
    [TestCase("<div style='display:grid;grid-template-columns:100px 200px;column-gap:20px'><div id=x style='grid-column:1/3;padding:0 10%'>{0}</div></div>", "0,320", "32,256")]
    [TestCase("<div style='position:relative;width:300px;border:5px solid'><div style='width:50px'><div id=x style='position:absolute;left:0;width:100px;padding:0 10%'>{0}</div></div></div>", "5,160", "35,100")]
    [TestCase("<div style='position:relative;width:300px;padding:0 50px'><div id=x style='position:absolute;left:0;width:100px;padding:0 10%'>{0}</div></div>", "0,180", "40,100")]
    [TestCase("<div style='position:relative;width:300px'><div id=x style='position:absolute;left:0;box-sizing:border-box;width:100px;padding:0 10%'>{0}</div></div>", "0,100", "30,40")]
    [TestCase("<div style='position:relative;width:300px'><div id=x style='position:absolute;left:0;right:100px;padding:0 10%'>{0}</div></div>", "0,200", "30,140")]
    [TestCase("<div style='position:relative;width:300px'><div id=x style='position:absolute;left:0;padding:0 10%'><div id=in style='width:50px'></div></div></div>", "0,110", "30,50")]
    [TestCase("<div style='position:relative;width:300px'><div id=x style='position:fixed;left:0;width:100px;padding:0 10%'>{0}</div></div>", "0,356", "128,100")]
    // A row sized by its items has room for them and its padding, and keeps it when the row it is in is too narrow.
    [TestCase("<div style='display:flex'><div id=x style='display:flex;padding:0 10%'><div id=in style='flex:none;width:50px'></div></div></div>", "0,130", "40,50")]
    [TestCase("<div style='display:flex;width:100px'><div id=x style='display:flex;padding:0 10%'><div id=in style='flex:none;width:50px'></div></div><div style='flex:none;width:80px'></div></div>", "0,70", "10,50")]
    public async Task APercentagePaddingIsOfTheContainingBlocksWidth(string markup, string box, string content)
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<!doctype html><div style='width:400px'>" + markup.Replace("{0}", "<div id=in></div>", StringComparison.Ordinal) + "</div>");

        async Task<string?> XAndWidth(string id)
            => await page.EvaluateAsync<string>($"(r => Math.round(r.x * 100) / 100 + ',' + Math.round(r.width * 100) / 100)(document.getElementById('{id}').getBoundingClientRect())");

        (await XAndWidth("x")).Should().Be(box);
        (await XAndWidth("in")).Should().Be(content);
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// https://drafts.csswg.org/css-grid-2/#layout-algorithm — a grid item is as wide as the column tracks it
    /// spans and the gaps between them, whether the track count and the span come from a var() or not.
    /// </summary>
    [TestCase("repeat(4, 1fr)", "span 2")]
    [TestCase("repeat( var(--columns), 1fr)", "span var(--width)")]
    public async Task AGridItemIsAsWideAsTheTracksItSpans(string columns, string span)
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync(
            $$"""
            <style>
              #grid { --columns: 4; display: grid; grid-template-columns: {{columns}}; grid-gap: 1rem }
              #wide { --width: 2; grid-column: {{span}} }
            </style>
            <div id="grid"><div id="one">a</div><div id="wide">b</div></div>
            """);

        // (1280 - 3 × 16) / 4 = 308 per track.
        (await page.EvaluateAsync<double>("document.getElementById('one').getBoundingClientRect().width")).Should().Be(308);
        (await page.EvaluateAsync<double>("document.getElementById('wide').getBoundingClientRect().width")).Should().Be(632);
    }

    [Test]
    public async Task ElementFromPointHitsTheLeafAtItsCentreAndADescendantAtAContainers()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync("<div id='outer'><span id='inner'>hello</span></div>");

        // The leaf's own row: its centre hits itself.
        (await page.EvaluateAsync<string>(
            $"document.elementFromPoint(10, {(3 * Row) + (Row / 2)}).id")).Should().Be("inner");

        // The container spans two rows, so the centre of its box falls in its child's row -- which is what a
        // browser does too, and is why a click on a container reaches the thing inside it and bubbles back.
        (await page.EvaluateAsync<string>(
            """
            (() => {
              const box = document.getElementById('outer').getBoundingClientRect();
              return document.elementFromPoint(box.left + box.width / 2, box.top + box.height / 2).id;
            })()
            """)).Should().Be("inner");

        // Below everything, and outside the viewport, nothing is hit.
        (await page.EvaluateAsync<bool>("document.elementFromPoint(10, 900) === null")).Should().BeTrue();
        (await page.EvaluateAsync<bool>("document.elementFromPoint(-1, 10) === null")).Should().BeTrue();
    }

    [Test]
    public async Task ElementsFromPointIsTheHitAndItsRenderedAncestors()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync("<div id='outer'><span id='inner'>hello</span></div>");

        (await page.EvaluateAsync<string>(
            $"[...document.elementsFromPoint(10, {(3 * Row) + 1})].map(e => e.tagName).join(',')"))
            .Should().Be("SPAN,DIV,BODY,HTML");
    }

    [Test]
    public async Task TheScrollOffsetIsVirtualAndEveryClientRectSubtractsIt()
    {
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { Viewport = new Viewport(800, 64) });
        var page = await browser.NewPageAsync();

        await page.SetContentAsync(Rows(20));

        // Twenty rows plus html and body is 22 rows of 16, which is 352 against a 64-pixel window.
        (await page.EvaluateAsync<int>("document.scrollingElement.scrollHeight")).Should().Be(22 * Row);
        (await page.EvaluateAsync<int>("document.scrollingElement.clientHeight")).Should().Be(64);

        var before = await page.EvaluateAsync<double>("document.getElementById('r10').getBoundingClientRect().top");

        await page.EvaluateAsync("window.scrollTo(0, 100)");

        (await page.EvaluateAsync<double>("window.scrollY")).Should().Be(100);
        (await page.EvaluateAsync<double>("window.pageYOffset")).Should().Be(100);
        (await page.EvaluateAsync<double>("document.scrollingElement.scrollTop")).Should().Be(100);
        (await page.EvaluateAsync<double>("document.getElementById('r10').getBoundingClientRect().top"))
            .Should().Be(before - 100);

        // The horizontal half does not exist, whatever a page asks for.
        (await page.EvaluateAsync<double>("window.scrollX")).Should().Be(0);

        // And it is clamped to the document: scrolling past the end stops at the end.
        await page.EvaluateAsync("window.scrollTo(0, 100000)");
        (await page.EvaluateAsync<double>("window.scrollY")).Should().Be((22 * Row) - 64);
    }

    [Test]
    public async Task WritingScrollTopOnTheScrollingElementScrollsThePage()
    {
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { Viewport = new Viewport(800, 64) });
        var page = await browser.NewPageAsync();

        await page.SetContentAsync(Rows(20));

        await page.EvaluateAsync("document.scrollingElement.scrollTop = 48");
        (await page.EvaluateAsync<double>("window.scrollY")).Should().Be(48);

        // And on anything else it does nothing at all, because no element here has content larger than its box.
        await page.EvaluateAsync("document.getElementById('r3').scrollTop = 200");
        (await page.EvaluateAsync<double>("window.scrollY")).Should().Be(48);
        (await page.EvaluateAsync<double>("document.getElementById('r3').scrollTop")).Should().Be(0);
    }

    /// <summary>
    /// Documents made inside the page's realm have no viewport or layout. Their CSSOM View members must not
    /// borrow the displayed document's boxes or virtual scroll offset.
    /// </summary>
    [Test]
    public async Task InertDocumentsDoNotReadOrChangeTheDisplayedDocumentsLayout()
    {
        await using var browser = new global::Jint.Browser.Browser(
            new BrowserOptions { Viewport = new Viewport(800, 64) });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Rows(20));

        (await page.EvaluateAsync<string>(
            """
            (() => {
              window.scrollTo(0, 48);
              const parsed = new DOMParser().parseFromString('<main><button>other</button></main>', 'text/html');
              const constructed = document.implementation.createHTMLDocument('other');
              constructed.body.innerHTML = '<main><button>other</button></main>';

              const answers = [];
              for (const other of [parsed, constructed]) {
                const element = other.querySelector('main');
                const rect = element.getBoundingClientRect();
                answers.push([
                  other.elementFromPoint(10, 10) === null,
                  other.elementsFromPoint(10, 10).length,
                  other.scrollingElement === null,
                  element.getClientRects().length,
                  rect.x, rect.y, rect.width, rect.height,
                  element.clientWidth, element.clientHeight,
                  element.scrollWidth, element.scrollHeight,
                  element.scrollTop, element.scrollLeft,
                  element.offsetWidth, element.offsetHeight,
                  element.offsetTop, element.offsetLeft,
                  element.offsetParent === null,
                ].join(':'));

                other.documentElement.scrollTop = 200;
                element.scrollIntoView();
              }

              answers.push(window.scrollY);
              return answers.join('|');
            })()
            """)).Should().Be(
            "true:0:true:0:0:0:0:0:0:0:0:0:0:0:0:0:0:0:true|" +
            "true:0:true:0:0:0:0:0:0:0:0:0:0:0:0:0:0:0:true|48");
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task ScrollIntoViewBringsAnElementsRowToTheTop()
    {
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { Viewport = new Viewport(800, 64) });
        var page = await browser.NewPageAsync();

        await page.SetContentAsync(Rows(20));

        await page.EvaluateAsync("document.getElementById('r15').scrollIntoView()");

        // r15 is the seventeenth rendered element (html, body, r0 … r15), so its row starts at 17 * 16.
        (await page.EvaluateAsync<double>("window.scrollY")).Should().Be(17 * Row);
        (await page.EvaluateAsync<double>("document.getElementById('r15').getBoundingClientRect().top")).Should().Be(0);

        // 'nearest' leaves a row that is already inside the window alone.
        await page.EvaluateAsync("document.getElementById('r16').scrollIntoView({ block: 'nearest' })");
        (await page.EvaluateAsync<double>("window.scrollY")).Should().Be(17 * Row);

        // …and 'end' puts it against the bottom of the window instead.
        await page.EvaluateAsync("document.getElementById('r15').scrollIntoView({ block: 'end' })");
        (await page.EvaluateAsync<double>("window.scrollY")).Should().Be((18 * Row) - 64);
    }

    /// <summary>
    /// https://drafts.csswg.org/css-scroll-snap-1/#scroll-padding — <c>scrollIntoView</c> aligns within the
    /// scrollport shrunk by the root's scroll-padding, and the target's scroll-margin grows its box: a page with a
    /// fixed header sets <c>scroll-padding-top</c> so an anchor lands below the header.
    /// </summary>
    [TestCase("html { scroll-padding-top: 2rem }", "", 17 * Row - 32, 32)]
    [TestCase("html { scroll-padding-top: 25% }", "", 17 * Row - 32, 32)]
    [TestCase("", "#r15 { scroll-margin-top: 8px }", 17 * Row - 8, 8)]
    [TestCase("html { scroll-padding-top: 16px }", "#r15 { scroll-margin-top: 8px }", 17 * Row - 24, 24)]
    public async Task ScrollIntoViewHonoursScrollPaddingAndScrollMargin(string padding, string margin, int scrollY, int top)
    {
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { Viewport = new Viewport(800, 128) });
        var page = await browser.NewPageAsync();

        await page.SetContentAsync($"<style>{padding} {margin}</style>{Rows(40)}");

        await page.EvaluateAsync("document.getElementById('r15').scrollIntoView()");
        (await page.EvaluateAsync<double>("window.scrollY")).Should().Be(scrollY);
        (await page.EvaluateAsync<double>("document.getElementById('r15').getBoundingClientRect().top")).Should().Be(top);

        // 'end' keeps the bottom padding clear too.
        await page.EvaluateAsync("document.documentElement.style.scrollPaddingBottom = '32px'; document.getElementById('r15').scrollIntoView({ block: 'end' })");
        (await page.EvaluateAsync<double>("document.getElementById('r15').getBoundingClientRect().bottom")).Should().Be(128 - 32);
    }

    [Test]
    public async Task AScrollFiresOneEventPerTurnAtTheDocument()
    {
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { Viewport = new Viewport(800, 64) });
        var page = await browser.NewPageAsync();

        await page.SetContentAsync(
            Rows(20) +
            """
            <script>
              window.log = [];
              window.addEventListener('scroll', e => window.log.push(e.type + ':' + (e.target === document)));
            </script>
            """);

        await page.EvaluateAsync("window.scrollTo(0, 32); window.scrollTo(0, 48); window.scrollBy(0, 16)");
        (await page.WaitForIdleAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();

        (await page.EvaluateAsync<double>("window.scrollY")).Should().Be(64);
        (await page.EvaluateAsync<string>("window.log.join('|')")).Should().Be("scroll:true");
    }

    [TestCase("start", 0)]
    [TestCase("center", 32)]
    [TestCase("end", 64)]
    [TestCase("nearest", 64)]
    public async Task ScrollingAlignsTheWholeContainerRatherThanOnlyItsFirstRow(string block, int top)
    {
        await using var browser = new global::Jint.Browser.Browser(
            new BrowserOptions { Viewport = new Viewport(800, 128) });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Rows(20)
            + "<div id='container'><button id='control'><span>A</span><span>B</span></button></div>"
            + Rows(20));

        await page.EvaluateAsync($"document.getElementById('container').scrollIntoView({{block:'{block}'}})");
        (await page.EvaluateAsync<string>(
            """
            (() => {
              const r = document.getElementById('container').getBoundingClientRect();
              return r.top + ',' + r.bottom;
            })()
            """)).Should().Be($"{top},{top + 64}");
        (await page.EvaluateAsync<string>(
            $"document.elementFromPoint(400, {top + 32}).closest('button').id")).Should().Be("control");
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task NearestDoesNotMoveAnOversizedContainerSpanningBothViewportEdges()
    {
        await using var browser = new global::Jint.Browser.Browser(
            new BrowserOptions { Viewport = new Viewport(800, 64) });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Rows(10) + "<div id='container'>" + Rows(10) + "</div>" + Rows(10));
        await page.EvaluateAsync(
            """
            window.scrollTo(0, document.getElementById('container').getBoundingClientRect().top + 32);
            window.before = window.scrollY;
            document.getElementById('container').scrollIntoView({block:'nearest'});
            """);
        (await page.EvaluateAsync<bool>("window.scrollY === window.before")).Should().BeTrue();
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task OffsetMetricsAreMeasuredFromTheBodyAndDoNotMoveWithTheScroll()
    {
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { Viewport = new Viewport(800, 64) });
        var page = await browser.NewPageAsync();

        await page.SetContentAsync(Rows(20));

        (await page.EvaluateAsync<string>("document.getElementById('r3').offsetParent.tagName")).Should().Be("BODY");
        (await page.EvaluateAsync<bool>("document.body.offsetParent === null")).Should().BeTrue();
        (await page.EvaluateAsync<bool>("document.documentElement.offsetParent === null")).Should().BeTrue();

        var top = await page.EvaluateAsync<double>("document.getElementById('r3').offsetTop");
        top.Should().Be(4 * Row, "r3 is the fifth rendered element and the body is the second");

        await page.EvaluateAsync("window.scrollTo(0, 32)");
        (await page.EvaluateAsync<double>("document.getElementById('r3').offsetTop")).Should().Be(top);
        (await page.EvaluateAsync<double>("document.getElementById('r3').offsetWidth")).Should().Be(800);
        (await page.EvaluateAsync<double>("document.getElementById('r3').offsetHeight")).Should().Be(Row);
    }

    /// <summary>
    /// A box query on a page whose cascade contains a relative length, which is
    /// <see href="https://github.com/sebastienros/jint/issues/3730">#3730</see>'s own page.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The rendered set is read from the cascade, so every box query went through the cascade too.</b>
    /// <c>FlatLayout.IsRendered</c> asks <c>Accessibility/ElementVisibility</c> for
    /// <c>display</c> and <c>visibility</c>, that asked the former CSS integration, and the former CSS integration raised
    /// <c>ArgumentException</c> for a percentage with no render device registered — so
    /// <c>getBoundingClientRect</c> on <i>any</i> element of a page with a single <c>width: 100%</c> rule
    /// was a CLR exception. Over the protocol that is a <c>-32000</c> rather than an
    /// <c>exceptionDetails</c>, which Playwright reads as the element having been detached, and its
    /// <c>FillAsync</c> retried until it timed out.
    /// </para>
    /// <para>
    /// The second half is what the cascade being available again buys: a <c>display: none</c> rule on the
    /// same page is honoured rather than lost with the whole cascade, so the hidden element has no box.
    /// </para>
    /// </remarks>
    [Test]
    public async Task APercentageWidthInTheCascadeDoesNotStopABoxQuery()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync(
            """
            <style>
              .form-control { width: 100%; display: block }
              #hidden { display: none }
            </style>
            <input id="SiteName" class="form-control" type="text">
            <div id="hidden">gone</div>
            """);

        // html, body, input: the input is the third rendered element, and the hidden div is not one.
        (await Rect(page, "document.getElementById('SiteName')")).Should().Be($"0,{2 * Row},1280,{Row}");
        (await Rect(page, "document.getElementById('hidden')")).Should().Be("0,0,0,0", "display: none takes the box away");

        (await page.EvaluateAsync<string>("getComputedStyle(document.getElementById('SiteName')).width"))
            .Should().Be("1280px", "the declared 100% resolves against the viewport");

        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task TargetedClientBoxMatchesFullLayoutAcrossNestedPositionedHiddenAndScrolledElements()
    {
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { Viewport = new Viewport(800, 120) });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(
            """
            <style>
              .hidden { display: none; }
              .abs { position: absolute; top: 50px; left: 40px; width: 120px; height: 30px; }
              .fix { position: fixed; top: 10px; left: 20px; width: 100px; height: 24px; }
              .sized { width: 300px; height: 40px; }
            </style>
            <div id="top" class="sized">top</div>
            <div class="hidden"><p id="inside-hidden">gone</p></div>
            <div id="abs" class="abs">abs</div>
            <div id="fix" class="fix">fix</div>
            """ + Rows(20));

        await page.EvaluateAsync("window.scrollTo(0, 80)");

        await page.RunOnLoopAsync(engine =>
        {
            var runtime = PageRuntime.Find(engine)!;
            var point = runtime.Layout.ReadPoint();
            var viewport = runtime.Viewport;
            var full = global::Jint.Browser.Layout.FlatLayout.Of(runtime.Document, runtime.Layout.Visibility,
                viewport.Width, viewport.Height, runtime.Layout.ScrollY,
                checkpoint: engine.Constraints.Check, token: runtime.Dom.CancellationToken);

            var pending = new Stack<global::Jint.HtmlParser.Node>();
            pending.Push(runtime.Document!);
            while (pending.TryPop(out var node))
            {
                if (node is global::Jint.HtmlParser.Element element)
                {
                    point.ClientBoxOf(element).Should().Be(full.ClientBoxOf(element), element.GetAttribute("id") ?? element.LocalName);
                }
                for (var child = node.FirstChild; child is not null; child = child.NextSibling)
                {
                    pending.Push(child);
                }
            }
            return 0;
        });
    }

    [Test]
    public async Task ScrollIntoViewHonorsDefaultFastPathAndDeclaredScrollMarginOrPadding()
    {
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { Viewport = new Viewport(800, 100) });

        // Fast path: no scroll-margin or scroll-padding declared anywhere in the document.
        var plain = await browser.NewPageAsync();
        await plain.SetContentAsync(Rows(30));
        var plainScrollY = await plain.EvaluateAsync<double>("""
            (() => {
              document.getElementById('r15').scrollIntoView({ block: 'start' });
              return window.scrollY;
            })()
            """);
        plainScrollY.Should().BeGreaterThan(32);

        // Declared scroll-margin-top and scroll-padding-top must shift the scroll target accordingly.
        var padded = await browser.NewPageAsync();
        await padded.SetContentAsync(
            "<style>html { scroll-padding-top: 20px; } #r15 { scroll-margin-top: 12px; }</style>" + Rows(30));
        var paddedScrollY = await padded.EvaluateAsync<double>("""
            (() => {
              document.getElementById('r15').scrollIntoView({ block: 'start' });
              return window.scrollY;
            })()
            """);
        paddedScrollY.Should().Be(plainScrollY - 32, "scroll-padding-top (20) + scroll-margin-top (12) reduce the target scrollY by 32px");
    }

    /// <summary>The four numbers of a rectangle, as one string, which makes a failure readable.</summary>
    private static async Task<string> Rect(Page page, string expression)
        => await page.EvaluateAsync<string>(
            $"(() => {{ const r = ({expression}).getBoundingClientRect(); return [r.x, r.y, r.width, r.height].join(','); }})()")
           ?? "";

    private static string Rows(int count)
        => string.Concat(Enumerable.Range(0, count).Select(i => $"<div id='r{i}'>row {i}</div>"));
}
