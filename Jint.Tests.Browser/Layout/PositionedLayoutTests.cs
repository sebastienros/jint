using Jint.Browser;

namespace Jint.Tests.Browser.Layout;

/// <summary>
/// An absolutely positioned box is sized and placed horizontally in its containing block by its width, <c>left</c> and
/// <c>right</c>, then moved by a translation (CSS 2 §10.3.7, CSS Transforms 1 §6), and <c>offsetParent</c> names that
/// containing block. Widths are what Edge gives the same markup.
/// </summary>
public sealed class PositionedLayoutTests
{
    private static async Task<global::Jint.Browser.Page> PageWithAsync(string body)
    {
        var browser = new global::Jint.Browser.Browser(new BrowserOptions { Viewport = new Viewport(800, 600) });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<!doctype html><style>body{margin:0} #box{min-width:100px}</style>" + body);
        return page;
    }

    private static Task<string?> RectOf(global::Jint.Browser.Page page, string id)
        => page.EvaluateAsync<string>($"(() => {{ const b = document.getElementById('{id}').getBoundingClientRect(); return b.left + ',' + b.right; }})()");

    [Test]
    public async Task ARightInsetEndsTheBoxThatFarFromItsContainingBlocksRightEdge()
    {
        var page = await PageWithAsync("<div style='display:flex'><i style='width:100px;flex:none'>a</i><div id='host' style='position:relative;width:400px;flex:none'><span id='box' style='position:absolute;right:10px'>x</span></div></div>");
        (await RectOf(page, "host")).Should().Be("100,500");
        (await RectOf(page, "box")).Should().Be("390,490");
        (await page.EvaluateAsync<string>("document.getElementById('box').offsetParent.id")).Should().Be("host");
        (await page.EvaluateAsync<double>("document.getElementById('box').offsetLeft")).Should().Be(290);
    }

    [Test]
    public async Task ALeftInsetStartsTheBoxFromItsContainingBlocksLeftEdge()
    {
        var page = await PageWithAsync("<div style='display:flex'><i style='width:100px;flex:none'>a</i><div id='host' style='position:relative;width:400px;flex:none'><div><span id='box' style='position:absolute;left:25%'>x</span></div></div></div>");
        (await RectOf(page, "box")).Should().Be("200,300");
        (await RectOf(page, "host")).Should().Be("100,500");
    }

    [Test]
    public async Task ABoxWithBothInsetsAutoKeepsItsStaticPosition()
    {
        var page = await PageWithAsync("<div style='display:flex'><i style='width:100px;flex:none'>a</i><div id='host' style='position:relative;width:400px;flex:none'><span id='box' style='position:absolute'>x</span></div></div>");
        (await RectOf(page, "box")).Should().Be("100,200");
    }

    [Test]
    public async Task WithNoPositionedAncestorTheViewportIsTheContainingBlock()
    {
        var page = await PageWithAsync("<div style='width:400px'><span id='box' style='position:absolute;right:0'>x</span></div>");
        (await RectOf(page, "box")).Should().Be("700,800");
        (await page.EvaluateAsync<string>("document.getElementById('box').offsetParent.tagName")).Should().Be("BODY");
    }

