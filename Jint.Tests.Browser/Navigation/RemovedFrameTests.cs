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

    // https://html.spec.whatwg.org/multipage/links.html#cannot-navigate
    [Test]
    public async Task ALinkInTheDocumentOfARemovedFrameDoesNotNavigate(
        [Values("a", "area")] string name,
        [Values("frame.remove()", "holder.remove()", "other.body.append(frame)", "frame.srcdoc = 'x'")] string leave)
        => (await RunAsync($$"""
            const link = inner.body.appendChild(inner.createElement('{{name}}'));
            link.href = '/x';
            link.click();
            {{leave}};
            link.click();
            """)).Should().Be("navigate");

    // A link that is in no tree works for the web's sake, an area does not.
    [TestCase("document.createElement('a')", "navigate")]
    [TestCase("document.createElement('area')", "")]
    [TestCase("other.body.appendChild(other.createElement('a'))", "")]
    [TestCase("other.createElement('a')", "")]
    public async Task ALinkNavigatesFromAFullyActiveDocumentOnly(string link, string expected)
        => (await RunAsync($$"""
            const link = {{link}};
            link.href = 'https://example.org/x';
            link.click();
            """)).Should().Be(expected);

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

    // Nothing watches the document of a frame that is gone, so the frame inside leaves it without a notice.
    [TestCase("frame.remove(); document.body.append(nested)")]
    [TestCase("frame.srcdoc = '<p>two'; document.body.append(nested)")]
    [TestCase("frame.srcdoc = '<p>two'; frame.contentDocument.body.append(nested)")]
    [TestCase("frame.remove(); nested.remove(); document.body.append(nested)")]
    public async Task AFrameThatLeavesADeadDocumentHasANewDocument(string move)
    {
        var heard = await RunAsync($$"""
            const nested = inner.createElement('iframe');
            inner.body.append(nested);
            const old = nested.contentDocument;
            {{move}};
            const next = nested.contentDocument;
            next.body.innerHTML = '<form action=/go></form>';
            next.forms[0].requestSubmit();
            heard.push(next === old, next.defaultView === nested.contentWindow, old.defaultView);
            nested.srcdoc = '<script>top.ran = true</script>';
            heard.push(window.ran);
            """);

        heard.Should().Be("navigate,false,true,,true");
    }

    // The fetch of the frame inside belongs to the dead document. The page asks for the document again.
    [Test]
    public async Task AFrameThatLeavesADeadDocumentDuringItsFetchLoadsAgain()
    {
        var heard = await LoadAsync("outer.remove(); document.body.append(nested); heard.push(nested.contentDocument?.body.textContent)",
            "<iframe id=outer srcdoc='<iframe src=/slow></iframe>'></iframe>",
            "nested = outer.contentDocument?.querySelector('iframe')");

        heard.Should().Be("slow,slow,true");
    }

    [TestCase("frame.remove()")]
    [TestCase("holder.remove()")]
    [TestCase("holder.textContent = ''")]
    [TestCase("host.remove()")]
    public async Task AFrameIsGoneAtOnceWhileAStyleSheetLoads(string leave)
    {
        var heard = await LoadAsync($$"""
            const inner = frame.contentDocument;
            inner.body.innerHTML = '<form action=/go></form><div popover></div>';
            {{leave}};
            heard.push(frame.contentDocument);
            inner.forms[0].requestSubmit();
            try { inner.querySelector('div').showPopover(); heard.push('shown'); } catch (e) { heard.push(e.name); }
            """,
            """
            <div id=host></div>
            <script>
                const holder = document.createElement('div'), frame = document.createElement('iframe');
                (LEAVE === 'host.remove()' ? host.attachShadow({ mode: 'open' }) : document.body).append(holder);
                holder.append(frame);
            </script>
            <link rel=stylesheet href=/slow.css>
            """.Replace("LEAVE", $"\"{leave}\"", StringComparison.Ordinal));

        heard.Should().Be(",InvalidStateError");
    }

    /// <summary>
    /// Loads a page and runs a script in a timer, in the middle of the parse, as soon as <paramref name="ready"/>. What the
    /// parse waits for is released first, because the script can ask for it again and wait for it too. The page takes
    /// the answer only when the script has ended, or waits.
    /// </summary>
    private static async Task<string?> LoadAsync(string script, string markup, string ready = "true")
    {
        var hold = new ResponseHold();
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .Map("/slow", _ => LoopbackResponse.Html("slow").HeldBy(hold))
            .Map("/slow.css", _ => LoopbackResponse.Css("slow").HeldBy(hold))
            .MapHtml("/page", $$"""
                <body><script>
                    const heard = [];
                    let nested;
                    navigation.addEventListener('navigate', event => { heard.push('navigate'); event.preventDefault(); });
                    setTimeout(function look() {
                        if (!({{ready}})) return setTimeout(look, 0);
                        release();
                        {{script}}
                    }, 0);
                </script>
                {{markup}}
                """),
            configureBrowser: options => options.ConfigureEngine(engineOptions =>
                engineOptions.Configure(engine => engine.SetValue("release", hold.Release))));
        await fixture.Page.NavigateAsync(fixture.Url("/page"));
        fixture.Page.Errors.Should().BeEmpty();
        return await fixture.Page.EvaluateAsync<string>(
            "(nested && heard.push(nested.contentDocument.body.textContent, nested.contentDocument.defaultView === nested.contentWindow), heard.join())");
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
