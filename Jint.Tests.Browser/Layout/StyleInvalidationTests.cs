namespace Jint.Tests.Browser.Layout;

/// <summary>
/// Every input a computed style can observe still retires the shared traversal that <c>getComputedStyle</c> reads,
/// whatever the layout's own mutation revision does. Each row warms a traversal, changes one input and reads again
/// <b>in the same script turn</b>, so no task boundary, microtask checkpoint or fresh query can hide a stale answer.
/// </summary>
/// <remarks>
/// <para>
/// The traversal is reusable while the query's own inputs hold (the document's native mutation stamp, the sheets and
/// their revisions, inline declaration blocks, the resource stamp, the control-fact revision) and while its witness
/// holds (the browsing context, media, the focus, press and hover a rule names, the URL and the target). Nothing here
/// depends on a mutation scope having opened, which is the point: a row passes whether or not the scope retires it.
/// The input to witness table is in
/// <c>docs/design/layout-invalidation.md</c> ("The computed-style traversal"), and each of its rows is a group below.
/// </para>
/// </remarks>
public sealed class StyleInvalidationTests
{
    private const string One = "rgb(1, 1, 1)";
    private const string Two = "rgb(2, 2, 2)";

    // The base rule and one state rule, both for #t, are what every row reads.
    private static string Page(string body, string rules = "") =>
        $"<style>#t {{ color: {One} }} {rules}</style>{body}";

    public sealed record StyleCase(string Name, string Html, string Change, string Expected, string Setup = "")
    {
        public override string ToString() => Name;
    }

    private static TestCases<StyleCase> Structure => new()
    {
        new("first-child by removing a sibling", Page("<div><i id='s'></i><b id='t'></b></div>", "#t:first-child { color: rgb(2, 2, 2) }"),
            "document.getElementById('s').remove()", $"{One}|{Two}"),
        new("last-child by appending a sibling", Page("<div><b id='t'></b></div>", "#t:last-child { color: rgb(2, 2, 2) }"),
            "document.getElementById('t').after(document.createElement('i'))", $"{Two}|{One}"),
        new("empty by textContent", Page("<p id='t'>x</p>", "#t:empty { color: rgb(2, 2, 2) }"),
            "t.textContent = ''", $"{One}|{Two}"),
        new("not empty by appendChild", Page("<p id='t'></p>", "#t:not(:empty) { color: rgb(2, 2, 2) }"),
            "t.appendChild(document.createElement('i'))", $"{One}|{Two}"),
        new("not empty by a text node", Page("<p id='t'></p>", "#t:not(:empty) { color: rgb(2, 2, 2) }"),
            "t.appendChild(document.createTextNode('x'))", $"{One}|{Two}"),
        new("adjacent sibling", Page("<i id='a'></i><b id='t'></b>", ".on + #t { color: rgb(2, 2, 2) }"),
            "document.getElementById('a').className = 'on'", $"{One}|{Two}"),
        new("has() anchor", Page("<div><i id='a'></i><b id='t'></b></div>", "div:has(.on) > #t { color: rgb(2, 2, 2) }"),
            "document.getElementById('a').classList.add('on')", $"{One}|{Two}"),
        new("nth-child by insertBefore", Page("<div><i></i><b id='t'></b></div>", "#t:nth-child(2) { color: rgb(2, 2, 2) }"),
            "t.parentNode.insertBefore(document.createElement('i'), t)", $"{Two}|{One}"),
        new("descendant by moving the element", Page("<div id='box'></div><p><b id='t'></b></p>", "#box #t { color: rgb(2, 2, 2) }"),
            "document.getElementById('box').appendChild(t)", $"{One}|{Two}"),
        new("replaceChildren on the parent", Page("<div id='p'><i></i><b id='t'></b></div>", "#t:first-child { color: rgb(2, 2, 2) }"),
            "document.getElementById('p').replaceChildren(t)", $"{One}|{Two}"),
        new("innerHTML of an ancestor", Page("<div id='p' class='on'></div>", ".on #t { color: rgb(2, 2, 2) }"),
            "document.getElementById('p').innerHTML = '<b id=\"t\"></b>'", $"{One}|{Two}",
            "document.body.insertAdjacentHTML('beforeend', '<b id=\"t\"></b>')"),
    };

