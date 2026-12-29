using Jint.Browser.Runtime;
using Jint.Tests.Browser.Navigation;

namespace Jint.Tests.Browser.Runtime;

/// <summary>
/// <a href="https://html.spec.whatwg.org/multipage/imagebitmap-and-animations.html#animation-frames"><c>requestAnimationFrame</c></a>
/// of the window of a frame. All documents of a page share one frame, and it runs their callbacks
/// <a href="https://html.spec.whatwg.org/multipage/webappapis.html#update-the-rendering">document by document</a>.
/// </summary>
public sealed class FrameAnimationFrameTests
{
    [Test]
    public async Task ACallbackRunsOnceWithTheTimeOfTheFrame()
        => (await RunAsync("""
            let page;
            requestAnimationFrame(t => page = t);
            view.requestAnimationFrame(t => heard.push('call', t === page, t <= view.performance.now()));
            view.eval("requestAnimationFrame(function (t) { heard.push('eval', this === window, arguments.length) })");
            """)).Should().Be("call,true,true,eval,true,1");

    /// <summary>A strict callback has no <c>this</c>, unlike that of a timer. A sloppy one has the window it was made in.</summary>
    [TestCase("", "frame in page:frame,page in frame:page,frame in frame:frame")]
    [TestCase("'use strict';", "frame in page:undefined,page in frame:undefined,frame in frame:undefined")]
    public async Task ACallbackHasNoThis(string directive, string expected)
        => (await RunAsync($$"""
            Object.assign(window, { heard, view });
            const make = (from, name) => new from.Function(
                `{{directive}} top.heard.push('${name}:' + (this === top ? 'page' : this === top.view ? 'frame' : String(this)))`);
            view.requestAnimationFrame(make(window, 'page in frame'));
            view.requestAnimationFrame(make(view, 'frame in frame'));
            requestAnimationFrame(make(view, 'frame in page'));
            """)).Should().Be(expected);

    [Test]
    public async Task ACallbackThatAsksAgainRunsInTheNextFrame()
        => (await RunAsync("""view.requestAnimationFrame(t => view.requestAnimationFrame(u => heard.push(u > t)));""")).Should().Be("true");

    [Test]
    public async Task AHandleCancelsInItsOwnWindowOnly()
        => (await RunAsync("""
            view.cancelAnimationFrame(view.requestAnimationFrame(() => heard.push('canceled')));
            cancelAnimationFrame(view.requestAnimationFrame(() => heard.push('frame')));
            view.cancelAnimationFrame(requestAnimationFrame(() => heard.push('page')));
            """)).Should().Be("page,frame");

    [Test]
    public async Task ACallbackCancelsALaterOneOfTheSameFrame()
        => (await RunAsync("""
            let first, second;
            view.requestAnimationFrame(() => { view.cancelAnimationFrame(first); cancelAnimationFrame(second); });
            first = view.requestAnimationFrame(() => heard.push('first'));
            second = view.requestAnimationFrame(() => heard.push('second'));
            """)).Should().Be("second");

    // A document comes after the one that contains it, and the frames of one document come in tree order.
    [Test]
    public async Task TheDocumentsTakeTurnsInTreeOrder()
        => (await RunAsync("""
            const add = (parent, name, before = null) => {
                const child = parent.insertBefore(parent.ownerDocument.createElement('iframe'), before);
                child.contentWindow.requestAnimationFrame(() => heard.push(name));
                return child;
            };
            const last = add(holder, 'last'), shadow = add(holder.insertBefore(document.createElement('p'), last).attachShadow({ mode: 'open' }), 'shadow');
            add(shadow.contentDocument.body, 'in shadow');
            add(inner.body, 'in first');
            view.requestAnimationFrame(() => heard.push('first'));
            requestAnimationFrame(() => heard.push('page'));
            view.requestAnimationFrame(() => heard.push('first again'));
            add(document.body, 'before all', document.body.firstChild);
            """)).Should().Be("page,before all,first,first again,in first,shadow,in shadow,last");

    [TestCase("requestAnimationFrame", "view.requestAnimationFrame", true)]
    [TestCase("view.requestAnimationFrame", "requestAnimationFrame", false)]
    public async Task ACallbackOfALaterDocumentStillBelongsToTheSameFrame(string first, string second, bool same)
        => (await RunAsync($$"""{{first}}(t => {{second}}(u => heard.push(t === u)));""")).Should().Be(same ? "true" : "false");

