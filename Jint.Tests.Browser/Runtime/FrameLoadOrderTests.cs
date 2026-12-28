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

    // The frames behind load before the wait and not in the start of a task, which would wait for their scripts then.
    [TestCase("<link rel=stylesheet href=/slow.css>")]
    [TestCase("<script src=/slow.js></script>")]
    public async Task ATaskDoesNotWaitForTheFramesBehind(string wait)
        => (await LoadAsync($$"""
            <script>setTimeout(() => heard.push('first ' + length), 0); setTimeout(() => heard.push('second'), 1);</script>
            <iframe id=a srcdoc="{{wait}}"></iframe>
            <iframe id=b srcdoc="{{wait}}"></iframe>
            """)).Should().StartWith("first 2,second,");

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
            <iframe id=b srcdoc="<script>parent.heard.push('b')</script>"></iframe>
            """)).Should().Be("b,added true,slow,load a,load b");

    // A style sheet is fetched while the records of the parser are drained, and the task that runs in between finds the frame
    // behind this one.
    [Test]
    public async Task ATaskDuringTheFetchOfAStyleSheetInTheFirstFrameFindsTheSecond(
        [Values(
            "<link rel=stylesheet href=/slow.css>",
            "<link rel=stylesheet href=/import.css>",
            "<style>@import '/slow.css';</style>",
            "<link rel=stylesheet href=/slow.css><link rel=stylesheet href=/slow.css?2><p>after",
            "<iframe srcdoc='<p>inside'></iframe><link rel=stylesheet href=/slow.css>",
            "<iframe srcdoc='<link rel=stylesheet href=/slow.css>'></iframe>")] string first,
        [Values("srcdoc=\"<p>b<script>onmessage = e => parent.heard.push(e.data)</script>\"", "src=/b")] string second)
        => (await LoadWithStyleSheetAsync($$"""
            <iframe id=a srcdoc="{{first}}"></iframe>
            <iframe id=b {{second}}></iframe>
            """, """
            const b = document.getElementById('b');
            heard.push(`${b.contentDocument?.body?.textContent.trim()[0]} ${b.contentWindow === frames[1]} ${length}`);
            b.contentWindow.postMessage('posted', '*');
            """)).Should().Be("b true 2,posted,load a,load b,sheets " + (first.Contains("?2") ? 2 : 1));

    // Both frames behind the first wait for the same fetch.
    [Test]
    public async Task EveryFrameWithAStyleSheetLetsTheTaskFindTheNext()
        => (await LoadWithStyleSheetAsync("""
            <iframe id=a srcdoc="<link rel=stylesheet href=/slow.css>"></iframe>
            <iframe id=b srcdoc="<link rel=stylesheet href=/slow.css?2>"></iframe>
            <iframe id=c srcdoc="<link rel=stylesheet href=/slow.css?3>"></iframe>
            """, """
            heard.push([...document.querySelectorAll('iframe')].map(frame => !!frame.contentDocument) + ' ' + length);
            """)).Should().Be("true,true,true 3,load a,load b,load c,sheets 3");

    // What the task changes in the first document is behind the style sheet in the order of the changes.
    [TestCase("const added = first.createElement('iframe'); added.onload = () => heard.push('load added'); first.body.append(added)", "load added,load a,load b,sheets 2")]
    [TestCase("const late = first.getElementById('late'); late.remove(); heard.push(first.styleSheets.length)", "0,load a,load b,sheets 1")]
    [TestCase("first.head.firstChild.remove(); heard.push('removed')", "removed,load a,load b,sheets 1")]
    [TestCase("const a = document.getElementById('a'); a.remove(); heard.push(length)", "1,load b")]
    public async Task ATaskCanChangeTheFirstFrameDuringTheFetchOfItsStyleSheet(string change, string expected)
        => (await LoadWithStyleSheetAsync("""
            <iframe id=a srcdoc="<link rel=stylesheet href=/slow.css><body><link id=late rel=stylesheet href=/slow.css?2>"></iframe>
            <iframe id=b srcdoc="<p>b"></iframe>
            """, $"const first = frames[0].document; {change};")).Should().Be(expected);

    /// <summary>
    /// Loads a page with <paramref name="frames"/>, runs <paramref name="task"/> once while a style sheet is fetched, and
    /// answers what was heard.
    /// </summary>
    private static async Task<string?> LoadWithStyleSheetAsync(string frames, string task)
    {
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/b", "<p>b<script>onmessage = e => parent.heard.push(e.data)</script>")
            .Map("/import.css", static _ => new LoopbackResponse { Body = "@import '/slow.css';" }.With("Content-Type", "text/css"))
            .Map("/slow.css", _ => new LoopbackResponse
            {
                Body = "p { color: red }",
                WriteBodyAsync = async (stream, token) =>
                {
                    await released.Task.WaitAsync(token);
                    await stream.WriteAsync("p { color: red }"u8.ToArray(), token);
                },
            }.With("Content-Type", "text/css"))
            .MapHtml("/", $$"""
                <script>
                    globalThis.heard = [];
                    document.addEventListener('load', e => e.target.id && heard.push('load ' + e.target.id), true);
                    setTimeout(function look() {
                        // The document of a frame with src is fetched too, and the frame shows about:blank meanwhile.
                        const url = document.getElementById('b')?.contentDocument?.URL ?? 'about:blank';
                        if (url === 'about:blank' && performance.now() < 5000) return setTimeout(look, 0);
                        try { {{task}} } catch (e) { heard.push(e.message); }
                        setTimeout(release, 20);
                    }, 0);
                </script>{{frames}}
                """));
        fixture.Page.Observe(new ReleaseObserver(released));
        try
        {
            await fixture.Page.NavigateAsync(fixture.Url("/")).WaitAsync(Jint.Tests.TestBudgets.WedgeCeiling);
            fixture.Page.Errors.Should().BeEmpty();
            return await fixture.Page.EvaluateAsync<string>("""
                (() => {
                    const count = view => Array.from(view).reduce((sum, inner) => sum + count(inner), view.document.styleSheets.length);
                    return heard.concat(document.getElementById('a') ? 'sheets ' + count(window) : []).join();
                })()
                """);
        }
        finally
        {
            released.TrySetResult();
        }
    }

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
            .Map("/slow.css", static _ => new LoopbackResponse
            {
                Body = "p { color: red }",
                WriteBodyAsync = static async (stream, token) =>
                {
                    await Task.Delay(100, token);
                    await stream.WriteAsync("p { color: red }"u8.ToArray(), token);
                },
            }.With("Content-Type", "text/css"))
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