    private static TestCases<StyleCase> Attributes => new()
    {
        new("className", Page("<b id='t'></b>", "#t.on { color: rgb(2, 2, 2) }"), "t.className = 'on'", $"{One}|{Two}"),
        new("classList.toggle", Page("<b id='t'></b>", "#t.on { color: rgb(2, 2, 2) }"), "t.classList.toggle('on')", $"{One}|{Two}"),
        new("setAttribute", Page("<b id='t'></b>", "#t[data-x] { color: rgb(2, 2, 2) }"), "t.setAttribute('data-x', '')", $"{One}|{Two}"),
        new("dataset", Page("<b id='t'></b>", "#t[data-x=y] { color: rgb(2, 2, 2) }"), "t.dataset.x = 'y'", $"{One}|{Two}"),
        new("attributes.setNamedItem", Page("<b id='t'></b>", "#t[data-x] { color: rgb(2, 2, 2) }"),
            "const a = document.createAttribute('data-x'); t.attributes.setNamedItem(a)", $"{One}|{Two}"),
        new("toggleAttribute", Page("<b id='t'></b>", "#t[hidden] { color: rgb(2, 2, 2) }"), "t.toggleAttribute('hidden')", $"{One}|{Two}"),
        new("reflected ARIA", Page("<b id='t'></b>", "#t[aria-expanded=true] { color: rgb(2, 2, 2) }"), "t.ariaExpanded = 'true'", $"{One}|{Two}"),
        new("href makes :any-link match", Page("<a id='t'></a>", "#t:any-link { color: rgb(2, 2, 2) }"), "t.href = '/x'", $"{One}|{Two}"),
        new("removing href", Page("<a id='t' href='/x'></a>", "#t:link { color: rgb(2, 2, 2) }"), "t.removeAttribute('href')", $"{Two}|{One}"),
        new("lang", Page("<b id='t'></b>", "#t:lang(fr) { color: rgb(2, 2, 2) }"), "t.lang = 'fr'", $"{One}|{Two}"),
        new("lang of an ancestor", Page("<b id='t'></b>", "#t:lang(fr) { color: rgb(2, 2, 2) }"),
            "document.documentElement.lang = 'fr'", $"{One}|{Two}"),
        new("dir", Page("<b id='t'></b>", "#t:dir(rtl) { color: rgb(2, 2, 2) }"), "t.dir = 'rtl'", $"{One}|{Two}"),
        new("dir=auto follows an input's value", Page("<input id='t' dir='auto'>", "#t:dir(rtl) { color: rgb(2, 2, 2) }"),
            "t.value = '\\u05e9\\u05dc\\u05d5\\u05dd'", $"{One}|{Two}"),
        new("dir=auto follows the text", Page("<p id='t' dir='auto'>abc</p>", "#t:dir(rtl) { color: rgb(2, 2, 2) }"),
            "t.firstChild.data = '\\u05e9\\u05dc\\u05d5\\u05dd'", $"{One}|{Two}"),
    };

    private static TestCases<StyleCase> Inline => new()
    {
        new("style.color", Page("<b id='t'></b>"), "t.style.color = 'rgb(2, 2, 2)'", $"{One}|{Two}"),
        new("style.cssText", Page("<b id='t'></b>"), "t.style.cssText = 'color: rgb(2, 2, 2)'", $"{One}|{Two}"),
        new("style attribute", Page("<b id='t'></b>"), "t.setAttribute('style', 'color: rgb(2, 2, 2)')", $"{One}|{Two}"),
        new("setProperty important", Page("<b id='t' style='color: rgb(5, 5, 5)'></b>"),
            "t.style.setProperty('color', 'rgb(2, 2, 2)', 'important')", "rgb(5, 5, 5)|" + Two),
        new("removeProperty", Page("<b id='t' style='color: rgb(2, 2, 2)'></b>"), "t.style.removeProperty('color')", $"{Two}|{One}"),
        new("a second write to the same block", Page("<b id='t' style='color: rgb(5, 5, 5)'></b>"),
            "t.style.color = 'rgb(2, 2, 2)'", "rgb(5, 5, 5)|" + Two),
        new("custom property read through var()", Page("<b id='t'></b>", "#t { color: var(--c, rgb(1, 1, 1)) }"),
            "t.style.setProperty('--c', 'rgb(2, 2, 2)')", $"{One}|{Two}"),
        new("custom property on an ancestor", Page("<div id='p'><b id='t'></b></div>", "#t { color: var(--c, rgb(1, 1, 1)) }"),
            "document.getElementById('p').style.setProperty('--c', 'rgb(2, 2, 2)')", $"{One}|{Two}"),
        new("Animation.commitStyles", Page("<b id='t'></b>"),
            "const a = t.animate([{ color: 'rgb(2, 2, 2)' }, { color: 'rgb(2, 2, 2)' }], { duration: 1, fill: 'forwards' }); a.finish(); a.commitStyles()", $"{One}|{Two}"),
        new("inheritance from an ancestor", Page("<div id='p'><i id='t' style='color: inherit'></i></div>"),
            "document.getElementById('p').style.color = 'rgb(2, 2, 2)'", "rgb(0, 0, 0)|" + Two),
    };

