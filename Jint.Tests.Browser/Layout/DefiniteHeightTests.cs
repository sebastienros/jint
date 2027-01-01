#nullable enable

using Jint.Browser;

namespace Jint.Tests.Browser.Layout;

/// <summary>
/// A definite height in the flat layout (https://www.w3.org/TR/CSS2/visudet.html#the-height-property): what a box
/// reports, where its neighbours and its content go, and that a script which sizes a child from its container settles
/// where it does in CSS.
/// </summary>
public sealed class DefiniteHeightTests
{
    private const string Reset = "<!doctype html><style>body { margin: 0 }</style>";

    [TestCase("height: 400px", 400)]
    [TestCase("height: 300px", 300)]
    [TestCase("height: calc(100px + 10rem)", 260)]
    [TestCase("height: 50vh", 360)]
    [TestCase("height: 10px", 16)]
    [TestCase("height: 50%", 16)]
    [TestCase("height: auto", 16)]
    public async Task ABlockReportsItsDefiniteHeightEverywhere(string style, double height)
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await PageAsync(browser, $$"""
            <div id=box style="{{style}}"></div><div id=after>after</div>
            <script>
              window.observed = [];
              new ResizeObserver(e => observed.push(e[0].contentRect.height, e[0].borderBoxSize[0].blockSize)).observe(box);
            </script>
            """);

