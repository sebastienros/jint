using Jint.Tests.Browser.Navigation;

namespace Jint.Tests.Browser.Forms;

/// <summary>
/// The <a href="https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#user-validity">user validity</a> of a
/// control, which <a href="https://html.spec.whatwg.org/multipage/semantics-other.html#selector-user-valid">:user-valid</a> and
/// <a href="https://html.spec.whatwg.org/multipage/semantics-other.html#selector-user-invalid">:user-invalid</a> show: a
/// submission sets it, and so does a change that a user commits. A reset of the form clears it.
/// </summary>
public sealed class UserValidityTests
{
    private const string Markup = """
        <form id=f action=/go>
          <input id=text required><input id=filled required value=x>
          <textarea id=area required></textarea>
          <select id=list required><option value="">none<option value=1>one</select>
          <input id=off required disabled><input id=box type=checkbox required>
          <button id=go></button>
        </form>
        <input id=linked form=f required><input id=other required>
        """;

    private const string Invalid = "text,area,list,box,linked";

    /// <summary>The ids that <c>:user-invalid</c> matches, a bar, and the ids that <c>:user-valid</c> matches.</summary>
    private const string Matches = """
        const matches = () => [':user-invalid', ':user-valid'].map(s => Array.from(document.querySelectorAll(s), e => e.id).join()).join('|');
        const byId = id => document.getElementById(id), form = byId('f');
        """;

    [TestCase("", "|")]
    [TestCase("form.requestSubmit()", Invalid + "|filled")]
    [TestCase("form.noValidate = true; form.requestSubmit()", Invalid + "|filled")]
    [TestCase("byId('go').click()", Invalid + "|filled")]
    // submit() skips the step, and so does a check that is no submission.
    [TestCase("form.submit()", "|")]
    [TestCase("form.checkValidity(); form.reportValidity(); byId('text').checkValidity()", "|")]
    // The flag stays, the validity is read again each time.
    [TestCase("form.requestSubmit(); byId('text').value = 'x'; byId('filled').value = ''; byId('off').disabled = false",
        "filled,area,list,off,box,linked|text")]
    [TestCase("form.requestSubmit(); form.reset()", "|")]
    // Only an input, a textarea and a select have the flag.
    [TestCase("byId('go').setCustomValidity('no'); form.requestSubmit(); document.querySelectorAll('form:user-invalid, button:user-invalid').length || form.reset()", "|")]
    // A script that writes a value is no user.
    [TestCase("byId('text').value = 'x'; byId('text').value = ''; byId('list').value = '1'", "|")]
    public void ASubmissionSetsIt(string script, string expected)
    {
        using var fixture = DomTestFixture.Create(Markup);
        fixture.Text($"(() => {{ {Matches} form.addEventListener('submit', e => e.preventDefault()); {script}; return matches(); }})()")
            .Should().Be(expected);
    }

    [Test]
    public void ItIsSetBeforeTheFirstEventOfTheSubmission()
    {
        using var fixture = DomTestFixture.Create(Markup);
        fixture.Text($$"""
            (() => {
                {{Matches}}
                const heard = [];
                byId('text').addEventListener('invalid', () => heard.push(matches()), { once: true });
                form.requestSubmit();
                return heard.join(';');
            })()
            """).Should().Be(Invalid + "|filled");
    }

    // https://html.spec.whatwg.org/multipage/input.html#the-input-element:concept-form-reset-control clears it for every type.
    [Test]
    public void AResetClearsItForEveryTypeOfInput()
    {
        using var fixture = DomTestFixture.Create("<form id=f></form>");
        fixture.Text("""
            (() => {
                const form = document.getElementById('f');
                form.addEventListener('submit', e => e.preventDefault());
                const types = ['text', 'search', 'tel', 'url', 'email', 'password', 'date', 'month', 'week', 'time',
                    'datetime-local', 'number', 'range', 'color', 'checkbox', 'radio', 'file'];
                form.innerHTML = types.map(type => `<input type=${type} required>`).join('');
                const matches = () => Array.from(form.querySelectorAll(':user-invalid, :user-valid'), e => e.type).join();
                const seen = [matches()];
                form.requestSubmit(); seen.push(matches() === types.join());
                form.reset(); seen.push(matches());
                return seen.join('|');
            })()
            """).Should().Be("|true|");
    }

