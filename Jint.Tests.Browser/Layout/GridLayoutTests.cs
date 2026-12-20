using Jint.Browser;
using Jint.Browser.Dom;
using Jint.Browser.Layout;
using Jint.Browser.Runtime;
using Jint.HtmlParser;

namespace Jint.Tests.Browser.Layout;

/// <summary>
/// Grid items in the column tracks auto-placement gives them
/// (https://drafts.csswg.org/css-grid-2/#placement, https://drafts.csswg.org/css-grid-2/#auto-placement-algo),
/// reduced from a Blazor admin shell driven through Playwright at 1,440 × 900. Every horizontal expectation is
/// what Chromium answers for the same markup; vertically the flat model's rows stand in for line boxes, so only
/// which items share a grid row is compared.
/// </summary>
public sealed class GridLayoutTests
{
    private static readonly Viewport Desktop = new(1440, 900);

    // The shell: a 240px sidebar spanning both rows, and the main column auto-placed beside it.
    private const string ShellStyle = """
        :root { --ms-sidebar-width: 240px; --ms-sidebar-collapsed-width: 56px }
        * { box-sizing: border-box }
        body { margin: 0 }
        .ms-layout { display: grid; grid-template-columns: var(--ms-sidebar-width) 1fr; grid-template-rows: auto 1fr; min-height: 100vh }
        .ms-layout.ms-sidebar-collapsed { grid-template-columns: var(--ms-sidebar-collapsed-width) 1fr }
        .ms-sidebar { grid-row: 1 / -1; display: flex; flex-direction: column; overflow-y: auto; overflow-x: hidden; width: var(--ms-sidebar-width); border-right: 1px solid #ccc }
        .ms-sidebar-collapsed .ms-sidebar { width: var(--ms-sidebar-collapsed-width) }
        .ms-main { display: flex; flex-direction: column; overflow-x: hidden }
        .ms-header { display: flex; align-items: center; gap: 16px; padding: 0 24px }
        .ms-content { flex: 1; padding: 24px; overflow-y: auto }
        .ms-page { display: flex; flex-direction: column; gap: 16px }
        """;

    private const string Sidebar = """
        <aside class="ms-sidebar" id="sidebar">
          <div class="ms-brand">Studio</div>
          <nav><a href="#a">Overview</a><a href="#b">Documents</a><a href="#c">Query</a><a href="#d">Events</a><a href="#e">Settings</a></nav>
          <footer>v1</footer>
        </aside>
        """;

    private static string Shell(string content, string layoutClass = "")
        => $$"""
            <div class="ms-layout {{layoutClass}}" id="layout">
            {{Sidebar}}
              <div class="ms-main" id="main">
                <header class="ms-header" id="header"><h1>Data Studio</h1><button id="theme">Theme</button></header>
                <main class="ms-content" id="content">{{content}}</main>
              </div>
            </div>
            """;

    private static async Task<string> Box(Page page, string selector)
        => await page.EvaluateAsync<string>(
            $"(() => {{ const r = document.querySelector('{selector}').getBoundingClientRect(); const round = v => Math.round(v * 100) / 100; return round(r.x) + ',' + round(r.width); }})()") ?? "";

    private static async Task<double> Top(Page page, string selector)
        => await page.EvaluateAsync<double>($"document.querySelector('{selector}').getBoundingClientRect().y");

    /// <summary>
    /// §8.5 step 1 places the sidebar's definite rows in the first column, and step 4 moves the auto-placed main
    /// column past the cell it occupies in row 1: the main column is in the second track, beside the sidebar,
    /// whether the sidebar is 240px or collapsed to 56px.
    /// </summary>
    [TestCase("", "0,240", "240,1200")]
    [TestCase("ms-sidebar-collapsed", "0,56", "56,1384")]
    public async Task TheMainColumnIsAutoPlacedBesideARowSpanningSidebar(string layoutClass, string sidebar, string main)
    {
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { Viewport = Desktop });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync($"<style>{ShellStyle}</style>" + Shell("<p id='copy'>Welcome</p>", layoutClass));

        (await Box(page, "#sidebar")).Should().Be(sidebar);
        (await Box(page, "#main")).Should().Be(main);
        (await Box(page, "#content")).Should().Be(main, "a column flex item fills its container's width");
        (await Top(page, "#main")).Should().Be(await Top(page, "#sidebar"), "both items start in the grid's first row");