        await IdleAsync(page);
        (await page.EvaluateAsync<string>("[box.getBoundingClientRect().height, box.clientHeight, box.offsetHeight, ...observed, parseFloat(getComputedStyle(box).height)].join()"))
            .Should().Be(string.Join(",", Enumerable.Repeat(height, 6)));
        (await page.EvaluateAsync<double>("after.getBoundingClientRect().top - box.getBoundingClientRect().bottom")).Should().Be(0);
        (await HitAsync(page, "box")).Should().Be("box");
        (await HitAsync(page, "after")).Should().Be("after");
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// A percentage of a definite containing block, through a column that grows its item and a row that stretches its
    /// item (https://drafts.csswg.org/css-flexbox/#definite-sizes), and of an indefinite one, which is <c>auto</c>.
    /// </summary>
    [TestCase("<div style='height:400px'><div id=box style='height:100%'></div></div>", 400)]
    [TestCase("<div style='height:400px'><div style='height:50%'><div id=box style='height:50%'></div></div></div>", 100)]
    [TestCase("<div style='height:400px'><div id=box style='height:calc(100% - 100px)'></div></div>", 300)]
    [TestCase("<div style='height:400px'><div><div id=box style='height:100%'></div></div></div>", 16)]
    [TestCase("<div style='display:flex;flex-direction:column;height:400px'><p>head</p><div style='flex:1'><div id=box style='height:100%'></div></div></div>", 368)]
    [TestCase("<div style='display:flex;height:400px'><div style='flex:1'><div id=box style='height:100%'></div></div></div>", 384)]
    [TestCase("<div style='display:flex;height:400px'><div id=box style='flex:1;height:100%'></div></div>", 400)]
    [TestCase("<div style='display:flex'><div style='height:400px'></div><div id=box></div></div>", 400)]
    [TestCase("<div style='display:flex'><div style='height:400px'></div><div id=box style='height:100px'></div></div>", 100)]
    [TestCase("<div style='position:fixed;display:flex;flex-direction:column;height:400px'><p>head</p><div id=box style='flex:1'></div></div>", 368)]
    public async Task APercentageIsOfADefiniteContainingBlock(string markup, double height)
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await PageAsync(browser, markup);
        (await page.EvaluateAsync<string>("[box.getBoundingClientRect().height, box.offsetHeight].join()")).Should().Be($"{height},{height}");
        (await HitAsync(page, "box")).Should().Be("box");
        await NestsAsync(page);
    }

    /// <summary>
    /// What overflows the body scrolls the viewport (https://drafts.csswg.org/css-overflow-3/#overflow-propagation), so a
    /// height that is a percentage of the viewport all the way up is only a minimum.
    /// </summary>
    [TestCase("html, body { height: 100% }", TestName = "{m}(html and body)")]
    [TestCase("html { height: 100% } body { min-height: 100% }", TestName = "{m}(html)")]
    [TestCase("html, body, #root { height: 100% }", TestName = "{m}(root)")]
    [TestCase("html, body, #root, #app { height: 100% }", TestName = "{m}(root and app)")]
    [TestCase("html, body { height: 100% } #root { height: calc(100% - 50px) }", TestName = "{m}(part of it)")]
    public async Task ADocumentIsAsLongAsItsContentWhenItsHeightsAreTheViewports(string heights)
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await PageAsync(browser, $"<style>{heights}</style><div id=root><div id=app>{Sections}</div></div><p id=after>after</p>");
        (await SectionHeightsAsync(page)).Should().Be("400,400,400,400");
        (await HitAsync(page, "s3")).Should().Be("s3");
        (await HitAsync(page, "after")).Should().Be("after");
        await NestsAsync(page);
    }

    [TestCase("#root { height: 400px }")]
    [TestCase("#root { height: 400px } #app { height: 100% }")]
    public async Task AFixedHeightStaysFixedInABodyAsTallAsTheViewport(string heights)
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await PageAsync(browser, $"<style>html, body {{ height: 100% }} {heights}</style><div id=root><div id=app>{Sections}</div></div>");
        (await page.EvaluateAsync<string>("[root.getBoundingClientRect().height, document.documentElement.scrollHeight].join()")).Should().Be("400,720");
        await NestsAsync(page);
    }

    /// <summary>Heights that are no whole number of rows add up to the viewport and leave nothing to scroll.</summary>
    [Test]
    public async Task HeightsOfAViewportThatIsNoWholeNumberOfRowsFillItExactly()
    {
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { Viewport = new Viewport(1280, 1080) });
        var page = await PageAsync(browser, "<style>html, body, #root { height: 100% }</style><div id=root><div style='height:50%'><div id=box style='height:100%'></div></div></div>");
        (await page.EvaluateAsync<string>("scrollTo(0, 500); [scrollY, document.body.offsetHeight, root.offsetHeight, box.offsetHeight].join()")).Should().Be("0,1080,1080,540");
    }

    // ---- Charts. Each page logs every size a chart is given and stops after 60, so growth shows as "60".

    /// <summary>
    /// A page with <paramref name="beside"/> and a chart in a container, sized as a library does it: Recharts'
    /// <c>ResponsiveContainer</c> sizes a wrapper from the 100% box around it, react-virtualized's <c>AutoSizer</c> from the
    /// parent's <c>offsetHeight</c> less its padding, inside a 0 by 0 box, and Chart.js a canvas from the
    /// <c>clientHeight</c> of its positioned container. Each does so in a later task.
    /// </summary>
    private static string Chart(string library, string container, string beside = "")
    {
        var (style, chart, observed, size) = library switch
        {
            "Recharts" => ("", "<div id=responsive style='width:100%;height:100%'><div id=chart><b></b></div></div>", "responsive", "entries[0].contentRect.height"),
            "AutoSizer" => ("", "<div style='height:0;width:0;overflow:visible'><div id=chart><b></b></div></div>", "container",
                "container.offsetHeight - parseInt(getComputedStyle(container).paddingTop, 10) - parseInt(getComputedStyle(container).paddingBottom, 10)"),
            _ => ("position:relative;", "<canvas id=chart></canvas>", "container", "container.clientHeight"),
        };
        return $$"""
            <div id=container style="{{style}}{{container}}">{{beside}}{{chart}}</div>
            <script>
              window.log = [];
              new ResizeObserver(entries => {
                const size = {{size}};
                if (log.length < 60) { log.push(size); setTimeout(() => chart.style.height = size + 'px', 0); }
              }).observe({{observed}});
            </script>
            """;
    }

    private const string Positioned = "<span style='position:absolute;top:0;right:0'>x</span>";

    [TestCase("Recharts", "height:400px", "", 400)]
    [TestCase("Recharts", "height:400px", "<h2>title</h2>", 400)]
    [TestCase("Recharts", "", "", 48)]
    [TestCase("Recharts", "", "<h2>title</h2>", 48)]
    [TestCase("Recharts", "height:400px;display:flex", "", 400)]
    [TestCase("Recharts", "height:400px;display:flex;flex-direction:column", "<h2>title</h2>", 400)]
    [TestCase("AutoSizer", "height:400px", "<h2>title</h2>", 400)]
    [TestCase("AutoSizer", "height:400px;padding:10px 0;box-sizing:border-box", "", 380)]
    [TestCase("AutoSizer", "", "", 64)]
    [TestCase("AutoSizer", "", "<h2>title</h2>", 80)]
    [TestCase("Chart.js", "height:40vh", "", 288)]
    [TestCase("Chart.js", "height:40vh", "<h2>title</h2>", 288)]
    [TestCase("Chart.js", "height:40vh", Positioned, 288)]
    [TestCase("Chart.js", "", "", 32)]
    [TestCase("Chart.js", "", Positioned, 48)]
    public async Task AChartSettles(string library, string container, string beside, int size)
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await PageAsync(browser, Chart(library, container, beside) + "<p id=after>after</p>");
        await SettlesAtAsync(page, size);
    }

    [TestCase("Recharts", "height:400px", 400)]
    [TestCase("Recharts", "height:100%", 720)]
    [TestCase("Recharts", "height:50%", 360)]
    [TestCase("Recharts", "", 48)]
    [TestCase("AutoSizer", "height:400px", 400)]
    [TestCase("AutoSizer", "height:100%", 720)]
    [TestCase("AutoSizer", "", 64)]
    [TestCase("Chart.js", "height:400px", 400)]
    [TestCase("Chart.js", "height:100%", 720)]
    [TestCase("Chart.js", "", 32)]
    public async Task AChartSettlesInARootAsTallAsTheViewport(string library, string container, int size)
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await PageAsync(browser, $"<style>html, body, #root {{ height: 100% }}</style><div id=root>{Chart(library, container)}</div>");
        await SettlesAtAsync(page, size);
    }

    /// <summary>Every SVG element is a box with a row, so a drawing with more of them than its height has rows is as tall as they are.</summary>
    [Test]
    public async Task AChartWithMoreElementsThanRowsSettlesAtItsRows()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await PageAsync(browser, Chart("Recharts", "height:400px").Replace("<b></b>", $"<svg>{string.Concat(Enumerable.Repeat("<path/>", 60))}</svg>", StringComparison.Ordinal));
        await SettlesAtAsync(page, 1008);
    }

    /// <summary>
    /// A chart in an item its flex container sizes follows the container both ways, also where the height is no whole
    /// number of rows.
    /// </summary>
    [TestCase("flex-direction:column;height:400px", "368,168,568")]
    [TestCase("flex-direction:column;height:405px", "373,168,568")]
    [TestCase("height:405px", "389,184,584")]
    public async Task AChartInAFlexItemFollowsItsContainer(string container, string sizes)
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await PageAsync(browser, $"<div id=outer style='display:flex;{container}'><h2>t</h2><div style='flex:1'>{Chart("Recharts", "height:100%")}</div></div>");
        await IdleAsync(page);
        await page.EvaluateAsync("outer.style.height = '200px'; void 0");
        await IdleAsync(page);
        await page.EvaluateAsync("outer.style.height = '600px'; void 0");
        await SettlesAtAsync(page, 568 + (container.StartsWith("height", StringComparison.Ordinal) ? 16 : 0));
        (await page.EvaluateAsync<string>("log.join()")).Should().Be(sizes);
    }

    /// <summary>What fills the rest of an auto-height container settles, as it does in CSS.</summary>
    [Test]
    public async Task AChildSizedFromWhatItsContainerLeavesItSettles()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await PageAsync(browser, """
            <div id=container><h2 id=title>title</h2><div id=chart style="height:200px"></div></div>
            <script>
              window.log = [];
              new ResizeObserver(() => { const h = container.offsetHeight - title.offsetHeight; if (log.push(h) < 60) setTimeout(() => chart.style.height = h + 'px', 0); }).observe(container);
            </script>
            """);

        // The container is 14 rows for the title and the 200px, which it reports: 208px is what is left of it.
        await SettlesAtAsync(page, 208);
    }

    /// <summary>
    /// A chart as tall as a container that is as tall as its content, title included, grows without end in CSS too. The
    /// other two do not: an empty box has a row here, and a percentage of the viewport is a minimum here.
    /// </summary>
    [TestCase("", "<h2>title</h2>")]
    [TestCase("", "<div></div>")]
    [TestCase("height:100%", "<h2>title</h2>")]
    public async Task AChartBesideOtherContentInAContainerThatGrowsDoesNotSettle(string container, string beside)
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await PageAsync(browser, "<style>html, body { height: 100% }</style>" + Chart("Chart.js", container, beside));
        await IdleAsync(page);
        (await page.EvaluateAsync<string>("[log.length, log[59] - log[58]].join()")).Should().Be("60,16");
    }

    // ---- Nesting, hits and reach

    /// <summary>
    /// A box is never shorter than its content's rows. Rows with a height of their own add nothing to it: the first keep
    /// what their height adds while there is room, and every one is still hit at its centre.
    /// </summary>
    [TestCase(60, "", 976, 16)]
    [TestCase(10, "height:40px", 300, 40)]
    [TestCase(60, "height:40px", 976, 40)]
    public async Task ContentTallerThanADefiniteHeightStaysReachable(int count, string row, int height, int rowHeight)
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await PageAsync(browser,
            $"<div id=list style='height:300px;overflow:auto'>{string.Concat(Enumerable.Range(0, count).Select(i => $"<div id=r{i} class=row style='{row}'>row</div>"))}</div><p id=after>after</p>");
        (await page.EvaluateAsync<int>("list.offsetHeight")).Should().Be(height);
        (await page.EvaluateAsync<string>("[...new Set([...document.querySelectorAll('.row')].map(r => r.offsetHeight))].join()")).Should().Be($"{rowHeight}");
        for (var i = 0; i < count; i++)
        {
            (await HitAsync(page, $"r{i}")).Should().Be($"r{i}");
        }

        (await HitAsync(page, "after")).Should().Be("after");
        await NestsAsync(page);
    }

    [TestCase("<div id=box style='height:400px'><button id=a>a</button></div>", TestName = "{m}(block)")]
    [TestCase("<div id=box style='height:400px'><button id=a style='height:40px'>a</button><button id=b style='height:60px'>b</button></div>", TestName = "{m}(sized children)")]
    [TestCase("<div style='display:flex;align-items:center'><button id=a>a</button><div id=box style='height:400px'></div></div>", TestName = "{m}(centred row)")]
    [TestCase("<div style='display:flex;flex-wrap:wrap;width:200px'><button id=a style='width:150px;height:100px'>a</button><button id=b style='width:150px;height:50px'>b</button></div>", TestName = "{m}(wrapping row)")]
    [TestCase("<div style='display:flex;flex-wrap:wrap-reverse;width:200px;height:60px'><button id=a style='width:150px;height:100px'>a</button><button id=b style='width:150px;height:50px'>b</button></div>", TestName = "{m}(squeezed wrapping row)")]
    [TestCase("<div style='display:grid;grid-template-columns:1fr 1fr'><button id=a style='height:100px'>a</button><button id=b>b</button><button id=c style='height:30px'>c</button></div>", TestName = "{m}(grid)")]
    [TestCase("<div style='display:grid;grid-template-columns:1fr 1fr;height:60px'><button id=a style='height:100px'>a</button><button id=b>b</button><button id=c style='height:30px'>c</button></div>", TestName = "{m}(squeezed grid)")]
    [TestCase("<div style='position:relative'><button id=a style='position:absolute'>a</button><div id=box style='height:400px'></div></div>", TestName = "{m}(positioned before)")]
    [TestCase("<div style='position:relative'><div id=box style='height:400px'></div><button id=a style='position:absolute'>a</button></div>", TestName = "{m}(positioned after)")]
    [TestCase("<div style='position:relative'><button id=a>a</button><div id=box style='position:absolute;top:0;height:400px'></div></div><button id=b>b</button>", TestName = "{m}(positioned box)")]
    [TestCase("<div style='position:absolute;height:300px;width:200px'><button id=a style='height:100px'>a</button><button id=b>b</button></div>", TestName = "{m}(inside a positioned box)")]
    public async Task ClicksHitWhatTheRectanglesSay(string markup)
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await PageAsync(browser, markup + "<p id=after>after</p>");
        foreach (var id in new[] { "a", "b", "c", "after" })
        {
            if (await page.EvaluateAsync<bool>($"!!document.getElementById('{id}')")) (await HitAsync(page, id)).Should().Be(id);
        }

        await NestsAsync(page);

        // Every point agrees with the complete layout's order: the last box, in tree order, that holds it.
        (await page.EvaluateAsync<string>("""
            (() => {
              const boxes = [...document.querySelectorAll('html, body, body *')].map(e => [e, e.getBoundingClientRect()]);
              const wrong = [];
              for (let y = 2; y < 716; y += 7) for (const x of [5, 160, 700]) {
                const hit = boxes.filter(([, r]) => x >= r.left && x < r.right && y >= r.top && y < r.bottom).pop();
                const actual = document.elementFromPoint(x, y);
                if ((hit ? hit[0] : null) !== actual) wrong.push(`${x},${y}: ${actual && actual.outerHTML.slice(0, 40)}`);
              }
              return wrong.slice(0, 5).join(' | ');
            })()
            """)).Should().BeEmpty();
    }

    /// <summary>What a kept count says after a change is what a fresh one does.</summary>
    [TestCase("box.style.height = '100px'")]
    [TestCase("box.style.height = ''")]
    [TestCase("inner.style.height = '700px'")]
    [TestCase("inner.append(document.createElement('i'))")]
    [TestCase("box.style.display = 'none'")]
    [TestCase("box.remove()")]
    [TestCase("outer.style.height = '500px'")]
    [TestCase("outer.style.height = ''")]
    [TestCase("outer.style.display = 'flex'")]
    [TestCase("document.documentElement.style.height = document.body.style.height = '100%'; outer.style.height = '100%'")]
    [TestCase("document.styleSheets[0].insertRule('#plain { height: 90px }', 0)")]
    [TestCase("item.style.minWidth = '300px'")]
    [TestCase("item.style.height = '90px'")]
    [TestCase("column.firstElementChild.append(document.createElement('i'), document.createElement('i'))")]
    [TestCase("column.style.height = 'auto'")]
    public async Task KeptCountsAgreeWithFreshOnes(string change)
    {
        const string Markup = """
            <!doctype html><style>body { margin: 0 }</style>
            <div id=outer style="height:320px"><div id=box style="height:50%"><div id=inner style="height:40px"><b>x</b></div></div><div id=plain>p</div></div>
            <div style="display:flex;width:400px"><div id=item>i</div><div style="flex:1"><div style="display:flex;flex-wrap:wrap"><u style="width:150px;height:60px">1</u><u style="width:150px;height:30px">2</u></div></div></div>
            <div id=column style="display:flex;flex-direction:column;height:300px"><p>head</p><div style="flex:1"><div style="height:100%"><s>x</s></div></div></div>
            <p id=after>after</p>
            """;
        string? expected = null;
        foreach (var customized in new[] { true, false })
        {
            // An engine a host customizes keeps nothing between reads.
            var options = new BrowserOptions();
            if (customized) options.ConfigureEngine(_ => { });
            await using var browser = new global::Jint.Browser.Browser(options);
            var page = await browser.NewPageAsync();
            await page.SetContentAsync(Markup);
            await page.EvaluateAsync("""
                window.snapshot = () => JSON.stringify([...document.querySelectorAll('body, body *')].map(e => {
                  const r = e.getBoundingClientRect();
                  return [e.tagName, e.id, r.x, r.y, r.width, r.height, e.offsetHeight];
                }));
                snapshot();
                """);
            await page.EvaluateAsync(change + "; void 0");
            var actual = await page.EvaluateAsync<string>("snapshot()");
            if (customized) expected = actual;
            else actual.Should().Be(expected);
            await NestsAsync(page);
            page.Errors.Should().BeEmpty();
        }
    }

    private static async Task<Page> PageAsync(global::Jint.Browser.Browser browser, string markup)
    {
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Reset + markup);
        return page;
    }

    private static async Task IdleAsync(Page page)
        => (await page.WaitForIdleAsync(TimeSpan.FromSeconds(20))).Should().BeTrue();

    private const string Sections = "<section id=s0>s</section><section id=s1>s</section><section id=s2>s</section><section id=s3>s</section><style>section { height: 400px }</style>";

    private static Task<string?> SectionHeightsAsync(Page page)
        => page.EvaluateAsync<string>("[s0, s1, s2, s3].map(s => s.getBoundingClientRect().height).join()");

    private static async Task SettlesAtAsync(Page page, int size)
    {
        await IdleAsync(page);
        var log = await page.EvaluateAsync<string>("log.join()");
        log!.Split(',').Length.Should().BeLessThanOrEqualTo(3, log);
        (await page.EvaluateAsync<string>("[log.at(-1), chart.offsetHeight].join()")).Should().Be($"{size},{size}", log);
        (await HitAsync(page, "after")).Should().BeOneOf("after", "missing");
        await NestsAsync(page);
        page.Errors.Should().BeEmpty();
    }

    // What a click on the centre of an element hits.
    private static Task<string?> HitAsync(Page page, string id)
        => page.EvaluateAsync<string>($$"""
            (() => {
              const e = document.getElementById('{{id}}');
              if (!e) return 'missing';
              e.scrollIntoView({ block: 'center' });
              const r = e.getBoundingClientRect();
              return document.elementFromPoint(r.x + r.width / 2, r.y + r.height / 2)?.id;
            })()
            """);

    private static async Task NestsAsync(Page page)
        => (await page.EvaluateAsync<string>("""
            [...document.querySelectorAll('body, body *')].filter(e => {
              const r = e.getBoundingClientRect(), p = e.parentElement.getBoundingClientRect();
              return e.getClientRects().length && (r.top < p.top - 0.01 || r.bottom > p.bottom + 0.01);
            }).map(e => e.outerHTML.slice(0, 60)).join(' | ')
            """)).Should().BeEmpty();
}
