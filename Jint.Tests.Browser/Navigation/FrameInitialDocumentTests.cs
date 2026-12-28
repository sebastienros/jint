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
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var fixture = await LoopbackPage.CreateAsync(server => server
                .Map("/child", _ => new LoopbackResponse
                {
                    Body = "child",
                    WriteBodyAsync = async (stream, token) =>
                    {
                        await released.Task.WaitAsync(token);
                        await stream.WriteAsync("child"u8.ToArray(), token);
                    },
                }.With("Content-Type", "text/html"))
                .MapHtml("/other", "other")
                .Map("/release", _ =>
                {
                    released.TrySetResult();
                    return LoopbackResponse.Bytes("", "text/plain");
                })
                .MapHtml("/", $$"""
                    <script>
                        const heard = [];
                        setTimeout(() => {
                            const frame = document.getElementById('frame');
                            try { {{script}} } catch (e) { heard.push(e.message); }
                            fetch('/release');
                        }, 0);
                    </script>
                    <iframe id=frame src=/child {{attributes}} onload="heard.push('load')"></iframe>
                    """),
            configureBrowser: options => options.MaxFrameDocuments = limit);
        try
        {
            await fixture.Page.NavigateAsync(fixture.Url("/")).WaitAsync(Jint.Tests.TestBudgets.WedgeCeiling);
            fixture.Page.Errors.Should().BeEmpty();
            return await fixture.Page.EvaluateAsync<string>(
                "[...heard, document.getElementById('frame')?.contentDocument?.body.textContent ?? 'none'].join()");
        }
        finally
        {
            released.TrySetResult();
        }
    }
}
