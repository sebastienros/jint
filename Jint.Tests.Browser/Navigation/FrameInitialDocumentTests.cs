namespace Jint.Tests.Browser.Navigation;

/// <summary>
/// The document that a frame shows while the document of its <c>src</c> is fetched. HTML creates it with the frame
/// (<a href="https://html.spec.whatwg.org/multipage/document-sequences.html#create-a-new-child-navigable">create a new child
/// navigable</a>), so a task that runs during the fetch finds one.
/// </summary>
public sealed class FrameInitialDocumentTests
{
    [TestCase("frame.contentDocument.URL", "about:blank")]
    [TestCase("frame.contentDocument.readyState", "complete")]
    [TestCase("frame.contentDocument.compatMode", "BackCompat")]
    [TestCase("frame.contentDocument.documentElement.outerHTML", "<html><head></head><body></body></html>")]
    [TestCase("frame.contentDocument.referrer === location.href", "true")]
    [TestCase("frame.contentDocument.baseURI === document.baseURI", "true")]
    [TestCase("frame.contentWindow.document === frame.contentDocument", "true")]
    [TestCase("frame.contentWindow.location.href", "about:blank")]
    [TestCase("frame.contentWindow.origin === origin", "true")]
    [TestCase("frame.contentWindow.parent === window", "true")]
    [TestCase("frames.length === 1 && frames[0] === frame.contentWindow", "true")]
    public async Task ATaskDuringTheFetchFindsAnEmptyDocument(string look, string expected)
        => (await LoadAsync($"heard.push({look})")).Should().Be(expected + ",load,child");

    [Test]
    public async Task TheDocumentThatArrivesReplacesIt()
        => (await LoadAsync("""
            const initial = frame.contentDocument;
            initial.body.textContent = 'initial';
            frame.addEventListener('load', () => heard.push(initial !== frame.contentDocument, initial.defaultView));
            """)).Should().Be("load,true,,child");

    [Test]
    public async Task AFrameInsideItLoads()
        => (await LoadAsync("""
            const inner = frame.contentDocument.createElement('iframe');
            inner.srcdoc = 'inner';
            frame.contentDocument.body.append(inner);
            heard.push(inner.contentDocument.body.textContent, frame.contentWindow.length);
            """)).Should().Be("inner,1,load,child");

    [Test]
    public async Task ANavigationDuringTheFetchReplacesTheRequest()
        => (await LoadAsync("frame.contentWindow.location = '/other'")).Should().Be("load,other");

    // The older answer is there before the script ends, and so before the task of the navigation: arrived() waits for it. The
    // script behind the frame runs when the navigation has ended, and the page loads after both.
    [TestCase("frame.contentWindow.location = '/other'; arrived()", "behind other,load,other,page")]
    [TestCase("frame.contentWindow.location = '/child?2'; frame.contentWindow.location = '/other'; arrived()", "behind other,load,other,page")]
    [TestCase("frame.contentWindow.location = '/child?2'; frame.src = '/other'; arrived()", "behind other,load,other,page")]
    [TestCase("frame.contentWindow.location = 'mailto:a@example.test'; arrived()", "behind ,load,,page")]
    [TestCase("frame.contentWindow.location = 'javascript:1'; arrived()", "behind ,load,,page")]
    [TestCase("frame.src = 'mailto:a@example.test'; arrived()", "behind ,load,,page")]
    [TestCase("frame.contentWindow.location = '/other'; frame.src = 'mailto:a@example.test'; arrived()", "behind ,load,,page")]
    [TestCase("frame.src = '/other'; arrived()", "behind ,load,,page", 1)]
    [TestCase("frame.contentWindow.location = '/other'; arrived(); frame.remove()", "behind none,none,page")]
    [TestCase("frame.contentWindow.location = '/other'; arrived(); frame.remove(); document.body.append(frame)", "behind child,load,child,page")]
    [TestCase("frame.contentWindow.location = '/other'; arrived()", "behind ,load,,page", 1)]
    public async Task ANavigationEndsTheRequestInTheCall(string script, string expected, int limit = 16)
    {
        var hold = new ResponseHold();
        await using var fixture = await LoopbackPage.CreateAsync(server => server
                .Map("/child", _ => LoopbackResponse.Html("child").HeldBy(hold))
                .MapHtml("/other", "other")
                .MapHtml("/", $$"""
                    <body><script>
                        const heard = [];
                        const text = () => document.getElementById('frame')?.contentDocument.body.textContent ?? 'none';
                        addEventListener('load', () => heard.push(text(), 'page'));
                        setTimeout(() => {
                            const frame = document.getElementById('frame');
                            try { {{script}} } catch (e) { heard.push(e.message); }
                        }, 0);
                    </script>
                    <iframe id=frame src=/child onload="heard.push('load')"></iframe>
                    <script>heard.push('behind ' + text())</script>
                    """),
            configureBrowser: options => options.MaxFrameDocuments = limit);
        fixture.LetScriptWaitForArrival(hold);
        await fixture.Page.NavigateAsync(fixture.Url("/")).WaitAsync(Jint.Tests.TestBudgets.WedgeCeiling);

        (await fixture.Page.EvaluateAsync<string>("heard.join()")).Should().Be(expected);
        fixture.Page.Errors.Should().HaveCount(script.Contains(':', StringComparison.Ordinal) ? 1 : 0);
    }

