using Jint.Browser;

namespace Jint.Tests.Browser.Layout;

/// <summary>
/// <c>display: contents</c> (https://drafts.csswg.org/css-display-3/#box-generation): the element has no box, and layout
/// treats it as if its children stood in its place. Edge answers the same for the element, for its children in a block,
/// a flex row and a grid, and for the elements the value computes to <c>none</c> on.
/// </summary>
public sealed class DisplayContentsLayoutTests
{
    // Everything here would move the children if the wrapper had a box.
    private const string Wrapper = "display: contents; border: 5px solid; padding: 7px; width: 90px; position: relative; left: 3px";

    private const string Snapshot = """
        (() => {
          const elements = [...document.querySelectorAll('body, body *')].filter(e => !e.classList.contains('wrapper'));
          const boxes = elements.map(e => {
            const r = e.getBoundingClientRect();
            return `${e.localName}#${e.id}: ${r.x},${r.y},${r.width},${r.height} offset ${e.offsetLeft},${e.offsetTop} of ${e.offsetParent?.id || e.offsetParent?.localName}`;
          });
          const hits = [];
          for (let y = 4; y < 400; y += 8) for (let x = 5; x < 420; x += 23) {
            const hit = document.elementFromPoint(x, y);
            hits.push(hit && (hit.id || hit.localName));
          }
          return boxes.join('\n') + '\n' + hits.join(' ');
        })()
        """;

    [TestCase("<div id=p style='width:400px;padding-left:20px'><i id=x>x</i>{0}<i id=z>z</i></div>", "<div id=a style='width:50px'>a</div><div id=b>b<i id=c>c</i></div>", TestName = "in a block")]
    [TestCase("<ul id=p>{0}<li id=z>z</li></ul>", "<li id=a>a</li><li id=b>b</li>", TestName = "in a list")]
    [TestCase("<div id=p style='display:flex;width:300px;gap:6px;border-left:4px solid'>{0}<button id=z style='flex:1'>z</button></div>", "<button id=a style='flex:1'>a</button><button id=b style='flex:2'>b<i id=c>c</i></button>", TestName = "in a flex row")]
    [TestCase("<div id=p style='display:flex;align-items:center;width:300px'><div id=y>y<i>1</i><i>2</i></div>{0}</div><div id=after>after</div>", "<div id=a>a</div><div id=b style='margin-left:auto'>b</div>", TestName = "in a flex row that centres")]
    [TestCase("<div id=p style='display:flex;flex-wrap:wrap;width:300px'><div id=y style='flex:0 0 200px'>y</div>{0}</div><div id=after>after</div>", "<div id=a style='flex:0 0 150px'>a</div><div id=b style='flex:0 0 150px'>b</div>", TestName = "in a wrapping row")]
    [TestCase("<div id=p style='display:flex;flex-direction:column;height:320px;width:300px'><div id=y>y</div>{0}</div>", "<div id=a style='flex:1'>a</div><div id=b style='flex-grow:2'>b</div>", TestName = "in a column that grows")]
    [TestCase("<div id=p style='display:grid;grid-template-columns:100px 200px;width:300px'><i id=y>y</i>{0}</div>", "<i id=a>a</i><i id=b style='grid-column:2'>b</i>", TestName = "in a grid")]
    [TestCase("<div style='display:flex;width:400px'><div id=p style='display:flex'>{0}</div><div id=z style='flex:1'>z</div></div>", "<button id=a style='width:60px'>a</button><button id=b style='width:70px'>b</button>", TestName = "in a row sized by its items")]
    [TestCase("<div style='position:relative;width:200px;margin:0'><div id=p style='padding-left:10px'>{0}</div></div>", "<div id=a style='position:absolute;left:12px;top:16px;width:30%;height:20px'>a</div><div id=b style='padding-left:10%'>b<i id=c>c</i></div>", TestName = "with a positioned child")]
    [TestCase("<div id=p style='position:absolute;left:10px'>{0}</div><div id=z>z</div>", "<div id=a style='width:80px;aspect-ratio:1'>a</div><div id=b>b</div>", TestName = "in a box that shrinks to fit")]
    public async Task TheChildrenStandInThePlaceOfTheElement(string markup, string children)
    {
        await using var browser = new global::Jint.Browser.Browser();
        var expected = await SnapshotOf(string.Format(markup, children));

        (await SnapshotOf(string.Format(markup, $"<div class=wrapper style='{Wrapper}'>{children}</div>"))).Should().Be(expected);
        (await SnapshotOf(string.Format(markup, $"<div class=wrapper style='{Wrapper}'><b class=wrapper style='display:contents'></b><section class=wrapper style='{Wrapper}'>{children}</section>text</div>")))
            .Should().Be(expected, "one inside another is no box either");

        async Task<string?> SnapshotOf(string body)
        {
            var page = await browser.NewPageAsync();
            await page.SetContentAsync($"<body style='margin:0'>{body}");
            var snapshot = await page.EvaluateAsync<string>(Snapshot);
            await PointHitTestTests.Compare(page);
            page.Errors.Should().BeEmpty();
            return snapshot;
        }
    }