    // A box around 16px of content, so that a shrink-to-fit width shows, and its x and width as "x,width".
    private static async Task<string?> BoxAsync(string markup)
    {
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { Viewport = new Viewport(800, 600) });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<!doctype html><style>body{margin:0} i{display:inline-block;width:16px;height:16px;vertical-align:top}</style>" + markup);
        page.Errors.Should().BeEmpty();
        return await page.EvaluateAsync<string>("(() => { const b = document.getElementById('x').getBoundingClientRect(); return b.x + ',' + b.width; })()");
    }

    [TestCase("left:0;right:210px", "0,190")]
    [TestCase("left:10px;right:20px", "10,370")]
    [TestCase("inset:0 16px", "16,368")]
    [TestCase("inset:0", "0,400")]
    [TestCase("left:25%;right:10%", "100,260")]
    [TestCase("left:-10px;right:-30px", "-10,440")]
    [TestCase("left:calc(50% - 20px);right:calc(1rem + 4px)", "180,200")]
    [TestCase("inset:0 10px;padding:0 5px;border:2px solid", "10,380")]
    [TestCase("inset:0 10px;width:stretch", "10,380")]
    [TestCase("inset:0 100px;transform:translateX(50%)", "200,200")]
    // Never less than its own padding and border.
    [TestCase("left:300px;right:300px", "300,0")]
    [TestCase("left:300px;right:300px;padding:0 5px", "300,10")]
    [TestCase("left:300px;right:300px;padding:0 5px;box-sizing:border-box", "300,10")]
    [TestCase("inset:0;max-width:20px;padding:0 40px;box-sizing:border-box", "0,80")]
    [TestCase("inset:0;max-width:100px", "0,100")]
    [TestCase("inset:0;max-width:100px;padding:0 5px", "0,110")]
    [TestCase("inset:0;max-width:50%", "0,200")]
    [TestCase("inset:0;min-width:500px", "0,500")]
    [TestCase("left:300px;right:300px;min-width:60px", "300,60")]
    // A width of its own, or one from its content, is not stretched between them.
    [TestCase("inset:0;width:50px", "0,50")]
    [TestCase("inset:0;width:fit-content", "0,16")]
    [TestCase("inset:0;width:min-content", "0,16")]
    [TestCase("inset:0;width:max-content", "0,16")]
    public async Task WithBothInsetsSetTheBoxIsAsWideAsTheyLeaveOfItsContainingBlock(string style, string expected)
        => (await BoxAsync($"<div style='position:relative;width:400px;height:50px'><div id=x style='position:absolute;{style}'><i></i></div></div>"))
            .Should().Be(expected);

    /// <summary>
    /// CSS 2 §10.1: the containing block is the nearest positioned ancestor's padding box, or the viewport, 800px here, for
    /// a fixed box and without one. Its parent, narrower or padded, has no say in the box's width, percentages included.
    /// </summary>
    [TestCase("<div style='position:relative;width:400px'><div style='width:200px'>{0}</div></div>", "position:absolute;inset:0 10px", "10,380")]
    [TestCase("<div style='position:relative;width:400px'><div style='padding:0 30px'>{0}</div></div>", "position:absolute;inset:0 10px", "10,380")]
    [TestCase("<div style='position:relative;width:400px'><div style='width:200px'>{0}</div></div>", "position:absolute;inset:0;max-width:50%", "0,200")]
    [TestCase("<div style='position:relative;width:400px'><div style='width:200px'>{0}</div></div>", "position:absolute;left:0;width:50%", "0,200")]
    [TestCase("<div style='position:relative;width:400px'><div style='width:10px'>{0}</div></div>", "position:absolute;left:0", "0,16")]
    [TestCase("<div style='position:relative;width:400px'><div style='width:10px'>{0}</div></div>", "position:absolute;right:0", "384,16")]
    [TestCase("<div style='position:relative;width:400px;padding:0 20px'>{0}</div>", "position:absolute;inset:0", "0,440")]
    [TestCase("<div style='position:relative;width:400px;padding:0 20px'>{0}</div>", "position:absolute;left:0;width:50%", "0,220")]
    [TestCase("<div style='position:relative;width:400px;display:flex'>{0}</div>", "position:absolute;inset:0 10px", "10,380")]
    [TestCase("<div style='position:relative;width:400px;display:grid;grid-template-columns:100px 1fr'>{0}</div>", "position:absolute;inset:0 10px", "10,380")]
    [TestCase("<div style='display:flex;width:600px'><div style='flex:0 0 100px'></div><div style='position:relative;flex:1'><div style='width:50px'>{0}</div></div></div>", "position:absolute;inset:0 10px", "110,480")]
    [TestCase("<div style='position:relative;width:400px'><div style='position:absolute;inset:0 50px'>{0}</div></div>", "position:absolute;inset:0 10px", "60,280")]
    [TestCase("<div style='position:relative;width:400px'>{0}</div>", "position:fixed;inset:0 10px", "10,780")]
    [TestCase("<div style='position:relative;width:400px'>{0}</div>", "position:fixed;left:0;width:50%", "0,400")]
    [TestCase("<div style='width:400px'>{0}</div>", "position:fixed;left:20px;right:30px", "20,750")]
    [TestCase("<div style='width:400px'>{0}</div>", "position:absolute;inset:0 10px", "10,780")]
    [TestCase("<div style='width:400px'>{0}</div>", "position:absolute;left:0;width:50%", "0,400")]
    public async Task TheWidthFollowsFromTheContainingBlockNotTheParent(string around, string style, string expected)
        => (await BoxAsync(around.Replace("{0}", $"<div id=x style='{style}'><i></i></div>", StringComparison.Ordinal))).Should().Be(expected);

    /// <summary>
    /// CSS 2 §10.1 and CSSOM View: a containing block's borders are outside the box its positioned content is placed in, and
    /// <c>offsetLeft</c> is measured from the same edge, without the transforms that moved either. The box as
    /// "x,width,offsetLeft", and its container as "clientLeft,clientWidth,scrollWidth". Every value is what Edge gives.
    /// </summary>
    [TestCase("border:5px solid", "left:0;width:16px", "5,16,0", "5,400,400")]
    [TestCase("border:5px solid", "right:0;width:16px", "389,16,384", "5,400,400")]
    [TestCase("border:5px solid", "right:10%;width:10px", "355,10,350", "5,400,400")]
    [TestCase("border:5px solid", "left:-20px;width:10px", "-15,10,-20", "5,400,400")]
    [TestCase("border:5px solid;border-left-width:9px", "left:10%;width:50%", "49,200,40", "9,400,400")]
    [TestCase("border:5px solid;padding:0 7px", "left:0;right:0", "5,414,0", "5,414,414")]
    [TestCase("border:5px solid;padding:0 7px", "width:16px", "12,16,7", "5,414,414")]
    [TestCase("border:5px solid;padding:0 20px;box-sizing:border-box", "left:0;width:100%", "5,390,0", "5,390,390")]
    [TestCase("border:5px solid;display:flex", "right:0;width:50px", "355,50,350", "5,400,400")]
    [TestCase("border:5px solid", "left:10px;width:100px;transform:translateX(20px)", "35,100,10", "5,400,400")]
    [TestCase("", "inset:0 100px;transform:translateX(50%)", "200,200,100", "0,400,400")]
    [TestCase("position:absolute;left:0;border:5px solid;transform:translateX(30px)", "left:0;width:16px", "35,16,0", "5,400,400")]
    // CSS Backgrounds 3 §3.3: a border with a style and no width is medium, 3px, and any width is whole pixels.
    [TestCase("border:solid", "left:0;width:16px", "3,16,0", "3,400,400")]
    [TestCase("border:thin solid", "left:0;width:16px", "1,16,0", "1,400,400")]
    [TestCase("border:thick solid", "left:0;width:16px", "5,16,0", "5,400,400")]
    [TestCase("border-left:dashed", "left:0;width:16px", "3,16,0", "3,400,400")]
    [TestCase("border:2.6px solid", "left:0;width:16px", "2,16,0", "2,400,400")]
    [TestCase("border:0.4px solid", "left:0;width:16px", "1,16,0", "1,400,400")]
    [TestCase("border:5px none", "left:0;width:16px", "0,16,0", "0,400,400")]
    public async Task APositionedBoxAndItsOffsetStartInsideTheBorderOfItsContainingBlock(string container, string style, string box, string client)
    {
        var page = await PageWithAsync($"<div id='host' style='position:relative;width:400px;{container}'><div id='inner' style='position:absolute;{style}'></div></div>");
        (await page.EvaluateAsync<string>("(() => { const e = document.getElementById('inner'), b = e.getBoundingClientRect(); return [b.x, b.width, e.offsetLeft].join(); })()")).Should().Be(box);
        (await page.EvaluateAsync<string>("(() => { const e = document.getElementById('host'); return [e.clientLeft, e.clientWidth, e.scrollWidth].join(); })()")).Should().Be(client);
        (await page.EvaluateAsync<string>("document.getElementById('inner').offsetParent.id")).Should().Be("host");
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// The same edge for boxes in flow, as "clientLeft,clientWidth,offsetLeft" of each: a flex item, a box inside padding, and
    /// one in a static parent, whose offset parent is the body, from which browsers count the parent's border. A vertical border
    /// takes no space in rows, so <c>clientTop</c> stays zero, as does <c>clientLeft</c> for an inline box.
    /// </summary>
    [TestCase("<div style='position:relative;width:400px;border:5px solid;padding:0 7px'><div id='x' style='border:3px solid;border-left-width:4px;width:50px'></div></div>", "4,50,7")]
    [TestCase("<div style='position:relative;width:400px;border:5px solid;display:flex'><div style='flex:0 0 50px'></div><div id='x' style='flex:0 0 50px;border:1px solid'></div></div>", "1,50,50")]
    [TestCase("<div style='width:400px;border:5px solid'><div id='x' style='width:50px'></div></div>", "0,50,5")]
    [TestCase("<div style='width:400px'><span id='x' style='display:inline-block;width:30px;border:5px solid'></span></div>", "5,30,0")]
    public async Task ABoxInFlowReportsItsBorderAndItsOffsetFromInsideItsOffsetParents(string markup, string expected)
    {
        var page = await PageWithAsync(markup + "<div><span id='inline' style='border:5px solid'>x</span></div>");
        (await page.EvaluateAsync<string>("(() => { const e = document.getElementById('x'); return [e.clientLeft, e.clientWidth, e.offsetLeft].join(); })()")).Should().Be(expected);
        (await page.EvaluateAsync<string>("[document.getElementById('x').clientTop, document.getElementById('inline').clientLeft].join()")).Should().Be("0,0");
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// CSSOM View's offsetParent is the nearest ancestor of either kind, so a static element in a cell measures from the cell,
    /// and the cell from its table, although a positioned box holds the table.
    /// </summary>
    [Test]
    public async Task ATableCellInsideAPositionedBoxIsStillTheNearerOffsetParent()
    {
        var page = await PageWithAsync("<div id='host' style='position:relative;width:400px'><table id='table'><tr><td id='cell' style='border:3px solid;padding:0'><div id='inner' style='width:50px'></div><div id='placed' style='position:absolute;left:0'></div></td></tr></table></div>");
        (await page.EvaluateAsync<string>("['inner', 'cell', 'table', 'placed'].map(id => document.getElementById(id).offsetParent.id).join()")).Should().Be("cell,table,host,host");
        (await page.EvaluateAsync<double>("document.getElementById('inner').offsetLeft")).Should().Be(0);
    }

    /// <summary>
    /// CSS Sizing 3 §5.1: a shrink-to-fit width is of the whole box, so it holds the box's own padding and border and its
    /// content's, whose authored widths are clamped; inside it, a percentage of it does not count (§5.2.1). A padded popover, which
    /// the user-agent sheet gives <c>inset: 0; width: fit-content</c>, keeps room for its content.
    /// </summary>
    [TestCase("left:0;padding:0 5px;border:2px solid", "<i></i>", 30)]
    [TestCase("left:0;padding:0 5px;box-sizing:border-box", "<i></i>", 26)]
    [TestCase("inset:0;width:fit-content;padding:0 5px", "<i></i>", 26)]
    [TestCase("left:0;display:flex;padding:0 5px", "<i></i>", 26)]
    [TestCase("left:0;padding:0 5%", "<i></i>", 56)]
    [TestCase("left:0;display:flex;padding:0 5%", "<i></i>", 56)]
    [TestCase("left:0", "<div style='padding:0 5%'><i></i></div>", 16)]
    [TestCase("left:0", "<div style='padding:0 7px'><i></i></div>", 30)]
    [TestCase("left:0", "<div style='display:flex;padding:0 5px'><i></i></div>", 26)]
    [TestCase("left:0", "<div style='width:50px;padding:0 7px'></div>", 64)]
    [TestCase("left:0", "<div style='width:50px;padding:0 7px;box-sizing:border-box'></div>", 50)]
    [TestCase("left:0", "<div style='width:30px;padding:0 20px;box-sizing:border-box'></div>", 40)]
    [TestCase("left:0", "<div style='min-width:60px'><i></i></div>", 60)]
    [TestCase("left:0", "<div style='width:90px;max-width:60px'><i></i></div>", 60)]
    [TestCase("left:0", "<div style='width:50%'><i></i></div>", 16)]
    [TestCase("left:0;max-width:200px;padding:0 5px", "<div style='width:300px'></div>", 210)]
    public async Task AShrinkToFitWidthIsOfTheWholeBox(string style, string content, double width)
        => (await BoxAsync($"<div style='position:relative;width:400px;height:50px'><div id=x style='position:absolute;{style}'>{content}</div></div>"))
            .Should().Be($"0,{width}");

    [Test]
    public async Task AnOverlayInsetFromTheRightLeavesWhatIsBesideItToAPress()
    {
        var page = await PageWithAsync("""
            <div style="position:relative;width:400px">
              <button id="under" style="width:400px" onclick="window.pressed = 'under'">wide</button>
              <div id="overlay" style="position:absolute;top:16px;left:0;right:210px" onclick="window.pressed = 'overlay'">overlay</div>
            </div>
            """);
        (await RectOf(page, "overlay")).Should().Be("0,190");
        (await page.EvaluateAsync<string>("(() => { const b = document.getElementById('under').getBoundingClientRect(); return [100, 189, 191, 399].map(x => document.elementFromPoint(x, b.top + b.height / 2).id).join(); })()")).Should().Be("overlay,overlay,under,under");
        (await page.ClickAsync("#under")).Should().BeTrue();
        (await page.EvaluateAsync<string>("window.pressed")).Should().Be("under");
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task ATranslationMovesTheBoxAndWhatIsInsideIt()
    {
        var page = await PageWithAsync("<div style='position:relative;width:400px'><div id='box' style='position:absolute;left:0;transform:translate(-20px, 5px)'><b id='inner'>x</b></div></div>"
            + "<p id='moved' style='position:absolute;left:300px;transform:translateX(-50%)'>y</p>");
        (await RectOf(page, "box")).Should().Be("-20,80");
        (await page.EvaluateAsync<double>("document.getElementById('inner').getBoundingClientRect().left")).Should().Be(-20);
        (await page.EvaluateAsync<double>("document.getElementById('moved').getBoundingClientRect().left")).Should().BeLessThan(300);
    }

    [Test]
    public async Task AMenuPopperAlignsToTheEndOfItsToggleOpensBackIntoTheViewport()
    {
        // Popper's bottom-end placement of a Bootstrap .dropdown-menu-end under a toggle at the viewport's right edge.
        var page = await PageWithAsync("""
            <div style="display:flex;justify-content:flex-end"><div style="width:16px">
              <button id="toggle">v</button>
              <ul id="menu" style="position:absolute;inset:0px 0px auto auto;margin:0;min-width:10rem;transform:translate(-32px, 40px)">
                <li><a id="item" href="#" onclick="window.picked = true; return false">Run now</a></li>
              </ul>
            </div></div>
            """);
        (await RectOf(page, "menu")).Should().Be("608,768");
        (await page.ClickAsync("#item")).Should().BeTrue();
        (await page.EvaluateAsync<bool>("window.picked === true")).Should().BeTrue();
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// The same placement in a bordered offset parent. Popper 2 measures the toggle from the parent's rectangle plus its
    /// <c>clientLeft</c>, gives a menu aligned to the end <c>right: 0</c>, and translates it by what is left of the parent's
    /// <c>clientWidth</c>. The border counts in all three or in none: in only one, every menu is off by its width.
    /// </summary>
    [TestCase("border:5px solid")]
    [TestCase("border:solid thick;border-left:none;padding:0 12px")]
    [TestCase("")]
    public async Task AMenuPopperPlacesInABorderedParentEndsWhereItsToggleEnds(string parent)
    {
        var page = await PageWithAsync($$"""
            <div style="display:flex"><i style="width:100px;flex:none"></i>
              <div id="parent" style="position:relative;width:400px;flex:none;{{parent}}">
                <div style="display:flex"><i style="width:200px;flex:none"></i><button id="toggle" style="border:0;padding:0;width:40px;flex:none">v</button></div>
                <div id="menu" style="position:absolute;inset:0 0 auto auto;width:160px"><button id="item" onclick="window.picked = true">Run now</button></div>
              </div>
            </div>
            """);
        await page.EvaluateAsync("""
            (() => {
              const [parent, toggle, menu] = ['parent', 'toggle', 'menu'].map(id => document.getElementById(id));
              const outer = parent.getBoundingClientRect(), reference = toggle.getBoundingClientRect();
              const x = reference.left - outer.left - parent.clientLeft + reference.width - menu.offsetWidth;
              menu.style.transform = `translate(${x - (parent.clientWidth - menu.offsetWidth)}px, 0px)`;
            })()
            """);
        var toggle = (await RectOf(page, "toggle"))!.Split(',');
        (await RectOf(page, "menu")).Should().Be($"{int.Parse(toggle[1], System.Globalization.CultureInfo.InvariantCulture) - 160},{toggle[1]}");
        (await page.ClickAsync("#item")).Should().BeTrue();
        (await page.EvaluateAsync<bool>("window.picked === true")).Should().BeTrue();
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task AnOverlayThatTakesNoPointerLetsAClickThroughAndItsChildBackIn()
    {
        // CSS UI 4 §6.2: a canvas grid laid over its toolbox, transparent to the pointer; a child can take it back.
        var page = await PageWithAsync("""
            <div style="display:flex">
              <button id="under" style="width:100px;flex:none" onclick="window.pressed = 'under'"><div>a</div><div>b</div><div>c</div></button>
              <div style="position:relative;width:300px;flex:none">
                <div id="overlay" style="position:absolute;left:-100px;width:400px;height:80px;pointer-events:none">
                  <div>grid</div><div>grid</div>
                  <a id="live" href="#" style="pointer-events:auto" onclick="window.pressed = 'live'; return false">live</a>
                </div>
              </div>
            </div>
            """);
        // The overlay covers the button's lower rows, where a press lands.
        (await RectOf(page, "overlay")).Should().Be("0,400");
        (await page.EvaluateAsync<string>("(() => { const b = document.getElementById('under').getBoundingClientRect(); return document.elementFromPoint(b.left + 2, b.top + b.height / 2).closest('button')?.id ?? 'covered'; })()"))
            .Should().Be("under");
        (await page.EvaluateAsync<string>("(() => { const b = document.getElementById('live').getBoundingClientRect(); return document.elementFromPoint(b.left + 1, b.top + b.height / 2).id; })()"))
            .Should().Be("live");
        (await page.ClickAsync("#under")).Should().BeTrue();
        (await page.EvaluateAsync<string>("window.pressed")).Should().Be("under");
        (await page.ClickAsync("#live")).Should().BeTrue();
        (await page.EvaluateAsync<string>("window.pressed")).Should().Be("live");
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task AStaticElementInATableCellMeasuresFromTheCellAndAFixedBoxHasNoOffsetParent()
    {
        var page = await PageWithAsync("<table><tr><td id='cell'><span id='inside'>x</span></td></tr></table><div id='fixed' style='position:fixed;left:0'>f</div>");
        (await page.EvaluateAsync<string>("document.getElementById('inside').offsetParent.id")).Should().Be("cell");
        (await page.EvaluateAsync<bool>("document.getElementById('fixed').offsetParent === null")).Should().BeTrue();
    }
}
