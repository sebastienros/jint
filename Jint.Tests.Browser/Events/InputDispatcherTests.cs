using Jint.Browser.Events;

namespace Jint.Tests.Browser.Events;

using Browser = global::Jint.Browser.Browser;

/// <summary>
/// Editing without a layout: typing into a text control, the <c>beforeinput</c> / <c>input</c> / <c>change</c>
/// events each edit fires, and the two keys that are not edits at all — <kbd>Enter</kbd>'s implicit submission
/// and <kbd>Tab</kbd>'s focus traversal.
/// </summary>
/// <remarks>
/// These drive <c>InputDispatcher</c> directly, which is the surface CDP's <c>Input.dispatchKeyEvent</c> maps
/// onto (campaign item C4). What C4 adds above it is coordinates and the protocol's own modifier bookkeeping.
/// </remarks>
public sealed class InputDispatcherTests
{
    [TestCase("button type=button", "Enter", "keydown,click,keyup")]
    [TestCase("button type=button", " ", "keydown,keypress,keyup,click")]
    [TestCase("input type=button", "Enter", "keydown,click,keyup")]
    [TestCase("input type=button", " ", "keydown,keypress,keyup,click")]
    public async Task FocusedButtonsActivateThroughTrustedKeyboardDefaults(string tag, string key, string order)
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<" + tag + " id=target>Activate</" + tag.Split(' ')[0] + ">");
        await page.EvaluateAsync("""
            window.events=[];
            for(const type of ['keydown','keypress','keyup','click','mousedown','mouseup'])
                target.addEventListener(type,e=>events.push({type:e.type,trusted:e.isTrusted,detail:e.detail}));
            """);

        await page.PressAsync("Tab");
        (await page.EvaluateAsync<bool>("document.activeElement===target")).Should().BeTrue();
        await page.EvaluateAsync("events=[];");
        await page.PressAsync(key);

