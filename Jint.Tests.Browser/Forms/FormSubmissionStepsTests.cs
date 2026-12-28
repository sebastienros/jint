using Jint.Tests.Browser.Navigation;

namespace Jint.Tests.Browser.Forms;

/// <summary>
/// The order of the steps in the
/// <a href="https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#form-submission-algorithm">form submission
/// algorithm</a>: the entry list with its <c>formdata</c> event comes before the method and the action are read.
/// </summary>
public sealed class FormSubmissionStepsTests
{
    private const string Dialog = "form.method = 'dialog'";
    private const string DialogButton = "button.formMethod = 'dialog'";
    private const string BadAction = "form.setAttribute('action', 'http://[')";
    private const string BadButtonAction = "button.setAttribute('formaction', 'http://[')";

    [TestCase(Dialog, "form.requestSubmit()", "submit,formdata")]
    [TestCase(Dialog, "form.submit()", "formdata")]
    [TestCase(DialogButton, "button.click()", "submit,formdata")]
    [TestCase(BadAction, "form.requestSubmit()", "submit,formdata")]
    [TestCase(BadAction, "form.submit()", "formdata")]
    [TestCase(BadButtonAction, "button.click()", "submit,formdata")]
    [TestCase(BadAction + "; " + Dialog, "form.requestSubmit()", "submit,formdata")]
    public async Task FormDataFiresBeforeASubmissionEndsWithoutANavigation(string setup, string start, string expected)
        => (await SubmitAsync($"{setup}; {start}")).Should().Be(expected);

    // What a listener of `formdata` writes is what the later steps read.
    [TestCase(Dialog, "form.method = 'get'", "submit,formdata,navigate /go?a=1")]
    [TestCase(BadAction, "form.action = '/later'", "submit,formdata,navigate /later?a=1")]
    [TestCase("", "form.action = '/later'", "submit,formdata,navigate /later?a=1")]
    [TestCase("", "form.method = 'dialog'", "submit,formdata")]
    [TestCase("", "form.setAttribute('action', 'http://[')", "submit,formdata")]
    [TestCase("form.method = 'post'", "form.method = 'get'", "submit,formdata,navigate /go?a=1")]
    public async Task TheMethodAndTheActionAreReadAfterFormData(string setup, string listener, string expected)
        => (await SubmitAsync($"{setup}; form.addEventListener('formdata', () => {{ {listener}; }}); form.requestSubmit()")).Should().Be(expected);

    private static async Task<string?> SubmitAsync(string script)
    {
        await using var fixture = await LoopbackPage.CreateAsync(static server => server
            .MapHtml("/form", "<form action=/go><input name=a value=1><button></button></form>"));
        await fixture.Page.NavigateAsync(fixture.Url("/form"));

        return await fixture.Page.EvaluateAsync<string>($$"""
            (() => {
                const form = document.forms[0], button = form.querySelector('button'), heard = [];
                for (const type of ['submit', 'formdata']) form.addEventListener(type, () => heard.push(type));
                navigation.addEventListener('navigate', event => {
                    const url = new URL(event.destination.url);
                    heard.push('navigate ' + url.pathname + url.search);
                    event.preventDefault();
                });
                {{script}};
                return heard.join();
            })()
            """);
    }
}