    [Test]
    public async Task AResetTakesTheInvalidLookFromAFileInput()
    {
        await using var fixture = await LoopbackPage.CreateAsync();
        await fixture.Page.SetContentAsync("""
            <style>#t { color: rgb(1, 1, 1) } #t:user-invalid { color: rgb(2, 2, 2); display: none }</style>
            <form id=f><input id=t type=file required></form>
            """);
        (await fixture.Page.EvaluateAsync<string>("""
            (() => {
                const form = document.getElementById('f'), t = document.getElementById('t');
                const read = () => getComputedStyle(t).color.replace(/\D+(\d).*/, '$1') + t.getClientRects().length;
                const seen = [read()];
                form.requestSubmit(); seen.push(read());
                form.reset(); seen.push(read());
                return seen.join();
            })()
            """)).Should().Be("11,20,11");
    }

    [Test]
    public async Task AChangeThatAUserCommitsSetsIt()
    {
        await using var fixture = await LoopbackPage.CreateAsync();
        await fixture.Page.SetContentAsync("""
            <input id=text pattern=a><input id=enter pattern=a><textarea id=area minlength=3></textarea>
            <input id=date type=date max=2026-01-01><select id=list><option>one<option>two</select><input id=last>
            """);
        await fixture.Page.EvaluateAsync("globalThis.matches = () => { " + Matches + " return matches(); }");
        Task<string?> Read() => fixture.Page.EvaluateAsync<string>("matches()");

        // Typing alone commits nothing.
        await fixture.Page.TypeAsync("#text", "b");
        (await Read()).Should().Be("|");
        await fixture.Page.FocusAsync("#enter");
        (await Read()).Should().Be("text|");

        await fixture.Page.TypeAsync("#enter", "a");
        await fixture.Page.PressAsync("Enter");
        (await Read()).Should().Be("text|enter");

        await fixture.Page.TypeAsync("#area", "ab");
        await fixture.Page.FocusAsync("#last");
        await fixture.Page.FillAsync("#date", "2026-12-28");
        await fixture.Page.SelectAsync("#list", "two");
        // The choice of an option queues its events.
        (await fixture.Page.WaitForIdleAsync(Jint.Tests.TestBudgets.WedgeCeiling)).Should().BeTrue();
        (await Read()).Should().Be("text,area,date|enter,list");
        fixture.Page.Errors.Should().BeEmpty();
    }