        // The same rectangle everywhere: the hit test, the offsets, the resolved width.
        (await page.EvaluateAsync<string>(
            "(() => { const r = copy.getBoundingClientRect(); return document.elementFromPoint(r.x + r.width / 2, r.y + r.height / 2).id; })()"))
            .Should().Be("copy");
        var mainX = int.Parse(main.Split(',')[0], System.Globalization.CultureInfo.InvariantCulture);
        (await page.EvaluateAsync<double>("document.getElementById('main').offsetLeft")).Should().Be(mainX);
        (await page.EvaluateAsync<string>("getComputedStyle(document.getElementById('main')).width")).Should().Be(main.Split(',')[1] + "px");
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// Collapsing the sidebar is a class change on the grid container, and moving the main column into the first
    /// track is a style change on an item: both re-place the grid on the next read.
    /// </summary>
    [Test]
    public async Task ChangingTheTracksOrAnItemsPlacementMovesTheItems()
    {
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { Viewport = Desktop });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync($"<style>{ShellStyle}</style>" + Shell("<p id='copy'>Welcome</p>"));

        (await Box(page, "#main")).Should().Be("240,1200");
        await page.EvaluateAsync("document.getElementById('layout').classList.add('ms-sidebar-collapsed')");
        (await Box(page, "#main")).Should().Be("56,1384");
        await page.EvaluateAsync("document.getElementById('layout').classList.remove('ms-sidebar-collapsed')");
        (await Box(page, "#main")).Should().Be("240,1200");

        // grid-column: 1 is a definite column whose cells the sidebar occupies in both explicit rows, so the
        // cursor moves down to the first free row (§8.5 step 4): below the sidebar, in its track.
        await page.EvaluateAsync("document.getElementById('main').style.gridColumn = '1'");
        (await Box(page, "#main")).Should().Be("0,240");
        (await Top(page, "#main")).Should().BeGreaterThan(await Top(page, "#sidebar"));
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// The SQL console: a textarea in a <c>flex: 1 1 auto; min-width: 0</c> pane beside a fixed 240px side panel,
    /// in a flex row in the main column. In the first track (240px) the pane had no width left, so the textarea
    /// was 0px wide and Playwright's <c>fill</c> waited forever for it to become visible.
    /// </summary>
    [Test]
    public async Task ATextareaInTheMainColumnHasAWidthAndIsHitAtItsCentre()
    {
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { Viewport = Desktop });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(
            $$"""
            <style>
            {{ShellStyle}}
            .ms-query-layout { display: flex; align-items: flex-start; gap: 24px }
            .ms-query-main { flex: 1 1 auto; min-width: 0 }
            .ms-query-side { flex: 0 0 240px; max-width: 240px }
            .ms-query-editor { border: 1px solid #ccc; border-radius: 6px }
            .ms-query-editor-toolbar { display: flex; align-items: center; gap: 8px; padding: 8px }
            .ms-query-editor-input { display: block; width: 100%; border: none; resize: vertical; padding: 8px }
            </style>
            """ + Shell(
            """
            <div class="ms-page ms-query-page">
              <h1>Query</h1>
              <div class="ms-query-layout">
                <div class="ms-query-main">
                  <div class="ms-query-mode-panel">
                    <div class="ms-query-editor">
                      <div class="ms-query-editor-toolbar"><button id="run">Run</button><span>Ctrl+Enter</span></div>
                      <textarea id="ms-query-sql" class="ms-query-editor-input" rows="8"></textarea>
                    </div>
                  </div>
                </div>
                <aside class="ms-query-side" id="side"><h2>Saved</h2></aside>
              </div>
            </div>
            """));

        var geometry = await page.EvaluateAsync<string>(
            """
            (() => {
              const sql = document.getElementById('ms-query-sql').getBoundingClientRect();
              const side = document.getElementById('side').getBoundingClientRect();
              const hit = document.elementFromPoint(sql.x + sql.width / 2, sql.y + sql.height / 2);
              return [sql.width > 0, sql.x >= 240 + 24, sql.right <= side.x, hit && hit.id].join(',');
            })()
            """);
        geometry.Should().Be("true,true,true,ms-query-sql");

