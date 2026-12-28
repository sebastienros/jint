using Jint.Tests.Browser.Navigation;

namespace Jint.Tests.Browser.Events;

/// <summary>
/// A click on a radio button. One that is the checked button of its group already changes nothing, so it fires neither
/// <c>input</c> nor <c>change</c>, as <c>html/semantics/forms/the-input-element/radio-click-events.html</c> of
/// web-platform-tests asks.
/// </summary>
public sealed class RadioClickTests
{
    private const string Fixture = """
        <form><label id=label for=a>A</label>
        <input type=radio name=n id=a required checked><input type=radio name=n id=b required><input type=radio id=alone required></form>
        """;

    /// <summary>How a radio button is clicked, and whether a user does it, who sets the user validity too.</summary>
    [Test]
    public async Task AClickFiresInputAndChangeOnlyWhenItChecksTheButton(
        [Values("click", "label", "space", "script", "event")] string how, [Values] bool isChecked)
    {
        await using var fixture = await LoadAsync();
        if (!isChecked) await fixture.Page.EvaluateAsync("b.checked = true");

        switch (how)
        {
            case "click": await fixture.Page.ClickAsync("#a"); break;
            case "label": await fixture.Page.ClickAsync("#label"); break;
            case "space": await fixture.Page.PressAsync("#a", " "); break;
            case "script": await fixture.Page.EvaluateAsync("a.click()"); break;
            default: await fixture.Page.EvaluateAsync("a.dispatchEvent(new MouseEvent('click', { bubbles: true, cancelable: true }))"); break;
        }

        var user = how is "click" or "label" or "space";
        (await fixture.Page.EvaluateAsync<string>("take()")).Should().Be(isChecked
            ? "click a|a|"
            : "click a,input a,change a|a|" + (user ? "a" : ""));
        fixture.Page.Errors.Should().BeEmpty();
    }

    // Only a button that is checked before the click and still is after its listeners stays silent.
    [TestCase("let on = a.checked; a.addEventListener('click', () => a.checked = on = !on)",
        "click a,input a,change a||a", "click a,input a,change a|a|a")]
    [TestCase("a.addEventListener('click', () => { b.checked = true; a.checked = true; })", "click a|a|", "click a|a|")]
    [TestCase("a.addEventListener('click', () => a.checked = false)", "click a,input a,change a||a", "click a,input a,change a||a")]
    [TestCase("a.addEventListener('click', () => b.checked = true)", "click a,input a,change a|b|a", "click a,input a,change a|b|a")]
    public async Task AListenerOfTheClickCanUncheckTheButton(string script, string first, string second)
    {
        await using var fixture = await LoadAsync();
        await fixture.Page.EvaluateAsync(script);

        await fixture.Page.ClickAsync("#a");
        (await fixture.Page.EvaluateAsync<string>("take()")).Should().Be(first);
        await fixture.Page.ClickAsync("#a");
        (await fixture.Page.EvaluateAsync<string>("take()")).Should().Be(second);
        fixture.Page.Errors.Should().BeEmpty();
    }

    // A canceled click puts the group back, so the next one that goes through is measured against that.
    [Test]
    public async Task ACanceledClickLeavesTheGroupAsItWas()
    {
        await using var fixture = await LoadAsync();
        await fixture.Page.EvaluateAsync("for (const e of [a, b]) e.addEventListener('click', e => e.preventDefault(), { once: true })");

        await fixture.Page.ClickAsync("#a");
        await fixture.Page.ClickAsync("#b");
        (await fixture.Page.EvaluateAsync<string>("take()")).Should().Be("click a,click b|a|");
        await fixture.Page.ClickAsync("#a");
        await fixture.Page.ClickAsync("#b");
        (await fixture.Page.EvaluateAsync<string>("take()")).Should().Be("click a,click b,input b,change b|b|b");
    }

    [Test]
    public async Task AButtonWithoutAGroupFiresOnce()
    {
        await using var fixture = await LoadAsync();
        await fixture.Page.ClickAsync("#alone");
        await fixture.Page.ClickAsync("#alone");
        (await fixture.Page.EvaluateAsync<string>("take()")).Should().Be("click alone,input alone,change alone,click alone|a,alone|alone");
    }

    /// <summary><c>take()</c> answers the events since the last call, the checked buttons and those with a user validity.</summary>
    private static async Task<LoopbackPage> LoadAsync()
    {
        var fixture = await LoopbackPage.CreateAsync();
        await fixture.Page.SetContentAsync(Fixture + """
            <script>
                const heard = [], ids = selector => Array.from(document.querySelectorAll(selector), e => e.id).join();
                globalThis.take = () => [heard.splice(0).join(), ids(':checked'), ids(':user-valid, :user-invalid')].join('|');
                for (const input of document.querySelectorAll('input'))
                    for (const type of ['click', 'input', 'change']) input.addEventListener(type, () => heard.push(type + ' ' + input.id));
            </script>
            """);
        return fixture;
    }
}
