#nullable enable

namespace Jint.Tests.Browser.Views;

using Jint.Browser.Runtime;
using Browser = global::Jint.Browser.Browser;

/// <summary>
/// <c>getComputedStyle</c> absolutizes font- and viewport-relative lengths, reduces <c>calc()</c> and resolves
/// <c>transform-origin</c> keywords (#4615). Expected values are Chromium's, at 1280 × 720 and 16px.
/// </summary>
/// <remarks>
/// https://drafts.csswg.org/cssom/#resolved-values, https://drafts.csswg.org/css-values-4/#relative-lengths,
/// https://drafts.csswg.org/css-values-4/#calc-computed-value
/// </remarks>
public sealed class ComputedLengthResolutionTests
{
    private static async Task<string> Read(string css, string body, string script)
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync($"<!doctype html><style>{css}</style>{body}");
        var result = await page.EvaluateAsync<string>(script);
        page.Errors.Should().BeEmpty();
        return result!;
    }

    /// <summary>
    /// https://drafts.csswg.org/css-env-1/ — <c>env()</c> is substituted at computed-value time from the user
    /// agent's variables: every safe-area and keyboard inset is <c>0px</c> on a rectangular viewport, an undefined
    /// variable takes its fallback, and one with none makes the declaration invalid, so the property takes its
    /// initial value. A mobile panel's <c>top: max(5rem, env(safe-area-inset-top))</c> is 80px.
    /// </summary>
    [TestCase("top: max(5rem, env(safe-area-inset-top))", "top", "80px")]
    [TestCase("top: calc(1rem + env(safe-area-inset-top, 40px))", "top", "16px")]
    [TestCase("padding-left: env(keyboard-inset-width)", "paddingLeft", "0px")]
    [TestCase("padding-left: env(titlebar-area-x, 12px)", "paddingLeft", "12px")]
    [TestCase("padding-left: env(no-such-variable)", "paddingLeft", "0px")]
    [TestCase("--inset: env(safe-area-inset-bottom); padding-left: max(8px, var(--inset))", "paddingLeft", "8px")]
    public async Task EnvironmentVariablesAreSubstitutedFromTheUserAgent(string declaration, string property, string expected)
    {
        (await Read($"#x {{ position: absolute; {declaration} }}", "<div id=x>x</div>",
            $"getComputedStyle(document.getElementById('x')).{property}")).Should().Be(expected);
    }

    [Test]
    public async Task TheIssueReproMatchesChromium()
    {
        (await Read("""
            html { --nav: 3.5rem; scroll-padding-top: calc(1.5rem + var(--nav)); }
            #flex { display: flex; gap: 0.4rem; row-gap: 1em; column-gap: 2vw; }
            #pad { padding-left: 1rem; }
            #u { position: relative; display: inline-block; }
            #u::after { content: ''; position: absolute; left: 0; right: 0; height: 2px; transform: scaleX(0); transform-origin: left; }
            #o { width: 100px; height: 20px; transform-origin: left top; }
            """, """
            <div id=flex><span>a</span><span>b</span></div>
            <div id=pad>p</div>
            <span id=u>Title</span>
            <div id=o>o</div>
            """, """
            (() => {
                const cs = (id, pseudo) => getComputedStyle(document.getElementById(id), pseudo);
                return [getComputedStyle(document.documentElement).scrollPaddingTop,
                    cs('flex').gap, cs('flex').rowGap, cs('flex').columnGap, cs('pad').paddingLeft,
                    cs('u', '::after').transformOrigin, cs('o').transformOrigin].join(' | ');
            })()
            """)).Should().Be("80px | 16px 25.6px | 16px | 25.6px | 16px | 0px 1px | 0px 0px");
    }

    [Test]
    public async Task AGapInRemAloneIsPixels()
    {
        (await Read("#g { display: flex; gap: 0.4rem }", "<div id=g></div>", """
            (() => { const s = getComputedStyle(document.getElementById('g')); return [s.gap, s.rowGap, parseFloat(s.columnGap)].join(' | '); })()
            """)).Should().Be("6.4px | 6.4px | 6.4");
    }

    [Test]
    public async Task FontRelativeUnitsFollowTheFontSizeCascade()
    {
        (await Read("""
            html { font-size: 20px }
            #outer { font-size: 1.5em; margin-top: 2em; padding-top: 1rem }
            #inner { font-size: 50%; letter-spacing: 0.5em }
            #kw { font-size: large; margin-bottom: 1em }
            #calc { font-size: calc(1rem + 2px); min-width: calc(10vw - 1em); max-height: min(10vh, 100px) }
            """, "<div id=outer><div id=inner></div></div><p id=kw></p><span id=calc></span>", """
            (() => {
                const g = (id) => getComputedStyle(document.getElementById(id));
                return [g('outer').fontSize, g('outer').marginTop, g('outer').paddingTop,
                    g('inner').fontSize, g('inner').letterSpacing,
                    g('kw').fontSize, g('kw').marginBottom,
                    g('calc').fontSize, g('calc').minWidth, g('calc').maxHeight].join(' | ');
            })()
            """)).Should().Be("30px | 60px | 20px | 15px | 7.5px | 18px | 18px | 22px | 106px | 72px");
    }

    [Test]
    public async Task AbsoluteUnitsBecomePixelsAndPercentagesStay()
    {
        (await Read("""
            #a { margin-left: 1in; margin-right: 12pt; text-indent: calc(50% + 1rem); top: 2.54cm }
            #a::before { content: "1rem 2em"; }
            """, "<div id=a></div>", """
            (() => {
                const s = getComputedStyle(document.getElementById('a'));
                return [s.marginLeft, s.marginRight, s.textIndent, s.top,
                    getComputedStyle(document.getElementById('a'), '::before').content].join(' | ');
            })()
            """)).Should().Be("96px | 16px | calc(50% + 16px) | 96px | \"1rem 2em\"");
    }

    [Test]
    public async Task InheritedLengthsAreAbsolutizedWhereTheyAreDeclared()
    {
        // CSS Cascade 5 §7.2: a child inherits its parent's computed (absolute) value, not its text.
        (await Read("""
            #p { font-size: 10px; line-height: 2em }
            #c { font-size: 40px }
            """, "<div id=p><span id=c></span></div>", """
            getComputedStyle(document.getElementById('c')).lineHeight
            """)).Should().Be("20px");
    }

    [Test]
    public async Task OriginsResolveKeywordsAndPercentagesAgainstTheBox()
    {
        (await Read("""
            #a::after { content: ''; display: block; width: 40px; height: 10px; transform-origin: right bottom 3px }
            #b::after { content: ''; display: block; width: 40px; height: 10px; transform-origin: 25% 1rem }
            #c::after { content: ''; display: block; width: 40px; height: 10px; perspective-origin: top }
            """, "<div id=a></div><div id=b></div><div id=c></div>", """
            (() => {
                const g = (id, name) => getComputedStyle(document.getElementById(id), '::after')[name];
                return [g('a', 'transformOrigin'), g('b', 'transformOrigin'), g('c', 'perspectiveOrigin')].join(' | ');
            })()
            """)).Should().Be("40px 10px 3px | 10px 16px | 20px 0px");
    }

    [Test]
    public async Task MathIsClampedForNonNegativePropertiesAndDeepNestingStaysBounded()
    {
        (await Read("#a { padding-left: calc(1rem - 2rem); margin-left: calc(1rem - 2rem); min-width: max(1rem, 2em, 10px) }",
            "<span id=a></span>", """
            (() => {
                const a = document.getElementById('a'), s = getComputedStyle(a);
                const deep = 'calc('.repeat(200) + '1rem + 50%' + ')'.repeat(200);
                a.style.marginRight = deep;
                const right = s.marginRight;
                return [s.paddingLeft, s.marginLeft, s.minWidth, typeof right === 'string' && right.length > 0].join(' | ');
            })()
            """)).Should().Be("0px | -16px | 32px | true");
    }

    [Test]
    public async Task LineHeightPercentagesComputeAgainstTheElementsFontSizeAndInherit()
    {
        // CSS Inline 3 §4.3: a percentage line-height computes to a length, which descendants inherit.
        (await Read("""
            #p { font-size: 10px; line-height: 150% }
            #c { font-size: 40px }
            #n { line-height: calc(100% + 1rem) }
            """, "<div id=p><span id=c></span></div><p id=n></p>", """
            (() => { const g = (id) => getComputedStyle(document.getElementById(id)).lineHeight; return [g('p'), g('c'), g('n')].join(' | '); })()
            """)).Should().Be("15px | 15px | 32px");
    }

    [Test]
    public async Task GradientLengthsAreAbsolutizedAlongsideTheirColors()
    {
        (await Read("#g { background-image: linear-gradient(red 1em, blue 50vw) }", "<div id=g></div>", """
            getComputedStyle(document.getElementById('g')).backgroundImage
            """)).Should().Be("linear-gradient(rgb(255, 0, 0) 16px, rgb(0, 0, 255) 640px)");
    }

    [Test]
    public async Task OnlyTheTopLevelCalculationIsClamped()
    {
        // CSS Values 4 §10.12: an argument of an unreduced calc() is not clamped to the property's range.
        (await Read("#a { min-width: calc(100% + min(-1rem, 0px)) }", "<div id=a></div>", """
            getComputedStyle(document.getElementById('a')).minWidth
            """)).Should().Be("calc(100% - 16px)");
    }

    [Test]
    public async Task ViewportUnitsFollowTheEmulatedViewport()
    {
        await using var browser = new Browser(new global::Jint.Browser.BrowserOptions { Viewport = new global::Jint.Browser.Viewport(400, 300) });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<!doctype html><style>#v { margin-left: 10vw; margin-top: 10vh; padding-left: 10vmax; padding-top: 10vmin }</style><div id=v></div>");
        (await page.EvaluateAsync<string>("""
            (() => { const s = getComputedStyle(document.getElementById('v')); return [s.marginLeft, s.marginTop, s.paddingLeft, s.paddingTop].join(' | '); })()
            """)).Should().Be("40px | 30px | 40px | 30px");
        page.Errors.Should().BeEmpty();
    }

    private const string Sides = "padding:5% 10%;margin:5% 10%";

    /// <summary>
    /// CSSOM §9: a margin or padding is its used value where the element has a box, so its percentages are pixels of the
    /// containing block's width, on all four sides (CSS 2 §8.3, §8.4). In a 400px parent, as headless Edge answers.
    /// </summary>
    [TestCase("<div id=x style='SIDES'></div>", "20px 40px")]
    [TestCase("<div style='width:200px;padding:0 20px'><div id=x style='SIDES'></div></div>", "10px 20px")]
    [TestCase("<div style='display:contents'><div id=x style='SIDES'></div></div>", "20px 40px")]
    [TestCase("<div id=x style='visibility:hidden;SIDES'></div>", "20px 40px")]
    [TestCase("<span id=x style='display:inline-block;SIDES'>a</span>", "20px 40px")]
    [TestCase("<img id=x style='SIDES'>", "20px 40px")]
    [TestCase("<canvas id=x style='SIDES'></canvas>", "20px 40px")]
    [TestCase("<svg id=x style='SIDES'></svg>", "20px 40px")]
    [TestCase("<button id=x style='SIDES'>a</button>", "20px 40px")]
    [TestCase("<input id=x style='SIDES'>", "20px 40px")]
    [TestCase("<div style='display:flex'><div id=x style='flex:0 0 100px;SIDES'></div></div>", "20px 40px")]
    [TestCase("<div style='display:grid;grid-template-columns:100px 300px'><div></div><div id=x style='SIDES'></div></div>", "15px 30px")]
    [TestCase("<div style='position:relative;width:200px;padding:0 25px'><div id=x style='position:absolute;SIDES'></div></div>", "12.5px 25px")]
    public async Task PercentageMarginsAndPaddingsAreOfTheContainingBlocksWidth(string markup, string expected)
        => await AssertSides(markup.Replace("SIDES", Sides, StringComparison.Ordinal), expected);

    /// <summary>
    /// CSS Display 3 §2.7: an inline element that is a flex or grid item, a float or absolutely positioned is a block, and
    /// so has sides, and a border <c>clientLeft</c> reports. As headless Edge answers.
    /// </summary>
    [TestCase("<div style='display:flex'><span id=x style='SIDES'>a</span></div>", "20px 40px")]
    [TestCase("<div style='display:grid'><span id=x style='SIDES'>a</span></div>", "20px 40px")]
    [TestCase("<span id=x style='float:left;SIDES'>a</span>", "20px 40px")]
    [TestCase("<div style='position:relative;width:200px'><span id=x style='position:absolute;SIDES'>a</span></div>", "10px 20px")]
    public async Task ABlockifiedInlineElementHasSidesAndABorder(string markup, string expected)
    {
        markup = markup.Replace("SIDES", Sides + ";border:0 solid;border-left-width:5px", StringComparison.Ordinal);
        await AssertSides(markup, expected);
        (await Read("", markup, "String(document.getElementById('x').clientLeft)")).Should().Be("5");
    }

    /// <summary>What has no sides of its own keeps the computed value, <c>auto</c> included. As headless Edge answers.</summary>
    [TestCase("<span id=x style='SIDES'>a</span>")]
    [TestCase("<span id=x style='position:relative;SIDES'>a</span>")]
    [TestCase("<a id=x href=y style='SIDES'>a</a>")]
    [TestCase("<div id=x style='display:none;SIDES'></div>")]
    [TestCase("<div style='display:none'><div id=x style='SIDES'></div></div>")]
    [TestCase("<div id=x style='display:contents;SIDES'></div>")]
    [TestCase("<svg><rect id=x style='SIDES'></rect></svg>")]
    [TestCase("<svg><svg id=x style='SIDES'></svg></svg>")]
    public async Task WithoutABoxOfItsOwnAPercentageStays(string markup)
    {
        await AssertSides(markup.Replace("SIDES", Sides, StringComparison.Ordinal), "5% 10%");
        (await Read("", markup.Replace("SIDES", "margin:0 auto", StringComparison.Ordinal),
            "(() => { const s = getComputedStyle(document.getElementById('x')); return [s.margin, s.marginLeft].join(' | '); })()")).Should().Be("0px auto | auto");
    }

    /// <summary>One side at a time and the shorthand they make up. As headless Edge answers.</summary>
    [TestCase("padding-left:calc(10% + 1px)", "paddingLeft", "41px")]
    [TestCase("padding-left:calc(1% - 50px)", "paddingLeft", "0px")]
    [TestCase("margin-left:calc(10% - 50px)", "marginLeft", "-10px")]
    [TestCase("margin-right:-10%", "marginRight", "-40px")]
    [TestCase("padding:min(10%, 30px) max(1%, 7px)", "padding", "30px 7px")]
    [TestCase("padding:1em 10% 2px 0", "padding", "16px 40px 2px 0px")]
    [TestCase("padding:0%", "padding", "0px")]
    [TestCase("margin:auto", "margin", "0px")]
    [TestCase("width:100px;margin:auto 0", "marginTop", "0px")]
    [TestCase("margin:0 auto 5%", "margin", "0px 0px 20px")]
    public async Task ASideResolvesItsMathItsSignAndAuto(string declarations, string property, string expected)
        => (await Read("", $"<div style='width:400px'><div id=x style='{declarations}'></div></div>",
            $"getComputedStyle(document.getElementById('x')).{property}")).Should().Be(expected);

    /// <summary>
    /// A browser centres this block and answers 150px. No margin moves a box here, so the space it leaves is not a margin's,
    /// and <c>0px</c> is what goes with where <c>getBoundingClientRect</c> puts it.
    /// </summary>
    [Test]
    public async Task AnAutoMarginOfABlockThatIsNotCentredHereIsZero()
        => (await Read("", "<div style='width:400px'><div id=x style='width:100px;margin:0 auto'></div></div>", """
            (() => { const e = document.getElementById('x'); return [getComputedStyle(e).margin, e.getBoundingClientRect().left].join(' | '); })()
            """)).Should().Be("0px | 0");

    [Test]
    public async Task OnlyASideThatNeedsTheContainingBlockAsksForTheLayout()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<!doctype html><div id=x style='padding:1em 2px;margin:3px calc(1px + 1em);padding-top:10%'></div>");
        var diagnostics = await page.RunOnLoopAsync(engine => PageRuntime.Find(engine)!.Layout.Diagnostics = new());
        await page.EvaluateAsync("(() => { const s = getComputedStyle(document.getElementById('x')); return [s.margin, s.marginLeft, s.paddingLeft, s.paddingBottom].join(); })()");
        diagnostics.SizeQueryRequests.Should().Be(0);
        await page.EvaluateAsync("getComputedStyle(document.getElementById('x')).paddingTop");
        diagnostics.SizeQueryRequests.Should().Be(1);
    }

    private static async Task AssertSides(string markup, string expected)
    {
        var sides = expected.Split(' ');
        (await Read("", $"<div style='width:400px'>{markup}</div>", """
            (() => {
                const s = getComputedStyle(document.getElementById('x'));
                return [s.padding, s.paddingTop, s.paddingRight, s.paddingBottom, s.paddingLeft,
                    s.margin, s.marginTop, s.marginRight, s.marginBottom, s.marginLeft].join(' | ');
            })()
            """)).Should().Be(string.Join(" | ", Enumerable.Repeat($"{expected} | {sides[0]} | {sides[1]} | {sides[0]} | {sides[1]}", 2)));
    }
}
