using Jint.Tests.Browser.Navigation;

namespace Jint.Tests.Browser.Runtime;

/// <summary>
/// Frames that one step of the parser inserts together. HTML creates the document of a frame with the frame
/// (<a href="https://html.spec.whatwg.org/multipage/document-sequences.html#create-a-new-child-navigable">create a new child
/// navigable</a>), so a task and a script of another frame find it with an empty <c>about:blank</c>. The frames load side by
/// side, and each is shown when its document has arrived.
/// </summary>
public sealed class FrameLoadOrderTests
{
    [TestCase("")]
    [TestCase("src=about:blank")]
    [TestCase("srcdoc='<p>first'")]
    [TestCase("srcdoc='<script></script><p>first'")]
    public async Task ATimerDuringTheFetchOfTheSecondFrameFindsTheBodyOfTheFirst(string first)
    {
        var hold = new ResponseHold();
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .Map("/child", _ => LoopbackResponse.Html("<p>child").HeldBy(hold))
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
        fixture.LetScriptRelease(hold);
        await fixture.Page.NavigateAsync(fixture.Url("/")).WaitAsync(Jint.Tests.TestBudgets.WedgeCeiling);
        (await fixture.Page.EvaluateAsync<string>("[...states].join() + ' ' + document.getElementById('f').contentDocument.body.textContent"))
            .Should().Be("body child");
        fixture.Page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task FramesRunTheirScriptsAndLoadInTheOrderOfTheDocument()
        => (await LoadAsync("""
            <iframe id=a srcdoc="<script>parent.heard.push('a')</script>"></iframe>
            <iframe id=b srcdoc="<script>parent.heard.push('b')</script>"></iframe>
            <iframe id=c srcdoc="<script>parent.heard.push('c')</script>"></iframe>
            """)).Should().Be("a,b,c,load a,load b,load c");

    // It shows about:blank until its own document has its turn.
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

    // A frame in a shadow root holds the load of the document around it, as one outside of a root does.
    [TestCase("<div><template shadowrootmode=open>", "</template></div>")]
    [TestCase("<div>", "</div>")]
    public async Task AFrameHearsItsLoadAfterTheFramesInItsDocument(string open, string close)
        => (await LoadAsync($$"""
            <iframe id=a srcdoc="{{open}}<iframe srcdoc='<p>' onload='parent.heard.push(`load inside`)'></iframe>{{close}}<script>onload = () => parent.heard.push('window a')</script>"></iframe>
            """)).Should().Be("load inside,window a,load a");

    // The listener of the inner frame navigates that frame again, once. The document around it waits for the end of that.
    [TestCase("inner.contentWindow.location = '/y'", "load inner,y,load inner,load a")]
    [TestCase("inner.contentWindow.location = 'mailto:a@example.test'", "load inner,load a")]
    [TestCase("inner.contentWindow.location = '/none'", "load inner,load a")]
    [TestCase("inner.contentWindow.location = '/y'; inner.remove()", "load inner,load a")]
    [TestCase("inner.contentWindow.location = '/y'", "load inner,load a", 2)]
    public async Task AFrameWaitsForAnInnerFrameThatNavigatesAgain(string navigate, string expected, int limit = 16)
    {
        await using var fixture = await LoopbackPage.CreateAsync(server => server
                .MapHtml("/y", "<script>top.heard.push('y')</script>")
                .MapHtml("/inner", "<p>inner")
                .Map("/none", static _ => new LoopbackResponse { Status = 204, Reason = "No Content" })
                .MapHtml("/a", $$"""
                    <script>
                        let loads = 0;
                        function loaded(inner) {
                            top.heard.push('load inner');
                            if (!loads++) { {{navigate}} }
                        }
                    </script><iframe src=/inner onload="loaded(this)"></iframe>
                    """)
                .MapHtml("/", """
                    <script>globalThis.heard = []; addEventListener('load', () => heard.push('page'));</script>
                    <iframe src=/a onload="heard.push('load a')"></iframe>
                    """),
            configureBrowser: options => options.MaxFrameDocuments = limit);
        await fixture.Page.NavigateAsync(fixture.Url("/")).WaitAsync(Jint.Tests.TestBudgets.WedgeCeiling);
        (await fixture.Page.EvaluateAsync<string>("heard.join()")).Should().Be(expected + ",page");
        fixture.Page.Errors.Should().HaveCount(navigate.Contains("mailto", StringComparison.Ordinal) ? 1 : 0);
    }

    // A limit ends the listener and nothing else: the frame, the one around it and the page hear the rest.
    [TestCase("", "while (true) {}", "")]
    [TestCase("<script>onload = () => { while (true) {} }</script>", "", "load inner,")]
    [TestCase("<script>addEventListener('DOMContentLoaded', () => { while (true) {} })</script>", "", "load inner,")]
    [TestCase("<script>document.onreadystatechange = () => { while (document.readyState === 'interactive') {} }</script>", "", "load inner,")]
    [TestCase("<script>document.onreadystatechange = () => { while (document.readyState === 'complete') {} }</script>", "", "load inner,")]
    [TestCase("<script>onpageshow = () => { while (true) {} }</script>", "", "load inner,")]
    public async Task ALimitInAListenerOfAFrameDoesNotEndTheLoad(string inner, string listener, string expected)
    {
        await using var fixture = await LoopbackPage.CreateAsync(server => server
                .MapHtml("/inner", "<p>inner" + inner)
                .MapHtml("/a", $"<iframe src=/inner onload=\"{listener}; top.heard.push('load inner')\"></iframe>")
                .MapHtml("/", """
                    <script>globalThis.heard = []; addEventListener('load', () => heard.push('page'));</script>
                    <iframe src=/a onload="heard.push('load a')"></iframe>
                    <iframe srcdoc="<p>b" onload="heard.push('load b')"></iframe>
                    """),
            configureBrowser: options => options.MaxTaskDuration = TimeSpan.FromMilliseconds(100));
        await fixture.Page.NavigateAsync(fixture.Url("/")).WaitAsync(Jint.Tests.TestBudgets.WedgeCeiling);
        (await fixture.Page.EvaluateAsync<string>("heard.join()")).Should().Be(expected + "load a,load b,page");
        fixture.Page.Errors.Should().ContainSingle().Which.Kind.Should().Be(global::Jint.Browser.PageErrorKind.BudgetExceeded);
    }

    // The frames behind load before the wait and not in the start of a task, which would wait for their scripts then.
    [TestCase("<link rel=stylesheet href=/slow.css>")]
    [TestCase("<script src=/slow.js></script>")]
    public async Task ATaskDoesNotWaitForTheFramesBehind(string wait)
        => (await LoadAsync($$"""
            <script>setTimeout(() => heard.push('first ' + length), 0); setTimeout(() => { heard.push('second'); release(); }, 1);</script>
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
                    release();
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

    // The change of src is handled when the style sheet has come. The navigation that the script asked for last counts.
    [TestCase("b.src = '/x'; b.contentWindow.location = '/y'", "y")]
    [TestCase("b.src = 'mailto:a@example.test'; b.contentWindow.location = '/y'", "y")]
    [TestCase("b.srcdoc = '<script>parent.heard.push(`x`)</' + 'script>'; b.contentWindow.location = '/y'", "y")]
    [TestCase("b.contentWindow.location = '/y'; b.src = '/x'", "x")]
    public async Task TheLastNavigationCountsDuringTheFetchOfAStyleSheet(string navigate, string expected)
    {
        var heard = await LoadWithStyleSheetAsync("""
            <iframe id=a srcdoc="<link rel=stylesheet href=/slow.css>"></iframe>
            <iframe id=b src=/b></iframe>
            """, $"const b = document.getElementById('b'); {navigate};");
        heard!.Split(',').Last(static entry => entry is "x" or "y").Should().Be(expected, heard);
    }

    /// <summary>
    /// Loads a page with <paramref name="frames"/>, runs <paramref name="task"/> once while a style sheet is fetched, and
    /// answers what was heard.
    /// </summary>
    private static async Task<string?> LoadWithStyleSheetAsync(string frames, string task)
    {
        var hold = new ResponseHold();
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/b", "<p>b<script>onmessage = e => parent.heard.push(e.data)</script>")
            .MapHtml("/x", "<script>parent.heard.push('x')</script>")
            .MapHtml("/y", "<script>parent.heard.push('y')</script>")
            .Map("/import.css", static _ => new LoopbackResponse { Body = "@import '/slow.css';" }.With("Content-Type", "text/css"))
            .Map("/slow.css", _ => LoopbackResponse.Css("p { color: red }").HeldBy(hold))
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
        fixture.LetScriptRelease(hold);
        await fixture.Page.NavigateAsync(fixture.Url("/")).WaitAsync(Jint.Tests.TestBudgets.WedgeCeiling);
        fixture.Page.Errors.Should().BeEmpty();
        return await fixture.Page.EvaluateAsync<string>("""
            (() => {
                const count = view => Array.from(view).reduce((sum, inner) => sum + count(inner), view.document.styleSheets.length);
                return heard.concat(document.getElementById('a') ? 'sheets ' + count(window) : []).join();
            })()
            """);
    }

    /// <summary>
    /// Loads a page with <paramref name="frames"/> and answers what ran, in order. <c>/slow.js</c> and <c>/slow.css</c> are
    /// held until a script calls <c>release()</c>.
    /// </summary>
    private static async Task<string?> LoadAsync(string frames)
    {
        var hold = new ResponseHold();
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/b", "<script>parent.heard.push('b')</script>")
            .Map("/slow.js", _ => LoopbackResponse.Script("parent.heard.push('slow')").HeldBy(hold))
            .Map("/slow.css", _ => LoopbackResponse.Css("p { color: red }").HeldBy(hold))
            .MapHtml("/", $$"""
                <script>
                    globalThis.heard = [];
                    document.addEventListener('load', e => e.target.id && heard.push('load ' + e.target.id), true);
                </script>{{frames}}
                """));
        fixture.LetScriptRelease(hold);
        await fixture.Page.NavigateAsync(fixture.Url("/")).WaitAsync(Jint.Tests.TestBudgets.WedgeCeiling);
        fixture.Page.Errors.Should().BeEmpty();
        return await fixture.Page.EvaluateAsync<string>("heard.join()");
    }
}