        (await page.EvaluateAsync<string>("events.map(e=>e.type).join(',')")).Should().Be(order);
        (await page.EvaluateAsync<bool>("events.every(e=>e.trusted) && events.find(e=>e.type==='click').detail===0"))
            .Should().BeTrue();
    }

    // https://github.com/sebastienros/jint/issues/4597 — Space presses a checkbox or radio button, and both
    // keys press a summary; Enter on a checkbox is not a toggle.
    [TestCase("<input type=checkbox id=target checked>", " ", "target.checked", false, "keydown,keypress,keyup,click,input,change")]
    [TestCase("<input type=checkbox id=target checked>", "Enter", "target.checked", true, "keydown,keyup")]
    [TestCase("<input type=radio name=r id=target>", " ", "target.checked", true, "keydown,keypress,keyup,click,input,change")]
    [TestCase("<input type=radio name=r id=target>", "Enter", "target.checked", false, "keydown,keyup")]
    [TestCase("<details id=d><summary id=target>S</summary>x</details>", "Enter", "d.open", true, "keydown,click,keyup")]
    [TestCase("<details id=d><summary id=target>S</summary>x</details>", " ", "d.open", true, "keydown,keypress,keyup,click")]
    [TestCase("<details id=d open><summary id=target>S</summary>x</details>", "Enter", "d.open", false, "keydown,click,keyup")]
    [TestCase("<details id=d open><summary>S</summary><summary id=target>T</summary>x</details>", "Enter", "d.open", true, "keydown,keyup")]
    [TestCase("<summary id=target>S</summary>", "Enter", "true", true, "keydown,keyup")]
    [TestCase("<a id=target href=#x>L</a>", "Enter", "location.hash === '#x'", true, "keydown,click,keyup")]
    [TestCase("<a id=target href=#x>L</a>", " ", "location.hash === '#x'", false, "keydown,keypress,keyup")]
    [TestCase("<a id=target href=#x contenteditable>L</a>", "Enter", "location.hash === '#x'", false, "keydown,keyup")]
    [TestCase("<a id=target tabindex=0>L</a>", "Enter", "true", true, "keydown,keyup")]
    [TestCase("<img usemap=#m><map name=m><area id=target href=#x></map>", "Enter", "location.hash === '#x'", true, "keydown,click,keyup")]
    public async Task FocusedElementsActivateFromTheKeyboard(string markup, string key, string state, bool expected, string order)
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(markup);
        await page.EvaluateAsync("""
            window.events=[];
            for(const type of ['keydown','keypress','keyup','click','input','change'])
                target.addEventListener(type,e=>events.push(e.type));
            target.focus();
            """);

        await page.PressAsync(key);

        (await page.EvaluateAsync<bool>(state)).Should().Be(expected);
        (await page.EvaluateAsync<string>("events.join(',')")).Should().Be(order);
    }

    [Test]
    public async Task SpaceDoesNotToggleACheckboxDisabledBetweenPressAndRelease()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<input type=checkbox id=target checked>");
        await page.EvaluateAsync("window.clicks=0;target.onclick=()=>clicks++;target.focus();");
        await page.RunOnLoopAsync(engine =>
        {
            InputDispatcher.DispatchKey(Jint.Browser.Runtime.PageRuntime.Find(engine)!, KeyOptions.For(" "), KeyInputKind.KeyDown);
            return true;
        });
        await page.EvaluateAsync("target.disabled=true");
        await page.RunOnLoopAsync(engine =>
        {
            InputDispatcher.DispatchKey(Jint.Browser.Runtime.PageRuntime.Find(engine)!, KeyOptions.For(" "), KeyInputKind.KeyUp);
            return true;
        });

        (await page.EvaluateAsync<int>("clicks")).Should().Be(0);
        (await page.EvaluateAsync<bool>("target.checked")).Should().BeTrue();
    }

    [TestCase("Enter", "keydown")]
    [TestCase("Enter", "click")]
    [TestCase(" ", "keydown")]
    [TestCase(" ", "keypress")]
    [TestCase(" ", "keyup")]
    [TestCase(" ", "click")]
    public async Task CancelingButtonKeyboardDefaultsPreventsSubmission(string key, string canceledEvent)
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<form><button id=target name='submit.Save' value=Save>Save</button></form>");
        await page.EvaluateAsync("""
            window.submits=0;window.clicks=0;
            document.addEventListener('submit',e=>{submits++;e.preventDefault();});
            target.addEventListener('click',()=>clicks++);
            """ + "target.addEventListener('" + canceledEvent + "',e=>e.preventDefault());");
        await page.PressAsync("Tab");

        await page.PressAsync(key);

        (await page.EvaluateAsync<int>("submits")).Should().Be(0);
        (await page.EvaluateAsync<int>("clicks")).Should().Be(canceledEvent == "click" ? 1 : 0);
    }

    [TestCase("target.blur();target.focus()")]
    [TestCase("other.focus()")]
    [TestCase("target.remove()")]
    [TestCase("target.disabled=true")]
    public async Task SpaceDoesNotActivateAButtonThatLostItsPendingPress(string change)
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<button id=target type=button>Save</button><button id=other>Other</button>");
        await page.EvaluateAsync("window.clicks=0;document.addEventListener('click',()=>clicks++);");
        await page.PressAsync("Tab");
        await page.RunOnLoopAsync(engine =>
        {
            InputDispatcher.DispatchKey(Jint.Browser.Runtime.PageRuntime.Find(engine)!, KeyOptions.For(" "), KeyInputKind.KeyDown);
            return true;
        });
        (await page.EvaluateAsync<int>("clicks")).Should().Be(0);
        await page.EvaluateAsync(change);
        await page.RunOnLoopAsync(engine =>
        {
            InputDispatcher.DispatchKey(Jint.Browser.Runtime.PageRuntime.Find(engine)!, KeyOptions.For(" "), KeyInputKind.KeyUp);
            return true;
        });
        (await page.EvaluateAsync<int>("clicks")).Should().Be(0);
    }

    [Test]
    public async Task SpaceReleaseRequiresAPressAndDoesNotActivateTwiceAfterRepeating()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<button id=target type=button>Save</button>");
        await page.EvaluateAsync("window.clicks=0;target.onclick=()=>clicks++;");
        await page.PressAsync("Tab");
        await page.RunOnLoopAsync(engine =>
        {
            var runtime = Jint.Browser.Runtime.PageRuntime.Find(engine)!;
            InputDispatcher.DispatchKey(runtime, KeyOptions.For(" "), KeyInputKind.KeyUp);
            InputDispatcher.DispatchKey(runtime, KeyOptions.For(" "), KeyInputKind.Char);
            return true;
        });
        (await page.EvaluateAsync<int>("clicks")).Should().Be(0);
        await page.RunOnLoopAsync(engine =>
        {
            var runtime = Jint.Browser.Runtime.PageRuntime.Find(engine)!;
            InputDispatcher.DispatchKey(runtime, KeyOptions.For(" "), KeyInputKind.RawKeyDown);
            InputDispatcher.DispatchKey(runtime, KeyOptions.For(" ") with { Repeat = true }, KeyInputKind.RawKeyDown);
            return true;
        });
        (await page.EvaluateAsync<int>("clicks")).Should().Be(0);
        await page.RunOnLoopAsync(engine =>
        {
            var runtime = Jint.Browser.Runtime.PageRuntime.Find(engine)!;
            InputDispatcher.DispatchKey(runtime, KeyOptions.For(" "), KeyInputKind.KeyUp);
            InputDispatcher.DispatchKey(runtime, KeyOptions.For(" "), KeyInputKind.KeyUp);
            return true;
        });
        (await page.EvaluateAsync<int>("clicks")).Should().Be(1);
    }

    [Test]
    public async Task TypingIntoAFocusedInputProducesTheValueOneCharacterAtATime()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(
            """
            <input id='t' type='text'>
            <script>
              window.log = [];
              const t = document.getElementById('t');
              t.focus();
              for (const type of ['keydown', 'keypress', 'beforeinput', 'input', 'keyup']) {
                t.addEventListener(type, e =>
                  window.log.push(type + (e.inputType ? ':' + e.inputType + ':' + e.data : e.key ? ':' + e.key : '')));
              }
            </script>
            """);

        await BrowserTestAccess.TypeAsync(page, "hi");

        (await page.EvaluateAsync<string>("document.getElementById('t').value")).Should().Be("hi");
        (await page.EvaluateAsync<string>("window.log.join('|')")).Should().Be(
            "keydown:h|keypress:h|beforeinput:insertText:h|input:insertText:h|keyup:h|" +
            "keydown:i|keypress:i|beforeinput:insertText:i|input:insertText:i|keyup:i");
    }

    [Test]
    public async Task TheEditingKeysMoveTheCaretAndSpliceTheValue()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<input id='t' type='text' value='abcdef'><script>document.getElementById('t').focus();</script>");

        // The caret starts at the beginning; End takes it to the far side, Backspace removes the character
        // before it, Home and ArrowRight put it back inside, Delete removes the one after.
        await BrowserTestAccess.DispatchKeyAsync(page, "End");
        await BrowserTestAccess.DispatchKeyAsync(page, "Backspace");
        (await page.EvaluateAsync<string>("document.getElementById('t').value")).Should().Be("abcde");

        await BrowserTestAccess.DispatchKeyAsync(page, "Home");
        await BrowserTestAccess.DispatchKeyAsync(page, "ArrowRight");
        await BrowserTestAccess.DispatchKeyAsync(page, "Delete");
        (await page.EvaluateAsync<string>("document.getElementById('t').value")).Should().Be("acde");

        await BrowserTestAccess.DispatchKeyAsync(page, "ArrowLeft");
        await BrowserTestAccess.TypeAsync(page, "X");
        (await page.EvaluateAsync<string>("document.getElementById('t').value")).Should().Be("Xacde");

        // A Backspace at the start of the value is not an edit and fires nothing.
        (await page.EvaluateAsync<string>(
            """
            (() => {
              window.edits = 0;
              document.getElementById('t').addEventListener('input', () => window.edits++);
              return 'ready';
            })()
            """)).Should().Be("ready");

        await BrowserTestAccess.DispatchKeyAsync(page, "Home");
        await BrowserTestAccess.DispatchKeyAsync(page, "Backspace");
        (await page.EvaluateAsync<string>("[document.getElementById('t').value, window.edits].join(',')")).Should().Be("Xacde,0");
    }

    [Test]
    public async Task TypingReplacesTheSelectionAndTheSelectionApiDrivesIt()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(
            """
            <input id='t' type='text' value='hello world'>
            <script>
              const t = document.getElementById('t');
              t.focus();
              t.setSelectionRange(0, 5);
            </script>
            """);

        await BrowserTestAccess.TypeAsync(page, "bye");

        (await page.EvaluateAsync<string>(
            "(() => { const t = document.getElementById('t'); return [t.value, t.selectionStart, t.selectionEnd].join('|'); })()"))
            .Should().Be("bye world|3|3");

        // select() takes the whole value, and Backspace on a selection deletes it rather than one character.
        await page.EvaluateAsync("document.getElementById('t').select()");
        await BrowserTestAccess.DispatchKeyAsync(page, "Backspace");
        (await page.EvaluateAsync<string>("document.getElementById('t').value")).Should().Be("");
    }

    /// <summary>
    /// https://w3c.github.io/input-events/#event-type-beforeinput — cancelable, so a listener can refuse the
    /// edit outright.
    /// </summary>
    [Test]
    public async Task CancellingBeforeinputRefusesTheEdit()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(
            """
            <input id='t' type='text' value='keep'>
            <script>
              window.log = [];
              const t = document.getElementById('t');
              t.focus();
              t.setSelectionRange(4, 4);
              t.addEventListener('beforeinput', e => { window.log.push('beforeinput:' + e.inputType); e.preventDefault(); });
              t.addEventListener('input', () => window.log.push('input'));
            </script>
            """);

        await BrowserTestAccess.TypeAsync(page, "x");
        await BrowserTestAccess.DispatchKeyAsync(page, "Backspace");

        (await page.EvaluateAsync<string>("[document.getElementById('t').value, window.log.join('|')].join(',')"))
            .Should().Be("keep,beforeinput:insertText|beforeinput:deleteContentBackward");
    }

    [Test]
    public async Task CancellingKeydownStopsTheDefaultActionAndKeyupStillFires()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(
            """
            <input id='t' type='text' value='keep'>
            <script>
              window.log = [];
              const t = document.getElementById('t');
              t.focus();
              t.setSelectionRange(4, 4);
              t.addEventListener('keydown', e => { window.log.push('keydown'); e.preventDefault(); });
              t.addEventListener('keypress', () => window.log.push('keypress'));
              t.addEventListener('input', () => window.log.push('input'));
              t.addEventListener('keyup', () => window.log.push('keyup'));
            </script>
            """);

        await BrowserTestAccess.TypeAsync(page, "x");

        (await page.EvaluateAsync<string>("[document.getElementById('t').value, window.log.join('|')].join(',')"))
            .Should().Be("keep,keydown|keyup");
    }

    /// <summary>
    /// <c>change</c> fires when a control the user edited loses focus, and only then —
    /// https://html.spec.whatwg.org/multipage/interaction.html#focus-update-steps.
    /// </summary>
    [Test]
    public async Task ChangeFiresOnBlurOnlyWhenTheValueWasEdited()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(
            """
            <input id='a'><input id='b'>
            <script>
              window.log = [];
              document.addEventListener('change', e => window.log.push('change:' + e.target.id));
              document.getElementById('a').focus();
            </script>
            """);

        await BrowserTestAccess.TypeAsync(page, "hi");
        await page.EvaluateAsync("document.getElementById('b').focus()");
        (await page.EvaluateAsync<string>("window.log.join('|')")).Should().Be("change:a");

        // Focusing and leaving without typing fires nothing more.
        await page.EvaluateAsync("document.getElementById('a').focus(); document.getElementById('b').focus();");
        (await page.EvaluateAsync<string>("window.log.join('|')")).Should().Be("change:a");
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#implicit-submission —
    /// <kbd>Enter</kbd> in a single-line control submits its form through the default button when there is one.
    /// </summary>
    [Test]
    public async Task EnterSubmitsThroughTheDefaultButton()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(
            """
            <form id='f' action='/go'>
              <input id='q' type='search'>
              <button id='b' type='submit'>Search</button>
            </form>
            <script>
              window.log = [];
              document.getElementById('f').addEventListener('submit', e => {
                window.log.push('submit:' + (e.submitter ? e.submitter.id : 'null'));
                e.preventDefault();
              });
              document.getElementById('q').focus();
            </script>
            """);

        await BrowserTestAccess.DispatchKeyAsync(page, "Enter");
        (await page.EvaluateAsync<string>("window.log.join('|')")).Should().Be("submit:b");
    }

    /// <summary>
    /// With no submit button, HTML submits from the form itself only when exactly one field blocks implicit
    /// submission — which is what makes <kbd>Enter</kbd> submit a one-field search form and do nothing in a
    /// two-field login form.
    /// </summary>
    [Test]
    public async Task EnterSubmitsAOneFieldFormAndDoesNothingInATwoFieldOne()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(
            """
            <form id='one' action='/a'><input id='q' type='search'></form>
            <form id='two' action='/b'><input id='u' type='text'><input id='p' type='password'></form>
            <script>
              window.log = [];
              for (const id of ['one', 'two']) {
                document.getElementById(id).addEventListener('submit', e => {
                  window.log.push('submit:' + e.target.id + ':' + (e.submitter ? e.submitter.id : 'null'));
                  e.preventDefault();
                });
              }
            </script>
            """);

        await page.EvaluateAsync("document.getElementById('q').focus()");
        await BrowserTestAccess.DispatchKeyAsync(page, "Enter");

        await page.EvaluateAsync("document.getElementById('u').focus()");
        await BrowserTestAccess.DispatchKeyAsync(page, "Enter");

        (await page.EvaluateAsync<string>("window.log.join('|')")).Should().Be("submit:one:null");
    }

    [Test]
    public async Task EnterInsertsALineBreakInATextarea()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(
            """
            <form><textarea id='t'>ab</textarea></form>
            <script>
              window.log = [];
              const t = document.getElementById('t');
              t.focus();
              t.setSelectionRange(2, 2);
              t.addEventListener('input', e => window.log.push(e.inputType));
            </script>
            """);

        await BrowserTestAccess.DispatchKeyAsync(page, "Enter");
        await BrowserTestAccess.TypeAsync(page, "c");

        (await page.EvaluateAsync<string>("[JSON.stringify(document.getElementById('t').value), window.log.join('|')].join(',')"))
            .Should().Be("\"ab\\nc\",insertLineBreak|insertText");
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/interaction.html#sequential-focus-navigation — tree order, with
    /// a positive <c>tabindex</c> ahead of everything else and a negative one out of the sequence entirely.
    /// </summary>
    [Test]
    public async Task TabMovesFocusInSequentialOrderAndShiftTabMovesBack()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(
            """
            <input id='a'>
            <div id='skipped'>text</div>
            <input id='out' tabindex='-1'>
            <input id='b'>
            <button id='c'>go</button>
            <script>document.getElementById('a').focus();</script>
            """);

        await BrowserTestAccess.DispatchKeyAsync(page, "Tab");
        (await page.EvaluateAsync<string>("document.activeElement.id")).Should().Be("b");

        await BrowserTestAccess.DispatchKeyAsync(page, "Tab");
        (await page.EvaluateAsync<string>("document.activeElement.id")).Should().Be("c");

        // Past the last element focus leaves the document, as Chromium hands it to its own controls, and
        // only the next Tab wraps round (#4618).
        await BrowserTestAccess.DispatchKeyAsync(page, "Tab");
        (await page.EvaluateAsync<string>("document.activeElement.localName")).Should().Be("body");

        await BrowserTestAccess.DispatchKeyAsync(page, "Tab");
        (await page.EvaluateAsync<string>("document.activeElement.id")).Should().Be("a");

        await BrowserTestAccess.DispatchKeyAsync(page, "Tab", EventModifiers.Shift);
        (await page.EvaluateAsync<string>("document.activeElement.localName")).Should().Be("body");

        await BrowserTestAccess.DispatchKeyAsync(page, "Tab", EventModifiers.Shift);
        (await page.EvaluateAsync<string>("document.activeElement.id")).Should().Be("c");
    }

    // https://github.com/sebastienros/jint/issues/4618 — the issue's repro: controls that are not being
    // rendered (display: none on an ancestor, visibility: hidden on the element) are skipped like `hidden`
    // and `disabled` ones, and focus leaves the document after the last control before it wraps. The
    // expected order is chrome-headless-shell's.
    [Test]
    public async Task TabSkipsControlsThatAreNotRenderedAndLeavesTheDocumentBeforeWrapping()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(
            """
            <!doctype html>
            <style>.hide { display: none } .vh { visibility: hidden }</style>
            <details open id=d><summary>Type</summary>
              <div class=hide><button id=close>Close</button></div>
              <label><input type=checkbox id=first> First</label>
            </details>
            <details open id=d2><summary>Topic</summary>
              <button id=close2 class=vh>Close</button>
              <button id=close3 hidden>Close</button>
              <button id=close4 disabled>Close</button>
              <label><input type=checkbox id=second> Second</label>
            </details>
            """);
        await page.EvaluateAsync("document.querySelector('#d summary').focus()");

        var order = new List<string>();
        for (var i = 0; i < 6; i++)
        {
            await page.PressAsync("Tab");
            order.Add(await page.EvaluateAsync<string>("document.activeElement.id || document.activeElement.localName") ?? "");
        }

        string.Join(" -> ", order).Should().Be("first -> summary -> second -> body -> summary -> first");
    }

    [Test]
    public async Task AClosedDetailsKeepsItsContentOutOfTheTabOrderAndFromAClient()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<details id=d><summary id=s>s</summary><p><input id=inside></details><button id=after>x</button>");

        (await OrderAsync()).Should().Be("s,after,body");
        (await page.FillAsync("#inside", "x")).Should().BeFalse();
        (await page.TypeAsync("#inside", "x")).Should().BeFalse();

        await page.EvaluateAsync("d.open = true");
        (await OrderAsync()).Should().Be("s,inside,after,body");
        (await page.FillAsync("#inside", "x")).Should().BeTrue();
        (await page.EvaluateAsync<string>("inside.value")).Should().Be("x");

        async Task<string> OrderAsync()
        {
            var order = new List<string>();
            do
            {
                await page.PressAsync("Tab");
                order.Add(await page.EvaluateAsync<string>("document.activeElement.id || document.activeElement.localName") ?? "");
            } while (order[^1] != "body" && order.Count < 5);

            return string.Join(",", order);
        }
    }

    // Focus rests on an element that Tab does not reach, so its place in the tree decides and not one in the order (the "DOM"
    // selection mechanism of https://html.spec.whatwg.org/multipage/interaction.html#sequential-focus-navigation).
    [TestCase("<details open id=d><summary id=s>s</summary><input id=at></details>", "at.focus(); d.open = false", "s", "after")]
    [TestCase("<button id=s>s</button><button id=at>x</button>", "at.focus(); at.style.display = 'none'", "s", "after")]
    [TestCase("<div id=at tabindex=-1><button id=inside>x</button></div>", "at.focus()", "first", "inside")]
    [TestCase("<div id=at tabindex=-1><button id=inside>x</button></div>", "at.focus(); inside.disabled = true", "first", "after")]
    [TestCase("<button id=at>x</button><button id=late tabindex=5>x</button>", "at.focus(); at.hidden = true", "first", "late")]
    [TestCase("<iframe srcdoc='<button>x</button>'></iframe>", "frames[0].document.querySelector('button').focus()", "first", "after")]
    [TestCase("<iframe tabindex=-1 srcdoc='<button>x</button>'></iframe>", "frames[0].document.querySelector('button').focus()", "first", "after")]
    [TestCase("<div><template shadowrootmode=open><button id=at>x</button></template></div>",
        "document.querySelector('div').shadowRoot.getElementById('at').focus()", "first", "after")]
    [TestCase("<div id=host tabindex=0><template shadowrootmode=open><button id=at>x</button></template></div>",
        "host.shadowRoot.getElementById('at').focus()", "host", "after")]
    [TestCase("<div id=host tabindex=0></div><script>host.attachShadow({ mode: 'open' }).innerHTML = '<iframe srcdoc=\"<button>x</button>\"></iframe>'</script>",
        "host.shadowRoot.querySelector('iframe').contentDocument.querySelector('button').focus()", "host", "after")]
    public async Task TabGoesOnFromThePlaceOfAFocusedElementThatIsNotInTheOrder(string markup, string focus, string before, string after)
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        foreach (var (modifiers, expected) in new[] { (global::Jint.Browser.KeyModifiers.None, after), (global::Jint.Browser.KeyModifiers.Shift, before) })
        {
            await page.SetContentAsync($"<button id=first>x</button>{markup}<button id=after>x</button><button id=last>x</button>");
            await page.EvaluateAsync($"(() => {{ {focus} }})()");
            await page.PressAsync("Tab", modifiers);
            (await page.EvaluateAsync<string>("document.activeElement.id")).Should().Be(expected, modifiers.ToString());
        }
    }

    // The element that has the focus after keydown is the one that loses it, not the one that the key went to.
    [TestCase(global::Jint.Browser.KeyModifiers.None, "last")]
    [TestCase(global::Jint.Browser.KeyModifiers.Shift, "first")]
    public async Task TabLeavesThePageFromTheEndThatAListenerMovedTheFocusTo(global::Jint.Browser.KeyModifiers modifiers, string end)
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<body id=body><button id=first>x</button><button id=middle>x</button><button id=last>x</button>");
        await page.EvaluateAsync($"(() => {{ middle.onkeydown = () => {end}.focus(); middle.focus(); }})()");
        await page.PressAsync("Tab", modifiers);
        (await page.EvaluateAsync<string>("document.activeElement.id")).Should().Be("body");
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/interaction.html#attr-tabindex: a navigable container takes the focus without a
    /// <c>tabindex</c>, and a <c>frame</c> is one.
    /// </summary>
    [Test]
    public async Task TheFramesOfAFramesetTakeTheFocus()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<frameset cols='50%,50%'><frame id=left><frame id=right></frameset>");
        (await page.EvaluateAsync<string>("right.focus(), document.activeElement.id")).Should().Be("right");
        await page.PressAsync("Tab", global::Jint.Browser.KeyModifiers.Shift);
        (await page.EvaluateAsync<string>("document.activeElement.id")).Should().Be("left");
        await page.PressAsync("Tab");
        (await page.EvaluateAsync<string>("document.activeElement.id")).Should().Be("right");
    }

    [Test]
    public async Task ShiftTabSkipsControlsThatAreNotRendered()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(
            """
            <button id=a>a</button>
            <div style="display: none"><span><button id=gone>gone</button></span></div>
            <button id=vh style="visibility: collapse">vh</button>
            <button id=b>b</button>
            <script>b.focus();</script>
            """);

        await page.PressAsync("Tab", global::Jint.Browser.KeyModifiers.Shift);
        (await page.EvaluateAsync<string>("document.activeElement.id")).Should().Be("a");
        await page.PressAsync("Tab", global::Jint.Browser.KeyModifiers.Shift);
        (await page.EvaluateAsync<string>("document.activeElement.localName")).Should().Be("body");
        await page.PressAsync("Tab", global::Jint.Browser.KeyModifiers.Shift);
        (await page.EvaluateAsync<string>("document.activeElement.id")).Should().Be("b");
    }

    // A `visibility: visible` descendant escapes a hidden ancestor, and `display: contents` delegates the
    // element's rendering to its children rather than removing it — both stay in the sequence.
    [Test]
    public async Task VisibleDescendantsOfHiddenAncestorsAndDisplayContentsStayFocusable()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(
            """
            <div style="visibility: hidden">
              <button id=hidden>hidden</button>
              <button id=visible style="visibility: visible">visible</button>
            </div>
            <button id=contents style="display: contents">contents</button>
            """);

        var order = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            await page.PressAsync("Tab");
            order.Add(await page.EvaluateAsync<string>("document.activeElement.id || document.activeElement.localName") ?? "");
        }

        string.Join(",", order).Should().Be("visible,contents,body");
    }

    // https://github.com/sebastienros/jint/issues/4618 — focus() on an element that is not being rendered
    // does nothing: no event, no change of activeElement, and the element that had focus keeps it.
    [TestCase("<div style='display:none'><button id=target>x</button></div>")]
    [TestCase("<div class=hide><div><input id=target></div></div>")]
    [TestCase("<button id=target class=vh>x</button>")]
    [TestCase("<div class=vh><a id=target href=#>x</a></div>")]
    [TestCase("<button id=target style='display:none'>x</button>")]
    [TestCase("<div style='display:none'><div id=target tabindex=0>x</div></div>")]
    // What a closed details holds beside its summary is hidden with content-visibility, and that takes no focus:
    // https://html.spec.whatwg.org/multipage/rendering.html#the-details-and-summary-elements.
    [TestCase("<details><button id=target>x</button></details>")]
    [TestCase("<details><summary>s</summary><div><input id=target></div></details>")]
    [TestCase("<details><summary>s</summary><summary id=target tabindex=0>not the summary</summary></details>")]
    [TestCase("<details open><details><a id=target href=#>x</a></details></details>")]
    public async Task FocusDoesNothingOnAnElementThatIsNotRendered(string markup)
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(
            "<style>.hide { display: none } .vh { visibility: hidden }</style><input id=keeper>" + markup);
        await page.EvaluateAsync("""
            keeper.focus();
            window.events = [];
            for (const type of ['focus', 'focusin', 'blur', 'focusout'])
                document.addEventListener(type, e => events.push(type + ':' + e.target.id), true);
            target.focus();
            """);

        (await page.EvaluateAsync<string>("document.activeElement.id")).Should().Be("keeper");
        (await page.EvaluateAsync<string>("events.join(',')")).Should().BeEmpty();
        (await page.EvaluateAsync<bool>("target.matches(':focus')")).Should().BeFalse();
    }

    // The flat tree decides, not the DOM tree: a light-DOM child of a shadow host renders where its slot
    // does, and not at all when no slot takes it. CSS Display §2.8 makes `display: contents` on a form
    // control compute to `none`, and `hidden=until-found` hides its content without display: none.
    [TestCase("<div id=host><button id=target slot=s>x</button></div>",
        "host.attachShadow({mode:'open'}).innerHTML = \"<div style='display:none'><slot name=s></slot></div>\"")]
    [TestCase("<div id=host><button id=target>x</button></div>",
        "host.attachShadow({mode:'open'}).innerHTML = '<span>no slot</span>'")]
    [TestCase("<input id=target style='display: contents'>", "")]
    [TestCase("<div hidden=until-found><button id=target>x</button></div>", "")]
    [TestCase("<details><div id=host><button id=target>x</button></div></details>",
        "host.attachShadow({mode:'open'}).innerHTML = '<slot></slot>'")]
    public async Task FocusFollowsTheFlatTreeAndTheDisplayRules(string markup, string setup)
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<input id=keeper>" + markup);
        await page.EvaluateAsync(setup + "; keeper.focus(); target.focus();");

        (await page.EvaluateAsync<string>("document.activeElement.id")).Should().Be("keeper");
    }

    [TestCase("<div id=host><button id=target>x</button></div>",
        "host.attachShadow({mode:'open'}).innerHTML = '<div><slot></slot></div>'")]
    [TestCase("<style>[hidden] { display: block }</style><div hidden><button id=target>x</button></div>", "")]
    [TestCase("<button id=target style='display: contents'>x</button>", "")]
    [TestCase("<details><summary><button id=target>x</button></summary></details>", "")]
    [TestCase("<details id=d><button id=target>x</button></details>", "d.open = true")]
    public async Task FocusReachesRenderedControlsTheDomTreeAloneWouldMisjudge(string markup, string setup)
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<input id=keeper>" + markup);
        await page.EvaluateAsync(setup + "; keeper.focus(); target.focus();");

        (await page.EvaluateAsync<string>("document.activeElement.id")).Should().Be("target");
    }

    // The classification is the cascade's at the time of the call: revealing the subtree makes it focusable.
    [Test]
    public async Task FocusFollowsTheCurrentCascade()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<style>.hide { display: none }</style><div id=panel class=hide><button id=target>x</button></div>");

        (await page.EvaluateAsync<string>("target.focus(); document.activeElement.localName")).Should().Be("body");
        (await page.EvaluateAsync<string>("panel.classList.remove('hide'); target.focus(); document.activeElement.id")).Should().Be("target");
    }

    // A dialog looks for its focus delegate before it is open, while dialog:not([open]) is display: none;
    // its own closed state must not hide the delegate, while a hidden subtree inside it still does.
    [Test]
    public async Task DialogShowFocusesItsFirstRenderedControl()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(
            """
            <dialog id=dlg>
              <div style="display:none"><button id=gone>gone</button></div>
              <button id=first>first</button>
            </dialog>
            """);

        (await page.EvaluateAsync<string>("dlg.show(); document.activeElement.id")).Should().Be("first");
    }

    [Test]
    public async Task APositiveTabIndexComesBeforeEverythingElse()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(
            """
            <input id='first'>
            <input id='second' tabindex='2'>
            <input id='third' tabindex='1'>
            <script>document.getElementById('third').focus();</script>
            """);

        await BrowserTestAccess.DispatchKeyAsync(page, "Tab");
        (await page.EvaluateAsync<string>("document.activeElement.id")).Should().Be("second");

        await BrowserTestAccess.DispatchKeyAsync(page, "Tab");
        (await page.EvaluateAsync<string>("document.activeElement.id")).Should().Be("first");
    }

    [Test]
    public async Task AKeyWithNothingFocusedGoesToTheBodyAndEditsNothing()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(
            """
            <input id='t' type='text' value='untouched'>
            <script>
              window.log = [];
              document.addEventListener('keydown', e => window.log.push('keydown:' + e.target.tagName + ':' + e.key));
            </script>
            """);

        await BrowserTestAccess.TypeAsync(page, "x");

        (await page.EvaluateAsync<string>("[document.getElementById('t').value, window.log.join('|')].join(',')"))
            .Should().Be("untouched,keydown:BODY:x");
    }

    [Test]
    public async Task AReadOnlyOrDisabledControlIsNotEdited()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<input id='r' type='text' value='ro' readonly><script>document.getElementById('r').focus();</script>");

        await BrowserTestAccess.TypeAsync(page, "x");
        (await page.EvaluateAsync<string>("document.getElementById('r').value")).Should().Be("ro");
    }

    /// <summary>
    /// A character typed with <kbd>Control</kbd> or <kbd>Meta</kbd> held is a shortcut, not an insertion, so a
    /// page's own handler sees it and the value does not change.
    /// </summary>
    [Test]
    public async Task AShortcutIsNotAnInsertion()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(
            """
            <input id='t' type='text' value='keep'>
            <script>
              window.log = [];
              const t = document.getElementById('t');
              t.focus();
              t.addEventListener('keydown', e => window.log.push(e.key + ':' + e.ctrlKey));
            </script>
            """);

        await BrowserTestAccess.DispatchKeyAsync(page, "s", EventModifiers.Control);

        (await page.EvaluateAsync<string>("[document.getElementById('t').value, window.log.join('|')].join(',')"))
            .Should().Be("keep,s:true");
    }
}
