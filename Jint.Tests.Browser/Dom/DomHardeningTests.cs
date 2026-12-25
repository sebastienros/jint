namespace Jint.Tests.Browser.Dom;

/// <summary>
/// Browser-level hardening tests for DOM Range extraction/cloning, deep <c>cloneNode(true)</c>/<c>isEqualNode</c>,
/// and multi-ampersand CSS Nesting DAG invalidation/layout through a real <see cref="Page"/>.
/// </summary>
public sealed class DomHardeningTests
{
    /// <summary>
    /// DOM §5.4: <c>Range.cloneContents()</c> and <c>Range.extractContents()</c> spanning two deeply nested
    /// branches must complete without overflowing the stack. The time it takes is not asserted, so the script gets the
    /// wedge ceiling: the default task budget also counts the garbage collections of the tests that run beside this one.
    /// </summary>
    [Test]
    public async Task RangeBetweenDeeplyNestedBranchesIsClonedAndExtracted()
    {
        await using var browser = new Jint.Browser.Browser(new Jint.Browser.BrowserOptions { MaxTaskDuration = TestBudgets.WedgeCeiling });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<!doctype html><div id='root'></div>");

        var result = await page.EvaluateAsync<string>("""
            (() => {
                const depth = 3000;
                const root = document.getElementById('root');
                let left = document.createElement('div');
                let right = document.createElement('div');
                root.append(left, right);
                for (let i = 0; i < depth; i++) {
                    const l = document.createElement('span');
                    const r = document.createElement('span');
                    left.appendChild(l);
                    right.appendChild(r);
                    left = l;
                    right = r;
                }
                left.textContent = 'start-leaf';
                right.textContent = 'end-leaf';

                const range = document.createRange();
                range.setStart(left.firstChild, 6);
                range.setEnd(right.firstChild, 3);

                const cloned = range.cloneContents();
                const clonedText = cloned.textContent;
                const extracted = range.extractContents();
                const extractedText = extracted.textContent;
                const remainingText = root.textContent;
                return `${clonedText}|${extractedText}|${remainingText}`;
            })()
            """);

        result.Should().Be("leafend|leafend|start--leaf");
    }

    /// <summary>
    /// DOM §4.2.2 / §4.4: <c>Node.cloneNode(true)</c> and <c>Node.isEqualNode</c> through the JavaScript DOM
    /// bindings (including <c>DomRealm.RecordSubtree</c> and custom-element upgrade traversal) must handle
    /// deeply nested elements, templates, and clonable shadow roots without stack overflow.
    /// </summary>
    [Test]
    public async Task DeeplyNestedElementsTemplatesAndShadowRootsCloneAndCompareInScript()
    {
        await using var browser = new Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<!doctype html><div id='root'></div>");

        var result = await page.EvaluateAsync<string>("""
            (() => {
                const root = document.createElement('div');
                let current = root;
                for (let i = 0; i < 4000; i++) {
                    const next = document.createElement('div');
                    next.setAttribute('data-i', 'x');
                    current.appendChild(next);
                    current = next;
                }
                const clone = root.cloneNode(true);
                const eqBefore = root.isEqualNode(clone);
                current.setAttribute('data-i', 'y');
                const eqAfter = root.isEqualNode(clone);

                const hostRoot = document.createElement('div');
                let cursor = hostRoot;
                for (let i = 0; i < 1000; i++) {
                    const shadow = cursor.attachShadow({ mode: 'open', clonable: true });
                    const tpl = document.createElement('template');
                    shadow.appendChild(tpl);
                    const nextHost = document.createElement('section');
                    tpl.content.appendChild(nextHost);
                    cursor = nextHost;
                }
                const hostClone = hostRoot.cloneNode(true);
                return `${eqBefore}|${eqAfter}|${hostClone.shadowRoot !== null}`;
            })()
            """);

        result.Should().Be("true|false|true");
    }

    /// <summary>
    /// CSS Nesting §4: a stylesheet with repeated <c>&amp; b, &amp;</c> nesting at depth 40 forms a shared
    /// selector DAG with <c>2^40</c> paths; <c>getComputedStyle</c> and <c>getBoundingClientRect</c> must
    /// build the page's rule plan and compute layout in linear time.
    /// </summary>
    [Test]
    public async Task PageStyleAndLayoutHandleDeeplyNestedMultiAmpersandCssDag()
    {
        var css = new System.Text.StringBuilder();
        css.Append(".a { ");
        for (var i = 0; i < 40; i++)
        {
            css.Append("& b, & { ");
        }

        css.Append("width: 144px; color: rgb(1, 2, 3); &:hover { width: 200px; }");
        for (var i = 0; i < 40; i++)
        {
            css.Append(" }");
        }

        css.Append(" }");

        await using var browser = new Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync($"<!doctype html><style>{css}</style><div id='t' class='a'><b></b></div>");

        var measured = await page.EvaluateAsync<string>("""
            (() => {
                const el = document.getElementById('t');
                const cs = getComputedStyle(el);
                const rect = el.getBoundingClientRect();
                el.setAttribute('data-mutated', '1');
                const rect2 = el.getBoundingClientRect();
                return `${cs.width}|${cs.color}|${rect.width}|${rect2.width}`;
            })()
            """);

        measured.Should().Be("144px|rgb(1, 2, 3)|144|144");
    }
}