    // The text of HTML has no such step (https://github.com/whatwg/html/issues/13297), but the engines do it and
    // css/selectors/user-invalid.html of web-platform-tests expects it.
    [TestCase("checkbox", "#t", "input invalid,change invalid|invalid none")]
    [TestCase("checkbox", "#label", "input invalid,change invalid|invalid none")]
    [TestCase("radio", "#t", "|valid none")]
    public async Task AClickOfAUserOnACheckboxOrRadioButtonSetsItBeforeTheEvents(string type, string target, string second)
    {
        await using var fixture = await ClickPageAsync(type);

        await fixture.Page.ClickAsync(target);
        (await fixture.Page.EvaluateAsync<string>("take()")).Should().Be("input valid,change valid|valid none");
        await fixture.Page.ClickAsync(target);
        (await fixture.Page.EvaluateAsync<string>("take()")).Should().Be(second);
        fixture.Page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task TheSpaceKeyOnACheckboxSetsIt()
    {
        await using var fixture = await ClickPageAsync("checkbox");

        await fixture.Page.FocusAsync("#t");
        await fixture.Page.PressAsync(" ");
        (await fixture.Page.EvaluateAsync<string>("take()")).Should().Be("input valid,change valid|valid none");
    }

    // Neither a script that clicks or checks, nor a click that a listener cancels, is the user's word on the control.
    [TestCase("t.click(); t.click()", false)]
    [TestCase("t.checked = true; t.checked = false", false)]
    [TestCase("t.addEventListener('click', e => e.preventDefault())", true)]
    [TestCase("t.addEventListener('click', () => t.remove())", true)]
    public async Task AnotherClickOnACheckboxDoesNotSetIt(string script, bool click)
    {
        await using var fixture = await ClickPageAsync("checkbox");

        await fixture.Page.EvaluateAsync($"(() => {{ const t = document.getElementById('t'); globalThis.kept = t; {script}; }})()");
        if (click)
        {
            await fixture.Page.ClickAsync("#t");
        }

        (await fixture.Page.EvaluateAsync<string>("take(), state(kept)")).Should().Be("none");
    }

    [Test]
    public async Task AClickOnACheckboxMovesTheBoxesBeforeTheEvents()
    {
        await using var fixture = await LoopbackPage.CreateAsync();
        await fixture.Page.SetContentAsync("<style>#t:user-valid + p { display: none }</style><input id=t type=checkbox><p id=p>text</p>");
        await fixture.Page.EvaluateAsync("""
            (() => {
                globalThis.seen = [];
                for (const type of ['click', 'input', 'change'])
                    document.getElementById('t').addEventListener(type, () => seen.push(document.getElementById('p').getClientRects().length));
            })()
            """);
        await fixture.Page.ClickAsync("#t");
        (await fixture.Page.EvaluateAsync<string>("seen.join()")).Should().Be("1,0,0");
    }

    /// <summary>Two required controls <c>t</c> and <c>o</c>: <c>take()</c> answers what the events of <c>t</c> saw, and both.</summary>
    private static async Task<LoopbackPage> ClickPageAsync(string type)
    {
        var fixture = await LoopbackPage.CreateAsync();
        await fixture.Page.SetContentAsync($"<label id=label for=t>name</label><input id=t name=n type={type} required><input id=o name=n type={type} required>");
        await fixture.Page.EvaluateAsync("""
            (() => {
                const t = document.getElementById('t'), o = document.getElementById('o');
                globalThis.heard = [];
                globalThis.state = e => e.matches(':user-valid') ? 'valid' : e.matches(':user-invalid') ? 'invalid' : 'none';
                globalThis.take = () => heard.splice(0).join() + '|' + state(t) + ' ' + state(o);
                for (const type of ['input', 'change']) t.addEventListener(type, () => heard.push(type + ' ' + state(t)));
            })()
            """);
        return fixture;
    }

    // HTML's focus update steps ask whether the value is another one than at the focus. The engines disagree with that text
    // (https://github.com/whatwg/html/issues/10013).
    [Test]
    public async Task TextThatIsTypedAndDeletedCommitsNothing()
    {
        await using var fixture = await LoopbackPage.CreateAsync();
        await fixture.Page.SetContentAsync("<input id=t required><input id=last>");
        await fixture.Page.TypeAsync("#t", "a");
        await fixture.Page.PressAsync("Backspace");
        await fixture.Page.FocusAsync("#last");
        (await fixture.Page.EvaluateAsync<string>("document.getElementById('t').value + document.querySelectorAll(':user-invalid, :user-valid').length"))
            .Should().Be("0");
    }

    [Test]
    public async Task ACommittedChangeMovesTheBoxesInTheSameTurn()
    {
        await using var fixture = await LoopbackPage.CreateAsync();
        await fixture.Page.SetContentAsync("""
            <style>#t:user-invalid { display: none }</style><input id=t pattern=a><input id=last>
            """);
        await fixture.Page.TypeAsync("#t", "b");
        (await fixture.Page.EvaluateAsync<string>("""
            (() => {
                const read = () => document.getElementById('t').getClientRects().length;
                const seen = [read()];
                document.getElementById('t').addEventListener('change', () => seen.push(read()));
                document.getElementById('last').focus();
                seen.push(read());
                return seen.join();
            })()
            """)).Should().Be("1,0,0");
    }

    [Test]
    public async Task AStyleSheetSeesTheFlagChangeInTheSameTurn()
    {
        await using var fixture = await LoopbackPage.CreateAsync();
        await fixture.Page.SetContentAsync("""
            <style>#t { color: rgb(1, 1, 1) } #t:user-invalid { color: rgb(2, 2, 2) } #t:user-valid { color: rgb(3, 3, 3) }</style>
            <form id=f><input id=t required></form>
            """);
        (await fixture.Page.EvaluateAsync<string>("""
            (() => {
                const form = document.getElementById('f'), t = document.getElementById('t');
                const read = () => getComputedStyle(t).color.replace(/\D+(\d).*/, '$1');
                form.addEventListener('submit', e => e.preventDefault());
                const seen = [read()];
                form.requestSubmit(); seen.push(read());
                t.value = 'x'; seen.push(read());
                form.reset(); seen.push(read());
                return seen.join();
            })()
            """)).Should().Be("1,2,3,1");
    }
}