    private static TestCases<StyleCase> Sheets => new()
    {
        new("insertRule", Page("<b id='t'></b>"), "document.styleSheets[0].insertRule('#t { color: rgb(2, 2, 2) }', 1)", $"{One}|{Two}"),
        new("deleteRule", Page("<b id='t'></b>", "#t { color: rgb(2, 2, 2) }"), "document.styleSheets[0].deleteRule(1)", $"{Two}|{One}"),
        new("rule.style.setProperty", Page("<b id='t'></b>"), "document.styleSheets[0].cssRules[0].style.setProperty('color', 'rgb(2, 2, 2)')", $"{One}|{Two}"),
        new("rule.style.cssText", Page("<b id='t'></b>"), "document.styleSheets[0].cssRules[0].style.cssText = 'color: rgb(2, 2, 2)'", $"{One}|{Two}"),
        new("rule.selectorText", Page("<b id='t'></b>", "#nothing { color: rgb(2, 2, 2) }"),
            "document.styleSheets[0].cssRules[1].selectorText = '#t'", $"{One}|{Two}"),
        new("sheet.disabled", "<style>#t { color: rgb(1, 1, 1) }</style><style>#t { color: rgb(2, 2, 2) }</style><b id='t'></b>",
            "document.styleSheets[1].disabled = true", $"{Two}|{One}"),
        new("sheet.media.mediaText", "<style>#t { color: rgb(1, 1, 1) }</style><style media='all'>#t { color: rgb(2, 2, 2) }</style><b id='t'></b>",
            "document.styleSheets[1].media.mediaText = 'not all'", $"{Two}|{One}"),
        new("style.media attribute", "<style>#t { color: rgb(1, 1, 1) }</style><style id='m' media='all'>#t { color: rgb(2, 2, 2) }</style><b id='t'></b>",
            "document.getElementById('m').media = 'not all'", $"{Two}|{One}"),
        new("style.textContent", "<style id='s'>#t { color: rgb(1, 1, 1) }</style><b id='t'></b>",
            "document.getElementById('s').textContent = '#t { color: rgb(2, 2, 2) }'", $"{One}|{Two}"),
        new("style text node", "<style id='s'>#t { color: rgb(1, 1, 1) }</style><b id='t'></b>",
            "document.getElementById('s').firstChild.data = '#t { color: rgb(2, 2, 2) }'", $"{One}|{Two}"),
        new("appending a style element", Page("<b id='t'></b>"),
            "document.head.appendChild(Object.assign(document.createElement('style'), { textContent: '#t { color: rgb(2, 2, 2) }' }))", $"{One}|{Two}"),
        new("removing a style element", "<style>#t { color: rgb(1, 1, 1) }</style><style id='s'>#t { color: rgb(2, 2, 2) }</style><b id='t'></b>",
            "document.getElementById('s').remove()", $"{Two}|{One}"),
        new("style.disabled", "<style>#t { color: rgb(1, 1, 1) }</style><style id='s'>#t { color: rgb(2, 2, 2) }</style><b id='t'></b>",
            "document.getElementById('s').disabled = true", $"{Two}|{One}"),
        new("@media rule edited in place", Page("<b id='t'></b>", "@media all { #t { color: rgb(2, 2, 2) } }"),
            "document.styleSheets[0].cssRules[1].cssRules[0].style.color = 'rgb(3, 3, 3)'", $"{Two}|rgb(3, 3, 3)"),
        new("@media condition edited", Page("<b id='t'></b>", "@media all { #t { color: rgb(2, 2, 2) } }"),
            "document.styleSheets[0].cssRules[1].media.mediaText = 'not all'", $"{Two}|{One}"),
        new("selected stylesheet set", "<style title='a'>#t { color: rgb(1, 1, 1) }</style><style title='b' disabled>#t { color: rgb(2, 2, 2) }</style><b id='t'></b>",
            "document.styleSheets[0].disabled = true; document.styleSheets[1].disabled = false", $"{One}|{Two}"),
    };

