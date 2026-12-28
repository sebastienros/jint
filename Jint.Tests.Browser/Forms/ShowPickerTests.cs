using Jint.Tests.Browser.Navigation;

namespace Jint.Tests.Browser.Forms;

/// <summary>
/// <a href="https://html.spec.whatwg.org/multipage/input.html#dom-input-showpicker">showPicker()</a> of an <c>input</c> and a
/// <c>select</c>. There is no user interface, so what a page can see is the refusals, and the file chooser that is recorded.
/// </summary>
public sealed class ShowPickerTests
{
    // A disabled control is not mutable, whatever disables it.
    [TestCase("<input id=c disabled>", "InvalidStateError")]
    [TestCase("<input id=c type=date disabled>", "InvalidStateError")]
    [TestCase("<input id=c type=file disabled>", "InvalidStateError")]
    [TestCase("<select id=c disabled><option>A</select>", "InvalidStateError")]
    [TestCase("<fieldset disabled><input id=c type=color></fieldset>", "InvalidStateError")]
    [TestCase("<fieldset disabled><select id=c><option>A</select></fieldset>", "InvalidStateError")]
    // readonly counts for the types it applies to, and never for a select.
    [TestCase("<input id=c readonly>", "InvalidStateError")]
    [TestCase("<input id=c type=date readonly>", "InvalidStateError")]
    [TestCase("<input id=c type=color readonly>", "undefined")]
    [TestCase("<input id=c type=range readonly>", "undefined")]
    [TestCase("<select id=c readonly><option>A</select>", "undefined")]
    // Only a select has to be rendered, and that is asked after its mutability.
    [TestCase("<select id=c style='display:none'><option>A</select>", "NotSupportedError")]
    [TestCase("<div hidden><select id=c><option>A</select></div>", "NotSupportedError")]
    [TestCase("<select id=c style='display:none' disabled><option>A</select>", "InvalidStateError")]
    [TestCase("<input id=c type=date hidden>", "undefined")]
    [TestCase("<input id=c type=date value=2026-12-28>", "undefined")]
    [TestCase("<select id=c><option>A<option selected>B</select>", "undefined")]
    public async Task ShowPickerRefusesAControlThatCannotShowOneAndChangesNothing(string markup, string expected)
    {
        await using var fixture = await LoopbackPage.CreateAsync();
        await fixture.Page.SetContentAsync(markup);

        (await fixture.Page.EvaluateAsync<string>("""
            (() => {
                const control = document.getElementById('c'), before = control.value, heard = [];
                for (const type of ['input', 'change', 'click', 'cancel']) control.addEventListener(type, () => heard.push(type));
                let answer;
                try { answer = String(control.showPicker()); } catch (e) { answer = e instanceof DOMException ? e.name : String(e); }
                return [answer, control.value === before, ...heard].join('|');
            })()
            """)).Should().Be(expected + "|true");
        fixture.Page.Errors.Should().BeEmpty();
    }

    // The activation behavior of a file input and showPicker() run one algorithm, so a client hears of both.
    [TestCase("click()")]
    [TestCase("showPicker()")]
    public async Task AFileInputAsksForTheFileChooser(string call)
    {
        await using var fixture = await LoopbackPage.CreateAsync();
        await fixture.Page.SetContentAsync("<input id=c type=file>");
        await fixture.Page.EvaluateAsync("document.getElementById('c')." + call);

        fixture.Page.Errors.Should().ContainSingle(static error => error.Message.Contains("file chooser"));
    }

    [Test]
    public void ASelectOutsideTheDocumentIsNotRenderedAndAnInputNeedNotBe()
    {
        using var fixture = DomTestFixture.Create("<p>");
        fixture.Text("(() => { try { document.createElement('select').showPicker(); return 'none'; } catch (e) { return e.name; } })()")
            .Should().Be("NotSupportedError");
        fixture.Bool("document.createElement('input').showPicker() === undefined").Should().BeTrue();
    }
}
