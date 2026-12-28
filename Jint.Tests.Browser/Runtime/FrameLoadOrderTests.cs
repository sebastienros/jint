using Jint.Browser.Runtime;
using Jint.Tests.Browser.Navigation;

namespace Jint.Tests.Browser.Runtime;

/// <summary>
/// Frames that one step of the parser inserts together. HTML creates the document of a frame with the frame
/// (<a href="https://html.spec.whatwg.org/multipage/document-sequences.html#create-a-new-child-navigable">create a new child
/// navigable</a>), so no task runs between the two. Here the frames load one after the other, and each waits until the one
/// before it has parsed.
/// </summary>
public sealed class FrameLoadOrderTests
{
    [TestCase("")]
    [TestCase("src=about:blank")]
    [TestCase("srcdoc='<p>first'")]
    [TestCase("srcdoc='<script></script><p>first'")]
    public async Task ATimerDuringTheFetchOfTheSecondFrameFindsTheBodyOfTheFirst(string first)
    {
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .Map("/child", _ => new LoopbackResponse
            {
                Body = "<p>child",
                WriteBodyAsync = async (stream, token) =>
                {
                    await released.Task.WaitAsync(token);
                    await stream.WriteAsync("<p>child"u8.ToArray(), token);
                },
            }.With("Content-Type", "text/html"))
            .MapHtml("/", $$"""
                <script>
                    let ticks = 0;
                    const states = new Set(), timer = setInterval(() => {
                        const inner = document.getElementById('o')?.contentDocument;
                        if (inner) states.add(inner.body ? 'body' : 'no body');
                        if (inner?.body || ++ticks === 50) { clearInterval(timer); release(); }
                    }, 0);
                </script>
                <iframe id=o {{first}}></iframe><iframe id=f src=/child></iframe>
                """));
        fixture.Page.Observe(new ReleaseObserver(released));
        try
        {
            await fixture.Page.NavigateAsync(fixture.Url("/")).WaitAsync(Jint.Tests.TestBudgets.WedgeCeiling);
            (await fixture.Page.EvaluateAsync<string>("[...states].join() + ' ' + document.getElementById('f').contentDocument.body.textContent"))
                .Should().Be("body child");
            fixture.Page.Errors.Should().BeEmpty();
        }
        finally
        {
            released.TrySetResult();
        }
    }

    [Test]
    public async Task FramesRunTheirScriptsAndLoadInTheOrderOfTheDocument()
        => (await LoadAsync("""
            <iframe id=a srcdoc="<script>parent.heard.push('a')</script>"></iframe>
            <iframe id=b srcdoc="<script>parent.heard.push('b')</script>"></iframe>
            <iframe id=c srcdoc="<script>parent.heard.push('c')</script>"></iframe>
            """)).Should().Be("a,b,c,load a,load b,load c");

    // Its document is not the one of a browser, which shows about:blank here until the frame has loaded.
    [TestCase("parent.document.getElementById('b').contentDocument.body")]
    [TestCase("parent.document.getElementById('b').contentWindow.document.body")]
    [TestCase("parent.frames[1].document.body")]
    [TestCase("parent.second.document.body")]
    [TestCase("parent.length === 2")]
    public async Task AScriptOfTheFirstFrameFindsTheSecond(string look)
        => (await LoadAsync($$"""
            <iframe id=a srcdoc="<script>parent.heard.push('found ' + !!({{look}}))</script>"></iframe>
            <iframe id=b name=second srcdoc="<p>b"></iframe>
            """)).Should().Be("found true,load a,load b");

    // The frame inside belongs to the parse of the first one, so it does not wait behind the second.
    [Test]
    public async Task AFrameInsideTheFirstLoadsBeforeTheSecond()
        => (await LoadAsync("""
            <iframe id=a srcdoc="<iframe srcdoc='<script>parent.parent.heard.push(`inside`)</script>'></iframe><script>parent.heard.push('a')</script>"></iframe>
            <iframe id=b srcdoc="<script>parent.heard.push('b')</script>"></iframe>
            """)).Should().Be("inside,a,b,load a,load b");

    // The task finds the second frame loaded too: the wait for the script of the first one does not hold it back.
    [Test]
    public async Task AFrameThatATimerInsertsDuringTheParseOfTheFirstHasItsDocumentAtOnce()
        => (await LoadAsync("""
            <script>
                setTimeout(function look() {
                    if (!document.getElementById('a')?.contentDocument) return setTimeout(look, 0);
                    const added = document.createElement('iframe');
                    document.body.append(added);
                    heard.push('added ' + !!added.contentDocument?.body);
                }, 0);
            </script>
            <iframe id=a srcdoc="<script src=/slow.js></script>"></iframe>
            <iframe id=b src=/b></iframe>
            """)).Should().Be("b,added true,slow,load a,load b");

    /// <summary>Loads a page with <paramref name="frames"/> and answers what ran, in order.</summary>
    private static async Task<string?> LoadAsync(string frames)
    {
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/b", "<script>parent.heard.push('b')</script>")
            .Map("/slow.js", static _ => new LoopbackResponse
            {
                Body = "parent.heard.push('slow')",
                WriteBodyAsync = static async (stream, token) =>
                {
                    await Task.Delay(100, token);
                    await stream.WriteAsync("parent.heard.push('slow')"u8.ToArray(), token);
                },
            }.With("Content-Type", "text/javascript"))
            .MapHtml("/", $$"""
                <script>
                    globalThis.heard = [];
                    document.addEventListener('load', e => e.target.id && heard.push('load ' + e.target.id), true);
                </script>{{frames}}
                """));
        await fixture.Page.NavigateAsync(fixture.Url("/")).WaitAsync(Jint.Tests.TestBudgets.WedgeCeiling);
        fixture.Page.Errors.Should().BeEmpty();
        return await fixture.Page.EvaluateAsync<string>("heard.join()");
    }

    private sealed class ReleaseObserver(TaskCompletionSource released) : IPageObserver
    {
        public void DocumentCreated(PageRuntime runtime, string loaderId)
            => runtime.Engine.SetValue("release", (Action) (() => released.TrySetResult()));
    }
}