    private static TestCases<StyleCase> Controls => new()
    {
        new("checkbox.checked", Page("<input id='t' type='checkbox'>", "#t:checked { color: rgb(2, 2, 2) }"), "t.checked = true", $"{One}|{Two}"),
        new("checkbox click", Page("<input id='t' type='checkbox'>", "#t:checked { color: rgb(2, 2, 2) }"), "t.click()", $"{One}|{Two}"),
        new("checkbox.indeterminate", Page("<input id='t' type='checkbox'>", "#t:indeterminate { color: rgb(2, 2, 2) }"), "t.indeterminate = true", $"{One}|{Two}"),
        new("checkbox.defaultChecked", Page("<input id='t' type='checkbox'>", "#t:default { color: rgb(2, 2, 2) }"), "t.defaultChecked = true", $"{One}|{Two}"),
        new("radio group unchecks a sibling", Page("<input type='radio' name='g' id='t' checked><input type='radio' name='g' id='r2'>", "#t:checked { color: rgb(2, 2, 2) }"),
            "document.getElementById('r2').checked = true", $"{Two}|{One}"),
        new("option.selected", Page("<select><option id='t'>a</option><option id='o'>b</option></select>", "#t:checked { color: rgb(2, 2, 2) }"),
            "document.getElementById('o').selected = true", $"{Two}|{One}"),
        new("select.value", Page("<select><option id='t' value='x'>a</option><option value='y'>b</option></select>", "#t:checked { color: rgb(2, 2, 2) }"),
            "t.parentNode.value = 'y'", $"{Two}|{One}"),
        new("select.selectedIndex", Page("<select><option id='t' value='x'>a</option><option value='y'>b</option></select>", "#t:checked { color: rgb(2, 2, 2) }"),
            "t.parentNode.selectedIndex = 1", $"{Two}|{One}"),
        new("input.value and :placeholder-shown", Page("<input id='t' placeholder='p'>", "#t:placeholder-shown { color: rgb(2, 2, 2) }"),
            "t.value = 'x'", $"{Two}|{One}"),
        new("textarea.value and :placeholder-shown", Page("<textarea id='t' placeholder='p'></textarea>", "#t:placeholder-shown { color: rgb(2, 2, 2) }"),
            "t.value = 'x'", $"{Two}|{One}"),
        new("form.reset", Page("<form id='f'><input id='t' placeholder='p' value='x'></form>", "#t:placeholder-shown { color: rgb(2, 2, 2) }"),
            "read(); t.value = ''; read(); document.getElementById('f').reset()", $"{One}|{One}|{Two}|{One}"),
        new("required and :invalid", Page("<input id='t' required>", "#t:invalid { color: rgb(2, 2, 2) }"), "t.value = 'x'", $"{Two}|{One}"),
        new("required property", Page("<input id='t'>", "#t:required { color: rgb(2, 2, 2) }"), "t.required = true", $"{One}|{Two}"),
        new("a submission and :user-invalid", Page("<form id='f' onsubmit='return false'><input id='t' required></form>", "#t:user-invalid { color: rgb(2, 2, 2) }"),
            "document.getElementById('f').requestSubmit()", $"{One}|{Two}"),
        new("setCustomValidity", Page("<input id='t'>", "#t:invalid { color: rgb(2, 2, 2) }"), "t.setCustomValidity('no')", $"{One}|{Two}"),
        new("clearing custom validity", Page("<input id='t'>", "#t:invalid { color: rgb(2, 2, 2) }"),
            "read(); t.setCustomValidity('no'); read(); t.setCustomValidity('')", $"{One}|{One}|{Two}|{One}"),
        new("disabled property", Page("<button id='t'></button>", "#t:disabled { color: rgb(2, 2, 2) }"), "t.disabled = true", $"{One}|{Two}"),
        new("disabled fieldset", Page("<fieldset id='f'><input id='t'></fieldset>", "#t:disabled { color: rgb(2, 2, 2) }"),
            "document.getElementById('f').disabled = true", $"{One}|{Two}"),
        new("readOnly", Page("<input id='t'>", "#t:read-only { color: rgb(2, 2, 2) }"), "t.readOnly = true", $"{One}|{Two}"),
        new("contentEditable", Page("<div id='t'></div>", "#t:read-write { color: rgb(2, 2, 2) }"), "t.contentEditable = 'true'", $"{One}|{Two}"),
        new("designMode", Page("<div id='t'></div>", "#t:read-write { color: rgb(2, 2, 2) }"), "document.designMode = 'on'", $"{One}|{Two}"),
        new("number out of range", Page("<input id='t' type='number' min='1' max='3' value='2'>", "#t:out-of-range { color: rgb(2, 2, 2) }"),
            "t.value = '5'", $"{One}|{Two}"),
        new("typed value and :valid", Page("<input id='t' type='email'>", "#t:invalid { color: rgb(2, 2, 2) }"), "t.value = 'not an address'", $"{One}|{Two}"),
    };

