using Jint.Browser;

namespace Jint.Tests.Browser.Layout;

/// <summary>
/// A flex item's sizes as CSS Flexbox §9.2 resolves them: a percentage against a container whose size is indefinite,
/// lengths under <c>box-sizing: content-box</c>, and the automatic minimum of a box that is not a scroll container.
/// Every expectation is what Edge gives the same markup, whose 16px inline blocks stand in for the flat model's
/// one-row content.
/// </summary>
public sealed class FlexItemSizeTests
{
    private const string Reset = "<style>body { margin: 0 } i { display: inline-block; width: 16px; height: 16px; vertical-align: top }</style>";

    /// <summary>
    /// https://drafts.csswg.org/css-flexbox/#flex-basis-property: a percentage flex-basis against a container whose size
    /// is indefinite is <c>content</c>, and a percentage width does not resolve either while a content-sized row is
    /// sized from its items. The row is as wide as their content; laid out at that width, the percentage resolves.
    /// </summary>
    [TestCase("flex-basis: 50%", TestName = "{m}(flex-basis)")]
    [TestCase("width: 50%", TestName = "{m}(width)")]
    [TestCase("flex-basis: calc(50% + 10px)", TestName = "{m}(flex-basis math)")]
    [TestCase("width: calc(50% + 10px)", TestName = "{m}(width math)")]
    [TestCase("max-width: calc(50% + 2px)", TestName = "{m}(max-width math)")]
    public async Task APercentageInAContentSizedRowIsItsItemsContentWhileTheRowIsSized(string size)
    {
        await using var browser = NewBrowser();
        var page = await PageWithAsync(browser, ContentSizedRow(size));
        (await Boxes(page, "g", "a", "b", "sp")).Should().Be("g:0,32 a:0,16 b:16,16 sp:32,368");
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// https://drafts.csswg.org/css-flexbox/#flex-basis-property: a <c>content</c> basis is the item's content size,
    /// whatever its width (§9.2 step 3, https://drafts.csswg.org/css-flexbox/#algo-main-item), and the item grows
    /// from there.
    /// </summary>
    [TestCase("<div style='display:flex;width:400px'><span id=x style='flex-basis:content;width:100px'><i></i></span><div id=y style='flex:1'></div></div>",
        "x:0,16 y:16,384", TestName = "{m}(flex-basis)")]
    [TestCase("<div style='display:flex;width:400px'><span id=x style='flex:1 1 content;width:100px'><i></i></span><span id=y style='flex:1 1 content'><i></i></span></div>",
        "x:0,200 y:200,200", TestName = "{m}(flex)")]
    public async Task AContentBasisIsTheItemsContentWhateverItsWidth(string markup, string expected)
    {
        await using var browser = NewBrowser();
        var page = await PageWithAsync(browser, markup);
        (await Boxes(page, "x", "y")).Should().Be(expected);
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// While a content-sized row is sized from its items, an item whose basis is no length — <c>content</c>, or a
    /// percentage of the row's indefinite width — counts its width, as Edge's does; laid out at the row's width, the
    /// basis is its content or that percentage.
    /// </summary>
    [TestCase("flex-basis: content; width: 100px", "g:0,116 a:0,16 b:16,16 sp:116,284", TestName = "{m}(content)")]
    [TestCase("flex-basis: 50%; width: 100px", "g:0,116 a:0,58 b:58,16 sp:116,284", TestName = "{m}(percentage)")]
    [TestCase("flex-basis: calc(50% + 10px); width: 100px", "g:0,116 a:0,68 b:68,16 sp:116,284", TestName = "{m}(percentage math)")]
    public async Task AContentSizedRowCountsTheWidthOfAnItemWithoutALengthBasis(string size, string expected)
    {
        await using var browser = NewBrowser();
        var page = await PageWithAsync(browser, ContentSizedRow(size));
        (await Boxes(page, "g", "a", "b", "sp")).Should().Be(expected);
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// https://drafts.csswg.org/css-sizing-3/#cyclic-percentage-contribution: while a content-sized row is sized from
    /// its items, an item's percentage min-width resolves against zero rather than giving way to its automatic
    /// minimum, so it widens the row no more than its basis does; laid out at the row's width, the percentage resolves.
    /// Math keeps the length beside such a percentage, and so does padding.
    /// </summary>
    [TestCase("flex-basis: 0; min-width: 50%", "g:0,16 a:0,8 b:8,16 sp:16,384", TestName = "{m}(zero basis)")]
    [TestCase("min-width: 50%", "g:0,32 a:0,16 b:16,16 sp:32,368", TestName = "{m}(content basis)")]
    [TestCase("flex-basis: 0; min-width: calc(50% + 10px)", "g:0,26 a:0,23 b:23,16 sp:26,374", TestName = "{m}(calc)")]
    [TestCase("min-width: calc(50% + 10px)", "g:0,32 a:0,26 b:26,16 sp:32,368", TestName = "{m}(calc, content basis)")]
    [TestCase("flex-basis: 0; min-width: calc(50% + 10px); padding: 0 5px", "g:0,36 a:0,38 b:38,16 sp:36,364", TestName = "{m}(calc, content-box)")]
    [TestCase("flex-basis: 0; min-width: calc(50% - 10px)", "g:0,16 a:0,0 b:0,16 sp:16,384", TestName = "{m}(calc below zero)")]
    [TestCase("flex-basis: 0; min-width: max(50%, 10px)", "g:0,26 a:0,13 b:13,16 sp:26,374", TestName = "{m}(max)")]
    [TestCase("flex-basis: 0; min-width: min(50%, 10px)", "g:0,16 a:0,8 b:8,16 sp:16,384", TestName = "{m}(min)")]
    [TestCase("flex-basis: 0; min-width: clamp(10px, 50%, 30px)", "g:0,26 a:0,13 b:13,16 sp:26,374", TestName = "{m}(clamp)")]
    public async Task APercentageMinWidthIsZeroWhileAContentSizedRowIsSized(string size, string expected)
    {
        await using var browser = NewBrowser();
        var page = await PageWithAsync(browser, ContentSizedRow(size));
        (await Boxes(page, "g", "a", "b", "sp")).Should().Be(expected);
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// https://drafts.csswg.org/css-box-sizing-3/#box-sizing: under the initial <c>content-box</c>, an item's width,
    /// flex-basis, min-width and max-width size its content box, and its border box adds its horizontal padding and
    /// border; under <c>border-box</c> they size the border box.
    /// </summary>
    [TestCase("<div style='display:flex;width:400px'><span id=x style='width:100px;min-width:50px;padding:0 10px'><i></i></span><div id=sp style='flex:1'></div></div>",
        "x:0,120", TestName = "{m}(width)")]
    [TestCase("<div style='display:flex;width:100px'><span id=x style='flex:0 1 auto;width:100px;min-width:50px;padding:0 10px'><i></i></span><div id=s style='flex:0 0 80px'></div></div>",
        "x:0,70", TestName = "{m}(min-width)")]
    [TestCase("<div style='display:flex;width:400px'><span id=x style='flex:0 0 100px;padding:0 10px;border-left:5px solid'><i></i></span><div id=sp style='flex:1'></div></div>",
        "x:0,125", TestName = "{m}(flex-basis and a border)")]
    [TestCase("<div style='display:flex;width:400px'><span id=x style='flex:1 0 0;max-width:100px;padding:0 10px'><i></i></span><div id=sp style='flex:1'></div></div>",
        "x:0,120", TestName = "{m}(max-width)")]
    [TestCase("<div style='display:flex;width:400px'><span id=x style='box-sizing:border-box;width:100px;min-width:50px;padding:0 10px'><i></i></span><div id=sp style='flex:1'></div></div>",
        "x:0,100", TestName = "{m}(border-box)")]
    public async Task AContentBoxItemsLengthsAddItsPaddingAndBorder(string markup, string expected)
    {
        await using var browser = NewBrowser();
        var page = await PageWithAsync(browser, markup);
        (await Boxes(page, "x")).Should().Be(expected);
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// https://drafts.csswg.org/css-box-sizing-3/#box-sizing: a <c>border-box</c> box holds its padding and border however
    /// small the length it specifies, since its content is never narrower than zero. An item starts from there when it
    /// grows, and gives up only its content when it shrinks (https://drafts.csswg.org/css-flexbox/#resolve-flexible-lengths).
    /// </summary>
    [TestCase("<div style='display:flex;width:400px'><div id=x style='%width:40px'></div><div id=y style='flex:1'></div></div>", "x:0,64 y:64,336", TestName = "{m}(width)")]
    [TestCase("<div style='display:flex;width:400px'><div id=x style='%flex:0 0 40px'></div><div id=y style='flex:1'></div></div>", "x:0,64 y:64,336", TestName = "{m}(flex-basis)")]
    [TestCase("<div style='display:flex;width:400px'><div id=x style='%flex:1;max-width:40px'></div><div id=y style='flex:1'></div></div>", "x:0,64 y:64,336", TestName = "{m}(max-width)")]
    [TestCase("<div style='display:flex;width:400px'><div id=x style='%flex:none;width:10px;min-width:40px'></div><div id=y style='flex:1'></div></div>", "x:0,64 y:64,336", TestName = "{m}(min-width)")]
    [TestCase("<div style='display:flex;width:400px'><div id=x style='box-sizing:border-box;padding:0 10%;flex:0 0 40px'></div><div id=y style='flex:1'></div></div>", "x:0,80 y:80,320", TestName = "{m}(percentage padding)")]
    [TestCase("<div style='display:flex;width:400px'><div id=x style='box-sizing:border-box;padding:0 10px;flex:1'></div><div id=y style='flex:1'></div></div>", "x:0,210 y:210,190", TestName = "{m}(grows from its padding)")]
    [TestCase("<div style='display:flex;width:400px'><div id=x style='box-sizing:border-box;padding:0 10px;flex:1 1 100px'></div><div id=y style='flex:1 1 100px'></div></div>", "x:0,200 y:200,200", TestName = "{m}(grows from a wider basis)")]
    [TestCase("<div style='display:flex;width:50px'><div id=x style='%flex:0 1 100px;min-width:0'></div><div id=y></div></div>", "x:0,64 y:64,0", TestName = "{m}(shrinks)")]
    [TestCase("<div style='display:flex;width:50px'><div id=x style='padding:0 30px;flex:0 1 100px;min-width:0'></div><div id=y></div></div>", "x:0,60 y:60,0", TestName = "{m}(content-box shrinks)")]
    // Edge rounds these to its 1/64px: 78.58 and 121.42.
    [TestCase("<div style='display:flex;width:200px'><div id=x style='%flex:0 1 100px;min-width:0'></div><div id=y style='flex:0 1 300px;min-width:0'></div></div>", "x:0,78.57 y:78.57,121.43", TestName = "{m}(shrinks by its content)")]
    [TestCase("<div style='display:flex;flex-wrap:wrap;width:120px'><div id=x style='%flex:0 0 40px'></div><div id=y style='%flex:0 0 40px'></div></div>", "x:0,64 y:0,64", TestName = "{m}(wraps)")]
    [TestCase("<div style='display:flex;width:400px'><div id=x style='display:flex'><div style='%width:40px'></div></div><div id=y style='flex:1'></div></div>", "x:0,64 y:64,336", TestName = "{m}(in a content-sized row)")]
    [TestCase("<div style='display:flex;width:70px'><div id=x style='display:flex'><div style='%width:40px'></div></div><div id=y style='flex:0 0 40px'></div></div>", "x:0,64 y:64,40", TestName = "{m}(in a content-sized row that must shrink)")]
    [TestCase("<div style='%width:40px' id=x><div id=y></div></div>", "x:0,64 y:32,0", TestName = "{m}(a block's width)")]
    [TestCase("<div style='width:400px'><div id=x style='%max-width:40px'></div><div id=y style='%width:10%'></div></div>", "x:0,64 y:0,64", TestName = "{m}(a block's max-width and percentage width)")]
    [TestCase("<div style='width:40px'><div id=x style='min-width:0;padding:0 30px'></div><div id=y style='%width:70px'></div></div>", "x:0,60 y:0,70", TestName = "{m}(a block in a narrower parent)")]
    [TestCase("<div style='display:flex;flex-direction:column;width:400px'><div id=x style='%width:40px'></div><div id=y></div></div>", "x:0,64 y:0,400", TestName = "{m}(an item of a column)")]
    public async Task ABoxIsNeverNarrowerThanItsPaddingAndBorder(string markup, string expected)
    {
        await using var browser = NewBrowser();
        var page = await PageWithAsync(browser, markup.Replace("'%", "'box-sizing:border-box;padding:0 30px;border:2px solid;", StringComparison.Ordinal));
        (await Boxes(page, "x", "y")).Should().Be(expected);
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// https://drafts.csswg.org/css-flexbox/#min-size-auto: only a scroll container's automatic minimum is zero. Overflow
    /// <c>clip</c> makes no scroll container, so a clipped item keeps its content; one whose other axis is hidden is
    /// one, since its visible axis then computes to <c>auto</c> (https://drafts.csswg.org/css-overflow-3/#overflow-properties).
    /// </summary>
    [TestCase("overflow: clip", 16)]
    [TestCase("overflow: visible", 16)]
    [TestCase("overflow-x: clip; overflow-y: visible", 16)]
    [TestCase("overflow: hidden", 0)]
    [TestCase("overflow-x: visible; overflow-y: hidden", 0)]
    public async Task OnlyAScrollContainerLosesItsAutomaticMinimum(string overflow, double width)
    {
        await using var browser = NewBrowser();
        var page = await PageWithAsync(browser,
            $"<div style='display:flex;width:100px'><div id=a style='flex:1 0 100px'></div><div id=x style='flex:0 1 auto;{overflow}'><i></i></div></div>");
        (await Boxes(page, "a", "x")).Should().Be($"a:0,100 x:100,{width}");
        page.Errors.Should().BeEmpty();
    }

    // A content-sized row g of two one-row items, a styled by itemStyle, beside a spacer in a 400px row.
    private static string ContentSizedRow(string itemStyle)
        => $"<div style='display:flex;width:400px'><div id=g style='display:flex'><span id=a style='{itemStyle}'><i></i></span><span id=b><i></i></span></div><div id=sp style='flex:1'></div></div>";

    private static global::Jint.Browser.Browser NewBrowser() => new(new BrowserOptions { Viewport = new Viewport(800, 600) });

    private static async Task<Page> PageWithAsync(global::Jint.Browser.Browser browser, string markup)
    {
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Reset + markup);
        return page;
    }

    // "id:x,width" for each element, as getBoundingClientRect answers them.
    private static async Task<string> Boxes(Page page, params string[] ids)
        => await page.EvaluateAsync<string>(
            $"[{string.Join(",", ids.Select(id => $"'{id}'"))}].map(id => {{ const r = document.getElementById(id).getBoundingClientRect(); const round = v => Math.round(v * 100) / 100; return id + ':' + round(r.x) + ',' + round(r.width); }}).join(' ')") ?? "";
}
