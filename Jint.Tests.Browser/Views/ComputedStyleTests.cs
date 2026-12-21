using Jint.Browser.Runtime;
using Jint.Browser.Dom;
using Jint.Browser.Dom.Views;
using Jint.HtmlParser.Css.Model;

namespace Jint.Tests.Browser.Views;

// The test namespace sits under Jint.Tests.Browser, so the bare name Browser binds to that namespace rather
// than to the type. The alias belongs inside the namespace declaration, where it wins that lookup.
using Browser = global::Jint.Browser.Browser;

/// <summary>CSSOM resolved values over the native computed query, with the synthetic flat box policy.</summary>
public sealed class ComputedStyleTests
{
    [TestCase("@media all")]
    [TestCase("@layer theme")]
    [TestCase("@supports (display:block)")]
    public async Task UnsupportedNestedAtRulesDoNotBreakPageWideStyleReads(string prelude)
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<style>.card { color:green; " + prelude +
            " { color:red; & { display:none; } } display:block; } " +
            "#other { color:blue; } .hidden { display:none; }</style>" +
            "<p id=card class=card>card</p><p id=other>other</p>" +
            "<p id=plain>plain</p><p id=hidden class=hidden>hidden</p>");
        (await page.EvaluateAsync<string>("getComputedStyle(card).color")).Should().Be("rgb(0, 128, 0)");
        (await page.EvaluateAsync<string>("getComputedStyle(card).display")).Should().Be("block");
        (await page.EvaluateAsync<string>("getComputedStyle(other).color")).Should().Be("rgb(0, 0, 255)");
        (await page.EvaluateAsync<string>("getComputedStyle(plain).display")).Should().Be("block");
        (await page.EvaluateAsync<string>("card.innerText")).Should().Be("card");
        (await page.EvaluateAsync<string>("other.innerText")).Should().Be("other");
        (await page.EvaluateAsync<string>("plain.innerText")).Should().Be("plain");
        (await page.EvaluateAsync<string>("getComputedStyle(hidden).display")).Should().Be("none");
        (await page.EvaluateAsync<string>("document.body.innerText")).Should().NotContain("hidden");
        (await page.EvaluateAsync<string>("document.styleSheets[0].cssRules[0].cssRules[0].cssText"))
            .Should().Be(prelude + " { color:red; & { display:none; } }");
        (await page.EvaluateAsync<bool>("(() => { const rule = document.styleSheets[0].cssRules[0]; " +
            "return rule.cssRules === rule.rules && rule.cssRules === rule.cssRules && " +
            "Object.getPrototypeOf(rule.cssRules[0]) === CSSRule.prototype && " +
            "rule.cssRules[0].parentRule === rule; })()")).Should().BeTrue();
        page.Errors.Should().BeEmpty();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task InvalidDeclarationsCannotRevealHiddenTextOrChangeSyntheticGeometry(bool inline)
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        const string hidden = "display:none;display:bogus!important";
        const string invisible = "visibility:hidden;visibility:bogus!important";
        const string dimensions = "width:24px;width:bogus!important;height:12px;height:-1px;padding-left:3px;padding-left:auto;flex-shrink:0";
        var sheet = inline ? "" : $"<style>#hidden{{{hidden}}}#invisible{{{invisible}}}#sized{{{dimensions}}}</style>";
        await page.SetContentAsync(sheet +
            $"<div id=hidden style='{(inline ? hidden : "")}'>hidden text</div>" +
            $"<div id=invisible style='{(inline ? invisible : "")}'>invisible text</div>" +
            $"<div style='display:flex'><div id=sized style='{(inline ? dimensions : "")}'>sized text</div></div>");
        (await page.EvaluateAsync<string>("getComputedStyle(hidden).display")).Should().Be("none");
        (await page.EvaluateAsync<string>("getComputedStyle(invisible).visibility")).Should().Be("hidden");
        (await page.EvaluateAsync<int>("hidden.getClientRects().length")).Should().Be(0);
        (await page.EvaluateAsync<int>("invisible.getClientRects().length")).Should().Be(1, "a visibility: hidden box is still laid out");
        (await page.EvaluateAsync<string>("document.body.innerText")).Should().Be("sized text");
        // The valid width and padding win: a content-box item's border box is 24 + 3 wide, as in a browser, and the flat
        // model's resolved width is its box's (Layout/box-model.md), where a browser would answer the content's 24px.
        (await page.EvaluateAsync<string>("getComputedStyle(sized).width + '|' + getComputedStyle(sized).height + '|' + getComputedStyle(sized).paddingLeft"))
            .Should().Be("27px|16px|3px");
        (await page.EvaluateAsync<double>("sized.getBoundingClientRect().width")).Should().Be(27);
        await page.EvaluateAsync("sized.style.setProperty('width', 'bogus', 'important'); sized.style.paddingLeft='auto'");
        (await page.EvaluateAsync<double>("sized.getBoundingClientRect().width")).Should().Be(27);
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task InvalidHighSpecificityRulesDoNotOverrideValidStyles()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<style>.hidden{display:none;visibility:hidden;width:24px} #t{display:bogus!important;visibility:bogus!important;width:bogus!important}</style><div id=t class=hidden>text</div>");
        (await Read(page, "display")).Should().Be("none");
        (await Read(page, "visibility")).Should().Be("hidden");
        (await Read(page, "width")).Should().Be("24px");
        (await page.EvaluateAsync<string>("document.body.innerText")).Should().BeEmpty();
        (await page.EvaluateAsync<int>("t.getClientRects().length")).Should().Be(0);
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task VariablesDeferValidityAndInvalidSubstitutionUsesDefaultingInsteadOfEarlierDeclarations()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<div style='visibility:hidden;display:none'><div id=t style='--d:bogus;--v:bogus;display:none;display:var(--d);visibility:visible;visibility:var(--v);width:24px;width:var(--d);padding-left:3px;padding-left:var(--d)'>text</div></div>");
        (await Read(page, "display")).Should().Be("inline");
        (await Read(page, "visibility")).Should().Be("hidden");
        (await Read(page, "width")).Should().Be("auto");
        (await Read(page, "padding-left")).Should().Be("0px");
        (await page.EvaluateAsync<string>("getComputedStyle(t).getPropertyValue('--d')")).Should().Be("bogus");
        await page.EvaluateAsync("t.style.setProperty('--d', 'none'); t.style.setProperty('--v', 'visible')");
        (await Read(page, "display")).Should().Be("none");
        (await Read(page, "visibility")).Should().Be("visible");
        await page.EvaluateAsync("t.style.display='var(--missing, none)'");
        (await Read(page, "display")).Should().Be("none");
        await page.EvaluateAsync("t.style.display='var(--missing, bogus)'");
        (await Read(page, "display")).Should().Be("inline");
        await page.EvaluateAsync("t.style.display='none'; t.style.display='INITIAL'; t.style.visibility='UNSET'");
        (await Read(page, "display")).Should().Be("inline");
        (await Read(page, "visibility")).Should().Be("hidden");
        page.Errors.Should().BeEmpty();
    }

    /// <summary>Initial values for the interaction properties.</summary>
    private static readonly (string Property, string Initial)[] _resolved =
    [
        ("visibility", "visible"),
        ("display", "inline"),
        ("opacity", "1"),
        ("pointer-events", "auto"),
        ("overflow", "visible"),
        ("overflow-x", "visible"),
        ("overflow-y", "visible"),
        ("position", "static"),
    ];

    /// <summary>
    /// CSSOM §9: a color property's resolved value is its used color, serialized per CSS Color 4 §15.2 as
    /// legacy <c>rgb()</c>, or <c>rgba()</c> below full opacity; <c>currentcolor</c> is the element's color.
    /// </summary>
    [TestCase("color: red", "color", "rgb(255, 0, 0)")]
    [TestCase("color: #0f08", "color", "rgba(0, 255, 0, 0.533)")]
    [TestCase("color: #00ff0080", "color", "rgba(0, 255, 0, 0.5)")]
    [TestCase("color: hsl(240 100% 50% / 25%)", "color", "rgba(0, 0, 255, 0.25)")]
    [TestCase("color: RebeccaPurple", "color", "rgb(102, 51, 153)")]
    [TestCase("background-color: transparent", "background-color", "rgba(0, 0, 0, 0)")]
    [TestCase("color: lime; border-top-color: currentcolor", "border-top-color", "rgb(0, 255, 0)")]
    [TestCase("color: currentcolor", "color", "rgb(0, 0, 255)")]
    [TestCase("", "color", "rgb(0, 0, 255)")]
    [TestCase("color: CanvasText", "color", "CanvasText")]
    [TestCase("fill: url(#paint)", "fill", "url(#paint)")]
    public async Task ColorPropertiesResolveToSrgb(string declarations, string property, string expected)
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync($"<div style='color: blue'><p id=t style='{declarations}'>x</p></div>");

        (await page.EvaluateAsync<string>($"getComputedStyle(t).getPropertyValue('{property}')")).Should().Be(expected);
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task AStyleElementRuleAndAnInlineStyleBothReachTheComputedStyle()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync(
            """
            <style>
              .tinted { color: rgb(0, 128, 0) }
              #by-id { font-weight: bold }
            </style>
            <p id="by-id" class="tinted" style="text-align: center">text</p>
            """);

        var computed = "getComputedStyle(document.getElementById('by-id'))";

        (await page.EvaluateAsync<string>(computed + ".getPropertyValue('font-weight')")).Should().Be("bold");
        (await page.EvaluateAsync<string>("document.styleSheets[0].cssRules[1].style.fontWeight")).Should().Be("bold");
        (await page.EvaluateAsync<string>(computed + ".getPropertyValue('text-align')")).Should().Be("center");
        (await page.EvaluateAsync<string>(computed + ".color")).Should().Contain("0, 128, 0");
        (await page.EvaluateAsync<bool>(computed + " instanceof CSSStyleDeclaration")).Should().BeTrue();
    }

    /// <summary>Each of the eight non-geometric ones, where the cascade declares nothing at all.</summary>
    [Test]
    public async Task EveryResolvedPropertyAnswersItsInitialValueWhereNothingIsDeclared()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync("<span id='plain'>b</span>");

        foreach (var (property, initial) in _resolved)
        {
            (await page.EvaluateAsync<string>(
                "getComputedStyle(document.getElementById('plain')).getPropertyValue('" + property + "')"))
                .Should().Be(initial, "nothing declares {0}, so it resolves to CSS's initial value", property);
        }

        // And through the IDL attribute, which is the spelling every client actually uses.
        (await page.EvaluateAsync<string>("getComputedStyle(document.getElementById('plain')).visibility")).Should().Be("visible");
        (await page.EvaluateAsync<string>("getComputedStyle(document.getElementById('plain')).display")).Should().Be("inline");
        (await page.EvaluateAsync<string>("getComputedStyle(document.getElementById('plain')).pointerEvents")).Should().Be("auto");
    }

    /// <summary>A declaration always wins, which is what keeps the resolved value a fallback.</summary>
    [Test]
    public async Task ADeclaredValueBeatsTheResolvedOne()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync(
            """
            <style>
              #declared {
                visibility: hidden; display: block; opacity: 0.25; pointer-events: none;
                overflow: hidden; overflow-x: scroll; overflow-y: auto; position: absolute;
                width: 40px; height: 12px;
              }
            </style>
            <span id="declared">c</span>
            """);

        var expected = new (string Property, string Value)[]
        {
            ("visibility", "hidden"),
            ("display", "block"),
            ("opacity", "0.25"),
            ("pointer-events", "none"),
            ("overflow-x", "scroll"),
            ("overflow-y", "auto"),
            ("position", "absolute"),
            ("width", "40px"),
            ("height", "12px"),
        };

        foreach (var (property, value) in expected)
        {
            (await page.EvaluateAsync<string>(
                "getComputedStyle(document.getElementById('declared')).getPropertyValue('" + property + "')"))
                .Should().Be(value, "{0} is declared, so the cascade answers rather than the resolved value", property);
        }
    }

    /// <summary>
    /// <c>display: none</c> on an ancestor: the descendant is still <c>visible</c> and has no box.
    /// </summary>
    /// <remarks>
    /// CSS does not inherit <c>display</c>, so a browser answers the descendant's own computed
    /// <c>display</c> — <c>inline</c> for a <c>&lt;span&gt;</c> — and <c>visibility: visible</c>, because
    /// being out of the layout is not the same thing as being invisible. What it has none of is a box, and
    /// the resolved <c>width</c> of an element with no box is its computed value: <c>auto</c>. Playwright
    /// reads exactly this pair — <c>visibility</c> from the element and <c>display: none</c> from the
    /// ancestor walk — so answering a fabricated <c>1280px</c> here would make a hidden subtree clickable.
    /// </remarks>
    [Test]
    public async Task ADisplayNoneAncestorLeavesTheDescendantVisibleAndWithoutABox()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync(
            "<style>#gone { display: none }</style><div id='gone'><span id='inside'>d</span></div>");

        var inside = "getComputedStyle(document.getElementById('inside'))";

        (await page.EvaluateAsync<string>(inside + ".visibility")).Should().Be("visible");
        (await page.EvaluateAsync<string>(inside + ".display")).Should().Be("inline", "display is not inherited");
        (await page.EvaluateAsync<string>(inside + ".width")).Should().Be("auto", "an element with no box has no used width");
        (await page.EvaluateAsync<string>(inside + ".height")).Should().Be("auto");

        // The ancestor itself keeps its declaration, which is what a client's own walk reads.
        (await page.EvaluateAsync<string>("getComputedStyle(document.getElementById('gone')).display")).Should().Be("none");
    }

    /// <summary>
    /// <c>visibility</c> is inherited, so a hidden ancestor hides its subtree — and a descendant can escape.
    /// </summary>
    [Test]
    public async Task VisibilityIsInheritedAndADescendantCanDeclareItsWayBack()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync(
            """
            <style>
              #veiled { visibility: hidden }
              #shown { visibility: visible }
            </style>
            <div id="veiled"><span id="child">e</span><span id="shown">f</span></div>
            """);

        (await page.EvaluateAsync<string>("getComputedStyle(document.getElementById('veiled')).visibility")).Should().Be("hidden");
        (await page.EvaluateAsync<string>("getComputedStyle(document.getElementById('child')).visibility"))
            .Should().Be("hidden", "CSS inherits visibility, and the cascade answers before the resolved value does");
        (await page.EvaluateAsync<string>("getComputedStyle(document.getElementById('shown')).visibility"))
            .Should().Be("visible", "a descendant that declares visible comes back");
    }

    /// <summary>The geometry is the flat box model's, and it agrees with the box the same page reports.</summary>
    [Test]
    public async Task WidthAndHeightAreTheFlatBoxModelAndAgreeWithGetBoundingClientRect()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync("<div id='block'>a</div><div id='leaf'>b</div>");

        var leaf = "getComputedStyle(document.getElementById('leaf'))";

        (await page.EvaluateAsync<string>(leaf + ".width")).Should().Be("1280px", "every box is the viewport's width");
        (await page.EvaluateAsync<string>(leaf + ".height")).Should().Be("16px", "a leaf owns exactly one row");

        (await page.EvaluateAsync<bool>(
            """
            (() => {
              const el = document.getElementById('leaf');
              const rect = el.getBoundingClientRect();
              const style = getComputedStyle(el);
              return style.width === rect.width + 'px' && style.height === rect.height + 'px';
            })()
            """))
            .Should().BeTrue("a client that compares the two is told one story");

        // A container's box spans its subtree, so it is taller than one row.
        (await page.EvaluateAsync<string>("getComputedStyle(document.body).height"))
            .Should().Be("48px", "the body owns its own row and the two elements under it");

        // The native user-agent sheet supplies HTML block defaults.
        (await page.EvaluateAsync<string>("getComputedStyle(document.getElementById('block')).display")).Should().Be("block");
    }

    /// <summary>Supported longhands expose native initial values and enumeration.</summary>
    [Test]
    public async Task SupportedLonghandsAnswerInitialValuesAndAreEnumerated()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync("<span id='plain'>b</span>");

        var plain = "getComputedStyle(document.getElementById('plain'))";

        foreach (var (property, expected) in new[]
        {
            ("color", "rgb(0, 0, 0)"), ("font-size", "16px"), ("margin-top", "0px"),
            ("z-index", "auto"), ("background-color", "rgba(0, 0, 0, 0)"), ("cursor", "auto")
        })
        {
            (await page.EvaluateAsync<string>(plain + ".getPropertyValue('" + property + "')")).Should().Be(expected);
            (await page.EvaluateAsync<bool>("Array.from(" + plain + ").includes('" + property + "')")).Should().BeTrue();
        }
        (await page.EvaluateAsync<int>(plain + ".length")).Should().BeGreaterThan(6);

    }

    [TestCase("100%", "100%")]
    [TestCase("50%", "50%")]
    [TestCase("calc(100% - 10px)", "calc(100% - 10px)")]
    // CSS Values 4 §6: font- and viewport-relative lengths compute to px (#4615).
    [TestCase("2em", "32px")]
    [TestCase("2rem", "32px")]
    [TestCase("10vw", "128px")]
    [TestCase("10vh", "72px")]
    public async Task MinimumWidthKeepsComputedPercentages(string value, string expected)
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync($"<div id='t' style='min-width:{value}'>g</div>");
        (await Read(page, "min-width")).Should().Be(expected);
    }

    [Test]
    public async Task InvalidKeywordsUseInitialValuesAndUnusedFontMetricsDoNotDiscardVisibility()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        foreach (var (property, expected) in new[]
        {
            ("width", "1280px"), ("height", "16px"), ("margin-left", "auto"),
            ("min-width", "auto"), ("padding-left", "0px"), ("font-size", "16px")
        })
        {
            await page.SetContentAsync($"<div id='t' style='{property}:auto'>g</div>");
            (await Read(page, property)).Should().Be(expected);
        }
        await page.SetContentAsync("<div id='t' style='width:20ch;visibility:hidden;display:none'>g</div>");
        (await Read(page, "visibility")).Should().Be("hidden");
        (await page.EvaluateAsync<int>("document.getElementById('t').getClientRects().length")).Should().Be(0);
        // A missing box keeps the computed value, which needs no font metric: ch takes CSS Values 4's 0.5em fallback.
        await page.RunOnLoopAsync(engine =>
        {
            var runtime = PageRuntime.Find(engine)!;
            var element = DomDocumentReads.ById(runtime.Dom, runtime.Document!, "t")!;
            var style = CssCascade.Traversal.For(runtime.Document)!.Of(element);
            ResolvedStyle.ValueOf("width", style, element, runtime).Should().Be("160px");
            return true;
        });
    }

    [Test]
    public async Task UnresolvedInheritanceDoesNotReplaceNativeReadsAndStillResolvesOnDemand()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("""
            <style>
              :root { --extent: 10px; text-decoration: underline solid red }
              .outer { width: 10px }
              .inner { width: auto; --extent: 20px }
              #t { width: inherit; text-decoration: inherit; visibility: visible; color: blue }
            </style>
            <span class="outer"><span class="inner"><span id="t">target</span><span id="direct">direct</span></span></span>
            <span id="root-child" style="text-decoration:inherit">root child</span>
            """);
        await page.EvaluateAsync("document.documentElement.appendChild(document.getElementById('root-child'))");

        (await page.EvaluateAsync<string>(
            """
            (() => {
              const style = getComputedStyle(document.getElementById('t'));
              const color = style.color;
              return [
                style.visibility, style.width, style.textDecorationLine,
                style.getPropertyValue('text-decoration').includes('underline'),
                Array.from(style).includes('width'), style.cssText.includes('20px'),
                style.color === color
              ].join('|');
            })()
            """)).Should().Be("visible|1280px||false|true|false|true");
        (await page.EvaluateAsync<string>("getComputedStyle(document.querySelector('.outer')).width")).Should().Be("1280px");
        (await page.EvaluateAsync<string>("getComputedStyle(document.querySelector('.inner')).width")).Should().Be("1280px");
        (await page.EvaluateAsync<string>("getComputedStyle(document.getElementById('t')).cssText")).Should().BeEmpty();
        (await page.EvaluateAsync<string>("getComputedStyle(document.getElementById('root-child')).getPropertyValue('text-decoration')"))
            .Should().Be("underline solid red");
        await page.EvaluateAsync("document.getElementById('direct').style.minWidth = 'var(--extent)'");
        (await page.EvaluateAsync<string>("getComputedStyle(document.getElementById('direct')).minWidth")).Should().Be("20px");
        await page.EvaluateAsync("document.querySelector('.inner').style.setProperty('--extent', '30px')");
        (await page.EvaluateAsync<string>("getComputedStyle(document.getElementById('direct')).minWidth")).Should().Be("30px");
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// An <c>@media</c> rule in the cascade answers the same question <c>matchMedia</c> does.
    /// </summary>
    /// <remarks>
    /// Half of <see href="https://github.com/sebastienros/jint/issues/3707">#3707</see>: the cascade is
    /// evaluated against the page's own render device, so a dimension query in a style sheet and the same
    /// query through <c>matchMedia</c> read one viewport. Supported preference features use the same
    /// environment through <c>IRenderDevicePreferences</c>.
    /// </remarks>
    [TestCase(1280, "absolute")]
    [TestCase(400, "relative")]
    public async Task ADimensionMediaRuleInTheCascadeAgreesWithMatchMedia(int width, string expected)
    {
        await using var browser = new Browser(new global::Jint.Browser.BrowserOptions { Viewport = new global::Jint.Browser.Viewport(width, 720) });
        var page = await browser.NewPageAsync();

        await page.SetContentAsync(
            """
            <style>
              #t { position: relative }
              @media (min-width: 600px) { #t { position: absolute } }
            </style>
            <div id="t">g</div>
            """);

        (await Read(page, "position")).Should().Be(expected);

        (await page.EvaluateAsync<bool>("matchMedia('(min-width: 600px)').matches"))
            .Should().Be(expected == "absolute", "the page's own matchMedia reads the same viewport");

        page.Errors.Should().BeEmpty();
    }

    [TestCase("prefers-color-scheme", "dark", false)]
    [TestCase("prefers-color-scheme", "light", true)]
    [TestCase("prefers-reduced-motion", "reduce", false)]
    [TestCase("prefers-reduced-transparency", "reduce", false)]
    [TestCase("prefers-reduced-data", "reduce", false)]
    [TestCase("prefers-contrast", "more", false)]
    [TestCase("forced-colors", "active", false)]
    [TestCase("display-mode", "standalone", false)]
    [TestCase("hover", "none", false)]
    [TestCase("any-hover", "none", false)]
    [TestCase("pointer", "coarse", false)]
    [TestCase("any-pointer", "coarse", false)]
    public async Task PreferenceRulesReadThePagesDefaultsAndLiveEmulatedValues(string feature, string value, bool defaultMatch)
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(
            $$"""
            <style>
              #t { position: relative }
              @media ({{feature}}: {{value}}) { #t { position: absolute } }
            </style>
            <div id="t">text</div>
            """);
        var matches = $"matchMedia('({feature}: {value})').matches";

        (await Read(page, "position")).Should().Be(defaultMatch ? "absolute" : "relative");
        (await page.EvaluateAsync<bool>(matches)).Should().Be(defaultMatch);

        await page.RunOnLoopAsync(engine =>
        {
            var runtime = PageRuntime.Find(engine)!;
            runtime.SetMedia(runtime.Media with { Features = new Dictionary<string, string> { [feature] = value } });
            return 0;
        });

        (await Read(page, "position")).Should().Be("absolute");
        (await page.EvaluateAsync<bool>(matches)).Should().BeTrue();

        await page.RunOnLoopAsync(engine =>
        {
            var runtime = PageRuntime.Find(engine)!;
            runtime.SetMedia(runtime.Media with { Features = PageMediaEnvironment.Default.Features });
            return 0;
        });

        (await Read(page, "position")).Should().Be(defaultMatch ? "absolute" : "relative");
        (await page.EvaluateAsync<bool>(matches)).Should().Be(defaultMatch);
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task PreferenceCascadesStayLocalToTheirBrowsingContextAndObserveStylesheetWrites()
    {
        await using var browser = new Browser();
        await using var firstContext = await browser.NewContextAsync();
        await using var secondContext = await browser.NewContextAsync();
        var first = await firstContext.NewPageAsync();
        var second = await secondContext.NewPageAsync();
        const string content =
            """
            <style>
              #t { position: relative }
              @media (prefers-color-scheme: dark) { #t { position: absolute } }
            </style>
            <span id="t">text</span>
            """;
        await first.SetContentAsync(content);
        await second.SetContentAsync(content);
        await first.RunOnLoopAsync(engine =>
        {
            var runtime = PageRuntime.Find(engine)!;
            runtime.SetMedia(runtime.Media with
            {
                Features = new Dictionary<string, string> { ["prefers-color-scheme"] = "dark" }
            });
            return 0;
        });

        (await Read(first, "position")).Should().Be("absolute");
        (await Read(second, "position")).Should().Be("relative");

        await first.EvaluateAsync("document.styleSheets[0].cssRules[1].cssRules[0].style.position = 'fixed'");
        (await Read(first, "position")).Should().Be("fixed");
        (await Read(second, "position")).Should().Be("relative");
        first.Errors.Should().BeEmpty();
        second.Errors.Should().BeEmpty();
    }

    private static async Task<string> Read(global::Jint.Browser.Page page, string property)
        => await page.EvaluateAsync<string>(
            "getComputedStyle(document.getElementById('t')).getPropertyValue('" + property + "')")
           ?? "";

    [Test]
    public async Task TheComputedStyleRefusesEveryWrite()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync("<p id='p' style='color: rgb(1, 2, 3)'>text</p>");

        var refusal =
            """
            (member => {
              const style = getComputedStyle(document.getElementById('p'));
              try {
                if (member === 'setProperty') { style.setProperty('color', 'blue') }
                else if (member === 'removeProperty') { style.removeProperty('color') }
                else if (member === 'cssText') { style.cssText = 'color: blue' }
                else { style.color = 'blue' }
                return 'no throw';
              } catch (e) { return e.name }
            })
            """;

        foreach (var member in new[] { "setProperty", "removeProperty", "cssText", "color" })
        {
            (await page.EvaluateAsync<string>("(" + refusal + ")('" + member + "')"))
                .Should().Be("NoModificationAllowedError", "writing {0} on a computed style is refused", member);
        }

        // And the element's own style is untouched, which is the point of refusing rather than accepting a
        // write into a detached copy.
        (await page.EvaluateAsync<string>("document.getElementById('p').style.color")).Should().Contain("1, 2, 3");
    }

    [Test]
    public async Task TheInlineStyleIsStillWritable()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync("<p id='p'>text</p>");

        await page.EvaluateAsync("document.getElementById('p').style.setProperty('font-weight', 'bold')");

        (await page.EvaluateAsync<string>("document.getElementById('p').getAttribute('style')")).Should().Contain("font-weight");
        (await page.EvaluateAsync<string>("document.getElementById('p').style.fontWeight")).Should().Be("bold");
        (await page.EvaluateAsync<string>("getComputedStyle(document.getElementById('p')).getPropertyValue('font-weight')")).Should().Be("bold");
    }

    // https://github.com/sebastienros/jint/issues/4594: the ::before/::after cascade answers from the rules whose
    // subject is that pseudo-element, and inherits from the originating element.
    [Test]
    public async Task BeforeAndAfterPseudoElementsAnswerFromTheirOwnRules()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync("""
            <!doctype html>
            <style>
              #x::after { content: ""; display: block; transform: scaleX(0); opacity: .28; color: rgb(1, 2, 3) }
              #x::before { content: "b"; opacity: .5 }
            </style>
            <p id=x>x</p>
            """);

        (await page.EvaluateAsync<string>("""
            (() => {
              const el = document.getElementById('x');
              const a = getComputedStyle(el, '::after'), b = getComputedStyle(el, '::before');
              return [a.content, a.display, a.transform, a.opacity, a.color, b.opacity, b.content].join(' | ');
            })()
            """)).Should().Be("\"\" | block | matrix(0, 0, 0, 1, 0, 0) | 0.28 | rgb(1, 2, 3) | 0.5 | \"b\"");
        // The originating element itself is untouched by its pseudo-elements' rules.
        (await page.EvaluateAsync<string>("""
            (() => { const s = getComputedStyle(x); return [s.content, s.opacity, s.transform, s.color].join(' | '); })()
            """)).Should().Be("normal | 1 | none | rgb(0, 0, 0)");
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task NestedAndShadowHostPseudoElementRulesApply()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<style>.card { &::after { opacity: .25 } }</style><p id=n class=card>n</p><div id=h></div>");
        (await page.EvaluateAsync<string>("""
            (() => {
              const root = h.attachShadow({ mode: 'open' });
              root.innerHTML = '<style>:host::before { opacity: .75 }</style><span>s</span>';
              return getComputedStyle(n, '::after').opacity + ' | ' + getComputedStyle(h, '::before').opacity + ' | ' + getComputedStyle(h).opacity;
            })()
            """)).Should().Be("0.25 | 0.75 | 1");
        page.Errors.Should().BeEmpty();
    }

    // CSSOM §9: transform resolves to one matrix; a list that needs a box to resolve keeps its computed text.
    [TestCase("none", "none")]
    [TestCase("translate(10px, 20px) scale(2)", "matrix(2, 0, 0, 2, 10, 20)")]
    [TestCase("rotate(30deg)", "matrix(0.866025, 0.5, -0.5, 0.866025, 0, 0)")]
    [TestCase("translateZ(5px)", "matrix3d(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 5, 1)")]
    [TestCase("translateX(2em)", "matrix(1, 0, 0, 1, 32, 0)")]
    [TestCase("translateX(50%)", "translateX(50%)")]
    public async Task TransformResolvesToAMatrix(string declared, string expected)
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<div id=t style='transform: " + declared + "'>t</div>");
        (await page.EvaluateAsync<string>("getComputedStyle(t).transform")).Should().Be(expected);
    }

    [Test]
    public async Task PseudoElementsInheritFromTheOriginatingElementAndCascadeBySpecificity()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();

        await page.SetContentAsync("""
            <style>
              #p { opacity: .3; display: flex }
              #p::after { color: rgb(0, 128, 0) }
              p::after { color: rgb(255, 0, 0); display: inline }
              #p:before { content: "legacy" }
              #q, #q::before { opacity: .5 }
              #q::BEFORE { content: counter(n) }
            </style>
            <p id='p' style='color: rgb(9, 9, 9)'>text</p><p id='q'>q</p>
            """);

        // Inherited color reaches the pseudo-element; the element's non-inherited opacity does not.
        (await page.EvaluateAsync<string>("getComputedStyle(p, '::before').color + ' | ' + getComputedStyle(p, '::before').opacity"))
            .Should().Be("rgb(9, 9, 9) | 1");
        // An id beats a type selector; a flex originating element blockifies its pseudo-element's box.
        (await page.EvaluateAsync<string>("getComputedStyle(p, '::after').color + ' | ' + getComputedStyle(p, '::after').display"))
            .Should().Be("rgb(0, 128, 0) | block");
        // The legacy single-colon spelling is accepted on both sides; content: normal computes to none.
        (await page.EvaluateAsync<string>("getComputedStyle(p, ':before').content + ' | ' + getComputedStyle(p, '::after').content"))
            .Should().Be("\"legacy\" | none");
        // A selector list applies each branch to its own subject; names are ASCII case-insensitive.
        (await page.EvaluateAsync<string>("getComputedStyle(q).opacity + ' | ' + getComputedStyle(q, '::before').opacity + ' | ' + getComputedStyle(q, '::Before').content + ' | ' + getComputedStyle(q, '::after').opacity"))
            .Should().Be("0.5 | 0.5 | counter(n) | 1");
        // A pseudo-element string without a leading colon names no pseudo-element: the element answers.
        (await page.EvaluateAsync<string>("getComputedStyle(p, 'after').opacity + ' | ' + getComputedStyle(p, '').opacity + ' | ' + getComputedStyle(p, null).opacity"))
            .Should().Be("0.3 | 0.3 | 0.3");
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task GetComputedStyleNeedsAnElement()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();

        (await page.EvaluateAsync<string>(
            "(() => { try { getComputedStyle({}); return 'no throw' } catch (e) { return e.constructor.name } })()"))
            .Should().Be("TypeError");
    }
}
