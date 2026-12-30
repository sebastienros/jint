#nullable enable

namespace Jint.Tests.Browser.Views;

using Browser = global::Jint.Browser.Browser;

/// <summary>
/// The resolved value of <c>width</c> and <c>height</c> is the used value only where the property applies to the
/// element (https://drafts.csswg.org/cssom/#resolved-values). Neither applies to a non-replaced inline box
/// (https://www.w3.org/TR/CSS2/visudet.html#the-width-property, §10.5 for the height), so it answers the computed value.
/// Pixels are the flat model's boxes, not a browser's.
/// </summary>
public sealed class ResolvedBoxSizeTests
{
    // Width and height of #t.
    private const string Sizes = "(() => { const s = getComputedStyle(document.getElementById('t') ?? document.documentElement); return s.width + '|' + s.height; })()";

    [TestCase("<span id=t>text</span>", "auto|auto")]
    [TestCase("<span id=t style='width:40px;height:12px'>text</span>", "40px|12px")]
    [TestCase("<span id=t style='width:50%;height:2em'>text</span>", "50%|32px")]
    [TestCase("<a id=t href='#'><div>block in an inline</div></a>", "auto|auto")]
    [TestCase("<my-element id=t>text</my-element>", "auto|auto")]
    [TestCase("<div style='display:contents'><span id=t>text</span></div>", "auto|auto")]
    [TestCase("<svg><rect id=t></rect></svg>", "auto|auto")]
    public async Task AnInlineBoxAnswersItsComputedSize(string body, string expected)
    {
        (await Read(body)).Should().Be(expected);
    }

    [TestCase("<span id=t style='display:inline-block'>text</span>", "1280px|16px")]
    [TestCase("<span id=t style='display:inline-block;width:40px'>text</span>", "40px|16px")]
    [TestCase("<img id=t>", "1280px|16px")]
    [TestCase("<svg id=t></svg>", "1280px|16px")]
    [TestCase("<div style='display:flex'><div id=t style='display:inline'>text</div></div>", "16px|16px")]
    [TestCase("<div style='display:flex'><span id=t>text</span></div>", "16px|16px")]
    [TestCase("<div style='display:flex'><div style='display:contents'><span id=t>text</span></div></div>", "16px|16px")]
    [TestCase("<div style='display:flex;flex-direction:column'><span id=t>text</span></div>", "1280px|16px")]
    [TestCase("<div style='display:grid;grid-template-columns:100px 100px'><span id=t>text</span></div>", "100px|16px")]
    [TestCase("<span id=t style='float:left'>text</span>", "1280px|16px")]
    [TestCase("<span id=t style='position:absolute'>text</span>", "16px|16px")]
    // Form controls and gauges are boxes of their own although their display is inline
    // (https://html.spec.whatwg.org/multipage/rendering.html#widgets).
    [TestCase("<input id=t>", "1280px|16px")]
    [TestCase("<input id=t style='display:inline'>", "1280px|16px")]
    [TestCase("<select id=t style='display:inline'></select>", "1280px|16px")]
    [TestCase("<textarea id=t style='display:inline'></textarea>", "1280px|16px")]
    [TestCase("<button id=t style='display:inline'>b</button>", "1280px|16px")]
    [TestCase("<meter id=t></meter>", "1280px|16px")]
    [TestCase("<progress id=t></progress>", "1280px|16px")]
    // https://drafts.csswg.org/css-display-3/#root: the root element is blockified.
    [TestCase("<style>html { display: inline }</style>", "1280px|32px")]
    public async Task ABoxThatTheSizeAppliesToAnswersIt(string body, string expected)
    {
        (await Read(body)).Should().Be(expected);
    }

    [Test]
    public async Task TheAnswerFollowsTheParentsDisplayAndTheBoxStays()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<!doctype html><div id=p><span id=t>text</span></div>");

        (await page.EvaluateAsync<string>(
            """
            (() => {
              const p = document.getElementById('p'), t = document.getElementById('t');
              const read = () => getComputedStyle(t).width + ' ' + t.getBoundingClientRect().width + ' ' + t.offsetWidth;
              const block = read();
              p.style.display = 'flex';
              const flex = read();
              p.style.display = 'block';
              return [block, flex, read()].join('|');
            })()
            """)).Should().Be("auto 1280 1280|16px 16 16|auto 1280 1280");
        page.Errors.Should().BeEmpty();
    }

    private static async Task<string> Read(string body)
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<!doctype html>" + body);
        var result = await page.EvaluateAsync<string>(Sizes);
        page.Errors.Should().BeEmpty();
        return result!;
    }
}
