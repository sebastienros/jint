namespace Jint.Tests.Browser.Navigation;

/// <summary>
/// The window of a frame that has left the page, and the scripts that still belong to it. A task of a document runs only while
/// the document is <a href="https://html.spec.whatwg.org/multipage/document-sequences.html#fully-active">fully active</a>
/// (<a href="https://html.spec.whatwg.org/multipage/webappapis.html#concept-task-runnable">runnable</a>), and
/// <a href="https://html.spec.whatwg.org/multipage/document-lifecycle.html#destroy-a-document">destroying the document</a>
/// clears its timers. A promise job is no such task.
/// </summary>
public sealed class RemovedFrameScriptTests
{
    [Test]
    public async Task ATimerOfARemovedFrameDoesNotRun(
        [Values("setTimeout", "setInterval")] string timer,
        [Values("frame.remove()", "holder.remove()", "holder.textContent = ''", "other.body.append(frame)", "frame.src = 'about:blank?2'")] string leave)
        => (await RunAsync($$"""
            view.eval("{{timer}}(() => heard.push('eval'), 0)");
            view.{{timer}}(() => heard.push('call'), 0);
            {{leave}};
            view.{{timer}}(() => heard.push('later'), 0);
            """)).Should().BeEmpty();

    [Test]
    public async Task ATimerOfAFrameRunsWhileTheFrameIsThere()
        => (await RunAsync("""view.eval("setTimeout(() => heard.push('timeout'), 0)");""")).Should().Be("timeout");

    [Test]
    public async Task ATimerOfAFrameInsideARemovedFrameDoesNotRun()
        => (await RunAsync($$"""
            {{Nested}}
            deep.eval("setTimeout(() => heard.push('timeout'), 0); setInterval(() => heard.push('interval'), 0)");
            frame.remove();
            """)).Should().BeEmpty();

    [Test]
    public async Task AnIntervalThatRemovesItsFrameRunsOnce()
        => (await RunAsync("""view.eval("setInterval(() => { heard.push('tick'); frameElement.remove(); }, 0)");""")).Should().Be("tick");

    // The window that the timer was set on decides, not the one that the function comes from.
    [Test]
    public async Task ATimerOfThePageCallsAFunctionOfARemovedFrame()
        => (await RunAsync("""
            setTimeout(view.eval("() => heard.push('ran')"), 0);
            frame.remove();
            """)).Should().Be("ran");

    // The steps take the window from `this` (https://html.spec.whatwg.org/multipage/timers-and-user-prompts.html#dom-settimeout).
    // A library that finds setTimeout wrapped borrows the one of a frame, binds it to the page and removes the frame.
    [Test]
    public async Task AFunctionOfARemovedFrameServesTheWindowItIsCalledOn(
        [Values("setTimeout", "setInterval")] string name,
        [Values("native.bind(window)", "f => native.call(window, f)", "f => { window.borrowed = native; return window.borrowed(f); }")] string borrow)
        => (await RunAsync($$"""
            const native = view.{{name}}, borrowed = {{borrow}};
            const before = borrowed(() => { heard.push('before'); clearInterval(before); });
            frame.remove();
            const after = borrowed(() => { heard.push('after'); clearInterval(after); });
            """)).Should().Be("before,after");

    [Test]
    public async Task AFunctionOfThePageThatIsCalledOnAFrameEndsWithTheFrame(
        [Values("setTimeout", "setInterval")] string name, [Values] bool leaves)
        => (await RunAsync($$"""
            const id = {{name}}.call(view, () => { heard.push('ran'); clearInterval(id); });
            {{(leaves ? "frame.remove();" : "")}}
            """)).Should().Be(leaves ? "" : "ran");

    // The page has one timer for all of its animation frames, and one for its resize observers. A script of the frame can be
    // the one that starts it.
    [TestCase("parent.requestAnimationFrame(() => heard.push('frame'))", "requestAnimationFrame(() => heard.push('page'))")]
    [TestCase("new parent.ResizeObserver(() => heard.push('frame')).observe(parent.document.body)",
        "new ResizeObserver(() => heard.push('page')).observe(document.body)")]
    [TestCase("new parent.IntersectionObserver(() => heard.push('frame')).observe(parent.document.body)",
        "new IntersectionObserver(() => heard.push('page')).observe(document.body)")]
    public async Task WhatARemovedFrameAskedOfThePageDoesNotStopThePage(string frameScript, string pageScript)
        => (await RunAsync($$"""
            view.eval("{{frameScript}}");
            frame.remove();
            {{pageScript}};
            """)).Should().Be("frame,page");