        (await page.ClickAsync("#ms-query-sql")).Should().BeTrue();
        (await page.EvaluateAsync<string>("document.activeElement.id")).Should().Be("ms-query-sql");
        (await page.FillAsync("#ms-query-sql", "select 1")).Should().BeTrue();
        (await page.EvaluateAsync<string>("document.getElementById('ms-query-sql').value")).Should().Be("select 1");
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// The JSON viewer's toolbar sits in the first pane of a <c>minmax(0, 3fr) minmax(0, 2fr)</c> split in the main
    /// column. In the first track its groups shrank to 16.56px while their buttons stayed side by side, so
    /// "Expand all" covered "Raw" and a click aimed at Raw was dispatched to Expand all.
    /// </summary>
    [Test]
    public async Task AClickOnAToolbarButtonInANestedGridIsDispatchedToThatButton()
    {
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { Viewport = Desktop });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(
            $$"""
            <style>
            {{ShellStyle}}
            .ms-doc-detail-split { display: grid; grid-template-columns: minmax(0, 3fr) minmax(0, 2fr); gap: 24px; align-items: start }
            .ms-json-toolbar { display: flex; align-items: center; flex-wrap: wrap; gap: 8px; padding: 8px; border: 1px solid #ccc }
            .ms-json-toolbar .ms-toolbar-group { display: flex; align-items: center; gap: 4px }
            .ms-json-toolbar .ms-toolbar-spacer { flex: 1 1 auto }
            .ms-json-toolbar .ms-segmented { display: inline-flex; border: 1px solid #999; overflow: hidden }
            .ms-json-toolbar .ms-segmented-item { padding: 2px 8px; border: 0; font: inherit }
            .ms-btn-sm { padding: 4px 8px }
            </style>
            """ + Shell(
            """
            <div class="ms-page">
              <h1>order/00000016</h1>
              <div class="ms-doc-detail-split" id="split">
                <section id="document">
                  <div class="ms-toolbar ms-json-toolbar" id="toolbar">
                    <div class="ms-segmented" role="group" aria-label="View">
                      <button type="button" class="ms-segmented-item ms-segmented-item-active" id="tree">Tree</button>
                      <button type="button" class="ms-segmented-item" id="raw">Raw</button>
                    </div>
                    <div class="ms-toolbar-group">
                      <button type="button" class="ms-btn ms-btn-sm" id="expand">Expand all</button>
                      <button type="button" class="ms-btn ms-btn-sm" id="collapse">Collapse all</button>
                    </div>
                    <div class="ms-toolbar-group ms-json-depth" role="group" aria-label="Expand to depth">
                      <button type="button" aria-label="Expand one level less">-</button>
                      <span>depth 2</span>
                      <button type="button" aria-label="Expand one level more">+</button>
                    </div>
                    <div class="ms-toolbar-spacer"></div>
                    <div class="ms-toolbar-group">
                      <button type="button" class="ms-btn ms-btn-sm" id="copyjson">Copy JSON</button>
                      <a class="ms-btn ms-btn-sm" href="#download">Download</a>
                    </div>
                  </div>
                  <pre id="json">{ "id": 16 }</pre>
                </section>
                <aside id="metadata"><h2>Metadata</h2></aside>
              </div>
            </div>
            """));
        await page.EvaluateAsync("window.clicked = []; document.addEventListener('click', e => clicked.push(e.target.id))");

        // (1152 - 24) × 3/5 = 676.8: the first pane of the split in the 1,152px content box of the main column.
        (await Box(page, "#toolbar")).Should().Be("264,676.8");
        (await Box(page, "#metadata")).Should().Be("964.8,451.2");
        (await Top(page, "#metadata")).Should().Be(await Top(page, "#document"));
        (await page.EvaluateAsync<string>(
            "(() => { const r = document.getElementById('raw').getBoundingClientRect(); return document.elementFromPoint(r.x + r.width / 2, r.y + r.height / 2).id; })()"))
            .Should().Be("raw");

