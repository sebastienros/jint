using Jint.Tests.Browser.Navigation;
using Jint.Tests.Browser.Parsing;

namespace Jint.Tests.Browser.Forms;

/// <summary>
/// The dialog method of the
/// <a href="https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#form-submission-algorithm">form submission
/// algorithm</a>: it closes the nearest ancestor <c>dialog</c> with the value of the submitter, and navigates nowhere.
/// </summary>
public sealed class DialogFormTests
{
    private const string Closed = "submit,formdata,beforetoggle,close|closed|";

    // The result is the value attribute of the submit button. Without one it is null, which leaves returnValue alone.
    [TestCase("<button id=b value=yes></button>", "b.click()", Closed + "yes")]
    [TestCase("<button id=b value=''></button>", "b.click()", Closed + "")]
    [TestCase("<button id=b></button>", "b.click()", Closed + "before")]
    [TestCase("<input id=b type=submit value=yes>", "b.click()", Closed + "yes")]
    [TestCase("<input id=b type=submit>", "b.click()", Closed + "before")]
    // An image button gives its coordinate, whatever its value is. A click by script has none, so it is 0,0.
    [TestCase("<input id=b type=image value=no>", "b.click()", Closed + "0,0")]
    [TestCase("<button id=b value=yes></button>", "form.requestSubmit(b)", Closed + "yes")]
    [TestCase("<button id=b value=yes></button>", "form.requestSubmit()", Closed + "before")]
    [TestCase("<button id=b value=yes></button>", "form.submit()", "formdata,beforetoggle,close|closed|before")]
    // The method of the button counts before the one of the form.
    [TestCase("<button id=b value=yes formmethod=dialog></button>", "form.method = 'get'; b.click()", Closed + "yes")]
    [TestCase("<button id=b value=yes></button>", "form.addEventListener('formdata', () => b.value = 'later'); b.click()", Closed + "later")]
    // The submitter gives its value only while it is a submit button, which a listener can end.
    [TestCase("<button id=b value=yes></button>", "form.addEventListener('formdata', () => b.type = 'button'); b.click()", Closed + "before")]
    [TestCase("<input id=b type=submit value=yes>", "form.addEventListener('formdata', () => b.type = 'text'); b.click()", Closed + "before")]
    [TestCase("<input id=b type=image value=no>", "form.addEventListener('formdata', () => b.type = 'button'); b.click()", Closed + "before")]
    // Nothing is closed when the submission is canceled, when it fails validation, or when the dialog is not open.
    [TestCase("<button id=b value=yes></button>", "form.addEventListener('submit', e => e.preventDefault()); b.click()", "submit|open|before")]
    [TestCase("<input required><button id=b value=yes></button>", "b.click()", "|open|before")]
    [TestCase("<input required><button id=b value=yes formnovalidate></button>", "b.click()", Closed + "yes")]
    [TestCase("<button id=b value=yes></button>", "dialog.removeAttribute('open'); b.click()", "submit,formdata|closed|before")]
    [TestCase("<button id=b value=yes></button>", "form.addEventListener('formdata', () => dialog.after(form)); b.click()", "submit,formdata|open|before")]
    public async Task ADialogFormClosesItsDialogWithTheValueOfTheSubmitter(string controls, string script, string expected)
        => (await SubmitAsync($"<dialog id=dialog open><p><form id=form method=dialog>{controls}</form></dialog>", script)).Should().Be(expected);

    [Test]
    public async Task OnlyTheNearestDialogCloses()
        => (await SubmitAsync("""
            <dialog id=outer open><dialog id=dialog open><form id=form method=dialog><button id=b value=yes></button></form></dialog></dialog>
            """, "b.click(); heard.push(outer.open, outer.returnValue === '')")).Should().Be("submit,formdata,beforetoggle,true,true,close|closed|yes");

    // A form without an ancestor dialog does nothing, also when it holds one or a dialog follows it.
    [Test]
    public async Task AFormOutsideADialogDoesNothing()
        => (await SubmitAsync("""
            <form id=form method=dialog><button id=b value=yes></button><dialog id=dialog open></dialog></form>
            """, "b.click()")).Should().Be("submit,formdata|open|before");

    // An event is an object of the window that its target belongs to, whichever way the dialog closes.
    [TestCase("view.b.click()")]
    [TestCase("view.dialog.close()")]
    public async Task TheEventsOfADialogInAFrameBelongToTheWindowOfTheFrame(string close)
    {
        await using var fixture = await LoopbackPage.CreateAsync();
        await fixture.Page.SetContentAsync("<iframe srcdoc='<dialog id=dialog open><form method=dialog><button id=b></button></form></dialog>'></iframe>");
        await fixture.Page.EvaluateAsync($$"""
            const heard = [], view = document.querySelector('iframe').contentWindow;
            for (const [type, name] of [['beforetoggle', 'ToggleEvent'], ['toggle', 'ToggleEvent'], ['close', 'Event']])
                view.dialog.addEventListener(type, e => heard.push(type, e instanceof view[name]));
            {{close}};
            """);

        // `toggle` and `close` are queued.
        await fixture.Page.WaitForIdleAsync(Jint.Tests.TestBudgets.WedgeCeiling);
        (await fixture.Page.EvaluateAsync<string>("heard.join()")).Should().Be("beforetoggle,true,toggle,true,close,true");
        fixture.Page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task AClickOnAnImageButtonGivesItsCoordinate()
    {
        await using var fixture = await LoopbackPage.CreateAsync();
        // The coordinate is one of the image, so a button that has none answers 0,0.
        var image = Convert.ToBase64String(ImageBytes.Png(64, 32));
        await fixture.Page.SetContentAsync($"<dialog id=dialog open><form method=dialog><input id=b type=image src='data:image/png;base64,{image}'></form></dialog>");
        await fixture.Page.ClickAsync("#b");

        (await fixture.Page.EvaluateAsync<string>("dialog.open + ' ' + /^[1-9][0-9]*,[1-9][0-9]*$/.test(dialog.returnValue)")).Should().Be("false true");
        fixture.Page.Errors.Should().BeEmpty();
    }

    /// <summary>The events, whether the dialog is open, and its <c>returnValue</c>, which starts as <c>before</c>.</summary>
    private static async Task<string?> SubmitAsync(string markup, string script)
    {
        await using var fixture = await LoopbackPage.CreateAsync(server => server.MapHtml("/form", markup));
        await fixture.Page.NavigateAsync(fixture.Url("/form"));
        await fixture.Page.EvaluateAsync($$"""
            (() => {
                globalThis.heard = [];
                dialog.returnValue = 'before';
                for (const type of ['submit', 'formdata']) form.addEventListener(type, () => heard.push(type));
                for (const type of ['beforetoggle', 'close']) dialog.addEventListener(type, () => heard.push(type));
                navigation.addEventListener('navigate', event => { heard.push('navigate'); event.preventDefault(); });
                {{script}};
            })()
            """);

        // `close` is queued.
        await fixture.Page.WaitForIdleAsync(Jint.Tests.TestBudgets.WedgeCeiling);
        fixture.Page.Errors.Should().BeEmpty();
        return await fixture.Page.EvaluateAsync<string>("heard.join() + '|' + (dialog.open ? 'open' : 'closed') + '|' + dialog.returnValue");
    }
}
