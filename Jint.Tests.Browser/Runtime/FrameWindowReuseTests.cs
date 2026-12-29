using Jint.Tests.Browser.Navigation;

namespace Jint.Tests.Browser.Runtime;

/// <summary>
/// The first document that a frame loads gets the window of the <c>about:blank</c> before it, when both have the same origin
/// (<a href="https://html.spec.whatwg.org/multipage/document-lifecycle.html#initialise-the-document-object">create and
/// initialize a Document object</a>, step 6). So what a script took from the frame before the document arrived is still the
/// window of the frame. Edge 159 answers the same.
/// </summary>
public sealed class FrameWindowReuseTests
{
    [TestCase("", "", "frames[1] === next && next.Array === next.document.defaultView.Array", "true")]
    [TestCase("next.mark = 'set'", "heard.push(mark)", "", "set")]
    [TestCase("", "var own = 'seen'", "next.own", "seen")]
    [TestCase("next.name = 'renamed'", "heard.push(name)", "frames[1].name", "renamed,renamed")]
    [TestCase("next.onhashchange = () => {}", "heard.push(typeof onhashchange)", "", "function")]
    [TestCase("next.addEventListener('load', e => heard.push(e.type, e.target === next.document, e.currentTarget === next))", "", "", "load,true,true")]
    [TestCase("next.addEventListener('ping', e => heard.push(e.type))", "dispatchEvent(new Event('ping'))", "", "ping")]
    [TestCase("next.addEventListener('message', e => heard.push(e.data)); next.postMessage('early', '*')", "", "", "early")]
    [TestCase("next.addEventListener('message', e => heard.push(e.data))", "postMessage('late', '*')", "", "late")]
    [TestCase("top.first = next.location; heard.push(top.first.href)", "heard.push(location === top.first)", "first.pathname", "about:blank,true,/dir/next")]
    [TestCase("top.first = next.document", "", "[first === next.document, first.defaultView, first.URL].join()", "false,,about:blank")]
    [TestCase("top.first = next.document; next.addEventListener('ping', e => heard.push('window'))", "top.first.addEventListener('ping', () => heard.push('document')); top.first.dispatchEvent(new Event('ping', { bubbles: true }))", "", "document")]
    [TestCase("", "heard.push(document.readyState); document.addEventListener('DOMContentLoaded', () => heard.push(document.readyState)); onload = () => heard.push(document.readyState)", "", "loading,interactive,complete")]
    [TestCase("heard.push(next.length)", "heard.push(length, para.id)", "next.length + String(next.para?.id)", "0,0,para,1para")]
    [TestCase("next.document.body.append(next.document.createElement('iframe')); heard.push(next.length)", "heard.push(length)", "next.length", "1,0,1")]
    [TestCase("heard.push(next.parent === top, next.top === top, next.frameElement.id)", "heard.push(parent === top, frameElement.id)", "", "true,true,b,true,b")]
    [TestCase("next.history", "</script><script type=module>import './module.js'", "", "module")]
    public async Task TheFirstDocumentGetsTheWindowOfAboutBlank(string before, string inside, string after, string expected)
        => (await LoadAsync(before, inside, after)).Should().Be(expected);

    // It is a timer of the window and not of the document, so it goes on.
    [Test]
    public async Task ATimerOfTheWindowGoesOn()
        => (await LoadAsync("""
            const timer = next.setInterval(() => {
                const para = next.document.getElementById('para');
                if (!para) return top.release();
                next.clearInterval(timer);
                heard.push('timer ' + para.textContent);
            }, 0)
            """, "", "", hold: true)).Should().Be("timer b");

    // The code of the timer reads the global again each time, and finds the new document there.
    [Test]
    public async Task ATimerInTheWindowFindsTheNewDocument()
        => (await LoadAsync("""
            next.eval(`
                var ticks = [], timer = setInterval(() => {
                    if (ticks.at(-1) !== document.URL) ticks.push(document.URL, location.href);
                    if (document.URL === 'about:blank') top.release(); else clearInterval(timer);
                }, 0)`)
            """, "", "next.ticks.map(url => url.split('/').pop()).join()", hold: true)).Should().Be("about:blank,about:blank,next,next");

    [Test]
    public async Task ADocumentOfAnotherOriginGetsAWindowOfItsOwn()
        => (await LoadAsync("next.mark = 'set'", "", "[frames[1] === next, next.document.URL, next.parent].join()",
            source: "data:text/html,<p>b")).Should().Be("false,about:blank,");

    // Only about:blank before the first document gives its window away.
    [Test]
    public async Task ALaterDocumentGetsAWindowOfItsOwn()
        => (await LoadAsync("next.mark = 'set'", "if (location.search) { heard.push(typeof mark); top.loaded = true } else location = '?2'",
            "top.loaded && frames[1] !== next")).Should().Be("undefined,true");

    /// <summary>
    /// Runs <paramref name="before"/> in the first frame, with the window of the second as <c>next</c>, then the document of the
    /// second with the script <paramref name="inside"/>, and <paramref name="after"/> in the page when all has loaded.
    /// </summary>
    private static async Task<string?> LoadAsync(string before, string inside, string after, bool hold = false, string source = "/dir/next")
    {
        var held = new ResponseHold();
        if (!hold) held.Release();
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .Map("/dir/module.js", static _ => LoopbackResponse.Script("top.heard.push('module')"))
            .Map("/dir/next", _ => LoopbackResponse.Html(
                $"<p id=para>b</p><script>const heard = top.heard; {inside}</script><iframe srcdoc=inner></iframe>").HeldBy(held, headers: true))
            .MapHtml("/", $$"""
                <script>globalThis.heard = []</script>
                <iframe srcdoc="<script>const heard = top.heard, next = top.next = parent[1]; {{before}}</script>"></iframe>
                <iframe id=b src="{{source}}"></iframe>
                """));
        fixture.LetScriptRelease(held);
        await fixture.Page.NavigateAsync(fixture.Url("/")).WaitAsync(Jint.Tests.TestBudgets.WedgeCeiling);
        (await fixture.Page.WaitForIdleAsync(Jint.Tests.TestBudgets.WedgeCeiling)).Should().BeTrue();
        fixture.Page.Errors.Should().BeEmpty();
        return await fixture.Page.EvaluateAsync<string>(after.Length == 0 ? "heard.join()" : $"[...heard, {after}].join()");
    }
}
