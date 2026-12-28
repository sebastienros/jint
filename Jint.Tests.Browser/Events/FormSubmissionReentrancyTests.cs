namespace Jint.Tests.Browser.Events;

/// <summary>
/// The guards at the start of
/// https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#form-submission-algorithm: the <i>firing
/// submission events</i> flag, and a form that cannot navigate.
/// </summary>
/// <remarks>
/// The fixture has no page, so a submission that goes through is recorded and does not navigate. A nested call stops at
/// five events, so that a missing guard fails the test and does not hang it.
/// </remarks>
public sealed class FormSubmissionReentrancyTests
{
    private static DomTestFixture Create(string html = "<form action=/go><input><button></button></form>")
    {
        var dom = DomTestFixture.Create(html);
        dom.Execute("""
            var form = document.querySelector('form'), field = document.querySelector('input'), button = document.querySelector('button');
            var submits = 0, invalids = 0;
            """);
        return dom;
    }

    private static int Submissions(DomTestFixture dom)
        => BrowserTestAccess.PendingActivations(dom.Engine).Count(static x => x.StartsWith("FormSubmission", StringComparison.Ordinal));

    [Test]
    public void ASubmitListenerDoesNotStartASecondSubmission(
        [Values("form.requestSubmit()", "form.requestSubmit(button)", "button.click()")] string start,
        [Values("form.requestSubmit()", "form.requestSubmit(button)", "button.click()")] string nested)
    {
        using var dom = Create();
        dom.Execute($"form.addEventListener('submit', () => {{ if (++submits < 5) {nested}; }});");

        dom.Execute(start);
        dom.Number("submits").Should().Be(1);
        Submissions(dom).Should().Be(1);

        // The flag is only up while the events fire.
        dom.Execute(start);
        dom.Number("submits").Should().Be(2);
        Submissions(dom).Should().Be(2);
    }

    [Test]
    public void AnInvalidListenerDoesNotStartASecondValidation(
        [Values("form.requestSubmit()", "button.click()")] string start,
        [Values("form.requestSubmit()", "button.click()")] string nested)
    {
        using var dom = Create();
        dom.Execute($"field.required = true; field.addEventListener('invalid', () => {{ if (++invalids < 5) {nested}; }});");

        dom.Execute(start);
        dom.Number("invalids").Should().Be(1);
        Submissions(dom).Should().Be(0);

        // A failed validation and a canceled event take the flag down too.
        dom.Execute("field.value = 'x'; form.addEventListener('submit', e => { submits++; e.preventDefault(); });");
        dom.Execute($"{start}; {start};");
        dom.Number("submits").Should().Be(2);
        Submissions(dom).Should().Be(0);
    }

    /// <summary>The flag belongs to one form, and <c>submit()</c> does not look at it.</summary>
    [TestCase("event.preventDefault(); form.submit()", 1)]
    [TestCase("event.preventDefault(); other.requestSubmit()", 1)]
    [TestCase("other.requestSubmit()", 2)]
    public void TheFlagStopsNothingElse(string listener, int expected)
    {
        using var dom = Create("<form action=/go><button></button></form><form id=other action=/other></form>");
        dom.Execute($"var other = document.getElementById('other'); form.addEventListener('submit', event => {{ submits++; {listener}; }});");

        dom.Execute("form.requestSubmit()");

        dom.Number("submits").Should().Be(1);
        Submissions(dom).Should().Be(expected);
    }

    /// <summary>Without a page nothing reports the error of a listener, so it leaves the dispatch here.</summary>
    [Test]
    public void AListenerThatThrowsTakesTheFlagDown()
    {
        using var dom = Create();
        dom.Execute("form.addEventListener('submit', () => { submits++; throw new Error('listener'); });");

        dom.Execute("var errors = []; for (let i = 0; i < 2; i++) { try { form.requestSubmit(); } catch (e) { errors.push(e.message); } }");

        dom.Text("[submits, ...errors].join()").Should().Be("2,listener,listener");
    }

    /// <summary>https://html.spec.whatwg.org/multipage/links.html#cannot-navigate: a form that is not connected.</summary>
    [TestCase("form.requestSubmit()")]
    [TestCase("form.submit()")]
    [TestCase("button.click()")]
    public void AFormOutsideTheDocumentDoesNotSubmit(string start)
    {
        using var dom = Create();
        dom.Execute("form.addEventListener('submit', () => submits++); form.remove();");

        dom.Execute(start);

        dom.Number("submits").Should().Be(0);
        Submissions(dom).Should().Be(0);
    }

    /// <summary>The algorithm asks again after the event, because a listener can take the form away.</summary>
    [Test]
    public void AFormThatItsListenerRemovesDoesNotSubmit()
    {
        using var dom = Create();
        dom.Execute("form.addEventListener('submit', () => { submits++; form.remove(); });");

        dom.Execute("form.requestSubmit()");

        dom.Number("submits").Should().Be(1);
        Submissions(dom).Should().Be(0);
    }

    [Test]
    public void AFormInAShadowTreeSubmits()
    {
        using var dom = Create("<div></div><form><input><button></button></form>");
        dom.Execute("document.querySelector('div').attachShadow({ mode: 'open' }).append(form); form.requestSubmit();");

        Submissions(dom).Should().Be(1);
    }
}
