using Jint.Browser;

namespace Jint.Tests.Browser.Layout;

/// <summary>
/// A math function that mixes a percentage with a length (https://drafts.csswg.org/css-values-4/#calc-computed-value)
/// keeps its text in a computed value, since only layout knows the size its percentage is of. Every box that takes a
/// percentage takes it there: <c>calc(100% - 100px)</c>, <c>min(100%, 120px)</c>. Every expectation is what Edge gives
/// the same markup.
/// </summary>
public sealed class LengthPercentageMathTests
{
    private const string Reset = "<style>body { margin: 0 } i { display: inline-block; width: 16px; height: 16px; vertical-align: top }</style>";

    [TestCase("width: calc(100% - 100px)", 300)]
    [TestCase("width: min(100%, 120px)", 120)]
    [TestCase("max-width: calc(100% - 100px)", 300)]
    [TestCase("width: 10px; min-width: calc(50% + 10px)", 210)]
    [TestCase("width: calc(100% - 100px); padding: 0 calc(1% + 1px)", 310)]
    public async Task ABlocksWidth(string style, double width)
        => (await BoxesAsync($"<div style='width:400px'><div id=x style='{style}'><i></i></div></div>", "x")).Should().Be($"x:0,{width}");

    [TestCase("width: calc(100% - 300px)", "x:0,100 sp:100,300")]
    [TestCase("flex: 0 0 calc(50% + 10px)", "x:0,210 sp:210,190")]
    [TestCase("flex: 0 0 0; min-width: calc(50% + 10px)", "x:0,210 sp:210,190")]
    [TestCase("flex: 1; max-width: calc(25% - 10px)", "x:0,90 sp:90,310")]
    [TestCase("width: calc(50% - 300px)", "x:0,0 sp:0,400")]
    [TestCase("flex: 0 0 min(100%, 120px)", "x:0,120 sp:120,280")]
    [TestCase("flex: 0 0 max(25%, 10px)", "x:0,100 sp:100,300")]
    [TestCase("flex: 0 0 clamp(50px, 25%, 80px)", "x:0,80 sp:80,320")]
    [TestCase("flex: 0 0 CALC((100% - 40PX) / 4)", "x:0,90 sp:90,310")]
    public async Task AFlexItemsLengths(string style, string expected)
        => (await BoxesAsync($"<div style='display:flex;width:400px'><span id=x style='{style}'><i></i></span><div id=sp style='flex:1'></div></div>", "x", "sp"))
            .Should().Be(expected);

    [TestCase("width: calc(100% - 100px)", "x:0,300")]
    [TestCase("left: calc(50% - 10px)", "x:190,16")]
    [TestCase("left: calc(10% - 100px)", "x:-60,16")]
    [TestCase("right: calc(50% - 10px)", "x:194,16")]
    public async Task APositionedBoxsWidthAndInsets(string style, string expected)
        => (await BoxesAsync($"<div style='position:relative;width:400px;height:50px'><div id=x style='position:absolute;{style}'><i></i></div></div>", "x"))
            .Should().Be(expected);

    [Test]
    public async Task AGridsColumnTracks()
        => (await BoxesAsync("<div style='display:grid;width:400px;grid-template-columns:calc(100% - 300px) 300px'><div id=a></div><div id=b></div></div>", "a", "b"))
            .Should().Be("a:0,100 b:100,300");

    /// <summary>
    /// https://drafts.csswg.org/css-align-3/#column-row-gap: a gap's percentage is of the row's inner width, and of zero
    /// while a content-sized row is sized from its items.
    /// </summary>
    [Test]
    public async Task AFlexRowsGap()
        => (await BoxesAsync("<div style='display:flex;width:400px'><div id=g style='display:flex;column-gap:calc(12.5% + 4px)'><span id=a><i></i></span><span id=b><i></i></span></div><div id=sp style='flex:1'></div></div>", "g", "a", "b", "sp"))
            .Should().Be("g:0,36 a:0,16 b:24.5,16 sp:36,364");

    /// <summary>Three columns that share a row less its two gaps fill it, and their rounding wraps none of them.</summary>
    [TestCase(400)]
    [TestCase(1000)]
    [TestCase(1337)]
    public async Task ThreeColumnsOfAWrappingRowStayOnOneLine(int width)
    {
        const string column = "<span style='flex: 0 0 calc((100% - 2 * 20px) / 3)'><i></i></span>";
        await using var browser = NewBrowser();
        var page = await PageWithAsync(browser, $"<div id=r style='display:flex;flex-wrap:wrap;column-gap:20px;width:{width}px'>{column}{column}{column}</div>");
        (await page.EvaluateAsync<int>("new Set([...document.getElementById('r').children].map(c => c.getBoundingClientRect().y)).size")).Should().Be(1);
        page.Errors.Should().BeEmpty();
    }

    /// <summary>The percentage follows its container: a retained measurement does not outlive the width it came from.</summary>
    [Test]
    public async Task AWidthFollowsItsContainer()
    {
        await using var browser = NewBrowser();
        var page = await PageWithAsync(browser, "<div id=c style='width:400px'><div id=x style='width:calc(100% - 100px)'><i></i></div></div>");
        (await page.EvaluateAsync<string>(
            """
            const width = () => document.getElementById('x').getBoundingClientRect().width;
            const before = width();
            document.getElementById('c').style.width = '600px';
            `${before} ${width()} ${getComputedStyle(document.getElementById('x')).width}`
            """)).Should().Be("300 500 500px");
        page.Errors.Should().BeEmpty();
    }

    private static global::Jint.Browser.Browser NewBrowser() => new(new BrowserOptions { Viewport = new Viewport(800, 600) });

    private static async Task<Page> PageWithAsync(global::Jint.Browser.Browser browser, string markup)
    {
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Reset + markup);
        return page;
    }

    // "id:x,width" for each element, as getBoundingClientRect answers them.
    private static async Task<string> BoxesAsync(string markup, params string[] ids)
    {
        await using var browser = NewBrowser();
        var page = await PageWithAsync(browser, markup);
        var boxes = await page.EvaluateAsync<string>(
            $"[{string.Join(",", ids.Select(id => $"'{id}'"))}].map(id => {{ const r = document.getElementById(id).getBoundingClientRect(); const round = v => Math.round(v * 100) / 100; return id + ':' + round(r.x) + ',' + round(r.width); }}).join(' ')") ?? "";
        page.Errors.Should().BeEmpty();
        return boxes;
    }
}
