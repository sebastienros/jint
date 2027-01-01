#nullable enable

using Jint.Browser;

namespace Jint.Tests.Browser.Layout;

/// <summary>
/// What a <see cref="TextMeasurer"/> changes in the boxes of a page: text has a width. A character of
/// <see cref="FixedTextMeasurer"/> is 8px wide, 10px in bold, and the page 800px.
/// </summary>
public sealed class TextWidthTests
{
    private const string Reset = "<!doctype html><style>body { margin: 0 } i { display: inline-block; width: 16px; height: 16px }</style>";

    /// <summary>
    /// https://www.w3.org/TR/CSS2/visudet.html#shrink-to-fit-float: a box of only text and inline boxes is as wide as its
    /// text, bounded by the width around it and never narrower than its longest word.
    /// </summary>
    [TestCase("<span id=x>Hello</span>", 40)]
    [TestCase("<span id=x>ab <b>cd</b></span>", 44)]
    [TestCase("<span id=x>\n  <b>ab</b> <em>cd</em>\n</span>", 44, TestName = "{m}(white space between inline boxes)")]
    [TestCase("<span id=x><b><em>ab</em></b></span>", 20)]
    [TestCase("<div style='width:100px'><span id=x>aaaaaaaa bbbbbbbb</span></div>", 100)]
    [TestCase("<div style='width:30px'><span id=x>aaaaaaaa bbb</span></div>", 64)]
    [TestCase("<div style='width:30px;white-space:nowrap'><span id=x>aaaaaaaa bbbbbbbb</span></div>", 136)]
    [TestCase("<span id=x style='padding:0 5px;border:1px solid'>ab</span>", 28)]
    [TestCase("<span id=x><b style='padding:0 5px'>ab</b><u style='padding:3px'></u></span>", 30)]
    [TestCase("<div style='width:200px'><span id=x style='padding:0 10%'>ab</span></div>", 56)]
    [TestCase("<span id=x style='width:300px;min-width:200px'>ab</span>", 16, TestName = "{m}(width does not apply to an inline box)")]
    [TestCase("<a id=x href='#'>a<span style='position:absolute'>menu</span></a>", 8)]
    [TestCase("<span id=x>ab<span style='display:none'>cdef</span></span>", 16)]
    [TestCase("<span id=x style='display:inline-block'>Hello</span>", 40)]
    [TestCase("<div style='width:100px'><span id=x style='display:inline-block;padding:0 10px'>aaaaaaaa bbbbbbbb</span></div>", 100)]
    [TestCase("<span id=x style='display:inline-block;min-width:60px'>Hello</span>", 60)]
    [TestCase("<span id=x style='display:inline-block;max-width:30px'>Hello</span>", 30)]
    [TestCase("<span id=x style='display:inline-block;width:100px'>Hello</span>", 100)]
    public async Task ABoxOfTextIsAsWideAsItsText(string markup, double width) => await WidthIs(markup, width);

    /// <summary>
    /// An <c>inline-flex</c> row is as wide as its items and its text, each piece of which is an item
    /// (https://drafts.csswg.org/css-flexbox/#flex-items), and keeps its narrowest width in less space.
    /// </summary>
    [TestCase("<div id=x style='display:inline-flex'>ab<i></i></div>", 32)]
    [TestCase("<div id=x style='display:inline-flex;gap:4px'>ab<i></i>cd</div>", 56)]
    [TestCase("<div id=x style='display:inline-flex'><b>ab</b><span>cd</span></div>", 36)]
    [TestCase("<div id=x style='display:inline-flex;padding:0 5px'>ab</div>", 26)]
    [TestCase("<div style='width:50px'><div id=x style='display:inline-flex'>aaa bbb<span>cc dd</span></div></div>", 50)]
    [TestCase("<div style='width:10px'><div id=x style='display:inline-flex'>aaa bbb<span>cc dd</span></div></div>", 40)]
    [TestCase("<div style='width:10px'><div id=x style='display:inline-flex;flex-wrap:wrap'>aaa bbb<span>cc dd</span></div></div>", 24)]
    public async Task AnInlineFlexRowIsAsWideAsItsItemsAndText(string markup, double width) => await WidthIs(markup, width);