    /// <summary>
    /// An answer that is no document leaves the frame as it is and fires nothing:
    /// https://html.spec.whatwg.org/multipage/browsing-the-web.html#attempt-to-populate-the-history-entry's-document
    /// </summary>
    [TestCase(204, null, false)]
    [TestCase(205, null, false)]
    [TestCase(200, "attachment", false)]
    [TestCase(200, "Attachment ; filename=\"a b\".html", false)]
    [TestCase(200, "inline; filename=attachment", true)]
    [TestCase(200, null, true)]
    public async Task AnAnswerThatIsNoDocumentLeavesTheFrameAsItIs(int status, string? disposition, bool shown)
    {
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/child", "child")
            .Map("/answer", _ =>
            {
                var answer = new LoopbackResponse { Status = status, Body = status == 200 ? "answer" : "" }.With("Content-Type", "text/html");
                return disposition is null ? answer : answer.With("Content-Disposition", disposition);
            })
            .MapHtml("/", """
                <script>const heard = []; addEventListener('load', () => heard.push('page'));</script>
                <iframe id=first src=/answer onload="heard.push('first')"></iframe>
                <iframe id=second src=/child onload="heard.push('second')"></iframe>
                """));
        await fixture.Page.NavigateAsync(fixture.Url("/")).WaitAsync(Jint.Tests.TestBudgets.WedgeCeiling);
        await fixture.Page.EvaluateAsync("old = second.contentDocument; second.contentWindow.location = '/answer'");
        (await fixture.Page.WaitForIdleAsync(Jint.Tests.TestBudgets.WedgeCeiling)).Should().BeTrue();

        (await fixture.Page.EvaluateAsync<string>(
            "[heard, first.contentDocument.URL === 'about:blank', first.contentDocument.body.textContent, second.contentDocument === old, second.contentDocument.body.textContent].join()"))
            .Should().Be(shown ? "first,second,page,second,false,answer,false,answer" : "second,page,true,,true,child");
        fixture.Server.Received.Count(static request => request.Path == "/answer").Should().Be(2);
        fixture.Page.Errors.Should().HaveCount(!shown && disposition is not null ? 2 : 0);
    }

    [Test]
    public async Task AFrameThatLeavesDuringTheFetchHasNone()
        => (await LoadAsync("frame.remove(); heard.push(frame.contentDocument, frames.length)")).Should().Be(",0,none");

    // The origin of a sandboxed frame is opaque from its first document on.
    [Test]
    public async Task TheDocumentOfASandboxedFrameStaysHidden()
        => (await LoadAsync("heard.push(frame.contentDocument, frames.length)", "sandbox")).Should().Be(",1,load,none");

    [Test]
    public async Task ItDoesNotCountAgainstTheLimit()
        => (await LoadAsync("heard.push(frame.contentDocument !== null)", limit: 1)).Should().Be("true,load,child");

    /// <summary>
    /// Runs <paramref name="script"/> in a timer while the document of a frame is on its way, and answers what it heard, the
    /// <c>load</c> events of the frame and the text of its document at the end.
    /// </summary>
    private static async Task<string?> LoadAsync(string script, string attributes = "", int limit = 16)
    {
        var hold = new ResponseHold();
        await using var fixture = await LoopbackPage.CreateAsync(server => server
                .Map("/child", _ => LoopbackResponse.Html("child").HeldBy(hold))
                .MapHtml("/other", "other")
                .MapHtml("/", $$"""
                    <script>
                        const heard = [];
                        setTimeout(() => {
                            const frame = document.getElementById('frame');
                            try { {{script}} } catch (e) { heard.push(e.message); }
                            release();
                        }, 0);
                    </script>
                    <iframe id=frame src=/child {{attributes}} onload="heard.push('load')"></iframe>
                    """),
            configureBrowser: options => options.MaxFrameDocuments = limit);
        fixture.LetScriptRelease(hold);
        await fixture.Page.NavigateAsync(fixture.Url("/")).WaitAsync(Jint.Tests.TestBudgets.WedgeCeiling);
        fixture.Page.Errors.Should().BeEmpty();
        return await fixture.Page.EvaluateAsync<string>(
            "[...heard, document.getElementById('frame')?.contentDocument?.body.textContent ?? 'none'].join()");
    }
}
