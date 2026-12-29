using Jint.Browser;

namespace Jint.Tests.Browser.Navigation;

using Browser = global::Jint.Browser.Browser;

/// <summary>
/// The document of a <c>frame</c> in a <c>frameset</c>:
/// <a href="https://html.spec.whatwg.org/multipage/obsolete.html#frames">HTML gives it a child navigable</a> as it gives an
/// <c>iframe</c> one.
/// </summary>
public sealed class FramesetTests
{
    private const string TwoFrames = "<frameset cols='50%,50%'><frame name=left src=/a><frame name=right src=/b></frameset>";

    [Test]
    public async Task EachFrameHasItsDocumentAndItsWindow()
    {
        (await RunAsync(TwoFrames, """
            const [first, second] = document.querySelectorAll('frame');
            heard.push(first.contentDocument.body.textContent, second.contentDocument.body.textContent, length);
            heard.push(window[0] === first.contentWindow, frames[1] === second.contentWindow, first.contentWindow !== window);
            heard.push(left === first.contentWindow, frames.right === second.contentWindow);
            heard.push(left.parent === window, left.top === window, left.frameElement === first, left.name, left.location.pathname);
            """)).Should().Be("a,b,2,true,true,true,true,true,true,true,true,left,/a");
    }

    [Test]
    public async Task TheLoadOfEachFrameComesBeforeThatOfTheWindow()
    {
        (await RunAsync("""
            <script>var order = []; addEventListener('load', () => order.push('window'));</script>
            <frameset><frame src=/a onload="order.push('a')"><frame src=/b onload="order.push('b')"></frameset>
            """, "heard.push(...order);")).Should().Be("a,b,window");
    }

    [Test]
    public async Task AScriptInAFrameRuns()
    {
        (await RunAsync("<frameset><frame src=/script></frameset>", "heard.push(window.ran, frames[0].ran);")).Should().Be("inside,true");
    }

    [Test]
    public async Task AFrameWithoutASourceHasAnEmptyDocument([Values("", " src=''", " src=about:blank")] string source)
    {
        (await RunAsync($"<frameset><frame{source}></frameset>", """
            const inner = frames[0].document;
            heard.push(inner.URL, inner.body.childNodes.length, inner.defaultView === frames[0]);
            """)).Should().Be("about:blank,0,true");
    }

    /// <summary>Only an <c>iframe</c> has these attributes.</summary>
    [Test]
    public async Task TheAttributesOfAnIframeMeanNothingOnAFrame()
    {
        (await RunAsync("<frameset><frame srcdoc='<p>srcdoc' sandbox src=/script></frameset>",
            "heard.push(window.ran, frames[0].location.pathname, frames[0].origin === origin);")).Should().Be("inside,/script,true");
    }

    [Test]
    public async Task ANewSourceLoadsAnotherDocument()
    {
        (await RunAsync(TwoFrames, """
            const frame = document.querySelector('frame'), old = frame.contentDocument;
            frame.src = 'about:blank';
            heard.push(frame.contentDocument !== old, frame.contentDocument.URL, left.document === frame.contentDocument, length);
            """)).Should().Be("true,about:blank,true,2");
    }

    [Test]
    public async Task ARemovedFrameLosesItsDocumentAndGetsANewOneWhenItComesBack()
    {
        (await RunAsync("<frameset><frame name=left><frame name=right></frameset>", """
            const frame = document.querySelector('frame'), old = frame.contentDocument;
            frame.remove();
            heard.push(frame.contentDocument, frame.contentWindow, old.defaultView, length, window.left, window[0] === right);
            document.body.append(frame);
            heard.push(frame.contentDocument !== old, frame.contentWindow === left, length, window[1] === left);
            """)).Should().Be(",,,1,,true,true,true,2,true");
    }

    /// <summary>The element makes the navigable, not the frameset around it.</summary>
    [Test]
    public async Task AFrameThatScriptPutsIntoABodyHasADocumentToo()
    {
        (await RunAsync("<body></body>", """
            const frame = document.createElement('frame');
            heard.push(frame.contentDocument, frame.contentWindow);
            document.body.append(frame);
            heard.push(frame.contentDocument.URL, frames[0] === frame.contentWindow);
            """)).Should().Be(",,about:blank,true");
    }

    [Test]
    public async Task TheDocumentsOfFramesCountForTheLimit()
    {
        await using var browser = new Browser(new BrowserOptions { MaxFrameDocuments = 1 });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<frameset><frame><frame></frameset>");

        (await page.EvaluateAsync<string>(
            "[...document.querySelectorAll('frame')].map(f => f.contentDocument === null).concat(length).join()")).Should().Be("false,true,1");
    }

    /// <summary>https://html.spec.whatwg.org/multipage/obsolete.html#htmlframeelement</summary>
    [Test]
    public async Task TheInterfaceHasTheMembersOfTheStandardInItsOrder()
    {
        (await RunAsync("<body></body>", """
            heard.push(...Object.keys(HTMLFrameElement.prototype));
            for (const name of ['contentDocument', 'contentWindow']) heard.push(Object.getOwnPropertyDescriptor(HTMLFrameElement.prototype, name).set);
            """)).Should().Be("name,scrolling,src,frameBorder,longDesc,noResize,contentDocument,contentWindow,marginHeight,marginWidth,,");
    }

    private static async Task<string?> RunAsync(string markup, string script)
    {
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/page", markup)
            .MapHtml("/a", "a")
            .MapHtml("/b", "b")
            .MapHtml("/script", "<script>ran = true; top.ran = 'inside';</script>"));
        await fixture.Page.NavigateAsync(fixture.Url("/page"));

        var result = await fixture.Page.EvaluateAsync<string>($$"""
            (() => {
                const heard = [];
                {{script}}
                return heard.join();
            })()
            """);
        fixture.Page.Errors.Should().BeEmpty();
        return result;
    }
}
