#nullable enable

using Jint.Browser;

namespace Jint.Tests.Browser.Dom;

using Browser = global::Jint.Browser.Browser;

/// <summary>
/// HTML §6.12, the <c>popover</c> attribute (https://html.spec.whatwg.org/multipage/popover.html): the IDL
/// members, <c>popovertarget</c> activation, the <c>auto</c> stack and its light dismiss, the
/// <c>:popover-open</c> pseudo-class, and the user-agent rules that hide a closed popover.
/// </summary>
/// <remarks>
/// The markup is reduced from an application built on the native popover: one shared copy menu opened by
/// every row's key button through <c>popovertarget</c>, and a header Find box that an author rule turns from
/// a closed popover into a static field at desktop widths. Expected values are derived from the
/// specification's algorithms, step by step, except the one step a test says pins a deviation recorded in
/// <c>Dom/divergences.md</c>: removing the <c>popover</c> attribute hides a showing popover, as browsers do.
/// </remarks>
public sealed class PopoverTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    internal const string CopyMenu = """
        <style>
          .copy-menu { min-width: 280px; max-width: min(520px, 92vw); padding: 4px; border: 1px solid #ccc; }
          .copy-menu:popover-open { display: block; }
          .copy-menu::backdrop { background-color: transparent; }
          .menu-item { display: block; width: 100%; }
        </style>
        <div role="tree">
          <div role="treeitem"><button type="button" class="row-key" id="key-a" tabindex="-1" popovertarget="copy-menu-1"><span class="key-text">alpha</span></button></div>
          <div role="treeitem"><button type="button" class="row-key" id="key-b" tabindex="-1" popovertarget="copy-menu-1"><span class="key-text">beta</span></button></div>
        </div>
        <div id="copy-menu-1" popover="auto" class="menu copy-menu" role="menu" aria-label="Copy">
          <div class="copy-menu-header"><span class="copy-menu-path">$.alpha</span></div>
          <button type="button" id="item-0" class="menu-item" role="menuitem" tabindex="0"><span class="menu-item-label">Copy value</span></button>
          <button type="button" id="item-1" class="menu-item" role="menuitem" tabindex="-1"><span class="menu-item-label">Copy JSONPath</span></button>
        </div>
        <p id="outside">Outside the menu</p>
        <script>
          window.log = [];
          const menu = document.getElementById('copy-menu-1');
          for (const type of ['beforetoggle', 'toggle'])
            menu.addEventListener(type, e => log.push(e.type + ':' + e.oldState + '>' + e.newState + ':' + (e.source ? e.source.id : '-') + ':' + e.cancelable + ':' + e.isTrusted));
          document.addEventListener('click', e => { const item = e.target.closest && e.target.closest('.menu-item'); if (item) log.push('item:' + item.id); });
        </script>
        """;

    internal const string FindBox = """
        <style>
          .site-header { display: flex; align-items: center; }
          .header-find { position: relative; display: flex; align-items: center; flex: 1 1 auto; min-width: 0; max-width: 26rem; margin-inline: 16px; }
          .find-toggle { display: none; flex-shrink: 0; }
          .drop-popover { border: 1px solid #ccc; padding: 16px; max-width: 420px; }
          .drop-popover:popover-open { position: fixed; inset: auto; position-anchor: --chip-anchor; top: anchor(bottom); right: anchor(right); margin-top: 4px; }
          .find-box { position: relative; width: 100%; }
          .find-input { width: 100%; }
          @media (min-width: 1024px) {
            .drop-popover.find-popover,
            .drop-popover.find-popover:popover-open {
              display: block; position: static; inset: auto; width: 100%; max-width: none; height: auto;
              margin: 0; padding: 0; overflow: visible; border: 0; background: transparent; box-shadow: none;
            }
          }
          @media (max-width: 1023.98px) {
            .header-find { flex: 0 0 auto; margin-inline: 0; }
            .find-toggle { display: inline-flex; }
            .drop-popover.find-popover:popover-open {
              position: fixed; inset: 8px 16px auto 16px; position-anchor: auto;
              width: min(34rem, calc(100vw - 32px)); max-width: none; margin: 0 auto; overflow: auto;
            }
          }
        </style>
        <header class="site-header">
          <span class="brand">Example</span>
          <div class="header-find" role="search">
            <button type="button" class="find-toggle" popovertarget="find-popover" aria-label="Find">F</button>
            <div id="find-popover" popover="auto" class="drop-popover find-popover">
              <div class="find-box"><input id="find-input" type="search" class="find-input" aria-label="Find"></div>
            </div>
          </div>
          <span class="actions">Actions</span>
        </header>
        <script>
          window.pop = document.getElementById('find-popover');
          window.field = document.getElementById('find-input');
        </script>
        """;

    private static async Task<Page> Open(Browser browser, string html, int width = 1440, int height = 900)
    {
        var page = await browser.NewPageAsync();
        await page.SetViewportSizeAsync(width, height);
        await page.SetContentAsync(html);
        return page;
    }

    // ---------------------------------------------------------------------------------------------------
    // :popover-open — https://html.spec.whatwg.org/multipage/semantics-other.html#selector-popover-open

    [Test]
    public async Task PopoverOpenMatchesOnlyShowingPopoversInQueriesAndMatches()
    {
        await using var browser = new Browser();
        var page = await Open(browser, "<div id=a popover>A</div><div id=b popover=manual>B</div><div id=c>C</div>");
        (await page.EvaluateAsync<int>("document.querySelectorAll(':popover-open').length")).Should().Be(0);
        (await page.EvaluateAsync<bool>("a.matches(':popover-open')")).Should().BeFalse();
        (await page.EvaluateAsync<bool>("c.matches(':not(:popover-open)')")).Should().BeTrue();

        await page.EvaluateAsync("a.showPopover(); b.showPopover();");
        (await page.EvaluateAsync<string>("[...document.querySelectorAll(':popover-open')].map(e => e.id).join()")).Should().Be("a,b");
        (await page.EvaluateAsync<bool>("a.matches('[popover]:popover-open')")).Should().BeTrue();
        (await page.EvaluateAsync<bool>("c.matches(':popover-open')")).Should().BeFalse();

        await page.EvaluateAsync("b.hidePopover();");
        (await page.EvaluateAsync<string>("[...document.querySelectorAll(':popover-open')].map(e => e.id).join()")).Should().Be("a");
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task AStyleRuleWhoseSelectorListNamesPopoverOpenIsNotDropped()
    {
        await using var browser = new Browser();
        var page = await Open(browser, """
            <style>.plain, .menu:popover-open { color: rgb(255, 0, 0); }</style>
            <div id=plain class=plain>plain</div><div id=menu class=menu popover>menu</div>
            """);
        (await page.EvaluateAsync<string>("getComputedStyle(plain).color")).Should().Be("rgb(255, 0, 0)");
        await page.EvaluateAsync("menu.showPopover();");
        (await page.EvaluateAsync<string>("getComputedStyle(menu).color")).Should().Be("rgb(255, 0, 0)");
        await page.EvaluateAsync("menu.hidePopover();");
        (await page.EvaluateAsync<string>("getComputedStyle(menu).display")).Should().Be("none");
    }

    // ---------------------------------------------------------------------------------------------------
    // The user-agent rules — https://html.spec.whatwg.org/multipage/rendering.html#flow-content-3

    [Test]
    public async Task AClosedPopoverIsDisplayNoneAndAnOpenOneIsAFixedBox()
    {
        await using var browser = new Browser();
        var page = await Open(browser, "<div id=p popover><button id=inner>Inner</button></div><dialog id=d popover open>D</dialog>");
        (await page.EvaluateAsync<string>("getComputedStyle(p).display")).Should().Be("none");
        (await page.EvaluateAsync<bool>("p.checkVisibility()")).Should().BeFalse();
        (await page.EvaluateAsync<double>("inner.getBoundingClientRect().width")).Should().Be(0);
        // [popover]:not(:popover-open):not(dialog[open]) leaves an open dialog alone.
        (await page.EvaluateAsync<string>("getComputedStyle(d).display")).Should().Be("block");

        await page.EvaluateAsync("p.showPopover();");
        (await page.EvaluateAsync<string>("getComputedStyle(p).display")).Should().Be("block");
        (await page.EvaluateAsync<string>("getComputedStyle(p).position")).Should().Be("fixed");
        (await page.EvaluateAsync<bool>("p.checkVisibility()")).Should().BeTrue();
        (await page.EvaluateAsync<double>("inner.getBoundingClientRect().width")).Should().BeGreaterThan(0);
    }

    [Test]
    public async Task TheFindBoxIsAStaticHeaderFieldAtDesktopWidth()
    {
        await using var browser = new Browser();
        var page = await Open(browser, FindBox, 1440, 900);
        (await page.EvaluateAsync<bool>("pop.matches(':popover-open')")).Should().BeFalse();
        (await page.EvaluateAsync<string>("getComputedStyle(pop).display")).Should().Be("block");
        (await page.EvaluateAsync<string>("getComputedStyle(pop).position")).Should().Be("static");
        (await page.EvaluateAsync<bool>("field.checkVisibility()")).Should().BeTrue();
        (await page.EvaluateAsync<double>("field.getBoundingClientRect().width")).Should().BeGreaterThan(100);
        (await page.FillAsync("#find-input", "orders/1")).Should().BeTrue();
        (await page.EvaluateAsync<string>("field.value")).Should().Be("orders/1");
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task TheFindBoxIsAClosedPopoverOnANarrowScreenUntilShown()
    {
        await using var browser = new Browser();
        var page = await Open(browser, FindBox, 800, 900);
        (await page.EvaluateAsync<string>("getComputedStyle(pop).display")).Should().Be("none");
        (await page.EvaluateAsync<bool>("field.checkVisibility()")).Should().BeFalse();
        (await page.EvaluateAsync<int>("field.getClientRects().length")).Should().Be(0);

        await page.EvaluateAsync("pop.showPopover();");
        (await page.EvaluateAsync<string>("getComputedStyle(pop).display")).Should().Be("block");
        (await page.EvaluateAsync<string>("getComputedStyle(pop).position")).Should().Be("fixed");
        (await page.EvaluateAsync<bool>("field.checkVisibility()")).Should().BeTrue();
        (await page.EvaluateAsync<double>("field.getBoundingClientRect().width")).Should().BeGreaterThan(0);

        await page.EvaluateAsync("pop.hidePopover();");
        (await page.EvaluateAsync<bool>("field.checkVisibility()")).Should().BeFalse();

        // The magnifier opens it declaratively.
        (await page.ClickAsync(".find-toggle")).Should().BeTrue();
        (await page.WaitForAsync("pop.matches(':popover-open')", Patience)).Should().BeTrue();
        (await page.FillAsync("#find-input", "orders/2")).Should().BeTrue();
        page.Errors.Should().BeEmpty();
    }

    // ---------------------------------------------------------------------------------------------------
    // popovertarget — https://html.spec.whatwg.org/multipage/popover.html#popover-target-attribute-activation-behavior

    [Test]
    public async Task AKeyButtonOpensTheSharedCopyMenuAndEscapeClosesIt()
    {
        await using var browser = new Browser();
        var page = await Open(browser, CopyMenu);

        (await page.ClickAsync("#key-a")).Should().BeTrue();
        (await page.EvaluateAsync<int>("document.querySelectorAll('.copy-menu:popover-open').length")).Should().Be(1);
        (await page.IsVisibleAsync(".copy-menu:popover-open")).Should().BeTrue();
        (await page.EvaluateAsync<double>("menu.getBoundingClientRect().width")).Should().BeGreaterThan(0);
        (await page.EvaluateAsync<double>("menu.getBoundingClientRect().height")).Should().BeGreaterThan(0);
        (await page.TextsAsync(".copy-menu:popover-open .menu-item-label", visibleOnly: true))
            .Should().Equal("Copy value", "Copy JSONPath");
        (await page.WaitForAsync("log.length === 2", Patience)).Should().BeTrue();
        (await page.EvaluateAsync<string>("log.join('|')")).Should().Be(
            "beforetoggle:closed>open:key-a:true:true|toggle:closed>open:key-a:false:true");

        // A press inside the open menu lands on its item and is no light dismiss.
        (await page.ClickAsync("#item-1")).Should().BeTrue();
        (await page.EvaluateAsync<string>("log[2]")).Should().Be("item:item-1");
        (await page.EvaluateAsync<bool>("menu.matches(':popover-open')")).Should().BeTrue();
        (await page.EvaluateAsync<string>("document.activeElement.id")).Should().Be("item-1");

        // Escape is a close request: the topmost auto popover hides, and focus inside it returns to where
        // it was before the menu opened.
        await page.EvaluateAsync("log.length = 0;");
        (await page.PressAsync("Escape")).Should().BeTrue();
        (await page.EvaluateAsync<bool>("menu.matches(':popover-open')")).Should().BeFalse();
        (await page.IsVisibleAsync("#copy-menu-1")).Should().BeFalse();
        (await page.EvaluateAsync<string>("document.activeElement.id")).Should().Be("key-a");
        (await page.WaitForAsync("log.length === 2", Patience)).Should().BeTrue();
        (await page.EvaluateAsync<string>("log.join('|')")).Should().Be(
            "beforetoggle:open>closed:-:false:true|toggle:open>closed:-:false:true");
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task ASecondInvokerClosesTheOpenMenuThenReopensItAsItsSource()
    {
        await using var browser = new Browser();
        var page = await Open(browser, CopyMenu);

        (await page.ClickAsync("#key-a")).Should().BeTrue();
        (await page.EvaluateAsync<bool>("menu.matches(':popover-open')")).Should().BeTrue();

        // The second key button names the open menu, so its press is no light dismiss (the nearest inclusive
        // target popover of the press is the menu), and its activation behaviour hides the showing menu.
        (await page.ClickAsync("#key-b")).Should().BeTrue();
        (await page.EvaluateAsync<bool>("menu.matches(':popover-open')")).Should().BeFalse();

        (await page.ClickAsync("#key-b")).Should().BeTrue();
        (await page.EvaluateAsync<bool>("menu.matches(':popover-open')")).Should().BeTrue();
        // A toggle task still queued is coalesced with the next transition, so only the last one is certain.
        (await page.WaitForAsync("log.filter(e => e.startsWith('toggle')).pop()?.endsWith('>open:key-b:false:true') === true", Patience)).Should().BeTrue();
        (await page.EvaluateAsync<string>("log.filter(e => e.startsWith('beforetoggle')).join('|')")).Should().Be(
            "beforetoggle:closed>open:key-a:true:true|beforetoggle:open>closed:key-b:false:true|beforetoggle:closed>open:key-b:true:true");
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task APressOutsideTheMenuLightDismissesIt()
    {
        await using var browser = new Browser();
        var page = await Open(browser, CopyMenu);

        (await page.ClickAsync("#key-a")).Should().BeTrue();
        (await page.EvaluateAsync<bool>("menu.matches(':popover-open')")).Should().BeTrue();
        (await page.ClickAsync("#outside")).Should().BeTrue();
        (await page.EvaluateAsync<bool>("menu.matches(':popover-open')")).Should().BeFalse();
        (await page.WaitForAsync("log.filter(e => e.startsWith('toggle')).pop()?.includes('>closed:') === true", Patience)).Should().BeTrue();
        (await page.EvaluateAsync<string>("log.filter(e => e.startsWith('beforetoggle')).pop()")).Should().Be("beforetoggle:open>closed:-:false:true");
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task AReleaseThatLightDismissesAPopoverAboveTheTargetMeasuresMouseupAndClickAfterTheHide()
    {
        // The open popover's rows come before the target's, so the release that light-dismisses it moves the
        // target up: pointerdown and pointerup are measured against the box before the hide, mouseup and click
        // against the box after it, as a browser measures each event against the target as it is then.
        await using var browser = new Browser();
        var page = await Open(browser, """
            <div id=menu popover><p>One</p><p>Two</p><p>Three</p><p>Four</p></div>
            <div id=target>Target</div>
            <script>
              window.seen = {};
              for (const type of ['pointerdown', 'pointerup', 'mouseup', 'click'])
                target.addEventListener(type, e => seen[type] = { offsetY: e.offsetY, clientY: e.clientY });
            </script>
            """);
        await page.EvaluateAsync("menu.showPopover();");
        var before = await page.EvaluateAsync<double>("target.getBoundingClientRect().top");

        (await page.ClickAsync("#target")).Should().BeTrue();
        (await page.EvaluateAsync<bool>("menu.matches(':popover-open')")).Should().BeFalse();
        var after = await page.EvaluateAsync<double>("target.getBoundingClientRect().top");
        after.Should().BeLessThan(before, "hiding the popover above the target takes its rows away");

        var clientY = await page.EvaluateAsync<double>("seen.mouseup.clientY");
        (await page.EvaluateAsync<double>("seen.pointerdown.offsetY")).Should().Be(clientY - before);
        (await page.EvaluateAsync<double>("seen.pointerup.offsetY")).Should().Be(clientY - before);
        (await page.EvaluateAsync<double>("seen.mouseup.offsetY")).Should().Be(clientY - after);
        (await page.EvaluateAsync<double>("seen.click.offsetY")).Should().Be(clientY - after);
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task TargetActionsShowHideAndToggle()
    {
        await using var browser = new Browser();
        var page = await Open(browser, """
            <button id=show popovertarget=p popovertargetaction=show>Show</button>
            <button id=toggle popovertarget=p>Toggle</button>
            <div id=p popover=manual><button id=hide popovertarget=p popovertargetaction=HIDE>Hide</button></div>
            <input id=input type=button popovertarget=p value=Input>
            <form><button id=submit popovertarget=p>Submit</button></form>
            """);
        await page.EvaluateAsync("hide.click();");
        (await page.EvaluateAsync<bool>("p.matches(':popover-open')")).Should().BeFalse();
        await page.EvaluateAsync("show.click(); show.click();");
        (await page.EvaluateAsync<bool>("p.matches(':popover-open')")).Should().BeTrue();
        await page.EvaluateAsync("hide.click();");
        (await page.EvaluateAsync<bool>("p.matches(':popover-open')")).Should().BeFalse();
        await page.EvaluateAsync("toggle.click();");
        (await page.EvaluateAsync<bool>("p.matches(':popover-open')")).Should().BeTrue();
        await page.EvaluateAsync("toggle.click();");
        (await page.EvaluateAsync<bool>("p.matches(':popover-open')")).Should().BeFalse();
        await page.EvaluateAsync("input.click();");
        (await page.EvaluateAsync<bool>("p.matches(':popover-open')")).Should().BeTrue();
        await page.EvaluateAsync("input.click();");
        // A submit button with a form owner reflects its target but has no popover target element: it submits.
        (await page.EvaluateAsync<bool>("submit.popoverTargetElement === p")).Should().BeTrue();
        await page.EvaluateAsync("window.submits = 0; document.forms[0].addEventListener('submit', e => { submits++; e.preventDefault(); }); submit.click();");
        (await page.EvaluateAsync<int>("submits")).Should().Be(1);
        (await page.EvaluateAsync<bool>("p.matches(':popover-open')")).Should().BeFalse();
        // A disabled button activates nothing.
        await page.EvaluateAsync("toggle.disabled = true; toggle.click();");
        (await page.EvaluateAsync<bool>("p.matches(':popover-open')")).Should().BeFalse();
        page.Errors.Should().BeEmpty();
    }

    // ---------------------------------------------------------------------------------------------------
    // The IDL — https://html.spec.whatwg.org/multipage/popover.html#dom-showpopover

    [Test]
    public async Task ThePopoverAttributeReflectsLimitedToKnownValues()
    {
        await using var browser = new Browser();
        var page = await Open(browser, "<div id=d></div>");
        (await page.EvaluateAsync<bool>("'popover' in HTMLElement.prototype && typeof HTMLElement.prototype.showPopover === 'function'")).Should().BeTrue();
        (await page.EvaluateAsync<string>("[HTMLElement.prototype.showPopover.length, HTMLElement.prototype.hidePopover.length, HTMLElement.prototype.togglePopover.length].join()")).Should().Be("0,0,0");
        (await page.EvaluateAsync<bool>("d.popover === null")).Should().BeTrue();
        (await page.EvaluateAsync<string>("""
            [ '', 'auto', 'AUTO', 'manual', 'Manual', 'hint', 'bogus' ].map(v => (d.setAttribute('popover', v), d.popover)).join()
            """)).Should().Be("auto,auto,auto,manual,manual,hint,manual");
        (await page.EvaluateAsync<string>("d.popover = 'Whatever'; d.getAttribute('popover')")).Should().Be("Whatever");
        (await page.EvaluateAsync<bool>("d.popover = null; !d.hasAttribute('popover') && d.popover === null")).Should().BeTrue();
        // DOMString?: undefined converts to null, which removes the attribute.
        (await page.EvaluateAsync<bool>("d.popover = 'auto'; d.popover = undefined; !d.hasAttribute('popover')")).Should().BeTrue();
    }

    [Test]
    public async Task ThePopoverTargetAttributesReflect()
    {
        await using var browser = new Browser();
        var page = await Open(browser, "<button id=b popovertarget=p></button><input id=i type=button><div id=p popover></div><div id=q popover></div>");
        (await page.EvaluateAsync<bool>("'popoverTargetElement' in HTMLButtonElement.prototype && 'popoverTargetAction' in HTMLInputElement.prototype")).Should().BeTrue();
        (await page.EvaluateAsync<bool>("b.popoverTargetElement === p")).Should().BeTrue();
        (await page.EvaluateAsync<string>("""
            [ null, 'show', 'HIDE', 'toggle', 'bogus', '' ].map(v => (v === null ? b.removeAttribute('popovertargetaction') : b.setAttribute('popovertargetaction', v), b.popoverTargetAction)).join()
            """)).Should().Be("toggle,show,hide,toggle,toggle,toggle");
        (await page.EvaluateAsync<string>("i.popoverTargetElement = q; i.getAttribute('popovertarget')")).Should().Be("");
        (await page.EvaluateAsync<bool>("i.popoverTargetElement === q")).Should().BeTrue();
        await page.EvaluateAsync("i.click();");
        (await page.EvaluateAsync<bool>("q.matches(':popover-open')")).Should().BeTrue();
        (await page.EvaluateAsync<bool>("i.popoverTargetElement = null; !i.hasAttribute('popovertarget') && i.popoverTargetElement === null")).Should().BeTrue();
        (await page.EvaluateAsync<string>("try { b.popoverTargetElement = {}; 'no' } catch (e) { e.name }")).Should().Be("TypeError");
        // The IDL attribute is element reflection and does not filter; activation finds no popover in a target
        // without the popover attribute and does nothing.
        (await page.EvaluateAsync<bool>("b.setAttribute('popovertarget', 'i'); b.popoverTargetElement === i")).Should().BeTrue();
        (await page.EvaluateAsync<string>("b.click(); [...document.querySelectorAll(':popover-open')].map(e => e.id).join()")).Should().Be("q");
    }

    [Test]
    public async Task ShowHideAndToggleThrowWhereTheSpecificationSays()
    {
        await using var browser = new Browser();
        var page = await Open(browser, "<div id=plain></div><div id=p popover></div>");
        (await page.EvaluateAsync<string>("try { plain.showPopover(); 'no' } catch (e) { e.name }")).Should().Be("NotSupportedError");
        (await page.EvaluateAsync<string>("try { plain.hidePopover(); 'no' } catch (e) { e.name }")).Should().Be("NotSupportedError");
        (await page.EvaluateAsync<string>("try { plain.togglePopover(); 'no' } catch (e) { e.name }")).Should().Be("NotSupportedError");
        (await page.EvaluateAsync<string>("try { const d = document.createElement('div'); d.popover = 'auto'; d.showPopover(); 'no' } catch (e) { e.name }")).Should().Be("InvalidStateError");
        (await page.EvaluateAsync<string>("""
            try { const doc = document.implementation.createHTMLDocument(''); const d = doc.createElement('div'); d.popover = 'auto'; doc.body.append(d); d.showPopover(); 'no' } catch (e) { e.name }
            """)).Should().Be("InvalidStateError");
        // Already in the requested state is not an error.
        (await page.EvaluateAsync<string>("p.hidePopover(); p.showPopover(); p.showPopover(); 'ok'")).Should().Be("ok");
        (await page.EvaluateAsync<string>("try { p.showPopover({ source: {} }); 'no' } catch (e) { e.name }")).Should().Be("TypeError");
        (await page.EvaluateAsync<string>("try { p.showPopover(1); 'no' } catch (e) { e.name }")).Should().Be("TypeError");
    }

    [Test]
    public async Task TogglePopoverAnswersTheNewStateAndHonoursForce()
    {
        await using var browser = new Browser();
        var page = await Open(browser, "<div id=p popover></div>");
        (await page.EvaluateAsync<string>("""
            [ p.togglePopover(), p.togglePopover(), p.togglePopover(true), p.togglePopover(true), p.togglePopover({ force: false }),
              p.togglePopover(false), p.togglePopover({}), p.togglePopover(0), p.togglePopover('yes') ].join()
            """)).Should().Be("true,false,true,true,false,false,true,false,true");
        (await page.EvaluateAsync<string>("""
            const reads = []; p.hidePopover();
            p.togglePopover({ get source() { reads.push('source'); }, get force() { reads.push('force'); return true; } });
            reads.join()
            """)).Should().Be("source,force");
    }

    [Test]
    public async Task BeforetoggleCanCancelShowingAndToggleIsCoalesced()
    {
        await using var browser = new Browser();
        var page = await Open(browser, "<div id=p popover></div><button id=src>src</button>");
        await page.EvaluateAsync("""
            window.events = [];
            p.addEventListener('beforetoggle', e => events.push(e.type + ':' + e.oldState + '>' + e.newState + ':' + e.cancelable + ':' + (e.source ? e.source.id : '-')));
            p.addEventListener('toggle', e => events.push(e.type + ':' + e.oldState + '>' + e.newState + ':' + (e.source ? e.source.id : '-') + ':' + (e instanceof ToggleEvent)));
            p.addEventListener('beforetoggle', e => e.preventDefault(), { once: true });
            p.showPopover();
            """);
        (await page.EvaluateAsync<bool>("p.matches(':popover-open')")).Should().BeFalse();
        await page.EvaluateAsync("p.showPopover({ source: src }); p.hidePopover();");
        (await page.WaitForAsync("events.length === 4", Patience)).Should().BeTrue();
        (await page.EvaluateAsync<string>("events.join('|')")).Should().Be(
            "beforetoggle:closed>open:true:-|beforetoggle:closed>open:true:src|beforetoggle:open>closed:false:-|toggle:closed>closed:-:true");
    }

    // ---------------------------------------------------------------------------------------------------
    // The auto stack — https://html.spec.whatwg.org/multipage/popover.html#topmost-popover-ancestor

    [Test]
    public async Task ShowingAnAutoPopoverHidesTheOthersButItsAncestors()
    {
        await using var browser = new Browser();
        var page = await Open(browser, """
            <div id=a popover><button id=to-c popovertarget=c>C</button><div id=nested popover>N</div></div>
            <div id=b popover>B</div>
            <div id=c popover>C</div>
            <div id=m popover=manual>M</div>
            """);
        const string Showing = "[...document.querySelectorAll(':popover-open')].map(e => e.id).join()";
        await page.EvaluateAsync("m.showPopover(); a.showPopover(); b.showPopover();");
        (await page.EvaluateAsync<string>(Showing)).Should().Be("b,m");

        // Nested in the DOM: the ancestor stays.
        await page.EvaluateAsync("a.showPopover(); nested.showPopover();");
        (await page.EvaluateAsync<string>(Showing)).Should().Be("a,nested,m");

        // Related through the invoker: a button inside a opens c, and a stays while nested, unrelated to the
        // invoker, goes.
        await page.EvaluateAsync("document.getElementById('to-c').click();");
        (await page.EvaluateAsync<string>(Showing)).Should().Be("a,c,m");

        // Hiding an ancestor hides the popovers stacked above it; a manual popover is no part of the stack.
        await page.EvaluateAsync("a.hidePopover();");
        (await page.EvaluateAsync<string>(Showing)).Should().Be("m");
    }

    [Test]
    public async Task EscapeHidesOnlyTheTopmostAutoPopoverAndNeverAManualOne()
    {
        await using var browser = new Browser();
        var page = await Open(browser, """
            <button id=open-a popovertarget=a>A</button>
            <div id=a popover><button id=open-nested popovertarget=nested>Nested</button><div id=nested popover>N</div></div>
            <div id=m popover=manual>M</div>
            """);
        // Each auto popover is opened by a trusted click, so each close watcher starts a group of its own
        // (https://html.spec.whatwg.org/multipage/interaction.html#close-watcher-infrastructure) and one Escape
        // closes one popover. Two popovers shown by script without an activation between them would share a group,
        // which a single Escape closes whole; Dom/divergences.md records that the grouping is not modelled.
        await page.EvaluateAsync("m.showPopover();");
        (await page.ClickAsync("#open-a")).Should().BeTrue();
        (await page.ClickAsync("#open-nested")).Should().BeTrue();
        (await page.EvaluateAsync<string>("[...document.querySelectorAll(':popover-open')].map(e => e.id).join()")).Should().Be("a,nested,m");
        (await page.PressAsync("Escape")).Should().BeTrue();
        (await page.EvaluateAsync<string>("[...document.querySelectorAll(':popover-open')].map(e => e.id).join()")).Should().Be("a,m");
        (await page.PressAsync("Escape")).Should().BeTrue();
        (await page.EvaluateAsync<string>("[...document.querySelectorAll(':popover-open')].map(e => e.id).join()")).Should().Be("m");
        (await page.PressAsync("Escape")).Should().BeTrue();
        (await page.EvaluateAsync<string>("[...document.querySelectorAll(':popover-open')].map(e => e.id).join()")).Should().Be("m");

        // A keydown listener that cancels the Escape cancels the close request.
        await page.EvaluateAsync("a.showPopover(); document.addEventListener('keydown', e => e.preventDefault(), { once: true });");
        (await page.PressAsync("Escape")).Should().BeTrue();
        (await page.EvaluateAsync<bool>("a.matches(':popover-open')")).Should().BeTrue();
    }

    // ---------------------------------------------------------------------------------------------------
    // Attribute change and removing steps — https://html.spec.whatwg.org/multipage/infrastructure.html#html-element-removing-steps

    [Test]
    public async Task RemovingAShowingPopoverHidesItWithoutEvents()
    {
        await using var browser = new Browser();
        var page = await Open(browser, """
            <section id=s><div id=p popover>P<div id=child popover>C</div></div></section>
            <div id=x popover>X<button id=to-y popovertarget=y>Y</button></div><div id=y popover>Y</div>
            <div id=m popover=manual>M</div>
            """);
        const string Showing = "[...document.querySelectorAll(':popover-open')].map(e => e.id).join()";
        await page.EvaluateAsync("""
            window.events = [];
            window.els = {};
            for (const el of document.querySelectorAll('[popover], section, button')) els[el.id] = el;
            for (const el of document.querySelectorAll('[popover]')) for (const t of ['beforetoggle', 'toggle']) el.addEventListener(t, () => events.push(el.id + ':' + t));
            els.p.showPopover(); els.child.showPopover(); els.m.showPopover();
            setTimeout(() => window.settled = 1, 0);
            """);
        (await page.WaitForAsync("window.settled === 1", Patience)).Should().BeTrue();
        (await page.EvaluateAsync<string>(Showing)).Should().Be("p,child,m");

        // Removing an ancestor hides every showing popover inside it, silently.
        await page.EvaluateAsync("events.length = 0; els.s.remove(); setTimeout(() => window.settled = 2, 0);");
        (await page.WaitForAsync("window.settled === 2", Patience)).Should().BeTrue();
        (await page.EvaluateAsync<string>(Showing)).Should().Be("m");
        (await page.EvaluateAsync<bool>("els.p.matches(':popover-open') || els.child.matches(':popover-open')")).Should().BeFalse();
        (await page.EvaluateAsync<string>("events.join()")).Should().BeEmpty();

        // Removing a popover hides the auto popovers stacked above it as well.
        await page.EvaluateAsync("els.x.showPopover(); els['to-y'].click(); setTimeout(() => window.settled = 3, 0);");
        (await page.WaitForAsync("window.settled === 3", Patience)).Should().BeTrue();
        (await page.EvaluateAsync<string>(Showing)).Should().Be("x,y,m");
        // y is outside x, so the removal's own invalidation does not reach it: its box, measured now, must still
        // go when the removal hides it.
        (await page.EvaluateAsync<int>("els.y.getClientRects().length")).Should().Be(1);
        await page.EvaluateAsync("events.length = 0; els.x.remove(); setTimeout(() => window.settled = 4, 0);");
        (await page.WaitForAsync("window.settled === 4", Patience)).Should().BeTrue();
        (await page.EvaluateAsync<string>(Showing)).Should().Be("m");
        (await page.EvaluateAsync<int>("els.y.getClientRects().length")).Should().Be(0);
        (await page.EvaluateAsync<string>("getComputedStyle(els.y).display")).Should().Be("none");
        (await page.EvaluateAsync<string>("events.join()")).Should().BeEmpty();

        // Reinserting does not reopen; the popover is closed and display: none until shown again.
        await page.EvaluateAsync("els.m.remove(); document.body.append(els.m, els.x);");
        (await page.EvaluateAsync<string>(Showing)).Should().BeEmpty();
        (await page.EvaluateAsync<string>("getComputedStyle(els.m).display")).Should().Be("none");
        await page.EvaluateAsync("els.m.showPopover();");
        (await page.EvaluateAsync<bool>("els.m.matches(':popover-open')")).Should().BeTrue();
    }

    [Test]
    public async Task ChangingOrRemovingThePopoverAttributeHidesAShowingPopover()
    {
        await using var browser = new Browser();
        var page = await Open(browser, "<div id=p popover>P</div>");
        await page.EvaluateAsync("""
            window.events = [];
            p.addEventListener('beforetoggle', e => events.push(e.oldState + '>' + e.newState));
            p.showPopover();
            p.setAttribute('popover', 'AUTO');
            """);
        (await page.EvaluateAsync<bool>("p.matches(':popover-open')")).Should().BeTrue();
        // The hide runs inside the setter, with the popover still showing while beforetoggle is heard.
        await page.EvaluateAsync("p.addEventListener('beforetoggle', () => window.openDuringHide = p.matches(':popover-open'), { once: true }); p.popover = 'manual';");
        (await page.EvaluateAsync<bool>("p.matches(':popover-open')")).Should().BeFalse();
        (await page.EvaluateAsync<bool>("window.openDuringHide")).Should().BeTrue();
        // The stated deviation: as written, the attribute change steps' hide refuses a No Popover element in its
        // validity check and leaves it showing; browsers hide it, events and all, and so does this.
        await page.EvaluateAsync("p.showPopover(); p.removeAttribute('popover');");
        (await page.EvaluateAsync<bool>("p.matches(':popover-open')")).Should().BeFalse();
        await page.EvaluateAsync("p.popover = 'auto';");
        (await page.EvaluateAsync<bool>("p.matches(':popover-open')")).Should().BeFalse();
        (await page.EvaluateAsync<string>("events.join('|')")).Should().Be("closed>open|open>closed|closed>open|open>closed");
    }

    [Test]
    public async Task MutationsBesideAnOpenManualPopoverHideOnlyThePopoverWhoseAttributeChanged()
    {
        // A page that keeps a manual popover open — a toast region — and mutates around it: unrelated mutations hide
        // nothing, and an attribute change still hides the one popover it changed, at either end of the top layer.
        await using var browser = new Browser();
        var page = await Open(browser, "<div id=toast popover=manual>Saved</div><div id=menu popover>Menu</div><ul id=list></ul>");
        const string Showing = "[...document.querySelectorAll(':popover-open')].map(e => e.id).join()";
        await page.EvaluateAsync("""
            window.events = [];
            for (const el of [toast, menu]) el.addEventListener('beforetoggle', e => events.push(el.id + ':' + e.oldState + '>' + e.newState));
            toast.showPopover(); menu.showPopover();
            for (let i = 0; i < 50; i++) list.append(document.createElement('li'));
            list.firstChild.remove(); list.lastChild.textContent = 'last'; menu.title = 'menu'; toast.className = 'busy';
            toast.setAttribute('popover', 'MANUAL'); menu.setAttribute('popover', '');
            """);
        (await page.EvaluateAsync<string>(Showing)).Should().Be("toast,menu");

        // The changed popover is the second of the top layer.
        await page.EvaluateAsync("menu.popover = 'manual';");
        (await page.EvaluateAsync<string>(Showing)).Should().Be("toast");

        // And the first, with another one still showing above it.
        await page.EvaluateAsync("menu.showPopover(); toast.popover = 'auto';");
        (await page.EvaluateAsync<string>(Showing)).Should().Be("menu");
        (await page.EvaluateAsync<string>("events.join()")).Should().Be(
            "toast:closed>open,menu:closed>open,menu:open>closed,menu:closed>open,toast:open>closed");
    }

    [Test]
    public async Task AnAutofocusDescendantTakesFocusWhenThePopoverShows()
    {
        await using var browser = new Browser();
        var page = await Open(browser, "<button id=opener popovertarget=p>Open</button><div id=p popover><input id=first><input id=preferred autofocus></div>");
        (await page.ClickAsync("#opener")).Should().BeTrue();
        (await page.EvaluateAsync<string>("document.activeElement.id")).Should().Be("preferred");
        await page.EvaluateAsync("p.hidePopover();");
        (await page.EvaluateAsync<string>("document.activeElement.id")).Should().Be("opener");
    }
}