    /// <summary>
    /// A forced break ends a line (https://www.w3.org/TR/CSS2/visuren.html#inline-formatting), and the text of a
    /// <c>display: contents</c> element is laid out in the box around it.
    /// </summary>
    [TestCase("<span id=x>abcd<br>ef</span>", 32)]
    [TestCase("<span id=x>a<br>b</span>", 8)]
    [TestCase("<span id=x>ab<b>c<br>def</b></span>", 30)]
    [TestCase("<span id=x>ab<span style='display:contents'>cd</span></span>", 32)]
    [TestCase("<span id=x style='white-space:pre'>ab\ncdef</span>", 32)]
    [TestCase("<span id=x style='white-space:pre'>  </span>", 16)]
    [TestCase("<span id=x style='white-space:preserve nowrap'>  </span>", 16)]
    [TestCase("<span id=x style='white-space-collapse:preserve'>a  b</span>", 32)]
    [TestCase("<div style='width:30px;text-wrap-mode:nowrap'><span id=x>aaaaaaaa bbbbbbbb</span></div>", 136)]
    // White space between two inline boxes is a space, and none at either end of the line.
    [TestCase("<span id=x> <a>ab</a> <a>cd</a> <br> <a>e</a> </span>", 40)]
    public async Task TextIsDividedAtForcedBreaksOnly(string markup, double width) => await WidthIs(markup, width);

    /// <summary>
    /// Every other box is as wide as without a measurer: one with a block-level child
    /// (https://www.w3.org/TR/CSS2/visuren.html#anonymous-block-level), with an image or a control inside, those
    /// themselves, SVG, and a box with nothing to measure.
    /// </summary>
    [TestCase("<my-app id=x>ab<div>cd</div></my-app>")]
    [TestCase("<span id=x>ab<img></span>")]
    [TestCase("<span id=x><b>ab<img></b></span>")]
    [TestCase("<label id=x>Name <input></label>")]
    [TestCase("<span id=x>ab<button style='display:inline'>cd</button></span>")]
    [TestCase("<span id=x>ab<span style='display:inline-block'>cd</span></span>")]
    [TestCase("<img id=x alt='text'>")]
    [TestCase("<input id=x value='text'>")]
    [TestCase("<button id=x>Save</button>")]
    [TestCase("<button id=x><i class=icon></i></button>")]
    [TestCase("<button><b id=x class=icon></b></button>")]
    [TestCase("<button id=x style='display:inline-block'><i class=icon></i></button>")]
    [TestCase("<a id=x style='display:inline-block'><i class=icon></i></a>")]
    [TestCase("<button id=x style='display:inline'>Save</button>")]
    [TestCase("<select id=x><option>One</option></select>")]
    [TestCase("<textarea id=x>text</textarea>")]
    [TestCase("<canvas id=x>text</canvas>")]
    [TestCase("<canvas><span id=x>text</span></canvas>")]
    [TestCase("<svg><text id=x>text</text></svg>")]
    [TestCase("<span id=x></span>")]
    [TestCase("<span id=x> \n </span>")]
    [TestCase("<span id=x>ab<svg></svg></span>")]
    [TestCase("<p id=x>text</p>")]
    [TestCase("<div id=x style='float:left'>text</div>")]
    [TestCase("<span id=x style='float:left'>text</span>")]
    [TestCase("<div id=x style='display:inline-grid'>text</div>")]
    [TestCase("<div id=x style='display:inline-flex'></div>")]
    [TestCase("<div style='display:flex;flex-direction:column'><span id=x>text</span></div>")]
    [TestCase("<div style='display:grid;grid-template-columns:1fr'><span id=x>text</span></div>")]
    [TestCase("<div style='display:grid;grid-template-columns:auto'><span id=x>text</span></div>")]
    public async Task AnyOtherBoxKeepsItsWidth(string markup)
    {
        await WidthIs(markup, 800);
        await WidthIs(markup, 800, measured: false);
    }