        // Through the page's input path: the pointer lands on Raw's centre, and Raw hears the click.
        var raw = (await page.BoundingBoxAsync("#raw"))!.Value;
        await page.MouseMoveAsync(raw.X + (raw.Width / 2), raw.Y + (raw.Height / 2));
        await page.MouseDownAsync();
        await page.MouseUpAsync();
        (await page.EvaluateAsync<string>("clicked.join(',')")).Should().Be("raw");

        (await page.ClickAsync("#raw")).Should().BeTrue();
        (await page.ClickAsync("#expand")).Should().BeTrue();
        (await page.EvaluateAsync<string>("clicked.join(',')")).Should().Be("raw,raw,expand");
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// §8.3 line-based placement and §8.5 sparse row auto-placement in a <c>100px 200px 300px</c> grid with a 10px
    /// column gap: the x and width of every item, then the items that share each grid row, top to bottom.
    /// </summary>
    [TestCase("column-gap: 10px",
        """<i id="a" style="grid-row: span 2">a</i><i id="b">b</i><i id="c">c</i><i id="d">d</i><i id="e">e</i><i id="f">f</i>""",
        "a:0,100 b:110,200 c:320,300 d:110,200 e:320,300 f:0,100 / a b c|d e|f",
        TestName = "{m}(a row-spanning item keeps its column in the next row)")]
    [TestCase("column-gap: 10px",
        """<i id="x" style="grid-column: 2">x</i><i id="y">y</i><i id="z">z</i>""",
        "x:110,200 y:320,300 z:0,100 / x y|z",
        TestName = "{m}(a definite column moves the cursor)")]
    [TestCase("gap: 4px 10px",
        """<i id="p" style="grid-column: span 2">p</i><i id="q">q</i><i id="r" style="grid-column: span 2">r</i><i id="s">s</i>""",
        "p:0,310 q:320,300 r:0,310 s:320,300 / p q|r s",
        TestName = "{m}(a span takes the tracks and the gap between them)")]
    [TestCase("column-gap: 10px",
        """<i id="m" style="grid-column: 1 / -1">m</i><i id="n" style="grid-column: -2">n</i><i id="o" style="grid-column: -3 / -1">o</i><i id="t">t</i>""",
        "m:0,620 n:320,300 o:110,510 t:0,100 / m|n|o|t",
        TestName = "{m}(negative lines count from the end of the explicit grid)")]
    [TestCase("column-gap: 10px",
        """<i id="w" style="grid-row: 2">w</i><i id="a1">1</i><i id="a2">2</i><i id="a3">3</i><i id="a4">4</i>""",
        "w:0,100 a1:0,100 a2:110,200 a3:320,300 a4:110,200 / a1 a2 a3|w a4",
        TestName = "{m}(an item locked to a row is placed before the auto-placed ones)")]
    [TestCase("column-gap: 10px",
        """<i id="g1" style="grid-area: 2 / 2 / 3 / 4">g</i><i id="h1" style="grid-column-start: 3">h</i><i id="k1">k</i>""",
        "g1:110,510 h1:320,300 k1:0,100 / h1|g1 k1",
        TestName = "{m}(grid-area and a longhand place items too)")]
    [TestCase("column-gap: 10px; grid-template-rows: auto 1fr",
        """<i id="side" style="grid-row: 1 / -1">s</i><i id="one">1</i><i id="two">2</i><i id="three">3</i><i id="four">4</i>""",
        "side:0,100 one:110,200 two:320,300 three:110,200 four:320,300 / side one two|three four",
        TestName = "{m}(an item spanning the explicit rows occupies its column in both)")]
    public async Task ItemsArePlacedInTheTracksTheirLinesAndTheCursorGiveThem(string container, string items, string expected)
    {
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { Viewport = Desktop });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(
            $$"""
            <style>body { margin: 0 } #g { display: grid; grid-template-columns: 100px 200px 300px; {{container}} }</style>
            <div id="g">{{items}}</div>
            """);

