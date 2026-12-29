#nullable enable
using Jint.Browser;
using Jint.Browser.Runtime;
using Jint.Tests.Browser.DevTools;

namespace Jint.Tests.Browser.Navigation;

/// <summary>
/// A document that navigates away while it loads stops loading, and the last navigation wins:
/// https://html.spec.whatwg.org/multipage/browsing-the-web.html#navigate and
/// https://html.spec.whatwg.org/multipage/document-lifecycle.html#abort-a-document.
/// </summary>
/// <remarks>
/// <c>/app</c> waits for <c>/held</c>, which nobody releases, and leaves for <c>/next</c>. That one is held too, so that a test can
/// look at the document that stopped.
/// </remarks>
public sealed class StopLoadTests
{
    private const string Script = "<script src=/held></script>";
    private const string Leave = "location.href = '/next'";
    private const string Stopped = "interactive,complete";
    private const string Loaded = "interactive,DOMContentLoaded,complete,load";

    private static readonly TimeSpan Ceiling = TimeSpan.FromSeconds(30);

    [Test, Combinatorial]
    public async Task TheLoadStopsWhenTheDocumentNavigates(
        [Values(
            Script,
            "<script src=/held defer></script>",
            "<script src=/held type=module></script>",
            "<script type=module>import '/held'</script>",
            "<link rel=stylesheet href=/held>",
            "<style>@import '/held';</style><script src=/empty></script>",
            "<iframe src=/held></iframe>",
            "<iframe src=/frame></iframe>")]
        string held,
        [Values(Leave, "link.click()", "form.submit()")] string leave)
    {
        await using var app = await LeavingPage.CreateAsync(held, leave);
        var loading = app.Page.NavigateAsync(app.Url("/app"));
        await app.LeaveAsync();

        var response = await loading.WaitAsync(Ceiling);

        response!.Url.Should().Be(app.Url("/app"));
        (await app.LogAsync()).Should().Be(Stopped);
        app.Page.Url.Should().Be(app.Url("/app"), "the document stays until the next one commits");

        await app.ArriveAsync();
        var request = app.Page.Requests.Single(request => request.Url == app.Url("/held"));
        request.Failed.Should().BeTrue();
        request.FailureReason.Should().Contain("cancelled");
        app.Page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task WhatIsReadyStillRunsAndWhatIsNotIsNeverAskedFor()
    {
        await using var app = await LeavingPage.CreateAsync(
            "<script>location.href = '/next'</script><script>log.push('second')</script>" + Script + "<img src=/image><script>log.push('third')</script>", "0");

        await app.Page.NavigateAsync(app.Url("/app")).WaitAsync(Ceiling);

        (await app.LogAsync()).Should().Be("second," + Stopped);
        await app.ArriveAsync();
        app.Received.Should().NotContain("/held").And.NotContain("/image");
        app.Page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// Step 2 of "abort a document" cancels the requests of the document and drops their tasks, so that script hears nothing. Its
    /// timers go on, and it can ask for something new.
    /// </summary>
    [Test]
    public async Task ScriptGoesOnAndHearsNothingOfTheRequestsThatWereCancelled()
    {
        await using var app = await LeavingPage.CreateAsync("""
            <script>
              fetch('/slow').then(() => log.push('fetch'), () => log.push('fetch failed'));
              import('/slow.js').then(() => log.push('import'), () => log.push('import failed'));
              const xhr = new XMLHttpRequest();
              xhr.open('GET', '/slower');
              for (const type of ['readystatechange', 'abort', 'error', 'load', 'loadend']) xhr.addEventListener(type, () => log.push(type));
              xhr.send();
              let ticks = 0;
              setInterval(() => ticks++, 1);
            </script>
            """ + Script, Leave);
        using var slow = new Holds(app, "/slow", "/slow.js", "/slower");
        var loading = app.Page.NavigateAsync(app.Url("/app"));
        await slow.ReachedAsync();
        await app.LeaveAsync();
        await loading.WaitAsync(Ceiling);

        var ticks = await app.Page.EvaluateAsync<int>("ticks");
        (await app.Page.WaitForAsync($"ticks > {ticks}", Ceiling)).Should().BeTrue();
        slow.Release();
        await app.Page.EvaluateAsync("fetch('/empty').then(() => log.push('new fetch')); void 0");
        (await app.Page.WaitForAsync("log.includes('new fetch')", Ceiling)).Should().BeTrue();

        (await app.LogAsync()).Should().Be(Stopped + ",new fetch");
        await app.ArriveAsync();
        app.Page.Requests.Where(request => request.Url.Contains("/slow", StringComparison.Ordinal))
            .Should().HaveCount(3).And.OnlyContain(request => request.Failed);
        app.Page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task AnErrorBeforeTheStopStaysRecorded()
    {
        await using var app = await LeavingPage.CreateAsync("<script>throw new Error('before')</script>" + Script, Leave);
        var loading = app.Page.NavigateAsync(app.Url("/app"));
        await app.LeaveAsync();
        await loading.WaitAsync(Ceiling);
        await app.ArriveAsync();

        app.Page.Errors.Should().ContainSingle().Which.Message.Should().Contain("before");
    }

    [TestCase(Script)]
    [TestCase("<iframe src=/held></iframe>")]
    public async Task TheDocumentStaysAndCanLoadWhenTheNextOneDoesNotCome(string held)
    {
        await using var app = await LeavingPage.CreateAsync(held, Leave);
        var loading = app.Page.NavigateAsync(app.Url("/app"));
        await app.LeaveAsync();
        await loading.WaitAsync(Ceiling);
        await app.Next.Reached.WaitAsync(Ceiling);
        app.Next.Drop();
        (await app.Page.WaitForNetworkIdleAsync(Ceiling)).Should().BeTrue();

        await app.Page.EvaluateAsync("""
            const late = document.createElement('script');
            late.src = '/late';
            late.onload = () => log.push('late');
            document.body.append(late);
            void 0
            """);

        (await app.Page.WaitForAsync("log.includes('late')", Ceiling)).Should().BeTrue();
        (await app.LogAsync()).Should().Be(Stopped + ",ran,late");
        app.Page.Url.Should().Be(app.Url("/app"));

    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/dynamic-markup-insertion.html#active-parser-was-aborted: a script that writes after it
    /// has navigated does not empty the document.
    /// </summary>
    [TestCase("document.write('<title>written</title>')")]
    [TestCase("document.open(); document.write('<title>written</title>'); document.close()")]
    public async Task WritingAfterTheStopDoesNothing(string script)
    {
        await using var app = await LeavingPage.CreateAsync(Script, Leave);
        var loading = app.Page.NavigateAsync(app.Url("/app"));
        await app.LeaveAsync();
        await loading.WaitAsync(Ceiling);

        await app.Page.EvaluateAsync(script + "; void 0");

        (await app.Page.TitleAsync()).Should().Be("app");
        (await app.LogAsync()).Should().Be(Stopped);
        await app.ArriveAsync();
        app.Page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// The parser had finished before the stop, so nothing aborted it, and the document can be written anew. The parser of this
    /// browser itself waits for a deferred script and for a frame of the markup.
    /// </summary>
    [TestCase("<script src=/held type=module></script>")]
    [TestCase("""
        <script>
          document.addEventListener('DOMContentLoaded', () => {
            const frame = document.createElement('iframe');
            frame.src = '/held';
            document.body.append(frame);
          });
        </script>
        """)]
    public async Task ADocumentThatStoppedAfterItsParseCanBeWritten(string held)
    {
        await using var app = await LeavingPage.CreateAsync(held, "location.href = '/204'");
        app.Server.Map("/204", _ => new LoopbackResponse { Status = 204, Reason = "No Content" });
        var loading = app.Page.NavigateAsync(app.Url("/app"));
        await app.LeaveAsync();
        await loading.WaitAsync(Ceiling);
        (await app.Page.WaitForNetworkIdleAsync(Ceiling)).Should().BeTrue();

        await app.Page.EvaluateAsync("document.open(); document.write('<title>written</title><p>new'); document.close()");

        (await app.Page.WaitForAsync("document.readyState === 'complete'", Ceiling)).Should().BeTrue();
        (await app.Page.EvaluateAsync<string>("document.title + document.body.textContent")).Should().Be("writtennew");
        app.Page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// None of these gives the page another document. The text of the standard aborts the document for the first three as well, but
    /// no browser does, and such a page would never finish.
    /// </summary>
    [TestCase("location.href = 'mailto:someone@example.org'")]
    [TestCase("location.href = 'tel:123'")]
    [TestCase("location.href = 'other-app:open'")]
    [TestCase("location.href = 'javascript:void 0'")]
    [TestCase("location.hash = 'there'")]
    [TestCase("history.pushState(null, '', '/pushed')")]
    [TestCase("link.download = 'file'; link.click()")]
    public async Task ANavigationWithoutADocumentLetsTheLoadGoOn(string script)
    {
        await using var app = await LeavingPage.CreateAsync(Script, script + "; log.push('asked')");
        app.Next.Release();
        var loading = app.Page.NavigateAsync(app.Url("/app"));
        await app.LeaveAsync();
        (await app.Page.WaitForAsync("log.includes('asked')", Ceiling)).Should().BeTrue();
        app.Held.Release();
        await loading.WaitAsync(Ceiling);

        (await app.LogAsync()).Should().Be("asked," + Loaded);
        app.Page.Requests.Single(request => request.Url == app.Url("/held")).Failed.Should().BeFalse();
    }

    /// <summary>A host waits for the load in one of these ways. Each ends when the load stops, and not when it would have ended.</summary>
    [TestCase("navigate")]
    [TestCase("navigate until DOMContentLoaded")]
    [TestCase("content")]
    [TestCase("reload")]
    [TestCase("click")]
    [TestCase("press")]
    [TestCase("submit")]
    public async Task AWaitForTheLoadEndsWhenItStops(string kind)
    {
        await using var app = await LeavingPage.CreateAsync(Script, Leave);
        app.Server.MapHtml("/start", "<a id=go href=/app>go</a><form id=send action=/app><input id=q></form>");
        if (kind == "reload")
        {
            app.Held.Release();
            await app.Page.NavigateAsync(app.Url("/app"));
            app.HoldAgain();
        }
        else await app.Page.NavigateAsync(app.Url("/start"));

        if (kind == "press") await app.Page.EvaluateAsync("q.focus()");
        Task waiting = kind switch
        {
            "navigate" => app.Page.NavigateAsync(app.Url("/app")),
            "navigate until DOMContentLoaded" => app.Page.NavigateAsync(app.Url("/app"), new NavigationOptions { WaitUntil = WaitUntilState.DomContentLoaded }),
            "content" => app.Page.SetContentAsync(app.Markup, app.Url("/app")),
            "reload" => app.Page.ReloadAsync(),
            "click" => app.Page.ClickAsync("#go"),
            "press" => app.Page.PressAsync("Enter"),
            _ => app.Page.SubmitFormAsync("#send"),
        };
        await app.LeaveAsync();
        await waiting.WaitAsync(Ceiling);

        (await app.LogAsync()).Should().Be(Stopped);
        await app.ArriveAsync();
        app.Page.Errors.Should().BeEmpty();
    }

    /// <summary>A call of a host that comes during the load waits behind it, or looks again and again.</summary>
    [TestCase("evaluate")]
    [TestCase("content")]
    [TestCase("title")]
    [TestCase("idle")]
    [TestCase("predicate")]
    [TestCase("selector")]
    [TestCase("click")]
    [TestCase("press")]
    public async Task ACallThatWaitsBehindTheLoadGetsTheStoppedDocument(string kind)
    {
        await using var app = await LeavingPage.CreateAsync(Script, Leave);
        var loading = app.Page.NavigateAsync(app.Url("/app"));
        await app.Held.Reached.WaitAsync(Ceiling);
        var page = app.Page;
        var waiting = kind switch
        {
            "evaluate" => page.EvaluateAsync<bool>("document.readyState === 'complete'"),
            "content" => IsAsync(page.ContentAsync(), "<title>app</title>"),
            "title" => IsAsync(page.TitleAsync(), "app"),
            "idle" => page.WaitForIdleAsync(Ceiling),
            "predicate" => page.WaitForAsync("document.readyState === 'complete'", Ceiling),
            "click" => page.ClickAsync("#button"),
            "press" => page.PressAsync("a"),
            _ => page.WaitForSelectorAsync("#link", Ceiling),
        };
        await app.LeaveAsync();

        (await waiting.WaitAsync(Ceiling)).Should().BeTrue();
        await loading.WaitAsync(Ceiling);
        await app.ArriveAsync();

        static async Task<bool> IsAsync(Task<string> text, string part) => (await text).Contains(part, StringComparison.Ordinal);
    }

    /// <summary>The move waits behind the load, and then behind the navigation that stopped it.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task GoingBackOrForwardDuringTheLoadEnds(bool forward)
    {
        await using var app = await LeavingPage.CreateAsync(Script, Leave);
        Task loading;
        if (forward)
        {
            app.Held.Release();
            await app.Page.NavigateAsync(app.Url("/app"));
            await app.Page.NavigateAsync(app.Url("/start"));
            app.HoldAgain();
            loading = app.Page.GoBackAsync(Ceiling);
        }
        else
        {
            await app.Page.NavigateAsync(app.Url("/start"));
            loading = app.Page.NavigateAsync(app.Url("/app"));
        }

        await app.Held.Reached.WaitAsync(Ceiling);
        var moving = forward ? app.Page.GoForwardAsync(Ceiling) : app.Page.GoBackAsync(Ceiling);
        await app.LeaveAsync();
        await loading.WaitAsync(Ceiling);
        app.Next.Release();

        (await moving.WaitAsync(Ceiling)).Should().BeTrue();
        (await app.Page.WaitForUrlAsync(app.Url("/start"), Ceiling)).Should().BeTrue();
        app.Page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task ScriptCanAbortARequestThatWasCancelled()
    {
        await using var app = await LeavingPage.CreateAsync("""
            <script>
              const controller = new AbortController();
              fetch('/slow', { signal: controller.signal });
              const xhr = new XMLHttpRequest();
              xhr.open('GET', '/slower');
              xhr.send();
            </script>
            """ + Script, Leave);
        using var slow = new Holds(app, "/slow", "/slower");
        var loading = app.Page.NavigateAsync(app.Url("/app"));
        await slow.ReachedAsync();
        await app.LeaveAsync();
        await loading.WaitAsync(Ceiling);

        (await app.Page.EvaluateAsync<string>("controller.abort(); xhr.abort(); document.title")).Should().Be("app");

        // Another call, so that a rejection nobody handles has been reported.
        (await app.LogAsync()).Should().Be(Stopped);
        await app.ArriveAsync();
        app.Page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task WaitsForTheNextDocumentEndWithIt()
    {
        await using var app = await LeavingPage.CreateAsync(Script, Leave);
        var loading = app.Page.NavigateAsync(app.Url("/app"));
        await app.Held.Reached.WaitAsync(Ceiling);
        var navigated = app.Page.WaitForNavigationAsync(Ceiling);
        var arrived = app.Page.WaitForUrlAsync(app.Url("/next"), Ceiling);
        var quiet = app.Page.WaitForNetworkIdleAsync(Ceiling);
        await app.LeaveAsync();
        await loading.WaitAsync(Ceiling);
        app.Next.Release();

        (await navigated).Should().BeTrue();
        (await arrived).Should().BeTrue();
        (await quiet).Should().BeTrue();
    }

    /// <summary>One entry and one load, although the first one was on its way.</summary>
    [TestCase("location.href = '/a'; location.href = '/next'")]
    [TestCase("location.href = '/a'; link.click()")]
    [TestCase("link.click(); location.href = '/a'; location.href = '/next'")]
    public async Task TheLastNavigationOfAScriptWins(string script)
    {
        await using var app = await LeavingPage.CreateAsync("", "0");
        using var first = new Holds(app, "/a");
        app.Next.Release();
        await app.Page.NavigateAsync(app.Url("/app"));

        await app.Page.EvaluateAsync(script + "; void 0");
        await app.ArriveAsync();

        (await app.Page.EvaluateAsync<int>("history.length")).Should().Be(2);
        app.Page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// Each navigation goes on in a task of its own, but its place in the order is that of the call. The one that wins can also be
    /// one that brings no document, and the page then stays.
    /// </summary>
    [TestCase("/204", "/dropped", "/next")]
    [TestCase("/dropped", "/204", "/next")]
    [TestCase("/next", "/dropped", "/204")]
    [TestCase("/next", "/204", "/dropped")]
    public async Task OnlyTheLastOfThreeNavigationsOfAScriptCounts(string first, string second, string third)
    {
        await using var app = await LeavingPage.CreateAsync("", "0");
        var dropped = new ResponseHold();
        dropped.Drop();
        app.Next.Release();
        app.Server
            .Map("/204", _ => new LoopbackResponse { Status = 204, Reason = "No Content" })
            .Map("/dropped", _ => LoopbackResponse.Html("").HeldBy(dropped, headers: true));
        await app.Page.NavigateAsync(app.Url("/app"));

        // The waits let the task of an earlier navigation go as far as it can.
        await app.Page.EvaluateAsync($$"""
            localStorage.asked = 0;
            addEventListener('beforeunload', () => { localStorage.asked++; });
            const wait = () => { for (const end = performance.now() + 50; performance.now() < end;) { } };
            location.href = '{{first}}';
            wait();
            link.href = '{{second}}';
            link.click();
            wait();
            location.href = '{{third}}';
            """);

        SpinWait.SpinUntil(() => app.Received.Contains(third), Ceiling).Should().BeTrue();
        if (third == "/next") await app.ArriveAsync();
        if (third == "/dropped") SpinWait.SpinUntil(() => app.Page.Errors.Count != 0, Ceiling).Should().BeTrue();
        (await app.Page.WaitForNetworkIdleAsync(Ceiling)).Should().BeTrue();

        app.Page.Url.Should().Be(app.Url(third == "/next" ? "/next" : "/app"));
        app.Received.Should().NotContain(first).And.NotContain(second);
        (await app.Page.EvaluateAsync<string>("localStorage.asked")).Should().Be("1");
        app.Page.Errors.Should().HaveCount(third == "/dropped" ? 1 : 0);
    }

    [Test]
    public async Task ALaterNavigationTakesThePlaceOfOneThatWaitsForItsAnswer()
    {
        await using var app = await LeavingPage.CreateAsync("", "0");
        using var first = new Holds(app, "/a");
        app.Next.Release();
        await app.Page.NavigateAsync(app.Url("/app"));

        await app.Page.EvaluateAsync("location.href = '/a'");
        await first.ReachedAsync();
        await app.Page.EvaluateAsync(Leave);
        await app.ArriveAsync();

        (await app.Page.EvaluateAsync<int>("history.length")).Should().Be(2);
        app.Page.Requests.Single(request => request.Url == app.Url("/a")).Failed.Should().BeTrue();
        app.Page.Errors.Should().BeEmpty();
    }

    /// <summary>The input has happened, so only the end of the page fails the call.</summary>
    [Test, Combinatorial]
    public async Task AnInputWhoseNavigationIsOvertakenDoesNotFail([Values("click", "press")] string input, [Values] bool closes)
    {
        await using var app = await LeavingPage.CreateAsync("", "0");
        using var first = new Holds(app, "/a");
        await app.Page.NavigateAsync(app.Url("/app"));
        await app.Page.EvaluateAsync("link.href = '/a'; link.focus()");

        var call = input == "click" ? app.Page.ClickAsync("#link") : app.Page.PressAsync("Enter");
        await first.ReachedAsync();
        if (closes)
        {
            await app.Page.CloseAsync();
            (await Caught.ExceptionAsync(() => call.WaitAsync(Ceiling))).Should().BeAssignableTo<OperationCanceledException>();
            return;
        }

        await app.Page.EvaluateAsync(Leave);
        (await call.WaitAsync(Ceiling)).Should().BeTrue();
        await app.ArriveAsync();
        app.Page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task AHostNavigationThatIsOvertakenBeforeItsCommitIsCancelled()
    {
        await using var app = await LeavingPage.CreateAsync(Script, Leave);
        var loading = app.Page.NavigateAsync(app.Url("/app"));
        await app.Held.Reached.WaitAsync(Ceiling);
        var overtaken = app.Page.NavigateAsync(app.Url("/start"));
        await app.LeaveAsync();
        await loading.WaitAsync(Ceiling);

        (await Caught.ExceptionAsync(() => overtaken.WaitAsync(Ceiling))).Should().BeAssignableTo<OperationCanceledException>();
        await app.ArriveAsync();
        app.Received.Should().NotContain("/start");
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#plan-to-navigate navigates for a form in a later task
    /// than a <c>location</c> in the same script, so the form is the last one.
    /// </summary>
    [Test]
    public async Task AFormWinsOverALocationBehindIt()
    {
        await using var app = await LeavingPage.CreateAsync("", "0");
        app.Server.MapHtml("/posted", "<title>posted</title>");
        await app.Page.NavigateAsync(app.Url("/app"));

        await app.Page.EvaluateAsync("form.method = 'post'; form.action = '/posted'; form.submit(); location.href = '/next'");

        (await app.Page.WaitForUrlAsync(app.Url("/posted"), Ceiling)).Should().BeTrue();
        (await app.Page.WaitForNetworkIdleAsync(Ceiling)).Should().BeTrue();
        app.Page.Url.Should().Be(app.Url("/posted"));
        app.Server.Received.Should().Contain(request => request.Method == "POST" && request.Path == "/posted");
        app.Received.Should().NotContain("/next");
    }

    /// <summary>Clients of the protocol, Playwright among them, end their wait for the load on <c>Page.frameStoppedLoading</c>.</summary>
    [Test]
    public async Task AClientHearsThatTheLoadStoppedAndThatTheRequestWasCancelled()
    {
        using var server = new LoopbackServer();
        var held = new ResponseHold();
        var next = new ResponseHold();
        server
            .MapHtml("/app", "<title>app</title>" + Script)
            .Map("/held", _ => LoopbackResponse.Script("").HeldBy(held, headers: true))
            .Map("/next", _ => LoopbackResponse.Html("<title>next</title>").HeldBy(next, headers: true));
        await using var session = await PageSession.CreateAsync(new BrowserContextOptions { UrlFilter = server.Owns });
        var page = await session.NewPageAsync();
        var client = await session.AttachAsync(await session.TargetForAsync(page));
        await session.EnablePageAsync(client);
        await session.ResultAsync("Network.enable", null, client);
        var stops = session.EventsOf("Page.frameStoppedLoading", client).Count;
        var loads = session.EventsOf("Page.loadEventFired", client).Count;
        try
        {
            var loading = page.NavigateAsync(server.Url("/app"));
            await held.Reached.WaitAsync(Ceiling);
            await session.EvaluateAsync(Leave, client);

            await session.EventAsync("Page.frameStoppedLoading", stops, client);
            var failed = await session.EventAsync("Network.loadingFailed", 0, client);
            failed.GetProperty("errorText").GetString().Should().Be("net::ERR_ABORTED");
            await loading.WaitAsync(Ceiling);
            session.EventsOf("Page.loadEventFired", client).Should().HaveCount(loads);

            next.Release();
            await session.EventAsync("Page.loadEventFired", loads, client);
        }
        finally
        {
            held.Release();
            next.Release();
        }
    }

    [Test]
    public async Task AClientHearsThatTheNetworkIsIdleAfterTheStop()
    {
        using var server = new LoopbackServer();
        var held = new ResponseHold();
        var next = new ResponseHold();
        server
            .MapHtml("/app", "<title>app</title>" + Script)
            .Map("/held", _ => LoopbackResponse.Script("").HeldBy(held, headers: true))
            .Map("/next", _ => LoopbackResponse.Html("").HeldBy(next, headers: true));
        await using var session = await PageSession.CreateAsync(new BrowserContextOptions { UrlFilter = server.Owns });
        var page = await session.NewPageAsync();
        var client = await session.AttachAsync(await session.TargetForAsync(page));
        await session.EnablePageAsync(client);
        var stops = session.EventsOf("Page.frameStoppedLoading", client).Count;
        try
        {
            var loading = page.NavigateAsync(server.Url("/app"));
            await held.Reached.WaitAsync(Ceiling);
            await session.EvaluateAsync(Leave, client);
            await session.EventAsync("Page.frameStoppedLoading", stops, client);
            await loading.WaitAsync(Ceiling);
            var loader = page.LoaderId;
            await next.Reached.WaitAsync(Ceiling);
            next.Drop();

            SpinWait.SpinUntil(() => session.EventsOf("Page.lifecycleEvent", client).Any(message =>
            {
                var parameters = message.GetProperty("params");
                return parameters.GetProperty("name").GetString() == "networkIdle" && parameters.GetProperty("loaderId").GetString() == loader;
            }), Ceiling).Should().BeTrue();
        }
        finally
        {
            held.Release();
            next.Release();
        }
    }

    /// <summary>The page that leaves while it loads. The test says when, with <see cref="LeaveAsync"/>.</summary>
    private sealed class LeavingPage : IAsyncDisposable
    {
        private readonly LoopbackPage _fixture;
        private volatile bool _leaves;

        private LeavingPage(LoopbackPage fixture, string held, string leave)
        {
            _fixture = fixture;
            Markup = $$"""
                <title>app</title>
                <script>
                  window.log = [];
                  document.addEventListener('readystatechange', () => log.push(document.readyState));
                  document.addEventListener('DOMContentLoaded', () => log.push('DOMContentLoaded'));
                  addEventListener('load', () => log.push('load'));
                </script>
                <a id=link href=/next>next</a>
                <button id=button onclick="log.push('clicked')">button</button>
                <form id=form action=/next></form>
                <script>
                  const timer = setInterval(() => {
                    if (!leaves()) return;
                    clearInterval(timer);
                    {{leave}};
                  }, 1);
                </script>
                {{held}}
                """;
            Server
                .MapHtml("/start", "<title>start</title>")
                .Map("/app", _ => LoopbackResponse.Html(Markup))
                .MapHtml("/frame", "<title>frame</title>" + Script)
                .Map("/held", _ => LoopbackResponse.Script("").HeldBy(Held, headers: true))
                .Map("/empty", _ => LoopbackResponse.Script(""))
                .Map("/late", _ => LoopbackResponse.Script("log.push('ran')"))
                .Map("/next", _ => LoopbackResponse.Html("<title>next</title>").HeldBy(Next, headers: true));
            Page.Observe(new LeaveObserver(() => _leaves));
        }

        internal static async Task<LeavingPage> CreateAsync(string held, string leave)
            => new(await LoopbackPage.CreateAsync(), held, leave);

        internal Page Page => _fixture.Page;

        internal LoopbackServer Server => _fixture.Server;

        internal string Markup { get; }

        internal ResponseHold Held { get; private set; } = new();

        internal ResponseHold Next { get; } = new();

        internal IEnumerable<string> Received => Server.Received.Select(request => request.Path);

        internal string Url(string path) => _fixture.Url(path);

        internal void HoldAgain() => Held = new ResponseHold();

        /// <summary>Lets the document leave once it waits for <c>/held</c>.</summary>
        internal async Task LeaveAsync()
        {
            await Held.Reached.WaitAsync(Ceiling);
            _leaves = true;
        }

        internal async Task<string?> LogAsync() => await Page.EvaluateAsync<string>("log.join()");

        /// <summary>Lets <c>/next</c> come, and waits until the page has loaded it and all other requests have ended.</summary>
        internal async Task ArriveAsync()
        {
            Next.Release();
            (await Page.WaitForAsync("location.pathname === '/next' && document.readyState === 'complete'", Ceiling)).Should().BeTrue();
            (await Page.WaitForNetworkIdleAsync(Ceiling)).Should().BeTrue();
        }

        public async ValueTask DisposeAsync()
        {
            Held.Release();
            Next.Release();
            await _fixture.DisposeAsync();
        }
    }

    /// <summary>More responses that wait until the test releases them, or ends.</summary>
    private sealed class Holds : IDisposable
    {
        private readonly ResponseHold[] _holds;

        internal Holds(LeavingPage page, params string[] paths)
        {
            _holds = Array.ConvertAll(paths, path =>
            {
                var hold = new ResponseHold();
                page.Server.Map(path, _ => LoopbackResponse.Script("").HeldBy(hold, headers: true));
                return hold;
            });
        }

        internal Task ReachedAsync() => Task.WhenAll(_holds.Select(hold => hold.Reached)).WaitAsync(Ceiling);

        internal void Release()
        {
            foreach (var hold in _holds) hold.Release();
        }

        public void Dispose() => Release();
    }

    /// <summary>Gives the scripts of the page a function <c>leaves()</c>, from the next document on.</summary>
    private sealed class LeaveObserver(Func<bool> leaves) : IPageObserver
    {
        public void DocumentCreated(PageRuntime runtime, string loaderId) => runtime.Engine.SetValue("leaves", leaves);
    }
}
