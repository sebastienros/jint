#nullable enable

namespace Jint.Tests.Browser.Views;

using Browser = global::Jint.Browser.Browser;

/// <summary>
/// The computed fonts of a page: the <c>font</c> shorthand sets and resets its longhands, the user agent's style sheet
/// gives headings and phrasing elements their fonts, and lengths in <c>em</c> follow. Expected values are Chromium's.
/// </summary>
/// <remarks>
/// https://drafts.csswg.org/css-fonts-4/#font-prop, https://drafts.csswg.org/css-fonts-4/#font-weight-prop and
/// https://html.spec.whatwg.org/multipage/rendering.html#phrasing-content-3
/// </remarks>
public sealed class ComputedFontTests
{
    private const string Helper = """
        const read = (id, ...names) => {
            const style = getComputedStyle(document.getElementById(id));
            return names.map(name => style[name]).join(' | ');
        };
        """;

    private static async Task<string> Read(string content, string expression)
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(content);
        var result = await page.EvaluateAsync<string>("(() => { " + Helper + " return " + expression + "; })()");
        page.Errors.Should().BeEmpty();
        return result!;
    }

    [Test]
    public async Task TheFontShorthandSetsItsLonghandsAndEmFollows()
    {
        (await Read("""
            <!doctype html><style>
            #a { font: 14px Arial; padding-left: 2em; width: 10em }
            #b { font: italic small-caps bold condensed 1.5em/2 "Open Sans", serif }
            </style><div id=a><span id=b>x</span></div>
            """, """
            [read('a', 'fontSize', 'fontFamily', 'fontWeight', 'paddingLeft'),
             document.getElementById('a').offsetWidth,
             read('b', 'fontStyle', 'fontVariant', 'fontWeight', 'fontStretch', 'fontSize', 'lineHeight', 'fontFamily')].join(' || ')
            """)).Should().Be("14px | Arial | 400 | 28px || 168 || italic | small-caps | 700 | condensed | 21px | 2 | \"Open Sans\", serif");
    }

    [Test]
    public async Task TheFontShorthandResetsWhatItDoesNotName()
    {
        (await Read("""
            <!doctype html><style>
            #a { font-style: italic; font-weight: 900; font-variant: small-caps; font-stretch: condensed; line-height: 3;
                 font-kerning: none; font-feature-settings: "smcp"; font-size-adjust: 0.5; font-optical-sizing: none;
                 font-language-override: "SRB"; font-variation-settings: "wght" 50 }
            #b { font: 20px serif }
            </style><div id=a><div id=c>x</div><div id=b>x</div></div>
            """, """
            ['c', 'b'].map(id => read(id, 'fontStyle', 'fontWeight', 'fontVariant', 'fontStretch', 'lineHeight', 'fontKerning',
                'fontFeatureSettings', 'fontSizeAdjust', 'fontOpticalSizing', 'fontLanguageOverride', 'fontVariationSettings')).join(' || ')
            """)).Should().Be("italic | 900 | small-caps | condensed | 3 | none | \"smcp\" | 0.5 | none | \"SRB\" | \"wght\" 50 || "
                + "normal | 400 | normal | normal | normal | auto | normal | none | auto | normal | normal");
    }

    [TestCase("font: 14px Arial", "14px Arial")]
    [TestCase("font: bold larger/1.5 serif", "700 24px / 1.5 serif")]
    [TestCase("font: 2em/150% serif", "40px / 60px serif")]
    [TestCase("font: inherit", "italic 700 20px / 30px monospace")]
    [TestCase("font: initial", "16px serif")]
    [TestCase("font: caption", "16px system-ui")]
    [TestCase("font: 14px Arial; font-kerning: none", "")]
    [TestCase("font: 14px", "italic 700 20px / 30px monospace")]
    [TestCase("--f: bold 1em Arial; font: var(--f)", "700 20px Arial")]
    [TestCase("--s: 50%; font: italic var(--s)/2 Arial", "italic 10px / 2 Arial")]
    [TestCase("--f: bold; font: var(--f)", "italic 700 20px / 30px monospace")]
    public async Task TheComputedFontIsWrittenFromItsLonghands(string declaration, string expected)
    {
        (await Read($$"""
            <!doctype html><style>
            #parent { font: italic bold 20px/1.5em monospace }
            #x { {{declaration}} }
            </style><div id=parent><div id=x>x</div></div>
            """, "read('x', 'font')")).Should().Be(expected);
    }

    [Test]
    public async Task HeadingsAreBoldAndSizedByTheirLevel()
    {
        // HTML §15.3.6, with the margin an author gives in em.
        (await Read("""
            <!doctype html><style>h1 { margin-top: 1em } section { font-size: 10px }</style>
            <h1 id=h1>1</h1><h2 id=h2>2</h2><h3 id=h3>3</h3><h4 id=h4>4</h4><h5 id=h5>5</h5><h6 id=h6>6</h6>
            <section><h1 id=nested>n</h1></section>
            """, """
            ['h1', 'h2', 'h3', 'h4', 'h5', 'h6', 'nested'].map(id => read(id, 'fontSize', 'fontWeight')).join(' || ') + ' || ' + read('h1', 'marginTop')
            """)).Should().Be("32px | 700 || 24px | 700 || 18.72px | 700 || 16px | 700 || 13.28px | 700 || 10.72px | 700 || 20px | 700 || 32px");
    }

    [TestCase("b", "fontWeight", "700")]
    [TestCase("strong", "fontWeight", "700")]
    [TestCase("cite", "fontStyle", "italic")]
    [TestCase("dfn", "fontStyle", "italic")]
    [TestCase("em", "fontStyle", "italic")]
    [TestCase("i", "fontStyle", "italic")]
    [TestCase("var", "fontStyle", "italic")]
    [TestCase("address", "fontStyle", "italic")]
    [TestCase("code", "fontFamily", "monospace")]
    [TestCase("kbd", "fontFamily", "monospace")]
    [TestCase("samp", "fontFamily", "monospace")]
    [TestCase("tt", "fontFamily", "monospace")]
    [TestCase("pre", "fontFamily", "monospace")]
    [TestCase("listing", "fontFamily", "monospace")]
    [TestCase("xmp", "fontFamily", "monospace")]
    [TestCase("big", "fontSize", "28.8px")]
    [TestCase("small", "fontSize", "20px")]
    [TestCase("sub", "fontSize", "20px")]
    [TestCase("sup", "fontSize", "20px")]
    [TestCase("sub", "lineHeight", "normal")]
    [TestCase("sup", "lineHeight", "normal")]
    [TestCase("span", "fontWeight", "400")]
    public async Task PhrasingElementsHaveTheirFonts(string element, string property, string expected)
    {
        (await Read($"<!doctype html><div style='font-size: 24px; line-height: 2'><{element} id=x>x</{element}></div>",
            $"read('x', '{property}')")).Should().Be(expected);
    }

    [Test]
    public async Task ATableHeaderAndAnOptionGroupAreBold()
    {
        (await Read("""
            <!doctype html><table><tr><th id=th>h</th><td id=td>d</td></tr></table>
            <select><optgroup id=group label=g><option>o</option></optgroup></select>
            """, "['th', 'td', 'group'].map(id => read(id, 'fontWeight')).join(' | ')")).Should().Be("700 | 400 | 700");
    }

    [TestCase("bolder", "1", "400")]
    [TestCase("bolder", "349", "400")]
    [TestCase("bolder", "350", "700")]
    [TestCase("bolder", "normal", "700")]
    [TestCase("bolder", "549", "700")]
    [TestCase("bolder", "550", "900")]
    [TestCase("bolder", "bold", "900")]
    [TestCase("bolder", "950", "950")]
    [TestCase("lighter", "50", "50")]
    [TestCase("lighter", "100", "100")]
    [TestCase("lighter", "549", "100")]
    [TestCase("lighter", "550", "400")]
    [TestCase("lighter", "749", "400")]
    [TestCase("lighter", "750", "700")]
    [TestCase("lighter", "1000", "700")]
    [TestCase("inherit", "bold", "700")]
    [TestCase("BOLD", "normal", "700")]
    [TestCase("150.25", "normal", "150.25")]
    [TestCase("calc(100 + 100)", "normal", "200")]
    [TestCase("calc(600 + 700)", "normal", "1000")]
    public async Task FontWeightComputesToANumber(string specified, string inherited, string expected)
    {
        // CSS Fonts 4 §2.2.1; the rows are those of the web-platform-test css/css-fonts/parsing/font-weight-computed.html.
        (await Read($"<!doctype html><div style='font-weight: {inherited}'><span id=x style='font-weight: {specified}'>x</span></div>",
            "read('x', 'fontWeight')")).Should().Be(expected);
    }

    [Test]
    public async Task ARelativeWeightIsInheritedAsTheNumberItComputedTo()
    {
        (await Read("""
            <!doctype html><b><span id=one>x</span><b><span id=two>x</span><b id=three>x</b></b></b>
            """, "['one', 'two', 'three'].map(id => read(id, 'fontWeight')).join(' | ')")).Should().Be("700 | 900 | 900");
    }

    [Test]
    public async Task TextSpacingAndTransformAreInheritedButNotByControls()
    {
        // CSS Text 4: all three are inherited, normal word spacing computes to zero. HTML §15.3.10 and §15.5.16 reset them on controls.
        (await Read("""
            <!doctype html><div id=plain>x</div>
            <div style="font-size: 20px; line-height: 2; letter-spacing: 0.1em; word-spacing: 1em; text-transform: uppercase">
            <span id=text style="font-size: 10px">x</span><input id=input><button id=button>b</button><select id=select></select>
            <textarea id=area></textarea></div>
            """, """
            ['plain', 'text', 'input', 'button', 'select', 'area'].map(id => read(id, 'letterSpacing', 'wordSpacing', 'textTransform', 'lineHeight')).join(' || ')
            """)).Should().Be("normal | 0px | none | normal || 2px | 20px | uppercase | 2 || "
                + string.Join(" || ", Enumerable.Repeat("normal | 0px | none | normal", 4)));
    }

    // CSS Cascade 5 §4.1: an invalid declaration is dropped, so the earlier one wins (CSS Text 4 §2.1, §8.1 and §8.2,
    // CSS Fonts 4 §2.2, §2.3 and §2.4).
    [TestCase("letterSpacing", "letter-spacing: 3px; letter-spacing: bogus", "3px")]
    [TestCase("letterSpacing", "letter-spacing: 3px; letter-spacing: 4", "3px")]
    [TestCase("wordSpacing", "word-spacing: 3px; word-spacing: auto", "3px")]
    [TestCase("wordSpacing", "word-spacing: 3px; word-spacing: 1px 2px", "3px")]
    [TestCase("textTransform", "text-transform: lowercase; text-transform: bogus", "lowercase")]
    [TestCase("textTransform", "text-transform: lowercase; text-transform: uppercase capitalize", "lowercase")]
    [TestCase("fontWeight", "font-weight: 300; font-weight: bogus", "300")]
    [TestCase("fontWeight", "font-weight: 300; font-weight: 1001", "300")]
    [TestCase("fontStyle", "font-style: italic; font-style: bogus", "italic")]
    [TestCase("fontStyle", "font-style: italic; font-style: oblique 91deg", "italic")]
    [TestCase("fontStyle", "font-style: italic; font-style: left", "italic")]
    [TestCase("fontStyle", "font-style: italic; font: right 12px serif", "italic")]
    [TestCase("fontStretch", "font-stretch: condensed; font-stretch: bogus", "condensed")]
    [TestCase("fontStretch", "font-stretch: condensed; font-stretch: -1%", "condensed")]
    public async Task AnInvalidDeclarationLeavesTheEarlierOne(string property, string declarations, string expected)
    {
        (await Read($"<!doctype html><style>#x {{ {declarations} }}</style><div id=x>x</div>", $"read('x', '{property}')"))
            .Should().Be(expected);
    }

    // Alone, it leaves the inherited value, and the initial one where no ancestor declares any. A value that is invalid
    // only once var() is substituted does the same (CSS Variables 1 §3.1).
    [TestCase("letterSpacing", "letter-spacing: bogus", "2px", "normal")]
    [TestCase("letterSpacing", "--v: 5; letter-spacing: var(--v)", "2px", "normal")]
    [TestCase("wordSpacing", "word-spacing: bogus", "4px", "0px")]
    [TestCase("wordSpacing", "--v: auto; word-spacing: var(--v)", "4px", "0px")]
    [TestCase("textTransform", "text-transform: bogus", "uppercase", "none")]
    [TestCase("textTransform", "--v: none full-width; text-transform: var(--v)", "uppercase", "none")]
    [TestCase("fontWeight", "font-weight: bogus", "300", "400")]
    [TestCase("fontWeight", "font-weight: 1001", "300", "400")]
    [TestCase("fontWeight", "--v: 0; font-weight: var(--v)", "300", "400")]
    [TestCase("fontStyle", "font-style: bogus", "italic", "normal")]
    [TestCase("fontStyle", "font-style: oblique 91deg", "italic", "normal")]
    [TestCase("fontStyle", "font-style: right", "italic", "normal")]
    [TestCase("fontStyle", "--v: left; font-style: var(--v)", "italic", "normal")]
    [TestCase("fontStyle", "--v: oblique 91deg; font-style: var(--v)", "italic", "normal")]
    [TestCase("fontStretch", "font-stretch: bogus", "expanded", "normal")]
    [TestCase("fontStretch", "--v: wider; font-stretch: var(--v)", "expanded", "normal")]
    public async Task AnInvalidDeclarationAloneLeavesTheInheritedOrInitialValue(string property, string declaration,
        string inherited, string initial)
    {
        (await Read($$"""
            <!doctype html><style>
            #parent { letter-spacing: 2px; word-spacing: 4px; text-transform: uppercase; font-weight: 300; font-style: italic;
                      font-stretch: expanded }
            #child, #alone { {{declaration}} }
            </style><div id=parent><div id=child>x</div></div><div id=alone>x</div>
            """, $"['child', 'alone'].map(id => read(id, '{property}')).join(' | ')")).Should().Be(inherited + " | " + initial);
    }

    [TestCase("letterSpacing", "letter-spacing: NORMAL", "normal")]
    [TestCase("letterSpacing", "letter-spacing: 0", "normal")]
    [TestCase("letterSpacing", "letter-spacing: 0.1em", "2px")]
    [TestCase("letterSpacing", "letter-spacing: -1px", "-1px")]
    [TestCase("letterSpacing", "letter-spacing: 10%", "10%")]
    [TestCase("letterSpacing", "letter-spacing: calc(1px - 3px)", "-2px")]
    [TestCase("letterSpacing", "--v: 3px; letter-spacing: var(--v)", "3px")]
    [TestCase("letterSpacing", "letter-spacing: initial", "normal")]
    [TestCase("wordSpacing", "word-spacing: normal", "0px")]
    [TestCase("wordSpacing", "word-spacing: 0", "0px")]
    [TestCase("wordSpacing", "word-spacing: 1em", "20px")]
    [TestCase("wordSpacing", "word-spacing: -2px", "-2px")]
    [TestCase("wordSpacing", "word-spacing: 5%", "5%")]
    [TestCase("wordSpacing", "word-spacing: max(1px, 0.5em)", "10px")]
    [TestCase("wordSpacing", "--v: 1em; word-spacing: var(--v)", "20px")]
    [TestCase("wordSpacing", "word-spacing: unset", "4px")]
    [TestCase("textTransform", "text-transform: none", "none")]
    [TestCase("textTransform", "text-transform: Capitalize", "capitalize")]
    [TestCase("textTransform", "text-transform: lowercase", "lowercase")]
    [TestCase("textTransform", "text-transform: full-width", "full-width")]
    [TestCase("textTransform", "text-transform: full-size-kana", "full-size-kana")]
    [TestCase("textTransform", "text-transform: uppercase full-width full-size-kana", "uppercase full-width full-size-kana")]
    [TestCase("textTransform", "text-transform: math-auto", "math-auto")]
    [TestCase("textTransform", "--v: lowercase full-width; text-transform: var(--v)", "lowercase full-width")]
    [TestCase("textTransform", "text-transform: inherit", "uppercase")]
    [TestCase("letterSpacing", "letter-spacing: -webkit-calc(1px)", "1px")]
    [TestCase("wordSpacing", "word-spacing: -moz-calc(1px + 1px)", "2px")]
    public async Task EveryValidTextValueIsAnswered(string property, string declaration, string expected)
    {
        (await Read($$"""
            <!doctype html><style>
            #parent { font-size: 20px; letter-spacing: 2px; word-spacing: 4px; text-transform: uppercase }
            #x { {{declaration}} }
            </style><div id=parent><div id=x>x</div></div>
            """, $"read('x', '{property}')")).Should().Be(expected);
    }

    [TestCase("fontWeight", "font-weight: 1", "1")]
    [TestCase("fontWeight", "font-weight: 1000", "1000")]
    [TestCase("fontWeight", "font-weight: NORMAL", "400")]
    [TestCase("fontWeight", "font-weight: bold", "700")]
    [TestCase("fontWeight", "font-weight: bolder", "400")]
    [TestCase("fontWeight", "font-weight: lighter", "100")]
    [TestCase("fontWeight", "font-weight: -webkit-calc(100 + 100)", "200")]
    [TestCase("fontWeight", "font-weight: -moz-calc(100 + 100)", "200")]
    [TestCase("fontWeight", "--v: 550; font-weight: var(--v)", "550")]
    [TestCase("fontStyle", "font-style: normal", "normal")]
    [TestCase("fontStyle", "font-style: Italic", "italic")]
    [TestCase("fontStyle", "font-style: oblique", "oblique")]
    [TestCase("fontStyle", "font-style: oblique 14deg", "oblique 14deg")]
    [TestCase("fontStyle", "font-style: OBLIQUE -90deg", "oblique -90deg")]
    [TestCase("fontStyle", "--v: Oblique 14deg; font-style: var(--v)", "oblique 14deg")]
    [TestCase("fontStyle", "font-style: initial", "normal")]
    [TestCase("fontStyle", "font-style: revert", "italic")]
    [TestCase("fontStretch", "font-stretch: normal", "normal")]
    [TestCase("fontStretch", "font-stretch: Condensed", "condensed")]
    [TestCase("fontStretch", "font-stretch: ultra-expanded", "ultra-expanded")]
    [TestCase("fontStretch", "font-stretch: 95%", "95%")]
    [TestCase("fontStretch", "--v: semi-condensed; font-stretch: var(--v)", "semi-condensed")]
    public async Task EveryValidFontValueIsAnswered(string property, string declaration, string expected)
    {
        (await Read($$"""
            <!doctype html><style>
            #parent { font-weight: 300; font-style: italic; font-stretch: expanded }
            #x { {{declaration}} }
            </style><div id=parent><div id=x>x</div></div>
            """, $"read('x', '{property}')")).Should().Be(expected);
    }

    [TestCase("<!doctype html>", "italic | 700 | 20px | 2")]
    [TestCase("", "normal | 400 | 16px | normal")]
    public async Task ATableInheritsNoFontInQuirksMode(string doctype, string expected)
    {
        // HTML §15.3.8, the rule for documents in quirks mode.
        (await Read(doctype + "<div style='font: italic bold 20px/2 serif'><table><tr><td id=x>x</td></tr></table></div>",
            "read('x', 'fontStyle', 'fontWeight', 'fontSize', 'lineHeight')")).Should().Be(expected);
    }

    [Test]
    public async Task ScriptReadsAndWritesTheShorthandThroughItsLonghands()
    {
        (await Read("<!doctype html><div id=x style='font: 14px Arial'>x</div>", """
            (() => {
                const element = document.getElementById('x'), style = element.style, seen = [];
                seen.push(style.fontSize, style.fontFamily, style.lineHeight, style.font);
                style.fontWeight = 'bold';
                seen.push(style.font, element.getAttribute('style'));
                style.font = 'nonsense';
                seen.push(style.font);
                style.font = 'italic 2em/1.2 serif';
                seen.push(style.fontWeight, style.font, getComputedStyle(element).fontSize);
                style.font = '';
                seen.push(style.length);
                return seen.join(' | ');
            })()
            """)).Should().Be("14px | Arial | normal | 14px Arial | bold 14px Arial | font: bold 14px Arial; | bold 14px Arial | "
                + "normal | italic 2em / 1.2 serif | 32px | 0");
    }
}
