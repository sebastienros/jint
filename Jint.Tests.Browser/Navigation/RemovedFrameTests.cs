namespace Jint.Tests.Browser.Navigation;

/// <summary>
/// The document of a frame that has left the page:
/// <a href="https://html.spec.whatwg.org/multipage/document-sequences.html#destroy-a-child-navigable">HTML destroys the child
/// navigable</a> with the element, so the document is not
/// <a href="https://html.spec.whatwg.org/multipage/document-sequences.html#fully-active">fully active</a> any more.
/// </summary>
public sealed class RemovedFrameTests
{
    [Test]
    public async Task AFormInTheDocumentOfARemovedFrameDoesNotNavigate(
        [Values("frame.remove()", "holder.remove()", "holder.textContent = ''", "other.body.append(frame)")] string leave,
        [Values("before", "submit", "formdata")] string when)
    {
        var heard = await RunAsync($$"""
            inner.body.innerHTML = '<form action=/go><input name=a></form>';
            const form = inner.querySelector('form');
            for (const type of ['submit', 'formdata']) form.addEventListener(type, () => heard.push(type));
            const leave = () => { {{leave}}; };
            if ('{{when}}' === 'before') leave(); else form.addEventListener('{{when}}', leave);
            form.requestSubmit();
            """);

        heard.Should().Be(when switch { "before" => "", "submit" => "submit", _ => "submit,formdata" });
    }

    [Test]
    public async Task APopoverInTheDocumentOfARemovedFrameDoesNotShow([Values("before", "beforetoggle")] string when)
    {
        var heard = await RunAsync($$"""
            inner.body.innerHTML = '<div popover></div>';
            const popover = inner.querySelector('div');
            if ('{{when}}' === 'before') frame.remove();
            else popover.addEventListener('beforetoggle', () => { heard.push('beforetoggle'); frame.remove(); });
            try { popover.showPopover(); heard.push('shown'); } catch (e) { heard.push(e.name); }
            heard.push(popover.matches(':popover-open'));
            """);

        heard.Should().Be(when == "before" ? "InvalidStateError,false" : "beforetoggle,InvalidStateError,false");
    }

    [Test]
    public async Task AFrameInsideARemovedFrameIsGoneWithIt()
    {
        var heard = await RunAsync("""
            const nested = inner.createElement('iframe');
            inner.body.append(nested);
            const deep = nested.contentDocument;
            deep.body.innerHTML = '<form action=/go></form>';
            frame.remove();
            deep.forms[0].requestSubmit();
            """);

        heard.Should().BeEmpty();
    }

    [Test]
    public async Task TheElementAndTheDocumentLetGoOfEachOther()
    {
        var heard = await RunAsync("""
            const view = frame.contentWindow;
            frame.remove();
            heard.push(frame.contentDocument, frame.contentWindow, inner.defaultView, frames.length, view.frameElement);
            """);

        heard.Should().Be(",,,0,");
    }

    [TestCase("frame.remove(); holder.append(frame)")]
    [TestCase("document.body.append(frame)")]
    public async Task AFrameThatComesBackHasANewDocument(string move)
    {
        var heard = await RunAsync($$"""
            {{move}};
            const next = frame.contentDocument;
            next.body.innerHTML = '<form action=/go></form>';
            next.forms[0].addEventListener('formdata', () => heard.push('formdata'));
            next.forms[0].requestSubmit();
            heard.push(next === inner, frames.length);
            """);

        heard.Should().Be("formdata,navigate,false,1");
    }

    private static async Task<string?> RunAsync(string script)
    {
        await using var fixture = await LoopbackPage.CreateAsync(static server => server
            .MapHtml("/page", "<div id=holder><iframe></iframe></div>"));
        await fixture.Page.NavigateAsync(fixture.Url("/page"));

        var result = await fixture.Page.EvaluateAsync<string>($$"""
            (() => {
                const holder = document.getElementById('holder'), frame = holder.firstChild, inner = frame.contentDocument, heard = [];
                const other = document.implementation.createHTMLDocument('');
                navigation.addEventListener('navigate', event => { heard.push('navigate'); event.preventDefault(); });
                {{script}}
                return heard.join();
            })()
            """);
        fixture.Page.Errors.Should().BeEmpty();
        return result;
    }
}
