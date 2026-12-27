using Jint.Browser;
using Jint.Browser.Runtime;

namespace Jint.Tests.Browser.Layout;

/// <summary>
/// Flex rows laid out from their items' used widths (#4910): a content-sized row is as wide as its items'
/// hypothetical sizes and the gaps between them (https://drafts.csswg.org/css-flexbox/#intrinsic-main-sizes), a
/// wrapping row collects its items into lines (https://drafts.csswg.org/css-flexbox/#algo-line-break) and resolves
/// each line's flexible lengths on its own (https://drafts.csswg.org/css-flexbox/#resolve-flexible-lengths), and a
/// row's <c>column-gap</c> separates its items (https://drafts.csswg.org/css-align-3/#gaps). Horizontal expectations
/// are what a browser answers for the same markup; vertically the flat model's rows stand in for line boxes, so only
/// which items share a line is compared.
/// </summary>
public sealed class FlexLineLayoutTests
{
    private static readonly Viewport Small = new(800, 600);

    // What makes a page comparable with a browser: no body margin, and buttons as wide as the flat model's row.
    private const string Reset = "<style>body { margin: 0 } button { border: 0; padding: 0; margin: 0; width: 16px }</style>";

    // The issue's first page: a toolbar group whose buttons and value have a min-width and no width.
    private const string ToolbarWithMinimums = """
        <style>
          body { margin: 0; } button { border: 0; padding: 0; margin: 0; }
          .tb { display: flex; flex-wrap: wrap; gap: 8px; align-items: center; padding: 8px; box-sizing: border-box; width: 600px; }
          .grp { display: flex; }
          .mw { min-width: 22px; }
          .mv { display: inline-block; min-width: 56px; }
          .spacer { flex: 1; }
        </style>
        <div class="tb" id="tb">
          <div class="grp" id="g"><button class="mw" id="c">-</button><span class="mv" id="v">depth 2</span><button class="mw" id="d">+</button></div>
          <div class="spacer" id="sp"></div>
        </div>
        """;

    // The issue's second page: three groups of two 16px buttons in a 100px wrapping row, 84px of line.
    private const string GroupsThatDoNotFit = """
        <style>
          body { margin: 0; } button { border: 0; padding: 0; margin: 0; width: 16px; }
          .row { display: flex; flex-wrap: wrap; gap: 8px; padding: 8px; box-sizing: border-box; width: 100px; }
          .grp { display: flex; }
        </style>
        <div class="row" id="row">
          <div class="grp" id="g1"><button id="a1">a</button><button id="b1">b</button></div>
          <div class="grp" id="g2"><button id="a2">a</button><button id="b2">b</button></div>
          <div class="grp" id="g3"><button id="a3">a</button><button id="b3">b</button></div>
        </div>
        """;