    // HTML asked "check if we can run script" here until https://github.com/whatwg/html/pull/11441. The cases are those of
    // promise-job-detached-iframe.html of web-platform-tests.
    [TestCase("""view.eval("Promise.resolve(1).then(() => heard.push('job'))"); frame.remove();""")]
    [TestCase("""view.eval("Promise.reject(1).catch(() => heard.push('job'))"); frame.remove();""")]
    [TestCase("""view.eval("queueMicrotask(() => heard.push('job'))"); frame.remove();""")]
    [TestCase("""const p = view.eval("Promise.resolve(1)"); frame.remove(); p.then(() => heard.push('job'));""")]
    [TestCase("""const p = view.eval("Promise.resolve(1)"); frame.remove(); Promise.resolve(p).then(() => heard.push('job'));""")]
    [TestCase("""const p = view.eval("Promise.resolve(1)"); frame.remove(); Promise.all([p]).then(() => heard.push('job'));""")]
    public async Task APromiseJobOfARemovedFrameStillRuns(string script)
        => (await RunAsync(script)).Should().Be("job");

    [TestCase("frame.remove()")]
    [TestCase("holder.remove()")]
    [TestCase("other.body.append(frame)")]
    [TestCase("frame.src = 'about:blank?2'")]
    public async Task TheWindowOfARemovedFrameHasNoParentAndNoFrames(string leave)
        => (await RunAsync($$"""
            {{Nested}}
            const read = (w, up, element) => [w.parent === up, w.top === window, w.frameElement === element, w.length, typeof w[0]].join(' ');
            heard.push(read(view, window, frame), read(deep, view, nested));
            {{leave}};
            const gone = w => [w.parent, w.top, w.frameElement, w.length, typeof w[0]].map(String).join(' ');
            heard.push(gone(view), gone(deep));
            """)).Should().Be("true true true 1 object,true true true 0 undefined,null null null 0 undefined,null null null 0 undefined");

    // https://html.spec.whatwg.org/multipage/nav-history-apis.html#the-window-object: top is [LegacyUnforgeable], the others are not.
    [Test]
    public async Task TheMembersOfTheWindowAreAccessors()
        => (await RunAsync("""
            for (const name of ['top', 'parent', 'frameElement', 'length']) {
                const d = Object.getOwnPropertyDescriptor(view, name);
                heard.push([name, typeof d.get, d.enumerable, d.configurable].join(' '));
            }
            """)).Should().Be("top function true false,parent function true true,frameElement function true true,length function true true");

    [TestCase("frame.remove(); holder.append(frame)")]
    [TestCase("document.body.append(frame)")]
    public async Task AFrameThatIsPutBackHasANewWindowAndTheOldOneStaysDead(string move)
        => (await RunAsync($$"""
            view.eval("setTimeout(() => heard.push('old'), 0); setInterval(() => heard.push('old'), 0)");
            {{move}};
            const next = frame.contentWindow;
            next.heard = heard;
            next.eval("setTimeout(() => heard.push('new'), 0)");
            heard.push(next === view, next.parent === window, view.parent, view.top, view.length);
            """)).Should().Be("false,true,,,0,new");

    // The document is active from the start of its parse, so a fetch that the parser waits for runs its timers.
    [Test]
    public async Task ATimerRunsWhileTheDocumentOfTheFrameIsParsed()
    {
        await using var fixture = await LoopbackPage.CreateAsync(static server => server
            .MapHtml("/", "<script>heard = []</script><iframe src=/child></iframe>")
            .MapHtml("/child", "<script>setTimeout(() => parent.heard.push('timer'), 0)</script><script src=/slow.js></script>")
            .Map("/slow.js", static _ => new LoopbackResponse
            {
                Body = "parent.heard.push('script')",
                WriteBodyAsync = static async (stream, token) =>
                {
                    await Task.Delay(100, token);
                    await stream.WriteAsync("parent.heard.push('script')"u8.ToArray(), token);
                },
            }.With("Content-Type", "text/javascript")));
        await fixture.Page.NavigateAsync(fixture.Url("/"));

        (await fixture.Page.EvaluateAsync<string>("heard.join()")).Should().Be("timer,script");
        fixture.Page.Errors.Should().BeEmpty();
    }

    private const string Nested = """
        const nested = inner.createElement('iframe');
        inner.body.append(nested);
        const deep = nested.contentWindow;
        deep.heard = heard;
        """;

    /// <summary>Runs <paramref name="script"/>, lets every timer that is due run, and answers what was heard.</summary>
    private static async Task<string?> RunAsync(string script)
    {
        await using var fixture = await LoopbackPage.CreateAsync(static server => server
            .MapHtml("/page", "<div id=holder><iframe></iframe></div>"));
        await fixture.Page.NavigateAsync(fixture.Url("/page"));

        var result = await fixture.Page.EvaluateAndAwaitAsync<string>($$"""
            (async () => {
                const holder = document.getElementById('holder'), frame = holder.firstChild, heard = [];
                const view = frame.contentWindow, inner = frame.contentDocument, other = document.implementation.createHTMLDocument('');
                view.heard = heard;
                {{script}}
                await new Promise(resolve => setTimeout(resolve, 60));
                return heard.join();
            })()
            """);
        fixture.Page.Errors.Should().BeEmpty();
        return result;
    }
}
