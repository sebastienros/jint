using Jint.Tests.Browser.Navigation;

namespace Jint.Tests.Browser.Runtime;

/// <summary>
/// Several frames whose documents are on their way together. Each one is fetched as soon as the frame is inserted and runs its
/// scripts when it arrives (<a href="https://html.spec.whatwg.org/multipage/document-sequences.html#create-a-new-child-navigable">create
/// a new child navigable</a>, <a href="https://html.spec.whatwg.org/multipage/iframe-embed-object.html#process-the-iframe-attributes">process
/// the iframe attributes</a>). Until then the frame shows <c>about:blank</c>. Edge 159 answers the same, but for the last two tests.
/// </summary>
public sealed class FrameArrivalTests
{
    // Each answer comes when the script of the frame before it has run, so only the order of the answers can be heard.
    [Test]
    public async Task FramesRunTheirScriptsInTheOrderOfTheirAnswers([Values("a,b,c", "c,b,a", "b,c,a")] string order)
    {
        var names = order.Split(',');
        var holds = names.ToDictionary(static name => name, static _ => new ResponseHold());
        holds[names[0]].Release();
        var next = 0;
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .Map("/ran", _ =>
            {
                if (Interlocked.Increment(ref next) is var index && index < names.Length) holds[names[index]].Release();
                return LoopbackResponse.Text("");
            })
            .Map("/frame", request => LoopbackResponse.Html($"<script>parent.heard.push('{request.Query[2..]}'); fetch('/ran')</script>")
                .HeldBy(holds[request.Query[2..]], headers: true))
            .MapHtml("/", "<script>globalThis.heard = []</script>" + string.Concat("abc".Select(static name => $"<iframe src='/frame?n={name}'></iframe>"))));
        await fixture.Page.NavigateAsync(fixture.Url("/")).WaitAsync(Jint.Tests.TestBudgets.WedgeCeiling);
        (await fixture.Page.EvaluateAsync<string>("heard.join()")).Should().Be(order);
        fixture.Page.Errors.Should().BeEmpty();
    }

    [TestCase("parent.length", "3")]
    [TestCase("typeof parent[1] + (parent[1] === parent.frames[1])", "objecttrue")]
    [TestCase("parent.frames[1].document.URL + parent[1].document.body.childNodes.length", "about:blank0")]
    [TestCase("parent.document.getElementById('b').contentDocument.readyState", "complete")]
    [TestCase("parent.document.getElementById('b').contentWindow === parent[1]", "true")]
    [TestCase("parent.second === parent[1]", "true")]
    public async Task ALookAtAFrameBehindRunsNoneOfItsScripts(string look, string expected)
        => (await LoadAsync($$"""
            <iframe srcdoc="<script>parent.heard.push('start', {{look}}, 'end')</script>"></iframe>
            <iframe id=b name=second srcdoc="<script>parent.heard.push('b')</script>"></iframe>
            <iframe srcdoc="<script>parent.heard.push('c')</script>"></iframe>
            """)).Should().Be($"start,{expected},end,b,c");

    // The document of a frame without src is the first about:blank for good.
    [TestCase("")]
    [TestCase("src=about:blank")]
    [TestCase("src=about:blank#here")]
    [TestCase("src=mailto:a@example.test")]
    public async Task AFrameThatStaysAtAboutBlankKeepsItsFirstDocument(string source)
    {
        await using var fixture = await LoopbackPage.CreateAsync(server => server.MapHtml("/", $$"""
            <script>globalThis.heard = []</script>
            <iframe srcdoc="<script>parent.first = parent[1].document; parent.first.body.textContent = 'kept'</script>"></iframe>
            <iframe {{source}} onload="heard.push('load', contentDocument === first, contentDocument.body.textContent, contentDocument.URL)"></iframe>
            """));
        await fixture.Page.NavigateAsync(fixture.Url("/")).WaitAsync(Jint.Tests.TestBudgets.WedgeCeiling);
        (await fixture.Page.EvaluateAsync<string>("heard.join()")).Should()
            .Be("load,true,kept,about:blank" + (source.Contains('#') ? "#here" : ""));
    }

    // The frame inside the script is loaded there. The wait for it must not run the scripts of another one.
    [Test]
    public async Task AScriptThatWaitsForItsOwnFrameRunsNoOtherOne()
    {
        var inner = new ResponseHold();
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .Map("/inner", _ => LoopbackResponse.Html("<script>parent.parent.heard.push('inner')</script>").HeldBy(inner))
            .Map("/b", _ =>
            {
                Task.Delay(50).ContinueWith(_ => inner.Release(), TaskScheduler.Default);
                return LoopbackResponse.Html("<script>parent.heard.push('b')</script>");
            })
            .MapHtml("/", """
                <script>globalThis.heard = []</script>
                <iframe srcdoc="<script>
                    parent.heard.push('start');
                    const frame = document.createElement('iframe');
                    frame.src = '/inner';
                    document.documentElement.append(frame);
                    parent.heard.push('end');
                </script>"></iframe>
                <iframe src=/b></iframe>
                """));
        await fixture.Page.NavigateAsync(fixture.Url("/")).WaitAsync(Jint.Tests.TestBudgets.WedgeCeiling);
        (await fixture.Page.EvaluateAsync<string>("heard.join()")).Should().Be("start,inner,end,b");
        fixture.Page.Errors.Should().BeEmpty();
    }

    // A browser does not wait here. The page has relied on it since it could load frames.
    [Test]
    public async Task TheScriptBehindTheFramesFindsThemLoaded()
        => (await LoadAsync("""
            <iframe srcdoc="<script>parent.heard.push('a')</script><p>1"></iframe>
            <iframe src=/b></iframe>
            <script>heard.push('page', frames[0].document.querySelector('p').textContent, frames[1].document.querySelector('p').textContent)</script>
            """)).Should().Be("a,b,page,1,2");

    /// <summary>Loads a page with <paramref name="frames"/> and answers what their scripts pushed to <c>heard</c>.</summary>
    private static async Task<string?> LoadAsync(string frames)
    {
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/b", "<script>parent.heard.push('b')</script><p>2")
            .MapHtml("/", "<script>globalThis.heard = []</script>" + frames));
        await fixture.Page.NavigateAsync(fixture.Url("/")).WaitAsync(Jint.Tests.TestBudgets.WedgeCeiling);
        fixture.Page.Errors.Should().BeEmpty();
        return await fixture.Page.EvaluateAsync<string>("heard.join()");
    }
}
