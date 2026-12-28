using Jint.Tests.Browser.Navigation;

namespace Jint.Tests.Browser.Forms;

/// <summary>
/// A form that <a href="https://html.spec.whatwg.org/multipage/links.html#cannot-navigate">cannot navigate</a>, because it
/// is in no document or in one that is not fully active. The
/// <a href="https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#form-submission-algorithm">submit
/// algorithm</a> asks three times: at its start, after <c>submit</c>, and after <c>formdata</c>.
/// </summary>
/// <remarks>
/// The <c>navigate</c> event of the page tells whether a submission goes through. It fires inside the submission, so a test
/// does not have to wait for something that must not happen. <c>Events/FormSubmissionReentrancyTests</c> has the cases that
/// need no page.
/// </remarks>
public sealed class FormCannotNavigateTests
{
    [Test]
    public async Task AFormThatLeavesThePageDoesNotNavigate(
        [Values("form.requestSubmit()", "form.requestSubmit(button)", "button.click()", "form.submit()")] string start,
        [Values("form.remove()", "other.body.append(form)")] string leave,
        [Values("before", "submit", "formdata")] string when)
    {
        var heard = await SubmitAsync($$"""
            const leave = () => { {{leave}}; };
            if ('{{when}}' === 'before') leave(); else form.addEventListener('{{when}}', leave);
            {{start}};
            """);

        // submit() fires no submit event, so a listener of that event does not take the form away.
        heard.Should().Be((when, start) switch
        {
            ("before", _) => "",
            ("submit", "form.submit()") => "formdata,navigate",
            ("submit", _) => "submit",
            (_, "form.submit()") => "formdata",
            _ => "submit,formdata",
        });
    }

    [TestCase("form.requestSubmit()")]
    [TestCase("form.method = 'post'; form.requestSubmit()")]
    [TestCase("form.addEventListener('formdata', () => { form.remove(); document.body.append(form); }); form.requestSubmit()")]
    [TestCase("other.body.append(form); document.body.append(form); form.requestSubmit()")]
    [TestCase("const host = document.createElement('div'); document.body.append(host); host.attachShadow({ mode: 'closed' }).append(form); form.requestSubmit()")]
    // A browser navigates the frame here and not the page. Child-frame navigation is unsupported (Wpt/README.md), so the
    // submission moves the page. What the case shows is that the document of a frame is fully active.
    [TestCase("const frame = document.createElement('iframe'); document.body.append(frame); frame.contentDocument.body.append(form); form.requestSubmit()")]
    public async Task AFormInADocumentOfThePageNavigates(string script)
        => (await SubmitAsync(script)).Should().Be("submit,formdata,navigate");

    private static async Task<string?> SubmitAsync(string script)
    {
        await using var fixture = await LoopbackPage.CreateAsync(static server => server
            .MapHtml("/form", "<form action=/go><input name=a value=1><button></button></form>"));
        await fixture.Page.NavigateAsync(fixture.Url("/form"));

        return await fixture.Page.EvaluateAsync<string>($$"""
            (() => {
                const form = document.forms[0], button = form.querySelector('button'), heard = [];
                const other = document.implementation.createHTMLDocument('');
                form.action = form.action;
                for (const type of ['submit', 'formdata']) form.addEventListener(type, () => heard.push(type));
                navigation.addEventListener('navigate', event => { heard.push('navigate'); event.preventDefault(); });
                {{script}};
                return heard.join();
            })()
            """);
    }
}