        (await Placement(page)).Should().Be(expected);
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// A browser expands <c>grid-area</c>, <c>grid-row</c> and <c>grid-column</c> into the four longhands, so the three
    /// levels compete in the cascade (https://drafts.csswg.org/css-cascade-5/#cascade-sort) like any other declarations:
    /// a more specific rule's <c>grid-area</c> beats a <c>grid-row</c>, and within one block the later declaration wins.
    /// </summary>
    [TestCase(".a { grid-row: 1 / 3 } #g > #x.a { grid-area: 2 / 2 }",
        """<i id="x" class="a">x</i><i id="y">y</i><i id="z">z</i>""",
        "x:110,200 y:0,100 z:110,200 / y z|x",
        TestName = "{m}(a more specific grid-area beats a grid-row)")]
    [TestCase("",
        """<i id="p" style="grid-column-start: 3; grid-column: 2">p</i><i id="q" style="grid-column: 2; grid-column-start: 3">q</i><i id="s">s</i>""",
        "p:110,200 q:320,300 s:0,100 / p q|s",
        TestName = "{m}(the later of a longhand and a shorthand in one block wins)")]
    [TestCase("",
        """<i id="u" style="grid-area: 1 / 3">u</i><i id="v" style="grid-row: 2; grid-area: 1 / 2">v</i><i id="w" style="grid-column: 1">w</i>""",
        "u:320,300 v:110,200 w:0,100 / u v w",
        TestName = "{m}(a later grid-area overrides a grid-row in one block)")]
    [TestCase(".a { grid-row-start: 2 } .a.reset { grid-row: unset }",
        """<i id="x" class="a reset">x</i><i id="y">y</i>""",
        "x:0,100 y:110,200 / x y",
        TestName = "{m}(a CSS-wide keyword wins like any other declaration)")]
    public async Task PlacementPropertiesCompeteInCascadeOrder(string rules, string items, string expected)
    {
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { Viewport = Desktop });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(
            $$"""
            <style>body { margin: 0 } #g { display: grid; grid-template-columns: 100px 200px 300px; column-gap: 10px } {{rules}}</style>
            <div id="g">{{items}}</div>
            """);

        (await Placement(page)).Should().Be(expected);
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// https://drafts.csswg.org/css-align-3/#valdef-align-self-normal: <c>normal</c> stretches a grid item, but behaves
    /// as <c>start</c> for one with a preferred aspect ratio, which keeps its ratio; an authored <c>stretch</c> still
    /// stretches it to the row. Chromium answers 472 × 265.5 for <c>#c</c> at a 1,416px viewport: a third of it, 16:9.
    /// </summary>
    [Test]
    public async Task AGridItemWithAnAspectRatioKeepsItUnlessItIsToldToStretch()
    {
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { Viewport = Desktop });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(
            "<style>body { margin: 0 } #g { display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)) }</style>"
            + "<div id='g'><div id='tall'>" + string.Concat(Enumerable.Range(1, 20).Select(i => $"<div>{i}</div>"))
            + "</div><div id='c' style='aspect-ratio: 16 / 9'></div><div id='d' style='aspect-ratio: 16 / 9; align-self: stretch'></div></div>");

        (await page.EvaluateAsync<string>(
            """
            ['tall', 'c', 'd'].map(id => { const r = document.getElementById(id).getBoundingClientRect(); return id + ':' + r.x + ',' + r.y + ',' + r.width + 'x' + r.height; }).join(' ')
            """)).Should().Be("tall:0,48,480x336 c:480,48,480x270 d:960,48,480x336");
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// A stretched grid item is taller than its own rows: a short sidebar beside a long column fills the row. A point in
    /// that stretched part, read on a scrolled page before anything measured the item, is the case where a targeted
    /// read could prune the item by counting its rows; every path must hit the item, as the complete layout does.
    /// </summary>
    [Test]
    public async Task APointBelowAStretchedGridItemsOwnRowsHitsItThroughEveryPath()
    {
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { Viewport = new Viewport(800, 120) });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(
            "<style>body { margin: 0 } #g { display: grid; grid-template-columns: 200px 1fr }</style>"
            + "<div id='g'><nav id='short'><a id='link'>Home</a></nav><div id='long'>"
            + string.Concat(Enumerable.Range(1, 20).Select(i => $"<p>{i}</p>")) + "</div></div>");

        // The first geometry reads: #short is two rows (nav, link) stretched to the 21 of #long, 48 to 384 in the document.
        (await page.EvaluateAsync<string>(
            "(() => { scrollTo(0, 200); return [scrollY, document.elementFromPoint(100, 100).id, document.elementsFromPoint(100, 100)[0].id].join(','); })()"))
            .Should().Be("200,short,short");

