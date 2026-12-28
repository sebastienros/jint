namespace Jint.Tests.Browser.Navigation;

/// <summary>
/// The window of a frame that has left the page, and the scripts that still belong to it. A task of a document runs only while
/// the document is <a href="https://html.spec.whatwg.org/multipage/document-sequences.html#fully-active">fully active</a>
/// (<a href="https://html.spec.whatwg.org/multipage/webappapis.html#concept-task-runnable">runnable</a>), and
/// <a href="https://html.spec.whatwg.org/multipage/document-lifecycle.html#destroy-a-document">destroying the document</a>
/// clears its timers. A listener of an event asks for the same. A promise job does not.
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

    // Removing the frame clears its timers, so the page has nothing left to wait for.
    [Test]
    public async Task ThePageIsIdleWithoutTheTimersOfARemovedFrame(
        [Values("view", "deep")] string window,
        [Values("frame.remove()", "holder.textContent = ''", "frame.srcdoc = '<p>'")] string leave)
    {
        await using var fixture = await LoopbackPage.CreateAsync();
        await fixture.Page.SetContentAsync("<div id=holder><iframe srcdoc='<iframe></iframe>'></iframe></div>");
        await fixture.Page.EvaluateAsync($$"""
            const holder = document.getElementById('holder'), frame = holder.firstChild, view = frame.contentWindow, deep = view[0];
            {{window}}.setTimeout(() => {}, 1e8);
            {{window}}.setInterval(() => {}, 1e8);
            {{window}}.requestIdleCallback(() => {}, { timeout: 1e8 });
            {{leave}};
            """);

        (await fixture.Page.WaitForIdleAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
    }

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

    [TestCase("requestIdleCallback")]
    [TestCase("requestAnimationFrame")]
    public async Task ACallbackRequestedWithAFunctionOfAnotherWindowBelongsToTheWindowItIsCalledOn(string name)
        => (await RunAsync($$"""
            const native = view.{{name}}.bind(window);
            native(() => heard.push('before'));
            {{name}}.call(view, () => heard.push('frame'));
            frame.remove();
            native(() => heard.push('after'));
            // They run in order, however long that takes.
            await new Promise(resolve => {{name}}(resolve));
            """)).Should().Be("before,after");

    // Each window has handles of its own, so the first one of the page and of the frame are the same number.
    [Test]
    public async Task ACancelWithAFunctionOfAnotherWindowReachesTheWindowItIsCalledOn()
        => (await RunAsync("""
            const page = requestAnimationFrame(() => heard.push('page'));
            view.requestAnimationFrame(() => heard.push('frame'));
            view.cancelAnimationFrame.call(window, page);
            """)).Should().Be("frame");

    [TestCase("view.postMessage.call(window, 'x', '*')", "page")]
    [TestCase("postMessage.call(view, 'x', '*')", "frame")]
    public async Task AMessageGoesToTheWindowThatPostMessageIsCalledOn(string post, string expected)
        => (await RunAsync($$"""
            onmessage = () => heard.push('page');
            view.onmessage = () => heard.push('frame');
            {{post}};
            """)).Should().Be(expected);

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

    // https://dom.spec.whatwg.org/#concept-event-listener-inner-invoke skips a listener when the window of the target, or of
    // the callback, has a document that is not fully active. The cases of the listeners are those of
    // event-listener-not-fully-active-*.html in dom/events of web-platform-tests, which are newer than the pinned commit.
    [Test]
    public async Task AListenerAtATargetOfARemovedFrameDoesNotRun(
        [Values("view", "inner", "inner.body", "new view.EventTarget()", "new view.AbortController().signal", "new inner.defaultView.XMLHttpRequest()")] string target,
        [Values("frame.remove()", "holder.textContent = ''", "other.body.append(frame)", "frame.src = 'about:blank?2'")] string leave)
        => (await RunAsync($$"""
            const target = {{target}};
            target.addEventListener('x', () => heard.push('before'));
            target.dispatchEvent(new Event('x'));
            {{leave}};
            target.addEventListener('x', () => heard.push('after'));
            heard.push(target.dispatchEvent(new Event('x', { cancelable: true })));
            """)).Should().Be("before,true");

    [Test]
    public async Task AListenerInAFrameInsideARemovedFrameDoesNotRun([Values("deep", "deep.document", "deep.document.body", "new deep.EventTarget()")] string target)
        => (await RunAsync($$"""
            {{Nested}}
            const target = {{target}};
            target.addEventListener('x', () => heard.push('ran'));
            target.dispatchEvent(new Event('x'));
            frame.remove();
            target.dispatchEvent(new Event('x'));
            """)).Should().Be("ran");

    [TestCase("inner.body.onclick = () => heard.push('ran')")]
    [TestCase("inner.body.setAttribute('onclick', \"heard.push('ran')\")")]
    public async Task AnEventHandlerInARemovedFrameDoesNotRun(string set)
        => (await RunAsync($$"""
            const body = inner.body;
            {{set}};
            body.click();
            frame.remove();
            body.click();
            """)).Should().Be("ran");

    // The callback has a window of its own, whatever the target is.
    [Test]
    public async Task AListenerOfARemovedFrameAtATargetOfThePageDoesNotRun(
        [Values("window", "document", "document.body", "new EventTarget()")] string target,
        [Values("() => heard.push('ran')", "({ handleEvent() { heard.push('ran') } })", "({ get handleEvent() { heard.push('ran'); return () => {} } })")] string callback)
        => (await RunAsync($$"""
            const target = {{target}}, callback = view.eval("{{callback}}");
            target.addEventListener('x', callback);
            target.dispatchEvent(new Event('x'));
            frame.remove();
            target.dispatchEvent(new Event('x'));
            """)).Should().Be("ran");

    [Test]
    public async Task AnEventHandlerOfThePageWithAFunctionOfARemovedFrameDoesNotRun()
        => (await RunAsync("""
            document.body.onclick = view.eval("() => heard.push('ran')");
            document.body.click();
            frame.remove();
            document.body.click();
            """)).Should().Be("ran");

    // Neither the window that called addEventListener nor that of the event counts.
    [TestCase("""view.eval("(target, callback) => target.addEventListener('x', callback)")(target, () => heard.push('ran'))""", "new Event('x')")]
    [TestCase("target.addEventListener('x', () => heard.push('ran'))", "new view.Event('x')")]
    public async Task AListenerOfThePageAtATargetOfThePageRuns(string listen, string ev)
        => (await RunAsync($$"""
            const target = new EventTarget(), event = {{ev}};
            {{listen}};
            frame.remove();
            target.dispatchEvent(event);
            """)).Should().Be("ran");

    // Only the listeners are skipped: the dispatch and an abort go on.
    [Test]
    public async Task ADispatchInARemovedFrameStillHappens()
        => (await RunAsync("""
            const target = new view.EventTarget(), event = new Event('x', { cancelable: true });
            const controller = new view.AbortController();
            target.addEventListener('x', e => e.preventDefault());
            controller.signal.onabort = () => heard.push('abort');
            frame.remove();
            target.dispatchEvent(event);
            controller.abort();
            heard.push(event.defaultPrevented, event.target === target, event.currentTarget === null, event.eventPhase, controller.signal.aborted);
            """)).Should().Be("false,true,true,0,true");

    [TestCase("inner.body", "inner.body", "first")]
    [TestCase("inner", "inner.body", "first")]
    public async Task AListenerThatRemovesItsFrameIsTheLastOne(string first, string target, string expected)
        => (await RunAsync($$"""
            const target = {{target}};
            {{first}}.addEventListener('x', () => { heard.push('first'); frame.remove(); }, true);
            target.addEventListener('x', () => heard.push('target'));
            inner.addEventListener('x', () => heard.push('bubble'));
            target.dispatchEvent(new Event('x', { bubbles: true }));
            """)).Should().Be(expected);

    // For a node its document counts, not the window that it was made in.
    [TestCase("const node = inner.createElement('p'); document.body.append(node)", "frame.remove()", "ran,body,ran,body")]
    [TestCase("const node = document.createElement('p'); inner.body.append(node)", "frame.remove()", "ran")]
    [TestCase("const node = document.createElement('p'); inner.body.append(node)", "document.body.append(node); frame.remove()", "ran,ran,body")]
    [TestCase("const node = document.createElement('p'); document.body.append(node)", "inner.body.append(node)", "ran,body,ran")]
    [TestCase("const node = document.createElement('p'); document.body.append(node)", "inner.body.append(node); frame.remove()", "ran,body")]
    [TestCase("const node = document.createElement('p'); other.body.append(node)", "frame.remove()", "ran,ran")]
    public async Task TheDocumentOfANodeDecidesWhetherItsListenersRun(string make, string move, string expected)
        => (await RunAsync($$"""
            {{make}};
            node.addEventListener('x', () => heard.push('ran'));
            document.body.addEventListener('x', () => heard.push('body'));
            node.dispatchEvent(new Event('x', { bubbles: true }));
            {{move}};
            node.dispatchEvent(new Event('x', { bubbles: true }));
            """)).Should().Be(expected);

    [TestCase("", "first,second")]
    [TestCase("frame.remove();", "first")]
    public async Task ATargetThatIsAdoptedDuringTheDispatchIsAskedAgain(string leave, string expected)
        => (await RunAsync($$"""
            const node = document.createElement('p');
            document.body.append(node);
            node.addEventListener('x', () => { heard.push('first'); inner.body.append(node); {{leave}} });
            node.addEventListener('x', () => heard.push('second'));
            node.dispatchEvent(new Event('x'));
            """)).Should().Be(expected);

    // https://wicg.github.io/scheduling-apis/#scheduler-task-queue-first-runnable-task
    [Test]
    public async Task ASchedulerTaskOfARemovedFrameDoesNotRun()
        => (await RunAsync("""
            view.eval("scheduler.postTask(() => heard.push('eval'))");
            view.eval("scheduler.postTask(() => heard.push('blocking'), { priority: 'user-blocking' })");
            view.eval("scheduler.yield().then(() => heard.push('yield'))");
            view.scheduler.postTask(() => heard.push('call'));
            view.scheduler.postTask(() => heard.push('delayed'), { delay: 1 });
            scheduler.postTask.call(view.scheduler, () => heard.push('borrowed'));
            scheduler.postTask(() => heard.push('page'));
            frame.remove();
            view.scheduler.postTask(() => heard.push('later'));
            scheduler.postTask(() => heard.push('page 2'));
            """)).Should().Be("page,page 2");

    [Test]
    public async Task ASchedulerTaskThatRemovesItsFrameIsTheLastOne()
        => (await RunAsync("""
            view.eval("scheduler.postTask(() => { heard.push('first'); frameElement.remove(); }); scheduler.postTask(() => heard.push('second'))");
            """)).Should().Be("first");

    // The task waits for a document that does not come back, so an abort still settles its promise.
    [TestCase("")]
    [TestCase(", delay: 1")]
    public async Task ASchedulerTaskOfARemovedFrameCanBeAborted(string delay)
        => (await RunAsync($$"""
            const controller = new AbortController();
            view.scheduler.postTask(() => heard.push('ran'), { signal: controller.signal{{delay}} }).catch(e => heard.push(e.name));
            frame.remove();
            await new Promise(resolve => setTimeout(resolve, 20));
            controller.abort();
            """)).Should().Be("AbortError");

    [Test]
    public async Task AnIdleCallbackOfARemovedFrameDoesNotRun()
        => (await RunAsync("""
            view.eval("requestIdleCallback(() => heard.push('eval')); requestIdleCallback(() => heard.push('timeout'), { timeout: 1 })");
            view.requestIdleCallback(() => heard.push('call'));
            requestIdleCallback(() => heard.push('page'));
            frame.remove();
            view.requestIdleCallback(() => heard.push('later'));
            await new Promise(resolve => requestIdleCallback(resolve));
            """)).Should().Be("page");

    [Test]
    public async Task AnIdleCallbackThatRemovesItsFrameIsTheLastOne()
        => (await RunAsync("""
            view.eval("requestIdleCallback(() => { heard.push('first'); frameElement.remove(); }); requestIdleCallback(() => heard.push('second'))");
            """)).Should().Be("first");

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
    internal static async Task<string?> RunAsync(string script)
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
