using Jint.Browser;
using Jint.Tests.Browser.Dom;
using Microsoft.Playwright;

namespace Jint.Tests.Browser.DevTools;

public partial class PlaywrightCourseTests
{
    /// <summary>
    /// The shared copy menu as an application's end-to-end scenario drives it: a row's key button opens the
    /// one menu every row names through <c>popovertarget</c>, the client waits for
    /// <c>.ms-copy-menu:popover-open</c> to be visible, reads its items, and Escape light-dismisses it.
    /// </summary>
    [Test]
    public async Task PlaywrightOpensAPopovertargetMenuReadsItAndEscapeClosesIt()
    {
        await using var lane = await ClientLane.OpenAsync(server => server.MapHtml("/menu", PopoverTests.CopyMenu),
            new BrowserOptions { Viewport = new Viewport(1440, 900) });
        var page = await lane.Context.NewPageAsync();
        await page.GotoAsync(lane.Server.Url("/menu"));

        await page.Locator("#key-a").ClickAsync();
        var open = page.Locator(".ms-copy-menu:popover-open");
        await open.WaitForAsync(new() { State = WaitForSelectorState.Visible });
        (await open.Locator(".ms-menu-item-label").AllInnerTextsAsync()).Should().Equal("Copy value", "Copy JSONPath");
        (await page.Locator("#item-1").IsVisibleAsync()).Should().BeTrue();

        await page.Keyboard.PressAsync("Escape");
        await open.WaitForAsync(new() { State = WaitForSelectorState.Detached });
        (await page.Locator("#ms-copy-menu-1").IsVisibleAsync()).Should().BeFalse();
        (await page.EvaluateAsync<string>("() => document.activeElement.id")).Should().Be("key-a");

        await page.Locator("#key-b").ClickAsync();
        await open.WaitForAsync(new() { State = WaitForSelectorState.Visible });
        await page.Locator("#item-0").ClickAsync();
        (await page.EvaluateAsync<string>("() => log.filter(e => e.startsWith('item:')).join()")).Should().Be("item:item-0");
        await page.Locator("#outside").ClickAsync();
        await open.WaitForAsync(new() { State = WaitForSelectorState.Detached });
        foreach (var hostPage in lane.Pages.Contexts.SelectMany(context => context.Pages))
        {
            hostPage.Errors.Should().BeEmpty();
        }
    }

    /// <summary>
    /// The header Find box at a desktop width: an author rule naming <c>:popover-open</c> in its selector list
    /// turns the closed popover into a static field, which Playwright fills without forcing anything.
    /// </summary>
    [Test]
    public async Task PlaywrightFillsTheFindBoxAClosedPopoverRuleShowsAtDesktopWidth()
    {
        await using var lane = await ClientLane.OpenAsync(server => server.MapHtml("/find", PopoverTests.FindBox),
            new BrowserOptions { Viewport = new Viewport(1440, 900) });
        var page = await lane.Context.NewPageAsync();
        await page.GotoAsync(lane.Server.Url("/find"));

        await page.FillAsync("#ms-find-input", "orders/1");
        (await page.InputValueAsync("#ms-find-input")).Should().Be("orders/1");
        (await page.Locator("#ms-find-popover:popover-open").CountAsync()).Should().Be(0);
        foreach (var hostPage in lane.Pages.Contexts.SelectMany(context => context.Pages))
        {
            hostPage.Errors.Should().BeEmpty();
        }
    }
}