        var complete = await page.RunOnLoopAsync(engine =>
        {
            var runtime = PageRuntime.Find(engine)!;
            return runtime.Layout.Current().ElementFromPoint(100, 100)?.GetAttribute("id");
        });
        complete.Should().Be("short");

        await page.EvaluateAsync("window.clicked = []; document.addEventListener('click', e => clicked.push(e.target.id))");
        await page.MouseMoveAsync(100, 100);
        await page.MouseDownAsync();
        await page.MouseUpAsync();
        (await page.EvaluateAsync<string>("clicked.join(',')")).Should().Be("short");

        // offsetTop is from the body, the offset parent, whose box starts a row below the document's top.
        (await page.EvaluateAsync<string>(
            "(() => { const s = document.getElementById('short'); const r = s.getBoundingClientRect(); return [r.y, r.height, s.offsetTop, s.offsetHeight, getComputedStyle(s).height].join(','); })()"))
            .Should().Be("-152,336,32,336,336px");
        page.Errors.Should().BeEmpty();
    }

    // Every item's x and width, then the items sharing each grid row, top to bottom.
    private static async Task<string> Placement(Page page)
        => await page.EvaluateAsync<string>(
            """
            (() => {
              const round = v => Math.round(v * 100) / 100;
              const boxes = [...document.querySelectorAll('#g > [id]')].map(e => [e.id, e.getBoundingClientRect()]);
              const columns = boxes.map(([id, r]) => id + ':' + round(r.x) + ',' + round(r.width)).join(' ');
              const tops = [...new Set(boxes.map(([, r]) => r.y))].sort((a, b) => a - b);
              return columns + ' / ' + tops.map(t => boxes.filter(([, r]) => r.y === t).map(([id]) => id).join(' ')).join('|');
            })()
            """) ?? "";

    /// <summary>
    /// One geometry: the point hit test, the complete layout's boxes and the size-only measurements agree on every
    /// element of a document whose grid places items side by side, and so does a ResizeObserver.
    /// </summary>
    [Test]
    public async Task PointQueriesCompleteLayoutsAndMeasurementsAgreeOnAGrid()
    {
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { Viewport = Desktop });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync($"<style>{ShellStyle} #grid2 {{ display: grid; grid-template-columns: 1fr 2fr; align-items: center }}</style>"
            + Shell("""<div id="grid2"><p>one</p><div><p>two</p><p>three</p><p>four</p></div><p>five</p></div>"""));
        await page.EvaluateAsync(
            """
            window.observed = '';
            new ResizeObserver(entries => { for (const e of entries) observed = e.contentRect.width + ''; }).observe(document.getElementById('main'));
            """);

        await page.RunOnLoopAsync(engine =>
        {
            var runtime = PageRuntime.Find(engine)!;
            var point = runtime.Layout.ReadPoint();
            var sizes = runtime.Layout.MeasureSizes();
            var viewport = runtime.Viewport;
            var complete = FlatLayout.Of(runtime.Document, runtime.Layout.Visibility,
                viewport.Width, viewport.Height, runtime.Layout.ScrollY,
                checkpoint: engine.Constraints.Check, token: runtime.Dom.CancellationToken);
            for (var y = 0d; y < 400; y += 5)
            for (var x = 0d; x < viewport.Width; x += 37)
            {
                point.ElementFromPoint(x, y).Should().BeSameAs(complete.ElementFromPoint(x, y), $"point {x},{y}");
            }

            var pending = new Stack<Node>();
            pending.Push(runtime.Document!);
            while (pending.TryPop(out var node))
            {
                if (node is Element element && complete.ClientBoxOf(element) is { } box)
                {
                    point.ClientBoxOf(element).Should().Be(box, element.LocalName);
                    var measured = sizes.Measure(element);
                    measured.Width.Should().Be(box.Width, element.LocalName + " width");
                    measured.Height.Should().Be(box.Height, element.LocalName + " height");
                }

                for (var child = node.FirstChild; child is not null; child = child.NextSibling) pending.Push(child);
            }

            return 0;
        });

        (await page.WaitForIdleAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
        (await page.EvaluateAsync<string>("observed")).Should().Be("1200");
        page.Errors.Should().BeEmpty();
    }
}