    [Test]
    public async Task TheElementItselfHasNoBox()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync($"""
            <body style="margin: 0"><div id="parent"><div id="wrapper" style="{Wrapper}"><button id="child" onclick="this.title = 'clicked'">x</button></div></div>
            """);

        (await page.EvaluateAsync<string>("""
            (() => {
              const e = document.getElementById('wrapper');
              const r = e.getBoundingClientRect();
              return [e.getClientRects().length, r.x, r.y, r.width, r.height, e.clientLeft, e.clientWidth, e.clientHeight, e.offsetLeft, e.offsetTop, e.offsetWidth,
                e.offsetHeight, e.scrollWidth, e.scrollHeight, e.offsetParent, getComputedStyle(e).width, getComputedStyle(e).paddingLeft].join();
            })()
            """)).Should().Be("0,0,0,0,0,0,0,0,0,0,0,0,0,0,,90px,7px");
        (await page.EvaluateAsync<string>("document.elementsFromPoint(5, 50).map(e => e.id || e.localName).join()")).Should().Be("child,parent,body,html");
        (await page.EvaluateAsync<string>("document.getElementById('child').offsetParent.localName")).Should().Be("body", "a position means nothing without a box");
        (await page.BoundingBoxAsync("#wrapper")).Should().BeNull();
        (await page.ClickAsync("#wrapper")).Should().BeFalse();
        (await page.ClickAsync("#child")).Should().BeTrue();
        (await page.EvaluateAsync<string>("document.getElementById('child').title")).Should().Be("clicked");
        page.Errors.Should().BeEmpty();
    }

    /// <summary>https://drafts.csswg.org/css-display-3/#root: the root element always has a box.</summary>
    [Test]
    public async Task TheRootKeepsItsBoxAndTheBodyNeedsNone()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<html style='display: contents'><body style='display: contents'><div id=a>a</div></body></html>");

        (await page.EvaluateAsync<string>("getComputedStyle(document.documentElement).display + ',' + getComputedStyle(document.body).display")).Should().Be("block,contents");
        (await page.EvaluateAsync<string>("document.documentElement.getClientRects().length + ',' + document.body.getClientRects().length + ',' + a.getBoundingClientRect().y + ',' + a.offsetParent"))
            .Should().Be("1,0,16,null");
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// A hidden element that is out of flow takes no space, unless its layer is hidden with it. The layer is the box
    /// around it, not a wrapper without one.
    /// </summary>
    [Test]
    public async Task AHiddenOverlayInsideTheElementTakesNoSpace()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("""
            <body><div id=wrapper style="display: contents; visibility: hidden; position: absolute"><div id=overlay style="position: absolute">o</div><div id=row>r</div></div><div id=after>a</div>
            """);

        (await page.EvaluateAsync<string>("[overlay, row, after].map(e => e.getClientRects().length + ':' + e.getBoundingClientRect().y).join()")).Should().Be("0:0,1:32,1:48");
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// What a page measured before a change must not answer after it (docs/design/layout-invalidation.md): the box that
    /// holds a wrapper's children is not their parent, and a wrapper can start and stop to have a box.
    /// </summary>
    [TestCase("display: block")]
    [TestCase("display: flex; width: 300px")]
    [TestCase("display: flex; flex-wrap: wrap; width: 90px")]
    [TestCase("display: flex; flex-direction: column; height: 400px")]
    [TestCase("display: grid; grid-template-columns: 1fr 2fr; width: 300px")]
    [TestCase("position: absolute; left: 4px")]
    public async Task AChangeReachesTheBoxAroundTheElement(string holder)
    {
        string[] changes =
        [
            "inner.append(node('n1'))",
            "wrapper.prepend(node('n2'))",
            "a.remove()",
            "a2.style.width = '64px'",
            "inner.className = ''",
            "wrapper.className = ''",
            "wrapper.append(node('n3'))",
            "wrapper.className = 'c'",
            "n3.append(node('n4'))",
            "inner.className = 'c'",
            "n4.className = 'c'",
            "n4.append(node('n5'), node('n6'))",
            "n5.style.display = 'none'",
            "wrapper.style.display = 'none'",
            "n4.append(node('n7'))",
            "wrapper.style.display = ''",
            "first.after(wrapper)",
            "holder.append(n4)",
            "inner.replaceChildren(node('n8'))",
        ];
        List<string?>[] seen = [[], []];
        foreach (var retained in new[] { false, true })
        {
            // Configuring the engine turns the retained measurements off, so every answer is a fresh one. A snapshot is
            // then hundreds of layouts in one task, and how long they take is not asserted: hence the wedge ceiling.
            var options = new BrowserOptions { MaxTaskDuration = TestBudgets.WedgeCeiling };
            if (!retained) options.ConfigureEngine(_ => { });
            await using var browser = new global::Jint.Browser.Browser(options);
            var page = await browser.NewPageAsync();
            await page.SetContentAsync($$"""
                <style>
                  .c { display: contents }
                  .wrap { display: flex; flex-wrap: wrap; flex: 1 } .wrap div { flex: 0 0 60% }
                </style>
                <div id=holder style="{{holder}}"><div id=first style="width: 30px">f</div><div id=wrapper class=c><div id=a>a</div><div id=inner class=c><div id=a2 style="width: 32px">b</div></div></div><div id=last class=wrap><div>1</div><div>2</div></div></div>
                <div id=end>end</div>
                """);
            await page.EvaluateAsync("globalThis.node = id => { const e = document.createElement('div'); e.id = id; e.textContent = id; return e; }; void 0");
            seen[retained ? 1 : 0].Add(await page.EvaluateAsync<string>(Snapshot));
            foreach (var change in changes)
            {
                await page.EvaluateAsync($"{change}; void 0");
                seen[retained ? 1 : 0].Add(await page.EvaluateAsync<string>(Snapshot));
            }

            page.Errors.Should().BeEmpty();
        }

        for (var i = 0; i < seen[0].Count; i++)
        {
            seen[1][i].Should().Be(seen[0][i], i == 0 ? "of the first read" : $"after {changes[i - 1]}");
        }

        seen[0].Distinct().Count().Should().BeGreaterThan(changes.Length / 2, "the changes move boxes");
    }

    /// <summary>
    /// https://drafts.csswg.org/css-display-3/#unbox: the value computes to <c>none</c> where the element is not drawn from
    /// its content, or its content means nothing outside it.
    /// </summary>
    [Test]
    public async Task TheValueComputesToNoneWhereContentCannotStandAlone()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("""
            <style>.c, .c * { display: contents }</style>
            <div class=c><input><textarea></textarea><select></select><img><video></video><audio controls></audio><canvas></canvas><iframe></iframe><embed><object></object><meter></meter><progress></progress><br><wbr></div>
            <div class=c><button>b</button><fieldset><legend>l</legend></fieldset><details open><summary>s</summary></details><label>l</label><table><tr><td>t</td></tr></table><a href=x>a</a><hr></div>
            <svg class=c><rect/></svg>
            <svg><g class=c></g><svg class=c></svg><a class=c></a><switch class=c></switch><use class=c /><text><tspan class=c>t</tspan><textPath class=c></textPath></text></svg>
            <svg><rect class=c /><text class=c></text><defs class=c></defs><foreignObject class=c></foreignObject><symbol class=c></symbol></svg>
            <math class=c><mi>x</mi></math>
            <template id=probe></template>
            """);

        const string Displays = "(selector => [...document.querySelectorAll(selector)].filter(e => getComputedStyle(e).display !== 'VALUE').map(e => e.localName).join())";
        (await page.EvaluateAsync<string>(Displays.Replace("VALUE", "none") + "('div:nth-of-type(1) *, body > .c:not(div), body > svg:nth-of-type(3) .c, math *')")).Should().BeEmpty("these are not drawn");
        (await page.EvaluateAsync<string>(Displays.Replace("VALUE", "contents") + "('div:nth-of-type(2) *, body > svg:nth-of-type(2) .c')")).Should().BeEmpty("the content of these stands alone");
        (await page.EvaluateAsync<string>("[...document.querySelectorAll('div:nth-of-type(1) *')].filter(e => e.checkVisibility() || e.getClientRects().length).map(e => e.localName).join()")).Should().BeEmpty();
        page.Errors.Should().BeEmpty();
    }
}