    private static TestCases<StyleCase> Popovers => new()
    {
        new("showPopover and hidePopover", Page("<div id='t' popover></div>", "#t:popover-open { color: rgb(2, 2, 2) }"),
            "t.showPopover(); read(); t.hidePopover()", $"{One}|{Two}|{One}"),
        new("togglePopover", Page("<div id='t' popover></div>", "#t:popover-open { color: rgb(2, 2, 2) }"),
            "t.togglePopover()", $"{One}|{Two}"),
        new("a second auto popover closes the first", Page("<div id='t' popover></div><div id='u' popover></div>", "#t:popover-open { color: rgb(2, 2, 2) }"),
            "t.showPopover(); read(); document.getElementById('u').showPopover()", $"{One}|{Two}|{One}"),
        new("removing the popover attribute closes it", Page("<div id='t' popover></div>", "#t:popover-open { color: rgb(2, 2, 2) }"),
            "t.showPopover(); read(); t.removeAttribute('popover')", $"{One}|{Two}|{One}"),
        new("a removed popover is hidden", Page("<div id='t' popover></div>", "#t:popover-open { color: rgb(2, 2, 2) }"),
            "t.showPopover(); read(); t.remove(); document.body.appendChild(t)", $"{One}|{Two}|{One}"),
        new("details open", Page("<details id='t'><summary>s</summary></details>", "#t:open { color: rgb(2, 2, 2) }"), "t.open = true", $"{One}|{Two}"),
        new("details click on the summary", Page("<details id='t'><summary id='s'>s</summary></details>", "#t:open { color: rgb(2, 2, 2) }"),
            "document.getElementById('s').click()", $"{One}|{Two}"),
        new("dialog show and close", Page("<dialog id='t'></dialog>", "#t:open { color: rgb(2, 2, 2) }"), "t.show(); read(); t.close()", $"{One}|{Two}|{One}"),
    };

    private static TestCases<StyleCase> Focus => new()
    {
        new(":focus", Page("<input id='t'>", "#t:focus { color: rgb(2, 2, 2) }"), "t.focus(); read(); t.blur()", $"{One}|{Two}|{One}"),
        new(":focus-within", Page("<div id='t'><input id='i'></div>", "#t:focus-within { color: rgb(2, 2, 2) }"),
            "document.getElementById('i').focus(); read(); document.getElementById('i').blur()", $"{One}|{Two}|{One}"),
        new("focus moved by a dialog", Page("<input id='t'><dialog id='d'><input id='in'></dialog>", "#t:focus { color: rgb(2, 2, 2) }"),
            "t.focus(); read(); document.getElementById('d').show()", $"{One}|{Two}|{One}"),
        new(":focus-visible on a text field", Page("<input id='t'>", "#t:focus-visible { color: rgb(2, 2, 2) }"), "t.focus()", $"{One}|{Two}"),
        new("focus moving between elements", Page("<input id='t'><input id='u'>", "#t:focus { color: rgb(2, 2, 2) }"),
            "t.focus(); read(); document.getElementById('u').focus()", $"{One}|{Two}|{One}"),
    };