    [Test]
    public async Task ACallbackOfARemovedFrameDoesNotRun(
        [Values("frame.remove()", "holder.remove()", "other.body.append(frame)", "frame.src = 'about:blank?2'")] string leave)
        => (await RunAsync($$"""
            const child = inner.body.appendChild(inner.createElement('iframe')).contentWindow;
            child.requestAnimationFrame(() => heard.push('nested'));
            view.eval("requestAnimationFrame(function loop() { heard.push('frame'); requestAnimationFrame(loop) })");
            {{leave}};
            heard.push(typeof view.requestAnimationFrame(() => heard.push('later')));
            """)).Should().Be("number");

    // The record of the removal waits behind the style sheet that is fetched, but the frame is gone for the next frame of the page.
    [TestCase("a.remove()")]
    [TestCase("a.parentNode.remove()")]
    [TestCase("a.parentNode.replaceChildren()")]
    [TestCase("document.body.prepend(a)")]
    public async Task AFrameThatATaskRemovesDuringTheFetchOfAStyleSheetTakesNoPartInTheOrder(string leave)
    {
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var fixture = await LoopbackPage.CreateAsync(server => server
            .Map("/release", _ => { released.TrySetResult(); return LoopbackResponse.Html(""); })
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
                <body><p><iframe id=a></iframe></p><iframe id=b></iframe>
                <script>
                    globalThis.turns = 0;
                    const a = document.getElementById('a'), left = a.contentWindow, right = document.getElementById('b').contentWindow;
                    (function loop() { left.requestAnimationFrame(loop); })();
                    (function loop() { turns++; right.requestAnimationFrame(loop); })();
                    let end = 0;
                    setTimeout(() => { {{leave}}; end = turns + 3; }, 40);
                    const timer = setInterval(() => { if (end && turns > end) { clearInterval(timer); fetch('/release'); } }, 5);
                </script>
                <link rel=stylesheet href=/slow.css>
                """));
        await fixture.Page.NavigateAsync(fixture.Url("/")).WaitAsync(Jint.Tests.TestBudgets.WedgeCeiling);
        (await fixture.Page.EvaluateAsync<bool>("end > 0 && turns > end")).Should().BeTrue();
        fixture.Page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task ACallbackThatRemovesItsFrameIsTheLastOne()
        => (await RunAsync("""
            view.eval("requestAnimationFrame(() => { heard.push('first'); frameElement.remove(); }); requestAnimationFrame(() => heard.push('second'))");
            requestAnimationFrame(() => requestAnimationFrame(() => heard.push('page')));
            """)).Should().Be("first,page");

    [Test]
    public async Task TheMembersBelongToTheWindowOfTheFrame()
        => (await RunAsync("""
            for (const name of ['requestAnimationFrame', 'cancelAnimationFrame'])
                heard.push(view[name] !== window[name], view[name] instanceof view.Function, view[name].length);
            try { view.requestAnimationFrame(1) } catch (e) { heard.push(e instanceof view.TypeError) }
            """)).Should().Be("true,true,1,true,true,1,true");

    // The page asks for no more frames once the frame that wanted them is gone.
    [Test]
    public async Task ARemovedFrameLeavesNoCallbackBehind()
    {
        await using var fixture = await LoopbackPage.CreateAsync();
        await fixture.Page.SetContentAsync("<iframe></iframe>");
        await fixture.Page.EvaluateAsync("""
            const frame = document.querySelector('iframe');
            frame.contentWindow.eval("requestAnimationFrame(function loop() { requestAnimationFrame(loop) })");
            frame.remove();
            """);

        await fixture.Page.WaitForIdleAsync(TimeSpan.FromSeconds(10));
        (await fixture.Page.RunOnLoopAsync(static engine => PageRuntime.Find(engine)!.AnimationFrames.HasCallbacks)).Should().BeFalse();
    }

    // Three frames, counted by the page, because a wait in milliseconds can end before a frame that is late.
    private static Task<string?> RunAsync(string script)
        => RemovedFrameScriptTests.RunAsync(script + "\nfor (let i = 0; i < 3; i++) await new Promise(requestAnimationFrame);");
}