    /// <summary>
    /// §9.9.1: the group's automatic width is its items' hypothetical widths side by side — 22 + 56 + 22, the width
    /// each one's <c>min-width</c> gives it — so the spacer starts after it and the toolbar's 8px gap.
    /// </summary>
    [Test]
    public async Task AContentSizedRowCountsItsItemsMinimumWidths()
    {
        await using var browser = NewBrowser();
        var page = await PageWithAsync(browser, ToolbarWithMinimums);
        (await Boxes(page, "c", "v", "d", "g", "sp")).Should().Be("c:8,22 v:30,56 d:86,22 g:8,100 sp:116,476");
        (await ClicksAtCentres(page, "c", "v", "d")).Should().Be("c,v,d");
        (await HitsAtCentres(page, "c", "v", "d")).Should().Be("c,v,d");
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// §9.3: 32 + 8 + 32 fits the 84px line and a third group does not, so it starts a second line, at the content
    /// box's left edge below the first; no group is shrunk below the two buttons it holds.
    /// </summary>
    [Test]
    public async Task AWrappingRowThatDoesNotFitCollectsItsItemsIntoLines()
    {
        await using var browser = NewBrowser();
        var page = await PageWithAsync(browser, GroupsThatDoNotFit);
        (await Boxes(page, "g1", "g2", "g3")).Should().Be("g1:8,32 g2:48,32 g3:8,32");
        (await Boxes(page, "a1", "b1", "a2", "b2", "a3", "b3")).Should().Be("a1:8,16 b1:24,16 a2:48,16 b2:64,16 a3:8,16 b3:24,16");
        (await Lines(page, "g1", "g2", "g3")).Should().Be("g1 g2|g3");
        (await page.EvaluateAsync<bool>(
            "document.getElementById('g3').getBoundingClientRect().top >= document.getElementById('g1').getBoundingClientRect().bottom"))
            .Should().BeTrue("the second line starts below the first");
        (await page.EvaluateAsync<bool>(
            "(() => { const row = document.getElementById('row').getBoundingClientRect(), g3 = document.getElementById('g3').getBoundingClientRect(); return g3.bottom <= row.bottom; })()"))
            .Should().BeTrue("the row is as tall as its lines");
        (await ClicksAtCentres(page, "a1", "b1", "a2", "b2", "a3", "b3")).Should().Be("a1,b1,a2,b2,a3,b3");
        (await HitsAtCentres(page, "a1", "b1", "a2", "b2", "a3", "b3")).Should().Be("a1,b1,a2,b2,a3,b3");
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// CSS Box Alignment §8: a single-line row's <c>column-gap</c> is the space between adjacent items, taken from the
    /// free space before it is shared; <c>row-gap</c> separates lines, not items.
    /// </summary>
    [TestCase("gap: 8px", "row", "a:0,16 b:24,16 c:48,16")]
    [TestCase("column-gap: 1rem", "row", "a:0,16 b:32,16 c:64,16")]
    [TestCase("gap: 4px 2%", "row", "a:0,16 b:32,16 c:64,16")]
    [TestCase("row-gap: 8px", "row", "a:0,16 b:16,16 c:32,16")]
    [TestCase("gap: 8px", "row-reverse", "a:784,16 b:760,16 c:736,16")]
    public async Task ARowsGapSeparatesItsItems(string gap, string direction, string expected)
    {
        await using var browser = NewBrowser();
        var page = await PageWithAsync(
            browser,
            Reset + $"<div style='display:flex;flex-direction:{direction};{gap}'><button id='a'>a</button><button id='b'>b</button><button id='c'>c</button></div>");
        (await Boxes(page, "a", "b", "c")).Should().Be(expected);
        (await HitsAtCentres(page, "a", "b", "c")).Should().Be("a,b,c");
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task AGapIsTakenFromTheSpaceAGrowingItemShares()
    {
        await using var browser = NewBrowser();
        var page = await PageWithAsync(
            browser,
            Reset + "<div style='display:flex;gap:8px'><button id='a'>a</button><div id='grow' style='flex:1'></div><button id='b'>b</button></div>");
        (await Boxes(page, "a", "grow", "b")).Should().Be("a:0,16 grow:24,752 b:784,16");
        (await ClicksAtCentres(page, "a", "b")).Should().Be("a,b");
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// §9.3 and §9.4: lines stack from the cross-start edge, which <c>wrap-reverse</c> puts at the bottom; items in
    /// a line go from the main-start edge, which <c>row-reverse</c> puts at the right; a stretched item is as tall as
    /// its line, and a centred one is centred in it, not in the container.
    /// </summary>
    [TestCase("wrap", "row", "stretch", "a:0,60 b:60,30 c:0,50 / a b|c / b:16,48 c:64,16")]
    [TestCase("wrap", "row", "center", "a:0,60 b:60,30 c:0,50 / a b|c / b:32,16 c:64,16")]
    [TestCase("wrap", "row", "flex-end", "a:0,60 b:60,30 c:0,50 / a b|c / b:48,16 c:64,16")]
    [TestCase("wrap-reverse", "row", "stretch", "a:0,60 b:60,30 c:0,50 / c|a b / b:32,48 c:16,16")]
    [TestCase("wrap-reverse", "row", "flex-start", "a:0,60 b:60,30 c:0,50 / c|a b / b:64,16 c:16,16")]
    [TestCase("wrap", "row-reverse", "stretch", "a:40,60 b:10,30 c:50,50 / a b|c / b:16,48 c:64,16")]
    public async Task LinesStackAndAlignTheirItemsOnTheirOwn(string wrap, string direction, string alignment, string expected)
    {
        await using var browser = NewBrowser();
        var page = await PageWithAsync(browser, $$"""
            <style>body { margin: 0 } #row > * { box-sizing: border-box }</style>
            <div id="row" style="display:flex;flex-wrap:{{wrap}};flex-direction:{{direction}};align-items:{{alignment}};width:100px">
              <div id="a" style="width:60px"><i>1</i><i>2</i></div>
              <div id="b" style="width:30px">b</div>
              <div id="c" style="width:50px">c</div>
            </div>
            """);
        var vertical = await page.EvaluateAsync<string>(
            "['b','c'].map(id => { const r = document.getElementById(id).getBoundingClientRect(), row = document.getElementById('row').getBoundingClientRect(); return id + ':' + (r.y - row.y) + ',' + r.height; }).join(' ')");
        ((await Boxes(page, "a", "b", "c")) + " / " + (await Lines(page, "a", "b", "c")) + " / " + vertical).Should().Be(expected);
        (await page.EvaluateAsync<double>("document.getElementById('row').getBoundingClientRect().height")).Should().Be(80);
        (await HitsAtCentres(page, "b", "c")).Should().Be("b,c");
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// §4.1: an absolutely positioned child of a flex container does not take part in flex layout, so it takes no
    /// share of the line and no gap; it starts at the static position it would have as the sole item.
    /// </summary>
    [Test]
    public async Task AnAbsolutelyPositionedChildTakesNoPlaceInTheRow()
    {
        await using var browser = NewBrowser();
        var page = await PageWithAsync(browser, Reset + """
            <div id="row" style="display:flex;position:relative;gap:8px">
              <button id="a">a</button>
              <ul id="menu" style="position:absolute;margin:0;padding:0;min-width:160px"><li>item</li></ul>
              <button id="b">b</button>
            </div>
            """);
        (await Boxes(page, "a", "menu", "b")).Should().Be("a:0,16 menu:0,160 b:24,16");
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// A wrapping toolbar placed in a grid's 100px track (#4912) wraps in that track's width, and the item beside it
    /// starts after the track and the column gap.
    /// </summary>
    [Test]
    public async Task AWrappingRowInAGridTrackWrapsInTheTracksWidth()
    {
        await using var browser = NewBrowser();
        var page = await PageWithAsync(browser, """
            <style>
              body { margin: 0 } button { border: 0; padding: 0; margin: 0; width: 16px }
              .grid { display: grid; grid-template-columns: 100px 1fr; column-gap: 10px }
              .tb { display: flex; flex-wrap: wrap; gap: 8px; padding: 8px; box-sizing: border-box }
              .grp { display: flex }
            </style>
            <div class="grid">
              <div class="tb" id="tb">
                <div class="grp" id="g1"><button id="a1">a</button><button id="b1">b</button></div>
                <div class="grp" id="g2"><button id="a2">a</button><button id="b2">b</button></div>
                <div class="grp" id="g3"><button id="a3">a</button><button id="b3">b</button></div>
              </div>
              <div id="main"><button id="m">m</button></div>
            </div>
            """);
        (await Boxes(page, "tb", "g1", "g2", "g3", "main")).Should().Be("tb:0,100 g1:8,32 g2:48,32 g3:8,32 main:110,690");
        (await Lines(page, "g1", "g2", "g3")).Should().Be("g1 g2|g3");
        (await page.EvaluateAsync<bool>(
            "document.getElementById('main').getBoundingClientRect().top === document.getElementById('tb').getBoundingClientRect().top"))
            .Should().BeTrue("the toolbar and the main column share the grid row");
        (await ClicksAtCentres(page, "a1", "b2", "b3", "m")).Should().Be("a1,b2,b3,m");
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// A wrapping row's line count depends on its width, which a change outside its subtree can move: a sibling's
    /// basis or class, an ancestor's width, an item that grows. Retained measurements must not keep the old count, so
    /// the point query and every box agree with a layout made from nothing after each change. Here the row starts on
    /// one line (48px: its own row and one line of 32px groups) and the change makes it wrap (80px).
    /// </summary>
    [TestCase("void 0", 48)]
    [TestCase("document.getElementById('side').style.flexBasis = '300px'", 80)]
    [TestCase("document.getElementById('side').classList.add('wide')", 80)]
    [TestCase("document.getElementById('outer').style.width = '200px'", 80)]
    [TestCase("document.getElementById('a1').style.width = '250px'", 80)]
    public async Task RetainedRowsFollowAWrappingRowThatWraps(string change, double height)
        => await AssertRetainedHeightAsync("""
            #side { flex: 0 0 100px } #side.wide { flex-basis: 300px }
            """, "", change, height);

    /// <summary>
    /// The other way: the row starts on two lines (80px) because two siblings leave it 100px, and hiding or removing
    /// one of them, outside the row's subtree, gives it room for one line (48px). None of these changes touches the
    /// row or its items, so only its width dependency drops its retained count.
    /// </summary>
    [TestCase("void 0", 80)]
    [TestCase("document.getElementById('side').hidden = true", 48)]
    [TestCase("document.getElementById('side').style.display = 'none'", 48)]
    [TestCase("document.getElementById('side').classList.add('gone')", 48)]
    [TestCase("document.getElementById('extra').remove()", 48)]
    [TestCase("document.getElementById('extra').classList.add('narrow')", 48)]
    // Out of the flow, the sibling is no flex item: its size is unchanged, but it no longer takes any of the line.
    [TestCase("document.getElementById('side').style.position = 'absolute'", 48)]
    public async Task RetainedRowsFollowAWrappingRowThatUnwraps(string change, double height)
        => await AssertRetainedHeightAsync("""
            #side { flex: 0 0 100px } #side.gone { display: none }
            #extra { flex: 0 0 200px } #extra.narrow { flex-basis: 100px }
            """, "<div id='extra'>extra</div>", change, height);

    /// <summary>
    /// A wrapping row in a block that is a flex item is coupled to that flex row, and a change to the own style of the
    /// block's flex sibling is checked once against the size the row's lines were laid out from. A class no rule reads
    /// leaves that size, so nothing is dropped. A min-width below the sibling's basis moves its size and not the lines,
    /// so the count is dropped and comes back while the block's content width, which its lines follow from, has not
    /// moved. It is recounted when that width moves, here because the sibling grew, or when the row itself changes,
    /// whose subtree invalidation discards what was kept. A change that reaches no coupling drops nothing.
    /// </summary>
    [TestCase("document.getElementById('side').classList.add('pressed')", 48, false)]
    [TestCase("document.getElementById('side').style.minWidth = '50px'", 48, true)]
    [TestCase("document.getElementById('after').classList.add('pressed')", 48, false)]
    [TestCase("document.getElementById('side').style.flexBasis = '300px'", 80, false)]
    // A change on the row itself leaves its parent's width as it was, and still breaks its lines: the subtree
    // invalidation discards the kept count, which the width check alone would take back.
    [TestCase("document.getElementById('wrap').style.columnGap = '120px'", 80, false)]
    public async Task ARetainedWrappingRowIsCheckedAgainstTheWidthItsLinesFollow(string change, double height, bool takenBack)
    {
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { Viewport = new(400, 300) });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("""
            <style>
              body { margin: 0 } button { border: 0; padding: 0; margin: 0; width: 16px }
              #outer { display: flex; width: 400px } #side { flex: 0 0 100px } #col { flex: 1 1 0% }
              #wrap { display: flex; flex-wrap: wrap; gap: 8px } .grp { display: flex }
            </style>
            <div id="outer">
              <div id="side">side</div>
              <div id="col">
                <div id="wrap">
                  <div class="grp" id="g1"><button id="a1">a</button><button id="b1">b</button></div>
                  <div class="grp" id="g2"><button id="a2">a</button><button id="b2">b</button></div>
                  <div class="grp" id="g3"><button id="a3">a</button><button id="b3">b</button></div>
                </div>
              </div>
            </div>
            <button id="after">after</button>
            """);
        // Host code on the loop is an unknown writer and resets measurements, so diagnostics go on before the first read.
        await page.RunOnLoopAsync(engine => PageRuntime.Find(engine)!.Layout.Diagnostics = new());
        await page.EvaluateAsync("document.getElementById('after').getBoundingClientRect()");
        await page.EvaluateAsync(change);
        (await page.EvaluateAsync<double>("document.getElementById('after').getBoundingClientRect().top")).Should().Be(height + 64);
        var (hits, report) = await page.RunOnLoopAsync(engine =>
        {
            var diagnostics = PageRuntime.Find(engine)!.Layout.Diagnostics!;
            return (diagnostics.WidthCheckedRowHits, $"retained queries {diagnostics.RetainedQueries}, retained rows {diagnostics.RetainedRowHits}, discarded "
                + string.Join(",", diagnostics.MeasurementDiscardReasons.Select(reason => reason.Key + "=" + reason.Value)));
        });
        (hits > 0).Should().Be(takenBack, report);
        (await page.EvaluateAsync<double>("document.getElementById('wrap').getBoundingClientRect().height")).Should().Be(height);
        await PointHitTestTests.Compare(page);
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// An unrelated class toggle — below the rows, above them beside a block, or inside the sidebar of the flex app
    /// shell around them — moves no wrapping row's width, so it leaves their counts as they were: the next read neither
    /// takes one back nor lays a line out. A Bootstrap <c>.row</c> in a block container has no coupling
    /// (<c>FlatLayout.SizeQuery.WidthCouplings</c>); in a shell it is coupled to the shell's items, and the sidebar is a
    /// block whose hypothetical width follows from its own style alone, so nothing inside it reaches the rows. A class on
    /// the sidebar itself does reach them, and is checked once against the size the shell's lines were laid out from
    /// (<c>FlatLayout.SizeQuery.VerifyPendingCouplings</c>): unchanged, it drops nothing either.
    /// </summary>
    [TestCase("end", false, "b0-3:600,16 b1-4:0,16 end:0,16")]
    [TestCase("status", false, "b0-3:600,16 b1-4:0,16 end:0,16")]
    [TestCase("nav-status", true, "b0-3:650,16 b1-4:200,16 end:0,16")]
    // On a shell item itself: checked once against the size the shell's lines were laid out from, and unchanged.
    [TestCase("nav", true, "b0-3:650,16 b1-4:200,16 end:0,16")]
    public async Task AnUnrelatedClassToggleLeavesWrappingRowsCountsUntouched(string id, bool shell, string boxes)
    {
        await using var browser = NewBrowser();
        var rows = string.Concat(Enumerable.Range(0, 6).Select(row =>
            "<div class='row'>" + string.Concat(Enumerable.Range(0, row % 2 == 0 ? 4 : 5).Select(column =>
                $"<div class='col'><button id='b{row}-{column}'>{column}</button></div>")) + "</div>"));
        var page = await PageWithAsync(browser, $$"""
            <style>
              body { margin: 0 } button { border: 0; padding: 0; margin: 0; width: 16px }
              .row { display: flex; flex-wrap: wrap } .col { flex: 0 0 auto; width: 25% } .on { color: green }
            </style>
            <header><span id="status">status</span></header>
            {{(shell
                ? $"<div style='display: flex'><nav id='nav' style='flex: 0 0 200px'><span id='nav-status'>nav</span></nav><main style='flex: 1'>{rows}</main></div>"
                : $"<main>{rows}</main>")}}
            <footer><button id="end">end</button></footer>
            """);
        // Host code on the loop is an unknown writer and resets measurements, so the counters are read off the object
        // between page calls, while the loop is idle, rather than through another loop request.
        var diagnostics = await page.RunOnLoopAsync(engine => PageRuntime.Find(engine)!.Layout.Diagnostics = new());
        var top = await page.EvaluateAsync<double>("document.getElementById('end').getBoundingClientRect().top");
        var (lines, takenBack, retained) = (diagnostics.FlexLinesBuilds, diagnostics.WidthCheckedRowHits, diagnostics.RetainedQueries);
        lines.Should().BeGreaterThan(0, "the first read lays every row's lines out");

        await page.EvaluateAsync($"document.getElementById('{id}').classList.toggle('on')");
        (await page.EvaluateAsync<double>("document.getElementById('end').getBoundingClientRect().top")).Should().Be(top);
        diagnostics.RetainedQueries.Should().BeGreaterThan(retained, "the toggle is a tracked write the measurements survive");
        diagnostics.FlexLinesBuilds.Should().Be(lines, "no row's lines are laid out again");
        diagnostics.WidthCheckedRowHits.Should().Be(takenBack, "no row's count was dropped to be taken back");
        (await Boxes(page, "b0-3", "b1-4", "end")).Should().Be(boxes);
        await PointHitTestTests.Compare(page);
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// The ways a change outside a wrapping row's subtree moves its width, each through one of the row's couplings
    /// (<c>FlatLayout.SizeQuery.WidthCouplings</c>). A grid places its children by one another's styles, so a sibling
    /// taking the second column auto-places the row in the 100px track below, where it wraps. An absolutely positioned
    /// box shrinks to fit everything inside it, so an element nested inside it, not one of its children, growing past
    /// the row's max-content widens the box, and the block holding the row with it, whose percentage padding the box did
    /// not count, until the row fits on one line. One with both its insets set is as wide as its containing block leaves
    /// it, so a change beside that block or to which ancestor it is reaches the row, itself the box or inside it, while
    /// the box's parent keeps its width. Every coupling counts, not the nearest: in a flex app shell whose main column is itself a flex row, the
    /// sidebar's basis moves the row's width through the shell, two levels up. A change deep inside a flex item
    /// reaches the row when the item is a row itself, whose width counts its items: a toolbar's button growing narrows
    /// the column beside it. And an item's automatic minimum reads whether it has content, which a change to its own
    /// children reports on the item: an empty flex item given text takes a row's width from the row beside it.
    /// </summary>
    [TestCase("""
        <div style="display: grid; grid-template-columns: 100px 300px">
          <div id="sibling">first</div>
          <div id="wrap">{groups}</div>
        </div>
        """, "document.getElementById('sibling').style.gridColumn = '2'", 48, 80)]
    [TestCase("""
        <div style="position: absolute; left: 0; top: 0">
          <div><div id="sibling" style="width: 50px">first</div></div>
          <div style="padding: 0 10%"><div id="wrap">{groups}</div></div>
        </div>
        """, "document.getElementById('sibling').style.width = '200px'", 80, 48)]
    [TestCase("""
        <div style="display: flex; width: 400px">
          <div id="sibling" style="flex: 0 0 100px">side</div>
          <div style="flex: 1; min-width: 0; position: relative">
            <div style="width: 150px"><div id="wrap" style="position: absolute; left: 10px; right: 10px">{groups}</div></div>
          </div>
        </div>
        """, "document.getElementById('sibling').style.flexBasis = '300px'", 48, 80)]
    [TestCase("""
        <div style="display: flex; width: 400px">
          <div id="sibling" style="flex: 0 0 100px">side</div>
          <div style="flex: 1; min-width: 0; position: relative">
            <div style="width: 150px"><div style="position: absolute; left: 10px; right: 10px"><div id="wrap">{groups}</div></div></div>
          </div>
        </div>
        """, "document.getElementById('sibling').style.flexBasis = '300px'", 48, 80)]
    [TestCase("""
        <div style="position: relative; width: 400px">
          <div id="sibling" style="width: 100px"><div id="wrap" style="position: absolute; left: 10px; right: 10px">{groups}</div></div>
        </div>
        """, "document.getElementById('sibling').style.position = 'relative'", 48, 80)]
    [TestCase("""
        <div style="display: flex; width: 400px">
          <div id="sibling" style="flex: 0 0 100px">side</div>
          <div style="flex: 1; display: flex"><div style="flex: 1"><div id="wrap">{groups}</div></div></div>
        </div>
        """, "document.getElementById('sibling').style.flexBasis = '300px'", 48, 80)]
    [TestCase("""
        <div style="display: flex; width: 400px">
          <div style="display: flex"><button id="sibling" style="width: 100px">tool</button></div>
          <div style="flex: 1"><div id="wrap">{groups}</div></div>
        </div>
        """, "document.getElementById('sibling').style.width = '300px'", 48, 80)]
    [TestCase("""
        <div style="display: flex; width: 112px">
          <div id="sibling" style="flex: 0 0 0%"></div>
          <div id="wrap" style="flex: 1 1 0%">{groups}</div>
        </div>
        """, "document.getElementById('sibling').textContent = 'x'", 48, 80)]
    // An element without a box of its own stands between the row or the sibling and the container that couples them.
    [TestCase("""
        <div style="display: grid; grid-template-columns: 100px 300px">
          <div style="display: contents"><div id="sibling">first</div></div>
          <div id="wrap">{groups}</div>
        </div>
        """, "document.getElementById('sibling').style.gridColumn = '2'", 48, 80)]
    [TestCase("""
        <div style="display: flex; width: 400px">
          <div style="display: contents"><div id="sibling" style="flex: 0 0 100px">side</div></div>
          <div style="display: contents"><div style="flex: 1"><div id="wrap">{groups}</div></div></div>
        </div>
        """, "document.getElementById('sibling').style.flexBasis = '300px'", 48, 80)]
    [TestCase("""
        <div style="display: flex; width: 400px">
          <div style="display: contents"><div style="display: flex"><button id="sibling" style="width: 100px">tool</button></div></div>
          <div style="flex: 1"><div id="wrap">{groups}</div></div>
        </div>
        """, "document.getElementById('sibling').style.width = '300px'", 48, 80)]
    [TestCase("""
        <div style="display: flex; width: 400px">
          <div id="sibling"><div style="flex: 0 0 300px">side</div></div>
          <div style="flex: 1"><div id="wrap">{groups}</div></div>
        </div>
        """, "document.getElementById('sibling').style.display = 'contents'", 48, 80)]
    [TestCase("""
        <div style="display: flex; width: 400px">
          <div id="sibling" style="display: contents"><div style="flex: 0 0 300px">side</div></div>
          <div style="flex: 1"><div id="wrap">{groups}</div></div>
        </div>
        """, "document.getElementById('sibling').style.display = 'block'", 80, 48)]
    public async Task RetainedRowsFollowAWrappingRowThroughItsCouplings(string markup, string change, double before, double after)
    {
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { Viewport = new(400, 300) });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("""
            <style>
              body { margin: 0 } button { border: 0; padding: 0; margin: 0; width: 16px }
              #wrap { display: flex; flex-wrap: wrap; gap: 8px } .grp { display: flex }
            </style>
            """ + markup.Replace("{groups}", """
                <div class="grp" id="g1"><button id="a1">a</button><button id="b1">b</button></div>
                <div class="grp" id="g2"><button id="a2">a</button><button id="b2">b</button></div>
                <div class="grp" id="g3"><button id="a3">a</button><button id="b3">b</button></div>
                """, StringComparison.Ordinal) + "<button id='after'>after</button>");
        (await page.EvaluateAsync<double>("document.getElementById('wrap').getBoundingClientRect().height")).Should().Be(before);
        await page.EvaluateAsync(change);
        (await page.EvaluateAsync<double>("document.getElementById('wrap').getBoundingClientRect().height")).Should().Be(after);
        await PointHitTestTests.Compare(page);
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// A box with an aspect ratio takes its rows from its width, so its kept count is coupled as a wrapping row's is, and
    /// what follows it moves with it: a card's image beside a sidebar that changes its width, the item itself or inside
    /// it; a grid sibling taking its column; a change beside the containing block of an absolutely positioned one. A box
    /// without any width when it is counted follows it too, once it gets one. The last three keep an absolutely positioned
    /// box inside a wrapping row, or inside a box with a ratio, whose own width does not move: the outer count includes
    /// the inner box's rows, so an unchanged width does not bring it back. Every box is also what a layout made from
    /// nothing gives, whether the counts were kept by a rectangle or by a point below them.
    /// </summary>
    [TestCase("""
        <div style="display: flex; width: 400px">
          <div id="sibling" style="flex: 0 0 100px"></div>
          <div style="flex: 1; min-width: 0"><div style="aspect-ratio: 1/1"></div></div>
        </div>
        """, "flexBasis = '300px'", 368, 176, TestName = "{m}(inside a flex item)")]
    [TestCase("""
        <div style="display: flex; width: 400px">
          <div id="sibling" style="flex: 0 0 100px"></div>
          <div style="flex: 1; min-width: 0; aspect-ratio: 1/1"></div>
        </div>
        """, "flexBasis = '300px'", 352, 160, TestName = "{m}(a flex item)")]
    [TestCase("""
        <div style="display: flex; width: 400px">
          <div id="sibling" style="flex: 0 0 400px"></div>
          <div style="flex: 1; min-width: 0"><div style="aspect-ratio: 1/1"></div></div>
        </div>
        """, "flexBasis = '300px'", 80, 176, TestName = "{m}(without a width at first)")]
    [TestCase("""
        <div style="display: grid; grid-template-columns: 100px 300px">
          <div id="sibling"></div>
          <div><div style="aspect-ratio: 1/1"></div></div>
        </div>
        """, "gridColumn = '2'", 368, 192, TestName = "{m}(inside a grid item)")]
    [TestCase("""
        <div style="display: flex; width: 400px">
          <div id="sibling" style="flex: 0 0 100px"></div>
          <div style="flex: 1; min-width: 0; position: relative">
            <div style="width: 150px"><div style="position: absolute; left: 0; right: 0; aspect-ratio: 1/1"></div></div>
          </div>
        </div>
        """, "flexBasis = '300px'", 384, 192, TestName = "{m}(absolutely positioned)")]
    [TestCase("""
        <div style="display: flex; width: 400px">
          <div id="sibling" style="flex: 0 0 100px"></div>
          <div style="flex: 1; min-width: 0; position: relative">
            <div style="width: 150px"><div style="display: flex; flex-wrap: wrap">
              <button>a</button><button>b</button><div style="position: absolute; left: 0; right: 0; aspect-ratio: 1/1"></div>
            </div></div>
          </div>
        </div>
        """, "flexBasis = '300px'", 400, 208, TestName = "{m}(absolutely positioned in a wrapping row)")]
    [TestCase("""
        <div style="display: flex; width: 400px">
          <div id="sibling" style="flex: 0 0 100px"></div>
          <div style="flex: 1; min-width: 0; position: relative">
            <div style="width: 150px"><div style="aspect-ratio: 10/1">
              <div style="position: absolute; left: 0; right: 0; aspect-ratio: 1/1"></div>
            </div></div>
          </div>
        </div>
        """, "flexBasis = '300px'", 400, 208, TestName = "{m}(absolutely positioned in a box with a ratio)")]
    [TestCase("""
        <div style="display: flex; width: 400px">
          <div id="sibling" style="flex: 0 0 100px"></div>
          <div style="flex: 1; min-width: 0; position: relative">
            <div style="width: 150px"><div style="display: flex; flex-wrap: wrap">
              <button>a</button><button>b</button>
              <div style="position: absolute; left: 0; right: 0; display: flex; flex-wrap: wrap"><button style="width: 60px">c</button><button style="width: 60px">d</button></div>
            </div></div>
          </div>
        </div>
        """, "flexBasis = '300px'", 128, 144, TestName = "{m}(an absolutely positioned wrapping row in a wrapping row)")]
    [TestCase("""
        <div style="display: flex; width: 400px">
          <div id="sibling" style="flex: 0 0 100px"></div>
          <div style="flex: 1; min-width: 0; display: flex">
            <div style="box-sizing: border-box; flex: 0 0 200px; padding: 0 20%; display: flex; flex-wrap: wrap"><button style="width: 60px">a</button><button style="width: 60px">b</button></div>
          </div>
        </div>
        """, "flexBasis = '300px'", 112, 96, TestName = "{m}(a wrapping row whose percentage padding moves and whose width does not)")]
    public async Task RetainedRowsFollowABoxWhoseRowsComeFromItsWidth(string markup, string change, double before, double after)
    {
        foreach (var firstRead in new[] { "document.getElementById('after').getBoundingClientRect()", "document.elementFromPoint(1, 899)" })
        {
            await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { Viewport = new(400, 900) });
            var page = await browser.NewPageAsync();
            await page.SetContentAsync(Reset + markup + "<button id='after'>after</button>");
            await page.EvaluateAsync(firstRead);
            (await page.EvaluateAsync<double>("document.getElementById('after').getBoundingClientRect().top")).Should().Be(before, firstRead);
            await page.EvaluateAsync("document.getElementById('sibling').style." + change);
            (await page.EvaluateAsync<double>("document.getElementById('after').getBoundingClientRect().top")).Should().Be(after, firstRead);
            await AssertKeptBoxesAreFreshAsync(page);
            page.Errors.Should().BeEmpty();
        }
    }

    /// <summary>
    /// A box with an aspect ratio costs a page only the changes that can move its width. A class on its sidebar that no
    /// rule reads, or a change inside the sidebar or below it, drops no count; one that moves the sidebar's size and not
    /// its share drops the count, which comes back because the width it followed from has not moved.
    /// </summary>
    [TestCase("document.getElementById('side').classList.add('pressed')", false)]
    [TestCase("document.getElementById('inside').classList.add('pressed')", false)]
    [TestCase("document.getElementById('after').classList.add('pressed')", false)]
    [TestCase("document.getElementById('side').style.minWidth = '50px'", true)]
    public async Task ARetainedAspectRatioIsCheckedAgainstItsWidth(string change, bool takenBack)
    {
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { Viewport = new(400, 900) });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Reset + """
            <div style="display: flex; width: 400px">
              <div id="side" style="flex: 0 0 100px"><span id="inside">side</span></div>
              <div style="flex: 1; min-width: 0"><div style="aspect-ratio: 1/1"></div></div>
            </div>
            <button id="after">after</button>
            """);
        // Host code on the loop is an unknown writer and resets measurements, so the counters are read off the object.
        var diagnostics = await page.RunOnLoopAsync(engine => PageRuntime.Find(engine)!.Layout.Diagnostics = new());
        await page.EvaluateAsync("document.getElementById('after').getBoundingClientRect()");
        var retained = diagnostics.RetainedQueries;
        await page.EvaluateAsync(change);
        (await page.EvaluateAsync<double>("document.getElementById('after').getBoundingClientRect().top")).Should().Be(368);
        diagnostics.RetainedQueries.Should().BeGreaterThan(retained, "the change is a tracked write the measurements survive");
        (diagnostics.WidthCheckedRowHits > 0).Should().Be(takenBack);
        await AssertKeptBoxesAreFreshAsync(page);
        page.Errors.Should().BeEmpty();
    }

    // Every box as the kept measurements answer it, against a layout made from nothing: host code on the loop is an unknown
    // writer, which discards them.
    private static async Task AssertKeptBoxesAreFreshAsync(Page page)
    {
        const string AllBoxes = "[...document.querySelectorAll('*')].map(e => { const r = e.getBoundingClientRect(); return `${e.tagName}#${e.id} ${r.x},${r.y} ${r.width}x${r.height}`; }).join(';')";
        var kept = await page.EvaluateAsync<string>(AllBoxes);
        await page.RunOnLoopAsync(_ => 0);
        kept.Should().Be(await page.EvaluateAsync<string>(AllBoxes));
        await PointHitTestTests.Compare(page);
    }

    /// <summary>
    /// A flex sibling's size comes from the declarations that win for it, and a class can change which win without
    /// changing which rules its layout state matched: one that changes only a custom property its width substitutes — a
    /// design system's sidebar collapse, <c>.collapsed { --sidebar-width: 64px }</c> — one that makes a higher-specificity
    /// selector of the same list match, and one that makes the item the nearer root of a scoped rule it already matched.
    /// Each moves the sibling and the row beside it, so the kept count is checked by more than its layout rules' blocks,
    /// and the row recounted. Widths are what Edge gives the same markup. A document with an <c>@scope</c> rule resets
    /// every measurement on any change today (its rule plan's dependencies are unknown), so the third case is kept by that
    /// reset; were the plan narrowed, the proximity in the layout state's fingerprint would keep it.
    /// </summary>
    [TestCase("#side { flex: 0 0 auto; width: var(--w, 100px) } #side.wide { --w: 300px }", "", "", "",
        "document.getElementById('side').classList.add('wide')", 100, 300, 48, 80, TestName = "{m}(a custom property its width substitutes)")]
    [TestCase("#side { flex-grow: 0; flex-shrink: 0 } #side.big, .s { flex-basis: 100px } .x.s { flex-basis: 300px }", "s x", "", "",
        "document.getElementById('side').classList.add('big')", 300, 100, 80, 48, TestName = "{m}(the specificity of the selector that matched)")]
    [TestCase("#side { flex-grow: 0; flex-shrink: 0 } @scope (.a) { :scope, .s { flex-basis: 300px } } @scope (.b) { .s { flex-basis: 100px } }", "s", "b", "a",
        "document.getElementById('side').classList.add('a')", 100, 300, 48, 80, TestName = "{m}(the proximity of its scope root)")]
    public async Task AKeptCountFollowsWhichDeclarationsWinForAFlexSibling(string style, string sideClass, string outerClass, string wrapperClass,
        string change, double sideBefore, double sideAfter, double before, double after)
    {
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { Viewport = new(400, 300) });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync($$"""
            <style>
              body { margin: 0 } button { border: 0; padding: 0; margin: 0; width: 16px }
              #outer { display: flex; width: 400px }
              #wrap { flex: 1 1 0%; display: flex; flex-wrap: wrap; gap: 8px } .grp { display: flex }
              {{style}}
            </style>
            <div class="{{wrapperClass}}">
              <div id="outer" class="{{outerClass}}">
                <div id="side" class="{{sideClass}}">side</div>
                <div id="wrap">
                  <div class="grp" id="g1"><button id="a1">a</button><button id="b1">b</button></div>
                  <div class="grp" id="g2"><button id="a2">a</button><button id="b2">b</button></div>
                  <div class="grp" id="g3"><button id="a3">a</button><button id="b3">b</button></div>
                </div>
              </div>
            </div>
            <button id="after">after</button>
            """);
        // Measure first, so that the rows of the wrapping row are retained when the change arrives.
        (await page.EvaluateAsync<double>("document.getElementById('side').getBoundingClientRect().width")).Should().Be(sideBefore);
        (await page.EvaluateAsync<double>("document.getElementById('wrap').getBoundingClientRect().height")).Should().Be(before);
        await page.EvaluateAsync(change);
        (await page.EvaluateAsync<double>("document.getElementById('side').getBoundingClientRect().width")).Should().Be(sideAfter);
        (await page.EvaluateAsync<double>("document.getElementById('wrap').getBoundingClientRect().height")).Should().Be(after);
        await PointHitTestTests.Compare(page);
        page.Errors.Should().BeEmpty();
    }

    private static async Task AssertRetainedHeightAsync(string siblingStyle, string extraSibling, string change, double height)
    {
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { Viewport = new(400, 300) });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync($$"""
            <style>
              body { margin: 0 } button { border: 0; padding: 0; margin: 0; width: 16px }
              #outer { display: flex; width: 400px }
              {{siblingStyle}}
              #wrap { flex: 1 1 0%; display: flex; flex-wrap: wrap; gap: 8px }
              .grp { display: flex }
            </style>
            <div id="outer">
              <div id="side">side</div>
              {{extraSibling}}
              <div id="wrap">
                <div class="grp" id="g1"><button id="a1">a</button><button id="b1">b</button></div>
                <div class="grp" id="g2"><button id="a2">a</button><button id="b2">b</button></div>
                <div class="grp" id="g3"><button id="a3">a</button><button id="b3">b</button></div>
              </div>
            </div>
            <button id="after">after</button>
            """);
        // Measure first, so that the rows of the wrapping row are retained when the change arrives.
        await page.EvaluateAsync("document.getElementById('after').getBoundingClientRect()");
        await page.EvaluateAsync(change);
        (await page.EvaluateAsync<double>("document.getElementById('wrap').getBoundingClientRect().height")).Should().Be(height);
        await PointHitTestTests.Compare(page);
        (await page.ClickAsync("#after")).Should().BeTrue();
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// An intrinsic width counts nested rows eight levels down, and each item counts its own eight: the cache of those
    /// widths is keyed by the depth they were asked at, so a value cut off by the limit is not reused closer to the
    /// top. Here every row grows into its parent, so each one's items are measured against the same 800px, which is
    /// what let a depth-blind cache hand <c>r2</c> the 16px <c>r1</c>'s measurement had cut its content to. The 900px
    /// button is nine rows below <c>r1</c>, past its limit, and within eight of every row below it, whose automatic
    /// minimum then keeps it. A browser has no limit and would make <c>r1</c> 900px too.
    /// </summary>
    [Test]
    public async Task NestedRowsDeeperThanTheIntrinsicLimitAreSizedFromTheirOwnDepth()
    {
        await using var browser = NewBrowser();
        var rows = string.Concat(Enumerable.Range(0, 10).Select(i => $"<div class='r' id='r{i}'>"))
            + "<button id='deep'>x</button>" + string.Concat(Enumerable.Repeat("</div>", 10));
        var page = await PageWithAsync(
            browser,
            "<style>body { margin: 0 } .r { display: flex } .r > .r { flex-grow: 1 } button { border: 0; padding: 0; margin: 0; width: 900px }</style>" + rows);
        (await Boxes(page, "r0", "r1", "r2", "r3", "r8", "r9", "deep"))
            .Should().Be("r0:0,800 r1:0,800 r2:0,900 r3:0,900 r8:0,900 r9:0,900 deep:0,900");
        await PointHitTestTests.Compare(page);
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task DomAndSizeQueriesAgreeOnEveryBoxOfAWrappedRow()
    {
        await using var browser = NewBrowser();
        var page = await PageWithAsync(browser, GroupsThatDoNotFit + ToolbarWithMinimums);
        await page.RunOnLoopAsync(engine =>
        {
            var runtime = PageRuntime.Find(engine)!;
            var layout = runtime.Layout.Current();
            var sizes = runtime.Layout.MeasureSizes();
            foreach (var id in new[] { "row", "g1", "g2", "g3", "a1", "b1", "a2", "b2", "a3", "b3", "tb", "g", "c", "v", "d", "sp" })
            {
                var target = global::Jint.Browser.Dom.DomDocumentReads.ById(runtime.Dom, runtime.Document!, id)!;
                var expected = layout.ClientBoxOf(target) ?? global::Jint.Browser.Layout.FlatBox.Empty;
                var measured = sizes.Measure(target);
                measured.Width.Should().Be(expected.Width, id + " width");
                measured.Height.Should().Be(expected.Height, id + " height");
            }

            return true;
        });
        await PointHitTestTests.Compare(page);
        page.Errors.Should().BeEmpty();
    }

    private static global::Jint.Browser.Browser NewBrowser() => new(new BrowserOptions { Viewport = Small });

    private static async Task<Page> PageWithAsync(global::Jint.Browser.Browser browser, string markup)
    {
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(markup);
        return page;
    }

    // "id:x,width" for each element, as getBoundingClientRect answers them.
    private static async Task<string> Boxes(Page page, params string[] ids)
        => await page.EvaluateAsync<string>(
            $"[{string.Join(",", ids.Select(id => $"'{id}'"))}].map(id => {{ const r = document.getElementById(id).getBoundingClientRect(); const round = v => Math.round(v * 100) / 100; return id + ':' + round(r.x) + ',' + round(r.width); }}).join(' ')") ?? "";

    // The lines the elements are in, from the top: an element starts a new line when it is below every element of
    // the one before, so items aligned differently inside one line still share it.
    private static async Task<string> Lines(Page page, params string[] ids)
        => await page.EvaluateAsync<string>(
            $$"""
            (() => {
              const boxes = [{{string.Join(",", ids.Select(id => $"'{id}'"))}}].map((id, order) => {
                const r = document.getElementById(id).getBoundingClientRect();
                return { id, order, top: r.top, bottom: r.bottom };
              }).sort((a, b) => a.top - b.top || a.order - b.order);
              const lines = [];
              let bottom = -Infinity;
              for (const box of boxes) {
                if (box.top >= bottom) { lines.push([]); bottom = box.bottom; }
                else bottom = Math.max(bottom, box.bottom);
                lines[lines.length - 1].push(box);
              }
              return lines.map(line => line.sort((a, b) => a.order - b.order).map(box => box.id).join(' ')).join('|');
            })()
            """) ?? "";

    // Through the page's input path: the pointer moves to each element's centre, presses and releases there.
    private static async Task<string> ClicksAtCentres(Page page, params string[] ids)
    {
        await page.EvaluateAsync("window.clicked = []; document.addEventListener('click', e => clicked.push(e.target.id), true)");
        foreach (var id in ids)
        {
            var box = (await page.BoundingBoxAsync("#" + id))!.Value;
            await page.MouseMoveAsync(box.X + (box.Width / 2), box.Y + (box.Height / 2));
            await page.MouseDownAsync();
            await page.MouseUpAsync();
        }

        return await page.EvaluateAsync<string>("clicked.join(',')") ?? "";
    }

    private static async Task<string> HitsAtCentres(Page page, params string[] ids)
        => await page.EvaluateAsync<string>(
            $"[{string.Join(",", ids.Select(id => $"'{id}'"))}].map(id => {{ const r = document.getElementById(id).getBoundingClientRect(); const hit = document.elementFromPoint(r.x + r.width / 2, r.y + r.height / 2); return hit && hit.id; }}).join(',')") ?? "";
}