    private static string Script(string change) => $$"""
        (() => {
          const t = document.getElementById('t'), log = [];
          const read = () => { const c = getComputedStyle(document.getElementById('t')).color; log.push(c); return c; };
          read();
          {{change}};
          read();
          return log.join('|');
        })()
        """;

    [TestCaseSource(nameof(Structure))]
    [TestCaseSource(nameof(Attributes))]
    [TestCaseSource(nameof(Inline))]
    [TestCaseSource(nameof(Sheets))]
    [TestCaseSource(nameof(Controls))]
    [TestCaseSource(nameof(Popovers))]
    [TestCaseSource(nameof(Focus))]
    public async Task AStyleReadAfterTheChangeNeverAnswersForTheStateBefore(StyleCase row)
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(row.Html);
        if (row.Setup.Length != 0) await page.EvaluateAsync(row.Setup);

        (await page.EvaluateAsync<string>(Script(row.Change))).Should().Be(row.Expected, row.Name);
        page.Errors.Should().BeEmpty();
    }

    // A custom element's definition runs script that may change the very element being styled.
    [Test]
    public async Task AnUpgradeThatRestylesTheElementIsRead()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Page("<x-a id='t'></x-a>", "#t.on { color: rgb(2, 2, 2) }"));

        (await page.EvaluateAsync<string>("""
            (() => {
              const t = document.getElementById('t');
              const before = getComputedStyle(t).color;
              customElements.define('x-a', class extends HTMLElement { connectedCallback() { this.className = 'on'; } });
              return [before, t.className, getComputedStyle(t).color].join('|');
            })()
            """)).Should().Be($"{One}|on|{Two}");
        page.Errors.Should().BeEmpty();
    }

    // A reaction that reads style while the mutator that queued it is still running reads the state it has reached.
    [Test]
    public async Task AReactionReadsTheStateTheMutatorHasReached()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Page("<div id='h'></div>", "#h.on x-c { color: rgb(2, 2, 2) } x-c { color: rgb(1, 1, 1) }"));

        (await page.EvaluateAsync<string>("""
            (() => {
              const seen = [];
              customElements.define('x-c', class extends HTMLElement {
                connectedCallback() { seen.push(getComputedStyle(this).color); document.getElementById('h').className = 'on'; seen.push(getComputedStyle(this).color); }
              });
              const e = document.createElement('x-c');
              document.getElementById('h').appendChild(e);
              seen.push(getComputedStyle(e).color);
              return seen.join('|');
            })()
            """)).Should().Be($"{One}|{Two}|{Two}");
        page.Errors.Should().BeEmpty();
    }

    // :defined, :state() and the rest are not supported pseudo-classes, so a rule that names one is invalid and a style
    // can never observe what they would read. Supporting one makes a custom-element, ElementInternals, top-layer or
    // fullscreen state a style input: its writer then has to advance a witness the traversal reads (the native
    // mutation stamp or BrowserSelectorSemanticRevision), and this row is the reminder.
    [TestCase(":defined")]
    [TestCase(":state(x)")]
    [TestCase(":modal")]
    [TestCase(":fullscreen")]
    [TestCase(":local-link")]
    [TestCase(":target-within")]
    [TestCase(":picture-in-picture")]
    [TestCase(":playing")]
    [TestCase(":paused")]
    public async Task StatePseudoClassesNoStyleCanObserveAreStillUnsupported(string pseudo)
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Page("<b id='t'></b>", $"#t{pseudo} {{ color: rgb(2, 2, 2) }}"));

        (await page.EvaluateAsync<string>($$"""
            (() => {
              let error = 'none';
              try { document.querySelector('#t{{pseudo}}'); } catch (e) { error = e.name; }
              return [error, getComputedStyle(document.getElementById('t')).color].join('|');
            })()
            """)).Should().Be($"SyntaxError|{One}", pseudo);
    }

    // There is no top layer for dialogs, so :modal has nothing to read; showModal says so rather than half-working.
    [Test]
    public async Task ModalDialogsAreStillUnavailable()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Page("<dialog id='t'></dialog>"));
        (await page.EvaluateAsync<string>("""
            (() => { try { document.getElementById('t').showModal(); return 'shown'; } catch (e) { return e.name; } })()
            """)).Should().Be("NotSupportedError");
    }

    // :autofill is supported and never matches: the headless profile has no autofill store.
    [Test]
    public async Task AutofillNeverMatches()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Page("<input id='t'>", "#t:autofill { color: rgb(2, 2, 2) }"));
        (await page.EvaluateAsync<string>("""
            (() => { const t = document.getElementById('t'); t.focus(); t.value = 'x'; return getComputedStyle(t).color; })()
            """)).Should().Be(One);
    }

    // The URL fragment selects :target in a later task, so each read is its own turn.
    [Test]
    public async Task TheFragmentSelectsTheTarget()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Page("<div id='t'></div><i id='u'></i>", "#t:target { color: rgb(2, 2, 2) }"));
        const string Read = "getComputedStyle(document.getElementById('t')).color";

        (await page.EvaluateAsync<string>(Read)).Should().Be(One);
        await page.EvaluateAsync("location.hash = '#t'");
        await page.WaitForIdleAsync(TimeSpan.FromSeconds(5));
        (await page.EvaluateAsync<string>(Read)).Should().Be(Two);
        await page.EvaluateAsync("location.hash = '#u'");
        await page.WaitForIdleAsync(TimeSpan.FromSeconds(5));
        (await page.EvaluateAsync<string>(Read)).Should().Be(One);
        await page.EvaluateAsync("location.hash = '#t'");
        await page.WaitForIdleAsync(TimeSpan.FromSeconds(5));
        (await page.EvaluateAsync<string>(Read)).Should().Be(Two);
        page.Errors.Should().BeEmpty();
    }

    // Pointer state is a page input, not a mutator's write: hover and press are witnessed by the traversal itself.
    [Test]
    public async Task HoverAndFocusFromThePointerAreRead()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Page("<input id='t'><button id='b'>b</button>", "#t:hover { color: rgb(2, 2, 2) } #t:focus { background-color: rgb(3, 3, 3) }"));
        const string Read = "getComputedStyle(document.getElementById('t')).color";
        const string Background = "getComputedStyle(document.getElementById('t')).backgroundColor";

        (await page.EvaluateAsync<string>(Read)).Should().Be(One);
        (await page.HoverAsync("#t")).Should().BeTrue();
        (await page.EvaluateAsync<string>(Read)).Should().Be(Two);
        (await page.HoverAsync("#b")).Should().BeTrue();
        (await page.EvaluateAsync<string>(Read)).Should().Be(One);
        var unfocused = await page.EvaluateAsync<string>(Background);
        (await page.ClickAsync("#t")).Should().BeTrue();
        (await page.EvaluateAsync<string>(Background)).Should().Be("rgb(3, 3, 3)").And.NotBe(unfocused);
        (await page.ClickAsync("#b")).Should().BeTrue();
        (await page.EvaluateAsync<string>(Background)).Should().Be(unfocused);
        page.Errors.Should().BeEmpty();
    }

    // Media and the viewport are the traversal's own witness.
    [Test]
    public async Task MediaAndViewportChangesAreRead()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Page("<div id='t'></div>", "@media (min-width: 2000px) { #t { color: rgb(2, 2, 2) } } @media (prefers-color-scheme: dark) { #t { color: rgb(3, 3, 3) } }"));
        const string Read = "getComputedStyle(document.getElementById('t')).color";
        const string Width = "getComputedStyle(document.getElementById('t')).width";

        (await page.EvaluateAsync<string>(Read)).Should().Be(One);
        (await page.EvaluateAsync<string>(Width)).Should().Be("1280px");
        await page.SetViewportAsync(new global::Jint.Browser.Viewport(2400, 800, 1));
        (await page.EvaluateAsync<string>(Read)).Should().Be(Two);
        (await page.EvaluateAsync<string>(Width)).Should().Be("2400px");
        await page.SetViewportAsync(new global::Jint.Browser.Viewport(1280, 720, 1));
        (await page.EvaluateAsync<string>(Read)).Should().Be(One);
        await page.EmulateMediaAsync(new global::Jint.Browser.MediaEmulation { ColorScheme = "dark" });
        (await page.EvaluateAsync<string>(Read)).Should().Be("rgb(3, 3, 3)");
        page.Errors.Should().BeEmpty();
    }

    // The displayed document is part of the witness: a navigation never answers from the previous document's styles.
    [Test]
    public async Task ANewDocumentIsNotStyledByTheOldOne()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Page("<b id='t'></b>", "#t { color: rgb(2, 2, 2) }"));
        const string Read = "getComputedStyle(document.getElementById('t')).color";

        (await page.EvaluateAsync<string>(Read)).Should().Be(Two);
        await page.SetContentAsync(Page("<b id='t'></b>"));
        (await page.EvaluateAsync<string>(Read)).Should().Be(One);
        page.Errors.Should().BeEmpty();
    }

    // A frame's document is its own traversal: the parent's scopes neither retire it nor leave it stale.
    [Test]
    public async Task AFrameIsStyledByItsOwnDocument()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<iframe id='f' srcdoc=\"<style>#t { color: rgb(1, 1, 1) } #t.on { color: rgb(2, 2, 2) }</style><b id='t'></b>\"></iframe>");
        await page.WaitForIdleAsync(TimeSpan.FromSeconds(5));

        (await page.EvaluateAsync<string>("""
            (() => {
              const doc = document.getElementById('f').contentDocument, t = doc.getElementById('t');
              const log = [doc.defaultView.getComputedStyle(t).color];
              document.createElement('div');
              log.push(doc.defaultView.getComputedStyle(t).color);
              t.className = 'on';
              log.push(doc.defaultView.getComputedStyle(t).color);
              document.body.className = 'parent';
              log.push(doc.defaultView.getComputedStyle(t).color);
              return log.join('|');
            })()
            """)).Should().Be($"{One}|{One}|{Two}|{Two}");
        page.Errors.Should().BeEmpty();
    }

    // The resolved width and height come from the synthetic boxes the read context measures, which a traversal retained
    // across a scope that changed nothing keeps: they still follow every change that moves a box.
    [Test]
    public async Task ResolvedWidthAndHeightFollowTheChangesBetweenReads()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<style>.gone { display: none } .narrow { width: 200px }</style><div id='t'>t</div>");

        (await page.EvaluateAsync<string>("""
            (() => {
              const t = document.getElementById('t'), log = [];
              const read = () => { const s = getComputedStyle(t); log.push(s.width + 'x' + s.height); };
              read();
              document.createElement('div'); document.createTextNode('x'); document.createComment('x');
              read();
              t.className = 'narrow';
              read();
              document.createElement('div');
              t.appendChild(document.createElement('p'));
              read();
              t.className = 'gone';
              read();
              t.className = '';
              read();
              return log.join('|');
            })()
            """)).Should().Be("1280px x16px|1280px x16px|200px x16px|200px x32px|auto xauto|1280px x32px".Replace(" ", ""));
        page.Errors.Should().BeEmpty();
    }

    // The layout's own reads share the traversal, so geometry follows the same changes.
    [Test]
    public async Task GeometryAndComputedStyleAgreeAfterEveryChange()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<style>.gone { display: none }</style><div id='t'>t</div>");

        (await page.EvaluateAsync<string>("""
            (() => {
              const t = document.getElementById('t'), log = [];
              const read = () => log.push(getComputedStyle(t).display + ':' + t.getBoundingClientRect().height);
              read();
              document.createElement('div');
              read();
              t.className = 'gone';
              read();
              document.createComment('x');
              read();
              t.className = '';
              read();
              return log.join('|');
            })()
            """)).Should().Be("block:16|block:16|none:0|none:0|block:16");
        page.Errors.Should().BeEmpty();
    }
}
