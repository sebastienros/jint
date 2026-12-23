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

    [Test]
    public async Task ABorderedContainingBlockLeavesItsBordersOut()
        => (await BoxAsync("<div style='position:relative;width:400px;border:5px solid;box-sizing:border-box'><div id=x style='position:absolute;inset:0 10px'><i></i></div></div>"))
            .Should().EndWith(",370");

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