    /// <summary>
    /// https://drafts.csswg.org/css-flexbox/#algo-main-item: an item with an automatic basis starts from its max-content
    /// width, its padding and border included, and https://drafts.csswg.org/css-flexbox/#min-size-auto: it is not shrunk
    /// below its longest word.
    /// </summary>
    [TestCase("<div id=a>Hello</div><div id=b style='flex:1'></div>", 400, "a:0,40 b:40,360")]
    [TestCase("<div id=a style='padding:0 10px;border:1px solid'>Hello</div><div id=b style='flex:1'></div>", 400, "a:0,62 b:62,338")]
    [TestCase("<div id=a style='padding:0 10%'>Hello</div><div id=b style='flex:1'></div>", 100, "a:0,60 b:60,40")]
    [TestCase("<div id=a><p>ab</p><p>abcd</p></div><button id=b>Save</button>", 400, "a:0,32 b:32,32")]
    [TestCase("<div id=a><div><div style='width:50px'></div></div></div><div id=b>ab<div>abc</div>a</div>", 400, "a:0,50 b:50,24")]
    [TestCase("<div id=a>aaaa bbbb</div><div id=b style='flex:0 0 40px'></div>", 60, "a:0,32 b:32,40")]
    [TestCase("<div id=a style='overflow:hidden'>aaaa bbbb</div><div id=b style='flex:0 0 40px'></div>", 60, "a:0,20 b:20,40")]
    [TestCase("<div id=a style='flex:1'>aaaaaaaa</div><div id=b style='flex:1'>a</div>", 100, "a:0,64 b:64,36")]
    [TestCase("<img id=a><input id=b value='text'>", 400, "a:0,16 b:16,16")]
    [TestCase("<select id=a><option>One option</option></select><div id=b></div>", 400, "a:0,16 b:16,16")]
    // A shrink factor is scaled by the content, padding gives up nothing: 36px too much, 18px from each.
    [TestCase("<div id=a style='padding:0 20px'>aaaa aaaa</div><div id=b>aaaa aaaa</div>", 148, "a:0,94 b:94,54")]
    // The row's own text is one more item of its width, and moves none.
    [TestCase("<div id=a style='display:flex'>abc<i id=b></i></div>", 400, "a:0,40 b:0,16")]
    [TestCase("<div id=a style='display:flex;gap:4px'>abc<i id=b></i>d</div>", 400, "a:0,56 b:0,16")]
    [TestCase("<div id=a style='display:flex'><b>a</b><span id=b>b</span></div>", 400, "a:0,18 b:10,8")]
    public async Task AFlexItemIsSizedFromItsText(string items, int width, string expected)
    {
        await using var browser = NewBrowser(new FixedTextMeasurer());
        var page = await PageWithAsync(browser, $"<div style='display:flex;width:{width}px'>{items}</div>");
        (await Boxes(page, "a", "b")).Should().Be(expected);
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// https://www.w3.org/TR/CSS2/visudet.html#abs-non-replaced-width: an absolutely positioned box with an <c>auto</c>
    /// width shrinks to fit its text.
    /// </summary>
    [TestCase("<div id=x style='position:absolute'>Hello</div>", 40)]
    [TestCase("<div id=x style='position:absolute;padding:0 5px'>Hello</div>", 50)]
    [TestCase("<div id=x style='position:absolute'><ul><li>One<li>Three <b>x</b></ul></div>", 58)]
    [TestCase("<div style='position:relative;width:100px'><div id=x style='position:absolute'>aaaaaaaa bbbbbbbb</div></div>", 100)]
    [TestCase("<div style='position:relative;width:30px'><div id=x style='position:absolute'>aaaaaaaa bbb</div></div>", 64)]
    [TestCase("<div id=x style='position:absolute;left:0;right:0'>Hello</div>", 800)]
    [TestCase("<div id=x style='position:absolute;width:70px'>Hello</div>", 70)]
    public async Task AnAbsolutelyPositionedBoxShrinksToItsText(string markup, double width) => await WidthIs(markup, width);

    [Test]
    public async Task AClickOnTheCentreOfAShrunkBoxHitsIt()
    {
        await using var browser = NewBrowser(new FixedTextMeasurer());
        var page = await PageWithAsync(browser, """
            <p id=p><a id=x>Hello</a></p>
            <script>window.hits = []; document.addEventListener('click', e => hits.push(e.target.id + '@' + e.clientX));</script>
            """);
        (await page.ClickAsync("#x")).Should().BeTrue();
        (await page.EvaluateAsync<string>("hits.join()")).Should().Be("x@20");
        (await page.EvaluateAsync<string>(
            "(() => { const b = x.getBoundingClientRect(), y = b.y + b.height / 2; return [39, 41].map(at => document.elementFromPoint(at, y).id).join(); })()"))
            .Should().Be("x,p");
        page.Errors.Should().BeEmpty();
    }

    /// <summary>A change is in the next read of the same turn, through both ways a script reads a width.</summary>
    [TestCase("x.firstChild.data = 'Hi'", "16,16px")]
    [TestCase("x.textContent = 'Hello, you'", "80,80px")]
    [TestCase("x.append('!')", "48,48px")]
    [TestCase("x.style.fontSize = '32px'", "80,80px")]
    [TestCase("document.body.style.fontWeight = 'bold'", "50,50px")]
    [TestCase("document.styleSheets[0].insertRule('p { font-size: 8px }')", "20,20px")]
    public async Task AChangeOfTextOrFontIsInTheNextRead(string change, string expected)
    {
        await using var browser = NewBrowser(new FixedTextMeasurer());
        var page = await PageWithAsync(browser, "<p><span id=x style='display:inline-block'>Hello</span></p>");
        (await page.EvaluateAsync<string>(
            $"(() => {{ const read = () => x.getBoundingClientRect().width + ',' + getComputedStyle(x).width; const before = read(); {change}; return before + ' ' + read(); }})()"))
            .Should().Be("40,40px " + expected);
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// https://drafts.csswg.org/cssom/#resolved-values: the resolved width of an inline-block is the one its box has, and
    /// that of an inline box is <c>auto</c>, with and without a measurer.
    /// </summary>
    [TestCase("inline-block", true, "40,40px,40")]
    [TestCase("inline-block", false, "800,800px,800")]
    [TestCase("inline", true, "40,auto,40")]
    [TestCase("inline", false, "800,auto,800")]
    public async Task EveryReadOfAWidthAgrees(string display, bool measured, string expected)
    {
        await using var browser = NewBrowser(measured ? new FixedTextMeasurer() : null);
        var page = await PageWithAsync(browser, $"<p><span id=x style='display:{display}'>Hello</span></p>");
        (await page.EvaluateAsync<string>("[x.getBoundingClientRect().width, getComputedStyle(x).width, x.offsetWidth].join()"))
            .Should().Be(expected);
        (await page.BoundingBoxAsync("#x"))!.Value.Width.Should().Be(measured ? 40 : 800);
        page.Errors.Should().BeEmpty();
    }

    // The width of #x.
    private static async Task WidthIs(string markup, double width, bool measured = true)
    {
        await using var browser = NewBrowser(measured ? new FixedTextMeasurer() : null);
        var page = await PageWithAsync(browser, markup);
        (await page.EvaluateAsync<double>("document.getElementById('x').getBoundingClientRect().width")).Should().BeApproximately(width, 0.001);
        page.Errors.Should().BeEmpty();
    }

    private static global::Jint.Browser.Browser NewBrowser(TextMeasurer? measurer)
        => new(new BrowserOptions { Viewport = new Viewport(800, 600), TextMeasurer = measurer });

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
